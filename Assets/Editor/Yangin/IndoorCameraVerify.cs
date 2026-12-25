using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RescueHazards;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

// Oyun kamerası iç mekânda okunur mu: yangın apartmanında oda, koridor ve merdiven duruşları, dönüş ve yürüyüş.
// Her duruş eski davranışla (tightFraming kapalı) da ölçülür. Noktalar Blender koordinatıdır (YanginVerify ile aynı).
// Batchmode: bash unity-kos.sh <proje> IndoorCameraVerify.Run <log>
[InitializeOnLoad]
public static class IndoorCameraVerify
{
    private const string StageKey = "IndoorCameraVerify.Stage";
    private const string ShotPrefix = "C:/tmp/yangin_kamera_";
    private const float Dt = 1f / 60f;

    private static int fails, lastFrame;
    private static double started;
    private static IEnumerator<object> scenario;
    private static ThirdPersonPlayer player;
    private static OrbitCamera orbit;
    private static Camera view;
    private static CameraProximityFade fade;
    private static Animator animator;

    static IndoorCameraVerify()
    {
        if (SessionState.GetString(StageKey, "") == "play") EditorApplication.update += Tick;
    }

    [MenuItem("Rescue Team/Doğrula/İç Mekân Kamerası")]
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
        scenario = null;
        Time.captureDeltaTime = 0f;
        SessionState.EraseString(StageKey);
        OrbitCamera.IgnoreSavedMode = false;
        Debug.Log(fails == 0 ? "VERIFY OK: IndoorCameraVerify" : "VERIFY FAILED: IndoorCameraVerify (" + fails + ")");
        if (Application.isBatchMode) EditorApplication.Exit(fails == 0 ? 0 : 1);
        else EditorApplication.isPlaying = false;
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) fails++;
        Debug.Log((ok ? "[OK] " : "[FAIL] ") + what);
    }

    private static void Info(string what) { Debug.Log("[BİLGİ] " + what); }
    private static string F(float v) { return v.ToString("F2"); }

    // ---- Ölçüm ----

    private struct Sample
    {
        public float Distance;   // kamera - baş (m)
        public float Visibility; // saydamlık sonrası görünürlük (1 = opak)
        public float InFrame;    // gövde noktalarının kadrajda ve arada duvar olmadan görünen oranı
        public float Cover;      // karakterin ekranda kapladığı oran (baş küresi + gövde kapsülü)
        public bool CenterClear; // ekranın orta bölgesi karakterle kapanmıyor (ya da karakter oraya saydam)
        public bool InWall;      // kamera bir duvarın içinde

        public override string ToString()
        {
            return "uzaklık " + F(Distance) + " m, görünürlük " + F(Visibility) + ", kadrajda " + F(InFrame) + ", kapladığı " + F(Cover) + ", orta açık " + CenterClear + (InWall ? ", DUVARIN İÇİNDE" : "");
        }
    }

    private static readonly HumanBodyBones[] Bones =
    {
        HumanBodyBones.Head, HumanBodyBones.Chest, HumanBodyBones.Hips, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
        HumanBodyBones.LeftHand, HumanBodyBones.RightHand, HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg
    };

    private static Sample Measure()
    {
        var s = new Sample();
        Vector3 eye = view.transform.position;
        Vector3 head = animator.GetBoneTransform(HumanBodyBones.Head).position + Vector3.up * 0.15f;
        s.Distance = Vector3.Distance(eye, head);
        s.Visibility = fade != null ? fade.Visibility : 1f;
        int seen = 0, total = 0;
        foreach (var bone in Bones)
        {
            var t = animator.GetBoneTransform(bone);
            if (t == null) continue;
            total++;
            Vector3 p = bone == HumanBodyBones.Head ? head : t.position;
            Vector3 v = view.WorldToViewportPoint(p);
            if (v.z > 0f && v.x > 0f && v.x < 1f && v.y > 0f && v.y < 1f && !Blocked(eye, p)) seen++;
        }
        s.InFrame = seen / (float)total;

        // Kaskla baş ~0,3 m yarıçaplı küre, gövde ~0,25 m kapsül
        Vector3 hips = player.transform.position + Vector3.up * 0.25f, chest = player.transform.position + Vector3.up * 0.8f;
        int covered = 0, center = 0;
        const int nx = 32, ny = 18;
        for (int x = 0; x < nx; x++)
            for (int y = 0; y < ny; y++)
            {
                float u = (x + 0.5f) / nx, v = (y + 0.5f) / ny;
                var ray = view.ViewportPointToRay(new Vector3(u, v, 0f));
                bool hit = RaySegment(ray, head, head) < 0.3f || RaySegment(ray, hips, chest) < 0.25f;
                if (!hit) continue;
                covered++;
                if (Mathf.Abs(u - 0.5f) < 0.1f && Mathf.Abs(v - 0.5f) < 0.1f) center++;
            }
        s.Cover = covered / (float)(nx * ny);
        s.CenterClear = center == 0;
        s.InWall = Physics.OverlapSphere(eye, 0.05f, ~0, QueryTriggerInteraction.Ignore).Any(c => orbit.IsObstruction(c));
        return s;
    }

    // Işın ile doğru parçası arasındaki en kısa uzaklık (kameranın önünde)
    private static float RaySegment(Ray ray, Vector3 a, Vector3 b)
    {
        float best = float.MaxValue;
        for (int i = 0; i <= 6; i++)
        {
            Vector3 p = Vector3.Lerp(a, b, i / 6f);
            float along = Vector3.Dot(p - ray.origin, ray.direction);
            if (along <= 0f) continue;
            best = Mathf.Min(best, Vector3.Distance(p, ray.GetPoint(along)));
        }
        return best;
    }

    private static bool Blocked(Vector3 from, Vector3 to)
    {
        Vector3 d = to - from;
        foreach (var h in Physics.RaycastAll(from, d.normalized, d.magnitude, ~0, QueryTriggerInteraction.Ignore))
            if (orbit.IsObstruction(h.collider)) return true;
        return false;
    }

    // ---- Senaryo ----

    private struct Pose { public string Name, Shot; public Vector3 At, Dir; public float Pitch; }

    private static readonly Pose[] Poses =
    {
        new Pose { Name = "oda, kapıdan yeni girmiş, aleve bakar", Shot = "oda", At = new Vector3(3f, 4.15f, 6.4f), Dir = new Vector3(1f, -1.65f, 0f), Pitch = 14f },
        new Pose { Name = "oda, sırtı duvara dayalı", At = new Vector3(5f, 4.45f, 6.4f), Dir = new Vector3(-0.3f, -1f, 0f), Pitch = 14f },
        new Pose { Name = "oda köşesi", At = new Vector3(5.95f, 4.45f, 6.4f), Dir = new Vector3(-1f, -1f, 0f), Pitch = 14f },
        new Pose { Name = "oda ortası", At = new Vector3(4f, 2.6f, 3.2f), Dir = new Vector3(0f, 1f, 0f), Pitch = 14f },
        new Pose { Name = "koridorda karşı kapıya bakar", Shot = "koridor", At = new Vector3(3f, 6.3f, 6.4f), Dir = new Vector3(0f, 1f, 0f), Pitch = 14f },
        new Pose { Name = "koridorda sırtı duvarda", At = new Vector3(4.6f, 5.2f, 6.4f), Dir = new Vector3(0f, 1f, 0f), Pitch = 14f },
        new Pose { Name = "koridor boyunca", At = new Vector3(-0.5f, 6.1f, 6.4f), Dir = new Vector3(1f, 0f, 0f), Pitch = 14f },
        new Pose { Name = "merdiven sahanlığı, aşağı döner", Shot = "merdiven", At = new Vector3(-0.8f, 11f, 4.8f), Dir = new Vector3(0f, -1f, 0f), Pitch = 14f },
        new Pose { Name = "merdiven sahanlığı, yana bakar", At = new Vector3(1f, 10.9f, 4.8f), Dir = new Vector3(-1f, 0f, 0f), Pitch = 14f },
        new Pose { Name = "merdiven kolunda yukarı", At = new Vector3(0.85f, 8.7f, 4.05f), Dir = new Vector3(0f, 1f, 0f), Pitch = 10f },
    };

    private static IEnumerable<object> Wait(float seconds)
    {
        for (float t = 0f; t < seconds; t += Dt) yield return null;
    }

    private static IEnumerable<object> Stand(Vector3 at, Vector3 dir, float pitch)
    {
        var look = Quaternion.LookRotation(Bolum1Coordinates.ToUnity(dir));
        player.Teleport(Bolum1Coordinates.ToUnity(at) + Vector3.up * 0.03f, look);
        orbit.Yaw = look.eulerAngles.y;
        orbit.Pitch = pitch;
        foreach (var o in Wait(1.5f)) yield return o;
    }

    private static IEnumerator<object> Scenario()
    {
        player = GameObject.Find(YanginSceneBuilder.PlayerName).GetComponent<ThirdPersonPlayer>();
        orbit = Object.FindAnyObjectByType<OrbitCamera>();
        view = orbit.GetComponent<Camera>();
        animator = player.animator;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        player.GetComponent<PlayerInputReader>().enabled = false; // girdiyi test verir
        player.GetComponent<PlayerHazardSensor>().enabled = false; // uzun ölçümde duman oyuncuyu yere sermesin
        view.aspect = 16f / 9f;
        yield return null;
        fade = player.GetComponent<CameraProximityFade>();
        Check(orbit.tightFraming, "yangın sahnesinde dar yer kadrajı açık");
        Check(!new GameObject("DefaultCamera").AddComponent<OrbitCamera>().tightFraming, "yeni kamerada varsayılan kapalı (öbür sahneler eski davranışta)");
        Object.Destroy(GameObject.Find("DefaultCamera"));

        foreach (var pose in Poses)
        {
            orbit.tightFraming = false;
            foreach (var o in Stand(pose.At, pose.Dir, pose.Pitch)) yield return o;
            var before = Measure();
            orbit.tightFraming = true;
            foreach (var o in Stand(pose.At, pose.Dir, pose.Pitch)) yield return o;
            var after = Measure();
            Info(pose.Name + " ÖNCE: " + before);
            // Arkada yer varsa karakter ortada ve küçüktür; yoksa karakter yana çıkar, orta açılır. Sırt duvardayken (arkada < 0,35 m)
            // karakterin kadrajda kalması geometrik olarak mümkün değildir, yalnız görüşün açık olması beklenir.
            bool framed = orbit.TightBlend < 0.5f ? after.InFrame > 0.8f && after.Cover < 0.1f : after.CenterClear;
            bool seen = after.Cover >= 0.02f || orbit.TightBlend < 0.5f || orbit.CurrentDistance < 0.35f;
            Check(framed && seen && after.Visibility > 0.99f && after.Cover < 0.3f && !after.InWall,
                pose.Name + " SONRA: " + after + ", omuz " + F(orbit.ShoulderOffset) + " m, yukarı " + F(orbit.RaiseOffset) + " m, geri " + F(orbit.CurrentDistance) + " m");
            if (pose.Shot != null) foreach (var o in Capture(pose.Shot)) yield return o;
        }

        // Yerinde tam dönüş: kamera duvara girmez, sıçramaz, karakter kaybolmaz
        foreach (var (name, at) in new[] { ("oda", new Vector3(3f, 4.15f, 6.4f)), ("koridor", new Vector3(3f, 5.6f, 6.4f)), ("sahanlık", new Vector3(0.6f, 11f, 4.8f)) })
            foreach (bool tight in new[] { false, true })
            {
                orbit.tightFraming = tight;
                foreach (var o in Stand(at, new Vector3(0f, 1f, 0f), 14f)) yield return o;
                foreach (var o in Track(name + " içinde 360° dönüş (90°/sn)", 4f, tight, _ => orbit.Yaw += 90f * Dt)) yield return o;
            }

        // Koridordan odaya yürüyüş
        foreach (bool tight in new[] { false, true })
        {
            orbit.tightFraming = tight;
            foreach (var o in Stand(new Vector3(0f, 6.1f, 6.4f), new Vector3(1f, 0f, 0f), 14f)) yield return o;
            var route = new[] { new Vector3(3f, 6.1f, 6.4f), new Vector3(3f, 4f, 6.4f), new Vector3(2.4f, 1.2f, 6.4f) }.Select(Bolum1Coordinates.ToUnity).ToArray();
            int leg = 0;
            foreach (var o in Track("koridordan odaya yürüyüş", 6f, tight, _ =>
            {
                Vector3 to = route[Mathf.Min(leg, route.Length - 1)] - player.transform.position;
                to.y = 0f;
                if (to.magnitude < 0.12f) leg++;
                bool walking = leg < route.Length;
                // Oyuncunun faresi gibi: hedef yöne saniyede en çok 180° döner
                if (walking) orbit.Yaw = Mathf.MoveTowardsAngle(orbit.Yaw, Quaternion.LookRotation(to).eulerAngles.y, 180f * Dt);
                player.SetMoveInput(walking ? new Vector2(0f, 1f) : Vector2.zero);
            })) yield return o;
            player.SetMoveInput(Vector2.zero);
            Check(leg >= route.Length, "yürüyüş odada bitti");
        }
    }

    private static float stepBefore; // aynı turun eski kameradaki en büyük kayması
    private static IEnumerable<object> Track(string name, float seconds, bool tight, Action<float> act)
    {
        int frames = 0, wall = 0, lost = 0, veiled = 0, covered = 0, centered = 0;
        float maxStep = 0f, minDistance = float.MaxValue;
        Vector3 Local() { return view.transform.position - player.transform.position; }
        Vector3 last = Local();
        for (float t = 0f; t < seconds; t += Dt)
        {
            act(t);
            yield return null;
            var s = Measure();
            frames++;
            if (s.InWall) wall++;
            if (s.Cover < 0.01f && orbit.CurrentDistance > 0.35f) lost++;
            if (!s.CenterClear && s.Cover > 0.1f) centered++;
            if (s.Visibility < 0.7f) veiled++;
            if (s.Cover > 0.35f) covered++;
            minDistance = Mathf.Min(minDistance, s.Distance);
            maxStep = Mathf.Max(maxStep, Vector3.Distance(Local(), last));
            last = Local();
        }
        string result = name + (tight ? " SONRA" : " ÖNCE") + ": duvarda " + wall + ", kadraj dışı " + lost + ", saydam " + veiled + ", ekranı kaplıyor " + covered + ", ortayı kapatıyor " + centered
            + " / " + frames + " kare; en yakın " + F(minDistance) + " m, karede en büyük kayma " + F(maxStep) + " m";
        if (!tight) { Info(result); stepBefore = maxStep; yield break; }
        // Köşe kasası araya girince ani yaklaşma eski kamerada da var (duvarın içini göstermemek için); yeni kadraj artırmamalı
        Check(wall == 0 && lost <= frames * 0.05f && veiled <= frames * 0.1f && covered <= frames * 0.1f && centered <= frames * 0.15f && maxStep <= Mathf.Max(0.6f, stepBefore + 0.05f), result);
    }

    // Oyunun kendi kamerası. Batchmode'da GPU Resident Drawer ısınmadan görüntü bozuk çıkar (YanginVerify.Capture ile aynı kural).
    private static IEnumerable<object> Capture(string name)
    {
        var rt = new RenderTexture(1600, 900, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        view.targetTexture = rt;
        for (int i = 0; i < 12; i++) { view.Render(); yield return null; }
        view.Render();
        view.targetTexture = null;
        RenderTexture.active = rt;
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        Directory.CreateDirectory(Path.GetDirectoryName(ShotPrefix));
        File.WriteAllBytes(ShotPrefix + name + ".png", tex.EncodeToPNG());
        Object.Destroy(tex);
        rt.Release();
        Info("görüntü " + ShotPrefix + name + ".png");
    }
}
