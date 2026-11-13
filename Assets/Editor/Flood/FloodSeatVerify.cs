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

/// N3a kabul doğrulaması. Aşama P: köylü yerleşim planı (edit; Sel sahnesi açılır, DEĞİŞTİRİLMEZ) = K-YERLEŞİM kapısı.
/// Aşama Z: sürücü koltuğu (Play, iki tur; sahnenin _Verify altındaki geçici kopyasında, bot + biniş noktası + koltuk bellekte kurulur).
/// Batch: -executeMethod FloodSeatVerify.Run. Rapor Captures/Flood/floodseat_report.txt, son satır FLOODSEAT VERIFY OK|FAILED.
/// Süreler Time.time; adım makinesi EditorApplication.update (oyun karesi başına bir adım). Sel sahnesi kaydedilmez.
public static class FloodSeatVerify
{
    private const string ReportPath = "Captures/Flood/floodseat_report.txt";
    private const string GorevDir = "Assets/SelVadisi/Gorev";
    private const string VerifyDir = GorevDir + "/_Verify";
    private const string CopyPath = VerifyDir + "/FloodSeatVerify.unity";
    private const string BoardingSpotName = "Flood_BinisNoktasi";
    private const string RoundKey = "FloodSeatVerify.round", ReportKey = "FloodSeatVerify.report", OkKey = "FloodSeatVerify.ok", BatchKey = "FloodSeatVerify.batch";
    private static readonly string[] SliceRoots = { FloodBoatSpec.RootName, "Flood_Kurtarma", "Flood_IndirmeNoktalari", BoardingSpotName, FloodSliceLayout.VillagersRootName };
    private static readonly string[] OwnedFiles =
    {
        "Assets/Scripts/Flood/Rescue/FloodBoatSeat.cs", "Assets/Scripts/Flood/Rescue/FloodBoatSeat.cs.meta",
        "Assets/Editor/Flood/FloodVillagerPlacer.cs", "Assets/Editor/Flood/FloodVillagerPlacer.cs.meta",
        "Assets/Editor/Flood/FloodSeatVerify.cs", "Assets/Editor/Flood/FloodSeatVerify.cs.meta",
        // cila paketi: aynı işin diğer sahip dosyaları
        "Assets/Scripts/Flood/FloodContracts.cs", "Assets/Scripts/Flood/Boat/FloodBoat.cs", "Assets/Scripts/Flood/Rescue/FloodRescueDirector.cs",
        "Assets/Editor/Flood/FloodSliceInstaller.cs", "Assets/Editor/Flood/FloodBoatVerify.cs", "Assets/Editor/Flood/FloodRescueVerify.cs",
    };
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // editör adım makinesi durumu (SubsystemRegistration'da sıfırlanmaz; round ve rapor SessionState yedekli)
    private static StringBuilder report;
    private static bool running, allOk, batch, finishing, madeGorev, madeVerify, savedIgnoreMode;
    private static int round, lastFrame, exceptions;
    private static double enterStarted;
    private static IEnumerator scenario;
    private static readonly List<string> exceptionLines = new List<string>();
    private static Vector3 mooring;

    private sealed class FakeInteraction : IFloodInteraction
    {
        public FloodBoatSeat seat;
        public bool PlayerAboard { get { return seat != null && seat.PlayerAboard; } }
        public bool HasAction { get { return false; } }
        public string Hint { get { return ""; } }
        public int ConsumedFrame { get { return -1; } }
    }

