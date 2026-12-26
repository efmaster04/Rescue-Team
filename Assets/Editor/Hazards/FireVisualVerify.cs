using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RescueHazards;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

// Yangın görseli oynanışı bozmuyor mu: gerçek sahnede, oyunun kendi kamerasıyla ölçülür.
//  - Büyümüş yangında oyuncunun ekranda görünen payı (saydamlık kapalıyken aynı kare de ölçülür: test boşuna geçmesin)
//  - Cephe alevi yalnız yanan odanın penceresinde, oda sönünce biter
//  - Köpük hedefe varır, birinci şahısta görüşü kapatmaz
// Noktalar Blender koordinatıdır ve oynanış denetimindeki (YanginPlaytest) karelerle aynı yerlerdir.
// Batchmode: bash unity-kos.sh <proje> FireVisualVerify.Run <log>
[InitializeOnLoad]
public static class FireVisualVerify
{
    private const string StageKey = "FireVisualVerify.Stage", ShotPrefix = "C:/tmp/yangin_gorsel_";
    private const float Dt = 1f / 60f;
    private const float MinVisible = 0.7f;   // oyuncunun görünen payı: her durumun ortalaması
    private const float MinWorst = 0.5f;     // tek karede en düşük pay
    private const float MaxFoamCover = 0.3f; // birinci şahısta köpüğün kapattığı ekran payı

    private static int fails, lastFrame;
    private static double started;
    private static IEnumerator<object> scenario;
    private static ThirdPersonPlayer player;
    private static PlayerHealth health;
    private static PlayerCombat combat;
    private static OrbitCamera orbit;
    private static Camera view;
    private static FireSimRunner fire;
    private static RenderTexture rt;

    static FireVisualVerify()
    {
        if (SessionState.GetString(StageKey, "") == "play") EditorApplication.update += Tick;
    }

