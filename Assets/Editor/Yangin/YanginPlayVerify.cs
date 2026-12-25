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

// Yangın bölümünün uçtan uca oynanışı: gerçek oyuncu 2. katta tüpü alır, yanan daireyi söndürür, dumanda eğilir, kapı açar.
// Bütün hareket ve eylemler sanal klavye ve fareden PlayerInputReader yoluyla gelir; yalnız başlangıç yeri ve kamera yönü verilir.
// Noktalar Blender koordinatıdır (YanginVerify ile aynı).
// Batchmode: bash unity-kos.sh <proje> YanginPlayVerify.Run <log>
[InitializeOnLoad]
public static class YanginPlayVerify
{
    private const string StageKey = "YanginPlayVerify.Stage";
    private const string ShotPrefix = "C:/tmp/yangin_oyun_";
    private const string FireNodeId = "FireNode_16", FireDoorId = "Door_F2_B_Salon", ClosedDoorId = "Door_F2_B_Bed";
    private const float Dt = 1f / 60f, FloorZ = 6.4f;

    private static int fails, lastFrame;
    private static double started;
    private static IEnumerator<object> scenario;

    private static ThirdPersonPlayer player;
    private static PlayerHealth health;
    private static PlayerInteraction interaction;
    private static OrbitCamera orbit;
    private static Camera view;
    private static FireSimRunner fire;
    private static Mouse mouse;
    private static Keyboard keyboard;

    static YanginPlayVerify()
    {
        if (SessionState.GetString(StageKey, "") == "play") EditorApplication.update += Tick;
    }

    [MenuItem("Rescue Team/Doğrula/Yangın Oynanışı")]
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

