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

// Oyun testçisi: yangın sahnesini gerçek girdiyle baştan sona oynar, görüntü ve ölçüm bırakır. Geçti/kaldı kararı vermez.
// Oyuncu ışınlanmaz; hareket ve eylem sanal klavye/fareden gelir, yalnız kamera yönü (fare yerine) sınırlı hızla yazılır.
// Run: ilk kez oynayan oyuncu · RunFast: ne yapacağını bilen oyuncu · RunEdges: kenar, köşe ve kapı denemeleri
// Batchmode: bash unity-kos.sh <proje> YanginPlaytest.Run <log>
[InitializeOnLoad]
public static class YanginPlaytest
{
    private const string ModeKey = "YanginPlaytest.Mode";
    private const string Folder = "C:/tmp/playtest/";
    private const float Dt = 1f / 60f, Step = 3.2f, TurnSpeed = 300f;

    private static int lastFrame = -1, shotIndex;
    private static double started;
    private static IEnumerator<object> scenario;
    private static string mode;

    private static ThirdPersonPlayer player;
    private static PlayerHealth health;
    private static PlayerInteraction interaction;
    private static PlayerCombat combat;
    private static OrbitCamera orbit;
    private static CameraProximityFade fade;
    private static Camera view;
    private static FireSimRunner fire;
    private static Mouse mouse;
    private static Keyboard keyboard;
    private static readonly HashSet<Key> held = new HashSet<Key>();
    private static readonly Dictionary<EnvDamage, float> lost = new Dictionary<EnvDamage, float>();

    static YanginPlaytest()
    {
        if (SessionState.GetString(ModeKey, "") != "") EditorApplication.update += Tick;
    }

    public static void Run() => Begin("ilk");
    public static void RunFast() => Begin("hizli");
    public static void RunEdges() => Begin("kenar");
    public static void RunUpper() => Begin("ust");