    [MenuItem("Rescue Team/Doğrula/Yangın Görseli")]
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
            if (health != null && !player.IsDown) health.SetHealthForTest(100f); // ölçüm sürerken düşmesin
            if (!done && EditorApplication.timeSinceStartup - started > 500) throw new Exception("zaman aşımı");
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
        Time.timeScale = 1f;
        SessionState.EraseString(StageKey);
        OrbitCamera.IgnoreSavedMode = false;
        Debug.Log(fails == 0 ? "VERIFY OK: FireVisualVerify" : "VERIFY FAILED: FireVisualVerify (" + fails + ")");
        if (Application.isBatchMode) EditorApplication.Exit(fails == 0 ? 0 : 1);
        else EditorApplication.isPlaying = false;
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) fails++;
        Debug.Log((ok ? "[OK] " : "[FAIL] ") + what);
    }

    private static void Info(string what) { Debug.Log("[BİLGİ] " + what); }
    private static string Pct(float v) { return "%" + (100f * v).ToString("F0"); }
    private static Vector3 At(float x, float y, float z) { return Bolum1Coordinates.ToUnity(new Vector3(x, y, z)); }

    private static IEnumerable<object> Wait(float seconds)
    {
        float end = Time.time + seconds - 1e-4f;
        while (Time.time < end) yield return null;
    }

    private static IEnumerable<object> Face(Vector3 point, float seconds)
    {
        for (float end = Time.time + seconds; Time.time < end;)
        {
            Aim(point);
            yield return null;
        }
    }

    private static void Aim(Vector3 point)
    {
        Vector3 e = Quaternion.LookRotation(point - view.transform.position).eulerAngles;
        orbit.Yaw = e.y;
        orbit.Pitch = Mathf.Clamp(Mathf.DeltaAngle(0f, e.x), orbit.CurrentMinPitch, orbit.CurrentMaxPitch);
    }

    // direction: Blender yönü
    private static IEnumerable<object> Stand(Vector3 position, Vector2 direction, float pitch, float seconds)
    {
        Quaternion facing = Quaternion.LookRotation(Bolum1Coordinates.ToUnity(new Vector3(direction.x, direction.y, 0f)));
        player.Teleport(position + Vector3.up * 0.02f, facing);
        for (float end = Time.time + seconds; Time.time < end;)
        {
            orbit.Yaw = facing.eulerAngles.y;
            orbit.Pitch = pitch;
            yield return null;
        }
    }

    // Yangın baştan başlar ve oyuncu yokmuş gibi ileri sarılır
    private static IEnumerable<object> Restart(float seconds)
    {
        fire.Initialize();
        yield return null; yield return null; // kapılar durumlarını yeni simülasyona yazar
        while (fire.Sim.Time < seconds) fire.Sim.Step();
        foreach (var o in Wait(6f)) yield return o; // duman katmanı dolsun
        Info("yangın " + fire.Sim.Time.ToString("F0") + ". saniyede, yanan: " + Burning());
    }

    private static string Burning()
    {
        return string.Join(",", Enumerable.Range(0, fire.Sim.Count).Where(i => fire.Sim.State(i) == FireState.Burning).Select(i => fire.Sim.Graph.Nodes[i].Id.Substring(9)));
    }

    // ---- Görüntü ve ölçüm ----

    private static Color32[] Grab(string file = null)
    {
        var old = view.targetTexture;
        view.targetTexture = rt;
        view.Render();
        view.targetTexture = old;
        RenderTexture.active = rt;
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        var pixels = tex.GetPixels32();
        if (file != null)
        {
            File.WriteAllBytes(ShotPrefix + file + ".png", tex.EncodeToPNG());
            Info("görüntü " + ShotPrefix + file + ".png");
        }
        Object.Destroy(tex);
        return pixels;
    }

    // Batchmode'da GPU Resident Drawer ısınmadan görüntü bozuk çıkar (YanginPlayVerify.Capture ile aynı kural)
    private static IEnumerable<object> Warm(int frames)
    {
        for (int i = 0; i < frames; i++) { Grab(); yield return null; }
    }

    private static bool Differs(Color32 a, Color32 b)
    {
        return Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) > 24;
    }

    private static ParticleSystemRenderer[] Particles()
    {
        return Object.FindObjectsByType<ParticleSystemRenderer>(FindObjectsInactive.Exclude).Where(r => r.enabled && FireVisualAssets.IsCurrent(r.sharedMaterial)).ToArray();
    }

    // Parçacıklar varken ve yokken aynı kare: payda oyuncunun bütün pikselleri, pay parçacıklar varken de görünenler
    private static float VisibleShare()
    {
        var particles = Particles();
        var body = player.GetComponentsInChildren<Renderer>().Where(r => r.enabled && !r.forceRenderingOff).ToArray();
        var full = Grab();
        Body(false);
        var fullWithout = Grab();
        foreach (var r in particles) r.enabled = false;
        var clearWithout = Grab();
        Body(true);
        var clear = Grab();
        foreach (var r in particles) r.enabled = true;
        int all = 0, seen = 0;
        for (int i = 0; i < clear.Length; i++)
        {
            if (!Differs(clear[i], clearWithout[i])) continue;
            all++;
            if (Differs(full[i], fullWithout[i])) seen++;
        }
        return all > 2000 ? (float)seen / all : -1f; // -1: oyuncu kadrajda değil, ölçüm geçersiz
        void Body(bool on) { foreach (var r in body) r.forceRenderingOff = !on; }
    }

    // Parçacıkların kapattığı ekran payı
    private static float Cover(params string[] names)
    {
        var particles = Particles().Where(r => names.Length == 0 || names.Contains(r.name)).ToArray();
        var with = Grab();
        foreach (var r in particles) r.enabled = false;
        var without = Grab();
        foreach (var r in particles) r.enabled = true;
        int n = 0;
        for (int i = 0; i < with.Length; i++) if (Differs(with[i], without[i])) n++;
        return (float)n / with.Length;
    }

    // Saydamlığı kapatır ya da geri açar (eski görünüm)
    private static void SetFade(bool on)
    {
        foreach (var m in Particles().Select(r => r.sharedMaterial).Distinct())
        {
            if (on)
            {
                var source = m.name == "M_Fire_Flame" ? FireVisualAssets.CreateFlameMaterial() : m.name == "M_Fire_Foam" ? FireVisualAssets.CreateFoamMaterial() : FireVisualAssets.CreateSmokeMaterial();
                m.CopyPropertiesFromMaterial(source);
                Object.Destroy(source);
                continue;
            }
            m.SetFloat("_FadeNear", -1f);
            m.SetFloat("_FadeFar", 0f);
            m.SetFloat("_FocusFloor", 1f);
        }
    }

    private static IEnumerable<object> MeasurePlayer(string what, string shot)
    {
        foreach (var o in Warm(3)) yield return o;
        var shares = new List<float>();
        var old = new List<float>();
        float cover = 0f;
        const int samples = 6;
        for (int s = 0; s < samples; s++)
        {
            foreach (var o in Wait(0.8f)) yield return o;
            Time.timeScale = 0f;
            yield return null;
            if (s == 0) Grab(shot);
            shares.Add(VisibleShare());
            cover += Cover() / samples;
            SetFade(false);
            old.Add(VisibleShare());
            SetFade(true);
            Time.timeScale = 1f;
        }
        Check(shares.Average() >= MinVisible && shares.Min() >= MinWorst, what + ": oyuncunun görünen payı ortalama " + Pct(shares.Average()) + ", en düşük " + Pct(shares.Min())
            + " (saydamlık kapalıyken " + Pct(old.Average()) + ", en düşük " + Pct(old.Min()) + ")");
        Check(cover > 0.15f, what + ": yangın hâlâ okunuyor, alev ve duman ekranın " + Pct(cover) + "'ini kaplıyor");
    }

    // ---- Cephe ----

    private static Dictionary<string, FireNodeView> facades;

    private static bool Flaming(FireNodeView v)
    {
        var flames = v.transform.Find("Flames");
        return flames != null && flames.GetComponent<ParticleSystem>().particleCount > 0;
    }

    // Her açıklıkta: alev var ⇔ arkasındaki oda yanıyor
    private static bool FacadesMatch(out int lit)
    {
        lit = 0;
        bool ok = true;
        foreach (var f in fire.Sim.Graph.FacadeFlames)
        {
            bool flaming = Flaming(facades[f.Id]), burning = fire.Sim.State(f.Node) == FireState.Burning;
            if (flaming) lit++;
            if (flaming == burning) continue;
            ok = false;
            Info("uyuşmuyor: " + f.Id + " alev " + flaming + ", oda " + fire.Sim.Graph.Nodes[f.Node].Id + " yanıyor " + burning);
        }
        return ok;
    }

    private static int FirePixels(Color32[] pixels) { return pixels.Count(c => c.r > 225 && c.g > 90 && c.g < 235 && c.b < 110); }

    private static void FindFacades()
    {
        facades = Object.FindObjectsByType<FireNodeView>(FindObjectsInactive.Exclude).Where(v => v.NodeId.StartsWith("Facade_")).ToDictionary(v => v.NodeId);
    }

    private static IEnumerable<object> Street()
    {
        FindFacades();
        var graph = fire.Sim.Graph;
        Check(facades.Count == graph.FacadeFlames.Count && facades.Count > 10, facades.Count + " pencere ve balkon kapısı bir odaya bağlı");
        foreach (var f in graph.FacadeFlames)
            Info(f.Id + " -> " + graph.Nodes[f.Node].Id + " kat " + graph.Nodes[f.Node].Floor + " " + graph.Nodes[f.Node].Room);

        foreach (var o in Stand(At(1f, -7.2f, -0.12f), new Vector2(0f, 1f), 0f, 0.3f)) yield return o;
        foreach (var o in Face(At(0f, 0f, 9f), 12f)) yield return o;
        bool match = FacadesMatch(out int lit);
        Check(match && lit == 2 && Burning() == "16", "yalnız başlangıç odası yanarken 2 açıklıkta alev var (yanan " + Burning() + ", alevli açıklık " + lit + ")");
        foreach (var o in Warm(14)) yield return o;
        int burning = FirePixels(Grab("sokak_yanarken"));

        // Aynı kare, yangın söndürülünce
        foreach (var o in Extinguish()) yield return o;
        foreach (var o in Face(At(0f, 0f, 9f), 6f)) yield return o;
        int calm = FirePixels(Grab("sokak_sonunce"));
        Check(burning - calm > 150, "sokaktan alev görünüyor, sönünce kayboluyor (alev rengi piksel " + burning + " -> " + calm + ")");
    }

    // Hepsini söndürür; alev ve ışığın ekrandan ne kadar sonra çekildiğini ölçer
    private static IEnumerable<object> Extinguish()
    {
        for (int i = 0; i < fire.Sim.Count; i++) if (fire.Sim.State(i) == FireState.Burning) fire.Sim.Suppress(i, 50f);
        var all = Object.FindObjectsByType<FireNodeView>(FindObjectsInactive.Exclude);
        float start = Time.time;
        while (Time.time - start < 5f && (Burning() != "" || all.Any(v => Flaming(v) || v.LightOn))) yield return null;
        Check(Burning() == "" && Time.time - start < 0.9f, "sönen odada ve cephede son alev ve ışık " + (Time.time - start).ToString("F2") + " sn sonra bitti");
        Check(FacadesMatch(out int lit) && lit == 0, "yanan oda yokken cephede alev yok");
    }

    // ---- Köpük ----

    private static IEnumerable<object> Spray(Extinguisher tool, Vector3 target, float seconds)
    {
        for (float end = Time.time + seconds; Time.time < end;)
        {
            Aim(target);
            Vector3 origin = tool.NozzlePosition;
            combat.UseTool(true, origin, target - origin, Time.deltaTime);
            yield return null;
        }
    }

    private static IEnumerable<object> Foam()
    {
        var tool = Object.FindObjectsByType<Extinguisher>(FindObjectsInactive.Exclude).First(e => e.name == YanginSceneBuilder.ExtinguisherPrefix + "2");
        player.Teleport(tool.transform.position + tool.transform.forward * 0.75f, Quaternion.LookRotation(-tool.transform.forward));
        foreach (var o in Wait(0.3f)) yield return o;
        ((IWorldInteractable)tool).Use(player);
        Check(player.HeldTool == (IHeldTool)tool, "tüp elde");

        // Merdiven kolundan merdiven başındaki aleve (oynanış karesi 20)
        int node = fire.Sim.Graph.IndexOf("FireNode_21");
        Vector3 target = fire.Targets[node].Center;
        foreach (var o in Stand(At(-0.85f, 9.31f, 5.37f), new Vector2(0f, -1f), 0f, 0.4f)) yield return o;
        foreach (var o in Face(target, 0.6f)) yield return o;
        foreach (var o in Spray(tool, target, 0.9f)) yield return o;
        float distance = Vector3.Distance(tool.NozzlePosition, target), reach = 0f;
        var foam = tool.transform.Find("Foam").GetComponent<ParticleSystem>();
        var buffer = new ParticleSystem.Particle[128];
        int n = foam.GetParticles(buffer);
        for (int i = 0; i < n; i++) reach = Mathf.Max(reach, Vector3.Distance(tool.NozzlePosition, buffer[i].position));
        bool splash = tool.transform.Find("Splash").GetComponent<ParticleSystem>().particleCount > 5;
        foreach (var o in SprayWarm(tool, target)) yield return o;
        Grab("kopuk");
        Check(tool.IsSpraying && tool.HasHit && splash && reach > distance - 0.5f, "köpük aleve varıyor: hedef " + distance.ToString("F2") + " m, en uzak top " + reach.ToString("F2") + " m, alevde kabaran öbek " + splash);
        combat.UseTool(false, Vector3.zero, Vector3.forward, 0f);

        // Birinci şahıs: aynı koridorda ve odada yere sıkarken (oynanış karesi 47)
        orbit.SetMode(OrbitCamera.ViewMode.FirstPerson, true);
        tool.Refill();
        foreach (var o in Stand(At(3.95f, 4.3f, 6.4f), new Vector2(0f, -1f), 20f, 0.6f)) yield return o;
        target = fire.Targets[fire.Sim.Graph.IndexOf("FireNode_16")].Center;
        foreach (var o in Face(target, 0.5f)) yield return o;
        foreach (var o in Spray(tool, target, 0.8f)) yield return o;
        foreach (var o in SprayWarm(tool, target)) yield return o;
        Grab("birinci_sahis_kopuk");
        float cover = Cover("Foam", "Splash");
        Check(cover > 0.01f && cover < MaxFoamCover, "birinci şahısta köpük ekranın " + Pct(cover) + "'ini kaplıyor (en çok " + Pct(MaxFoamCover) + ")");
        combat.UseTool(false, Vector3.zero, Vector3.forward, 0f);
        orbit.SetMode(OrbitCamera.ViewMode.ThirdPerson, true);

        // Boş tüp denemesi dışarıdan okunuyor
        for (int i = 0; i < 400 && !tool.IsEmpty; i++) tool.Use(true, tool.NozzlePosition, Vector3.up, 0.05f);
        tool.Use(false, tool.NozzlePosition, Vector3.up, 0f);
        int before = tool.EmptyAttempts;
        for (int press = 0; press < 2; press++)
        {
            for (int i = 0; i < 5; i++) tool.Use(true, tool.NozzlePosition, Vector3.up, 0.02f);
            if (press == 0) tool.Use(false, tool.NozzlePosition, Vector3.up, 0f);
        }
        Check(tool.EmptyAttempt && tool.EmptyAttempts - before == 2, "boş tüple iki basış iki deneme sayıldı, tuş basılıyken EmptyAttempt açık");
        tool.Use(false, tool.NozzlePosition, Vector3.up, 0f);
        Check(!tool.EmptyAttempt, "tuş bırakılınca EmptyAttempt kapandı");
    }

    private static IEnumerable<object> SprayWarm(Extinguisher tool, Vector3 target)
    {
        for (int i = 0; i < 4; i++)
        {
            foreach (var o in Spray(tool, target, Dt)) yield return o;
            Grab();
        }
    }

    // ---- Senaryo ----

    private static IEnumerator<object> Scenario()
    {
        player = GameObject.Find(YanginSceneBuilder.PlayerName).GetComponent<ThirdPersonPlayer>();
        health = player.GetComponent<PlayerHealth>();
        combat = player.GetComponent<PlayerCombat>();
        orbit = Object.FindAnyObjectByType<OrbitCamera>();
        view = orbit.GetComponent<Camera>();
        fire = Object.FindAnyObjectByType<FireSimRunner>();
        player.animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        player.GetComponent<PlayerInputReader>().enabled = false; // eğilme ve püskürtme buradan verilir
        Directory.CreateDirectory("C:/tmp");
        rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);

        foreach (var o in Street()) yield return o;

        foreach (var o in Restart(95f)) yield return o;
        FindFacades();
        bool match = FacadesMatch(out int lit);
        Check(match && lit > 2, "yangın yayılınca cephe de izliyor (yanan " + Burning() + ", alevli açıklık " + lit + ")");
        // Ölçüm boyunca yangın olduğu yerde kalsın
        foreach (var o in Stand(At(-0.08f, 6.13f, 6.4f), new Vector2(0f, -1f), 14f, 1f)) yield return o;
        foreach (var o in MeasurePlayer("merdiven başı, ayakta", "merdiven_basi")) yield return o;
        foreach (var o in Stand(At(-2.9f, 6.09f, 6.4f), new Vector2(-1f, 0f), 14f, 1f)) yield return o;
        foreach (var o in MeasurePlayer("koridor, ayakta", "duman_ayakta")) yield return o;
        player.SetCrouchInput(true);
        foreach (var o in Wait(0.8f)) yield return o;
        foreach (var o in MeasurePlayer("koridor, eğik", "duman_egik")) yield return o;
        orbit.SetMode(OrbitCamera.ViewMode.FirstPerson, true);
        foreach (var o in Wait(0.6f)) yield return o;
        foreach (var o in Warm(4)) yield return o;
        Grab("birinci_sahis");
        float cover = Cover();
        Check(cover < 0.85f, "birinci şahısta alev ve duman ekranın " + Pct(cover) + "'ini kaplıyor (ekran tek renge boyanmıyor)");
        orbit.SetMode(OrbitCamera.ViewMode.ThirdPerson, true);
        player.SetCrouchInput(false);
        foreach (var o in Wait(0.5f)) yield return o;

        foreach (var o in Foam()) yield return o;
        Check(!player.IsDown, "oyuncu ölçüm boyunca ayakta kaldı");
    }
}
