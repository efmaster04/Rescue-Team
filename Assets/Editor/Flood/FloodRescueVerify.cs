using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RescueFlood;
using SelVadisi;
using SelVadisi.EditorBuild;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// N3b kabul doğrulaması (S0-S14 + otomatik demirleme + uçtan uca tur + görüntüler).
/// Sel sahnesini açar, FloodSliceInstaller.Install ile dilimi kurar, _Verify altındaki KOPYAYA kaydeder ve kopyada Play'e girer.
/// Tur 1: S1 (Play) S3-S12, tur 2: S13, tur 3: S14 (köylü adımı başarısız sayılan ayrı kopya). Sel sahnesi kaydedilmez; kopyalar sonda silinir.
/// Batch: -executeMethod FloodRescueVerify.Run. Rapor Captures/Flood/floodrescue_report.txt, son satır FLOODRESCUE VERIFY OK|FAILED.
public static class FloodRescueVerify
{
    private const string OutDir = "Captures/Flood";
    private const string ReportPath = OutDir + "/floodrescue_report.txt";
    private const string GorevDir = "Assets/SelVadisi/Gorev";
    private const string VerifyDir = GorevDir + "/_Verify";
    private const string CopyPath = VerifyDir + "/FloodRescueVerify.unity";
    private const string FailCopyPath = VerifyDir + "/FloodRescueVerify_fail.unity";
    private const string RoundKey = "FloodRescueVerify.round";
    // Yerleşim kuralı (FloodSeatVerify P6 ile aynı): yanaşma noktası grup merkezine en çok 12 m. N5'ten önce "loadRange − 1" (13 − 1) diye
    // yazılıydı; loadRange artık yanaşma noktasına uzaklık olduğu için (7 m) sayı sabit olarak korunur.
    private const float DockCenterMax = 12f;
    private static readonly string[] OwnedFiles =
    {
        "Assets/Scripts/Flood/Rescue/FloodInteraction.cs", "Assets/Scripts/Flood/Rescue/FloodInteraction.cs.meta",
        "Assets/Scripts/Flood/Rescue/FloodRescueDirector.cs", "Assets/Scripts/Flood/Rescue/FloodRescueDirector.cs.meta",
        "Assets/Scripts/Flood/Rescue/FloodVillagerRoster.cs", "Assets/Scripts/Flood/Rescue/FloodVillagerRoster.cs.meta",
        "Assets/Editor/Flood/FloodSliceInstaller.cs", "Assets/Editor/Flood/FloodSliceInstaller.cs.meta",
        "Assets/Editor/Flood/FloodRescueVerify.cs", "Assets/Editor/Flood/FloodRescueVerify.cs.meta",
        // cila paketi: aynı işin diğer sahip dosyaları
        "Assets/Scripts/Flood/FloodContracts.cs", "Assets/Scripts/Flood/Boat/FloodBoat.cs", "Assets/Scripts/Flood/Rescue/FloodBoatSeat.cs",
        "Assets/Editor/Flood/FloodVillagerPlacer.cs", "Assets/Editor/Flood/FloodBoatVerify.cs", "Assets/Editor/Flood/FloodSeatVerify.cs",
    };
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static StringBuilder report;
    private static bool running, allOk, batch, finishing, scenarioCompleted, madeVerify, savedIgnoreMode, graphics;
    private static int round, lastFrame, exceptions;
    private static double enterStarted;
    private static IEnumerator scenario;
    private static readonly List<string> exceptionLines = new List<string>();
    private static readonly List<string> shotPaths = new List<string>();

    // kurulum verisi (Play turları arasında statikte; projede domain reload kapalı)
    private static FloodSliceInstallResult inst;
    private static readonly List<Vector3> instVillagerPos = new List<Vector3>();
    private static readonly List<Vector3> instDocks = new List<Vector3>();
    private static int patientsBefore, patientsAfter, friendCount;
    private static object oldInteraction, oldProgress, oldPeople;