    [MenuItem("Rescue Team/Sel Vadisi/Bot Koltuğu ve Yerleşimi Doğrula")]
    public static void Menu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Sel Vadisi", "Doğrulama Play modunu kendisi başlatır; önce Play modundan çıkın.", "Tamam"); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Begin(false);
    }

    public static void Run() { Begin(true); }

    private static void Begin(bool isBatch)
    {
        if (running) { Debug.LogError("FloodSeatVerify zaten çalışıyor."); return; }
        report = new StringBuilder(); allOk = true; batch = isBatch; running = true; finishing = false;
        round = 0; scenario = null; exceptions = 0; exceptionLines.Clear(); madeGorev = madeVerify = false;
        Line("FLOODSEAT VERIFY " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv));
        Application.logMessageReceived -= OnLog;
        Application.logMessageReceived += OnLog;
        savedIgnoreMode = OrbitCamera.IgnoreSavedMode;

        bool zReady = false;
        try
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Açık sahnede kaydedilmemiş değişiklik var; doğrulama sahne kaydetmez.");
            var scene = EditorSceneManager.OpenScene(SVBuild.ScenePath, OpenSceneMode.Single);
            mooring = FindMooring(out float offX, out float cornerMin, out float propDepth);
            Line("Demir: " + V(mooring) + " (PadEdgeX + " + F2(offX) + "), köşe derinliği en az " + F3(cornerMin) + " m, pervane derinliği " + F3(propDepth) + " m, akıntı " + F2(Valley.Flow(mooring.x, mooring.z).magnitude) + " m/s");
            try { PhaseP(scene); }
            catch (Exception e) { Fail("P aşaması istisna", e.ToString()); }
            zReady = SetupZ(scene);
        }
        catch (Exception e) { Fail("hazırlık istisna", e.ToString()); }

        if (!zReady) { Complete(); return; }
        round = 1;
        SaveSession();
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

    private static void SaveSession()
    {
        SessionState.SetInt(RoundKey, round);
        SessionState.SetString(ReportKey, report != null ? report.ToString() : "");
        SessionState.SetBool(OkKey, allOk);
        SessionState.SetBool(BatchKey, batch);
    }

    // Domain reload açılırsa (projede kapalı) statikler kaybolur: SessionState'ten sürdür.
    [InitializeOnLoadMethod]
    private static void Resume()
    {
        int r = SessionState.GetInt(RoundKey, 0);
        if (r <= 0 || running) return;
        report = new StringBuilder(SessionState.GetString(ReportKey, ""));
        allOk = SessionState.GetBool(OkKey, false);
        batch = SessionState.GetBool(BatchKey, true);
        round = r; running = true; finishing = false; scenario = null; lastFrame = -1;
        mooring = FindMooring(out _, out _, out _);
        Line("(domain reload sonrası SessionState'ten sürdürüldü, tur " + r + ")");
        Application.logMessageReceived -= OnLog;
        Application.logMessageReceived += OnLog;
        enterStarted = EditorApplication.timeSinceStartup;
        Hook();
    }

    private static void OnLog(string condition, string stack, LogType type)
    {
        if (type != LogType.Exception) return;
        if ((condition != null && condition.Contains("UnityEditor.Search")) || (stack != null && stack.Contains("UnityEditor.Search"))) return;
        exceptions++;
        if (exceptionLines.Count < 6) exceptionLines.Add(condition);
    }

    // ================================================================== demir (kurucu deseni)

    private static bool HullDepth(Vector3 m, float yawDeg, out float cornerMin, out float propDepth)
    {
        Quaternion rot = Quaternion.Euler(0f, yawDeg, 0f);
        cornerMin = float.PositiveInfinity;
        foreach (float sx in new[] { -0.97f, 0.97f })
            foreach (float sz in new[] { -2.30f, 2.30f })
            {
                Vector3 c = m + rot * new Vector3(sx, 0f, sz);
                cornerMin = Mathf.Min(cornerMin, Valley.Depth(c.x, c.z));
            }
        Vector3 p = m + rot * new Vector3(FloodBoatSpec.PropLocal.x, 0f, FloodBoatSpec.PropLocal.z);
        propDepth = Valley.Depth(p.x, p.z);
        return cornerMin >= 0.80f && propDepth >= 0.90f;
    }

    private static Vector3 FindMooring(out float offsetX, out float cornerMin, out float propDepth)
    {
        Vector3 m = FloodSliceLayout.MooringPoint(FloodSliceLayout.MooringOffsetX);
        offsetX = FloodSliceLayout.MooringOffsetX; cornerMin = 0f; propDepth = 0f;
        for (int i = 0; ; i++)
        {
            float off = FloodSliceLayout.MooringOffsetX + 0.1f * i;
            if (off > FloodSliceLayout.MooringMaxOffsetX + 1e-4f) break;
            m = FloodSliceLayout.MooringPoint(off);
            offsetX = off;
            if (HullDepth(m, FloodSliceLayout.MooringYawDeg, out cornerMin, out propDepth)) break;
        }
        return m;
    }

    // ================================================================== Aşama P: yerleşim planı

    private static bool UnderName(Collider c, string prefix)
    {
        for (var t = c != null ? c.transform : null; t != null; t = t.parent)
            if (t.name.StartsWith(prefix, StringComparison.Ordinal)) return true;
        return false;
    }

    private static void PhaseP(Scene scene)
    {
        Line("---- Aşama P: yerleşim planı (K-YERLEŞİM) ----");
        var deskGo = GameObject.Find("KoordinasyonMasasi");
        var spawnGo = GameObject.Find(SelVadisiMissionSetup.SpawnName);
        float ex = Valley.PadEdgeX, zc = FloodSliceLayout.PadCenterZ;
        Vector3 desk = deskGo != null ? deskGo.transform.position : new Vector3(ex - 19f, Valley.TerrainHeight(ex - 19f, zc - 15f), zc - 15f);
        Vector3 spawn = spawnGo != null ? spawnGo.transform.position : new Vector3(ex - 22.5f, Valley.TerrainHeight(ex - 22.5f, zc - 18.5f), zc - 18.5f);
        Vector3 boarding = FloodSliceLayout.BoardingSpot();
        Line("Masa " + V(desk) + (deskGo == null ? " (formül)" : "") + ", doğma " + V(spawn) + (spawnGo == null ? " (formül)" : "") + ", biniş " + V(boarding));

        int friendFiguresBefore = FloodVillagerPlacer.ReadFriendPeople(scene, out GameObject friendRoot).Count;
        bool friendRootBefore = friendRoot != null;
        bool friendActiveBefore = friendRoot != null && friendRoot.activeSelf;
        bool bakedBefore = FloodFriendPoints.Exists;
        string bakedTextBefore = bakedBefore ? File.ReadAllText(FloodFriendPoints.DataPath) : "";
        bool dirtyBefore = scene.isDirty;

        var plan = FloodVillagerPlacer.MakePlan(scene, mooring, desk, spawn, boarding);
        var plan2 = FloodVillagerPlacer.MakePlan(scene, mooring, desk, spawn, boarding);
        foreach (string l in (plan.report ?? "").Replace("\r", "").Split('\n')) if (l.Length > 0) Line(l);

        // P1
        Check("P1 aday tablosu raporda (tüm Roof/Balcony grupları, group ≥ 0)", plan.candidates.Count > 0 && plan.report != null && plan.report.Contains("Aday tablosu"),
            plan.candidates.Count + " grup, kişi noktası " + plan.friendPeople + ", kaynak " + (plan.layout != null ? plan.layout.describe : "-"));

        // P2
        int G = plan.groups.Count, sum = plan.groups.Sum(g => g.spots.Count);
        bool sizes = plan.groups.All(g => g.spots.Count >= FloodSliceLayout.GroupSizeMin && g.spots.Count <= FloodSliceLayout.GroupSizeMax);
        Check("P2 Plan.ok", plan.ok, plan.ok ? "ok" : "failReason: " + plan.failReason);
        Check("P2 grup sayısı G ∈ [6, 7] (8..10 UYARI; < 6 ya da > 10 FAIL)", G >= FloodSliceLayout.RescueGroupsMin && G <= FloodSliceLayout.RescueGroupsWarnMax,
            "G = " + G + (G < FloodSliceLayout.RescueGroupsMin || G > FloodSliceLayout.RescueGroupsWarnMax ? " — SÖZLEŞME ÖNERİSİ raporda (yukarıda)" : ""));
        if (G > FloodSliceLayout.RescueGroupsMax && G <= FloodSliceLayout.RescueGroupsWarnMax)
            Warn("P2 grup sayısı " + G + " hedef aralığın (6-7) üstünde", "7 ve 6 grupla görünürlük kotası ya da Σ kapasite ≥ 20 tutmadı (plan raporuna bak)");
        Check("P2 Σ kişi == 20, her grup 2 ≤ k ≤ 4", sum == FloodSliceLayout.RescuePeople && sizes && plan.rescuableCount == sum,
            "Σ " + sum + ", k: " + string.Join("/", plan.groups.Select(g => g.spots.Count.ToString(Inv))));

        // P3
        bool noDup = plan.groups.All(g => g.variants.Count == g.spots.Count && g.variants.Distinct().Count() == g.variants.Count);
        var counts = new Dictionary<string, int>();
        for (int i = 0; i < FloodSliceLayout.VillagerVariantCount; i++) counts[FloodSliceLayout.VillagerVariant(i)] = 0;
        bool known = true;
        foreach (var g in plan.groups) foreach (string v in g.variants) { if (counts.ContainsKey(v)) counts[v]++; else known = false; }
        Check("P3 aynı grupta aynı varyant yok; 12 varyantın her biri ≥ 1 kez (kurtarılacaklarda)", noDup && known && counts.Values.All(n => n >= 1),
            string.Join(", ", counts.Select(kv => kv.Key + "×" + kv.Value)));

        // P4
        float minGroup = float.PositiveInfinity, minDecor = float.PositiveInfinity;
        foreach (var g in plan.groups)
            for (int i = 0; i < g.spots.Count; i++)
                for (int j = i + 1; j < g.spots.Count; j++) minGroup = Mathf.Min(minGroup, HDist(g.spots[i].position, g.spots[j].position));
        for (int i = 0; i < plan.decor.Count; i++)
            for (int j = i + 1; j < plan.decor.Count; j++) minDecor = Mathf.Min(minDecor, HDist(plan.decor[i].position, plan.decor[j].position));
        Check("P4 aralık: grup içi yatay ≥ 0.7 m, dekor arası ≥ 0.8 m", minGroup >= FloodSliceLayout.SpotMinSpacing && minDecor >= FloodSliceLayout.DecorMinSpacing,
            "grup içi en küçük " + Fm(minGroup) + " m, dekor en küçük " + Fm(minDecor) + " m");

        // P5 (bağımsız ölçüm)
        Physics.SyncTransforms();
        int spotN = 0, badGround = 0, badCapsule = 0; float worstDy = 0f;
        foreach (var s in plan.groups.SelectMany(g => g.spots).Concat(plan.decor))
        {
            spotN++;
            float bd = float.PositiveInfinity, hy = float.NaN;
            foreach (var h in Physics.RaycastAll(s.position + Vector3.up * 0.5f, Vector3.down, 2f, ~0, QueryTriggerInteraction.Ignore))
                if (h.distance < bd && (UnderName(h.collider, "Arazi") || UnderName(h.collider, "Yapilar"))) { bd = h.distance; hy = h.point.y; }
            float dy = float.IsNaN(hy) ? float.PositiveInfinity : Mathf.Abs(hy - s.position.y);
            if (!float.IsInfinity(dy)) worstDy = Mathf.Max(worstDy, dy);
            if (!(dy <= 0.05f)) badGround++;
            foreach (var c in Physics.OverlapCapsule(s.position + Vector3.up * 0.35f, s.position + Vector3.up * 1.25f, 0.22f, ~0, QueryTriggerInteraction.Ignore))
                if (UnderName(c, "Yapilar")) { badCapsule++; break; }
        }
        Check("P5 her nokta: 0.5 m yukarıdan Raycast Arazi/Yapilar'a y ± 0.05; kapsül (r 0.22) Yapilar'a değmez", spotN > 0 && badGround == 0 && badCapsule == 0,
            spotN + " nokta, zemin tutmayan " + badGround + ", kapsülü değen " + badCapsule + ", en büyük |Δy| " + F3(worstDy) + " m");

        // P6
        bool depthOk = true, flowOk = true, nearOk = true, distOk = true, sorted = true;
        float minDepth = float.PositiveInfinity, maxFlow = 0f, maxDockCenter = 0f, maxDist = 0f; int shallow = 0;
        for (int i = 0; i < plan.groups.Count; i++)
        {
            var c = plan.groups[i].source;
            float depth = Valley.Depth(c.dock.x, c.dock.z), flow = Valley.Flow(c.dock.x, c.dock.z).magnitude;
            float dc = HDist(c.dock, c.center), dm = HDist(c.dock, mooring);
            minDepth = Mathf.Min(minDepth, depth); maxFlow = Mathf.Max(maxFlow, flow); maxDockCenter = Mathf.Max(maxDockCenter, dc); maxDist = Mathf.Max(maxDist, dm);
            if (!c.hasDock || depth < c.minDockDepthUsed || depth < 0.7f) depthOk = false;
            if (c.minDockDepthUsed < 1.0f) shallow++;
            if (flow > 1.5f) flowOk = false;
            if (dc > 12f) nearOk = false;
            if (dm > FloodSliceLayout.DockDistanceMax || Mathf.Abs(dm - c.dockDistance) > 1e-3f) distOk = false;
            if (i > 0 && plan.groups[i - 1].source.dockDistance > c.dockDistance) sorted = false;
        }
        Check("P6 her grup: yanaşma Depth ≥ 1.0 (ya da gerekçeli 0.7), |Flow| ≤ 1.5, |dock − merkez| ≤ 12 m, demire ≤ 400 m, uzaklık artan sırada",
            plan.groups.Count > 0 && depthOk && flowOk && nearOk && distOk && sorted,
            "en sığ " + Fm(minDepth) + " m, en hızlı akıntı " + F2(maxFlow) + " m/s, en büyük dock-merkez " + F1(maxDockCenter) + " m, en uzak " + F0(maxDist) + " m, sıralı " + sorted + ", 0.7 ile kabul edilen " + shallow);
        if (shallow > 0) Warn("P6 " + shallow + " grupta yanaşma derinliği 1.0 ile bulunamadı, 0.7 ile kabul edildi", "aday tablosunda minDerinlik sütunu");

        // P7
        Transform ignore = null;
        foreach (var tp in UnityEngine.Object.FindObjectsByType<ThirdPersonPlayer>(FindObjectsInactive.Include, FindObjectsSortMode.None)) if (tp.gameObject.scene == scene) { ignore = tp.transform; break; }
        int needV = FloodSliceLayout.VisibleGroupsMin(G), vis = 0, mismatch = 0, visPlaced = 0;
        foreach (var g in plan.groups)
        {
            bool again = FloodVillagerPlacer.VisibleFromShore(g.source.spots.Select(s => s.position).ToList(), ignore, out Vector3 eye2);
            if (again != g.source.visibleFromShore || (again && (eye2 - g.source.seenFrom).sqrMagnitude > 1e-8f)) mismatch++;
            if (g.source.visibleFromShore) vis++;
            if (FloodVillagerPlacer.VisibleFromShore(g.spots.Select(s => s.position).ToList(), ignore, out _)) visPlaced++;
        }
        Check("P7 görünür seçilen grup ≥ VisibleGroupsMin(G); ikinci bağımsız çağrı aynı sonuç", vis >= needV && mismatch == 0 && vis == plan.visibleGroups,
            "görünür " + vis + " / " + G + ", gereken " + needV + ", farklı çıkan " + mismatch + "; yalnız yerleştirilen k noktayla görünür " + visPlaced);
        if (visPlaced < needV) Warn("P7 yalnız yerleştirilen k noktayla görünür grup " + visPlaced + " < " + needV, "aday noktalarının tamamıyla " + vis + "; görev köylüleri k noktadan sayacak");

        // P8
        bool decorRules = true; float decorMaxDepth = float.NegativeInfinity, decorMinKey = float.PositiveInfinity, decorMinDrop = float.PositiveInfinity;
        foreach (var s in plan.decor)
        {
            float depth = Valley.Depth(s.position.x, s.position.z);
            decorMaxDepth = Mathf.Max(decorMaxDepth, depth);
            float key = Mathf.Min(HDist(s.position, desk), Mathf.Min(HDist(s.position, spawn), HDist(s.position, boarding)));
            decorMinKey = Mathf.Min(decorMinKey, key);
            float drop = float.PositiveInfinity;
            for (int i = 0; i < FloodSliceLayout.DropPointCount; i++) drop = Mathf.Min(drop, HDist(s.position, FloodSliceLayout.DropPointBase(i)));
            decorMinDrop = Mathf.Min(decorMinDrop, drop);
            if (depth > -0.5f || key < 2.5f || drop < 1.5f) decorRules = false;
        }
        Check("P8 dekor: en çok 6; hepsi Depth ≤ −0.5; masa/doğma/biniş ≥ 2.5 m; her DropPointBase ≥ 1.5 m",
            plan.decor.Count <= FloodSliceLayout.DecorPeopleMax && plan.decorVariants.Count == plan.decor.Count && decorRules,
            plan.decor.Count + " dekor, en büyük Depth " + Fm(decorMaxDepth) + ", masa/doğma/binişe en yakın " + Fm(decorMinKey) + " m, indirme noktasına en yakın " + Fm(decorMinDrop) + " m");
        if (plan.decor.Count < FloodSliceLayout.DecorPeopleMin) Warn("P8 dekor köylü " + plan.decor.Count + " < " + FloodSliceLayout.DecorPeopleMin, "Pad noktaları koşulları geçemedi (plan raporunda elenenler)");
        Check("P8 plan iki kez çağrılınca aynı (nokta ≤ 1e-4, varyantlar aynı)", SamePlan(plan, plan2, out string diff), diff);

        // P9 yön: kurtarılacak her köylü kendi grubunun yanaşma noktasına, dekor demire (suya/iskeleye) dönük
        float maxFace = 0f, maxDecorFace = 0f; string worstFace = "-";
        for (int gi = 0; gi < plan.groups.Count; gi++)
            foreach (var s in plan.groups[gi].spots)
            {
                float a = FacingError(s.position, s.yawDeg, plan.groups[gi].source.dock);
                if (a > maxFace) { maxFace = a; worstFace = "sıra " + (gi + 1) + " key " + plan.groups[gi].source.key; }
            }
        foreach (var s in plan.decor) maxDecorFace = Mathf.Max(maxDecorFace, FacingError(s.position, s.yawDeg, mooring));
        Check("P9 her kurtarılacak köylünün ileri yönü ile grubun yanaşma noktasına yatay yön arası ≤ 20°; dekor demire ≤ 20°", plan.groups.Count > 0 && maxFace <= 20f && maxDecorFace <= 20f,
            "en büyük açı " + F2(maxFace) + "° (" + worstFace + "), dekor en büyük " + F2(maxDecorFace) + "°");

        // P10 yapı açıklığı: kök ekseninden en yakın statik collider'a yatay ≥ 0.30 m (yerleşimin kapsül ölçümü + bağımsız yatay ışın ölçümü)
        float minPlaced = float.PositiveInfinity, minRay = float.PositiveInfinity; string worstClear = "-"; int badClear = 0, nClear = 0;
        var perGroup = new List<string>();
        for (int gi = 0; gi < plan.groups.Count; gi++)
        {
            var vals = new List<string>();
            foreach (var s in plan.groups[gi].spots)
            {
                nClear++;
                float cl = FloodVillagerPlacer.StructureClearance(s.position), rc = RayClearance(s.position);
                vals.Add(F2(Mathf.Min(cl, rc)));
                if (Mathf.Min(cl, rc) < minPlaced) { minPlaced = Mathf.Min(cl, rc); worstClear = "sıra " + (gi + 1) + " key " + plan.groups[gi].source.key; }
                minRay = Mathf.Min(minRay, rc);
                if (cl < FloodVillagerPlacer.StructureClearanceMin || rc < FloodVillagerPlacer.StructureClearanceMin) badClear++;
            }
            perGroup.Add((gi + 1) + "/key" + plan.groups[gi].source.key + ": " + string.Join(" ", vals));
        }
        float minDecorClear = float.PositiveInfinity;
        foreach (var s in plan.decor)
        {
            nClear++;
            float cl = Mathf.Min(FloodVillagerPlacer.StructureClearance(s.position), RayClearance(s.position));
            minDecorClear = Mathf.Min(minDecorClear, cl);
            if (cl < FloodVillagerPlacer.StructureClearanceMin) badClear++;
        }
        Check("P10 her köylü (kurtarılacak + dekor): kökten en yakın statik collider'a yatay açıklık ≥ 0.30 m (kapsül ve ışın ölçümü)", nClear > 0 && badClear == 0,
            nClear + " nokta, tutmayan " + badClear + ", kurtarılacak en küçük " + Fm(minPlaced) + " m (" + worstClear + "; ışınla en küçük " + Fm(minRay) + "), dekor en küçük " + Fm(minDecorClear) + " m | " + string.Join("; ", perGroup));
        // Plan yalnız okur: sahne kirlenmez, arkadaşın figürleri (varsa) ne silinir ne açılıp kapanır, pişmiş nokta dosyası yazılmaz.
        // Kaydedilmiş sahnede figür yoktur (başarılı kurulum siler): o durumda noktalar pişmiş veriden gelmiş olmalı.
        int friendFiguresAfter = FloodVillagerPlacer.ReadFriendPeople(scene, out GameObject friendRootAfter).Count;
        bool friendActiveAfter = friendRootAfter != null && friendRootAfter.activeSelf;
        bool bakedSame = bakedBefore == FloodFriendPoints.Exists && (!bakedBefore || File.ReadAllText(FloodFriendPoints.DataPath) == bakedTextBefore);
        bool sourceOk = plan.layout != null && plan.layout.points.Count > 0 && (friendFiguresBefore > 0 || plan.layout.fromBaked);
        Check("P8 sahne değişmedi (isDirty false); arkadaşın figürleri plan sırasında silinmedi / açılıp kapanmadı; pişmiş nokta dosyası değişmedi; figür yoksa noktalar pişmiş veriden",
            !scene.isDirty && !dirtyBefore && friendRootBefore == (friendRootAfter != null) && friendFiguresBefore == friendFiguresAfter && friendActiveBefore == friendActiveAfter && bakedSame && sourceOk,
            "isDirty " + scene.isDirty + ", figür kökü " + (friendRootBefore ? "var (" + (friendActiveBefore ? "açık" : "kapalı") + ", " + friendFiguresBefore + " figür)" : "yok") + " → " +
            (friendRootAfter != null ? "var (" + (friendActiveAfter ? "açık" : "kapalı") + ", " + friendFiguresAfter + " figür)" : "yok") + ", pişmiş dosya " + (bakedSame ? "aynı" : "DEĞİŞTİ") +
            ", nokta kaynağı " + (plan.layout != null ? plan.layout.describe : "-"));
    }

    /// yawDeg yönü ile p'den target'a yatay yön arası açı (derece).
    private static float FacingError(Vector3 p, float yawDeg, Vector3 target)
    {
        Vector3 to = target - p; to.y = 0f;
        if (to.sqrMagnitude < 1e-8f) return 0f;
        return Vector3.Angle(Quaternion.Euler(0f, yawDeg, 0f) * Vector3.forward, to);
    }

    /// Bağımsız açıklık ölçümü: kök ekseninden 0.60..1.90 m yükseklikte (0.1 m adım; diz-baş arası, kol hizası dahil) 36 yöne 1 m yatay ışın;
    /// statik collider'a en kısa isabet. Eksen (0.30..1.90 m) bir collider'ın içindeyse 0.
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

    private static bool SamePlan(FloodVillagerPlacer.Plan a, FloodVillagerPlacer.Plan b, out string diff)
    {
        diff = "aynı";
        if (a.ok != b.ok || a.groups.Count != b.groups.Count || a.decor.Count != b.decor.Count) { diff = "ok/grup/dekor sayısı farklı"; return false; }
        for (int i = 0; i < a.groups.Count; i++)
        {
            var ga = a.groups[i]; var gb = b.groups[i];
            if (ga.source.key != gb.source.key || ga.spots.Count != gb.spots.Count || !ga.variants.SequenceEqual(gb.variants)) { diff = "grup " + i + " farklı"; return false; }
            for (int j = 0; j < ga.spots.Count; j++)
                if (Vector3.Distance(ga.spots[j].position, gb.spots[j].position) > 1e-4f) { diff = "grup " + i + " nokta " + j + " farklı"; return false; }
            if (Vector3.Distance(ga.source.dock, gb.source.dock) > 1e-4f) { diff = "grup " + i + " yanaşma farklı"; return false; }
        }
        for (int j = 0; j < a.decor.Count; j++)
            if (Vector3.Distance(a.decor[j].position, b.decor[j].position) > 1e-4f) { diff = "dekor " + j + " farklı"; return false; }
        if (!a.decorVariants.SequenceEqual(b.decorVariants)) { diff = "dekor varyantları farklı"; return false; }
        return true;
    }

    // ================================================================== Aşama Z: kurulum (bellekte) + kopya

    private static bool SetupZ(Scene scene)
    {
        Line("---- Aşama Z: sürücü koltuğu ----");
        var player = UnityEngine.Object.FindAnyObjectByType<ThirdPersonPlayer>(FindObjectsInactive.Include);
        var orbit = UnityEngine.Object.FindAnyObjectByType<OrbitCamera>(FindObjectsInactive.Include);
        if (player == null || orbit == null) { Fail("Z kurulum: sahnede oyuncu / OrbitCamera", "oyuncu " + (player != null) + ", kamera " + (orbit != null)); return false; }

        // Gerçek dilim nesneleri (varsa) yalnız kopyada kapatılır
        foreach (string n in SliceRoots)
        {
            int count = 0;
            foreach (var t in UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (t.name == n && t.gameObject.scene == scene && t.gameObject.activeSelf) { t.gameObject.SetActive(false); count++; }
            if (count > 0) Line("Kopyada kapatılan gerçek dilim nesnesi: " + n + " ×" + count);
        }

        var boat = FloodBoatFactory.Create(null, mooring, FloodSliceLayout.MooringYawDeg);
        if (boat.gameObject.scene != scene) SceneManager.MoveGameObjectToScene(boat.gameObject, scene);
        var spot = new GameObject(BoardingSpotName);
        spot.transform.SetPositionAndRotation(FloodSliceLayout.BoardingSpot(), Quaternion.Euler(0f, 90f, 0f));
        if (spot.scene != scene) SceneManager.MoveGameObjectToScene(spot, scene);
        var seat = boat.gameObject.AddComponent<FloodBoatSeat>();
        seat.boat = boat; seat.player = player; seat.orbitCamera = orbit; seat.boardingSpot = spot.transform;

        madeGorev = !Directory.Exists(GorevDir); madeVerify = !Directory.Exists(VerifyDir);
        Directory.CreateDirectory(VerifyDir);
        AssetDatabase.Refresh();
        if (!EditorSceneManager.SaveScene(scene, CopyPath, true)) { Fail("Z kurulum: kopya kaydı", CopyPath); return false; }
        EditorSceneManager.OpenScene(CopyPath, OpenSceneMode.Single);   // asıl Sel sahnesindeki bellek değişiklikleri kaydedilmeden atılır

        // Z1 serileşme (kopya, Play öncesi)
        var s2 = UnityEngine.Object.FindAnyObjectByType<FloodBoatSeat>();
        if (s2 == null) { Fail("Z1 kopyada koltuk", "FloodBoatSeat bulunamadı"); return false; }
        bool refs = s2.boat != null && s2.player != null && s2.orbitCamera != null && s2.boardingSpot != null;
        Check("Z1 serileşme: seat.boat / player / orbitCamera / boardingSpot dolu", refs,
            "boat " + Name(s2.boat) + ", player " + Name(s2.player) + ", kamera " + Name(s2.orbitCamera) + ", biniş " + Name(s2.boardingSpot));
        if (!refs) return false;
        float me = Vector3.Distance(s2.boat.MooringPoint, mooring);
        bool depth = HullDepth(s2.boat.MooringPoint, s2.boat.MooringYawDeg, out float cornerMin, out float propDepth);
        Check("Z1 boat.MooringPoint kurulumla ≤ 1e-3; köşe Depth ≥ 0.80, pervane ≥ 0.90", me <= 1e-3f && depth && s2.boat.Mode == BoatMode.Moored,
            "sapma " + me.ToString("E1", Inv) + " m, köşe " + F3(cornerMin) + ", pervane " + F3(propDepth) + ", mod " + s2.boat.Mode);
        Vector3 bp = s2.boardingSpot.position;
        float hull = s2.HullDistance(bp, out _);
        Check("Z1 biniş noktası Depth ≤ 0 ve gövde kutusuna ≤ boardRange − 0.3", Valley.Depth(bp.x, bp.z) <= 0f && hull <= s2.boardRange - 0.3f,
            "Depth " + F3(Valley.Depth(bp.x, bp.z)) + ", gövdeye " + F3(hull) + " m (sınır " + F2(s2.boardRange - 0.3f) + ")");
        Physics.SyncTransforms();
        float gy = float.NaN, gd = float.PositiveInfinity;
        foreach (var h in Physics.RaycastAll(bp + Vector3.up * 1f, Vector3.down, 3f, ~0, QueryTriggerInteraction.Ignore))
            if (h.distance < gd && UnderName(h.collider, "Arazi")) { gd = h.distance; gy = h.point.y; }
        Line("  bilgi: biniş noktası y " + F3(bp.y) + " (Valley.TerrainHeight), altındaki Arazi collider'ı y " + F3(gy) + " → fark " + F3(bp.y - gy) + " m (oyuncu bu kadar düşer)");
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
                var seat = UnityEngine.Object.FindAnyObjectByType<FloodBoatSeat>();
                FloodLink.Interaction = new FakeInteraction { seat = seat };
                Line("Tur " + round + ": Play ilk karesi (kare " + Time.frameCount + "), FloodLink.Interaction = taklit (PlayerAboard = seat.PlayerAboard)");
                scenario = round == 1 ? Round1() : Round2();
            }
            catch (Exception e) { Fail("Play başlangıcı istisna", e.ToString()); EndPlay(); }
        }
        else if (state == PlayModeStateChange.ExitingPlayMode)
        {
            if (!finishing) { Fail("Play doğrulama bitmeden durdu", "tur " + round); finishing = true; }
            scenario = null;
            FloodLink.Interaction = null;
        }
        else if (state == PlayModeStateChange.EnteredEditMode)
        {
            if (round == 1 && finishing && scenarioCompleted)
            {
                round = 2; finishing = false; scenarioCompleted = false;
                SaveSession();
                enterStarted = EditorApplication.timeSinceStartup;
                EditorApplication.delayCall += () => { if (running) EditorApplication.EnterPlaymode(); };
            }
            else Complete();
        }
    }

    private static bool scenarioCompleted;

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
            if (EditorApplication.timeSinceStartup - enterStarted > 420.0) throw new TimeoutException("Play 420 sn'yi aştı (tur " + round + ")");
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

    private static IEnumerator Round1()
    {
        yield return null;
        var mission = SelVadisiMission.Instance;
        var seat = UnityEngine.Object.FindAnyObjectByType<FloodBoatSeat>();
        if (mission == null || seat == null || seat.boat == null || seat.player == null || seat.boardingSpot == null)
            throw new InvalidOperationException("Görev / koltuk / bot / oyuncu / biniş noktası hazır değil.");
        var boat = seat.boat; var player = seat.player; var orbit = seat.orbitCamera;
        var interaction = player.GetComponent<PlayerInteraction>();
        var reader = player.GetComponent<PlayerInputReader>();
        var fall = player.GetComponent<PlayerFallRespawn>();
        var cc = player.GetComponent<CharacterController>();
        Vector3 spot = seat.boardingSpot.position;
        float playT0 = Time.time, maxMoorDev = 0f;
        int water0 = mission.WaterRespawns;
        Func<float> moorDev = () => HDist(boat.transform.position, boat.MooringPoint);

        // ---- Z2: biniş noktasında ----
        foreach (var w in Wait(0.5f)) { maxMoorDev = Mathf.Max(maxMoorDev, moorDev()); yield return null; }
        player.Teleport(spot, FaceTo(spot, boat.transform.position));
        float t = Time.time; float canAt = -1f;
        while (Time.time - t < 2f)
        {
            if (canAt < 0f && seat.CanBoard()) canAt = Time.time - t;
            maxMoorDev = Mathf.Max(maxMoorDev, moorDev());
            yield return null;
        }
        string hint = interaction != null ? interaction.CurrentHint : null;
        Check("Z2 biniş noktasında (yüz bota) 0.3 sn içinde CanBoard, PlayerInteraction.CurrentHint == \"\"", canAt >= 0f && canAt <= 0.3f && interaction != null && string.IsNullOrEmpty(hint),
            "CanBoard " + (canAt >= 0f ? F2(canAt) + " sn'de" : "olmadı") + ", ipucu '" + hint + "', gövdeye " + F2(seat.HullDistance(player.transform.position, out _)) + " m, oyuncu " + V(player.transform.position));
        Check("Z2 biniş noktasında 2 sn WaterRespawns değişmez", mission.WaterRespawns == water0, water0 + " → " + mission.WaterRespawns);

        // ---- Z2b: suyun içinde, bota yakın ----
        float zb = spot.z, xb = Valley.PadEdgeX + 0.3f;
        Vector3 shallow = new Vector3(xb, Valley.TerrainHeight(xb, zb) + 0.02f, zb);
        player.Teleport(shallow, FaceTo(shallow, boat.transform.position));
        t = Time.time; canAt = -1f;
        while (Time.time - t < 1.5f)
        {
            if (canAt < 0f && seat.CanBoard()) canAt = Time.time - t;
            maxMoorDev = Mathf.Max(maxMoorDev, moorDev());
            yield return null;
        }
        Check("Z2b oyuncu x = PadEdgeX + 0.3 (yüz bota): CanBoard, 1.5 sn WaterRespawns değişmez", canAt >= 0f && seat.CanBoard() && mission.WaterRespawns == water0,
            "CanBoard " + (canAt >= 0f ? F2(canAt) + " sn'de" : "olmadı") + ", sonda " + seat.CanBoard() + ", su " + water0 + " → " + mission.WaterRespawns + ", derinlik " + F2(Valley.WaterLevel(player.transform.position.z) - player.transform.position.y) +
            " m, oyuncu " + V(player.transform.position));

        // demirli bot 10 sn
        player.Teleport(spot, FaceTo(spot, boat.transform.position));
        while (Time.time - playT0 < 10f) { maxMoorDev = Mathf.Max(maxMoorDev, moorDev()); yield return null; }
        Check("Z2 demirli bot 10 sn'de demirden ≤ 0.3 m", maxMoorDev <= 0.3f && boat.Mode == BoatMode.Moored, "en büyük sapma " + F3(maxMoorDev) + " m, süre " + F1(Time.time - playT0) + " sn");

        // ---- Z3: biniş ----
        var wasBehaviours = player.GetComponents<Behaviour>().Where(b => b.enabled).ToList();
        var wasColliders = player.GetComponentsInChildren<Collider>().Where(c => c.enabled).ToList();
        int presses0 = reader != null ? reader.InteractPresses : -1;
        float camDist0 = orbit.distance, camPivot0 = orbit.pivotHeight; Transform camIgnore0 = orbit.obstructionIgnoreRoot;
        Transform parent0 = player.transform.parent;
        bool canBoard = seat.CanBoard();
        bool boarded = seat.TryBoard();
        float seatErr0 = boat.DriverSeat != null ? Vector3.Distance(player.transform.position, boat.DriverSeat.position) : float.NaN;
        yield return null;
        float seatErr1 = boat.DriverSeat != null ? Vector3.Distance(player.transform.position, boat.DriverSeat.position) : float.NaN;
        Check("Z3 TryBoard → aynı ve sonraki karede kök DriverSeat'e ≤ 0.01 m", canBoard && boarded && seatErr0 <= 0.01f && seatErr1 <= 0.01f && player.transform.parent == boat.DriverSeat,
            "CanBoard " + canBoard + ", TryBoard " + boarded + ", sapma " + F4(seatErr0) + " / " + F4(seatErr1) + " m");
        bool offAll = !player.enabled && reader != null && !reader.enabled && interaction != null && !interaction.enabled && fall != null && !fall.enabled && cc != null && !cc.enabled;
        Check("Z3 ThirdPersonPlayer, PlayerInputReader, PlayerInteraction, PlayerFallRespawn, CharacterController kapalı", offAll,
            "TPP " + player.enabled + ", girdi " + (reader != null && reader.enabled) + ", etkileşim " + (interaction != null && interaction.enabled) + ", düşme " + (fall != null && fall.enabled) + ", CC " + (cc != null && cc.enabled) +
            " | kapatılan: " + string.Join(", ", wasBehaviours.Where(b => !b.enabled).Select(b => b.GetType().Name)) + " + " + wasColliders.Count(c => !c.enabled) + " collider");
        Check("Z3 InteractPresses değişmedi, Mode Driven, PlayerAboard, Payload 80, FloodLink.PlayerAboard", reader != null && reader.InteractPresses == presses0 && boat.Mode == BoatMode.Driven && seat.PlayerAboard &&
            Mathf.Abs(boat.Payload - 80f) <= 1e-3f && seat.Boardings == 1 && FloodLink.PlayerAboard && GameNotice.LastMessage == FloodBoatSeat.NoticeBoarded,
            "basış " + presses0 + " → " + (reader != null ? reader.InteractPresses : -1) + ", mod " + boat.Mode + ", yük " + F1(boat.Payload) + ", biniş " + seat.Boardings + ", bildirim '" + GameNotice.LastMessage + "'");
        Check("Z3 kamera: distance " + F1(seat.driveCameraDistance) + ", pivotHeight " + F1(seat.driveCameraPivotHeight) + ", obstructionIgnoreRoot = bot",
            Mathf.Approximately(orbit.distance, seat.driveCameraDistance) && Mathf.Approximately(orbit.pivotHeight, seat.driveCameraPivotHeight) && orbit.obstructionIgnoreRoot == boat.transform,
            "distance " + F2(orbit.distance) + ", pivot " + F2(orbit.pivotHeight) + ", yok sayılan " + Name(orbit.obstructionIgnoreRoot));
        foreach (var w in Wait(0.8f)) yield return null;
        var anim = player.animator != null ? player.animator : player.GetComponent<Animator>();
        bool hasSeated = anim != null && anim.runtimeAnimatorController != null && anim.parameters.Any(p => p.name == "Seated" && p.type == AnimatorControllerParameterType.Int);
        if (hasSeated) Check("Z3 Animator Seated == 1", anim.GetInteger("Seated") == 1, "Seated " + anim.GetInteger("Seated") + ", durum " + (anim.GetCurrentAnimatorStateInfo(0).IsName(ServiceVanDriver.StateDriveSeated) ? ServiceVanDriver.StateDriveSeated : "başka"));
        else Warn("Z3 Animator'da int 'Seated' parametresi yok", anim != null ? "denetleyici " + Name(anim.runtimeAnimatorController) : "Animator yok");
        Transform hips = anim != null && anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.Hips) : null;
        if (hips != null)
        {
            Vector3 hl = boat.transform.InverseTransformPoint(hips.position);
            Check("Z3 oyuncu kalça kemiği bot yerel z ∈ [−1.28, −0.92] (binişten 0.8 sn sonra)", hl.z >= -1.28f && hl.z <= -0.92f, "kalça bot-yerel " + V(hl));
        }
        else Warn("Z3 kalça kemiği bulunamadı", "Humanoid " + (anim != null && anim.isHuman));

        // ---- Z4: sürüş ----
        seat.SetTestInput(true, 1f, 0f);
        foreach (var w in Wait(5f)) yield return null;
        float speed = boat.HorizontalSpeed;
        Check("Z4 SetTestInput(true, 1, 0) 5 sn → yatay hız ≥ 4 m/s; oyuncu bağlı; WaterRespawns değişmedi",
            speed >= 4f && player.transform.parent == boat.DriverSeat && player.transform.localPosition.magnitude <= 0.01f && mission.WaterRespawns == water0 && boat.Throttle > 0.99f,
            "hız " + F2(speed) + " m/s, gaz " + F2(boat.Throttle) + ", yol " + F1(HDist(boat.transform.position, mooring)) + " m, kök yerel sapma " + F4(player.transform.localPosition.magnitude) + ", su " + mission.WaterRespawns);
        // ---- Z4b: HasInput (gaz ya da dümen eşik üstünde; bot modundan bağımsız) ----
        {
            bool hiGas = seat.HasInput;
            seat.SetTestInput(true, 0f, -0.5f); bool hiSteer = seat.HasInput;
            seat.SetTestInput(true, 0.03f, -0.03f); bool hiSmall = seat.HasInput;
            seat.SetTestInput(true, 0f, 0f); bool hiZero = seat.HasInput;
            boat.MoorAt(boat.MooringPoint, boat.MooringYawDeg);
            seat.SetTestInput(true, 1f, 0f); bool hiMoored = seat.HasInput;
            boat.SetDriven();
            Check("Z4b HasInput: gaz 1 → true, dümen −0.5 → true, ±0.03 (eşik " + F2(seat.inputEps) + ") → false, 0 → false, bot demirliyken gaz 1 → true",
                hiGas && hiSteer && !hiSmall && !hiZero && hiMoored,
                "gaz " + hiGas + ", dümen " + hiSteer + ", küçük " + hiSmall + ", sıfır " + hiZero + ", demirliyken " + hiMoored);
            seat.SetTestInput(true, 1f, 0f);
        }

        // ---- Z5: hareket hâlinde iniş reddi ----
        seat.SetTestInput(true, 0f, 0f);
        boat.PlaceOnWater(mooring, FloodSliceLayout.MooringYawDeg);
        yield return null;
        seat.SetTestInput(true, 1f, 0f);
        foreach (var w in Wait(2f)) yield return null;
        int exits0 = seat.Exits;
        float sp5 = boat.HorizontalSpeed;
        bool can5 = seat.CanExit(out _);
        bool exit5 = seat.TryExit();
        Check("Z5 tam gazda 2 sn sonra TryExit → false, hâlâ botta, Exits değişmedi, bildirim NoticeMoving",
            !exit5 && !can5 && seat.PlayerAboard && seat.Exits == exits0 && player.transform.parent == boat.DriverSeat && GameNotice.LastMessage == FloodBoatSeat.NoticeMoving,
            "hız " + F2(sp5) + " m/s, CanExit " + can5 + ", TryExit " + exit5 + ", bildirim '" + GameNotice.LastMessage + "'");

        // ---- Z6: demirde iniş ----
        seat.SetTestInput(false);
        boat.PlaceOnWater(mooring, FloodSliceLayout.MooringYawDeg);
        foreach (var w in Wait(0.3f)) yield return null;
        float sp6 = seat.ExitSpeed, d6 = HDist(boat.transform.position, boat.MooringPoint);
        bool can6 = seat.CanExit(out Vector3 exitPoint);
        bool landOk = seat.GroundedExitPoint(out Vector3 land);
        // bağımsız ölçüm: biniş noktasının altındaki Arazi collider'ı
        float gy6 = float.NaN, gd6 = float.PositiveInfinity;
        foreach (var h in Physics.RaycastAll(spot + Vector3.up * 1f, Vector3.down, 3f, ~0, QueryTriggerInteraction.Ignore))
            if (h.distance < gd6 && UnderName(h.collider, "Arazi")) { gd6 = h.distance; gy6 = h.point.y; }
        Check("Z6 iniş hedefi zemine oturtuldu: yatay = biniş noktası, y = altındaki Arazi collider'ı (≤ 0.01 m)",
            landOk && HDist(land, spot) <= 1e-3f && Mathf.Abs(land.y - gy6) <= 0.01f && Vector3.Distance(exitPoint, land) <= 1e-4f,
            "oturtulan y " + F3(land.y) + ", analitik y " + F3(spot.y) + ", fark " + F3(spot.y - land.y) + " m, bağımsız Arazi y " + F3(gy6) + ", zemin bulundu " + landOk);
        Check("Z6 bot demirde, test girdisi kapalı, hız ≤ 0.5 → CanExit true", can6 && sp6 <= 0.5f,
            "iniş hızı (suya/yere göre küçüğü) " + F3(sp6) + " m/s, yere göre " + F3(boat.HorizontalSpeed) + ", demire " + F2(d6) + " m, CanExit " + can6);
        water0 = mission.WaterRespawns;
        bool exit6 = seat.TryExit();
        float tExit = Time.time, reachedAt = -1f;
        while (Time.time - tExit < 1f)
        {
            yield return null;
            if (reachedAt < 0f && HDist(player.transform.position, land) <= 0.10f && Mathf.Abs(player.transform.position.y - land.y) <= 0.05f) reachedAt = Time.time - tExit;
        }
        float posH = HDist(player.transform.position, land), posV = player.transform.position.y - land.y;
        var stillOffB = wasBehaviours.Where(b => b != null && !b.enabled).Select(b => b.GetType().Name).ToList();
        int stillOffC = wasColliders.Count(c => c != null && !c.enabled);
        Check("Z6 TryExit → 1 sn içinde oyuncu zemine oturtulmuş iniş noktasında (yatay ≤ 0.10 m, düşey ≤ 0.05 m), CharacterController açık",
            exit6 && reachedAt >= 0f && posH <= 0.10f && Mathf.Abs(posV) <= 0.05f && cc != null && cc.enabled && player.transform.parent == parent0 && Vector3.Distance(seat.LastExitPoint, land) <= 1e-4f,
            "TryExit " + exit6 + ", " + (reachedAt >= 0f ? F2(reachedAt) + " sn'de vardı" : "varmadı") + ", 1. sn'de yatay " + F3(posH) + " m, düşey " + F3(posV) + " m, oyuncu " + V(player.transform.position) + ", LastExitPoint " + V(seat.LastExitPoint));
        Check("Z6 indikten sonra HasInput false (koltuk boş)", !seat.HasInput && !seat.PlayerAboard, "HasInput " + seat.HasInput);
        Check("Z6 kapatılan bileşenlerin tamamı açık", stillOffB.Count == 0 && stillOffC == 0,
            wasBehaviours.Count + " bileşen (" + string.Join(", ", wasBehaviours.Select(b => b.GetType().Name)) + ") + " + wasColliders.Count + " collider; hâlâ kapalı: " +
            (stillOffB.Count == 0 ? "yok" : string.Join(", ", stillOffB)) + " / " + stillOffC + " collider");
        Check("Z6 Mode Moored, Payload 0, Exits 1, PlayerAboard false; kamera değerleri bininceki değerlere eşit",
            boat.Mode == BoatMode.Moored && Mathf.Abs(boat.Payload) <= 1e-3f && seat.Exits == exits0 + 1 && !seat.PlayerAboard && !FloodLink.PlayerAboard &&
            Mathf.Approximately(orbit.distance, camDist0) && Mathf.Approximately(orbit.pivotHeight, camPivot0) && orbit.obstructionIgnoreRoot == camIgnore0,
            "mod " + boat.Mode + ", yük " + F1(boat.Payload) + ", iniş " + seat.Exits + ", distance " + F2(orbit.distance) + " (önce " + F2(camDist0) + "), pivot " + F2(orbit.pivotHeight) + " (önce " + F2(camPivot0) + "), yok sayılan " + Name(orbit.obstructionIgnoreRoot));
        foreach (var w in Wait(1f)) yield return null;
        Check("Z6 inişten sonra 2 sn WaterRespawns değişmez; oyuncu yerinde", mission.WaterRespawns == water0 && Vector3.Distance(player.transform.position, land) <= 0.1f && fall != null && fall.Respawns == 0,
            "su " + water0 + " → " + mission.WaterRespawns + ", sapma " + F3(Vector3.Distance(player.transform.position, land)) + " m");
        bool canAgain = seat.CanBoard();
        bool boardAgain = seat.TryBoard();
        yield return null;
        bool aboardAgain = seat.PlayerAboard && player.transform.parent == boat.DriverSeat && boat.Mode == BoatMode.Driven && Mathf.Abs(boat.Payload - 80f) <= 1e-3f;
        // ---- Z6b: DEMİRLİ (Mode Moored, demir yayı tutuyor), girdisiz botta 30 sn CanExit kesintisiz ----
        foreach (var w in Wait(seat.lockoutSeconds + 0.1f)) yield return null;
        boat.MoorAt(mooring, FloodSliceLayout.MooringYawDeg);
        float tHold = Time.time, holdBroke = -1f, holdMaxSpeed = 0f, holdMaxRel = 0f, holdMaxDev = 0f; int holdFrames = 0; string holdWhy = "";
        while (Time.time - tHold < 30f)
        {
            yield return null;
            holdFrames++;
            Vector3 hv = boat.Body.linearVelocity; Vector2 hf = Valley.Flow(boat.transform.position.x, boat.transform.position.z);
            holdMaxSpeed = Mathf.Max(holdMaxSpeed, seat.ExitSpeed);
            holdMaxRel = Mathf.Max(holdMaxRel, new Vector2(hv.x - hf.x, hv.z - hf.y).magnitude);
            holdMaxDev = Mathf.Max(holdMaxDev, HDist(boat.transform.position, boat.MooringPoint));
            if (holdBroke < 0f && !seat.CanExit(out _))
            {
                holdBroke = Time.time - tHold;
                holdWhy = "iniş hızı " + F2(seat.ExitSpeed) + ", demire " + F2(HDist(boat.transform.position, boat.MooringPoint)) + " m";
            }
        }
        Check("Z6b demirli (Mode Moored), girdisiz botta oyuncu koltukta 30 sn boyunca CanExit kesintisiz true (demirde akıntı " + F2(Valley.Flow(mooring.x, mooring.z).magnitude) + " m/s)",
            holdBroke < 0f && holdFrames > 100 && seat.PlayerAboard && boat.Mode == BoatMode.Moored,
            (holdBroke < 0f ? "kesinti yok" : F1(holdBroke) + " sn'de kesildi (" + holdWhy + ")") + ", " + holdFrames + " kare, en büyük iniş hızı " + F3(holdMaxSpeed) + " m/s (yalnız suya göre " + F2(holdMaxRel) +
            "), demirden en çok " + F2(holdMaxDev) + " m");
        // bilgi: aynı ölçüm bot Driven ve girdisizken (demir yayı yok, akıntıyla sürüklenir): 5 m koşulu ne zaman keser
        boat.SetDriven();
        boat.PlaceOnWater(mooring, FloodSliceLayout.MooringYawDeg);
        float tDrift = Time.time, driftLimit = -1f, driftMaxSpeed = 0f; string driftWhy = "";
        while (Time.time - tDrift < 30f)
        {
            yield return null;
            driftMaxSpeed = Mathf.Max(driftMaxSpeed, seat.ExitSpeed);
            if (!seat.CanExit(out _))
            {
                driftLimit = Time.time - tDrift;
                driftWhy = seat.ExitSpeed > seat.exitMaxSpeed ? "iniş hızı " + F2(seat.ExitSpeed) + " > " + F2(seat.exitMaxSpeed) : "demire " + F2(HDist(boat.transform.position, boat.MooringPoint)) + " m > " + F1(seat.exitNearMooring);
                break;
            }
        }
        Line("  bilgi: Driven ve girdisiz (sürüklenen) botta iniş " + (driftLimit >= 0f ? F1(driftLimit) + " sn sonra kapanıyor (" + driftWhy + ")" : "30 sn boyunca açık kaldı (demire " + F2(HDist(boat.transform.position, boat.MooringPoint)) + " m)") +
             ", en büyük iniş hızı " + F3(driftMaxSpeed) + " m/s, yere göre hız " + F2(boat.HorizontalSpeed) + " m/s");
        boat.PlaceOnWater(mooring, FloodSliceLayout.MooringYawDeg);
        foreach (var w in Wait(0.3f)) yield return null;
        bool exitAgain = seat.TryExit();
        yield return null;
        Check("Z6 sonra CanBoard true, TryBoard → yeniden botta; tekrar iniş başarılı",
            canAgain && boardAgain && aboardAgain && exitAgain && !seat.PlayerAboard && seat.Boardings == 2 && seat.Exits == exits0 + 2 && cc.enabled && HDist(player.transform.position, land) <= 0.10f && Mathf.Abs(player.transform.position.y - land.y) <= 0.05f,
            "CanBoard " + canAgain + ", TryBoard " + boardAgain + ", botta " + aboardAgain + ", TryExit " + exitAgain + ", biniş/iniş " + seat.Boardings + "/" + seat.Exits + ", hız " + F2(boat.HorizontalSpeed));

        // ---- Z7: demirden uzakta iniş reddi ----
        foreach (var w in Wait(0.6f)) yield return null;
        bool board7 = seat.TryBoard();
        foreach (var w in Wait(0.6f)) yield return null;
        Vector3 far = mooring + new Vector3(0f, 0f, 20f);
        boat.PlaceOnWater(far, FloodSliceLayout.MooringYawDeg);
        yield return null;
        float sp7 = seat.ExitSpeed, d7 = HDist(boat.transform.position, boat.MooringPoint);
        int exits7 = seat.Exits;
        bool can7 = seat.CanExit(out _);
        bool exit7 = seat.TryExit();
        Check("Z7 bot demirden 20 m açıkta durgun → CanExit false; TryExit → hâlâ botta, bildirim NoticeNoExit",
            board7 && sp7 <= 0.5f && d7 > seat.exitNearMooring && !can7 && !exit7 && seat.PlayerAboard && seat.Exits == exits7 && GameNotice.LastMessage == FloodBoatSeat.NoticeNoExit,
            "biniş " + board7 + ", hız " + F3(sp7) + " m/s, demire " + F1(d7) + " m, CanExit " + can7 + ", TryExit " + exit7 + ", bildirim '" + GameNotice.LastMessage + "'");
        Line("Tur 1 sonu: oyuncu botta (" + seat.Boardings + " biniş, " + seat.Exits + " iniş) ve bot demirden " + F1(d7) + " m uzaktayken Play'den çıkılıyor.");
    }

    private static IEnumerator Round2()
    {
        yield return null;
        var seat = UnityEngine.Object.FindAnyObjectByType<FloodBoatSeat>();
        var mission = SelVadisiMission.Instance;
        if (seat == null || seat.boat == null || seat.player == null) throw new InvalidOperationException("İkinci turda koltuk / bot / oyuncu yok.");
        bool aboard0 = seat.PlayerAboard; int boardings0 = seat.Boardings, exits0 = seat.Exits;
        var spawnGo = GameObject.Find(SelVadisiMissionSetup.SpawnName);
        float maxDev = 0f;
        float t = Time.time;
        while (Time.time - t < 1.5f) { maxDev = Mathf.Max(maxDev, HDist(seat.boat.transform.position, seat.boat.MooringPoint)); yield return null; }
        var player = seat.player;
        var cc = player.GetComponent<CharacterController>();
        float spawnErr = spawnGo != null ? HDist(player.transform.position, spawnGo.transform.position) : float.NaN;
        Check("Z8 ikinci Play turu: PlayerAboard false, Boardings 0, Exits 0", !aboard0 && boardings0 == 0 && exits0 == 0 && !seat.PlayerAboard && !FloodLink.PlayerAboard,
            "PlayerAboard " + aboard0 + ", biniş " + boardings0 + ", iniş " + exits0);
        Check("Z8 oyuncu doğma noktasında (≤ 0.5 m), yaya ve bileşenleri açık", spawnGo != null && spawnErr <= 0.5f && player.enabled && cc != null && cc.enabled && !player.transform.IsChildOf(seat.boat.transform) &&
            mission != null && mission.WaterRespawns == 0,
            "doğmaya " + F3(spawnErr) + " m, oyuncu " + V(player.transform.position) + ", TPP " + player.enabled + ", CC " + (cc != null && cc.enabled) + ", su " + (mission != null ? mission.WaterRespawns : -1));
        Check("Z8 bot demire ≤ 0.5 m, Mode Moored, Payload 0", maxDev <= 0.5f && seat.boat.Mode == BoatMode.Moored && Mathf.Abs(seat.boat.Payload) <= 1e-3f && Vector3.Distance(seat.boat.MooringPoint, mooring) <= 1e-3f,
            "en büyük sapma " + F3(maxDev) + " m, mod " + seat.boat.Mode + ", yük " + F1(seat.boat.Payload));
        Check("Z8 istisna yok (iki tur)", exceptions == 0, exceptions + " istisna" + (exceptionLines.Count > 0 ? ": " + string.Join(" | ", exceptionLines) : ""));
    }

    // ================================================================== bitiş

    private static void Complete()
    {
        EditorApplication.update -= Tick;
        EditorApplication.playModeStateChanged -= OnPlayMode;
        Application.logMessageReceived -= OnLog;
        FloodLink.Interaction = null;
        OrbitCamera.IgnoreSavedMode = savedIgnoreMode;
        try
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (File.Exists(CopyPath)) AssetDatabase.DeleteAsset(CopyPath);
            if (madeVerify || (Directory.Exists(VerifyDir) && Directory.GetFileSystemEntries(VerifyDir).Length == 0)) AssetDatabase.DeleteAsset(VerifyDir);
            if (madeGorev) AssetDatabase.DeleteAsset(GorevDir);
            Check("Geçici kopya silindi", !File.Exists(CopyPath), CopyPath);
        }
        catch (Exception e) { Fail("temizlik istisna", e.ToString()); }
        try { CheckGit(); }
        catch (Exception e) { Fail("git status istisna", e.ToString()); }

        running = false; round = 0;
        SessionState.EraseInt(RoundKey); SessionState.EraseString(ReportKey); SessionState.EraseBool(OkKey); SessionState.EraseBool(BatchKey);
        Line(allOk ? "FLOODSEAT VERIFY OK" : "FLOODSEAT VERIFY FAILED");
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
        bool rescueMeta = false;
        foreach (string l in lines)
        {
            string path = l.Length > 3 ? l.Substring(3).Trim().Trim('"') : l;
            if (path == "Assets/Scripts/Flood/Rescue.meta") rescueMeta = true;
            if (Array.IndexOf(OwnedFiles, path) < 0) foreign.Add(l.Trim());
        }
        Check("git status --porcelain: yalnız sahip dosyalar; Rescue.meta değişmemiş", foreign.Count == 0 && !rescueMeta,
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
