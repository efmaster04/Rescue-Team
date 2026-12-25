using System;
using System.Collections.Generic;
using System.Linq;
using RescueHazards;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Object = UnityEngine.Object;

// Oyuncunun çevre kancaları: ortam hasarı, dış kuvvet, hareket kipi, elde alet, genel etkileşim, tek oyuncu kalkışı.
// Yangin_Apartman sahnesindeki gerçek oyuncu Play'de çalışır; önce boş bir test zemininde sahte hacim / alan / aletle,
// sonra gerçek tüp, gerçek kapı ve gerçek dumanla. Fare ve klavye sanal aygıttan PlayerInputReader yoluyla gelir.
// Batchmode: bash unity-kos.sh <proje> PlayerHazardVerify.Run <log>
[InitializeOnLoad]
public static class PlayerHazardVerify
{
    private const string StageKey = "PlayerHazardVerify.Stage";
    private const string ExtinguisherModel = "Assets/Models/Props/FireExtinguisher/SM_FireExtinguisher.fbx";
    private const float Dt = 1f / 60f;
    private static readonly Vector3 Arena = new Vector3(300f, 0f, 300f);

    private static int fails, lastFrame;
    private static double started;
    private static IEnumerator<object> scenario;

    private static ThirdPersonPlayer player;
    private static PlayerHealth health;
    private static PlayerCombat combat;
    private static PlayerInteraction interaction;
    private static PlayerInputReader reader;
    private static OrbitCamera orbit;
    private static Mouse mouse;
    private static Keyboard keyboard;

    static PlayerHazardVerify()
    {
        if (SessionState.GetString(StageKey, "") == "play") EditorApplication.update += Tick;
    }

