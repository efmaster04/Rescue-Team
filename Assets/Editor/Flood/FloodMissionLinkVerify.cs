using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RescueFlood;
using SelVadisi;
using SelVadisi.EditorBuild;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// M1 ayrı koşulur: SelVadisiVerify.Run. Burada yalnız sözleşme sahteleriyle M0, M2–M9 sınanır.
// Batch: -executeMethod FloodMissionLinkVerify.Run (Play tamamlanmadan -quit kullanma).
// Sahne kaydedilmez; süreler Time.time, kare kontrolleri Play sürücüsünün LateUpdate'idir.
public static class FloodMissionLinkVerify
{
    private const string ReportPath = "Captures/Flood/floodmissionlink_report.txt";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static StringBuilder report;
    private static IEnumerator scenario;
    private static bool running, finishing, allOk, batch, sceneOpened;
    private static int checks, failed;
    private static float startedAt, savedTimeScale;

    private sealed class FakeInteraction : IFloodInteraction
    {
        public bool PlayerAboard { get; set; }
        public bool HasAction { get; set; }
        public string Hint { get; set; } = "";
        public int ConsumedFrame { get; set; } = -1;
    }

    private sealed class FakeProgress : IFloodRescueProgress
    {
        public int TargetCount { get; set; } = 20;
        public int Delivered { get; set; }
        public int Aboard { get; set; }
        public bool AllDelivered { get; set; }
        public string TargetLabel { get; set; } = "Çatı · 3 kişi";
        public int TargetGroupKey { get; set; } = int.MinValue;
        public bool TargetTouched { get; set; }
        public int GroupsDelivered { get; set; }
        public readonly HashSet<int> touched = new HashSet<int>();
        public bool IsGroupTouched(int groupKey) { return touched.Contains(groupKey); }
    }

    private sealed class FakeRescuable : IFloodRescuable
    {
        public Transform Root { get; set; }
        public int GroupKey { get; set; }
        public string SpotLabel { get; set; }
        public float Mass { get; set; } = 70f;
        public int BoardOrder { get; set; }
        public RescuePose Pose { get; private set; }
        public readonly List<KeyValuePair<RescuePose, int>> calls = new List<KeyValuePair<RescuePose, int>>();
        public void SetRescuePose(RescuePose pose, int slot)
        {
            Pose = pose;
            calls.Add(new KeyValuePair<RescuePose, int>(pose, slot));
        }
    }

    private sealed class FakeSource : IFloodRescuableSource
    {
        public readonly List<IFloodRescuable> people = new List<IFloodRescuable>();
        public IReadOnlyList<IFloodRescuable> Rescuables { get { return people; } }
    }

    private static FakeSource MakeSource()
    {
        // Sahte kişiler arkadaşın çatı/balkon NOKTALARINDA durur. Figürler sahneden silindiği için (başarılı kurulum) noktalar yerleşim
        // kaynağından (sahnede figür varsa onlar, yoksa pişmiş veri) okunur ve her biri için geçici, kaydedilmeyen boş bir kök kurulur.
        var layout = FloodVillagerPlacer.ReadLayout(SceneManager.GetActiveScene());
        Require(layout.points.Count > 0, "Sahte kaynağa arkadaşın kişi noktaları gerekli (kaynak: " + layout.describe + ").");
        Line("Sahte kaynak noktaları: " + layout.describe);
        var holder = new GameObject("FloodMissionLinkVerify_Kisiler");
        holder.hideFlags = HideFlags.DontSave;
        var source = new FakeSource();
        foreach (var p in layout.points)
        {
            if (p.group < 0 || (p.loc != "Roof" && p.loc != "Balcony")) continue;
            var root = new GameObject(p.name).transform;
            root.SetParent(holder.transform, false);
            root.SetPositionAndRotation(p.position, Quaternion.Euler(0f, p.yawDeg, 0f));
            source.people.Add(new FakeRescuable { Root = root, GroupKey = p.group,
                SpotLabel = p.loc == "Roof" ? "Çatı" : "Balkon", BoardOrder = source.people.Count });
        }
        Require(source.people.Count > 0, "Sahte kaynakta çatı/balkon kişisi bulunamadı.");
        return source;
    }

    [MenuItem("Rescue Team/Sel Vadisi/Görev Bağını Doğrula")]
    public static void Menu() { Begin(false); }

    public static void Run() { Begin(true); }

