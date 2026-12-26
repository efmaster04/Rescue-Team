using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RescueHazards;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Object = UnityEngine.Object;

// Yangın görevi uçtan uca. 1. bölüm: oyuncu sokaktan 2. kata koşar, sakini sırtlar, merdivenden iner, teslim eder; düşünce sakin yerde
// kalır; dumanda kalanlar kaybedilir; 1/6 ile görev başarısız biter; R sahneyi yeniden başlatır. 2. bölüm: 3/6 ile başarılı biter.
// Hareket ve eylemler sanal klavyeden PlayerInputReader yoluyla gelir. Noktalar Blender koordinatıdır.
// Batchmode: bash unity-kos.sh <proje> YanginMissionVerify.Run <log>
[InitializeOnLoad]
public static class YanginMissionVerify
{
    private const string StageKey = "YanginMissionVerify.Stage";
    private const string ShotPrefix = "C:/tmp/yangin_gorev_";
    private const float Dt = 1f / 60f, FastDt = 1f / 15f, Storey = 3.2f;

    private static int fails, lastFrame;
    private static double started;
    private static IEnumerator<object> scenario;

    private static ThirdPersonPlayer player;
    private static PlayerHealth health;
    private static PlayerInteraction interaction;
    private static OrbitCamera orbit;
    private static Camera view;
    private static FireSimRunner fire;
    private static YanginMission mission;
    private static PlayerHud hud;
    private static Keyboard keyboard;
    private static Mouse mouse;

    static YanginMissionVerify()
    {
        if (SessionState.GetString(StageKey, "") == "play") EditorApplication.update += Tick;
    }