    [MenuItem("Rescue Team/Doğrula/Oyuncu Çevre Kancaları")]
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
            if (!done && EditorApplication.timeSinceStartup - started > 600) throw new Exception("zaman aşımı");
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
        Debug.Log(fails == 0 ? "VERIFY OK: PlayerHazardVerify" : "VERIFY FAILED: PlayerHazardVerify (" + fails + ")");
        if (Application.isBatchMode) EditorApplication.Exit(fails == 0 ? 0 : 1);
        else EditorApplication.isPlaying = false;
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) fails++;
        Debug.Log((ok ? "[OK] " : "[FAIL] ") + what);
    }

    // ---- Sahte nesneler ----

    // Belirli bir yüksekliğin üstünde hasar (duman gibi)
    private sealed class FakeVolume : IHazardVolume
    {
        public float EdgeY, Rate = 5f;
        public EnvDamage Kind = EnvDamage.Smoke;
        public bool Sample(Vector3 head, out EnvDamage kind, out float damagePerSecond)
        {
            kind = Kind;
            damagePerSecond = Rate;
            return head.y > EdgeY;
        }
    }

    private sealed class FakeField : IForceField
    {
        public Vector3 Velocity;
        public Vector3 VelocityAt(Vector3 position, float time) => Velocity;
    }

    private sealed class FakeMotion : IMotionOverride
    {
        public float Left;
        public int Steps;
        public Vector2 Input;
        public bool Step(ThirdPersonPlayer p, Vector2 input, float dt)
        {
            Steps++;
            Input = input;
            p.transform.position += Vector3.up * dt;
            Left -= dt;
            return Left > 0f;
        }
    }

    // Aynı zamanda basılı tutmalı etkileşim: elde başka hedef yokken E eldeki eşyanın eylemini çalıştırır
    private sealed class FakeTool : IHeldTool, IWorldInteractable
    {
        public float Seconds;
        public int Starts, Stops, Throws, Drops, WorldUses;
        public Vector3 Origin, Direction;
        private bool on;
        public bool AllowThrow => false;
        public Vector3 Center => player.transform.position + Vector3.up;
        public void ThrowFrom(ThirdPersonPlayer by, Vector3 velocity) => Throws++;
        public void DropFrom(ThirdPersonPlayer by) => Drops++;
        public void Use(bool held, Vector3 origin, Vector3 direction, float dt)
        {
            if (held && !on) Starts++;
            if (!held) Stops++;
            on = held;
            if (!held) return;
            Seconds += dt;
            Origin = origin;
            Direction = direction;
        }
        public string Hint => "Vanayı çevir";
        public float HoldSeconds => 1f;
        public bool CanUse(ThirdPersonPlayer p) => true;
        public void Use(ThirdPersonPlayer p) => WorldUses++;
    }

    // Unity nesnesi olan sahteler: kaydını silmeden yok edilen bileşenin yerini tutar
    private sealed class UnityFake : ScriptableObject, IMotionOverride, IForceField, IHazardVolume
    {
        public bool Step(ThirdPersonPlayer p, Vector2 input, float dt) => true;
        public Vector3 VelocityAt(Vector3 position, float time) => Vector3.right;
        public bool Sample(Vector3 head, out EnvDamage kind, out float damagePerSecond)
        {
            kind = EnvDamage.Fire;
            damagePerSecond = 5f;
            return true;
        }
    }

    // ---- Yardımcılar ----

    private static IEnumerable<object> Wait(float seconds)
    {
        float end = Time.time + seconds - 1e-4f;
        while (Time.time < end) yield return null;
    }

    private static IEnumerable<object> Place(Vector3 at, float yaw)
    {
        player.Teleport(at + Vector3.up * 0.02f, Quaternion.Euler(0f, yaw, 0f));
        orbit.Yaw = yaw;
        orbit.Pitch = 10f;
        foreach (var o in Wait(0.5f)) yield return o;
    }

    private static void Left(bool down) => InputSystem.QueueStateEvent(mouse, down ? new MouseState().WithButton(MouseButton.Left, true) : new MouseState());
    private static void Right(bool down) => InputSystem.QueueStateEvent(mouse, down ? new MouseState().WithButton(MouseButton.Right, true) : new MouseState());
    private static void E(bool down) => InputSystem.QueueStateEvent(keyboard, down ? new KeyboardState(Key.E) : new KeyboardState());

    private static IEnumerable<object> TapE()
    {
        E(true);
        yield return null; yield return null;
        E(false);
        yield return null; yield return null;
    }

    private static GameObject Box(string name, Vector3 center, Vector3 size)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.position = center;
        go.transform.localScale = size;
        return go;
    }

    private static float Flat(Vector3 a, Vector3 b) { a.y = b.y = 0f; return Vector3.Distance(a, b); }

    // ---- Senaryo ----

    private static IEnumerator<object> Scenario()
    {
        player = GameObject.Find(YanginSceneBuilder.PlayerName).GetComponent<ThirdPersonPlayer>();
        health = player.GetComponent<PlayerHealth>();
        combat = player.GetComponent<PlayerCombat>();
        interaction = player.GetComponent<PlayerInteraction>();
        reader = player.GetComponent<PlayerInputReader>();
        orbit = Object.FindAnyObjectByType<OrbitCamera>();
        player.animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        Box("TestFloor", Arena + Vector3.down * 0.5f, new Vector3(60f, 1f, 60f));
        Physics.SyncTransforms();

        var settings = InputSystem.settings;
        var behavior = settings.editorInputBehaviorInPlayMode;
        var background = settings.backgroundBehavior;
        settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        mouse = InputSystem.AddDevice<Mouse>("PlayerHazardMouse");
        keyboard = InputSystem.AddDevice<Keyboard>("PlayerHazardKeyboard");
        try
        {
            foreach (var part in new Func<IEnumerable<object>>[] { Damage, Force, Motion, Tool, Doors, RealExtinguisher, RealDoor, RealSmoke, Downed })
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

    private static IEnumerable<object> Damage()
    {
        reader.enabled = false; // eğilmeyi test verir
        foreach (var o in Place(Arena, 0f)) yield return o;
        var sensor = player.GetComponent<PlayerHazardSensor>();
        Check(sensor != null, "sensör gerçek oyuncuya kendiliğinden eklendi");
        var smoke = new FakeVolume { EdgeY = Arena.y + 1.1f };
        HazardVolumes.Add(smoke);

        var lost = new List<float>();
        foreach (float dt in new[] { 1f / 20f, 1f / 60f, 1f / 144f })
        {
            Time.captureDeltaTime = dt;
            health.SetHealthForTest(100f);
            foreach (var o in Wait(2f)) yield return o;
            lost.Add(100f - health.Current);
        }
        Time.captureDeltaTime = Dt;
        Check(lost.All(l => Mathf.Abs(l - 10f) <= 0.76f), "2 sn dumanda hasar kare hızından bağımsız (20/60/144 fps): " + string.Join(" / ", lost.Select(l => l.ToString("F2"))) + " (beklenen 10)");

        Vector3 before = player.transform.position;
        int hits = health.Hits;
        foreach (var o in Wait(0.5f)) yield return o;
        Check(player.HasControl && Flat(before, player.transform.position) < 0.001f && health.Hits == hits, "ortam hasarı sendeletmez ve itmez");

        var twin = new FakeVolume { EdgeY = Arena.y + 1.1f };
        HazardVolumes.Add(twin);
        foreach (var o in Wait(0.3f)) yield return o;
        float same = sensor.DamagePerSecond;
        twin.Kind = EnvDamage.Fire;
        foreach (var o in Wait(0.3f)) yield return o;
        Check(same == 5f && sensor.DamagePerSecond == 10f, "aynı tür katlanmaz, farklı tür toplanır: " + same + " / " + sensor.DamagePerSecond);
        HazardVolumes.Remove(twin);

        player.SetCrouchInput(true);
        foreach (var o in Wait(0.3f)) yield return o;
        health.SetHealthForTest(80f);
        foreach (var o in Wait(1.5f)) yield return o;
        Check(player.IsCrouching && health.Current == 80f, "eğilince duman altında hasar yok (baş " + (sensor.HeadPoint.y - Arena.y).ToString("F2") + " m)");
        player.SetCrouchInput(false);
        HazardVolumes.Remove(smoke);
        foreach (var o in Wait(0.3f)) yield return o;

        int volumes = HazardVolumes.All.Count;
        var dead = ScriptableObject.CreateInstance<UnityFake>();
        HazardVolumes.Add(dead);
        foreach (var o in Wait(0.3f)) yield return o;
        bool lived = sensor.DamagePerSecond == 5f && HazardVolumes.All.Count == volumes + 1;
        Object.DestroyImmediate(dead);
        foreach (var o in Wait(0.3f)) yield return o;
        Check(lived && HazardVolumes.All.Count == volumes && sensor.DamagePerSecond == 0f, "yok edilen hacim örneklemede listeden ayıklanır");
        health.SetHealthForTest(100f);

        foreach (bool healthFirst in new[] { true, false })
        {
            var other = new GameObject("TestOrder");
            other.transform.position = Arena + new Vector3(-20f, 0f, 0f);
            other.AddComponent<CharacterController>();
            if (healthFirst) { other.AddComponent<PlayerHealth>(); other.AddComponent<ThirdPersonPlayer>(); }
            else { other.AddComponent<ThirdPersonPlayer>(); other.AddComponent<PlayerHealth>(); }
            int count = other.GetComponents<PlayerHazardSensor>().Length;
            Object.DestroyImmediate(other);
            Check(count == 1, (healthFirst ? "önce can, sonra oyuncu" : "önce oyuncu, sonra can") + " eklenince bir sensör kurulur: " + count);
        }
    }

    private static IEnumerable<object> Force()
    {
        var wind = new FakeField { Velocity = new Vector3(1.5f, 0f, 0f) };
        foreach (var o in Place(Arena, 0f)) yield return o;
        float x = player.transform.position.x;
        ForceFields.Add(wind);
        foreach (var o in Wait(1f)) yield return o;
        float moved = player.transform.position.x - x;
        Check(Mathf.Abs(moved - 1.5f) < 0.1f, "1,5 m/sn alan 1 sn'de " + moved.ToString("F2") + " m taşıdı");

        player.SuspendControl(0.5f);
        yield return null; yield return null;
        x = player.transform.position.x;
        foreach (var o in Wait(0.3f)) yield return o;
        Check(Mathf.Abs(player.transform.position.x - x) < 0.001f, "kontrol kesikken alan etkisiz");

        var wall = Box("TestWall", player.transform.position + new Vector3(1f, 1f, 0f), new Vector3(0.2f, 3f, 4f));
        foreach (var o in Wait(2f)) yield return o;
        Check(player.transform.position.x < wall.transform.position.x - 0.3f, "alan oyuncuyu duvardan geçirmez");
        Object.Destroy(wall);
        ForceFields.Remove(wind);
        yield return null;
        x = player.transform.position.x;
        foreach (var o in Wait(0.3f)) yield return o;
        Check(Mathf.Abs(player.transform.position.x - x) < 0.001f, "alan kaldırılınca itme biter");

        // Bozuk ve aşırı değerler
        foreach (var o in Place(Arena, 0f)) yield return o;
        var broken = new FakeField { Velocity = new Vector3(float.NaN, float.PositiveInfinity, 0f) };
        ForceFields.Add(broken);
        ForceFields.Add(wind);
        yield return null; yield return null;
        Check(player.EnvironmentVelocity == wind.Velocity, "NaN / sonsuz veren alan süzülür, sağlam alan etkisini korur: " + player.EnvironmentVelocity);
        ForceFields.Remove(broken);
        wind.Velocity = new Vector3(300f, 500f, 400f);
        yield return null;
        Vector3 capped = player.EnvironmentVelocity;
        wind.Velocity = Vector3.zero;
        Check(Mathf.Abs(new Vector2(capped.x, capped.z).magnitude - player.maxEnvironmentSpeed) < 0.01f && Mathf.Abs(capped.y - player.maxEnvironmentLift) < 0.01f,
            "aşırı hız tavana iner: " + capped);

        var dead = ScriptableObject.CreateInstance<UnityFake>();
        int count = ForceFields.All.Count;
        ForceFields.Add(dead);
        Object.DestroyImmediate(dead);
        yield return null; yield return null;
        Check(ForceFields.All.Count == count, "yok edilen alan örneklemede listeden ayıklanır");

        // Yukarı akım: sabit yükseliş, akım bitince sıradan düşüş
        foreach (var o in Place(Arena, 0f)) yield return o;
        float ground = player.transform.position.y;
        wind.Velocity = new Vector3(0f, 4f, 0f);
        foreach (var o in Wait(0.5f)) yield return o;
        float y1 = player.transform.position.y;
        foreach (var o in Wait(0.5f)) yield return o;
        float y2 = player.transform.position.y;
        wind.Velocity = Vector3.zero;
        foreach (var o in Wait(0.2f)) yield return o;
        float drop = y2 - player.transform.position.y;
        Check(Mathf.Abs(y2 - y1 - 1f) < 0.1f && y1 - ground > 0.8f && drop > 0.5f && drop < 1.2f,
            "4 m/sn yukarı akımda yükseliş sabit (0,5 sn'de " + (y1 - ground).ToString("F2") + " / " + (y2 - y1).ToString("F2") + " m), akım bitince 0,2 sn'de " + drop.ToString("F2") + " m düşüş");
        foreach (var o in Wait(1f)) yield return o;
        wind.Velocity = new Vector3(0f, 0.5f, 0f);
        player.Teleport(Arena + Vector3.up * 2f, Quaternion.identity);
        foreach (var o in Wait(0.7f)) yield return o;
        Check(Mathf.Abs(player.transform.position.y - ground) < 0.05f, "zayıf yukarı akım oyuncuyu havada tutmaz");

        // Sedye kilidi: rüzgâr serbest ucu duvara sokmaz
        foreach (var o in Place(Arena, 0f)) yield return o;
        var stretcher = ((GameObject)Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Bolum1/Stretcher.prefab"), Arena + new Vector3(0f, 0f, 1.5f), Quaternion.identity)).GetComponent<StretcherController>();
        yield return null;
        bool grabbed = stretcher.Grab(player, false, false);
        foreach (var o in Wait(0.6f)) yield return o;
        wall = Box("TestWall", player.transform.position + new Vector3(0f, 1f, 4f), new Vector3(6f, 3f, 0.2f));
        Physics.SyncTransforms();
        wind.Velocity = new Vector3(0f, 0f, 1.5f);
        float z = player.transform.position.z;
        foreach (var o in Wait(3f)) yield return o;
        bool clear = stretcher.SoloCarryClear(player, player.transform.position, player.transform.rotation, out string why);
        moved = player.transform.position.z - z;
        Check(grabbed && stretcher.IsRaised && clear && player.CarryBlockedNow && moved > 0.3f && moved < 2.5f,
            "sedye taşırken rüzgâr oyuncuyu " + moved.ToString("F2") + " m taşır, sedye duvara girmeden durur " + why);
        ForceFields.Remove(wind);
        stretcher.Release(player);
        Object.Destroy(stretcher.gameObject);
        Object.Destroy(wall);
        yield return null;
    }

    private static IEnumerable<object> Motion()
    {
        foreach (var o in Place(Arena, 0f)) yield return o;
        var mode = new FakeMotion { Left = 0.5f };
        player.SetMoveInput(new Vector2(0f, 1f));
        float y = player.transform.position.y, z = player.transform.position.z;
        Check(player.SetMotionOverride(mode), "hareket kipi başladı");
        foreach (var o in Wait(0.4f)) yield return o;
        Check(player.MotionOverride == mode && mode.Input.y == 1f && player.transform.position.y > y + 0.3f && Mathf.Abs(player.transform.position.z - z) < 0.001f,
            "kip konumu taşır, girdiyi alır, normal yürüyüş yok");
        foreach (var o in Wait(0.3f)) yield return o;
        Check(player.MotionOverride == null && player.transform.position.z > z, "false dönünce kip biter, yürüyüş sürer");
        player.SetMoveInput(Vector2.zero);
        foreach (var o in Wait(0.5f)) yield return o;
        Check(!player.IsDown && Mathf.Abs(player.transform.position.y - y) < 0.05f, "kip sonrası yere iner");

        // Kip sürerken eğilme, alet ve E kapalı; bitince açılır
        var tool = new FakeTool();
        player.HeldProp = tool;
        yield return null; yield return null;
        bool before = interaction.CurrentHint != "" && combat.CanUseTool && player.CanCrouch;
        mode = new FakeMotion { Left = 0.5f };
        player.SetMotionOverride(mode);
        player.SetCrouchInput(true);
        interaction.SetInteractHeld(true);
        combat.SetToolHeld(true);
        foreach (var o in Wait(0.3f)) yield return o;
        Check(before && player.MotionOverride == mode && !player.IsCrouching && !combat.UsingTool && tool.Starts == 0 && interaction.CurrentHint == "" && interaction.WorldProgress == 0f,
            "kip sürerken eğilme, alet ve E kapalı");
        foreach (var o in Wait(0.5f)) yield return o;
        Check(player.MotionOverride == null && player.IsCrouching && combat.UsingTool && interaction.CurrentHint != "", "kip bitince üçü de açılır");
        player.SetCrouchInput(false);
        interaction.SetInteractHeld(false);
        combat.SetToolHeld(false);
        player.HeldProp = null;
        foreach (var o in Wait(0.3f)) yield return o;

        var dead = ScriptableObject.CreateInstance<UnityFake>();
        player.SetMotionOverride(dead);
        yield return null; yield return null;
        bool active = player.MotionOverride != null;
        Object.DestroyImmediate(dead);
        z = player.transform.position.z;
        player.SetMoveInput(new Vector2(0f, 1f));
        foreach (var o in Wait(0.3f)) yield return o;
        player.SetMoveInput(Vector2.zero);
        Check(active && player.MotionOverride == null && player.transform.position.z > z + 0.3f, "yok edilen kip kendiliğinden bırakılır, oyuncu yürür");
    }

    private static IEnumerable<object> Tool()
    {
        foreach (var o in Place(Arena, 0f)) yield return o;
        reader.enabled = true;
        yield return null; yield return null;
        var tool = new FakeTool();
        player.HeldProp = tool;
        foreach (bool first in new[] { false, true })
        {
            string view = first ? "1. şahıs" : "3. şahıs";
            if (first) { orbit.ToggleMode(); foreach (var o in Wait(0.6f)) yield return o; }
            var target = Box("TestTarget", player.transform.position + new Vector3(0f, 1f, 5f), new Vector3(6f, 6f, 0.2f));
            Physics.SyncTransforms();
            tool.Seconds = 0f;
            tool.Starts = tool.Stops = 0;
            int punches = combat.Punches, tackles = combat.Tackles;
            Left(true);
            yield return null;
            foreach (var o in Wait(1f)) yield return o;
            Vector3 cam = orbit.transform.forward;
            float angle = Vector3.Angle(combat.AimPoint() - tool.Origin, tool.Direction);
            float reach = Flat(tool.Origin, player.transform.position), height = tool.Origin.y - player.transform.position.y;
            bool using1 = combat.UsingTool;
            Left(false);
            foreach (var o in Wait(0.2f)) yield return o;
            Check(using1 && Mathf.Abs(tool.Seconds - 1f) < 0.06f && tool.Starts == 1 && tool.Stops == 1 && !combat.UsingTool,
                view + ": sol tık basılıyken alet çalışır (" + tool.Seconds.ToString("F2") + " sn), bırakınca bir kez durur");
            Check(angle < 1f && Mathf.Abs(tool.Direction.magnitude - 1f) < 1e-3f && Vector3.Angle(cam, tool.Direction) < 30f && reach < 0.5f && height > 0.5f && height < 1.3f,
                view + ": ışın elden (" + reach.ToString("F2") + " m önde, " + height.ToString("F2") + " m yukarıda) nişan noktasına, sapma " + angle.ToString("F2") + "°");
            Check(combat.Punches == punches && combat.Tackles == tackles, view + ": aletle yumruk ve dalış yok");
            Object.Destroy(target);
            yield return null;
        }
        orbit.ToggleMode();
        foreach (var o in Wait(0.6f)) yield return o;

        Right(true);
        foreach (var o in Wait(0.3f)) yield return o;
        bool aimed = combat.Aiming;
        Right(false);
        foreach (var o in Wait(1f)) yield return o;
        Check(!aimed && tool.Throws == 0 && player.HeldProp == tool, "AllowThrow false: sağ tık nişan almaz, fırlatmaz");

        Left(true);
        foreach (var o in Wait(0.2f)) yield return o;
        bool was = combat.UsingTool;
        reader.InputBlocked = true;
        yield return null; yield return null;
        Check(was && !combat.UsingTool, "arayüz açılınca alet durur");
        reader.InputBlocked = false;
        Left(false);
        yield return null; yield return null;

        // ThiefSettings olmayan bölüm
        var thiefSettings = combat.settings;
        combat.settings = null;
        tool.Seconds = 0f;
        Left(true);
        foreach (var o in Wait(0.3f)) yield return o;
        Left(false);
        yield return null; yield return null;
        Check(tool.Seconds > 0.2f && !combat.UsingTool && !combat.CanAct, "ThiefSettings yokken alet çalışır, yumruk kapalı kalır");
        combat.settings = thiefSettings;

        // Doğrudan komut (ağ yolu): yerel girdi olmadan o karede geçerli, yinelenmezse biter
        tool.Seconds = 0f;
        tool.Starts = tool.Stops = 0;
        for (int i = 0; i < 10; i++)
        {
            combat.UseTool(true, player.transform.position + Vector3.up, Vector3.left, Dt);
            yield return null;
        }
        bool kept = combat.UsingTool && tool.Starts == 1 && tool.Stops == 0 && tool.Direction == Vector3.left && Mathf.Abs(tool.Seconds - 10f * Dt) < 1e-4f;
        yield return null; yield return null;
        Check(kept && !combat.UsingTool && tool.Stops == 1, "doğrudan UseTool karede ezilmez, yinelenmeyince bir kez durur (" + tool.Seconds.ToString("F3") + " sn)");

        // Kullanılamazken basılan tık sonradan kendiliğinden başlamaz
        player.SuspendControl(0.3f);
        bool accepted = combat.Attack();
        foreach (var o in Wait(0.1f)) yield return o;
        reader.enabled = false; // okuyucu basılı durumu temizlemesin
        player.SuspendControl(0.2f);
        accepted |= combat.Attack();
        foreach (var o in Wait(0.5f)) yield return o;
        Check(!accepted && !combat.UsingTool && player.HasControl, "reddedilen tık basılı sayılmaz");
        reader.enabled = true;
        yield return null; yield return null;

        // Bileşen kapanınca ilerleme sıfırlanır
        E(true);
        foreach (var o in Wait(0.5f)) yield return o;
        float progress = interaction.WorldProgress;
        interaction.enabled = false;
        bool cleared = interaction.WorldProgress == 0f;
        interaction.enabled = true;
        E(false);
        yield return null; yield return null;
        Check(progress > 0.35f && cleared && tool.WorldUses == 0, "PlayerInteraction kapanınca basılı tutma ilerlemesi sıfırlanır (" + progress.ToString("F2") + ")");

        // Basılı tutmalı etkileşim (eldeki aletin kendi eylemi)
        E(true);
        foreach (var o in Wait(0.5f)) yield return o;
        float half = interaction.WorldProgress;
        E(false);
        yield return null; yield return null;
        Check(half > 0.35f && half < 0.65f && interaction.WorldProgress == 0f && tool.WorldUses == 0, "basılı tutma yarıda bırakılınca sıfırlanır (" + half.ToString("F2") + ")");
        E(true);
        foreach (var o in Wait(2.5f)) yield return o;
        E(false);
        yield return null; yield return null;
        Check(tool.WorldUses == 1 && interaction.CurrentHint == "E (basılı tut): Vanayı çevir", "süre dolunca tek kullanım: " + tool.WorldUses + ", ipucu \"" + interaction.CurrentHint + "\"");

        Left(true);
        foreach (var o in Wait(0.2f)) yield return o;
        int stops = tool.Stops;
        player.HeldProp = null;
        foreach (var o in Wait(0.1f)) yield return o;
        Check(tool.Stops == stops + 1 && !combat.UsingTool, "alet elden gidince kullanım biter");
        Left(false);
        yield return null; yield return null;
    }

    // Menzil, yüz ve görüş kuralı; test zemininde HazardDoor ile
    private static IEnumerable<object> Doors()
    {
        var hinge = new GameObject("TestDoor");
        hinge.transform.position = Arena + new Vector3(-0.45f, 0f, 10f);
        var leaf = new GameObject("Leaf").transform;
        leaf.SetParent(hinge.transform, false);
        leaf.gameObject.AddComponent<Rigidbody>().isKinematic = true;
        var box = leaf.gameObject.AddComponent<BoxCollider>();
        box.center = new Vector3(0.45f, 1f, 0f);
        box.size = new Vector3(0.9f, 2f, 0.05f);
        var door = hinge.AddComponent<HazardDoor>();
        door.Configure("TestDoor", leaf, 95f, false, null);

        foreach (var o in Place(Arena + new Vector3(0f, 0f, 7f), 0f)) yield return o;
        Check(interaction.CurrentHint == "", "kapı 3 m'de menzil dışı");
        foreach (var o in Place(Arena + new Vector3(0f, 0f, 9.1f), 180f)) yield return o;
        Check(interaction.CurrentHint == "", "sırtı dönükken ipucu yok");
        foreach (var o in Place(Arena + new Vector3(0f, 0f, 9.1f), 0f)) yield return o;
        Check(interaction.CurrentHint == "E: Kapıyı aç", "kapıya dönükken ipucu: \"" + interaction.CurrentHint + "\"");
        var wall = Box("TestWall", Arena + new Vector3(0f, 1.5f, 9.6f), new Vector3(4f, 3f, 0.1f));
        Physics.SyncTransforms();
        yield return null; yield return null;
        foreach (var o in TapE()) yield return o;
        Check(interaction.CurrentHint == "" && !door.IsOpen, "duvarın arkasındaki kapı kullanılamaz");
        Object.Destroy(wall);
        Object.Destroy(hinge);
        yield return null; yield return null;
    }

    private static Extinguisher extinguisher;

    private static IEnumerable<object> RealExtinguisher()
    {
        var model = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(ExtinguisherModel));
        extinguisher = Extinguisher.Create(model, null, Arena + new Vector3(0f, 0f, 0.8f), Quaternion.identity);
        foreach (var o in Place(Arena, 0f)) yield return o;
        string hint = interaction.CurrentHint;
        foreach (var o in TapE()) yield return o;
        Check(hint == "E: Yangın söndürücüyü al" && player.HeldTool == (IHeldTool)extinguisher, "gerçek tüp E ile alındı (\"" + hint + "\")");
        foreach (var o in Wait(0.3f)) yield return o;

        float fill = extinguisher.Fill01;
        int punches = combat.Punches;
        Left(true);
        foreach (var o in Wait(1f)) yield return o;
        bool spraying = extinguisher.IsSpraying;
        Left(false);
        foreach (var o in Wait(0.2f)) yield return o;
        float after = extinguisher.Fill01;
        foreach (var o in Wait(0.3f)) yield return o;
        Check(spraying && after < fill && extinguisher.Fill01 == after && !extinguisher.IsSpraying && combat.Punches == punches,
            "gerçek tüp sol tıkla püskürtür, doluluk " + fill.ToString("F3") + " -> " + after.ToString("F3") + ", bırakınca durur");
    }

    private static IEnumerable<object> RealDoor()
    {
        // Kapalı başlayan bir oda kapısı; iki yanından zemini olan ve önü açık olan taraf seçilir
        HazardDoor door = null;
        foreach (var d in Object.FindObjectsByType<HazardDoor>(FindObjectsInactive.Exclude).OrderBy(d => d.DoorId, StringComparer.Ordinal))
        {
            if (d.IsOpen) continue;
            Bounds b = d.Leaf.GetComponentInChildren<Collider>().bounds;
            Vector3 normal = b.size.x < b.size.z ? Vector3.right : Vector3.forward;
            foreach (float side in new[] { 1f, -1f })
            {
                Vector3 at = new Vector3(b.center.x, b.min.y + 0.05f, b.center.z) + normal * (side * 0.8f);
                if (!GroundProbe.Find(at + Vector3.up * 0.3f, 0.6f, out RaycastHit ground)) continue;
                if (Physics.CheckCapsule(ground.point + Vector3.up * 0.4f, ground.point + Vector3.up * 1.3f, 0.3f, ~0, QueryTriggerInteraction.Ignore)) continue;
                foreach (var o in Place(ground.point, Quaternion.LookRotation(-normal * side).eulerAngles.y)) yield return o;
                door = d;
                break;
            }
            if (door != null) break;
        }
        Check(door != null, "sahnede denenecek kapalı kapı var");
        if (door == null) yield break;
        string hint = interaction.CurrentHint;
        foreach (var o in TapE()) yield return o;
        foreach (var o in Wait(0.6f)) yield return o;
        Check(hint == "E: Kapıyı aç" && door.IsOpen && player.HeldTool == (IHeldTool)extinguisher, "elde tüp varken gerçek kapı (" + door.DoorId + ") E ile açıldı, tüp elde kaldı (\"" + hint + "\")");

        foreach (var o in Place(Arena, 0f)) yield return o;
        hint = interaction.CurrentHint;
        foreach (var o in TapE()) yield return o;
        Check(hint == "E: Yangın söndürücüyü bırak" && player.HeldProp == null && extinguisher.Holder == null, "bakılan kapı yokken E tüpü bırakır (\"" + hint + "\")");
        Object.Destroy(extinguisher.gameObject);
        yield return null;
    }

    // Düğümün odasında, bütün alevlerden 1,2 m'den uzak, zemini olan ve oyuncunun sığdığı nokta
    private static bool FindSmokeSpot(FireSimRunner runner, int index, out Vector3 spot, out float flameDistance)
    {
        var nodes = runner.Sim.Graph.Nodes;
        var room = nodes[index];
        for (float radius = 1.4f; radius <= 3f; radius += 0.2f)
            for (int angle = 0; angle < 360; angle += 15)
            {
                Vector3 local = room.Position + Quaternion.Euler(0f, angle, 0f) * Vector3.forward * radius;
                Vector3 fromCenter = local - room.RoomCenter;
                if (Mathf.Abs(fromCenter.x) > room.RoomSize.x * 0.5f - 0.35f || Mathf.Abs(fromCenter.z) > room.RoomSize.z * 0.5f - 0.35f) continue;
                flameDistance = nodes.Where(n => n.Floor == room.Floor).Min(n => Flat(n.Position, local));
                if (flameDistance <= 1.2f) continue;
                if (!GroundProbe.Find(runner.Root.TransformPoint(local) + Vector3.up * 0.5f, 1f, out RaycastHit ground)) continue;
                spot = ground.point;
                if (Physics.CheckCapsule(spot + Vector3.up * 0.4f, spot + Vector3.up * 1.3f, 0.3f, ~0, QueryTriggerInteraction.Ignore)) continue;
                return true;
            }
        spot = Vector3.zero;
        flameDistance = 0f;
        return false;
    }

    private static IEnumerable<object> RealSmoke()
    {
        var runner = Object.FindAnyObjectByType<FireSimRunner>();
        Check(runner != null && runner.Sim != null, "sahnede yangın koşucusu çalışıyor");
        if (runner == null || runner.Sim == null) yield break;
        var registrar = runner.GetComponent<HazardRegistrar>();
        if (registrar == null) registrar = runner.gameObject.AddComponent<HazardRegistrar>();
        yield return null; yield return null;
        Check(HazardVolumes.All.Count(v => ReferenceEquals(v, runner.Smoke)) == 1, "HazardRegistrar gerçek duman hacmini kaydetti");

        int start = runner.Sim.Graph.IndexOf(runner.Sim.Graph.StartNodeId);
        for (int i = 0; i < 2000 && runner.Sim.Smoke(start) < 0.95f; i++) runner.Sim.Step();
        Vector3 node = runner.Root.TransformPoint(runner.Sim.Graph.Nodes[start].Position);
        GroundProbe.Find(node + Vector3.up * 0.5f, 2f, out RaycastHit ground);
        reader.enabled = false;
        bool found = FindSmokeSpot(runner, start, out Vector3 smokeSpot, out float flameDistance);
        Check(found, "aynı odada alevden uzak, boş bir nokta var (" + flameDistance.ToString("F2") + " m)");
        if (!found) yield break;
        foreach (var o in Place(smokeSpot, 0f)) yield return o;
        health.SetHealthForTest(100f);
        foreach (var o in Wait(2f)) yield return o;
        float standing = 100f - health.Current;
        player.SetCrouchInput(true);
        foreach (var o in Wait(0.3f)) yield return o;
        float crouchStart = health.Current;
        foreach (var o in Wait(1f)) yield return o;
        Check(Mathf.Abs(standing - 2f * runner.Sim.Settings.smokeDamagePerSecond) <= 0.76f && player.IsCrouching && health.Current == crouchStart,
            "gerçek duman (" + runner.Sim.Smoke(start).ToString("F2") + "): ayakta 2 sn'de " + standing.ToString("F1") + " can, eğikken " + (crouchStart - health.Current).ToString("F1"));

        // Alevin içinde eğilmek korumaz: duman başın üstünde kalır, hasar yalnız alevden gelir
        foreach (var o in Place(ground.point, 0f)) yield return o;
        health.SetHealthForTest(100f);
        foreach (var o in Wait(1f)) yield return o;
        float burned = 100f - health.Current, expected = runner.Sim.Settings.flameDamagePerSecond * runner.Sim.Burn(start);
        Check(player.IsCrouching && expected > 0f && Mathf.Abs(burned - expected) <= expected * 0.15f
            && player.GetComponent<PlayerHazardSensor>().DominantKind == EnvDamage.Fire,
            "alev içinde eğik de olsa hasar alır: 1 sn'de " + burned.ToString("F1") + " can (beklenen " + expected.ToString("F1") + ")");
        player.SetCrouchInput(false);
        registrar.enabled = false;
        Check(HazardVolumes.All.Count == 0, "kayıt bileşeni kapanınca hacim listesi boş");
    }

    private static IEnumerable<object> Downed()
    {
        reader.enabled = false;
        Vector3 spawn = health.respawnPoint.position;

        // Can 0: normal düşme akışı, eldeki düşer, 15 sn kuralı değişmedi
        foreach (var o in Place(Arena, 0f)) yield return o;
        var tool = new FakeTool();
        player.HeldProp = tool;
        health.SetHealthForTest(1f);
        var fire = new FakeVolume { EdgeY = Arena.y, Kind = EnvDamage.Fire, Rate = 20f };
        HazardVolumes.Add(fire);
        foreach (var o in Wait(0.4f)) yield return o;
        HazardVolumes.Remove(fire);
        Check(player.IsDown && health.DownByHealth && health.Deaths == 1 && tool.Drops == 1 && player.HeldProp == null, "ortam hasarıyla can 0: düşer, eldeki alet bırakılır");
        foreach (var o in Wait(6f)) yield return o;
        Check(player.IsDown, "can 0 düşüşünde 4 sn kuralı işlemez (" + health.RespawnRemaining.ToString("F1") + " sn kaldı)");
        foreach (var o in Wait(health.RespawnRemaining + 0.2f)) yield return o;
        Check(!player.IsDown && health.Current == health.Max && Flat(player.transform.position, spawn) < 0.3f, "can 0 düşüşü " + health.RespawnSeconds + " sn'de doğma noktasında tam canla biter");

        // Can dışı düşüş, tek oyuncu
        foreach (var o in Place(Arena, 0f)) yield return o;
        health.SetHealthForTest(60f);
        var motion = new FakeMotion { Left = 100f };
        player.SetMotionOverride(motion);
        yield return null;
        player.KnockDown(Vector3.up);
        float at = Time.time;
        int stoodUp = 0;
        Action<PlayerHealth> count = h => { if (!h.player.IsDown) stoodUp++; };
        health.StoodUpAlone += count;
        Check(player.MotionOverride == null, "düşünce hareket kipi biter");
        while (player.IsDown && Time.time - at < 8f) yield return null;
        float took = Time.time - at;
        Check(Mathf.Abs(took - health.SoloStandUpSeconds) < 0.1f && Flat(player.transform.position, spawn) < 0.3f && health.Current >= 60f && health.Current < 100f && health.SoloStandUps == 1,
            "tek oyuncu can dışı düşüşten " + took.ToString("F2") + " sn'de doğma noktasında kalktı, can " + health.Current.ToString("F0"));

        yield return null;
        health.StoodUpAlone -= count;
        Check(stoodUp == 1, "kalkış olayı, oyuncu ayaktayken bir kez geldi: " + stoodUp);

        // Taşıtta (botta) oyuncu denetimi kapalıdır: kalkış yok, denetim açılınca var
        foreach (var o in Place(Arena, 0f)) yield return o;
        player.KnockDown(Vector3.up);
        player.enabled = false;
        foreach (var o in Wait(5f)) yield return o;
        bool waited = player.IsDown && health.SoloStandUps == 1;
        player.enabled = true;
        yield return null; yield return null;
        Check(waited && !player.IsDown && health.SoloStandUps == 2, "taşıttayken kendi kendine kalkmaz, inince kalkar");

        // Bot varken eski davranış
        foreach (var o in Place(Arena, 0f)) yield return o;
        var bot = new GameObject("TestBot").AddComponent<StretcherHelperBot>();
        bot.transform.position = Arena + new Vector3(20f, 0f, 0f);
        bot.assistEnabled = false; // kendisi kaldırmasın: yalnız bekleme kuralı ölçülür
        yield return null;
        player.KnockDown(Vector3.up);
        foreach (var o in Wait(6f)) yield return o;
        Check(player.IsDown && health.SoloStandUps == 2, "bot varken kendi kendine kalkmaz");
        Object.Destroy(bot.gameObject);
        yield return null; yield return null;
        Check(!player.IsDown, "bot gidince kural işler");
    }
}