    private static void Begin(string which)
    {
        EditorSceneManager.OpenScene(YanginSceneBuilder.ScenePath, OpenSceneMode.Single);
        SessionState.SetString(ModeKey, which);
        EditorApplication.update += Tick;
        EditorApplication.EnterPlaymode();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void BeforeScene()
    {
        if (SessionState.GetString(ModeKey, "") != "") OrbitCamera.IgnoreSavedMode = true;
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
                mode = SessionState.GetString(ModeKey, "");
                started = EditorApplication.timeSinceStartup;
                Time.captureDeltaTime = Dt;
                shotIndex = mode == "ilk" ? 0 : mode == "hizli" ? 40 : mode == "kenar" ? 60 : 80;
                scenario = Scenario();
            }
            done = !scenario.MoveNext();
            if (!done) Telemetry();
            if (!done && EditorApplication.timeSinceStartup - started > 1500) { Log("ZAMAN ASIMI"); done = true; }
        }
        catch (Exception e)
        {
            Log("HATA " + e);
            done = true;
        }
        if (!done) return;
        EditorApplication.update -= Tick;
        scenario?.Dispose();
        scenario = null;
        Time.captureDeltaTime = 0f;
        SessionState.EraseString(ModeKey);
        OrbitCamera.IgnoreSavedMode = false;
        Zones();
        Debug.Log("PLAYTEST BITTI " + mode);
        EditorApplication.Exit(0);
    }

    // ---- Kayıt ----

    private static string F(float v) => v.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
    private static Vector3 B(Vector3 u) => new Vector3(-u.x, -u.z, u.y);
    private static string Where() { var b = B(player.transform.position); return "(" + F(b.x) + ", " + F(b.y) + ", " + F(b.z) + ")"; }

    private static string Burning()
    {
        if (fire == null || fire.Sim == null) return "-";
        var s = fire.Sim;
        return string.Join(",", Enumerable.Range(0, s.Count).Where(i => s.State(i) == FireState.Burning).Select(i => s.Graph.Nodes[i].Id.Substring(9)));
    }

    private static void Log(string what)
    {
        string state = "";
        if (player != null)
        {
            var tool = player.HeldTool as Extinguisher;
            state = " | t " + F(Time.time) + " konum " + Where() + " can " + F(health.Current) + (player.IsDown ? " YERDE" : "") + " tup " + (tool != null ? F(tool.Fill01) : "yok") + " yanan [" + Burning() + "] ipucu \"" + interaction.CurrentHint + "\"";
        }
        Debug.Log("[OYUN] " + what + state);
    }

    // Kare başına: takılma, kamera ve karakter görünürlüğü
    private sealed class Zone { public int Frames, Hidden, Faded, Near, Blocked, Inside; public float Min = 99f; }
    private static readonly Dictionary<string, Zone> zones = new Dictionary<string, Zone>();
    private static Vector3 stuckFrom;
    private static float stuckSince = -1f;
    private static bool expectBlocked;
    private static bool wasDown;
    private static float lastHealthLog = 100f;

    private static string ZoneName(Vector3 b)
    {
        if (b.y < 0.1f || b.x > 6.4f) return b.z > 1f ? (b.x > 6.4f ? "yangin merdiveni" : "balkon") : "sokak";
        if (Mathf.Abs(b.x) < 1.65f && b.y > 7.3f) return "ic merdiven";
        if (b.y > 4.9f && b.y < 7.3f) return "koridor";
        return Mathf.Abs(b.x) < 1.65f ? "hol" : "oda";
    }

    private static void Telemetry()
    {
        if (player == null) return;
        if (player.IsDown != wasDown) { wasDown = player.IsDown; Log(wasDown ? "DUSTU (canla " + health.DownByHealth + ", son inis " + F(player.LastLandingDrop) + " m)" : "KALKTI"); }
        if (Mathf.Abs(health.Current - lastHealthLog) >= 20f) { lastHealthLog = health.Current; Log("can degisti, duman kaybi " + F(Lost(EnvDamage.Smoke)) + " alev kaybi " + F(Lost(EnvDamage.Fire))); }
        if (!player.IsDown)
        {
            string n = ZoneName(B(player.transform.position));
            if (!zones.TryGetValue(n, out var z)) zones[n] = z = new Zone();
            z.Frames++;
            if (orbit.Mode == OrbitCamera.ViewMode.ThirdPerson)
            {
                if (fade != null && fade.CurrentHide > 0.5f) z.Hidden++;
                if (fade != null && fade.CurrentHide <= 0.5f && fade.CurrentFade > 0.5f) z.Faded++;
                if (orbit.CurrentDistance < 1f) z.Near++;
                z.Min = Mathf.Min(z.Min, orbit.CurrentDistance);
                if (Physics.CheckSphere(view.transform.position, 0.03f, ~0, QueryTriggerInteraction.Ignore)) z.Inside++;
                if (GroundProbe.LineBlocked(view.transform.position, player.transform.position + Vector3.up * 1.2f)) z.Blocked++;
            }
        }
        bool moving = held.Contains(Key.W) && player.HasControl && !player.IsDown;
        if (!moving) { stuckSince = -1f; return; }
        if (stuckSince < 0f || (player.transform.position - stuckFrom).magnitude > 0.25f) { stuckSince = Time.time; stuckFrom = player.transform.position; return; }
        if (Time.time - stuckSince < 2f) return;
        var near = Physics.OverlapSphere(player.transform.position + Vector3.up * 0.7f, 0.6f, ~0, QueryTriggerInteraction.Ignore)
            .Where(c => !c.transform.IsChildOf(player.transform)).Select(c => c.transform.parent != null && c.name.StartsWith("SM_") ? c.transform.parent.parent.name + "/" + c.name : c.name);
        Log((expectBlocked ? "engel (beklenen)" : "TAKILMA 2 sn") + ": yakinda " + string.Join(", ", near));
        stuckSince = Time.time + 1000f;
    }

    private static void Zones()
    {
        foreach (var kv in zones)
        {
            var z = kv.Value;
            string P(int n) => (100f * n / z.Frames).ToString("F0") + "%";
            Debug.Log("[KAMERA] " + kv.Key + ": " + F(z.Frames * Dt) + " sn, karakter gizli " + P(z.Hidden) + ", saydam " + P(z.Faded) + ", kamera <1 m " + P(z.Near) + ", en yakin " + F(z.Min) + " m, collider icinde " + P(z.Inside) + ", araya duvar girdi " + P(z.Blocked));
        }
    }

    private static float Lost(EnvDamage k) => lost.TryGetValue(k, out float v) ? v : 0f;

    // ---- Girdi ----

    private static void Send() => InputSystem.QueueStateEvent(keyboard, new KeyboardState(held.ToArray()));
    private static void Press(Key k) { if (held.Add(k)) Send(); }
    private static void Release(Key k) { if (held.Remove(k)) Send(); }
    private static void LeftButton(bool down) => InputSystem.QueueStateEvent(mouse, down ? new MouseState().WithButton(MouseButton.Left, true) : new MouseState());
    private static void RightButton(bool down) => InputSystem.QueueStateEvent(mouse, down ? new MouseState().WithButton(MouseButton.Right, true) : new MouseState());

    private static IEnumerable<object> Tap(Key k)
    {
        Press(k);
        yield return null; yield return null;
        Release(k);
        yield return null; yield return null;
    }

    private static IEnumerable<object> Wait(float seconds)
    {
        float end = Time.time + seconds - 1e-4f;
        while (Time.time < end) yield return null;
    }

    private static Vector3 At(float x, float y, float z) => Bolum1Coordinates.ToUnity(new Vector3(x, y, z));
    private static float Flat(Vector3 a, Vector3 b) { a.y = b.y = 0f; return Vector3.Distance(a, b); }

    private static void Turn(float yaw, float pitch)
    {
        orbit.Yaw = Mathf.MoveTowardsAngle(orbit.Yaw, yaw, TurnSpeed * Time.deltaTime);
        orbit.Pitch = Mathf.MoveTowards(orbit.Pitch, Mathf.Clamp(pitch, orbit.minPitch, orbit.maxPitch), 90f * Time.deltaTime);
    }

    private static bool arrived;

    // Noktalara yürür (Blender x, y; z yalnız kayıt için). Varamazsa bildirir ve sürer.
    private static IEnumerable<object> Walk(string name, params Vector3[] points)
    {
        arrived = true;
        foreach (var p in points)
        {
            Vector3 target = Bolum1Coordinates.ToUnity(p);
            float budget = Flat(target, player.transform.position) / player.RequestedSpeed * 1.6f + 3f, t = 0f;
            while (Flat(target, player.transform.position) > 0.15f && t < budget && !player.IsDown)
            {
                Vector3 to = target - player.transform.position;
                to.y = 0f;
                float yaw = Quaternion.LookRotation(to).eulerAngles.y;
                Turn(yaw, 14f + orbit.TiltOffset);
                if (Mathf.Abs(Mathf.DeltaAngle(orbit.Yaw, yaw)) < 50f) Press(Key.W); else Release(Key.W);
                t += Time.deltaTime;
                yield return null;
            }
            float height = Mathf.Abs(player.transform.position.y - target.y);
            if (Flat(target, player.transform.position) > 0.2f || height > 0.3f)
            {
                arrived = false;
                Log("VARAMADI " + name + " hedef " + p.ToString("F2"));
                if (player.IsDown) break;
            }
        }
        Release(Key.W);
        yield return null;
        if (arrived) Log("vardi: " + name);
    }

    // Belirli yöne süre boyunca iter (kenar denemesi)
    private static IEnumerable<object> Push(string name, Vector2 dir, float seconds, bool jump, bool run = false)
    {
        expectBlocked = true;
        Vector3 from = player.transform.position;
        float yaw = Quaternion.LookRotation(Bolum1Coordinates.ToUnity(new Vector3(dir.x, dir.y, 0f))).eulerAngles.y, end = Time.time + seconds;
        while (Mathf.Abs(Mathf.DeltaAngle(orbit.Yaw, yaw)) > 1f) { Turn(yaw, 14f + orbit.TiltOffset); yield return null; }
        if (run) Press(Key.LeftShift);
        Press(Key.W);
        float next = Time.time + 0.4f;
        while (Time.time < end && !player.IsDown)
        {
            orbit.Yaw = yaw;
            if (jump && Time.time >= next) { next = Time.time + 0.9f; Press(Key.Space); yield return null; yield return null; Release(Key.Space); }
            yield return null;
        }
        Release(Key.W);
        Release(Key.LeftShift);
        expectBlocked = false;
        yield return null;
        Vector3 d = player.transform.position - from;
        Log("itme: " + name + (jump ? " ziplayarak" : "") + ": yatay " + F(new Vector2(d.x, d.z).magnitude) + " m, dikey " + F(d.y) + " m");
    }

    private static IEnumerable<object> Face(Vector3 point, float seconds)
    {
        float end = Time.time + seconds;
        while (Time.time < end) { AimAt(point); yield return null; }
    }

    private static void AimAt(Vector3 point)
    {
        Vector3 e = Quaternion.LookRotation(point - view.transform.position).eulerAngles;
        Turn(e.y, Mathf.DeltaAngle(0f, e.x));
    }

    // Kısa adımla yüzünü verilen noktaya çevirir (TP'de gövde yürüyünce döner)
    private static IEnumerable<object> StepTowards(Vector3 point)
    {
        Vector3 to = point - player.transform.position;
        to.y = 0f;
        float yaw = Quaternion.LookRotation(to).eulerAngles.y;
        while (Mathf.Abs(Mathf.DeltaAngle(orbit.Yaw, yaw)) > 2f) { Turn(yaw, 14f + orbit.TiltOffset); yield return null; }
        Press(Key.W);
        foreach (var o in Wait(0.25f)) yield return o;
        Release(Key.W);
        foreach (var o in Wait(0.35f)) yield return o;
    }

    private static IEnumerable<object> Use(string name)
    {
        string hint = interaction.CurrentHint;
        Log("E'ye basiyor: " + name + ", ipucu \"" + hint + "\", vurgu " + (interaction.HighlightTarget != null ? interaction.HighlightTarget.name : "yok"));
        foreach (var o in Tap(Key.E)) yield return o;
        foreach (var o in Wait(0.5f)) yield return o;
        Log("E sonrasi: " + name);
    }

    // ---- Görüntü ----

    private static RenderTexture rt;
    private static bool warm;
    private static IEnumerable<object> Shot(string name)
    {
        if (rt == null) rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var old = view.targetTexture;
        view.targetTexture = rt;
        for (int i = 0; i < (warm ? 3 : 14); i++) { view.Render(); yield return null; }
        warm = true;
        view.Render();
        view.targetTexture = old;
        RenderTexture.active = rt;
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        string file = (++shotIndex).ToString("00") + "_" + name + ".png";
        File.WriteAllBytes(Folder + file, tex.EncodeToPNG());
        Object.Destroy(tex);
        Log("GORUNTU " + file + " kamera " + F(orbit.CurrentDistance) + " m, gizli " + F(fade != null ? fade.CurrentHide : 0f) + ", saydam " + F(fade != null ? fade.CurrentFade : 0f) + ", kalabalik " + F(orbit.Crowding));
    }

    // ---- Kurulum ----

    private static IEnumerator<object> Scenario()
    {
        player = GameObject.Find(YanginSceneBuilder.PlayerName).GetComponent<ThirdPersonPlayer>();
        health = player.GetComponent<PlayerHealth>();
        interaction = player.GetComponent<PlayerInteraction>();
        combat = player.GetComponent<PlayerCombat>();
        orbit = Object.FindAnyObjectByType<OrbitCamera>();
        view = orbit.GetComponent<Camera>();
        fire = Object.FindAnyObjectByType<FireSimRunner>();
        player.animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        health.EnvironmentDamaged += (h, k, a) => lost[k] = Lost(k) + a;

        var settings = InputSystem.settings;
        var behavior = settings.editorInputBehaviorInPlayMode;
        var background = settings.backgroundBehavior;
        settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        mouse = InputSystem.AddDevice<Mouse>("PlaytestMouse");
        keyboard = InputSystem.AddDevice<Keyboard>("PlaytestKeyboard");
        try
        {
            foreach (var o in Wait(0.5f)) yield return o;
            fade = player.GetComponent<CameraProximityFade>();
            Inventory();
            var part = mode == "ilk" ? FirstPlay() : mode == "hizli" ? FastPlay() : mode == "kenar" ? EdgePlay() : UpperPlay();
            foreach (var o in part) yield return o;
        }
        finally
        {
            InputSystem.RemoveDevice(mouse);
            InputSystem.RemoveDevice(keyboard);
            settings.editorInputBehaviorInPlayMode = behavior;
            settings.backgroundBehavior = background;
        }
    }

    // Oyuncuya bilgi veren ne var: arayüz, ses, görev, insan
    private static void Inventory()
    {
        Log("basladi, kip " + mode);
        Debug.Log("[ENVANTER] Canvas " + string.Join(",", Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include).Select(c => c.name))
            + " | MissionHud " + Object.FindObjectsByType<MissionHud>(FindObjectsInactive.Include).Length
            + " | HealthBarIndicator " + Object.FindObjectsByType<HealthBarIndicator>(FindObjectsInactive.Include).Length
            + " | AudioSource " + string.Join(",", Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Include).Select(a => a.name + ":" + (a.clip != null ? a.clip.name : "klip yok")))
            + " | InteractionHighlight " + Object.FindObjectsByType<InteractionHighlight>(FindObjectsInactive.Include).Length
            + " | Patient " + Object.FindObjectsByType<Patient>(FindObjectsInactive.Include).Length
            + " | MissionDirector " + (MissionDirector.Instance != null)
            + " | oyuncu bilesenleri " + string.Join(",", player.GetComponents<MonoBehaviour>().Select(m => m.GetType().Name)));
        // Oyuncu hiçbir şey yapmazsa: ayrı bir simülasyonda 10 dakika
        var sim = new FireSim(fire.Sim.Graph, fire.settings, fire.seed);
        foreach (var d in Object.FindObjectsByType<HazardDoor>(FindObjectsInactive.Exclude)) sim.SetDoorOpen(d.DoorId, d.IsOpen);
        sim.Ignite(sim.Graph.IndexOf(sim.Graph.StartNodeId));
        string line = "";
        float next = 0f;
        while (sim.Time <= 900f)
        {
            if (sim.Time >= next)
            {
                next += 60f;
                line += " | " + sim.Time.ToString("F0") + " sn: yanan " + string.Join(",", Enumerable.Range(0, sim.Count).Where(i => sim.State(i) == FireState.Burning).Select(i => sim.Graph.Nodes[i].Id.Substring(9)))
                    + " tukenen " + Enumerable.Range(0, sim.Count).Count(i => sim.State(i) == FireState.Burnt) + " dumanli " + Enumerable.Range(0, sim.Count).Count(i => sim.Settings.SmokeEdge(sim.Smoke(i)) < 1.38f);
            }
            sim.Step();
        }
        Debug.Log("[ENVANTER] mudahalesiz yangin" + line);
    }

    // ---- Ortak parçalar ----

    private static Vector3[] StairsUp(int f)
    {
        float z = f * Step;
        return new[] { new Vector3(0.85f, 6.6f, z), new Vector3(0.85f, 10.9f, z + 1.6f), new Vector3(-0.85f, 10.9f, z + 1.6f), new Vector3(-0.85f, 6.6f, z + 3.2f), new Vector3(0f, 6.1f, z + 3.2f) };
    }
    private static Vector3[] StairsDown(int f) { var r = StairsUp(f); Array.Reverse(r); return r; }

    private static Extinguisher Tube(int f) => Object.FindObjectsByType<Extinguisher>(FindObjectsInactive.Exclude).First(e => e.name == YanginSceneBuilder.ExtinguisherPrefix + f);

    // Katta yerde duran en yakın dolu tüp (düşürülmüş olabilir); yoksa asıl yerindeki
    private static Extinguisher FloorTube(int f)
    {
        return Object.FindObjectsByType<Extinguisher>(FindObjectsInactive.Exclude)
            .Where(e => e.Holder == null && !e.IsEmpty && Mathf.Abs(e.transform.position.y - f * Step) < 0.5f)
            .OrderBy(e => Flat(e.transform.position, player.transform.position)).FirstOrDefault();
    }

    private static IEnumerable<object> TakeTube(int f)
    {
        var tube = FloorTube(f);
        if (tube == null) { Log("katta tup yok: " + f); yield break; }
        Vector3 b = B(tube.transform.position);
        foreach (var o in Walk("tup F" + f, new Vector3(b.x, b.y - 0.75f, f * Step))) yield return o;
        foreach (var o in StepTowards(tube.transform.position)) yield return o;
        foreach (var o in Use("tup F" + f)) yield return o;
        Log("tup F" + f + (tube.Holder == player ? " ALINDI" : " ALINAMADI"));
    }

    private static HazardDoor Door(string id) => Object.FindObjectsByType<HazardDoor>(FindObjectsInactive.Exclude).First(d => d.DoorId == id);

    private static IEnumerable<object> ToggleDoor(string id)
    {
        var door = Door(id);
        bool before = door.IsOpen;
        foreach (var o in StepTowards(door.Leaf.GetComponentInChildren<Collider>().bounds.center)) yield return o;
        foreach (var o in Use(id)) yield return o;
        Log(id + " " + before + " -> " + door.IsOpen + (door.IsOpen == before ? " ACILMADI" : ""));
    }

    // Nişan alıp düğüm sönene, tüp bitene ya da süre dolana kadar püskürtür
    private static IEnumerable<object> SprayNode(string id, float limit, string shot = null)
    {
        int n = fire.Sim.Graph.IndexOf(id);
        Vector3 target = fire.Targets[n].Center;
        foreach (var o in Face(target, 0.7f)) yield return o;
        float start = Time.time, hp = health.Current, burn = fire.Sim.Burn(n);
        LeftButton(true);
        while (Time.time - start < limit && !player.IsDown && fire.Sim.State(n) == FireState.Burning && player.HeldTool is Extinguisher e && !e.IsEmpty)
        {
            AimAt(target);
            if (shot != null && Time.time - start > 0.8f) { foreach (var o in Shot(shot)) yield return o; shot = null; }
            yield return null;
        }
        LeftButton(false);
        foreach (var o in Wait(0.2f)) yield return o;
        Log("puskurtme " + id + ": alev " + F(burn) + " -> " + F(fire.Sim.Burn(n)) + ", " + F(Time.time - start - 0.2f) + " sn, can kaybi " + F(hp - health.Current) + ", nisan " + combat.LastAimHit);
    }

    // Püskürtmek için durulan yer (Blender x, y)
    private static Vector3[] Approach(string room, int f)
    {
        float z = f * Step, s = room.StartsWith("A_") || room == "Corridor_L" ? -1f : 1f;
        if (room.EndsWith("Salon")) return new[] { new Vector3(3f * s, 6.1f, z), new Vector3(3f * s, 4.1f, z) };
        if (room.EndsWith("Bed")) return new[] { new Vector3(3f * s, 6.1f, z), new Vector3(3f * s, 8.1f, z) };
        if (room.StartsWith("Corridor")) return new[] { new Vector3(1.2f * s, 6.1f, z) };
        return new[] { new Vector3(0f, 5.4f, z) };
    }

    private static int FloorOf(int i) => fire.Sim.Graph.Nodes[i].Id == "FireNode_21" ? 2 : Mathf.RoundToInt((fire.Sim.Graph.Nodes[i].Position.y - (fire.Sim.Graph.Nodes[i].Room == "Stairs" ? 1.6f : 0f)) / Step);

    // Kattaki alevleri yakından uzağa söndürür; tüp bitince ya da kat temizlenince döner
    private static IEnumerable<object> FightFloor(int f, float limit)
    {
        float end = Time.time + limit;
        while (Time.time < end && !player.IsDown && player.HeldTool is Extinguisher e && !e.IsEmpty)
        {
            var burning = Enumerable.Range(0, fire.Sim.Count).Where(i => fire.Sim.State(i) == FireState.Burning && FloorOf(i) == f)
                .OrderBy(i => (fire.Targets[i].Center - player.transform.position).magnitude).ToList();
            if (burning.Count == 0) break;
            var node = fire.Sim.Graph.Nodes[burning[0]];
            if (health.Current < 60f) Press(Key.LeftCtrl);
            foreach (var o in Walk("alev " + node.Id + " " + node.Room, Approach(node.Room, f))) yield return o;
            foreach (var o in SprayNode(node.Id, 14f)) yield return o;
        }
        Release(Key.LeftCtrl);
        Log("kat " + f + " mucadelesi bitti");
    }

    // ---- 1. İlk kez oynayan oyuncu ----

    private static IEnumerable<object> FirstPlay()
    {
        foreach (var o in Shot("baslangic")) yield return o;
        foreach (var o in Face(At(0f, 0f, 9f), 1.5f)) yield return o;
        foreach (var o in Shot("yukari_bakis")) yield return o;
        foreach (var o in Walk("giris onu", new Vector3(0f, -1.5f, 0f))) yield return o;
        foreach (var o in Shot("giris_onu")) yield return o;
        foreach (var o in Walk("giris holu", new Vector3(0f, 2.5f, 0f))) yield return o;
        foreach (var o in Shot("giris_holu")) yield return o;
        foreach (var o in Walk("zemin koridor", new Vector3(0.6f, 6.1f, 0f))) yield return o;
        foreach (var o in TakeTube(0)) yield return o;
        foreach (var o in Shot("tup_elde")) yield return o;
        // Zemin kat dairesi: kapılar elde tüple
        foreach (var o in Walk("F0 yatak kapisi", new Vector3(3f, 6.4f, 0f))) yield return o;
        foreach (var o in ToggleDoor("Door_F0_B_Bed")) yield return o;
        foreach (var o in Walk("F0 yatak odasi", new Vector3(3f, 8.3f, 0f))) yield return o;
        foreach (var o in Face(At(4f, 9.65f, 0.8f), 1f)) yield return o;
        foreach (var o in Shot("F0_yatak_sakin_yeri")) yield return o;
        foreach (var o in Walk("koridora donus", new Vector3(3f, 6.1f, 0f), new Vector3(0.85f, 6.1f, 0f))) yield return o;
        // Merdiven
        var up = StairsUp(0);
        foreach (var o in Walk("merdiven alt", up[0], new Vector3(0.85f, 8.4f, 0.8f))) yield return o;
        foreach (var o in Shot("merdiven_kol")) yield return o;
        foreach (var o in Walk("sahanlik", up[1])) yield return o;
        foreach (var o in Shot("merdiven_sahanlik")) yield return o;
        foreach (var o in Walk("1. kat", up[2], up[3], up[4])) yield return o;
        foreach (var o in Shot("F1_varis")) yield return o;
        // Elinde tüp varken ikinci tüp
        Vector3 t1 = B(Tube(1).transform.position);
        foreach (var o in Walk("F1 tupu (elde tup var)", new Vector3(t1.x, t1.y - 0.75f, 3.2f))) yield return o;
        foreach (var o in StepTowards(Tube(1).transform.position)) yield return o;
        foreach (var o in Use("elde tup varken ikinci tup")) yield return o;
        foreach (var o in Shot("ikinci_tup_denemesi")) yield return o;
        if (player.HeldTool == null) foreach (var o in Use("birakilan tupu geri al")) yield return o;
        Log("elde: " + (player.HeldTool as Extinguisher)?.name);
        // F1 daire turu
        foreach (var o in Walk("F1 A salon kapisi", new Vector3(0f, 6.1f, 3.2f), new Vector3(-3f, 5.8f, 3.2f))) yield return o;
        foreach (var o in ToggleDoor("Door_F1_A_Salon")) yield return o;
        foreach (var o in Walk("F1 A salon", new Vector3(-3f, 3.6f, 3.2f))) yield return o;
        foreach (var o in Face(At(-4.5f, 1.5f, 4f), 1f)) yield return o;
        foreach (var o in Shot("F1_A_salon")) yield return o;
        // 2. kata
        foreach (var o in Walk("koridor", new Vector3(-3f, 6.1f, 3.2f), new Vector3(0f, 6.1f, 3.2f))) yield return o;
        foreach (var o in Walk("2. kat", StairsUp(1))) yield return o;
        foreach (var o in Shot("F2_varis")) yield return o;
        foreach (var o in Face(At(4f, 5.2f, 7.4f), 0.8f)) yield return o;
        foreach (var o in Shot("F2_koridor_yangin_yonu")) yield return o;
        foreach (var o in Walk("yangin odasi kapisi", new Vector3(3f, 6.1f, 6.4f))) yield return o;
        foreach (var o in Face(At(4f, 2.5f, 7.2f), 0.8f)) yield return o;
        foreach (var o in Shot("yangin_odasi_kapisindan")) yield return o;
        // Alevin içinde dur
        float hp = health.Current, start = Time.time;
        lost.Clear();
        foreach (var o in Walk("alevin ici", new Vector3(3f, 4.1f, 6.4f), new Vector3(4f, 2.9f, 6.4f))) yield return o;
        foreach (var o in Shot("alevin_icinde")) yield return o;
        while (!player.IsDown && Time.time - start < 25f) yield return null;
        Log("alevde kalma: can " + F(hp) + " -> " + F(health.Current) + ", " + F(Time.time - start) + " sn, duman " + F(Lost(EnvDamage.Smoke)) + " alev " + F(Lost(EnvDamage.Fire)));
        foreach (var o in Wait(1.5f)) yield return o;
        foreach (var o in Shot("yere_dustu")) yield return o;
        start = Time.time;
        while (player.IsDown && Time.time - start < 25f) yield return null;
        Log("yerde gecen ek sure " + F(Time.time - start));
        foreach (var o in Wait(0.5f)) yield return o;
        foreach (var o in Shot("yeniden_dogma")) yield return o;
        var dropped = Object.FindObjectsByType<Extinguisher>(FindObjectsInactive.Exclude).Select(e => e.name + " " + B(e.transform.position).ToString("F2") + " " + F(e.Fill01));
        Log("tupler: " + string.Join("; ", dropped));
        // Geri dön, 1. katta kalan tüpü al
        foreach (var o in Walk("tekrar iceri", new Vector3(0f, -1.5f, 0f), new Vector3(0f, 2.5f, 0f), new Vector3(0f, 6.1f, 0f))) yield return o;
        foreach (var o in TakeTube(0)) yield return o;
        foreach (var o in Walk("tekrar 1. kat", new Vector3(0.85f, 6.1f, 0f))) yield return o;
        foreach (var o in Walk("tekrar 1. kat", StairsUp(0))) yield return o;
        foreach (var o in Shot("F1_ikinci_gelis")) yield return o;
        if (player.HeldTool == null) foreach (var o in TakeTube(1)) yield return o;
        foreach (var o in Walk("koridora", new Vector3(0f, 6.1f, 3.2f), new Vector3(0.85f, 6.1f, 3.2f))) yield return o;
        foreach (var o in Walk("cikis", new Vector3(0f, 6.1f, 3.2f), StairsUp(1)[0], StairsUp(1)[1], StairsUp(1)[2])) yield return o;
        foreach (var o in Face(At(-0.85f, 6.9f, 7.2f), 0.8f)) yield return o;
        foreach (var o in Shot("F2_ikinci_gelis_asagidan")) yield return o;
        lost.Clear();
        // Merdiven başı yanıyorsa aşağıdan söndür
        if (fire.Sim.State(fire.Sim.Graph.IndexOf("FireNode_21")) == FireState.Burning)
        {
            foreach (var o in Walk("kolun ortasi", new Vector3(-0.85f, 9.2f, 5.6f))) yield return o;
            foreach (var o in SprayNode("FireNode_21", 10f, "merdiven_basi_puskurtme")) yield return o;
        }
        if (!player.IsDown) foreach (var o in Walk("2. kat tekrar", StairsUp(1)[3], StairsUp(1)[4])) yield return o;
        foreach (var o in Shot("F2_buyumus_yangin")) yield return o;
        foreach (var o in FightFloor(2, 60f)) yield return o;
        foreach (var o in Shot("mucadele_sonu")) yield return o;
        Log("mucadele can kaybi duman " + F(Lost(EnvDamage.Smoke)) + " alev " + F(Lost(EnvDamage.Fire)));
        foreach (var o in EmptyTube()) yield return o;
        if (player.IsDown) { while (player.IsDown) yield return null; }
        // Dumanda dur (2. kat koridoru)
        if (B(player.transform.position).z > 5.5f)
        {
            foreach (var o in Walk("A tarafi koridor", new Vector3(0f, 6.1f, 6.4f), new Vector3(-3f, 6.1f, 6.4f))) yield return o;
            lost.Clear();
            hp = health.Current;
            foreach (var o in Wait(3f)) yield return o;
            Log("dumanda ayakta 3 sn: " + F(hp) + " -> " + F(health.Current));
            foreach (var o in Shot("dumanda_ayakta")) yield return o;
            Press(Key.LeftCtrl);
            foreach (var o in Wait(0.6f)) yield return o;
            hp = health.Current;
            foreach (var o in Wait(3f)) yield return o;
            Log("dumanda egik 3 sn: " + F(hp) + " -> " + F(health.Current));
            foreach (var o in Shot("dumanda_egik")) yield return o;
            foreach (var o in Tap(Key.V)) yield return o;
            foreach (var o in Wait(0.5f)) yield return o;
            foreach (var o in Shot("dumanda_birinci_sahis")) yield return o;
            foreach (var o in Tap(Key.V)) yield return o;
            foreach (var o in Wait(0.5f)) yield return o;
            foreach (var o in Walk("yangin cikisina", new Vector3(0f, 6.1f, 6.4f), new Vector3(5.8f, 6.1f, 6.4f))) yield return o;
            Release(Key.LeftCtrl);
            foreach (var o in EscapeDown()) yield return o;
        }
        if (player.IsDown) { while (player.IsDown) yield return null; }
        foreach (var o in Walk("sokaga", new Vector3(1f, -7.2f, -0.12f))) yield return o;
        foreach (var o in Face(At(0f, 0f, 7f), 1.2f)) yield return o;
        foreach (var o in Shot("bitis_sokaktan")) yield return o;
        Log("ilk oyun bitti");
    }

    // Tüpü bitirir, sonra boş tüple sol ve sağ tık dener
    private static IEnumerable<object> EmptyTube()
    {
        if (player.HeldTool is Extinguisher used)
        {
            // Tüp bitene kadar sık, bitince dene
            LeftButton(true);
            float start = Time.time;
            while (!used.IsEmpty && Time.time - start < 14f && !player.IsDown) yield return null;
            foreach (var o in Shot("tup_bitti_an")) yield return o;
            LeftButton(false);
            foreach (var o in Wait(0.3f)) yield return o;
            int before = combat.Rejected;
            LeftButton(true);
            foreach (var o in Wait(0.8f)) yield return o;
            Log("bos tuple sol tik: puskurtuyor " + used.IsSpraying + ", alet kullaniliyor " + combat.UsingTool + ", reddedilen " + (combat.Rejected - before) + ", neden \"" + combat.LastRejectReason + "\"");
            foreach (var o in Shot("bos_tup_tiklama")) yield return o;
            LeftButton(false);
            RightButton(true);
            foreach (var o in Wait(0.5f)) yield return o;
            RightButton(false);
            foreach (var o in Wait(0.5f)) yield return o;
            Log("bos tuple sag tik: elde " + (player.HeldTool != null) + ", itme " + combat.Pushes);
        }
    }

    private static IEnumerable<object> EscapeDown()
    {
        foreach (var o in Walk("yangin sahanligi F2", new Vector3(7f, 6.1f, 6.4f))) yield return o;
        foreach (var o in Shot("yangin_merdiveni")) yield return o;
        for (int f = 2; f > 0; f--)
        {
            float z = f * Step;
            foreach (var o in Walk("yangin merdiveni F" + f, new Vector3(7.95f, 6.1f, z), new Vector3(7.95f, 9.9f, z - 1.6f), new Vector3(6.95f, 9.9f, z - 1.6f), new Vector3(6.95f, 6.1f, z - 3.2f))) yield return o;
        }
        foreach (var o in Shot("yangin_merdiveni_alt")) yield return o;
        foreach (var o in Walk("bina yani", new Vector3(8f, 6.1f, 0f), new Vector3(8.2f, 4.8f, 0f), new Vector3(8.2f, -2.5f, 0f))) yield return o;
    }

    // ---- 2. Ne yapacağını bilen oyuncu: doğrudan 2. kat ----

    private static IEnumerable<object> FastPlay()
    {
        Press(Key.LeftShift);
        foreach (var o in Walk("kosarak iceri", new Vector3(0f, -1.5f, 0f), new Vector3(0f, 2.5f, 0f), new Vector3(0f, 6.1f, 0f))) yield return o;
        foreach (var o in Walk("kosarak 1. kat", StairsUp(0))) yield return o;
        foreach (var o in Walk("kosarak 2. kat", StairsUp(1))) yield return o;
        Release(Key.LeftShift);
        foreach (var o in TakeTube(2)) yield return o;
        foreach (var o in Walk("yangin odasi", new Vector3(3f, 6.1f, 6.4f), new Vector3(3f, 4.1f, 6.4f))) yield return o;
        foreach (var o in Shot("hizli_oda")) yield return o;
        foreach (var o in SprayNode("FireNode_16", 14f, "hizli_puskurtme")) yield return o;
        foreach (var o in Shot("hizli_sondu")) yield return o;
        Log("bina soneli: yanan [" + Burning() + "], oyun suresi " + F(Time.time));
        // Oyun bir şey diyor mu; yangın geri geliyor mu
        foreach (var o in Wait(20f)) yield return o;
        foreach (var o in Shot("sondukten_20sn_sonra")) yield return o;
        foreach (var o in Walk("odanin icinde gez", new Vector3(4f, 1.6f, 6.4f))) yield return o;
        foreach (var o in Face(At(5.5f, 3.8f, 7f), 0.8f)) yield return o;
        foreach (var o in Shot("yanan_odanin_hali")) yield return o;
        foreach (var o in Face(At(4f, 2.5f, 6.4f), 0.8f)) yield return o;
        foreach (var o in Shot("yangin_yeri_zemin")) yield return o;
        // Birinci şahıs
        foreach (var o in Tap(Key.V)) yield return o;
        foreach (var o in Wait(0.5f)) yield return o;
        LeftButton(true);
        foreach (var o in Wait(0.8f)) yield return o;
        foreach (var o in Shot("birinci_sahis_puskurtme")) yield return o;
        LeftButton(false);
        foreach (var o in Tap(Key.V)) yield return o;
        foreach (var o in Wait(0.5f)) yield return o;
        // Sakin yerleri
        foreach (var o in Walk("F2 B yatak kapisi", new Vector3(3f, 4.1f, 6.4f), new Vector3(3f, 6.4f, 6.4f))) yield return o;
        foreach (var o in ToggleDoor("Door_F2_B_Bed")) yield return o;
        foreach (var o in Walk("F2 B yatak", new Vector3(3f, 8.3f, 6.4f))) yield return o;
        foreach (var o in Face(At(4.5f, 9.65f, 7f), 0.8f)) yield return o;
        foreach (var o in Shot("F2_yatak_sakin_yeri")) yield return o;
        foreach (var o in Walk("F2 A salon", new Vector3(3f, 6.1f, 6.4f), new Vector3(-3f, 5.8f, 6.4f))) yield return o;
        foreach (var o in ToggleDoor("Door_F2_A_Salon")) yield return o;
        foreach (var o in Walk("F2 A salon ici", new Vector3(-3f, 3.4f, 6.4f), new Vector3(-4f, 1.5f, 6.4f))) yield return o;
        foreach (var o in ToggleDoor("Door_F2_A_Balcony")) yield return o;
        foreach (var o in Walk("F2 A balkon", new Vector3(-4f, -0.5f, 6.4f))) yield return o;
        foreach (var o in Shot("balkon_sakin_yeri")) yield return o;
        foreach (var o in Wait(60f)) yield return o;
        Log("sondukten sonra ~2 dk: yeniden yanma?");
        foreach (var o in Walk("sokaga don", new Vector3(-4f, 1.5f, 6.4f), new Vector3(-3f, 3.4f, 6.4f), new Vector3(-3f, 6.1f, 6.4f), new Vector3(0f, 6.1f, 6.4f))) yield return o;
        foreach (var o in Walk("merdiven inis F2-F1", StairsDown(1))) yield return o;
        foreach (var o in Walk("merdiven inis F1-F0 yarisi", StairsDown(0)[1], new Vector3(-0.85f, 8.6f, 2.5f))) yield return o;
        foreach (var o in Shot("merdiven_inis")) yield return o;
        foreach (var o in Walk("merdiven inis F1-F0", StairsDown(0)[2], StairsDown(0)[3], StairsDown(0)[4], new Vector3(0.6f, 6.1f, 0f))) yield return o;
        foreach (var o in Walk("cikis", new Vector3(0f, 2.5f, 0f), new Vector3(0f, -1.5f, 0f), new Vector3(1f, -7.2f, -0.12f))) yield return o;
        foreach (var o in Face(At(0f, 0f, 8f), 1.2f)) yield return o;
        foreach (var o in Shot("kazandiktan_sonra_sokak")) yield return o;
        foreach (var o in Walk("teslim alani", new Vector3(9f, -8.5f, -0.12f))) yield return o;
        foreach (var o in Face(At(7.6f, -3.9f, 0.5f), 0.8f)) yield return o;
        foreach (var o in Shot("teslim_alani_hidrant")) yield return o;
        foreach (var o in Walk("hidrant", new Vector3(7.6f, -4.9f, -0.12f))) yield return o;
        foreach (var o in StepTowards(At(7.6f, -3.9f, 0f))) yield return o;
        Log("hidrant yaninda ipucu");
        foreach (var o in Walk("branda yeri", new Vector3(-4f, -4.6f, 0f))) yield return o;
        foreach (var o in Face(At(-4f, -0.8f, 2.6f), 0.8f)) yield return o;
        foreach (var o in Shot("branda_yeri")) yield return o;
        Log("hizli oyun bitti");
    }

    // ---- 3. Kenar ve köşe denemeleri ----

    private static IEnumerable<object> EdgePlay()
    {
        // Sokak sınırları
        foreach (var o in Walk("sokak guney siniri", new Vector3(1f, -11f, -0.12f))) yield return o;
        foreach (var o in Push("guney siniri", new Vector2(0f, -1f), 3f, true)) yield return o;
        foreach (var o in Shot("guney_siniri")) yield return o;
        foreach (var o in Walk("bati", new Vector3(-12f, -7f, -0.12f))) yield return o;
        foreach (var o in Push("bati siniri", new Vector2(-1f, 0f), 3f, true)) yield return o;
        foreach (var o in Shot("bati_siniri")) yield return o;
        // Giriş, kapı kanadı oyuncunun üstüne kapanıyor
        foreach (var o in Walk("iceri", new Vector3(0f, -3f, 0f), new Vector3(0f, 2.5f, 0f), new Vector3(0f, 6.1f, 0f))) yield return o;
        // Merdiven altı ve zemin köşeleri
        foreach (var o in Walk("merdiven alti onu", new Vector3(-0.8f, 7.2f, 0f))) yield return o;
        foreach (var o in Push("merdiven alti", new Vector2(0f, 1f), 2.6f, false)) yield return o;
        foreach (var o in Shot("merdiven_alti")) yield return o;
        foreach (var o in Push("merdiven alti kose", new Vector2(-1f, 1f), 2.6f, true)) yield return o;
        foreach (var o in Walk("merdiven altindan cikis", new Vector3(0f, 6.1f, 0f))) yield return o;
        foreach (var o in Walk("1. kat", StairsUp(0))) yield return o;
        // Kapı kanadı süpürmesi
        foreach (var o in Walk("F1 B salon kapisi", new Vector3(3f, 5.8f, 3.2f))) yield return o;
        foreach (var o in ToggleDoor("Door_F1_B_Salon")) yield return o;
        foreach (var o in Walk("kanat yolu", new Vector3(3.05f, 4.2f, 3.2f))) yield return o;
        foreach (var o in ToggleDoor("Door_F1_B_Salon")) yield return o;
        DoorOverlap("Door_F1_B_Salon");
        foreach (var o in Shot("kapi_ustume_kapandi")) yield return o;
        foreach (var o in Push("kapidan geri cekilme", new Vector2(0f, -1f), 1f, false)) yield return o;
        foreach (var o in Walk("kapi onune", new Vector3(3f, 3.6f, 3.2f), new Vector3(3f, 4.3f, 3.2f))) yield return o;
        foreach (var o in ToggleDoor("Door_F1_B_Salon")) yield return o;
        DoorOverlap("Door_F1_B_Salon");
        foreach (var o in Shot("kapi_icten_acildi")) yield return o;
        foreach (var o in Walk("esikte", new Vector3(3f, 3.6f, 3.2f), new Vector3(3.1f, 4.8f, 3.2f))) yield return o;
        foreach (var o in ToggleDoor("Door_F1_B_Salon")) yield return o;
        DoorOverlap("Door_F1_B_Salon");
        foreach (var o in Shot("esikte_kapi_kapandi")) yield return o;
        foreach (var o in Walk("esikten salona", new Vector3(3f, 3.4f, 3.2f))) yield return o;
        if (!Door("Door_F1_B_Salon").IsOpen && !arrived) foreach (var o in ToggleDoor("Door_F1_B_Salon")) yield return o;
        // Oda köşesi ve pencere
        foreach (var o in Walk("salon kose", new Vector3(5.7f, 1f, 3.2f))) yield return o;
        foreach (var o in Push("salon kose", new Vector2(1f, -1f), 2.4f, false)) yield return o;
        foreach (var o in Shot("oda_kosesi")) yield return o;
        foreach (var o in Push("yan pencere", new Vector2(1f, 0f), 2f, true)) yield return o;
        // Kanat arkası
        foreach (var o in Walk("kanat arkasi", new Vector3(4.6f, 4.3f, 3.2f))) yield return o;
        foreach (var o in Push("kanat arkasi", new Vector2(-1f, 1f), 2.4f, false)) yield return o;
        foreach (var o in Shot("kapi_arkasi")) yield return o;
        // Balkon: korkuluk
        foreach (var o in Walk("balkon kapisi", new Vector3(4f, 1.5f, 3.2f))) yield return o;
        foreach (var o in ToggleDoor("Door_F1_B_Balcony")) yield return o;
        foreach (var o in Walk("balkon", new Vector3(4f, -0.5f, 3.2f))) yield return o;
        foreach (var o in Push("balkon korkulugu", new Vector2(0f, -1f), 2.4f, false, true)) yield return o;
        foreach (var o in Shot("balkon_korkuluk")) yield return o;
        foreach (var o in Push("balkon kose", new Vector2(1f, -1f), 2.4f, false)) yield return o;
        foreach (var o in Fall("balkon F1", new Vector2(0f, -1f), "balkondan_dusus")) yield return o;
        Log("kenar oyunu bitti");
    }

    // ---- 4. Yangını söndürüp üst katın kenarlarını ve bina çevresini dener ----

    private static IEnumerable<object> UpperPlay()
    {
        Press(Key.LeftShift);
        foreach (var o in Walk("iceri", new Vector3(0f, -1.5f, 0f), new Vector3(0f, 6.1f, 0f))) yield return o;
        foreach (var o in Walk("1. kat", StairsUp(0))) yield return o;
        foreach (var o in Walk("2. kat", StairsUp(1))) yield return o;
        Release(Key.LeftShift);
        foreach (var o in TakeTube(2)) yield return o;
        foreach (var o in Walk("yangin odasi", new Vector3(3f, 6.1f, 6.4f), new Vector3(3f, 4.1f, 6.4f))) yield return o;
        foreach (var o in SprayNode("FireNode_16", 14f)) yield return o;
        foreach (var o in EmptyTube()) yield return o;
        Log("bos tupu birak");
        foreach (var o in Tap(Key.E)) yield return o;
        foreach (var o in Wait(0.4f)) yield return o;
        foreach (var o in Shot("bos_tup_yerde")) yield return o;
        // Balkondan atlama: önce yerinde, sonra koşarak zıplama
        foreach (var o in Walk("F2 B balkon kapisi", new Vector3(3.2f, 2f, 6.4f), new Vector3(4f, 1.5f, 6.4f))) yield return o;
        foreach (var o in ToggleDoor("Door_F2_B_Balcony")) yield return o;
        foreach (var o in Walk("F2 B balkon", new Vector3(4f, 1.5f, 6.4f), new Vector3(4f, -0.3f, 6.4f))) yield return o;
        foreach (var o in Fall("balkon F2 (6,4 m)", new Vector2(0f, -1f), "F2_balkondan_atlama")) yield return o;
        if (B(player.transform.position).z > 5f)
        {
            foreach (var o in Walk("atlama icin geri", new Vector3(4f, 1.2f, 6.4f))) yield return o;
            foreach (var o in LeapFrom(new Vector2(0f, -1f), 0.9f, "F2_kosarak_atlama")) yield return o;
        }
        if (player.IsDown) while (player.IsDown) yield return null;
        foreach (var o in Wait(0.5f)) yield return o;
        if (B(player.transform.position).z > 5f) foreach (var o in Walk("koridora", new Vector3(4f, -0.4f, 6.4f), new Vector3(4f, 1.5f, 6.4f), new Vector3(3f, 3f, 6.4f), new Vector3(3f, 6.1f, 6.4f))) yield return o;
        else
        {
            foreach (var o in Walk("tekrar iceri", new Vector3(0f, -3f, 0f), new Vector3(0f, 6.1f, 0f))) yield return o;
            foreach (var o in Walk("1. kat", StairsUp(0))) yield return o;
            foreach (var o in Walk("ara sahanlik", StairsUp(1)[0], StairsUp(1)[1])) yield return o;
            foreach (var o in Push("sahanlik kosesi", new Vector2(1f, 1f), 2.4f, false)) yield return o;
            foreach (var o in Shot("sahanlik_kosesi")) yield return o;
            foreach (var o in Push("sahanlik penceresi", new Vector2(-1f, 0.6f), 2.4f, true)) yield return o;
            foreach (var o in Walk("2. kat", StairsUp(1)[2], StairsUp(1)[3], StairsUp(1)[4])) yield return o;
        }
        // Merdiven boşluğu korkuluğu
        foreach (var o in Walk("korkuluk onu", new Vector3(0.7f, 6.7f, 6.4f))) yield return o;
        foreach (var o in Push("F2 merdiven korkulugu", new Vector2(0f, 1f), 3f, true, true)) yield return o;
        foreach (var o in Shot("F2_merdiven_korkulugu")) yield return o;
        if (B(player.transform.position).z < 6f) { Log("korkulugu asip dustu"); while (player.IsDown) yield return null; }
        // 3. kat ve yangın merdiveni
        foreach (var o in Walk("yangin cikisi", new Vector3(0f, 6.1f, 6.4f), new Vector3(5.8f, 6.1f, 6.4f), new Vector3(7f, 6.1f, 6.4f))) yield return o;
        foreach (var o in Shot("yangin_merdiveni")) yield return o;
        foreach (var o in Push("3. kata cikan kapi", new Vector2(0f, 1f), 2.6f, true)) yield return o;
        foreach (var o in Face(At(7.2f, 9f, 9.5f), 0.8f)) yield return o;
        foreach (var o in Shot("ucuncu_kat_engeli")) yield return o;
        foreach (var o in Walk("dis sahanlik", new Vector3(7.95f, 6.1f, 6.4f))) yield return o;
        foreach (var o in Push("yangin sahanligi disi", new Vector2(1f, 0f), 3f, true, true)) yield return o;
        foreach (var o in Shot("yangin_sahanligi_kenar")) yield return o;
        foreach (var o in Push("yangin sahanligi ucu", new Vector2(0f, -1f), 3f, true)) yield return o;
        foreach (var o in Walk("ara sahanlik", new Vector3(7.95f, 6.1f, 6.4f), new Vector3(7.95f, 9.9f, 4.8f))) yield return o;
        foreach (var o in Push("ara sahanlik disi", new Vector2(1f, 0.4f), 3f, true)) yield return o;
        foreach (var o in Shot("ara_sahanlik")) yield return o;
        foreach (var o in Walk("asagi", new Vector3(6.95f, 9.9f, 4.8f), new Vector3(6.95f, 6.1f, 3.2f), new Vector3(7.95f, 6.1f, 3.2f), new Vector3(7.95f, 9.9f, 1.6f), new Vector3(6.95f, 9.9f, 1.6f), new Vector3(6.95f, 6.1f, 0f))) yield return o;
        foreach (var o in Shot("yangin_merdiveni_alt")) yield return o;
        // Zemin çıkışından geri içeri
        foreach (var o in Walk("zemin cikistan iceri", new Vector3(7f, 6.1f, 0f), new Vector3(5.5f, 6.1f, 0f), new Vector3(7f, 6.1f, 0f), new Vector3(8.2f, 6.1f, 0f))) yield return o;
        foreach (var o in Walk("bina arkasi", new Vector3(9f, 13f, 0f), new Vector3(0f, 13f, 0f))) yield return o;
        foreach (var o in Shot("bina_arkasi")) yield return o;
        foreach (var o in Walk("bina bati yani", new Vector3(-9f, 13f, 0f), new Vector3(-9f, 1f, 0f), new Vector3(-9f, -3f, 0f))) yield return o;
        foreach (var o in Shot("bina_bati")) yield return o;
        Log("ust kat oyunu bitti");
    }

    // Koşarak gelip bir kez zıplar
    private static IEnumerable<object> LeapFrom(Vector2 dir, float runDistance, string shot)
    {
        float yaw = Quaternion.LookRotation(Bolum1Coordinates.ToUnity(new Vector3(dir.x, dir.y, 0f))).eulerAngles.y, hp = health.Current;
        while (Mathf.Abs(Mathf.DeltaAngle(orbit.Yaw, yaw)) > 1f) { Turn(yaw, 14f + orbit.TiltOffset); yield return null; }
        Vector3 from = player.transform.position;
        Press(Key.LeftShift); Press(Key.W);
        float end = Time.time + 3f, top = from.y;
        bool jumped = false;
        while (Time.time < end && !player.IsDown)
        {
            orbit.Yaw = yaw;
            top = Mathf.Max(top, player.transform.position.y);
            if (!jumped && Flat(from, player.transform.position) > runDistance) { jumped = true; Press(Key.Space); yield return null; yield return null; Release(Key.Space); }
            yield return null;
        }
        Release(Key.W); Release(Key.LeftShift);
        Log("kosarak atlama: en yuksek ayak " + F(top - from.y) + " m, yerde " + player.IsDown);
        foreach (var o in Shot(shot)) yield return o;
        float t = Time.time;
        while (player.IsDown && Time.time - t < 20f) yield return null;
        Log("kosarak atlama sonucu: can " + F(hp) + " -> " + F(health.Current) + ", yerde " + F(Time.time - t) + " sn");
    }

    private static void DoorOverlap(string id)
    {
        var cc = player.GetComponent<CharacterController>();
        var c = Door(id).Leaf.GetComponentInChildren<BoxCollider>();
        bool overlap = Physics.ComputePenetration(cc, player.transform.position, player.transform.rotation, c, c.transform.position, c.transform.rotation, out Vector3 dir, out float depth);
        Log("kapi " + id + " acik " + Door(id).IsOpen + ": kanat govdenin icinde " + overlap + ", derinlik " + F(depth) + " m");
    }

    private static IEnumerable<object> Fall(string name, Vector2 dir, string shot)
    {
        float hp = health.Current, start = Time.time;
        foreach (var o in Push(name, dir, 5f, true, true)) yield return o;
        Log("atlama denemesi " + name + ": yerde " + player.IsDown);
        foreach (var o in Wait(0.4f)) yield return o;
        foreach (var o in Shot(shot)) yield return o;
        float t = Time.time;
        while (player.IsDown && Time.time - t < 20f) yield return null;
        Log("atlama sonucu " + name + ": can " + F(hp) + " -> " + F(health.Current) + ", yerde " + F(Time.time - t) + " sn, toplam " + F(Time.time - start) + " sn");
    }
}