    [MenuItem("Rescue Team/Sel Vadisi/Bot Kurtarmayı Doğrula")]
    public static void Menu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Sel Vadisi", "Doğrulama Play modunu kendisi başlatır; önce Play modundan çıkın.", "Tamam"); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Begin(false);
    }

    public static void Run() { Begin(true); }

    private static void Begin(bool isBatch)
    {
        if (running) { Debug.LogError("FloodRescueVerify zaten çalışıyor."); return; }
        report = new StringBuilder(); allOk = true; batch = isBatch; running = true; finishing = false; scenarioCompleted = false;
        round = 0; scenario = null; exceptions = 0; exceptionLines.Clear(); shotPaths.Clear(); madeVerify = false;
        graphics = SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null;
        Line("FLOODRESCUE VERIFY " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) + " (grafik " + (graphics ? SystemInfo.graphicsDeviceType.ToString() : "yok") + ")");
        Application.logMessageReceived -= OnLog;
        Application.logMessageReceived += OnLog;
        savedIgnoreMode = OrbitCamera.IgnoreSavedMode;

        bool ready = false;
        try
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Açık sahnede kaydedilmemiş değişiklik var; doğrulama sahne kaydetmez.");
            ready = SetupMain();
        }
        catch (Exception e) { Fail("hazırlık istisna", e.ToString()); }

        if (!ready) { Complete(); return; }
        round = 1;
        SessionState.SetInt(RoundKey, round);
        OrbitCamera.IgnoreSavedMode = true;
        Hook();
        enterStarted = EditorApplication.timeSinceStartup;
        EditorApplication.EnterPlaymode();
    }

    private static void Hook()
    {
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
        EditorApplication.playModeStateChanged -= OnPlayMode;
        EditorApplication.playModeStateChanged += OnPlayMode;
    }

    // Domain reload açılırsa (projede kapalı) kurulum verisi kaybolur: sürdürülemez, başarısız say ve çık.
    [InitializeOnLoadMethod]
    private static void Resume()
    {
        int r = SessionState.GetInt(RoundKey, 0);
        if (r <= 0 || running) return;
        SessionState.EraseInt(RoundKey);
        Debug.LogError("FloodRescueVerify: domain reload oldu (tur " + r + "); doğrulama sürdürülemez. FLOODRESCUE VERIFY FAILED");
        if (Application.isBatchMode) EditorApplication.delayCall += () => EditorApplication.Exit(1);
    }

    private static void OnLog(string condition, string stack, LogType type)
    {
        if (type != LogType.Exception) return;
        if ((condition != null && condition.Contains("UnityEditor.Search")) || (stack != null && stack.Contains("UnityEditor.Search"))) return;
        exceptions++;
        if (exceptionLines.Count < 6) exceptionLines.Add(condition);
    }

    // ================================================================== kurulum + S0-S2 (edit)

    private static bool UnderName(Collider c, string prefix)
    {
        for (var t = c != null ? c.transform : null; t != null; t = t.parent)
            if (t.name.StartsWith(prefix, StringComparison.Ordinal)) return true;
        return false;
    }

    private static int RootCount(Scene scene, string name) { return scene.GetRootGameObjects().Count(g => g.name == name); }

    private static bool SetupMain()
    {
        var scene = EditorSceneManager.OpenScene(SVBuild.ScenePath, OpenSceneMode.Single);
        var player = UnityEngine.Object.FindAnyObjectByType<ThirdPersonPlayer>(FindObjectsInactive.Include);
        var orbit = UnityEngine.Object.FindAnyObjectByType<OrbitCamera>(FindObjectsInactive.Include);
        if (player == null || orbit == null) { Fail("kurulum: sahnede oyuncu / OrbitCamera", "oyuncu " + (player != null) + ", kamera " + (orbit != null)); return false; }
        patientsBefore = UnityEngine.Object.FindObjectsByType<Patient>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length;
        friendCount = FloodVillagerPlacer.ReadFriendPeople(scene, out GameObject friendRoot0).Count;
        Line("Kurulumdan önce: arkadaşın figür kökü " + (friendRoot0 != null ? "'" + friendRoot0.name + "' (" + (friendRoot0.activeInHierarchy ? "açık" : "kapalı") + ", " + friendCount + " figür)" : "yok") + ", Patient " + patientsBefore);

        // iki kez kur: idempotent olmalı
        var first = FloodSliceInstaller.Install(scene, player, orbit);
        inst = FloodSliceInstaller.Install(scene, player, orbit);
        patientsAfter = UnityEngine.Object.FindObjectsByType<Patient>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length;
        Line("---- Kurucu raporu (ikinci kurulum) ----");
        foreach (string l in (inst.report ?? "").Split('\n')) if (l.Length > 0) Line(l);
        Line("---- S0-S2 (kopyada, Play öncesi) ----");
        Check("Kurulum iki kez: sonuçlar aynı (köylü " + inst.rescuableCount + ", grup " + inst.groupCount + ", dekor " + inst.decorCount + ")",
            first.villagersOk == inst.villagersOk && first.groupCount == inst.groupCount && first.rescuableCount == inst.rescuableCount && first.decorCount == inst.decorCount &&
            Vector3.Distance(first.mooring, inst.mooring) <= 1e-6f && first.boat == null && inst.boat != null && first.villagerHash == inst.villagerHash,
            "ilk kurulumun botu " + (first.boat == null ? "silinmiş" : "duruyor") + ", villagersOk " + first.villagersOk + "/" + inst.villagersOk +
            ", köylü konum+yön özeti 0x" + first.villagerHash.ToString("X8", Inv) + " / 0x" + inst.villagerHash.ToString("X8", Inv) +
            " (ilk kurulumun nokta kaynağı " + (first.layoutFromBaked ? "pişmiş veri" : "sahne figürleri") + ", ikincinin " + (inst.layoutFromBaked ? "pişmiş veri" : "sahne figürleri") + ")");

        instVillagerPos.Clear(); instDocks.Clear();
        var roster0 = inst.villagers != null ? inst.villagers.GetComponent<FloodVillagerRoster>() : null;
        if (roster0 != null)
        {
            foreach (var g in roster0.groups) { instDocks.Add(g.dockPoint); foreach (var m in g.members) instVillagerPos.Add(m.transform.position); }
            foreach (var d in roster0.decor) instVillagerPos.Add(d.transform.position);
        }

        madeVerify = !Directory.Exists(VerifyDir);
        Directory.CreateDirectory(VerifyDir);
        AssetDatabase.Refresh();
        if (!EditorSceneManager.SaveScene(scene, CopyPath, true)) { Fail("kopya kaydı", CopyPath); return false; }
        scene = EditorSceneManager.OpenScene(CopyPath, OpenSceneMode.Single);   // asıl Sel sahnesindeki bellek değişiklikleri kaydedilmeden atılır
        Physics.SyncTransforms();

        var director = UnityEngine.Object.FindAnyObjectByType<FloodRescueDirector>();
        var hakem = UnityEngine.Object.FindAnyObjectByType<FloodInteraction>();
        if (director == null || hakem == null || director.boat == null || director.seat == null) { Fail("S0 kopyada yönetici / hakem / bot / koltuk", "bulunamadı"); return false; }
        var boat = director.boat; var seat = director.seat; var roster = director.roster;

        // ---- S0 ----
        Check("S0 director.mooringPoint, boat.MooringPoint / MooringYawDeg kurulum sonucuyla ≤ 1e-3",
            Vector3.Distance(director.mooringPoint, inst.mooring) <= 1e-3f && Vector3.Distance(boat.MooringPoint, inst.mooring) <= 1e-3f &&
            Mathf.Abs(boat.MooringYawDeg - FloodSliceLayout.MooringYawDeg) <= 1e-3f && Mathf.Abs(director.mooringYawDeg - FloodSliceLayout.MooringYawDeg) <= 1e-3f && boat.Mode == BoatMode.Moored,
            "yönetici " + V(director.mooringPoint) + ", bot " + V(boat.MooringPoint) + " / " + F2(boat.MooringYawDeg) + "°, kurulum " + V(inst.mooring) + ", mod " + boat.Mode);
        int slots = 0; for (int i = 0; i < boat.PassengerSlotCount; i++) if (boat.PassengerSlot(i) != null) slots++;
        int drops = director.dropPoints != null ? director.dropPoints.Count(d => d != null) : 0;
        bool refs = slots == FloodBoatSpec.PassengerSlots && boat.DriverSeat != null && drops == FloodSliceLayout.DropPointCount && seat.boardingSpot != null && seat.player != null && seat.orbitCamera != null &&
                    seat.boat == boat && hakem.playerInteraction != null && hakem.director == director && hakem.seat == seat && director.roster != null && director.passengers != null &&
                    director.passengers.gameObject == boat.gameObject && director.targetMarkerMaterial != null;
        Check("S0 4 yuva, koltuk, 24 dropPoint, boardingSpot, seat.player/orbitCamera, interaction.playerInteraction, director.roster/passengers/malzeme dolu", refs,
            "yuva " + slots + ", sürücü koltuğu " + Name(boat.DriverSeat) + ", dropPoint " + drops + ", biniş " + Name(seat.boardingSpot) + ", oyuncu " + Name(seat.player) + ", kamera " + Name(seat.orbitCamera) +
            ", PlayerInteraction " + Name(hakem.playerInteraction) + ", roster " + Name(director.roster) + ", yolcu çekirdeği " + Name(director.passengers) + ", malzeme " + Name(director.targetMarkerMaterial));
        if (!refs || roster == null) return false;
        int nullMembers = 0, notPrefab = 0, badField = 0, vi = 0; float maxDockErr = 0f, maxPosErr = 0f;
        bool countOk = roster.groups.Count == inst.groupCount && roster.groups.Count == instDocks.Count;
        for (int gi = 0; gi < roster.groups.Count; gi++)
        {
            var g = roster.groups[gi];
            if (gi < instDocks.Count) maxDockErr = Mathf.Max(maxDockErr, Vector3.Distance(g.dockPoint, instDocks[gi]));
            foreach (var m in g.members)
            {
                if (m == null) { nullMembers++; vi++; continue; }
                if (!PrefabUtility.IsPartOfPrefabInstance(m.gameObject)) notPrefab++;
                if (m.groupKey != g.key || m.decor || m.spotLabel != g.spotLabel) badField++;
                if (vi < instVillagerPos.Count) maxPosErr = Mathf.Max(maxPosErr, Vector3.Distance(m.transform.position, instVillagerPos[vi]));
                vi++;
            }
        }
        foreach (var d in roster.decor)
        {
            if (d == null) { nullMembers++; vi++; continue; }
            if (!PrefabUtility.IsPartOfPrefabInstance(d.gameObject)) notPrefab++;
            if (!d.decor) badField++;
            if (vi < instVillagerPos.Count) maxPosErr = Mathf.Max(maxPosErr, Vector3.Distance(d.transform.position, instVillagerPos[vi]));
            vi++;
        }
        Check("S0 roster.groups sayısı ve üyeleri (null yok), dockPoint ≤ 1e-3; köylüler prefab örneği; groupKey/spotLabel/decor ve konumlar serileşmiş",
            countOk && nullMembers == 0 && notPrefab == 0 && badField == 0 && maxDockErr <= 1e-3f && maxPosErr <= 1e-3f && vi == instVillagerPos.Count,
            roster.groups.Count + " grup (kurulum " + inst.groupCount + "), null üye " + nullMembers + ", prefab örneği olmayan " + notPrefab + ", alanı tutmayan " + badField + ", dock sapması " + maxDockErr.ToString("E1", Inv) +
            ", konum sapması " + maxPosErr.ToString("E1", Inv) + ", köylü " + vi + "/" + instVillagerPos.Count);

        // ---- S1 (kurulum; Play'deki demir ölçümü tur 1'de) ----
        int nBoat = RootCount(scene, FloodBoatSpec.RootName), nDir = RootCount(scene, FloodSliceInstaller.DirectorName), nDrop = RootCount(scene, FloodSliceInstaller.DropRootName),
            nSpot = RootCount(scene, FloodSliceInstaller.BoardingSpotName), nVil = RootCount(scene, FloodSliceLayout.VillagersRootName);
        var dropRoot = FloodSliceInstaller.FindInScene(scene, FloodSliceInstaller.DropRootName);
        Check("S1 tam 1 SV_KurtarmaBotu, 1 Flood_Kurtarma, 1 Flood_IndirmeNoktalari (24), 1 Flood_BinisNoktasi, 1 Flood_Koyluler",
            nBoat == 1 && nDir == 1 && nDrop == 1 && nSpot == 1 && nVil == 1 && dropRoot != null && dropRoot.transform.childCount == FloodSliceLayout.DropPointCount,
            "bot " + nBoat + ", yönetici " + nDir + ", indirme kökü " + nDrop + " (" + (dropRoot != null ? dropRoot.transform.childCount : 0) + " nokta), biniş " + nSpot + ", köylü kökü " + nVil);
        bool hull = FloodSliceInstaller.HullDepth(boat.MooringPoint, boat.MooringYawDeg, out float cornerMin, out float propDepth);
        Check("S1 demirde köşe Depth ≥ 0.80, pervane ≥ 0.90", hull, "köşe en az " + F3(cornerMin) + " m, pervane " + F3(propDepth) + " m");
        Vector3 bp = seat.boardingSpot.position;
        float hullDist = seat.HullDistance(bp, out _);
        Check("S1 biniş noktası Depth ≤ 0 ve gövde OBB'sine ≤ boardRange − 0.3", Valley.Depth(bp.x, bp.z) <= 0f && hullDist <= seat.boardRange - 0.3f,
            "Depth " + F3(Valley.Depth(bp.x, bp.z)) + ", gövdeye " + F3(hullDist) + " m (sınır " + F2(seat.boardRange - 0.3f) + ")");
        float ex = Valley.PadEdgeX, zc = FloodSliceLayout.PadCenterZ;
        float dDecor = float.PositiveInfinity, dPair = float.PositiveInfinity, maxDepth = float.NegativeInfinity, dPump = float.PositiveInfinity, dCone = float.PositiveInfinity, maxZ = float.NegativeInfinity, maxX = float.NegativeInfinity;
        for (int i = 0; i < director.dropPoints.Length; i++)
        {
            Vector3 p = director.dropPoints[i].position;
            foreach (var d in roster.decor) dDecor = Mathf.Min(dDecor, HDist(p, d.transform.position));
            for (int j = i + 1; j < director.dropPoints.Length; j++) dPair = Mathf.Min(dPair, HDist(p, director.dropPoints[j].position));
            maxDepth = Mathf.Max(maxDepth, Valley.Depth(p.x, p.z));
            dPump = Mathf.Min(dPump, HDist(p, new Vector3(ex - 9f, 0f, zc - 4f)));
            for (int k = 0; k < 6; k++) dCone = Mathf.Min(dCone, HDist(p, new Vector3(ex - 5.6f, 0f, Valley.PadZ0 + 8f + 7.5f * k)));
            maxZ = Mathf.Max(maxZ, p.z); maxX = Mathf.Max(maxX, p.x);
        }
        Check("S1 indirme noktaları: dekora ≥ 0.8, birbirine ≥ 1.1, Depth ≤ −0.5, pompaya ≥ 1.5, koniye ≥ 1.0, z ≤ zc − 5.6, x ≤ ex − 4.9",
            dDecor >= 0.8f && dPair >= 1.1f && maxDepth <= -0.5f && dPump >= 1.5f && dCone >= 1.0f && maxZ <= zc - 5.6f + 1e-4f && maxX <= ex - 4.9f + 1e-4f,
            "dekora " + Fm(dDecor) + " m, birbirine " + F2(dPair) + " m, en büyük Depth " + F2(maxDepth) + ", pompaya " + F2(dPump) + " m, koniye " + F2(dCone) + " m, en büyük z " + F2(maxZ) + " (sınır " + F2(zc - 5.6f) +
            "), en büyük x " + F2(maxX) + " (sınır " + F2(ex - 4.9f) + ")");

        // ---- S2 köylüler ----
        int figuresLeft = FloodVillagerPlacer.CountFriendFigures(scene, out int animatorsLeft);
        bool friendRootGone = FloodSliceInstaller.FindInScene(scene, FloodSliceLayout.FriendPeopleRootName) == null;
        Check("S2 villagersOk; sahnede arkadaşın figürü 0 (PeopleAnimator 0, figür kökü yok); ilk kurulum var olan figürlerin hepsini sildi, ikincide silinecek kalmadı; ikinci kurulumun noktaları pişmiş veriden",
            inst.villagersOk && figuresLeft == 0 && animatorsLeft == 0 && friendRootGone && first.friendPeopleRemoved == friendCount && first.friendPeopleLeft == 0 && inst.friendPeopleRemoved == 0 && inst.friendPeopleLeft == 0 &&
            inst.layoutFromBaked && inst.layoutPoints > 0 && FloodFriendPoints.Exists,
            "villagersOk " + inst.villagersOk + (inst.villagersOk ? "" : " (" + inst.failReason + ")") + ", sahnede figür " + figuresLeft + ", PeopleAnimator " + animatorsLeft + ", figür kökü " + (friendRootGone ? "yok" : "DURUYOR") +
            ", ilk kurulumda silinen " + first.friendPeopleRemoved + " / " + friendCount + ", ikincide silinen " + inst.friendPeopleRemoved + ", nokta " + inst.layoutPoints + " (" + (inst.layoutFromBaked ? "pişmiş veri" : "sahne figürleri") + ")" +
            (string.IsNullOrEmpty(first.bakeNote) ? "" : ", " + first.bakeNote));
        int total = roster.groups.Sum(g => g.members.Count), G = roster.groups.Count;
        bool sizes = roster.groups.All(g => g.members.Count >= FloodSliceLayout.GroupSizeMin && g.members.Count <= FloodSliceLayout.GroupSizeMax);
        Check("S2 kurtarılacak köylü == 20; grup sayısı ∈ [6, 7] (8..10 UYARI; < 6 ya da > 10 FAIL); her grup 2 ≤ n ≤ 4",
            total == FloodSliceLayout.RescuePeople && roster.Rescuables.Count == total && G >= FloodSliceLayout.RescueGroupsMin && G <= FloodSliceLayout.RescueGroupsWarnMax && sizes,
            total + " köylü, " + G + " grup, kişi: " + string.Join("/", roster.groups.Select(g => g.members.Count.ToString(Inv))));
        if (G > FloodSliceLayout.RescueGroupsMax && G <= FloodSliceLayout.RescueGroupsWarnMax) Warn("S2 grup sayısı " + G + " hedef aralığın (6-7) üstünde", "plan raporuna bak");
        bool noDup = roster.groups.All(g => g.members.Select(m => m.variant).Distinct().Count() == g.members.Count);
        var counts = new Dictionary<string, int>();
        for (int i = 0; i < FloodSliceLayout.VillagerVariantCount; i++) counts[FloodSliceLayout.VillagerVariant(i)] = 0;
        bool known = true;
        foreach (var g in roster.groups) foreach (var m in g.members) { if (m.variant != null && counts.ContainsKey(m.variant)) counts[m.variant]++; else known = false; }
        Check("S2 aynı grupta aynı varyant yok; 12 varyantın her biri ≥ 1", noDup && known && counts.Values.All(n => n >= 1), string.Join(", ", counts.Select(kv => kv.Key + "×" + kv.Value)));
        float minGroup = float.PositiveInfinity, minDecor = float.PositiveInfinity;
        foreach (var g in roster.groups)
            for (int i = 0; i < g.members.Count; i++)
                for (int j = i + 1; j < g.members.Count; j++) minGroup = Mathf.Min(minGroup, HDist(g.members[i].transform.position, g.members[j].transform.position));
        for (int i = 0; i < roster.decor.Count; i++)
            for (int j = i + 1; j < roster.decor.Count; j++) minDecor = Mathf.Min(minDecor, HDist(roster.decor[i].transform.position, roster.decor[j].transform.position));
        Check("S2 aynı gruptaki kökler arası yatay ≥ 0.7 m, dekor kökleri arası ≥ 0.8 m", minGroup >= FloodSliceLayout.SpotMinSpacing && minDecor >= FloodSliceLayout.DecorMinSpacing,
            "grup içi en küçük " + Fm(minGroup) + " m, dekor en küçük " + Fm(minDecor) + " m");
        int badGround = 0, badCapsule = 0, activeColliders = 0, all = 0; float worstDy = 0f;
        foreach (var v in roster.groups.SelectMany(g => g.members).Concat(roster.decor))
        {
            all++;
            Vector3 p = v.transform.position;
            float bd = float.PositiveInfinity, hy = float.NaN;
            foreach (var h in Physics.RaycastAll(p + Vector3.up * 0.5f, Vector3.down, 2f, ~0, QueryTriggerInteraction.Ignore))
                if (h.distance < bd && (UnderName(h.collider, "Arazi") || UnderName(h.collider, "Yapilar"))) { bd = h.distance; hy = h.point.y; }
            float dy = float.IsNaN(hy) ? float.PositiveInfinity : Mathf.Abs(hy - p.y);
            if (!float.IsInfinity(dy)) worstDy = Mathf.Max(worstDy, dy);
            if (!(dy <= 0.05f)) badGround++;
            foreach (var c in Physics.OverlapCapsule(p + Vector3.up * 0.35f, p + Vector3.up * 1.25f, 0.22f, ~0, QueryTriggerInteraction.Ignore))
                if (UnderName(c, "Yapilar")) { badCapsule++; break; }
            activeColliders += v.GetComponentsInChildren<Collider>(true).Count(c => c.enabled);
        }
        Check("S2 her köylü: 0.5 m yukarıdan Raycast Arazi/Yapilar'a kök y ± 0.05; kapsül (r 0.22) Yapilar'a değmez; köylülerde etkin collider 0",
            all == total + roster.decor.Count && badGround == 0 && badCapsule == 0 && activeColliders == 0,
            all + " köylü, zemini tutmayan " + badGround + ", kapsülü değen " + badCapsule + ", en büyük |Δy| " + F3(worstDy) + " m, etkin collider " + activeColliders);
        bool dockOk = true; float minDockDepth = float.PositiveInfinity, maxFlow = 0f, maxDockCenter = 0f, maxDockDist = 0f; int shallow = 0; bool sorted = true, centerOk = true;
        for (int gi = 0; gi < roster.groups.Count; gi++)
        {
            var g = roster.groups[gi];
            float depth = Valley.Depth(g.dockPoint.x, g.dockPoint.z), flow = Valley.Flow(g.dockPoint.x, g.dockPoint.z).magnitude;
            float dc = HDist(g.dockPoint, g.center), dm = HDist(g.dockPoint, director.mooringPoint);
            minDockDepth = Mathf.Min(minDockDepth, depth); maxFlow = Mathf.Max(maxFlow, flow); maxDockCenter = Mathf.Max(maxDockCenter, dc); maxDockDist = Mathf.Max(maxDockDist, dm);
            if (depth < 1.0f) shallow++;
            if (depth < 0.7f || flow > 1.5f || dc > DockCenterMax || dm > FloodSliceLayout.DockDistanceMax || Mathf.Abs(dm - g.dockDistance) > 1e-2f) dockOk = false;
            if (gi > 0 && roster.groups[gi - 1].dockDistance > g.dockDistance) sorted = false;
            Vector3 mean = Vector3.zero; float topY = float.NegativeInfinity;
            foreach (var m in g.members) { mean += m.transform.position; topY = Mathf.Max(topY, m.transform.position.y); }
            mean = mean / g.members.Count + Vector3.up * 1.1f;
            if (Vector3.Distance(mean, g.center) > 1e-3f || Mathf.Abs(topY - g.top.y) > 1e-3f) centerOk = false;
        }
        Check("S2 her grup: dockPoint Depth ≥ 1.0 (ya da gerekçeli 0.7), |Flow| ≤ 1.5, |dock − center|_xz ≤ 12 m, dockDistance ≤ 400 ve artan; center/top üyelerden",
            dockOk && sorted && centerOk,
            "en sığ " + F2(minDockDepth) + " m, en hızlı akıntı " + F2(maxFlow) + " m/s, en büyük dock-merkez " + F1(maxDockCenter) + " m (sınır " + F1(DockCenterMax) + "), en uzak " + F0(maxDockDist) +
            " m, sıralı " + sorted + ", center/top tutarlı " + centerOk + ", 1.0'dan sığ " + shallow);
        if (shallow > 0) Warn("S2 " + shallow + " grupta yanaşma derinliği < 1.0 (0.7 ile kabul)", "plan raporunda minDerinlik sütunu");
        int needV = FloodSliceLayout.VisibleGroupsMin(G), visPlaced = 0;
        foreach (var g in roster.groups)
            if (FloodVillagerPlacer.VisibleFromShore(g.members.Select(m => m.transform.position).ToList(), player != null ? seat.player.transform : null, out _)) visPlaced++;
        Check("S2 görünür grup ≥ VisibleGroupsMin(G)", inst.visibleGroups >= needV && roster.groups.Count(g => g.visibleFromShore) == inst.visibleGroups,
            "görünür " + inst.visibleGroups + " / " + G + ", gereken " + needV + "; yerleşmiş köylülerle yeniden ölçüm " + visPlaced);
        if (visPlaced < needV) Warn("S2 yerleşmiş köylülerle görünür grup " + visPlaced + " < " + needV, "plan aday noktalarının tamamıyla " + inst.visibleGroups);
        float decorMaxDepth = float.NegativeInfinity;
        foreach (var d in roster.decor) decorMaxDepth = Mathf.Max(decorMaxDepth, Valley.Depth(d.transform.position.x, d.transform.position.z));
        Check("S2 dekor 5..6, hepsi Depth ≤ −0.5, decor true", roster.decor.Count >= FloodSliceLayout.DecorPeopleMin && roster.decor.Count <= FloodSliceLayout.DecorPeopleMax && decorMaxDepth <= -0.5f && roster.decor.All(d => d.decor),
            roster.decor.Count + " dekor, en büyük Depth " + Fm(decorMaxDepth));
        Check("S2 sahnedeki Patient sayısı kurulumdan önce ve sonra aynı", patientsBefore == patientsAfter, patientsBefore + " → " + patientsAfter);

        // ---- S2 yön ve yapı açıklığı (cila) ----
        float maxFace = 0f, maxDecorFace = 0f; string worstFace = "-";
        var faceRows = new List<string>();
        for (int gi = 0; gi < roster.groups.Count; gi++)
        {
            var g = roster.groups[gi]; float gMax = 0f;
            foreach (var m in g.members)
            {
                float a = FacingError(m.transform, g.dockPoint);
                gMax = Mathf.Max(gMax, a);
                if (a > maxFace) { maxFace = a; worstFace = "sıra " + (gi + 1) + " key " + g.key + " " + m.variant; }
            }
            faceRows.Add((gi + 1) + "/key" + g.key + " " + F1(gMax) + "°");
        }
        foreach (var d in roster.decor) maxDecorFace = Mathf.Max(maxDecorFace, FacingError(d.transform, director.mooringPoint));
        Check("S2 her kurtarılacak köylü grubunun yanaşma noktasına dönük (ileri yön ile yatay yön arası ≤ 20°); dekor demire (suya/iskeleye) ≤ 20°",
            total > 0 && maxFace <= 20f && maxDecorFace <= 20f,
            "en büyük " + F2(maxFace) + "° (" + worstFace + "), dekor en büyük " + F2(maxDecorFace) + "° | grup başı en büyük: " + string.Join(", ", faceRows));
        int badClear = 0, nClear = 0; float minClear = float.PositiveInfinity, minDecorClear = float.PositiveInfinity; string worstClear = "-";
        var clearRows = new List<string>();
        for (int gi = 0; gi < roster.groups.Count; gi++)
        {
            var g = roster.groups[gi]; var vals = new List<string>();
            foreach (var m in g.members)
            {
                nClear++;
                Vector3 p = m.transform.position;
                float cl = Mathf.Min(FloodVillagerPlacer.StructureClearance(p), RayClearance(p));
                vals.Add(F2(cl));
                if (cl < minClear) { minClear = cl; worstClear = "sıra " + (gi + 1) + " key " + g.key + " " + m.variant; }
                if (cl < FloodVillagerPlacer.StructureClearanceMin) badClear++;
            }
            clearRows.Add((gi + 1) + "/key" + g.key + " (" + g.spotLabel + "): " + string.Join(" ", vals));
        }
        foreach (var d in roster.decor)
        {
            nClear++;
            float cl = Mathf.Min(FloodVillagerPlacer.StructureClearance(d.transform.position), RayClearance(d.transform.position));
            minDecorClear = Mathf.Min(minDecorClear, cl);
            if (cl < FloodVillagerPlacer.StructureClearanceMin) badClear++;
        }
        Check("S2 her köylü: kökten en yakın statik collider'a (korkuluk, sütun, duvar) yatay açıklık ≥ 0.30 m (kapsül + yatay ışın ölçümünün küçüğü)",
            nClear == total + roster.decor.Count && badClear == 0,
            nClear + " köylü, tutmayan " + badClear + ", kurtarılacak en küçük " + Fm(minClear) + " m (" + worstClear + "), dekor en küçük " + Fm(minDecorClear) + " m | " + string.Join("; ", clearRows));
        return true;
    }

    /// Kökün ileri yönü ile target'a yatay yön arası açı (derece).
    private static float FacingError(Transform t, Vector3 target)
    {
        Vector3 to = target - t.position; to.y = 0f;
        Vector3 f = t.forward; f.y = 0f;
        if (to.sqrMagnitude < 1e-8f || f.sqrMagnitude < 1e-8f) return 0f;
        return Vector3.Angle(f, to);
    }

    /// Bağımsız açıklık ölçümü: kök ekseninden 0.60..1.90 m yükseklikte (0.1 m adım) 36 yöne 1 m yatay ışın; statik collider'a en kısa isabet.
    /// Eksen (0.30..1.90 m) bir collider'ın içindeyse 0.
    private static float RayClearance(Vector3 root)
    {
        float best = 1f;
        foreach (var c in Physics.OverlapCapsule(root + Vector3.up * 0.30f, root + Vector3.up * 1.90f, 0.01f, ~0, QueryTriggerInteraction.Ignore))
            if (FloodVillagerPlacer.IsStaticObstacle(c)) return 0f;
        for (int h = 0; h <= 13; h++)
        {
            Vector3 o = root + Vector3.up * (0.60f + 0.1f * h);
            for (int a = 0; a < 36; a++)
            {
                float th = a * 10f * Mathf.Deg2Rad;
                foreach (var hit in Physics.RaycastAll(o, new Vector3(Mathf.Sin(th), 0f, Mathf.Cos(th)), 1f, ~0, QueryTriggerInteraction.Ignore))
                    if (hit.distance < best && FloodVillagerPlacer.IsStaticObstacle(hit.collider)) best = hit.distance;
            }
        }
        return best;
    }

    // ================================================================== S14 kurulumu (başarısızlık yolu)

    private static bool SetupFail()
    {
        Line("---- S14 başarısızlık yolu (köylü adımı başarısız sayılır) ----");
        var scene = EditorSceneManager.OpenScene(SVBuild.ScenePath, OpenSceneMode.Single);
        var player = UnityEngine.Object.FindAnyObjectByType<ThirdPersonPlayer>(FindObjectsInactive.Include);
        var orbit = UnityEngine.Object.FindAnyObjectByType<OrbitCamera>(FindObjectsInactive.Include);
        if (player == null || orbit == null) { Fail("S14 kurulum: oyuncu / kamera", ""); return false; }
        // Kaydedilmiş sahnede figürler silinmiştir (başarılı kurulum). Önce o durumdaki başarısızlık raporu denetlenir; sonra "figürlü"
        // ön koşul (harita yeni üretilmiş makine) pişmiş noktalardan üretilen görünmez dublör kökle kurulur (FloodFriendPoints.CreateStandIn).
        int figuresBefore = FloodVillagerPlacer.CountFriendFigures(scene, out _);
        bool standIn = false;
        if (figuresBefore == 0)
        {
            var bare = FloodSliceInstaller.Install(scene, player, orbit, true);
            Check("S14 figürsüz sahnede Install(simulateVillagerFailure) → villagersOk false, rapor \"HATA\" ve \"sahnede arkadaş figürü YOK\" içerir, figür üretilmez",
                !bare.villagersOk && bare.report != null && bare.report.Contains("HATA") && bare.report.Contains("sahnede arkadaş figürü YOK") && bare.friendPeopleLeft == 0 && bare.friendPeopleRemoved == 0 &&
                FloodVillagerPlacer.CountFriendFigures(scene, out int bareAnimators) == 0 && bareAnimators == 0,
                "villagersOk " + bare.villagersOk + ", sahnede figür " + bare.friendPeopleLeft);
            var baked = FloodFriendPoints.Load(out string bakedError);
            if (baked == null) { Fail("S14 figür dublörü: pişmiş veri", bakedError); return false; }
            FloodFriendPoints.CreateStandIn(scene, baked);
            standIn = true;
            figuresBefore = FloodVillagerPlacer.CountFriendFigures(scene, out _);
            Line("S14 ön koşul: sahnede figür yoktu; pişmiş veriden " + figuresBefore + " noktalı figür dublörü kuruldu (" + FloodFriendPoints.StandInNote + "; yalnız geçici kopyaya kaydedilir)");
        }
        var res = FloodSliceInstaller.Install(scene, player, orbit, true);
        FloodVillagerPlacer.ReadFriendPeople(scene, out GameObject friendRoot);
        var director = res.director != null ? res.director.GetComponent<FloodRescueDirector>() : null;
        Check("S14 Install(simulateVillagerFailure) → villagersOk false, rapor \"HATA\" içerir, figür kökü açık ve figürler SİLİNMEDİ, Flood_Koyluler yok, bot ve Flood_Kurtarma var, director.roster null",
            !res.villagersOk && res.report != null && res.report.Contains("HATA") && friendRoot != null && friendRoot.activeInHierarchy && RootCount(scene, FloodSliceLayout.VillagersRootName) == 0 && res.villagers == null &&
            RootCount(scene, FloodBoatSpec.RootName) == 1 && RootCount(scene, FloodSliceInstaller.DirectorName) == 1 && director != null && director.roster == null &&
            res.friendPeopleRemoved == 0 && figuresBefore > 0 && res.friendPeopleLeft == figuresBefore,
            "villagersOk " + res.villagersOk + ", failReason '" + res.failReason + "', figür kökü " + (friendRoot != null ? (friendRoot.activeInHierarchy ? "açık" : "KAPALI") : "yok") + (standIn ? " (" + FloodFriendPoints.StandInNote + ")" : "") +
            ", figür " + res.friendPeopleLeft + " / " + figuresBefore + ", silinen " + res.friendPeopleRemoved + ", köylü kökü " +
            RootCount(scene, FloodSliceLayout.VillagersRootName) + ", bot " + RootCount(scene, FloodBoatSpec.RootName) + ", yönetici " + RootCount(scene, FloodSliceInstaller.DirectorName));
        foreach (string l in (res.report ?? "").Split('\n')) if (l.StartsWith("HATA", StringComparison.Ordinal)) Line("  " + l);
        if (!EditorSceneManager.SaveScene(scene, FailCopyPath, true)) { Fail("S14 kopya kaydı", FailCopyPath); return false; }
        EditorSceneManager.OpenScene(FailCopyPath, OpenSceneMode.Single);
        return true;
    }

    // ================================================================== Play adım makinesi

    private static void OnPlayMode(PlayModeStateChange state)
    {
        if (!running) return;
        if (state == PlayModeStateChange.EnteredPlayMode)
        {
            lastFrame = -1;
            try
            {
                Line("---- Tur " + round + ": Play (kare " + Time.frameCount + ") ----");
                scenario = round == 1 ? Round1() : round == 2 ? Round2() : Round3();
            }
            catch (Exception e) { Fail("Play başlangıcı istisna", e.ToString()); EndPlay(); }
        }
        else if (state == PlayModeStateChange.ExitingPlayMode)
        {
            if (!finishing) { Fail("Play doğrulama bitmeden durdu", "tur " + round); finishing = true; }
            scenario = null;
        }
        else if (state == PlayModeStateChange.EnteredEditMode)
        {
            if (finishing && scenarioCompleted && round < 3)
            {
                round++; finishing = false; scenarioCompleted = false;
                SessionState.SetInt(RoundKey, round);
                EditorApplication.delayCall += () =>
                {
                    if (!running) return;
                    try
                    {
                        if (round == 3 && !SetupFail()) { Complete(); return; }
                        enterStarted = EditorApplication.timeSinceStartup;
                        EditorApplication.EnterPlaymode();
                    }
                    catch (Exception e) { Fail("tur " + round + " hazırlığı istisna", e.ToString()); Complete(); }
                };
            }
            else Complete();
        }
    }

    private static void Tick()
    {
        if (!running) return;
        if (!EditorApplication.isPlaying)
        {
            if (!finishing && round > 0 && EditorApplication.timeSinceStartup - enterStarted > 300.0)
            {
                Fail("Play moduna girilemedi", "300 sn zaman aşımı (tur " + round + ")");
                Complete();
            }
            return;
        }
        if (finishing || scenario == null) return;
        if (Time.frameCount == lastFrame) return;   // oyun karesi başına bir adım
        lastFrame = Time.frameCount;
        try
        {
            if (EditorApplication.timeSinceStartup - enterStarted > 1500.0) throw new TimeoutException("Play 1500 sn'yi aştı (tur " + round + ")");
            if (!scenario.MoveNext()) { scenarioCompleted = true; EndPlay(); }
        }
        catch (Exception e) { Fail("Play istisna (tur " + round + ")", e.ToString()); scenarioCompleted = false; EndPlay(); }
    }

    private static void EndPlay()
    {
        if (finishing) return;
        finishing = true;
        scenario = null;
        EditorApplication.ExitPlaymode();
    }

    private static IEnumerable Wait(float seconds)
    {
        float t = Time.time;
        while (Time.time - t < seconds) yield return null;
    }

    private static Quaternion FaceTo(Vector3 from, Vector3 to)
    {
        Vector3 d = to - from; d.y = 0f;
        return d.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(d.normalized, Vector3.up) : Quaternion.identity;
    }

    // ================================================================== görüntü

    private static void Shoot(string name, Vector3 pos, Vector3 look, float fov, int w = 1280, int h = 720)
    {
        if (!graphics) return;
        var go = new GameObject("FloodRescueVerify_Kamera");
        try
        {
            var cam = go.AddComponent<Camera>();
            cam.nearClipPlane = 0.1f; cam.farClipPlane = 900f; cam.fieldOfView = fov;
            go.transform.position = pos;
            go.transform.rotation = Quaternion.LookRotation(look - pos, Vector3.up);
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = rt;
            cam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            Directory.CreateDirectory(OutDir);
            string path = OutDir + "/" + name + ".png";
            File.WriteAllBytes(path, tex.EncodeToPNG());
            shotPaths.Add(path);
            cam.targetTexture = null;
            UnityEngine.Object.Destroy(tex);
            rt.Release();
            UnityEngine.Object.Destroy(rt);
        }
        catch (Exception e) { Warn("görüntü alınamadı: " + name, e.Message); }
        finally { UnityEngine.Object.Destroy(go); }
    }

    // ================================================================== tur 1

    private sealed class Ctx
    {
        public SelVadisiMission mission; public FloodRescueDirector director; public FloodInteraction hakem; public FloodBoatSeat seat; public FloodPassengers pax;
        public FloodVillagerRoster roster; public FloodBoat boat; public ThirdPersonPlayer player;
    }

    private sealed class Trip
    {
        public int group, k;
        public float loadSeenAt = -1f, loadSeconds = -1f, loadDrift, unloadSeenAt = -1f, unloadSeconds = -1f, minClear = float.PositiveInfinity, maxDropErr, massErr = float.NaN;
        public string loadHint = "", unloadHint = "";
        public bool modeDriven, seatedOk, benchOk, mooringRestored, canExitAtDock, deliveredOk, unloadModeDriven, distinctDrops;
        // cila: yükleme/indirme süresince gerçek demir sabit, yanaşmada aktarım sürerken CanExit false, sıkı tutma görüldü
        public bool moorMovedLoad, moorMovedUnload, canExitDuringLoad;
        public int loadBusyFrames, loadFirmFrames;
        public int deliveredBefore, deliveredAfter, aboardAfter;
        public List<FloodVillager> people = new List<FloodVillager>();
        public bool LoadOk { get { return loadSeenAt >= 0f && loadSeenAt <= 0.2f && k > 0 && loadSeconds >= 0f && loadSeconds <= 0.6f * k + 2.5f && modeDriven && seatedOk && benchOk && loadDrift <= 1.0f && massErr <= 1e-3f && mooringRestored && !canExitAtDock &&
                                      !moorMovedLoad && !canExitDuringLoad && loadBusyFrames > 0 && loadFirmFrames > 0; } }
        public bool UnloadOk { get { return unloadSeenAt >= 0f && unloadSeenAt <= 0.2f && unloadSeconds >= 0f && unloadSeconds <= 0.5f * k + 3f && deliveredAfter == deliveredBefore + k && aboardAfter == 0 && deliveredOk && maxDropErr <= 0.05f && minClear >= 0.05f && distinctDrops && unloadModeDriven && !moorMovedUnload; } }
        public string LoadDetail()
        {
            return "Load " + (loadSeenAt >= 0f ? F3(loadSeenAt) + " sn'de" : "görülmedi") + ", ipucu '" + loadHint + "', k " + k + ", süre " + F2(loadSeconds) + " sn (sınır " + F1(0.6f * k + 2.5f) + "), bot sapması " + F2(loadDrift) +
                   " m, mod Driven " + modeDriven + ", Seated/yuvada " + seatedOk + ", önce binen oturakta " + benchOk + ", kütle hatası " + massErr.ToString("E1", Inv) + ", demir sabit (sonra) " + mooringRestored + ", yanaşmada CanExit " + canExitAtDock +
                   ", aktarımda demir oynadı " + moorMovedLoad + ", aktarımda CanExit true görüldü " + canExitDuringLoad + " (" + loadBusyFrames + " meşgul kare, " + loadFirmFrames + " sıkı tutma karesi)";
        }
        public string UnloadDetail()
        {
            return "Unload " + (unloadSeenAt >= 0f ? F3(unloadSeenAt) + " sn'de" : "görülmedi") + ", ipucu '" + unloadHint + "', süre " + F2(unloadSeconds) + " sn (sınır " + F1(0.5f * k + 3f) + "), Delivered " + deliveredBefore + " → " + deliveredAfter +
                   ", Aboard " + aboardAfter + ", noktaya en büyük sapma " + F3(maxDropErr) + " m, ayrı nokta " + distinctDrops + ", uçuşta en küçük yer açıklığı " + Fm(minClear) + " m, Pose Delivered " + deliveredOk + ", sonra mod Driven " + unloadModeDriven +
                   ", indirmede demir oynadı " + moorMovedUnload;
        }
    }

    private static IEnumerable PlaceAndWaitLoad(Ctx c, Trip trip, Vector3 point, float yaw)
    {
        c.seat.SetTestInput(false);
        c.boat.PlaceOnWater(point, yaw);
        trip.loadSeenAt = -1f; trip.loadHint = "";
        float t0 = Time.time;
        while (Time.time - t0 < 1.5f)
        {
            yield return null;
            if (c.hakem.Current == FloodInteraction.FloodAction.Load) { trip.loadSeenAt = Time.time - t0; trip.loadHint = c.hakem.Hint; break; }
        }
    }

    private static IEnumerable PressLoad(Ctx c, Trip trip)
    {
        if (!c.director.CanLoad(out int want)) yield break;
        trip.k = want;
        Vector3 hold = c.boat.transform.position;
        c.hakem.PressForTest();
        float t0 = Time.time, limit = 0.6f * want + 2.5f;
        while (Time.time - t0 < limit + 5f)
        {
            yield return null;
            trip.loadDrift = Mathf.Max(trip.loadDrift, HDist(c.boat.transform.position, hold));
            if (Vector3.Distance(c.boat.MooringPoint, c.director.mooringPoint) > 1e-3f || Mathf.Abs(Mathf.DeltaAngle(c.boat.MooringYawDeg, c.director.mooringYawDeg)) > 1e-3f) trip.moorMovedLoad = true;
            if (c.director.Busy)
            {
                trip.loadBusyFrames++;
                if (c.boat.MooringFirm) trip.loadFirmFrames++;
                if (c.seat.CanExit(out _)) trip.canExitDuringLoad = true;
            }
            if (c.pax.Count == want && !c.pax.Busy) { trip.loadSeconds = Time.time - t0; break; }
        }
        yield return null;
        yield return null;
        trip.modeDriven = c.boat.Mode == BoatMode.Driven && !c.director.Busy;
        trip.people = c.pax.Aboard.OfType<FloodVillager>().ToList();
        trip.seatedOk = trip.people.Count == want;
        float mass = 0f;
        foreach (var v in trip.people)
        {
            int s = c.pax.SlotOf(v);
            mass += v.Mass;
            if (v.Pose != RescuePose.Seated || s < 0 || v.Slot != s || v.transform.parent != c.boat.PassengerSlot(s) || v.transform.localPosition.magnitude > 1e-4f) trip.seatedOk = false;
        }
        // BoardOrder'ı en küçük iki kişi (eşitlikte grup üye sırası) oturak yuvalarında
        var g = c.roster.groups[trip.group];
        var order = trip.people.OrderBy(v => v.BoardOrder).ThenBy(v => g.members.IndexOf(v)).ToList();
        trip.benchOk = true;
        for (int i = 0; i < order.Count && i < 2; i++)
        {
            int s = c.pax.SlotOf(order[i]);
            if (FloodBoatSpec.SlotEnabled(0) && FloodBoatSpec.SlotEnabled(1) && !(s >= 0 && FloodBoatSpec.SlotOnBench[s])) trip.benchOk = false;
        }
        trip.massErr = Mathf.Abs(c.boat.Body.mass - (c.boat.hullMass + c.seat.driverMass + mass));
        trip.mooringRestored = Vector3.Distance(c.boat.MooringPoint, c.director.mooringPoint) <= 1e-3f;
        trip.canExitAtDock = c.seat.CanExit(out _);
    }

    private static IEnumerable Unload(Ctx c, Trip trip)
    {
        c.seat.SetTestInput(false);
        c.boat.PlaceOnWater(c.director.mooringPoint, c.director.mooringYawDeg);
        float t0 = Time.time;
        while (Time.time - t0 < 1.5f)
        {
            yield return null;
            if (c.hakem.Current == FloodInteraction.FloodAction.Unload) { trip.unloadSeenAt = Time.time - t0; trip.unloadHint = c.hakem.Hint; break; }
        }
        var people = c.pax.Aboard.OfType<FloodVillager>().ToList();
        int k = people.Count;
        trip.deliveredBefore = c.director.Delivered;
        c.hakem.PressForTest();
        t0 = Time.time;
        while (Time.time - t0 < 0.5f * k + 3f + 5f)
        {
            yield return null;
            if (Vector3.Distance(c.boat.MooringPoint, c.director.mooringPoint) > 1e-3f || Mathf.Abs(Mathf.DeltaAngle(c.boat.MooringYawDeg, c.director.mooringYawDeg)) > 1e-3f) trip.moorMovedUnload = true;
            foreach (var v in people)
            {
                if (v.Pose != RescuePose.Transfer) continue;
                Vector3 p = v.transform.position;
                float hd = float.PositiveInfinity;
                foreach (var d in c.director.dropPoints) hd = Mathf.Min(hd, HDist(p, d.position));
                if (hd > 0.05f) trip.minClear = Mathf.Min(trip.minClear, p.y - Valley.TerrainHeight(p.x, p.z));   // iniş noktasına oturma anı hariç (≤ 0.05 m)
            }
            if (c.director.Delivered == trip.deliveredBefore + k && c.director.Aboard == 0 && !c.pax.Busy) { trip.unloadSeconds = Time.time - t0; break; }
        }
        yield return null;
        yield return null;
        trip.deliveredAfter = c.director.Delivered;
        trip.aboardAfter = c.director.Aboard;
        trip.unloadModeDriven = !c.director.Busy && (c.boat.Mode == BoatMode.Driven || c.director.AutoMoored) && Vector3.Distance(c.boat.MooringPoint, c.director.mooringPoint) <= 1e-3f;
        trip.deliveredOk = true;
        var used = new HashSet<int>();
        foreach (var v in people)
        {
            if (v.Pose != RescuePose.Delivered) trip.deliveredOk = false;
            float bd = float.PositiveInfinity; int bi = -1;
            for (int i = 0; i < c.director.dropPoints.Length; i++)
            {
                float d = Vector3.Distance(v.transform.position, c.director.dropPoints[i].position);
                if (d < bd) { bd = d; bi = i; }
            }
            trip.maxDropErr = Mathf.Max(trip.maxDropErr, bd);
            used.Add(bi);
        }
        trip.distinctDrops = used.Count == people.Count;
    }

    private static IEnumerator Round1()
    {
        yield return null;
        var c = new Ctx { mission = SelVadisiMission.Instance, director = UnityEngine.Object.FindAnyObjectByType<FloodRescueDirector>(), hakem = UnityEngine.Object.FindAnyObjectByType<FloodInteraction>() };
        if (c.mission == null || c.director == null || c.hakem == null) throw new InvalidOperationException("Görev / yönetici / hakem hazır değil.");
        c.seat = c.director.seat; c.pax = c.director.passengers; c.roster = c.director.roster; c.boat = c.director.boat; c.player = c.seat.player;
        var mission = c.mission; var director = c.director; var hakem = c.hakem; var seat = c.seat; var pax = c.pax; var roster = c.roster; var boat = c.boat; var player = c.player;
        var pi = player.GetComponent<PlayerInteraction>();
        var reader = player.GetComponent<PlayerInputReader>();
        var cc = player.GetComponent<CharacterController>();
        oldInteraction = FloodLink.Interaction; oldProgress = FloodLink.Progress; oldPeople = FloodLink.People;
        Vector3 moor = director.mooringPoint; float moorYaw = director.mooringYawDeg;
        Vector3 spot = seat.boardingSpot.position;
        float playT0 = Time.time, maxMoorDev = 0f;
        int water0 = mission.WaterRespawns;
        int G = roster.groups.Count;

        Check("Play başlangıcı: FloodLink.Interaction / Progress / People sahnedeki bileşenler; görev grupları köylülerden (" + mission.GroupCount + " grup); hedef = roster.groups[0]; bildirim NoticeStart",
            ReferenceEquals(FloodLink.Interaction, hakem) && ReferenceEquals(FloodLink.Progress, director) && ReferenceEquals(FloodLink.People, roster) && mission.GroupsFromRescuables && mission.GroupCount == G &&
            director.HasTarget && director.TargetIndex == 0 && director.TargetCount == FloodSliceLayout.RescuePeople && director.Delivered == 0 && GameNotice.LastMessage == FloodRescueDirector.NoticeStart,
            "GroupsFromRescuables " + mission.GroupsFromRescuables + ", hedef indeks " + director.TargetIndex + " (" + director.TargetLabel + "), TargetCount " + director.TargetCount + ", bildirim '" + GameNotice.LastMessage + "'");

        // ---- görüntüler: her grup yakından (animasyon otursun diye 2 sn sonra) ----
        foreach (var w in Wait(2f)) { maxMoorDev = Mathf.Max(maxMoorDev, HDist(boat.transform.position, moor)); yield return null; }
        for (int gi = 0; gi < G; gi++)
        {
            var g = roster.groups[gi];
            Vector3 dir = g.dockPoint - g.center; dir.y = 0f; dir.Normalize();
            Shoot("kurtarma_grup_" + (gi + 1) + "_key" + g.key, g.center + dir * 5.5f + Vector3.up * 1.2f, g.center - Vector3.up * 0.35f, 50f, 1024, 576);
            Shoot("kurtarma_grup_" + (gi + 1) + "_iskeleden", g.dockPoint + dir * 1.5f + Vector3.up * (g.center.y - g.dockPoint.y + 1.6f), g.center - Vector3.up * 0.3f, 30f, 1024, 576);
            if (g.spotLabel == "Balkon")
            {
                // balkon yakın plan: korkuluk ile kol/gövde arası (önden ve yandan)
                Vector3 side = new Vector3(-dir.z, 0f, dir.x);
                Shoot("kurtarma_balkon_yakin_" + (gi + 1) + "_key" + g.key, g.center + dir * 2.8f + Vector3.up * 0.4f, g.center - Vector3.up * 0.2f, 50f, 1024, 576);
                Shoot("kurtarma_balkon_yakin_yan_" + (gi + 1) + "_key" + g.key, g.center + dir * 1.6f + side * 2.4f + Vector3.up * 0.5f, g.center - Vector3.up * 0.2f, 55f, 1024, 576);
            }
        }
        if (roster.decor.Count > 0)
        {
            Vector3 dm = Vector3.zero; foreach (var d in roster.decor) dm += d.transform.position; dm /= roster.decor.Count;
            Shoot("kurtarma_dekor", dm + new Vector3(7f, 3.2f, 6f), dm + Vector3.up * 0.9f, 55f);
        }

        for (int i = 0; i < 5; i++) yield return null;   // görüntü almanın uzattığı kareler ölçüme karışmasın
        // ---- S3: E hakemi yaya ----
        player.Teleport(spot, FaceTo(spot, boat.transform.position));
        float t = Time.time, boardSeenAt = -1f; string hintAt = "", piHintAt = null, missionHintAt = "";
        while (Time.time - t < 2f)
        {
            yield return null;
            maxMoorDev = Mathf.Max(maxMoorDev, HDist(boat.transform.position, moor));
            if (boardSeenAt < 0f && hakem.Current == FloodInteraction.FloodAction.Board)
            {
                boardSeenAt = Time.time - t; hintAt = hakem.Hint; piHintAt = pi != null ? pi.CurrentHint : null;
                yield return null;   // görev (−40) aynı karede hakemden (−60) sonra okur; bir kare sonra kesin
                missionHintAt = mission.Hint;
            }
        }
        Check("S3 biniş noktasında (yüz bota) 0.3 sn içinde Current == Board, Hint \"E: Bota bin\", PlayerInteraction.CurrentHint == \"\", mission.Hint == \"E: Bota bin\"",
            boardSeenAt >= 0f && boardSeenAt <= 0.3f && hintAt == FloodRescueDirector.HintBoard && pi != null && string.IsNullOrEmpty(piHintAt) && missionHintAt == FloodRescueDirector.HintBoard && hakem.HasAction && FloodLink.OwnsInteract,
            "Board " + (boardSeenAt >= 0f ? F3(boardSeenAt) + " sn'de" : "olmadı") + ", ipucu '" + hintAt + "', PlayerInteraction '" + piHintAt + "', görev '" + missionHintAt + "'");
        Check("S3 biniş noktasında 2 sn WaterRespawns değişmez", mission.WaterRespawns == water0, water0 + " → " + mission.WaterRespawns);

        // ---- S1 (Play): demirli bot 10 sn ----
        while (Time.time - playT0 < 10f) { maxMoorDev = Mathf.Max(maxMoorDev, HDist(boat.transform.position, moor)); yield return null; }
        Check("S1 Play'de demirli bot 10 sn'de demirden ≤ 0.3 m", maxMoorDev <= 0.3f && boat.Mode == BoatMode.Moored, "en büyük sapma " + F3(maxMoorDev) + " m, " + F1(Time.time - playT0) + " sn");

        // ---- S4: biniş ----
        var wasBehaviours = player.GetComponents<Behaviour>().Where(b => b.enabled).ToList();
        var wasColliders = player.GetComponentsInChildren<Collider>().Where(x => x.enabled).ToList();
        int presses0 = reader != null ? reader.InteractPresses : -1, reported0 = mission.Reported;
        hakem.PressForTest();
        int pressFrame = Time.frameCount, aboardFrame = -1, consumedAtAboard = -2;
        t = Time.time;
        while (Time.time - t < 1f)
        {
            yield return null;
            if (seat.PlayerAboard) { aboardFrame = Time.frameCount; consumedAtAboard = hakem.ConsumedFrame; break; }
        }
        float seatErr = boat.DriverSeat != null ? Vector3.Distance(player.transform.position, boat.DriverSeat.position) : float.NaN;
        Check("S4 PressForTest → oyuncu koltukta (kök DriverSeat'e ≤ 0.01 m), ConsumedFrame o kare, FloodLink.PlayerAboard, Payload 80",
            aboardFrame >= 0 && seatErr <= 0.01f && consumedAtAboard == aboardFrame && FloodLink.PlayerAboard && hakem.PlayerAboard && Mathf.Abs(boat.Payload - 80f) <= 1e-3f && boat.Mode == BoatMode.Driven,
            "basış karesi " + pressFrame + ", koltukta görülen kare " + aboardFrame + ", ConsumedFrame " + consumedAtAboard + ", sapma " + F4(seatErr) + " m, yük " + F1(boat.Payload) + ", mod " + boat.Mode);
        Check("S4 PlayerInputReader.InteractPresses ve mission.Reported değişmedi", reader != null && reader.InteractPresses == presses0 && mission.Reported == reported0,
            "basış " + presses0 + " → " + (reader != null ? reader.InteractPresses : -1) + ", bildirilen " + reported0 + " → " + mission.Reported);

        // ---- SA: demirde bin, 30 sn girdisiz bekle → otomatik demirleme; CanExit kesintisiz, sapma ≤ 1 m ----
        foreach (var w in Wait(seat.lockoutSeconds + 0.1f)) yield return null;
        float tA = Time.time, autoAt = -1f, exitBroke = -1f, maxDevA = 0f, maxExitSpeed = 0f; int framesA = 0, drivenFramesAfter = 0, enters0 = -1, inputFrames = 0; string brokeWhy = "";
        while (Time.time - tA < 30f)
        {
            yield return null;
            framesA++;
            float dev = HDist(boat.transform.position, moor);
            maxDevA = Mathf.Max(maxDevA, dev);
            maxExitSpeed = Mathf.Max(maxExitSpeed, seat.ExitSpeed);
            if (seat.HasInput) inputFrames++;
            if (autoAt < 0f && director.AutoMoored) { autoAt = Time.time - tA + seat.lockoutSeconds + 0.1f; enters0 = boat.DrivenEnters; }
            else if (autoAt >= 0f && boat.Mode == BoatMode.Driven) drivenFramesAfter++;
            if (exitBroke < 0f && !seat.CanExit(out _)) { exitBroke = Time.time - tA; brokeWhy = "iniş hızı " + F2(seat.ExitSpeed) + ", demire " + F2(dev) + " m"; }
        }
        int entersAfter = enters0 >= 0 ? boat.DrivenEnters - enters0 : -1;
        Check("SA demirde bin, 30 sn girdisiz bekle → CanExit kesintisiz true, demirden sapma ≤ 1 m, bot kendiliğinden demirli (Mode Moored)",
            exitBroke < 0f && maxDevA <= 1.0f && director.AutoMoored && boat.Mode == BoatMode.Moored && framesA > 100 && seat.PlayerAboard && hakem.Current == FloodInteraction.FloodAction.Exit,
            (exitBroke < 0f ? "kesinti yok" : F1(exitBroke) + " sn'de kesildi (" + brokeWhy + ")") + ", en büyük sapma " + F3(maxDevA) + " m, en büyük iniş hızı " + F3(maxExitSpeed) + " m/s, otomatik demir binişten " +
            (autoAt >= 0f ? F2(autoAt) + " sn sonra" : "OLMADI") + ", " + framesA + " kare, akıntı " + F2(Valley.Flow(moor.x, moor.z).magnitude) + " m/s, sonda mod " + boat.Mode + ", hakem " + hakem.Current);
        Check("SA demirlendikten sonra 30 sn sonuna kadar bot modu hiç Driven'a dönmez (kare örneği ve DrivenEnters sayacı; kare içi titreme yok); girdisiz: HasInput hiç true değil",
            autoAt >= 0f && drivenFramesAfter == 0 && entersAfter == 0 && inputFrames == 0,
            "Driven görülen kare " + drivenFramesAfter + ", Driven'a geçiş " + entersAfter + ", HasInput true kare " + inputFrames);

        // ---- S5: sürüş (otomatik demirden girdiyle çıkış dahil) ----
        water0 = mission.WaterRespawns;
        seat.SetTestInput(true, 1f, 0f);
        float tDrive = Time.time, drivenAt = -1f; int frameDrive = Time.frameCount, drivenFrames = -1; bool thrustAtDriven = false;
        while (Time.time - tDrive < 3f)
        {
            yield return null;
            if (drivenAt < 0f && boat.Mode == BoatMode.Driven && !director.AutoMoored) { drivenAt = Time.time - tDrive; drivenFrames = Time.frameCount - frameDrive; thrustAtDriven = boat.Throttle > 0.99f; }
        }
        Check("S5 otomatik demirden gaz gelince ≤ 0.1 sn içinde Driven ve aynı karede gaz uygulanmış",
            drivenAt >= 0f && drivenAt <= 0.1f && thrustAtDriven,
            "Driven " + (drivenAt >= 0f ? F3(drivenAt) + " sn / " + drivenFrames + " kare sonra" : "olmadı") + ", o karede gaz " + thrustAtDriven);
        float sp5 = boat.HorizontalSpeed;
        Check("S5 SetTestInput(true, 1, 0) 3 sn → yatay hız ≥ 3 m/s; girdiyle yeniden Driven; WaterRespawns değişmedi",
            sp5 >= 3f && boat.Mode == BoatMode.Driven && drivenAt >= 0f && drivenAt <= 0.2f && mission.WaterRespawns == water0 && player.transform.parent == boat.DriverSeat,
            "hız " + F2(sp5) + " m/s, Driven " + (drivenAt >= 0f ? F3(drivenAt) + " sn'de" : "olmadı") + ", yol " + F1(HDist(boat.transform.position, moor)) + " m, su " + water0 + " → " + mission.WaterRespawns);

        // ---- S6: yanaşma ve yükleme (hedef = roster.groups[0]) ----
        var trips = new List<Trip>();
        var g0 = roster.groups[0];
        var trip0 = new Trip { group = 0 };
        Vector3 away = g0.dockPoint - g0.center; away.y = 0f; away.Normalize();
        Vector3 off2 = g0.dockPoint + away * 2f;
        foreach (var w in PlaceAndWaitLoad(c, trip0, off2, g0.dockYawDeg)) yield return null;
        float seenOff = trip0.loadSeenAt; string hintOff = trip0.loadHint;
        foreach (var w in PlaceAndWaitLoad(c, trip0, director.DockPoint, director.DockYawDeg)) yield return null;
        int k0 = Mathf.Min(g0.members.Count, FloodBoatSpec.EnabledSlotCount);
        string wantHint = FloodRescueDirector.HintLoadPrefix + k0 + " kişi)";
        Check("S6 PlaceOnWater(DockPoint) → 0.2 sn içinde Current == Load, Hint \"E: Bota al (k kişi)\"; DockPoint'ten 2 m açıkta da",
            director.TargetIndex == 0 && Vector3.Distance(director.DockPoint, g0.dockPoint) <= 1e-4f && trip0.loadSeenAt >= 0f && trip0.loadSeenAt <= 0.2f && trip0.loadHint == wantHint && seenOff >= 0f && seenOff <= 0.2f && hintOff == wantHint,
            "yanaşmada " + (trip0.loadSeenAt >= 0f ? F3(trip0.loadSeenAt) + " sn" : "olmadı") + " '" + trip0.loadHint + "', 2 m açıkta " + (seenOff >= 0f ? F3(seenOff) + " sn" : "olmadı") + " '" + hintOff + "', beklenen '" + wantHint +
            "', merkeze " + F1(HDist(boat.transform.position, g0.center)) + " m");
        {
            Vector3 mid = (g0.dockPoint + g0.center) * 0.5f;
            Shoot("kurtarma_cati_bot_yanasmis", g0.dockPoint + away * 10f + Vector3.up * (g0.center.y - g0.dockPoint.y + 3f), g0.center - Vector3.up * 0.5f, 55f);
            Vector3 side = new Vector3(-away.z, 0f, away.x);
            Shoot("kurtarma_cati_bot_yanasmis_yan", g0.dockPoint + side * 12f + away * 3f + Vector3.up * 4f, mid + Vector3.up * 0.5f, 55f);
        }
        Vector3 com0 = boat.Body.centerOfMass, inertia0 = boat.Body.inertiaTensor; float mass0 = boat.Body.mass;
        foreach (var w in PressLoad(c, trip0)) yield return null;
        trips.Add(trip0);
        Check("S6 PressForTest → ≤ 0.6k + 2.5 sn içinde Count == k, Busy false, Mode Driven, Pose Seated, önce binenler oturakta, bot sapması ≤ 1.0 m, Body.mass == 400 + 80 + Σ Mass; aktarım boyunca ve sonra MooringPoint sabit, sıkı tutma, CanExit hiç true değil",
            trip0.LoadOk && trip0.k == k0, trip0.LoadDetail());
        Vector3 com1 = boat.Body.centerOfMass, inertia1 = boat.Body.inertiaTensor; float mass1 = boat.Body.mass;
        float comDiff = Vector3.Distance(com0, com1), inRel = 0f, inRaw = 0f;
        for (int a = 0; a < 3; a++)
        {
            inRel = Mathf.Max(inRel, Mathf.Abs(inertia1[a] / mass1 - inertia0[a] / mass0) / (inertia0[a] / mass0));
            inRaw = Mathf.Max(inRaw, Mathf.Abs(inertia1[a] - inertia0[a]) / inertia0[a]);
        }
        Check("S6 bindirmeden önce/sonra Body.centerOfMass farkı ≤ 1e-3 m; inertiaTensor / kütle bağıl farkı ≤ %1 (köylü ragdoll gövdeleri botun eylemsizliğini bozmaz)",
            comDiff <= 1e-3f && inRel <= 0.01f,
            "COM farkı " + comDiff.ToString("E1", Inv) + " m, kütle " + F1(mass0) + " → " + F1(mass1) + " kg, eylemsizlik/kütle bağıl farkı %" + F2(inRel * 100f) + " (ham tensör farkı %" + F1(inRaw * 100f) + ", kütle oranı %" + F1((mass1 / mass0 - 1f) * 100f) + ")");
        int mg = -1; for (int i = 0; i < mission.GroupCount; i++) if (mission.GroupKey(i) == g0.key) mg = i;
        Vector3 eye = boat.transform.position + Vector3.up * 2.5f;
        bool visible = mg >= 0 && mission.GroupVisibleFrom(mg, eye);
        int rep0 = mission.Reported;
        bool along = mg >= 0 && mission.ReportAlong(eye, mission.GroupCenter(mg) - eye);
        Check("S6 TargetTouched, IsGroupTouched(key), FloodLink.IsRescueGroup; mission.ReportAlong o gruba false (göz bottan, grup görüş hattında)",
            director.TargetTouched && director.IsGroupTouched(g0.key) && FloodLink.IsRescueGroup(g0.key) && mg >= 0 && !along && mission.Reported == rep0 && visible && !director.IsGroupTouched(roster.groups[1].key),
            "TargetTouched " + director.TargetTouched + ", ReportAlong " + along + ", görüş hattı " + visible + ", göze uzaklık " + (mg >= 0 ? F1(Vector3.Distance(eye, mission.GroupCenter(mg))) : "-") + " m, bildirilen " + rep0 + " → " + mission.Reported);

        // görüntü: botta köylüler + oyuncu sürerken
        boat.PlaceOnWater(moor + new Vector3(14f, 0f, 6f), 0f);   // açık su
        yield return null;
        seat.SetTestInput(true, 1f, 0f);
        foreach (var w in Wait(1.6f)) yield return null;
        {
            Transform bt = boat.transform;
            Shoot("kurtarma_botta_surerken", bt.position + bt.right * 4.2f + bt.forward * 3.0f + Vector3.up * 2.1f, bt.position + bt.forward * 0.4f + Vector3.up * 0.7f, 45f);
            Shoot("kurtarma_botta_arkadan", bt.position - bt.forward * 5.5f + Vector3.up * 2.6f, bt.position + bt.forward * 1.0f + Vector3.up * 0.7f, 45f);
        }
        seat.SetTestInput(false);

        // ---- S7: indirme ----
        foreach (var w in Unload(c, trip0)) yield return null;
        Check("S7 PlaceOnWater(mooringPoint) → 0.2 sn içinde Current == Unload; PressForTest → ≤ 0.5k + 3 sn içinde Delivered == k, Aboard 0; kökler indirme noktalarına ≤ 0.05 m; uçuşta kök y ≥ TerrainHeight + 0.05; Pose Delivered",
            trip0.UnloadOk && trip0.unloadHint == FloodRescueDirector.HintUnloadPrefix + trip0.k + " kişi)", trip0.UnloadDetail());
        if (g0.members.Count <= FloodBoatSpec.EnabledSlotCount)
        {
            var g1 = roster.groups[1];
            float topY = g1.members.Max(m => m.transform.position.y);
            Vector3 topPos = g1.members.First(m => Mathf.Approximately(m.transform.position.y, topY)).transform.position;
            var markerGo = GameObject.Find(FloodRescueDirector.MarkerName);
            float markerErr = Vector3.Distance(director.MarkerPosition, topPos + Vector3.up * 3f);
            Check("S7 grup tamam: GroupsDelivered 1, FloodLink.RescueComplete, TargetGroupKey == roster.groups[1].key, MarkerPosition yeni grubun en yüksek üyesi + 3.0'a ≤ 0.1 m, bildirim NoticeGroupDone",
                director.GroupsDelivered == 1 && FloodLink.RescueComplete && director.TargetGroupKey == g1.key && director.TargetIndex == 1 && markerErr <= 0.1f && markerGo != null && markerGo.activeInHierarchy &&
                Vector3.Distance(markerGo.transform.position, director.MarkerPosition) <= 1e-3f && markerGo.GetComponentsInChildren<Collider>().Length == 0 && GameNotice.LastMessage == FloodRescueDirector.NoticeGroupDone && !director.TargetTouched,
                "GroupsDelivered " + director.GroupsDelivered + ", hedef key " + director.TargetGroupKey + " (beklenen " + g1.key + "), işaret sapması " + F3(markerErr) + " m, işaret nesnesi " + (markerGo != null ? V(markerGo.transform.position) : "yok") +
                ", bildirim '" + GameNotice.LastMessage + "', hedef etiketi '" + director.TargetLabel + "'");
        }
        else Warn("S7 ilk grup tek seferde bitmedi", "kapasite " + FloodBoatSpec.EnabledSlotCount + " < " + g0.members.Count + "; kalan S12'de");
        {
            float ex = Valley.PadEdgeX, zc = FloodSliceLayout.PadCenterZ, wl = Valley.WaterLevel(zc);
            Shoot("kurtarma_pad_ilk_indirme", new Vector3(ex + 4.5f, wl + 4.5f, zc - 2.5f), new Vector3(ex - 10f, wl + 1.0f, zc - 9.5f), 60f);
        }

        // ---- S8: hareket hâlinde iniş yok ----
        seat.SetTestInput(true, 1f, 0f);
        foreach (var w in Wait(2f)) yield return null;
        int exits0 = seat.Exits; float sp8 = boat.HorizontalSpeed;
        hakem.PressForTest();
        yield return null; yield return null;
        Check("S8 SetTestInput(true, 1, 0) 2 sn, PressForTest → hâlâ botta, Exits değişmedi (bildirim NoticeMoving)",
            seat.PlayerAboard && seat.Exits == exits0 && hakem.Current != FloodInteraction.FloodAction.Exit && GameNotice.LastMessage == FloodBoatSeat.NoticeMoving,
            "hız " + F2(sp8) + " m/s, iniş " + exits0 + " → " + seat.Exits + ", hakem " + hakem.Current + ", bildirim '" + GameNotice.LastMessage + "'");

        // ---- S9: demirde iniş, yeniden biniş ----
        seat.SetTestInput(false);
        boat.PlaceOnWater(moor, moorYaw);
        t = Time.time; float exitSeenAt = -1f; string exitHint = "";
        while (Time.time - t < 1f)
        {
            yield return null;
            if (hakem.Current == FloodInteraction.FloodAction.Exit) { exitSeenAt = Time.time - t; exitHint = hakem.Hint; break; }
        }
        seat.GroundedExitPoint(out Vector3 land);
        water0 = mission.WaterRespawns;
        hakem.PressForTest();
        float tExit = Time.time, reachedAt = -1f;
        while (Time.time - tExit < 1f)
        {
            yield return null;
            if (reachedAt < 0f && !seat.PlayerAboard && Vector3.Distance(player.transform.position, land) <= 0.1f) reachedAt = Time.time - tExit;
        }
        var stillOffB = wasBehaviours.Where(b => b != null && !b.enabled).Select(b => b.GetType().Name).ToList();
        int stillOffC = wasColliders.Count(x => x != null && !x.enabled);
        Check("S9 bot demirde, hız ≤ 0.5 → Current == Exit, Hint \"E: Bottan in\"; PressForTest → 1 sn içinde oyuncu biniş noktasında ≤ 0.1 m, kapatılan bileşenler açık, Mode Moored, Payload 0",
            exitSeenAt >= 0f && exitHint == FloodRescueDirector.HintExit && reachedAt >= 0f && stillOffB.Count == 0 && stillOffC == 0 && boat.Mode == BoatMode.Moored && Mathf.Abs(boat.Payload) <= 1e-3f &&
            seat.Exits == exits0 + 1 && cc != null && cc.enabled && !director.AutoMoored,
            "Exit " + (exitSeenAt >= 0f ? F3(exitSeenAt) + " sn'de" : "olmadı") + " '" + exitHint + "', " + (reachedAt >= 0f ? F2(reachedAt) + " sn'de vardı" : "varmadı (sapma " + F2(Vector3.Distance(player.transform.position, land)) + " m)") +
            ", hâlâ kapalı " + stillOffB.Count + " bileşen / " + stillOffC + " collider, mod " + boat.Mode + ", yük " + F1(boat.Payload) + ", iniş noktası " + V(land));
        foreach (var w in Wait(1.5f)) yield return null;
        bool boardAgainSeen = false;
        t = Time.time;
        while (Time.time - t < 1f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Board) { boardAgainSeen = true; break; } }
        bool waterSame = mission.WaterRespawns == water0;
        hakem.PressForTest();
        t = Time.time;
        while (Time.time - t < 1f) { yield return null; if (seat.PlayerAboard) break; }
        Check("S9 inişten sonra 2 sn WaterRespawns değişmez; sonra Current == Board, PressForTest → yeniden botta",
            waterSame && boardAgainSeen && seat.PlayerAboard && boat.Mode == BoatMode.Driven && Mathf.Abs(boat.Payload - 80f) <= 1e-3f && seat.Boardings == 2,
            "su " + water0 + " → " + mission.WaterRespawns + ", Board " + boardAgainSeen + ", botta " + seat.PlayerAboard + ", biniş " + seat.Boardings);

        // ---- S10: demirden uzakta iniş yok ----
        foreach (var w in Wait(seat.lockoutSeconds + 0.1f)) yield return null;
        boat.PlaceOnWater(moor + new Vector3(0f, 0f, 20f), moorYaw);
        yield return null;
        var cur10 = hakem.Current; float sp10 = seat.ExitSpeed;
        int exits10 = seat.Exits;
        hakem.PressForTest();
        yield return null; yield return null;
        string notice10 = GameNotice.LastMessage; bool aboard10 = seat.PlayerAboard && seat.Exits == exits10;
        boat.PlaceOnWater(director.DockPoint, director.DockYawDeg);
        yield return null;
        bool canExitDock = seat.CanExit(out _); var curDock = hakem.Current;
        Check("S10 bot demirden 20 m açıkta durgun → Current != Exit; PressForTest → hâlâ botta, son bildirim NoticeNoExit; DockPoint'te de CanExit false",
            cur10 != FloodInteraction.FloodAction.Exit && aboard10 && notice10 == FloodBoatSeat.NoticeNoExit && !canExitDock && curDock != FloodInteraction.FloodAction.Exit,
            "20 m'de hakem " + cur10 + ", iniş hızı " + F2(sp10) + " m/s, botta " + aboard10 + ", bildirim '" + notice10 + "'; yanaşmada CanExit " + canExitDock + ", hakem " + curDock);

        // ---- S12 (+ S11 ikinci seferde): tam tur ----
        float tourT0 = Time.time; int tripCount = 1; bool s11Done = false, tripsOk = true; var tripNotes = new List<string>();
        int guard = 0;
        while (director.HasTarget && guard++ < 40)
        {
            int gi = director.TargetIndex;
            var trip = new Trip { group = gi };
            foreach (var w in PlaceAndWaitLoad(c, trip, director.DockPoint, director.DockYawDeg)) yield return null;
            foreach (var w in PressLoad(c, trip)) yield return null;
            if (trip.k == 0) { Fail("S12 grup " + gi + " yüklenemedi", trip.LoadDetail()); break; }

            if (!s11Done)
            {
                s11Done = true;
                // ---- S11: güvenlik (oyuncu botta, yolcu varken) ----
                int rec0 = director.Recoveries;
                var seated = pax.Aboard.OfType<FloodVillager>().ToList();
                Quaternion flipped = Quaternion.Euler(0f, boat.transform.eulerAngles.y, 180f);
                boat.Body.linearVelocity = Vector3.zero; boat.Body.angularVelocity = Vector3.zero;
                boat.Body.rotation = flipped; boat.transform.rotation = flipped;
                Physics.SyncTransforms();
                float tCap = Time.time, recAt = -1f, minUp = 1f;
                while (Time.time - tCap < 6f)
                {
                    yield return null;
                    if (director.Recoveries > rec0) { recAt = Time.time - tCap; break; }
                    minUp = Mathf.Min(minUp, Vector3.Dot(boat.transform.up, Vector3.up));
                }
                yield return null;
                float devR = HDist(boat.transform.position, moor), upR = Vector3.Dot(boat.transform.up, Vector3.up);
                bool paxOk = seated.Count > 0 && pax.Count == seated.Count;
                foreach (var v in seated)
                {
                    int s = pax.SlotOf(v);
                    if (s < 0 || v.transform.parent != boat.PassengerSlot(s) || v.transform.localPosition.magnitude > 1e-4f || v.Pose != RescuePose.Seated) paxOk = false;
                }
                Check("S11 oyuncu botta, yolcu varken bot roll 180 → ≤ 4 sn içinde Recoveries +1, bot demire ≤ 1.0 m, dot(up_bot, up) ≥ 0.9, oyuncu koltukta, yolcular yuvada, bildirim NoticeRecovered",
                    recAt >= 0f && recAt <= 4f && director.Recoveries == rec0 + 1 && devR <= 1.0f && upR >= 0.9f && seat.PlayerAboard && player.transform.parent == boat.DriverSeat && paxOk &&
                    boat.Mode == BoatMode.Driven && GameNotice.LastMessage == FloodRescueDirector.NoticeRecovered,
                    (recAt >= 0f ? F2(recAt) + " sn'de çekildi" : "çekilmedi") + ", alaborada en küçük up·y " + F2(minUp) + ", demire " + F2(devR) + " m, up·y " + F2(upR) + ", yolcu " + pax.Count + " (yuvada " + paxOk + "), mod " + boat.Mode);
                rec0 = director.Recoveries;
                boat.PlaceOnWater(new Vector3(0f, 0f, Valley.MaxZ - 10f), 0f);
                float tB = Time.time, recB = -1f;
                while (Time.time - tB < 2f)
                {
                    yield return null;
                    if (director.Recoveries > rec0) { recB = Time.time - tB; break; }
                }
                yield return null;
                Check("S11 bot (0, su, Valley.MaxZ − 10)'a → 1 sn içinde Recoveries +1, bot demirde", recB >= 0f && recB <= 1f && director.Recoveries == rec0 + 1 && HDist(boat.transform.position, moor) <= 1.0f && seat.PlayerAboard,
                    (recB >= 0f ? F3(recB) + " sn'de" : "olmadı") + ", demire " + F2(HDist(boat.transform.position, moor)) + " m");
            }

            foreach (var w in Unload(c, trip)) yield return null;
            trips.Add(trip); tripCount++;
            if (!trip.LoadOk || !trip.UnloadOk) { tripsOk = false; tripNotes.Add("grup " + (gi + 1) + " (key " + roster.groups[gi].key + "): " + trip.LoadDetail() + " | " + trip.UnloadDetail()); }
        }
        float tourSeconds = Time.time - tourT0;
        var deliveredRoots = roster.groups.SelectMany(g => g.members).Where(m => m.Pose == RescuePose.Delivered).Select(m => m.transform.position).ToList();
        float minDelivered = float.PositiveInfinity;
        for (int i = 0; i < deliveredRoots.Count; i++)
            for (int j = i + 1; j < deliveredRoots.Count; j++) minDelivered = Mathf.Min(minDelivered, HDist(deliveredRoots[i], deliveredRoots[j]));
        Check("S12 her sefer (yükle + indir) S6/S7 ölçütlerini tutar", tripsOk, tripsOk ? trips.Count + " sefer, yükleme " + F2(trips.Min(x => x.loadSeconds)) + ".." + F2(trips.Max(x => x.loadSeconds)) + " sn, indirme " +
            F2(trips.Min(x => x.unloadSeconds)) + ".." + F2(trips.Max(x => x.unloadSeconds)) + " sn, en büyük bot sapması " + F2(trips.Max(x => x.loadDrift)) + " m, uçuşta en küçük yer açıklığı " + Fm(trips.Min(x => x.minClear)) + " m" : string.Join(" || ", tripNotes));
        Check("S12 tam tur: Delivered == 20, AllDelivered, GroupsDelivered == grup sayısı, HasTarget false, bildirim NoticeAllDone, 20 kurtarılan kökü arası ≥ 0.8 m, Payload == 80",
            director.Delivered == FloodSliceLayout.RescuePeople && director.AllDelivered && director.GroupsDelivered == G && !director.HasTarget && director.TargetLabel == "" && director.TargetGroupKey == int.MinValue &&
            GameNotice.LastMessage == FloodRescueDirector.NoticeAllDone && deliveredRoots.Count == FloodSliceLayout.RescuePeople && minDelivered >= 0.8f && Mathf.Abs(boat.Payload - 80f) <= 1e-3f && director.Aboard == 0,
            "Delivered " + director.Delivered + ", GroupsDelivered " + director.GroupsDelivered + " / " + G + ", HasTarget " + director.HasTarget + ", bildirim '" + GameNotice.LastMessage + "', kökler arası en küçük " + Fm(minDelivered) +
            " m, yük " + F1(boat.Payload));
        var markerEnd = GameObject.Find(FloodRescueDirector.MarkerName);
        Check("S12 hedef kalmayınca işaret gizli; görev HUD'u \"Kurtarılan: 20 / 20\"", markerEnd == null && mission.ObjectiveText.Contains(SelVadisiMission.HudRescuePrefix + "20 / 20"),
            "işaret " + (markerEnd == null ? "gizli" : "GÖRÜNÜR") + ", HUD: " + mission.ObjectiveText.Replace("\n", " | "));
        // ---- S12 indirilenler: poz ve yön (cila) ----
        foreach (var w in Wait(0.6f)) yield return null;   // AnyState geçişi (0.15 sn) otursun
        {
            int badPose = 0, badState = 0, nDel = 0; float maxFaceDel = 0f; var stateNames = new Dictionary<string, int>();
            foreach (var v in roster.groups.SelectMany(g => g.members))
            {
                if (v.Pose != RescuePose.Delivered) continue;
                nDel++;
                if (v.AnimPose != FloodVillager.AnimIdle && v.AnimPose != FloodVillager.AnimWave) badPose++;
                string st = "Animator yok";
                if (v.animator != null && v.animator.isActiveAndEnabled && v.animator.runtimeAnimatorController != null)
                {
                    var info = v.animator.GetCurrentAnimatorStateInfo(0);
                    st = info.IsName(FloodVillager.StateIdle) ? FloodVillager.StateIdle : info.IsName(FloodVillager.StateWave) ? FloodVillager.StateWave :
                         info.IsName(FloodVillager.StateBenchSit) ? FloodVillager.StateBenchSit : info.IsName(FloodVillager.StateFloorSit) ? FloodVillager.StateFloorSit : "başka";
                    if (v.animator.IsInTransition(0)) st += "(geçişte)";
                }
                if (st != FloodVillager.StateIdle && st != FloodVillager.StateWave) badState++;
                stateNames[st] = (stateNames.TryGetValue(st, out int n) ? n : 0) + 1;
                maxFaceDel = Mathf.Max(maxFaceDel, FacingError(v.transform, moor));
            }
            Check("S12 indirilen her kişi Idle/Wave pozunda (AnimPose ve Animator taban katmanı durumu; oturmuyor) ve iskeleye (demire) dönük ≤ 30°",
                nDel == FloodSliceLayout.RescuePeople && badPose == 0 && badState == 0 && maxFaceDel <= 30f,
                nDel + " kişi, poz dışı " + badPose + ", durum: " + string.Join(", ", stateNames.Select(kv => kv.Key + "×" + kv.Value)) + ", iskeleye en büyük açı " + F2(maxFaceDel) + "°");
        }
        Line("  Tur: " + trips.Count + " sefer (" + G + " grup); ışınlamalı koşuda yükleme + indirme toplamı " + F1(trips.Sum(x => x.loadSeconds + x.unloadSeconds)) + " sn (S12 bölümü duvar süresi " + F1(tourSeconds) +
             " sn, S11 dahil); kurucunun tahmini tam tur süresi (6 m/s seyirle) " + F0(inst.estimatedTourSeconds) + " sn = " + F1(inst.estimatedTourSeconds / 60f) + " dk");
        Line("  İlk grup: alınma " + F2(trip0.loadSeconds) + " sn (k " + trip0.k + "), indirilme " + F2(trip0.unloadSeconds) + " sn");
        {
            float ex = Valley.PadEdgeX, zc = FloodSliceLayout.PadCenterZ, wl = Valley.WaterLevel(zc);
            Shoot("kurtarma_pad_son", new Vector3(ex + 4.5f, wl + 4.5f, zc - 2.5f), new Vector3(ex - 10f, wl + 1.0f, zc - 9.5f), 60f);
            Shoot("kurtarma_pad_son_yakin", new Vector3(ex - 2.5f, wl + 2.6f, zc - 7.9f), new Vector3(ex - 9f, wl + 1.1f, zc - 7.9f), 55f);
            Shoot("kurtarma_pad_son_masadan", new Vector3(ex - 20f, wl + 4.0f, zc - 16f), new Vector3(ex - 8.5f, wl + 1.0f, zc - 8f), 60f);
            Shoot("kurtarma_pad_son_iskeleden", moor + new Vector3(1.5f, 2.6f, 1.5f), new Vector3(ex - 8.5f, wl + 1.2f, zc - 8f), 50f);
        }

        // ---- uçtan uca son: in → masa ----
        seat.SetTestInput(false);
        boat.PlaceOnWater(moor, moorYaw);
        t = Time.time; bool exitSeen = false;
        while (Time.time - t < 1f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Exit) { exitSeen = true; break; } }
        hakem.PressForTest();
        t = Time.time;
        while (Time.time - t < 1f) { yield return null; if (!seat.PlayerAboard) break; }
        bool exited = !seat.PlayerAboard;
        Vector3 desk = mission.reportDesk != null ? mission.reportDesk.position : Vector3.zero;
        Vector3 at = desk + new Vector3(-1.6f, 0f, 0f); at.y = Valley.TerrainHeight(at.x, at.z) + 0.05f;
        player.Teleport(at, FaceTo(at, desk));
        t = Time.time; bool deskHint = false;
        while (Time.time - t < 1f) { yield return null; if (mission.Hint == SelVadisiMission.HintDesk) { deskHint = true; break; } }
        bool finished = mission.TryFinishAtDesk();
        yield return null;
        Check("Uçtan uca son: demirde E ile in → masada ipucu HintDesk → TryFinishAtDesk başarılı (görev bitti, " + mission.PeopleRescued + " kişi)",
            exitSeen && exited && mission.reportDesk != null && deskHint && finished && mission.IsFinished && mission.Succeeded && mission.PeopleRescued == FloodSliceLayout.RescuePeople,
            "Exit " + exitSeen + ", indi " + exited + ", masa ipucu " + deskHint + ", bitti " + finished + ", bildirim '" + GameNotice.LastMessage + "'");
        Check("Tur 1 istisna yok", exceptions == 0, exceptions + " istisna" + (exceptionLines.Count > 0 ? ": " + string.Join(" | ", exceptionLines) : ""));
    }

    // ================================================================== tur 2 (S13)

    private static IEnumerator Round2()
    {
        yield return null;
        var director = UnityEngine.Object.FindAnyObjectByType<FloodRescueDirector>();
        var hakem = UnityEngine.Object.FindAnyObjectByType<FloodInteraction>();
        if (director == null || hakem == null || director.roster == null) throw new InvalidOperationException("İkinci turda yönetici / hakem / roster yok.");
        var roster = director.roster; var boat = director.boat;
        bool fresh = !ReferenceEquals(FloodLink.Interaction, oldInteraction) && !ReferenceEquals(FloodLink.Progress, oldProgress) && !ReferenceEquals(FloodLink.People, oldPeople);
        Check("S13 ikinci Play turu: yeni FloodLink örnekleri (Interaction, Progress, People dolu ve sahnedeki bileşenler)",
            ReferenceEquals(FloodLink.Interaction, hakem) && ReferenceEquals(FloodLink.Progress, director) && ReferenceEquals(FloodLink.People, roster) && fresh,
            "Interaction " + (FloodLink.Interaction != null) + ", Progress " + (FloodLink.Progress != null) + ", People " + (FloodLink.People != null) + ", tur 1 örneklerinden farklı " + fresh);
        int notWaiting = 0, vi = 0; float maxPosErr = 0f;
        foreach (var v in roster.groups.SelectMany(g => g.members).Concat(roster.decor))
        {
            if (v == null) { notWaiting++; vi++; continue; }
            if (v.Pose != RescuePose.Waiting) notWaiting++;
            if (vi < instVillagerPos.Count) maxPosErr = Mathf.Max(maxPosErr, Vector3.Distance(v.transform.position, instVillagerPos[vi]));
            vi++;
        }
        float maxDev = 0f, t = Time.time;
        while (Time.time - t < 1.5f) { maxDev = Mathf.Max(maxDev, HDist(boat.transform.position, director.mooringPoint)); yield return null; }
        Check("S13 Delivered 0, tüm köylüler Pose Waiting ve kurulum konumunda (≤ 1e-3), hedef yeniden ilk grup, bot demire ≤ 0.5 m",
            director.Delivered == 0 && director.GroupsDelivered == 0 && director.Aboard == 0 && director.Recoveries == 0 && notWaiting == 0 && maxPosErr <= 1e-3f && vi == instVillagerPos.Count && director.TargetIndex == 0 &&
            !director.TargetTouched && maxDev <= 0.5f && boat.Mode == BoatMode.Moored && Mathf.Abs(boat.Payload) <= 1e-3f && !FloodLink.PlayerAboard && !FloodLink.RescueComplete,
            "Delivered " + director.Delivered + ", Waiting olmayan " + notWaiting + ", konum sapması " + maxPosErr.ToString("E1", Inv) + ", hedef indeks " + director.TargetIndex + ", bot sapması " + F3(maxDev) + " m, mod " + boat.Mode + ", yük " + F1(boat.Payload));
        Check("S13 istisna yok (iki tur)", exceptions == 0, exceptions + " istisna" + (exceptionLines.Count > 0 ? ": " + string.Join(" | ", exceptionLines) : ""));
    }

    // ================================================================== tur 3 (S14)

    private static IEnumerator Round3()
    {
        yield return null;
        var mission = SelVadisiMission.Instance;
        var director = UnityEngine.Object.FindAnyObjectByType<FloodRescueDirector>();
        var hakem = UnityEngine.Object.FindAnyObjectByType<FloodInteraction>();
        if (mission == null || director == null || hakem == null) throw new InvalidOperationException("S14 turunda görev / yönetici / hakem yok.");
        var seat = director.seat; var boat = director.boat; var player = seat.player;
        foreach (var w in Wait(1.5f)) yield return null;
        var marker = GameObject.Find(FloodRescueDirector.MarkerName);
        Check("S14 Play 1.5 sn: TargetCount 0, HasTarget false, FloodLink.People null, mission.GroupsFromRescuables false ve GroupCount ≥ 4, hedef işareti yok",
            director.TargetCount == 0 && !director.HasTarget && FloodLink.People == null && !mission.GroupsFromRescuables && mission.GroupCount >= 4 && marker == null && !FloodLink.RescueComplete &&
            ReferenceEquals(FloodLink.Progress, director) && GameNotice.LastMessage != FloodRescueDirector.NoticeStart,
            "TargetCount " + director.TargetCount + ", HasTarget " + director.HasTarget + ", People " + (FloodLink.People == null ? "null" : "DOLU") + ", GroupsFromRescuables " + mission.GroupsFromRescuables + ", GroupCount " + mission.GroupCount);
        Vector3 spot = seat.boardingSpot.position;
        player.Teleport(spot, FaceTo(spot, boat.transform.position));
        float t = Time.time, seenAt = -1f; string missionHint = "";
        while (Time.time - t < 1f)
        {
            yield return null;
            if (hakem.Current == FloodInteraction.FloodAction.Board) { seenAt = Time.time - t; yield return null; missionHint = mission.Hint; break; }
        }
        hakem.PressForTest();
        t = Time.time;
        while (Time.time - t < 1f) { yield return null; if (seat.PlayerAboard) break; }
        Check("S14 biniş hâlâ çalışır (Current == Board ≤ 0.3 sn, mission.Hint, PressForTest → botta)", seenAt >= 0f && seenAt <= 0.3f && missionHint == FloodRescueDirector.HintBoard && seat.PlayerAboard && boat.Mode == BoatMode.Driven,
            "Board " + (seenAt >= 0f ? F3(seenAt) + " sn'de" : "olmadı") + ", görev ipucu '" + missionHint + "', botta " + seat.PlayerAboard);
        foreach (var w in Wait(0.5f)) yield return null;
        Check("S14 istisna yok (üç tur)", exceptions == 0, exceptions + " istisna" + (exceptionLines.Count > 0 ? ": " + string.Join(" | ", exceptionLines) : ""));
    }

    // ================================================================== bitiş

    private static void Complete()
    {
        EditorApplication.update -= Tick;
        EditorApplication.playModeStateChanged -= OnPlayMode;
        Application.logMessageReceived -= OnLog;
        OrbitCamera.IgnoreSavedMode = savedIgnoreMode;
        try
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (File.Exists(CopyPath)) AssetDatabase.DeleteAsset(CopyPath);
            if (File.Exists(FailCopyPath)) AssetDatabase.DeleteAsset(FailCopyPath);
            if (Directory.Exists(VerifyDir) && (madeVerify || Directory.GetFileSystemEntries(VerifyDir).Length == 0)) AssetDatabase.DeleteAsset(VerifyDir);
            Check("Geçici kopyalar silindi", !File.Exists(CopyPath) && !File.Exists(FailCopyPath), CopyPath + ", " + FailCopyPath);
        }
        catch (Exception e) { Fail("temizlik istisna", e.ToString()); }
        try { CheckGit(); }
        catch (Exception e) { Fail("git status istisna", e.ToString()); }
        if (shotPaths.Count > 0) Line("Görüntüler: " + string.Join(", ", shotPaths));
        else Line("Görüntü yok (" + (graphics ? "alınamadı" : "grafik aygıtı yok") + ")");

        running = false; round = 0;
        SessionState.EraseInt(RoundKey);
        Line(allOk ? "FLOODRESCUE VERIFY OK" : "FLOODRESCUE VERIFY FAILED");
        Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
        File.WriteAllText(ReportPath, report.ToString().Replace("\r\n", "\n"), new UTF8Encoding(false));
        Debug.Log(report.ToString());
        bool ok = allOk;
        if (batch) EditorApplication.delayCall += () => EditorApplication.Exit(ok ? 0 : 1);
    }

    private static void CheckGit()
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git", "-c core.quotepath=false status --porcelain --untracked-files=all")
        {
            WorkingDirectory = Directory.GetCurrentDirectory(), UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        string output;
        using (var p = System.Diagnostics.Process.Start(psi))
        {
            output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(30000);
            if (p.ExitCode != 0) { Fail("git status", "çıkış kodu " + p.ExitCode + ": " + p.StandardError.ReadToEnd()); return; }
        }
        var lines = output.Replace("\r", "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var foreign = new List<string>();
        foreach (string l in lines)
        {
            string path = l.Length > 3 ? l.Substring(3).Trim().Trim('"') : l;
            if (Array.IndexOf(OwnedFiles, path) < 0) foreign.Add(l.Trim());
        }
        Check("git status --porcelain: yalnız sahip dosyalar (+ gitignore yolları)", foreign.Count == 0,
            lines.Length + " satır, yabancı " + foreign.Count + (foreign.Count > 0 ? ": " + string.Join(" | ", foreign.Take(12)) : ""));
    }

    // ================================================================== yardımcılar

    private static float HDist(Vector3 a, Vector3 b) { float dx = a.x - b.x, dz = a.z - b.z; return Mathf.Sqrt(dx * dx + dz * dz); }
    private static string Name(UnityEngine.Object o) { return o != null ? o.name : "(yok)"; }
    private static string F0(float v) { return v.ToString("F0", Inv); }
    private static string F1(float v) { return v.ToString("F1", Inv); }
    private static string F2(float v) { return v.ToString("F2", Inv); }
    private static string F3(float v) { return v.ToString("F3", Inv); }
    private static string F4(float v) { return v.ToString("F4", Inv); }
    private static string Fm(float v) { return float.IsInfinity(v) ? "-" : v.ToString("F2", Inv); }
    private static string V(Vector3 v) { return "(" + F2(v.x) + ", " + F2(v.y) + ", " + F2(v.z) + ")"; }

    private static void Line(string s) { report.AppendLine(s); }
    private static void Warn(string name, string detail) { report.AppendLine("[UYARI] " + name + (string.IsNullOrEmpty(detail) ? "" : " — " + detail)); }
    private static void Fail(string name, string detail) { Check(name, false, detail); }
    private static void Check(string name, bool ok, string detail)
    {
        if (!ok) allOk = false;
        report.AppendLine((ok ? "[OK] " : "[FAIL] ") + name + (string.IsNullOrEmpty(detail) ? "" : " — " + detail));
    }
}
