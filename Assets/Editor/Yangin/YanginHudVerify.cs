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
using UnityEngine.UI;
using Object = UnityEngine.Object;

// Yangın bölümünün ekranı (PlayerHud): can, tüp doluluğu, ipucu, nişangâh, hasar kızarması, düşme sayacı, "Tüp boş" uyarısı ve
// yeniden doğunca kameranın yönü. Tüpü alma ve püskürtme sanal klavye ve fareyle, hasar gerçek alevle verilir.
// Batchmode: bash unity-kos.sh <proje> YanginHudVerify.Run <log>
[InitializeOnLoad]
public static class YanginHudVerify
{
    private const string StageKey = "YanginHudVerify.Stage";
    private const string ShotPrefix = "C:/tmp/yangin_hud_";
    private const float Dt = 1f / 60f;

    private static int fails, lastFrame;
    private static double started;
    private static IEnumerator<object> scenario;

    private static ThirdPersonPlayer player;
    private static PlayerHealth health;
    private static PlayerInteraction interaction;
    private static OrbitCamera orbit;
    private static Camera view;
    private static FireSimRunner fire;
    private static PlayerHud hud;
    private static Mouse mouse;
    private static Keyboard keyboard;

    static YanginHudVerify()
    {
        if (SessionState.GetString(StageKey, "") == "play") EditorApplication.update += Tick;
    }

    [MenuItem("Rescue Team/Doğrula/Yangın Arayüzü")]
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
        Debug.Log(fails == 0 ? "VERIFY OK: YanginHudVerify" : "VERIFY FAILED: YanginHudVerify (" + fails + ")");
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
        var huds = Object.FindObjectsByType<PlayerHud>(FindObjectsInactive.Include);
        hud = huds.FirstOrDefault();
        if (!Check(huds.Length == 1 && hud.player == player && hud.ScreenCanvas.renderMode == RenderMode.ScreenSpaceOverlay, "sahnede oyuncuya bağlı tek PlayerHud var")) yield break;
        Check(!new GameObject("DefaultCamera").AddComponent<OrbitCamera>().resetViewOnRespawn, "yeniden doğunca kamera dönüşü varsayılan kapalı (öbür sahneler eski davranışta)");
        Object.Destroy(GameObject.Find("DefaultCamera"));
        // Bu betik ekranı tek başına dener; görevin yazdığı satırlar YanginMissionVerify'dadır
        Object.FindAnyObjectByType<YanginMissionHud>().enabled = false;
        foreach (string key in new[] { "rescued", "inside", "time", "lost", "carried" }) hud.RemoveLine(key);
        hud.ShowNotice("", 0f);