    // Kayıtlı kamera tercihi testte okunmaz ve değişmez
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
            if (!done && EditorApplication.timeSinceStartup - started > 400) throw new Exception("zaman aşımı");
        }
        catch (Exception e)
        {
            Check(false, "senaryo: " + e);
            done = true;
        }
        if (!done) return;
        EditorApplication.update -= Tick;
        scenario?.Dispose(); // girdi ayarlarını geri alan finally
        scenario = null;
        Time.captureDeltaTime = 0f;
        SessionState.EraseString(StageKey);
        OrbitCamera.IgnoreSavedMode = false;
        Debug.Log(fails == 0 ? "VERIFY OK: YanginPlayVerify" : "VERIFY FAILED: YanginPlayVerify (" + fails + ")");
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
    private static string F(float v) { return v.ToString("F2"); }

    // ---- Girdi ----

    private static void Keys(params Key[] keys) => InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys));
    private static void LeftButton(bool down) => InputSystem.QueueStateEvent(mouse, down ? new MouseState().WithButton(MouseButton.Left, true) : new MouseState());

    private static IEnumerable<object> TapE()
    {
        Keys(Key.E);
        yield return null; yield return null;
        Keys();
        yield return null; yield return null;
    }

    private static IEnumerable<object> Wait(float seconds)
    {
        float end = Time.time + seconds - 1e-4f;
        while (Time.time < end) yield return null;
    }

    private static Vector3 At(float x, float y) { return Bolum1Coordinates.ToUnity(new Vector3(x, y, FloorZ)); }

    private static float FlatDistance(Vector3 a, Vector3 b) { a.y = b.y = 0f; return Vector3.Distance(a, b); }

    // W basılı, kamera hedefe dönük yürür
    private static bool arrived;
    private static IEnumerable<object> WalkTo(params Vector3[] points)
    {
        arrived = true;
        foreach (var target in points)
        {
            float budget = FlatDistance(target, player.transform.position) / player.moveSpeed * 2f + 1f, t = 0f;
            Keys(Key.W);
            while (FlatDistance(target, player.transform.position) > 0.1f && t < budget && !player.IsDown)
            {
                Vector3 to = target - player.transform.position;
                to.y = 0f;
                orbit.Yaw = Quaternion.LookRotation(to).eulerAngles.y;
                t += Time.deltaTime;
                yield return null;
            }
            arrived &= FlatDistance(target, player.transform.position) <= 0.12f;
        }
        Keys();
        yield return null; yield return null;
    }

    // Kamerayı noktaya çevirir; kamera oyuncunun çevresinde döndüğü için birkaç karede oturur
    private static void LookAt(Vector3 point)
    {
        Vector3 e = Quaternion.LookRotation(point - view.transform.position).eulerAngles;
        orbit.Yaw = e.y;
        orbit.Pitch = Mathf.Clamp(Mathf.DeltaAngle(0f, e.x), orbit.minPitch, orbit.maxPitch);
    }

    // ---- Senaryo ----

    private static IEnumerator<object> Scenario()
    {
        player = GameObject.Find(YanginSceneBuilder.PlayerName).GetComponent<ThirdPersonPlayer>();
        health = player.GetComponent<PlayerHealth>();
        interaction = player.GetComponent<PlayerInteraction>();
        orbit = Object.FindAnyObjectByType<OrbitCamera>();
        view = orbit.GetComponent<Camera>();
        fire = Object.FindAnyObjectByType<FireSimRunner>();
        player.animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

        var settings = InputSystem.settings;
        var behavior = settings.editorInputBehaviorInPlayMode;
        var background = settings.backgroundBehavior;
        settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        mouse = InputSystem.AddDevice<Mouse>("YanginPlayMouse");
        keyboard = InputSystem.AddDevice<Keyboard>("YanginPlayKeyboard");
        try
        {
            foreach (var part in new Func<IEnumerable<object>>[] { TakeExtinguisher, EnterAndExtinguish, EarlySmoke, OpenDoor, LateSmoke })
                foreach (var o in part()) yield return o;
        }
        finally
        {
            InputSystem.RemoveDevice(mouse);
            InputSystem.RemoveDevice(keyboard);
            settings.editorInputBehaviorInPlayMode = behavior;
            settings.backgroundBehavior = background;
        }
    }

    // Yangın odasının iç duvarından: solda oyuncu, sağda alev, arada köpük
    private static readonly Vector3 ShotFrom = new Vector3(1.9f, 2.7f, 2.3f), ShotTo = new Vector3(3.35f, 3.4f, 0.6f);
    private static Extinguisher tool;
    private static int node;

    // Oyuncu hiçbir şey yapmazsa yangın odasındaki duman (kapılar başlangıç durumunda); ayrı bir simülasyonda ölçülür
    private static void SmokeCurve()
    {
        var sim = new FireSim(fire.Sim.Graph, fire.settings, fire.seed);
        foreach (var d in Object.FindObjectsByType<HazardDoor>(FindObjectsInactive.Exclude)) sim.SetDoorOpen(d.DoorId, d.IsOpen);
        sim.Ignite(node);
        string line = "";
        float next = 0f;
        while (sim.Time <= 180f)
        {
            if (sim.Time >= next)
            {
                line += " | " + next + " sn: " + F(sim.Smoke(node)) + ", " + F(sim.Settings.SmokeEdge(sim.Smoke(node))) + " m, yanan " + Enumerable.Range(0, sim.Count).Count(i => sim.State(i) == FireState.Burning);
                next += 15f;
            }
            sim.Step();
        }
        Info("müdahalesiz duman, tabaka altı" + line);
    }

    private static IEnumerable<object> TakeExtinguisher()
    {
        node = fire.Sim.Graph.IndexOf(FireNodeId);
        SmokeCurve();
        Check(fire.Sim.State(node) == FireState.Burning, "yangın " + FireNodeId + " odasında başladı");
        tool = GameObject.Find(YanginSceneBuilder.LevelName + "/" + YanginSceneBuilder.PropsName + "/" + YanginSceneBuilder.ExtinguisherPrefix + "2").GetComponent<Extinguisher>();
        Vector3 stand = tool.transform.position + tool.transform.forward * 0.75f;

        player.Teleport(At(-1f, 6.1f) + Vector3.up * 0.02f, Quaternion.LookRotation(Bolum1Coordinates.ToUnity(Vector3.right)));
        orbit.Yaw = player.transform.eulerAngles.y;
        orbit.Pitch = 14f;
        foreach (var o in Wait(0.5f)) yield return o;
        foreach (var o in WalkTo(stand - tool.transform.right * 0.02f)) yield return o;
        bool reached = arrived;
        // Tüpe doğru kısa bir adım: yüz tüpe döner
        Keys(Key.W);
        orbit.Yaw = Quaternion.LookRotation(-tool.transform.forward).eulerAngles.y;
        foreach (var o in Wait(0.1f)) yield return o;
        Keys();
        foreach (var o in Wait(0.3f)) yield return o;
        string hint = interaction.CurrentHint;
        foreach (var o in TapE()) yield return o;
        Check(reached && hint == "E: Yangın söndürücüyü al" && player.HeldTool == (IHeldTool)tool && tool.Holder == player, "koridorda yürüyüp tüpü E ile aldı (varış " + reached + ", ipucu \"" + hint + "\")");
        foreach (var o in Wait(0.5f)) yield return o;
        foreach (var o in Capture("01_tup_al", new Vector3(4.6f, 5.2f, 1.6f), new Vector3(2.2f, 6.6f, 0.75f))) yield return o;
    }

    private static IEnumerable<object> EnterAndExtinguish()
    {
        var door = Object.FindObjectsByType<HazardDoor>(FindObjectsInactive.Exclude).First(d => d.DoorId == FireDoorId);
        float before = health.Current;
        foreach (var o in WalkTo(At(3f, 6.1f), At(3f, 5.2f), At(3f, 4.15f))) yield return o;
        Check(door.IsOpen && arrived, "yangın dairesinin açık kapısından girdi (" + FireDoorId + ")");
        Info("odaya girişte: duman " + F(fire.Sim.Smoke(node)) + ", alev " + F(fire.Sim.Burn(node)) + ", süre " + F(fire.Sim.Time) + " sn, yolda can kaybı " + F(before - health.Current));

        Vector3 target = fire.Targets[node].Center;
        for (int i = 0; i < 40; i++) { LookAt(target); yield return null; }
        float fill = tool.Fill01, burn = fire.Sim.Burn(node), healthStart = health.Current, start = Time.time, outAt = -1f;
        bool shot = false;
        LeftButton(true);
        while (Time.time - start < 13f && !tool.IsEmpty && !(outAt >= 0f && fire.Sim.Burn(node) < 0.02f))
        {
            LookAt(target);
            yield return null;
            if (outAt < 0f && fire.Sim.State(node) != FireState.Burning) outAt = Time.time - start;
            if (!shot && Time.time - start > 0.9f)
            {
                shot = true;
                Check(tool.IsSpraying, "sol tık basılıyken köpük çıkıyor");
                foreach (var o in Capture("02_puskurtme", ShotFrom, ShotTo)) yield return o;
            }
        }
        LeftButton(false);
        float seconds = Time.time - start;
        foreach (var o in Wait(0.3f)) yield return o;
        Check(burn > 0.2f && outAt >= 0f && fire.Sim.Burn(node) < 0.02f, FireNodeId + " söndü: alev " + F(burn) + " -> " + F(fire.Sim.Burn(node)) + ", sönme " + F(outAt) + " sn, basılı tutma " + F(seconds) + " sn");
        Check(tool.Fill01 < fill && !tool.IsSpraying, "tüp doluluğu " + F(fill) + " -> " + F(tool.Fill01) + ", bırakınca durdu");
        Info("püskürtürken can kaybı " + F(healthStart - health.Current) + ", yanan düğüm sayısı " + Enumerable.Range(0, fire.Sim.Count).Count(i => fire.Sim.State(i) == FireState.Burning));
        foreach (var o in Wait(1.5f)) yield return o; // son alev parçacıkları kaybolsun
        foreach (var o in Capture("03_sondu", ShotFrom, ShotTo)) yield return o;
    }

    private static float SmokeEdge() { return fire.Sim.Settings.SmokeEdge(fire.Sim.Smoke(node)); }
    private static float HeadHeight() { return player.GetComponent<PlayerHazardSensor>().HeadPoint.y - fire.Root.TransformPoint(fire.Sim.Graph.Nodes[node].Position).y; }
    private static string SmokeState() { return "duman " + F(fire.Sim.Smoke(node)) + ", tabakanın altı " + F(SmokeEdge()) + " m, baş " + F(HeadHeight()) + " m"; }

    // Yangına hemen yetişen oyuncu: tabaka baş hizasına inmemiştir, hasar yalnız inmişse beklenir
    private static IEnumerable<object> EarlySmoke()
    {
        float before = health.Current;
        bool below = SmokeEdge() > HeadHeight();
        foreach (var o in Wait(2f)) yield return o;
        float lost = before - health.Current;
        Check(below == (lost == 0f), "erken söndürülen odada ayakta 2 sn: can kaybı " + F(lost) + " (" + SmokeState() + ")");
    }

    // Geç kalan oyuncu: yangın yeniden başlatılır ve LateSeconds ileri sarılır (oyuncu odada, alevin dışında durur).
    // Alev yine tüple söndürülür, ölçüm sönen dumanlı odada yapılır.
    private const float LateSeconds = 60f;
    private static IEnumerable<object> LateSmoke()
    {
        foreach (var o in WalkTo(At(3f, 6.1f), At(3f, 5.2f), At(3f, 4.15f))) yield return o;
        Check(arrived, "yangın odasına geri döndü");
        fire.Initialize();
        yield return null; yield return null; // kapılar durumlarını yeni simülasyona yazar
        while (fire.Sim.Time < LateSeconds) fire.Sim.Step();
        health.SetHealthForTest(100f);
        var lost = new Dictionary<EnvDamage, float>();
        void Count(PlayerHealth h, EnvDamage kind, float amount) { lost[kind] = (lost.TryGetValue(kind, out float v) ? v : 0f) + amount; }
        float Lost(EnvDamage kind) { return lost.TryGetValue(kind, out float v) ? v : 0f; }
        health.EnvironmentDamaged += Count;
        try
        {
            Info("yangın " + LateSeconds + ". saniyede: " + SmokeState() + ", yanan düğüm " + Enumerable.Range(0, fire.Sim.Count).Count(i => fire.Sim.State(i) == FireState.Burning));
            Vector3 target = fire.Targets[node].Center;
            float start = Time.time;
            LeftButton(true);
            while (Time.time - start < 9f && !tool.IsEmpty && fire.Sim.Burn(node) > 0.02f) { LookAt(target); yield return null; }
            LeftButton(false);
            foreach (var o in Wait(0.3f)) yield return o;
            Check(fire.Sim.Burn(node) < 0.02f, "geç yangın aynı tüple söndü: " + F(Time.time - start - 0.3f) + " sn, kalan tüp " + F(tool.Fill01) + ", bu sırada can kaybı duman " + F(Lost(EnvDamage.Smoke)) + " / alev " + F(Lost(EnvDamage.Fire)));

            lost.Clear();
            float before = health.Current;
            string state = SmokeState();
            foreach (var o in Wait(2f)) yield return o;
            Check(Lost(EnvDamage.Smoke) > 0f && health.Current < before && Lost(EnvDamage.Fire) == 0f, "dumanlı odada ayakta 2 sn: can " + F(before) + " -> " + F(health.Current) + " (" + state + ")");
            foreach (var o in Capture("05_duman", ShotFrom, ShotTo)) yield return o;

            Keys(Key.LeftCtrl);
            foreach (var o in Wait(0.5f)) yield return o;
            before = health.Current;
            state = SmokeState();
            foreach (var o in Wait(2f)) yield return o;
            Check(player.IsCrouching && health.Current == before, "aynı yerde eğik 2 sn: can " + F(before) + " -> " + F(health.Current) + " (" + state + ")");
            Keys();
            foreach (var o in Wait(0.5f)) yield return o;
        }
        finally { health.EnvironmentDamaged -= Count; }
    }

    private static IEnumerable<object> OpenDoor()
    {
        var door = Object.FindObjectsByType<HazardDoor>(FindObjectsInactive.Exclude).First(d => d.DoorId == ClosedDoorId);
        bool closed = !door.IsOpen;
        foreach (var o in WalkTo(At(3f, 5.2f), At(3f, 6.45f))) yield return o;
        bool reached = arrived;
        foreach (var o in Wait(0.2f)) yield return o;
        string hint = interaction.CurrentHint;
        foreach (var o in TapE()) yield return o;
        foreach (var o in Wait(0.6f)) yield return o;
        Check(closed && reached && hint == "E: Kapıyı aç" && door.IsOpen && !door.IsMoving && player.HeldTool == (IHeldTool)tool, "kapalı kapı " + ClosedDoorId + " elde tüple E ile açıldı (varış " + reached + ", ipucu \"" + hint + "\")");
        foreach (var o in Capture("04_kapi", new Vector3(4.9f, 5.2f, 1.7f), new Vector3(2.9f, 6.9f, 0.9f))) yield return o;
        foreach (var o in WalkTo(At(3f, 8.4f))) yield return o;
        Check(arrived, "açılan kapıdan odaya girdi");
        Info("bitişte can " + F(health.Current) + ", tüp " + F(tool.Fill01) + ", yangın süresi " + F(fire.Sim.Time) + " sn");
    }

    // Oyunun kendi kamerası. Batchmode'da GPU Resident Drawer ısınmadan görüntü bozuk çıkar (YanginVerify.Capture ile aynı kural).
    // from/to verilirse dar yerde oyuncuyu da gösteren sabit bir üçüncü şahıs kadrajı kullanılır (Blender noktaları, z kattan).
    private static IEnumerable<object> Capture(string name, Vector3? from = null, Vector3? to = null)
    {
        var view = YanginPlayVerify.view;
        if (from != null)
        {
            view = new GameObject("ShotCamera").AddComponent<Camera>();
            view.CopyFrom(YanginPlayVerify.view);
            view.enabled = false;
            view.fieldOfView = 66f;
            view.transform.position = Bolum1Coordinates.ToUnity(from.Value + Vector3.forward * FloorZ);
            view.transform.LookAt(Bolum1Coordinates.ToUnity(to.Value + Vector3.forward * FloorZ));
        }
        var rt = new RenderTexture(1600, 900, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var old = view.targetTexture;
        view.targetTexture = rt;
        for (int i = 0; i < 12; i++) { Draw(); yield return null; }
        Draw();
        view.targetTexture = old;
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
        if (from != null) Object.Destroy(view.gameObject);
        void Draw()
        {
            // Yakın kamera saydamlığı oyun kamerasına göredir; sabit kadrajda oyuncu tam görünür
            if (from != null) Shader.SetGlobalFloat("_RescueCameraFadeVisibility", 1f);
            view.Render();
        }
        Info("görüntü " + path + ", kamera uzaklığı " + F(orbit.CurrentDistance) + " m" + (orbit.Obstructed ? ", engel " + orbit.LastObstacle : ""));
    }
}