    private static void Begin(bool isBatch)
    {
        if (running || EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogError("FloodMissionLinkVerify: önce Play modundan çıkın.");
            return;
        }
        report = new StringBuilder();
        running = true; finishing = false; allOk = true; batch = isBatch; sceneOpened = false;
        checks = failed = 0; scenario = null;
        Line("FLOODMISSIONLINK VERIFY " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv));
        Line("M1: SelVadisiVerify.Run ayrı batch koşusunda çalıştırılmalı.");
        try
        {
            // Kullanıcının açık sahnesini kaydetmeden veya değişikliklerini atmadan dur.
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("Açık sahnede kaydedilmemiş değişiklik var; doğrulama sahne kaydetmez.");
            EditorSceneManager.OpenScene(SVBuild.ScenePath, OpenSceneMode.Single);
            sceneOpened = true;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            EditorApplication.playModeStateChanged += OnPlayMode;
            EditorApplication.EnterPlaymode();
        }
        catch (Exception e) { Fail("hazırlık: " + e); Complete(); }
    }

    private static void OnPlayMode(PlayModeStateChange state)
    {
        if (!running) return;
        if (state == PlayModeStateChange.EnteredPlayMode)
        {
            savedTimeScale = Time.timeScale;
            try
            {
                // İlk Play karesinde, sağlayıcıların Update'inden önce; iç içe kökleri de bul.
                var transforms = UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                foreach (string name in new[] { "Flood_Kurtarma", FloodBoatSpec.RootName, FloodSliceLayout.VillagersRootName })
                {
                    int count = 0;
                    foreach (var t in transforms)
                        if (t.name == name && t.gameObject.scene.IsValid())
                        {
                            t.gameObject.SetActive(false);
                            count++;
                        }
                    Line("İlk Play karesi: " + name + " SetActive(false), adet " + count + ", kare " + Time.frameCount);
                }
                ClearLinks();
                Time.timeScale = 1f;
                startedAt = Time.time;
                scenario = Scenario();
                var driver = new GameObject("FloodMissionLinkVerify_Driver");
                driver.hideFlags = HideFlags.DontSave;
                driver.AddComponent<FloodMissionLinkVerifyDriver>();
            }
            catch (Exception e) { Fail("Play başlangıcı: " + e); EndPlay(); }
        }
        else if (state == PlayModeStateChange.ExitingPlayMode && !finishing)
        {
            Fail("Doğrulama bitmeden Play durduruldu.");
            finishing = true;
            Cleanup();
        }
        else if (state == PlayModeStateChange.EnteredEditMode) Complete();
    }

    // EditorApplication.update bir oyun karesinde birden çok kez çağrılabilir; sürücü bunu önler.
    internal static void Tick()
    {
        if (!running || finishing || scenario == null) return;
        try
        {
            if (Time.time - startedAt > 45f) throw new TimeoutException("Play süresi 45 saniyeyi aştı.");
            if (!scenario.MoveNext()) EndPlay();
        }
        catch (Exception e) { Fail("Play: " + e); EndPlay(); }
    }

    private static IEnumerator Scenario()
    {
        // Tüm Start çağrıları ve ilk görev Update'i tamamlanmış olmalı.
        yield return null;
        var mission = SelVadisiMission.Instance;
        var player = UnityEngine.Object.FindAnyObjectByType<ThirdPersonPlayer>();
        var camera = Camera.main;
        Require(mission != null && player != null && camera != null && mission.fallRespawn != null &&
            mission.fallRespawn.spawnPoint != null && mission.reportDesk != null,
            "Görev, oyuncu, kamera, yeniden doğma ve masa hazır olmalı.");
        var source = MakeSource();
        FloodLink.People = source;
        mission.RefreshGroups();
        var keys = new HashSet<int>();
        foreach (var person in source.people) keys.Add(person.GroupKey);
        int members = 0;
        bool labels = true;
        for (int i = 0; i < mission.GroupCount; i++)
        {
            members += mission.GroupSize(i);
            foreach (var person in source.people)
                if (person.GroupKey == mission.GroupKey(i))
                    labels &= mission.GroupWhere(i) == person.SpotLabel;
        }
        Check("M0 köylü kaynağı", mission.GroupsFromRescuables && mission.GroupCount == keys.Count &&
            members == source.people.Count && labels, "grup " + mission.GroupCount + ", kişi " + members + ", etiketler " + labels);
        Require(mission.GroupCount >= 2, "En az iki sahte grup gerekli.");
        var orbit = camera.GetComponent<OrbitCamera>();
        var reader = player.GetComponent<PlayerInputReader>();
        bool orbitEnabled = orbit != null && orbit.enabled, readerEnabled = reader != null && reader.enabled;
        var settings = InputSystem.settings;
        var savedBackground = settings.backgroundBehavior;
        var savedInput = settings.editorInputBehaviorInPlayMode;
        Keyboard previousKeyboard = Keyboard.current;
        Keyboard keyboard = null;
        try
        {
            if (orbit != null) orbit.enabled = false;
            if (reader != null) reader.enabled = false;
            player.SetMoveInput(Vector2.zero);
            settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            keyboard = InputSystem.AddDevice<Keyboard>("FloodMissionLinkVerify_Keyboard");
            keyboard.MakeCurrent();

            // M2: yalnız botta olma bilgisi su ve yere yığılma hakemlerini susturur.
            var interaction = new FakeInteraction { PlayerAboard = true };
            Bind(interaction, null);
            float x = Valley.PadEdgeX + 10f, z = (Valley.PadZ0 + Valley.PadZ1) * 0.5f - 12f;
            // Pad önü sığ olabilir: derin su bulunana kadar nehre doğru ilerle (en çok 60 m)
            for (int step = 0; step < 30 && Valley.WaterLevel(z) - Valley.TerrainHeight(x, z) <= mission.maxWadeDepth + 0.3f; step++) x += 2f;
            Line("M2 noktası: x = PadEdgeX + " + (x - Valley.PadEdgeX).ToString("0.0", CultureInfo.InvariantCulture) + " m, derinlik " + (Valley.WaterLevel(z) - Valley.TerrainHeight(x, z)).ToString("0.00", CultureInfo.InvariantCulture) + " m");
            Vector3 deep = new Vector3(x, Valley.TerrainHeight(x, z), z);
            Require(Valley.WaterLevel(z) - deep.y > mission.maxWadeDepth, "M2 noktası derin su olmalı.");
            player.Teleport(deep, Quaternion.identity);
            float t0 = Time.time;
            while (Time.time - t0 < 2f) yield return null;
            Check("M2 botta 2 sn", mission.WaterRespawns == 0 && mission.DownedRespawns == 0,
                "su " + mission.WaterRespawns + ", düşüş " + mission.DownedRespawns + ", süre " + F(Time.time - t0));
            interaction.PlayerAboard = false;
            t0 = Time.time;
            while (mission.WaterRespawns == 0 && Time.time - t0 < 1.5f) yield return null;
            Check("M2 bot dışında 1,5 sn içinde", mission.WaterRespawns == 1 && mission.DownedRespawns == 0 && Time.time - t0 <= 1.5f,
                "su " + mission.WaterRespawns + ", düşüş " + mission.DownedRespawns + ", süre " + F(Time.time - t0));
            ClearLinks();

            // M3: gerçekten bildirilebilir bir aileye bakarken E basışları da yutulmalı.
            int group;
            Vector3 eye;
            Require(FindIsolatedView(mission, out group, out eye), "M3/M7 için görünür, bakışta tek bir aile bulunmalı.");
            camera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(mission.GroupCenter(group) - eye));
            interaction = new FakeInteraction { HasAction = true, Hint = "E: Bota bin" };
            Bind(interaction, null);
            int before = mission.Reported;
            t0 = Time.time;
            bool hintHeld = true, reportsHeld = true, pressed = false, sawPress = false;
            do
            {
                pressed = !pressed;
                InputSystem.QueueStateEvent(keyboard, pressed ? new KeyboardState(Key.E) : new KeyboardState());
                yield return null;
                sawPress |= keyboard.eKey.wasPressedThisFrame;
                hintHeld &= mission.Hint == "E: Bota bin";
                reportsHeld &= mission.Reported == before;
            } while (Time.time - t0 < 3f);
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return null;
            Check("M3 E hakemi 3 sn", hintHeld && reportsHeld && sawPress,
                "ipucu '" + mission.Hint + "', bildirilen " + before + " → " + mission.Reported + ", E gözlendi " + sawPress);
            ClearLinks();

            // Sonraki Update'e gerçek E basışı kuyruğa koy; yalnız o karenin damgası görevi susturmalı.
            interaction = new FakeInteraction { ConsumedFrame = Time.frameCount + 1 };
            Bind(interaction, null);
            int consumed = interaction.ConsumedFrame;
            before = mission.Reported;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.E));
            yield return null;
            bool ownsNow = FloodLink.OwnsInteract;
            bool ignored = Time.frameCount == consumed && keyboard.eKey.wasPressedThisFrame && mission.Reported == before;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return null;
            Check("M4 tüketilen kare E'yi yutar", ignored && ownsNow && !FloodLink.OwnsInteract,
                "damga " + consumed + ", şimdi " + Time.frameCount + ", bildirim değişmedi " + ignored);
            ClearLinks();

            // M6 ve M7 bitişten önce: başarı kilidinin bu olumsuz kontrolleri gizlemesini önler.
            var progress = new FakeProgress { Delivered = 2, GroupsDelivered = 0, TargetGroupKey = mission.GroupKey(0), TargetTouched = true };
            progress.touched.Add(mission.GroupKey(0));
            Bind(new FakeInteraction(), progress);
            player.Teleport(mission.reportDesk.position + new Vector3(-1.2f, 0.05f, -0.6f), Quaternion.identity);
            yield return null;
            Check("M6 eksik teslim masada bitmez", mission.Reported == 0 && !mission.RescueComplete &&
                !mission.TryFinishAtDesk() && !mission.IsFinished && !mission.Succeeded, "bildirilen " + mission.Reported + ", teslim " + mission.PeopleRescued);
            ClearLinks();

            Require(FindIsolatedView(mission, out group, out eye), "M7 için bildirilmeyen görünür aile bulunmalı.");
            progress = new FakeProgress { TargetGroupKey = mission.GroupKey(group), TargetTouched = true, Aboard = 1 };
            progress.touched.Add(mission.GroupKey(group));
            Bind(new FakeInteraction(), progress);
            before = mission.Reported;
            bool blocked = !mission.ReportAlong(eye, mission.GroupCenter(group) - eye);
            bool untouchedCount = mission.Reported == before && !mission.GroupReported(group);
            int nextGroup = group == 0 ? 1 : 0;
            progress.touched.Add(mission.GroupKey(nextGroup));
            progress.TargetGroupKey = mission.GroupKey(nextGroup);
            bool oldBlocked = !mission.ReportAlong(eye, mission.GroupCenter(group) - eye);
            Check("M7b önceki hedef de ayıklanır", oldBlocked && !mission.GroupReported(group) && mission.Reported == before,
                "dokunulan " + progress.touched.Count + ", eski hedef " + mission.GroupKey(group) + ", yeni " + progress.TargetGroupKey);
            progress.TargetTouched = false;
            progress.touched.Clear();
            bool allowed = mission.ReportAlong(eye, mission.GroupCenter(group) - eye);
            Check("M7 bot ailesi telsizden ayıklanır", blocked && untouchedCount && allowed &&
                mission.GroupReported(group) && mission.Reported == before + 1,
                "grup " + group + ", anahtar " + mission.GroupKey(group) + ", engel " + blocked + ", serbest " + allowed);
            int reportedKey = mission.GroupKey(group);
            var beacons = UnityEngine.Object.FindObjectsByType<SelVadisiBeacon>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            // Kimlik: nesne referansı (Unity 6000.6'da GetInstanceID kaldırıldı).
            var beaconIds = new HashSet<SelVadisiBeacon>(beacons);
            int reported = mission.Reported, peopleReported = mission.PeopleReported;
            FloodLink.People = source;
            mission.RefreshGroups();
            yield return null;
            bool kept = false, sameBeacons = true;
            for (int i = 0; i < mission.GroupCount; i++)
                if (mission.GroupKey(i) == reportedKey) kept = mission.GroupReported(i);
            beacons = UnityEngine.Object.FindObjectsByType<SelVadisiBeacon>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var beacon in beacons) sameBeacons &= beaconIds.Contains(beacon);
            Check("M0 RefreshGroups bildirimi ve işareti korur", kept && sameBeacons && beacons.Length == beaconIds.Count &&
                mission.Reported == reported && mission.PeopleReported == peopleReported,
                "anahtar " + reportedKey + ", işaret " + beacons.Length + ", bildirilen " + mission.Reported);
            ClearLinks();

            // M5 için public sayaçları zorlamadan temiz görev; aynı sahne referansları ve ayarlar.
            FloodLink.People = source;
            mission = FreshMission(mission);
            yield return null;
            progress = new FakeProgress { Delivered = 3, GroupsDelivered = 1, TargetGroupKey = mission.GroupKey(0), TargetTouched = true };
            progress.touched.Add(mission.GroupKey(0));
            Bind(new FakeInteraction(), progress);
            player.Teleport(mission.reportDesk.position + new Vector3(-1.2f, 0.05f, -0.6f), Quaternion.identity);
            Vector3 target = mission.GroupCenter(1);
            // Kamera bakışı masadaki oyuncudan bağımsızdır: 75 m içindeki diğer aileyi kesin hedefler.
            Require(FindIsolatedView(mission, out group, out eye, 1), "M5 için ikinci aileye açık bakış bulunmalı.");
            camera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(target - eye));
            yield return null;
            float panelHeight = PanelHeight(mission);
            Check("M5 masa ipucu aileden öncelikli", mission.Reported == 0 && mission.Hint == SelVadisiMission.HintDesk &&
                Vector3.Distance(camera.transform.position, target) < 75f && mission.GroupVisibleFrom(1, camera.transform.position),
                "ipucu '" + mission.Hint + "', bildirilen " + mission.Reported);
            Check("M5 kurtarma HUD", mission.RescueComplete && mission.PeopleRescued == 3 &&
                mission.ObjectiveText.Contains("Kurtarılan: 3 / 20") && mission.ObjectiveText.Contains(SelVadisiMission.StateRescueDone) && panelHeight >= 214f,
                "teslim " + mission.PeopleRescued + ", panel " + F(panelHeight));
            bool finished = mission.TryFinishAtDesk();
            Check("M5 masada başarı", finished && mission.IsFinished && mission.Succeeded &&
                GameNotice.LastMessage == SelVadisiMission.NoticeRescueReport + "3 kişi bot ile kurtarıldı.", GameNotice.LastMessage);
            ClearLinks();

            // M8: sağlayıcılar kaldırılınca ek satır ve panel yüksekliği eski hâline döner.
            Bind(null, null);
            FloodLink.People = null;
            mission.RefreshGroups();
            yield return null;
            panelHeight = PanelHeight(mission);
            Check("M8 boş bağlantı", !mission.GroupsFromRescuables && Mathf.Approximately(panelHeight, 180f) && !mission.ObjectiveText.Contains("Kurtarılan") &&
                !mission.RescueComplete && mission.PeopleRescued == 0 && !FloodLink.OwnsInteract,
                "panel " + F(panelHeight) + ", teslim " + mission.PeopleRescued);
            ClearLinks();

            FloodLink.People = source;
            mission = FreshMission(mission);
            progress = new FakeProgress { Delivered = 20, AllDelivered = true, GroupsDelivered = 7, TargetLabel = "" };
            Bind(new FakeInteraction(), progress);
            yield return null;
            Check("M9 herkes kurtarıldı", mission.ObjectiveText.Contains(SelVadisiMission.StateAllRescued) &&
                mission.ObjectiveText.Contains("Kurtarılan: 20 / 20") && !mission.ObjectiveText.Contains("hedef: mavi işaret"), mission.ObjectiveText);
        }
        finally
        {
            ClearLinks();
            if (keyboard != null && keyboard.added) InputSystem.RemoveDevice(keyboard);
            if (previousKeyboard != null && previousKeyboard.added) previousKeyboard.MakeCurrent();
            settings.backgroundBehavior = savedBackground;
            settings.editorInputBehaviorInPlayMode = savedInput;
            if (orbit != null) orbit.enabled = orbitEnabled;
            if (reader != null) reader.enabled = readerEnabled;
        }
    }

    private static SelVadisiMission FreshMission(SelVadisiMission source)
    {
        source.enabled = false;
        var oldHud = source.transform.Find("SelVadisi_GorevHUD");
        if (oldHud != null) oldHud.gameObject.SetActive(false);
        var go = new GameObject("FloodMissionLinkVerify_FreshMission");
        go.hideFlags = HideFlags.DontSave;
        var fresh = go.AddComponent<SelVadisiMission>();
        fresh.requiredReports = source.requiredReports;
        fresh.reportRange = source.reportRange;
        fresh.aimAngle = source.aimAngle;
        fresh.reportDesk = source.reportDesk;
        fresh.deskRange = source.deskRange;
        fresh.player = source.player;
        fresh.fallRespawn = source.fallRespawn;
        fresh.maxWadeDepth = source.maxWadeDepth;
        fresh.beaconMaterial = source.beaconMaterial;
        fresh.downedRespawnSeconds = source.downedRespawnSeconds;
        return fresh;
    }

    // Komşu bir aile aynı bakış konisine girerse M7 yanlış nedenle bildirebilir; bunu baştan ele.
    private static bool FindIsolatedView(SelVadisiMission mission, out int group, out Vector3 eye, int onlyGroup = -1)
    {
        for (int i = 0; i < mission.GroupCount; i++)
        {
            if (onlyGroup >= 0 && i != onlyGroup) continue;
            if (mission.GroupReported(i)) continue;
            Vector3 center = mission.GroupCenter(i);
            for (int k = 0; k < 24; k++)
            {
                float angle = k * Mathf.PI / 12f;
                Vector3 candidate = center + new Vector3(Mathf.Cos(angle) * 8f, 2f, Mathf.Sin(angle) * 8f);
                if (!mission.GroupVisibleFrom(i, candidate)) continue;
                bool isolated = true;
                for (int j = 0; j < mission.GroupCount && isolated; j++)
                {
                    if (j == i || mission.GroupReported(j)) continue;
                    Vector3 d = mission.GroupCenter(j) - candidate;
                    float distance = d.magnitude;
                    float limit = mission.aimAngle + 12f * Mathf.Clamp01(1f - distance / 15f);
                    if (distance >= 0.5f && distance <= mission.reportRange && Vector3.Angle(center - candidate, d) <= limit)
                        isolated = false;
                }
                if (isolated) { group = i; eye = candidate; return true; }
            }
        }
        group = -1; eye = Vector3.zero; return false;
    }

    private static float PanelHeight(SelVadisiMission mission)
    {
        foreach (var text in mission.GetComponentsInChildren<Text>(true))
            if (text.text.StartsWith("<b>" + SelVadisiMission.Title + "</b>", StringComparison.Ordinal))
                return ((RectTransform)text.transform.parent).sizeDelta.y;
        return -1f;
    }

    private static void Bind(IFloodInteraction interaction, IFloodRescueProgress progress)
    {
        FloodLink.Interaction = interaction;
        FloodLink.Progress = progress;
    }

    private static void ClearLinks() { Bind(null, null); FloodLink.People = null; }

    private static void EndPlay()
    {
        if (finishing) return;
        finishing = true;
        Cleanup();
        EditorApplication.ExitPlaymode();
    }

    private static void Cleanup()
    {
        try { (scenario as IDisposable)?.Dispose(); }
        catch (Exception e) { Fail("temizlik: " + e); }
        scenario = null;
        ClearLinks();
        Time.timeScale = savedTimeScale;
    }

    private static void Complete()
    {
        EditorApplication.playModeStateChanged -= OnPlayMode;
        ClearLinks();
        // Sahne reload kapalı olsa da test nesneleri ve SetActive değişiklikleri edit modunda kalmaz.
        if (sceneOpened)
        {
            try { EditorSceneManager.OpenScene(SVBuild.ScenePath, OpenSceneMode.Single); }
            catch (Exception e) { Fail("sahneyi kaydetmeden geri açma: " + e); }
        }
        running = false;
        Line("Kontrol: " + checks + ", başarısız: " + failed);
        Line(allOk ? "FLOODMISSIONLINK VERIFY OK" : "FLOODMISSIONLINK VERIFY FAILED");
        Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
        File.WriteAllText(ReportPath, report.ToString(), new UTF8Encoding(false));
        Debug.Log(report.ToString());
        if (batch) EditorApplication.delayCall += () => EditorApplication.Exit(allOk ? 0 : 1);
    }

    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static void Check(string name, bool ok, string detail)
    {
        checks++;
        if (!ok) { allOk = false; failed++; }
        Line((ok ? "OK   " : "FAIL ") + name + " — " + detail);
    }
    private static void Fail(string message) { allOk = false; failed++; Line("FAIL " + message); }
    private static void Line(string message) { report.AppendLine(message); }
    private static string F(float value) { return value.ToString("F2", Inv); }
}

// Yalnız Play'de oluşturulur; tüm Update'lerden sonra, her oyun karesinde tam bir adım çalıştırır.
[DefaultExecutionOrder(1000)]
public sealed class FloodMissionLinkVerifyDriver : MonoBehaviour
{
    private void LateUpdate() { FloodMissionLinkVerify.Tick(); }
}