        // Overlay kanvası dokuya çizilmez: görüntü için aynı kanvas oyun kamerasına bağlanır
        var target = new RenderTexture(1600, 900, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        view.targetTexture = target;
        hud.ScreenCanvas.renderMode = RenderMode.ScreenSpaceCamera;
        hud.ScreenCanvas.worldCamera = view;

        var settings = InputSystem.settings;
        var behavior = settings.editorInputBehaviorInPlayMode;
        var background = settings.backgroundBehavior;
        settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        mouse = InputSystem.AddDevice<Mouse>("YanginHudMouse");
        keyboard = InputSystem.AddDevice<Keyboard>("YanginHudKeyboard");
        try
        {
            foreach (var part in new Func<IEnumerable<object>>[] { Normal, Tool, EmptyTool, Damage, DownAndRespawn, MissionLines })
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

    private static Extinguisher tool;

    private static float FillWidth(Image fill) { return fill.rectTransform.anchorMax.x; }

    // Yazı görünür, boş değil ve bütünüyle ekranın içinde
    private static bool OnScreen(Text text)
    {
        if (!text.isActiveAndEnabled || string.IsNullOrEmpty(text.text)) return false;
        var corners = new Vector3[4];
        text.rectTransform.GetWorldCorners(corners);
        return corners.All(c => { Vector3 v = view.WorldToViewportPoint(c); return v.x >= -0.001f && v.x <= 1.001f && v.y >= -0.001f && v.y <= 1.001f; });
    }

    private static IEnumerable<object> Normal()
    {
        tool = GameObject.Find(YanginSceneBuilder.LevelName + "/" + YanginSceneBuilder.PropsName + "/" + YanginSceneBuilder.ExtinguisherPrefix + "2").GetComponent<Extinguisher>();
        player.Teleport(tool.transform.position + tool.transform.forward * 0.8f + Vector3.up * 0.02f, Quaternion.LookRotation(-tool.transform.forward));
        orbit.Yaw = player.transform.eulerAngles.y;
        orbit.Pitch = 14f;
        foreach (var o in Wait(1f)) yield return o;
        Check(OnScreen(hud.HealthLabel) && hud.HealthLabel.text == "Can 100" && FillWidth(hud.HealthFill) == 1f, "can göstergesi dolu: \"" + hud.HealthLabel.text + "\"");
        Check(OnScreen(hud.HintText) && hud.HintText.text == "E: Yangın söndürücüyü al", "ipucu ekranda: \"" + hud.HintText.text + "\"");
        Check(!hud.ToolPanel.activeInHierarchy && hud.Reticle.DotVisible && !hud.Reticle.CrosshairVisible, "elde alet yokken tüp göstergesi yok, ortada nokta var");
        Check(hud.DamageAmount == 0f && hud.DownLabel.text == "" && hud.NoticeText.text == "", "hasar kızarması, sayaç ve uyarı yok");
        foreach (var o in Capture("normal")) yield return o;
    }

    private static IEnumerable<object> Tool()
    {
        foreach (var o in TapE()) yield return o;
        foreach (var o in Wait(0.5f)) yield return o;
        Check(tool.Holder == player && hud.ToolPanel.activeInHierarchy && OnScreen(hud.ToolLabel) && hud.ToolLabel.text == "Tüp %100" && FillWidth(hud.ToolFill) == 1f, "tüp alınınca doluluğu göründü: \"" + hud.ToolLabel.text + "\"");
        Check(hud.Reticle.CrosshairVisible && !hud.Reticle.DotVisible, "elde alet varken artı nişangâh");
        // Koridor boyunca, alevden uzağa püskürtür
        orbit.Yaw = Quaternion.LookRotation(Bolum1Coordinates.ToUnity(Vector3.left)).eulerAngles.y;
        LeftButton(true);
        foreach (var o in Wait(3f)) yield return o;
        Check(tool.IsSpraying && tool.Fill01 < 0.9f && Mathf.Abs(FillWidth(hud.ToolFill) - tool.Fill01) < 0.01f, "püskürtürken gösterge tüple birlikte iniyor: tüp " + F(tool.Fill01) + ", çubuk " + F(FillWidth(hud.ToolFill)));
        foreach (var o in Capture("tup_elde")) yield return o;
    }

    private static IEnumerable<object> EmptyTool()
    {
        float start = Time.time;
        while (!tool.IsEmpty && Time.time - start < 40f) yield return null;
        LeftButton(false);
        foreach (var o in Wait(2f)) yield return o;
        Check(tool.IsEmpty && hud.ToolLabel.text == PlayerHud.EmptyToolText && FillWidth(hud.ToolFill) == 0f && hud.NoticeText.text == "", "tüp bitti: gösterge \"" + hud.ToolLabel.text + "\", tetik bırakılınca uyarı kalktı");
        LeftButton(true);
        foreach (var o in Wait(0.2f)) yield return o;
        Check(OnScreen(hud.NoticeText) && hud.NoticeText.text == PlayerHud.EmptyToolText, "boş tüple sol tık: \"" + hud.NoticeText.text + "\"");
        foreach (var o in Capture("tup_bos")) yield return o;
        LeftButton(false);
        foreach (var o in Wait(0.2f)) yield return o;
    }

    private static IEnumerable<object> Damage()
    {
        int node = Enumerable.Range(0, fire.Sim.Count).OrderByDescending(i => fire.Sim.Burn(i)).First();
        Vector3 flame = fire.Targets[node].Center;
        flame.y = fire.Root.TransformPoint(fire.Sim.Graph.Nodes[node].Position).y + 0.05f;
        player.Teleport(flame, player.transform.rotation);
        float before = health.Current, start = Time.time;
        while (health.Current > 55f && !player.IsDown && Time.time - start < 20f) yield return null;
        yield return null;
        Check(health.Current < before && !player.IsDown && Mathf.Abs(FillWidth(hud.HealthFill) - health.Fraction) < 0.02f, "alevde can " + F(before) + " -> " + F(health.Current) + ", çubuk " + F(FillWidth(hud.HealthFill)) + ", yazı \"" + hud.HealthLabel.text + "\"");
        Check(hud.DamageAmount > 0.3f && hud.DamageEdge.enabled && hud.DamageEdge.color.a > 0.2f, "hasar alırken ekran kenarı kızardı (" + F(hud.DamageAmount) + ")");
        foreach (var o in Capture("hasar", 3)) yield return o;
    }

    private static IEnumerable<object> DownAndRespawn()
    {
        float start = Time.time;
        while (!player.IsDown && Time.time - start < 20f) yield return null;
        foreach (var o in Wait(1.5f)) yield return o;
        string first = hud.DownLabel.text;
        Check(player.IsDown && OnScreen(hud.DownLabel) && first == PlayerHud.DownPrefix + Mathf.CeilToInt(health.RespawnRemaining) + " sn", "düşünce sayaç: \"" + first + "\" (kalan " + F(health.RespawnRemaining) + ")");
        Check(!hud.ToolPanel.activeInHierarchy && !hud.Reticle.CrosshairVisible && !hud.Reticle.DotVisible && hud.HintText.text == "", "yerdeyken tüp göstergesi, nişangâh ve ipucu gizli");
        foreach (var o in Capture("dustu")) yield return o;
        foreach (var o in Wait(3f)) yield return o;
        Check(hud.DownLabel.text != first, "sayaç iniyor: \"" + first + "\" -> \"" + hud.DownLabel.text + "\"");

        var spawn = health.respawnPoint;
        orbit.Yaw = spawn.eulerAngles.y + 170f; // düşerken ters yöne bakıyordu
        orbit.Pitch = 45f;
        while (player.IsDown && Time.time - start < 60f) yield return null;
        yield return null; yield return null;
        Vector3 look = view.transform.forward;
        look.y = 0f;
        Vector3 door = view.WorldToViewportPoint(Bolum1Coordinates.ToUnity(new Vector3(0f, 0f, 2f)));
        Vector3 body = view.WorldToViewportPoint(player.transform.position + Vector3.up * 0.8f);
        Check(!player.IsDown && Vector3.Angle(look, spawn.forward) < 5f, "yeniden doğunca kamera doğma yönüne döndü (sapma " + F(Vector3.Angle(look, spawn.forward)) + "°)");
        Check(InFrame(door) && InFrame(body) && door.z > body.z, "bina girişi ve oyuncunun sırtı kadrajda (giriş " + door.ToString("F2") + ", oyuncu " + body.ToString("F2") + ")");
        Check(hud.DownLabel.text == "" && hud.HealthLabel.text == "Can 100", "sayaç kalktı, can dolu");
        foreach (var o in Wait(1f)) yield return o;
        Check(hud.DamageAmount == 0f, "kızarma söndü");
        foreach (var o in Capture("kalkti")) yield return o;
    }

    private static bool InFrame(Vector3 v) { return v.z > 0f && v.x > 0f && v.x < 1f && v.y > 0f && v.y < 1f; }

    // Görev sisteminin kullanacağı satırlar ve oyuncu değişimi
    private static IEnumerable<object> MissionLines()
    {
        hud.SetLine("a", "Süre: 3:20");
        hud.SetLine("b", "Kurtarılan: 1/4");
        hud.SetLine("a", "Süre: 3:19");
        yield return null;
        var texts = hud.ScreenCanvas.GetComponentsInChildren<Text>().Where(t => t.name.StartsWith("Line_", StringComparison.Ordinal)).ToArray();
        Check(texts.Length == 2 && texts.All(OnScreen) && texts[0].text == "Süre: 3:19" && texts[1].rectTransform.anchoredPosition.y < texts[0].rectTransform.anchoredPosition.y, "görev satırları sağ üstte alt alta, aynı anahtar metni günceller");
        hud.RemoveLine("a");
        hud.RemoveLine("b");
        hud.Bind(null);
        yield return null;
        bool empty = hud.HealthLabel.text == "Can -" && !hud.ToolPanel.activeInHierarchy;
        hud.Bind(player);
        yield return null;
        Check(empty && hud.HealthLabel.text == "Can 100" && !hud.ScreenCanvas.GetComponentsInChildren<Text>().Any(t => t.name.StartsWith("Line_", StringComparison.Ordinal)), "oyuncu ayrılınca ekran boşaldı, bağlanınca geri geldi; satırlar silindi");
    }

    // Batchmode'da GPU Resident Drawer ısınmadan görüntü bozuk çıkar (YanginVerify.Capture ile aynı kural).
    private static IEnumerable<object> Capture(string name, int warmup = 12)
    {
        hud.ScreenCanvas.planeDistance = view.nearClipPlane + 0.02f; // arayüz sahnenin önünde kalsın
        for (int i = 0; i < warmup; i++) { view.Render(); yield return null; }
        hud.ScreenCanvas.planeDistance = view.nearClipPlane + 0.02f;
        Canvas.ForceUpdateCanvases();
        view.Render();
        var rt = view.targetTexture;
        RenderTexture.active = rt;
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        Directory.CreateDirectory(Path.GetDirectoryName(ShotPrefix));
        File.WriteAllBytes(ShotPrefix + name + ".png", tex.EncodeToPNG());
        Object.Destroy(tex);
        Info("görüntü " + ShotPrefix + name + ".png");
    }
}