    [MenuItem("Rescue Team/Doğrula/Yangın Görevi")]
    public static void Run()
    {
        if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        fails = 0;
        lastFrame = -1;
        scenario = null;
        EditorSceneManager.OpenScene(YanginSceneBuilder.ScenePath, OpenSceneMode.Single);
        SessionState.SetString(StageKey, "play");
        EditorApplication.update += Tick;
        EditorApplication.EnterPlaymode();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void BeforeScene()
    {
        if (SessionState.GetString(StageKey, "") == "play") OrbitCamera.IgnoreSavedMode = true;
    }

    private static void Tick()
    {
        if (!EditorApplication.isPlaying || Time.frameCount < 5 || Time.frameCount == lastFrame) return;
        lastFrame = Time.frameCount;
        bool done;
        try
        {
            AudioListener.volume = 0f;
            if (scenario == null)
            {
                started = EditorApplication.timeSinceStartup;
                Time.captureDeltaTime = Dt;
                scenario = Scenario();
            }
            done = !scenario.MoveNext();
            if (!done && EditorApplication.timeSinceStartup - started > 900) throw new Exception("zaman aşımı");
        }
        catch (Exception e)
        {
            Check(false, "senaryo: " + e);
            done = true;
        }
        if (!done) return;
        EditorApplication.update -= Tick;
        scenario?.Dispose();
        scenario = null;
        Time.captureDeltaTime = 0f;
        SessionState.EraseString(StageKey);
        OrbitCamera.IgnoreSavedMode = false;
        Debug.Log(fails == 0 ? "VERIFY OK: YanginMissionVerify" : "VERIFY FAILED: YanginMissionVerify (" + fails + ")");
        if (Application.isBatchMode) EditorApplication.Exit(fails == 0 ? 0 : 1);
        else EditorApplication.isPlaying = false;
    }

    private static bool Check(bool ok, string what)
    {
        if (!ok) fails++;
        Debug.Log((ok ? "[OK] " : "[FAIL] ") + what);
        return ok;
    }

    private static void Info(string what) { Debug.Log("[BİLGİ] " + what); }
    private static string F(float v) { return v.ToString("F1"); }

    // ---- Girdi ve hareket ----

    private static void Keys(params Key[] keys) => InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys));

    private static IEnumerable<object> Tap(Key key)
    {
        Keys(key);
        yield return null; yield return null;
        Keys();
        yield return null; yield return null;
    }

    private static IEnumerable<object> Wait(float seconds)
    {
        float end = Time.time + seconds - 1e-4f;
        while (Time.time < end) yield return null;
    }

    // Uzun beklemeler: kare adımı büyür, görev ve yangın sabit adımla yürüdüğü için sonuç aynıdır
    private static IEnumerable<object> WaitFast(Func<bool> until, float limit)
    {
        Time.captureDeltaTime = FastDt;
        float end = Time.time + limit;
        while (!until() && Time.time < end) yield return null;
        Time.captureDeltaTime = Dt;
        yield return null;
    }

    private static Vector3 At(float x, float y, int floor = 0) { return Bolum1Coordinates.ToUnity(new Vector3(x, y, floor * Storey)); }
    private static float FlatDistance(Vector3 a, Vector3 b) { a.y = b.y = 0f; return Vector3.Distance(a, b); }
    private static Vector3 Blender(Vector3 u) { return new Vector3(-u.x, -u.z, u.y); }

    private static bool arrived;
    private static IEnumerable<object> WalkTo(bool run, params Vector3[] points)
    {
        arrived = true;
        foreach (var target in points)
        {
            float speed = player.Piggyback != null ? player.piggybackSpeed : player.moveSpeed, t = 0f;
            float budget = FlatDistance(target, player.transform.position) / speed * 2f + 1.5f;
            if (run) Keys(Key.W, Key.LeftShift); else Keys(Key.W);
            while (FlatDistance(target, player.transform.position) > 0.12f && t < budget && !player.IsDown)
            {
                Vector3 to = target - player.transform.position;
                to.y = 0f;
                orbit.Yaw = Quaternion.LookRotation(to).eulerAngles.y;
                t += Time.deltaTime;
                yield return null;
            }
            if (FlatDistance(target, player.transform.position) <= 0.15f) continue;
            arrived = false;
            Info("varamadı: hedef " + Blender(target) + ", yer " + Blender(player.transform.position));
            break;
        }
        Keys();
        yield return null; yield return null;
    }

    private static Vector3[] StairsUp(int f) { return new[] { At(0.85f, 6.6f), At(0.85f, 10.9f), At(-0.85f, 10.9f), At(-0.85f, 6.6f), At(0f, 6.1f) }; }
    private static Vector3[] StairsDown(int f) { return StairsUp(f).Reverse().ToArray(); }

    // Yüzü noktaya döndürür (kısa bir adımla: oyuncu yürüdüğü yöne bakar)
    private static IEnumerable<object> Face(Vector3 point)
    {
        Vector3 to = point - player.transform.position;
        to.y = 0f;
        orbit.Yaw = Quaternion.LookRotation(to).eulerAngles.y;
        Keys(Key.W);
        foreach (var o in Wait(0.12f)) yield return o;
        Keys();
        foreach (var o in Wait(0.25f)) yield return o;
    }

    private static YanginResident Resident(string marker) { return mission.residents.First(r => r.name == "Person_" + marker); }
    private static ResidentStatus Status(YanginResident r) { return mission.Ledger.Status(Array.IndexOf(mission.residents, r)); }
    private static HazardDoor Door(string id) { return Object.FindObjectsByType<HazardDoor>(FindObjectsInactive.Exclude).First(d => d.DoorId == id); }

    private static bool Line(string text) { return hud.GetComponentsInChildren<UnityEngine.UI.Text>().Any(t => t.name.StartsWith("Line_") && t.text == text); }

    // ---- Senaryo ----

    private static void Bind()
    {
        player = GameObject.Find(YanginSceneBuilder.PlayerName).GetComponent<ThirdPersonPlayer>();
        health = player.GetComponent<PlayerHealth>();
        interaction = player.GetComponent<PlayerInteraction>();
        orbit = Object.FindAnyObjectByType<OrbitCamera>();
        view = orbit.GetComponent<Camera>();
        fire = Object.FindAnyObjectByType<FireSimRunner>();
        mission = Object.FindAnyObjectByType<YanginMission>();
        hud = Object.FindAnyObjectByType<PlayerHud>();
        player.animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
    }

    private static IEnumerator<object> Scenario()
    {
        Bind();
        var settings = InputSystem.settings;
        var behavior = settings.editorInputBehaviorInPlayMode;
        var background = settings.backgroundBehavior;
        settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        mouse = InputSystem.AddDevice<Mouse>("YanginMissionMouse");
        keyboard = InputSystem.AddDevice<Keyboard>("YanginMissionKeyboard");
        try
        {
            foreach (var part in new Func<IEnumerable<object>>[] { Rules, Start, CarryFromSecondFloor, ToolComesBack, CarrierFalls, LeftInSmoke, BalconySmoke, Failure, RestartAndSucceed })
            {
                Info("---- " + part.Method.Name);
                foreach (var o in part()) yield return o;
            }
        }
        finally
        {
            InputSystem.RemoveDevice(mouse);
            InputSystem.RemoveDevice(keyboard);
            settings.editorInputBehaviorInPlayMode = behavior;
            settings.backgroundBehavior = background;
        }
    }

    private static IEnumerable<object> Rules()
    {
        RescueLedger Result(int rescued)
        {
            var l = new RescueLedger(6, 0.5f);
            for (int i = 0; i < 6; i++) l.SetStatus(i, i < rescued ? ResidentStatus.Rescued : ResidentStatus.Lost);
            return l;
        }
        Check(Result(2).IsFinished && !Result(2).Succeeded && Result(3).Succeeded && Result(6).Succeeded, "kural: 2/6 başarısız, 3/6 ve 6/6 başarılı");
        var open = new RescueLedger(6, 0.5f);
        for (int i = 0; i < 5; i++) open.SetStatus(i, ResidentStatus.Rescued);
        open.Step(1f);
        Check(!open.IsFinished && !open.Succeeded && open.Waiting == 1 && !open.SetStatus(0, ResidentStatus.Lost) && open.Rescued == 5, "kural: son sakin beklerken görev bitmez, kurtarılan sakin geri alınamaz");

        var rules = mission.rules;
        ResidentVitals lying = new ResidentVitals(rules), carried = new ResidentVitals(rules), flame = new ResidentVitals(rules);
        float smoke = fire.settings.smokeDamagePerSecond, burn = fire.settings.flameDamagePerSecond, tl = 0f, tc = 0f, tf = 0f;
        while (!lying.IsDead && tl < 999f) { lying.Step(smoke, 0f, ResidentExposure.Lying, YanginMission.StepSeconds); tl += YanginMission.StepSeconds; }
        while (!carried.IsDead && tc < 999f) { carried.Step(smoke, 0f, ResidentExposure.Carried, YanginMission.StepSeconds); tc += YanginMission.StepSeconds; }
        while (!flame.IsDead && tf < 999f) { flame.Step(0f, burn, ResidentExposure.Lying, YanginMission.StepSeconds); tf += YanginMission.StepSeconds; }
        Info("DENGE dayanma: yerde dumanda " + F(tl) + " sn, sırtta dumanda " + F(tc) + " sn, alevde " + F(tf) + " sn");
        Check(tl > tc && tc > tf, "yerdeki sakin dumana taşınandan uzun, alev dumandan kısa dayandırır");
        var untouched = PassiveCurve("kapılar başlangıçta", null, 0f);
        float At2(string id) { return untouched.TryGetValue("Person_" + id, out float t) ? t : float.MaxValue; }
        Check(untouched.Count == 6 && At2("Resident_05") > At2("Resident_06") && At2("Resident_02") > At2("Resident_03"), "yangına dokunulmazsa 6 sakin de kaybedilir (görev kendiliğinden biter), balkondakiler aynı kattaki odadan sonra");
        PassiveCurve("45. sn'de sakin odalarının kapısı açılır", new[] { "Door_F1_A_Bed", "Door_F1_B_Salon", "Door_F2_A_Bed", "Door_F2_B_Bed" }, 45f);
        yield return null;
    }

    // Oyuncu yangına dokunmazsa her sakin ne zaman kaybedilir (ayrı simülasyon)
    private static Dictionary<string, float> PassiveCurve(string name, string[] doors, float openAt)
    {
        var sim = new FireSim(fire.Sim.Graph, fire.settings, fire.seed);
        foreach (var d in Object.FindObjectsByType<HazardDoor>(FindObjectsInactive.Exclude)) sim.SetDoorOpen(d.DoorId, d.IsOpen);
        sim.Ignite(sim.Graph.IndexOf(sim.Graph.StartNodeId));
        string line = "";
        var lostAt = new Dictionary<string, float>();
        var people = mission.residents.Select(r => (r, vitals: new ResidentVitals(mission.rules), p: fire.Root.InverseTransformPoint(r.LyingSmokePoint), q: fire.Root.InverseTransformPoint(r.LyingFirePoint), hurt: new float[1])).ToList();
        while (sim.Time < 1200f && people.Count > 0)
        {
            if (doors != null && Mathf.Abs(sim.Time - openAt) < 0.01f) foreach (var d in doors) sim.SetDoorOpen(d, true);
            sim.Step();
            for (int k = people.Count - 1; k >= 0; k--)
            {
                var (r, vitals, p, q, hurt) = people[k];
                float smoke = 0f, burn = 0f;
                for (int i = 0; i < sim.Count; i++)
                {
                    var n = sim.Graph.Nodes[i];
                    Vector3 c = p - n.RoomCenter, f = q - n.Position;
                    if (sim.Smoke(i) >= fire.settings.smokeMinimum && Mathf.Abs(c.x) <= n.RoomSize.x / 2f && Mathf.Abs(c.z) <= n.RoomSize.z / 2f && c.y >= fire.settings.SmokeEdge(sim.Smoke(i)) && c.y <= Storey) smoke = fire.settings.smokeDamagePerSecond;
                    if (f.y >= 0f && f.y <= fire.settings.flameHeight && f.x * f.x + f.z * f.z <= fire.settings.flameRadius * fire.settings.flameRadius) burn = Mathf.Max(burn, sim.Burn(i) * fire.settings.flameDamagePerSecond);
                }
                if (smoke + burn > 0f && hurt[0] == 0f) hurt[0] = sim.Time;
                vitals.Step(smoke, burn, r.Exposure, FireSettings.StepSeconds);
                if (!vitals.IsDead) continue;
                line += " | " + r.name + " duman " + F(hurt[0]) + ", kayıp " + F(sim.Time) + " sn";
                lostAt[r.name] = sim.Time;
                people.RemoveAt(k);
            }
        }
        Info("DENGE müdahalesiz (" + name + ")" + line + " | sağ kalan: " + string.Join(", ", people.Select(x => x.r.name + " can " + F(x.vitals.Current))));
        return lostAt;
    }

    private static IEnumerable<object> Start()
    {
        Check(mission.residents.Length == 6 && mission.residents.All(r => Status(r) == ResidentStatus.Inside && r.Patient.State == PatientState.LyingGround), "6 sakin yerde yatıyor");
        foreach (var r in mission.residents)
        {
            Vector3 hips = r.Patient.Position;
            bool ground = GroundProbe.Find(hips + Vector3.up * 0.5f, 1.5f, out RaycastHit hit);
            Check(ground && Mathf.Abs(hips.y - hit.point.y - r.Patient.hipsToBack) < 0.06f && fire.Targets.All(t => FlatDistance(t.Center, hips) > fire.settings.flameRadius || Mathf.Abs(t.Center.y - hips.y) > 2f),
                r.name + " zeminde ve hiçbir yangın noktasının içinde değil (" + Blender(hips) + ")");
        }
        Check(hud.NoticeText.text == YanginMissionHud.GoalText, "başlangıç hedefi ekranda: \"" + hud.NoticeText.text + "\"");
        Check(Line("Kurtarılan 0/6") && Line("İçeride 6") && Line("Süre " + YanginMissionHud.Clock(mission.Elapsed)), "görev satırları ekranda");
        foreach (var o in Capture("baslangic")) yield return o;
        foreach (var o in Tap(Key.R)) yield return o;
        Check(mission != null && !mission.IsFinished, "görev sürerken R sahneyi başlatmaz");
    }

    private static IEnumerable<object> CarryFromSecondFloor()
    {
        var r = Resident("Resident_06");
        float t0 = Time.time;
        foreach (var o in WalkTo(true, new[] { At(0f, -2f), At(0f, 5f) }.Concat(StairsUp(0)).Concat(StairsUp(1)).Concat(new[] { At(-3f, 6.1f), At(-3f, 6.45f) }).ToArray())) yield return o;
        Check(arrived && player.transform.position.y > 6.2f, "sokaktan koşarak 2. kata çıktı: " + F(Time.time - t0) + " sn");
        foreach (var o in Face(At(-3f, 7.4f))) yield return o;
        string hint = interaction.CurrentHint;
        foreach (var o in Tap(Key.E)) yield return o;
        foreach (var o in Wait(0.6f)) yield return o;
        Check(Door("Door_F2_A_Bed").IsOpen, "yatak odasının kapısını açtı (ipucu \"" + hint + "\")");
        foreach (var o in WalkTo(true, At(-3f, 8.4f), At(-4.5f, 9.6f))) yield return o;
        foreach (var o in Face(r.Patient.Position)) yield return o;
        Check(interaction.CurrentHint == PlayerInteraction.HintPiggyback && interaction.PiggybackTarget == r.Patient, "sakinin yanında ipucu: \"" + interaction.CurrentHint + "\"");
        foreach (var o in Capture("sakin_odada")) yield return o;

        float pick = Time.time;
        foreach (var o in Tap(Key.E)) yield return o;
        foreach (var o in Wait(1.6f)) yield return o;
        Check(player.Piggyback == r.Patient && r.Carrier == player && Status(r) == ResidentStatus.Carried, "sakin sırtta, durum " + Status(r));
        Check(Line("İçeride 6") && Line("Sırtındaki can " + Mathf.CeilToInt(r.Vitals.Current)), "sırttaki sakinin canı satırda");
        Vector3 from = player.transform.position;
        float walk = Time.time;
        foreach (var o in WalkTo(true, At(-3f, 8.6f))) yield return o;
        float speed = FlatDistance(from, player.transform.position) / (Time.time - walk);
        Keys(Key.Space, Key.LeftCtrl);
        foreach (var o in Wait(0.3f)) yield return o;
        bool low = player.IsCrouching;
        Keys();
        Check(speed < 1.35f && !low && player.transform.position.y < 6.5f, "sırtta koşu, zıplama ve eğilme yok (Shift ile " + speed.ToString("F2") + " m/sn)");
        foreach (var o in WalkTo(false, new[] { At(-3f, 6.1f) }.Concat(StairsDown(1).Take(2)).ToArray())) yield return o;
        foreach (var o in Capture("sirtta")) yield return o;
        foreach (var o in WalkTo(false, StairsDown(1).Skip(2).Concat(StairsDown(0)).Concat(new[] { At(0f, 5f), At(0f, -2f), At(0f, -8.75f) }).ToArray())) yield return o;
        Check(arrived && player.Piggyback == r.Patient && mission.InDeliveryArea(player.transform.position), "sırtında sakinle merdivenden inip teslim alanına yürüdü");
        Check(mission.Ledger.Rescued == 0, "yere bırakmadan teslim sayılmaz");
        foreach (var o in Tap(Key.E)) yield return o;
        foreach (var o in Wait(1.4f)) yield return o;
        Info("DENGE 2. kat arka oda -> teslim: " + F(Time.time - pick) + " sn (sokaktan gidiş dahil tur " + F(Time.time - t0) + " sn), sakinin canı " + F(r.Vitals.Current) + ", oyuncunun canı " + F(health.Current) + ", yangın " + F(fire.Sim.Time) + " sn, yanan " + Burning());
        Check(player.Piggyback == null && Status(r) == ResidentStatus.Rescued && r.Patient.State == PatientState.Rescued && Line("Kurtarılan 1/6") && Line("İçeride 5"), "teslim edildi, sayaç 1/6");
        Check(FlatDistance(r.Patient.Position, mission.deliverySlots[0].position) < 0.1f && !r.Patient.CanPiggyback, "sakin minderde yatıyor, yeniden sırta alınamıyor");
        foreach (var o in WalkTo(false, At(1.6f, -6.6f))) yield return o;
        orbit.Yaw = Quaternion.LookRotation(Bolum1Coordinates.ToUnity(new Vector3(0f, -1f, 0f))).eulerAngles.y;
        foreach (var o in Capture("teslim")) yield return o;
        File.Copy(ShotPrefix + "teslim.png", "C:/tmp/ygorev2_teslim.png", true);
    }

    private static int Burning() { return Enumerable.Range(0, fire.Sim.Count).Count(i => fire.Sim.State(i) == FireState.Burning); }

    // Işınlama yalnız test kurulumudur: yürüme yolu önceki adımda sınandı
    private static IEnumerable<object> StandBy(YanginResident r, Vector3 blenderSide)
    {
        Vector3 at = r.Patient.Position + Bolum1Coordinates.ToUnity(blenderSide);
        at.y = r.Patient.Position.y;
        player.Teleport(at, Quaternion.LookRotation(Vector3.ProjectOnPlane(r.Patient.Position - at, Vector3.up)));
        orbit.Yaw = player.transform.eulerAngles.y;
        foreach (var o in Wait(0.4f)) yield return o;
    }

    private static IEnumerable<object> ToolComesBack()
    {
        var tool = Object.FindObjectsByType<Extinguisher>(FindObjectsInactive.Exclude).First(e => e.name == YanginSceneBuilder.ExtinguisherPrefix + "1");
        Vector3 stand = tool.transform.position + tool.transform.forward * 0.8f;
        player.Teleport(stand + Vector3.up * 0.02f, Quaternion.LookRotation(-tool.transform.forward));
        orbit.Yaw = player.transform.eulerAngles.y;
        foreach (var o in Wait(0.4f)) yield return o;
        foreach (var o in Tap(Key.E)) yield return o;
        bool held = player.HeldTool == (IHeldTool)tool;
        health.TakeEnvironmentDamage(EnvDamage.Fire, 1000f);
        foreach (var o in Wait(0.5f)) yield return o;
        float left = Vector3.Distance(tool.transform.position, stand);
        foreach (var o in WaitFast(() => !player.IsDown, 20f)) yield return o;
        foreach (var o in Wait(0.3f)) yield return o;
        Check(held && left < 3f && !player.IsDown && tool.Holder == null && FlatDistance(tool.transform.position, player.transform.position) < 1.5f, "tüple düşen oyuncu yeniden doğunca tüp yanında (" + F(FlatDistance(tool.transform.position, player.transform.position)) + " m)");
    }

    private static IEnumerable<object> CarrierFalls()
    {
        var r = Resident("Resident_04");
        foreach (var o in StandBy(r, new Vector3(0f, 1.05f, 0f))) yield return o;
        foreach (var o in Tap(Key.E)) yield return o;
        foreach (var o in Wait(1.6f)) yield return o;
        bool up = player.Piggyback == r.Patient;
        health.TakeEnvironmentDamage(EnvDamage.Smoke, 1000f);
        foreach (var o in Wait(1.5f)) yield return o;
        Check(up && player.IsDown && player.Piggyback == null && r.OnGround && Status(r) == ResidentStatus.Inside, "oyuncu düşünce sakin yerde kaldı (" + r.Patient.State + ", " + Blender(r.Patient.Position) + ")");
        foreach (var o in WaitFast(() => !player.IsDown, 20f)) yield return o;
        foreach (var o in StandBy(r, new Vector3(0f, 1f, 0f))) yield return o;
        string hint = interaction.CurrentHint;
        foreach (var o in Tap(Key.E)) yield return o;
        foreach (var o in Wait(1.6f)) yield return o;
        Check(player.Piggyback == r.Patient, "düşen sakin yeniden sırta alındı (ipucu \"" + hint + "\")");
        // Alanın dışında yere bırakılan sakin kurtarılmış sayılmaz
        foreach (var o in Tap(Key.E)) yield return o;
        foreach (var o in Wait(1.4f)) yield return o;
        Check(player.Piggyback == null && r.Patient.State == PatientState.LyingGround && Status(r) == ResidentStatus.Inside && r.Patient.CanPiggyback, "odada yere bırakılan sakin içeride sayılır, yeniden alınabilir");
    }

    private static IEnumerable<object> LeftInSmoke()
    {
        player.Teleport(At(0f, -7f), Quaternion.identity);
        var r = Resident("Resident_07");
        Door("Door_F2_B_Bed").SetOpen(true);
        float before = r.Vitals.Current, start = -1f, t = Time.time;
        int lost = mission.Ledger.Lost;
        foreach (var o in WaitFast(() => { if (start < 0f && r.Vitals.Current < before) start = Time.time; return r.Vitals.IsDead; }, 400f)) yield return o;
        yield return null; yield return null;
        Check(Status(r) == ResidentStatus.Lost && mission.Ledger.Lost > lost && !r.Patient.CanPiggyback, "dumanda bırakılan sakin kaybedildi: ilk hasar " + F(start - t) + ". sn, dayanma " + F(Time.time - start) + " sn");
        Check(Line("Kaybedilen " + mission.Ledger.Lost), "kayıp satırı ekranda");
    }

    // Balkondaki sakin arkasındaki salonun dumanından yavaş etkilenir; oyuncu aynı balkonda etkilenmez
    private static IEnumerable<object> BalconySmoke()
    {
        var r = Resident("Resident_05");
        int salon = fire.Sim.Graph.IndexOf("FireNode_14");
        while (fire.Sim.Settings.SmokeEdge(fire.Sim.Smoke(salon)) > mission.rules.lyingSmokeHeight - 0.05f && fire.Sim.Time < 900f) fire.Sim.Step();
        player.Teleport(At(-4.9f, -0.3f, 2) + Vector3.up * 0.02f, Quaternion.LookRotation(Bolum1Coordinates.ToUnity(Vector3.down)));
        health.SetHealthForTest(100f);
        foreach (var o in Wait(0.5f)) yield return o;
        float before = r.Vitals.Current, rate = fire.settings.smokeDamagePerSecond * mission.rules.lyingSmokeFactor * mission.rules.openAirSmokeFactor;
        foreach (var o in Wait(10f)) yield return o;
        float lost = before - r.Vitals.Current;
        Check(r.Exposure == ResidentExposure.LyingOpenAir && Mathf.Abs(lost - rate * 10f) < rate * 0.3f, "balkondaki sakin salonun dumanından 10 sn'de " + lost.ToString("F2") + " can kaybetti (salon dumanı " + fire.Sim.Smoke(salon).ToString("F2") + ", odadakinin yarısı)");
        Check(health.Current == 100f && player.transform.position.y > 6f, "aynı balkondaki oyuncu can kaybetmedi");
        player.Teleport(At(0f, -7f), Quaternion.identity);
    }

    // Kalan sakinleri dumanlı odaya yatırır (balkonda beklemek uzun sürer)
    private static IEnumerable<object> LoseRest(int keep)
    {
        int node = fire.Sim.Graph.IndexOf("FireNode_17");
        Door("Door_F2_B_Bed").SetOpen(true);
        while (fire.Sim.Smoke(node) < 0.8f && fire.Sim.Time < 900f) fire.Sim.Step();
        int k = 0;
        foreach (var r in mission.residents)
            if (Status(r) == ResidentStatus.Inside && r.Carrier == null) r.Patient.LieOnGround(At(2.6f + 0.6f * k++, 10.9f, 2), Bolum1Coordinates.ToUnity(Vector3.up), Vector3.up);
        foreach (var o in WaitFast(() => mission.Ledger.Waiting <= keep, 400f)) yield return o;
        foreach (var o in Wait(0.3f)) yield return o;
    }

    private static IEnumerable<object> Failure()
    {
        foreach (var o in LoseRest(0)) yield return o;
        Check(mission.IsFinished && !mission.Succeeded && mission.Ledger.Rescued == 1, "bütün sonuçlar belli: " + mission.Ledger.Rescued + "/6, görev başarısız");
        Check(hud.ResultPanel.activeSelf && hud.ResultTitle.text == YanginMissionHud.FailTitle && hud.ResultDetail.text.Contains("Kurtarılan 1/6") && hud.ResultDetail.text.Contains(MissionHud.RestartText), "sonuç ekranı: \"" + hud.ResultTitle.text + "\" / \"" + hud.ResultDetail.text.Replace("\n", " · ") + "\"");
        float elapsed = mission.Elapsed;
        foreach (var o in Wait(0.5f)) yield return o;
        Check(mission.Elapsed == elapsed, "görev bitince süre durur");
        foreach (var o in Capture("sonuc_basarisiz")) yield return o;
    }

    private static IEnumerable<object> RestartAndSucceed()
    {
        var old = mission;
        foreach (var o in Tap(Key.R)) yield return o;
        for (int i = 0; i < 300 && old != null; i++) yield return null;
        for (int i = 0; i < 10; i++) yield return null;
        Bind();
        Check(mission != null && mission.Elapsed < 3f && mission.Ledger.Waiting == 6 && !hud.ResultPanel.activeSelf && ReferenceEquals(FieldMission.Current, mission) && fire.Sim.Time < 5f, "R görevi baştan başlattı (süre " + F(mission.Elapsed) + " sn)");

        // Balkon: kapalı kapının arkasından alınamaz, kapı açılınca alınır
        var balcony = Resident("Resident_02");
        player.Teleport(At(-4f, 0.55f, 1) + Vector3.up * 0.02f, Quaternion.LookRotation(Bolum1Coordinates.ToUnity(Vector3.down)));
        orbit.Yaw = player.transform.eulerAngles.y;
        foreach (var o in Wait(0.4f)) yield return o;
        bool blocked = interaction.PiggybackTarget == null;
        foreach (var o in Tap(Key.E)) yield return o;
        foreach (var o in Wait(0.7f)) yield return o;
        Check(blocked && Door("Door_F1_A_Balcony").IsOpen, "kapalı balkon kapısının arkasındaki sakin alınamadı, E kapıyı açtı");

        foreach (string id in new[] { "Resident_02", "Resident_03", "Resident_05" })
        {
            var r = Resident(id);
            bool outside = id != "Resident_03";
            if (outside) { Door(id == "Resident_02" ? "Door_F1_A_Balcony" : "Door_F2_A_Balcony").SetOpen(true); foreach (var o in Wait(0.6f)) yield return o; }
            // Balkon kapısının önünden, odadan alınır; arka odada sakinin yanından
            if (outside) player.Teleport(At(-4f, 0.5f, id == "Resident_02" ? 1 : 2) + Vector3.up * 0.02f, Quaternion.LookRotation(Bolum1Coordinates.ToUnity(Vector3.down)));
            else foreach (var o in StandBy(r, new Vector3(0f, -1.05f, 0f))) yield return o;
            orbit.Yaw = player.transform.eulerAngles.y;
            foreach (var o in Wait(0.4f)) yield return o;
            string hint = interaction.CurrentHint;
            foreach (var o in Tap(Key.E)) yield return o;
            foreach (var o in Wait(1.6f)) yield return o;
            bool up = player.Piggyback == r.Patient;
            player.Teleport(At(0f, -8.75f), Quaternion.LookRotation(Bolum1Coordinates.ToUnity(Vector3.down)));
            foreach (var o in Wait(0.4f)) yield return o;
            foreach (var o in Tap(Key.E)) yield return o;
            foreach (var o in Wait(1.4f)) yield return o;
            Check(up && Status(r) == ResidentStatus.Rescued, id + " sırtlandı ve teslim edildi (ipucu \"" + hint + "\", teslim " + mission.Ledger.Rescued + "/6)");
        }
        player.Teleport(At(0f, -6.2f), Quaternion.LookRotation(Bolum1Coordinates.ToUnity(Vector3.down)));
        orbit.Yaw = player.transform.eulerAngles.y;
        foreach (var o in LoseRest(0)) yield return o;
        Check(mission.IsFinished && mission.Succeeded && mission.Ledger.Rescued == 3 && mission.Ledger.Lost == 3, "3 kurtarılan, 3 kaybedilen: görev başarılı");
        Check(hud.ResultPanel.activeSelf && hud.ResultTitle.text == YanginMissionHud.SuccessTitle && hud.ResultDetail.text.Contains("Kurtarılan 3/6"), "sonuç ekranı: \"" + hud.ResultTitle.text + "\"");
        foreach (var o in Capture("sonuc_basarili")) yield return o;
    }

    // Oyunun kendi kamerası ve arayüzü. Arayüz görüntüye girsin diye çekim boyunca kameraya bağlanır.
    private static IEnumerable<object> Capture(string name)
    {
        for (int i = 0; i < 20; i++) yield return null; // kamera otursun
        var rt = new RenderTexture(1600, 900, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var old = view.targetTexture;
        var canvas = hud.ScreenCanvas;
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = view;
        view.targetTexture = rt;
        for (int i = 0; i < 12; i++) { Fit(); view.Render(); yield return null; }
        Fit();
        view.Render();
        view.targetTexture = old;
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        RenderTexture.active = rt;
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        string path = ShotPrefix + name + ".png";
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.Destroy(tex);
        rt.Release();
        Info("görüntü " + path);
        // Dar yerde kamera yakın kesme düzlemini değiştirir; arayüz hep hemen önünde durur
        void Fit() { canvas.planeDistance = view.nearClipPlane + 0.02f; Canvas.ForceUpdateCanvases(); }
    }
}
