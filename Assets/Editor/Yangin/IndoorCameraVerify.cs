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
    private const string ShotPrefix = "C:/tmp/yangin_kamera3_";
    private const float Dt = 1f / 60f;
    // Merdivende kaskın ekran alanı üst sınırı: duruşta ve yürürken; yürürken karakterin gizlenebileceği kare payı
    private const float StairHeadArea = 0.06f, StairWalkHeadArea = 0.07f, StairWalkHidden = 0.08f;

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
        public float HeadArea;   // yalnız kasklı başın ekranda kapladığı oran
        public float HeadIn;     // baş (kask) küresinin kadrajdaki oranı
        public int Shoulders;    // kadrajda ve duvarsız görünen omuz sayısı
        public float ToolIn;     // eldeki tüpün kadrajdaki oranı (-1 = elde yok)

        // Karakter ya başıyla görünür ya da hiç çizilmez; yarım kask lekesi olmaz
        public bool Clean { get { return HeadIn > 0.8f || Visibility < 0.05f || Cover < 0.005f; } }

        public override string ToString()
        {
            return "uzaklık " + F(Distance) + " m, görünürlük " + F(Visibility) + ", kadrajda " + F(InFrame) + ", kapladığı " + F(Cover) + ", orta açık " + CenterClear + ", kask alanı %" + (HeadArea * 100f).ToString("F1") + ", baş " + F(HeadIn) + ", omuz " + Shoulders + (ToolIn >= 0f ? ", tüp " + F(ToolIn) : "") + (InWall ? ", DUVARIN İÇİNDE" : "");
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

        int headIn = 0, headTotal = 0;
        for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
        {
            if (x == 0 && y == 0 && z == 0) continue;
            headTotal++;
            if (OnScreen(head + new Vector3(x, y, z).normalized * 0.28f)) headIn++;
        }
        s.HeadIn = headIn / (float)headTotal;
        foreach (var bone in new[] { HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm })
        {
            Vector3 p = animator.GetBoneTransform(bone).position;
            if (OnScreen(p) && !Blocked(eye, p)) s.Shoulders++;
        }
        s.ToolIn = -1f;
        if (player.HeldProp is Component tool)
        {
            var bounds = tool.GetComponentsInChildren<MeshRenderer>().Select(r => r.bounds).Aggregate((a, b) => { a.Encapsulate(b); return a; });
            int toolIn = 0;
            for (int i = 0; i < 27; i++)
                if (OnScreen(bounds.center + Vector3.Scale(bounds.extents * 0.8f, new Vector3(i % 3 - 1, i / 3 % 3 - 1, i / 9 - 1)))) toolIn++;
            s.ToolIn = toolIn / 27f;
        }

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
        int headHits = 0;
        const int hx = 96, hy = 54;
        for (int x = 0; x < hx; x++)
            for (int y = 0; y < hy; y++)
                if (RaySegment(view.ViewportPointToRay(new Vector3((x + 0.5f) / hx, (y + 0.5f) / hy, 0f)), head, head) < 0.3f) headHits++;
        s.HeadArea = headHits / (float)(hx * hy);
        s.CenterClear = center == 0;
        s.InWall = Physics.OverlapSphere(eye, 0.05f, ~0, QueryTriggerInteraction.Ignore).Any(c => orbit.IsObstruction(c));
        return s;
    }

    private static bool OnScreen(Vector3 p)
    {
        Vector3 v = view.WorldToViewportPoint(p);
        return v.z > 0f && v.x > 0f && v.x < 1f && v.y > 0f && v.y < 1f;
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

    // Shoulder: klasik omuz üstü kadraj zorunlu (bütün baş + iki omuz). Closed: daire kapıları kapalı. Tool: tüp elde.
    private struct Pose { public string Name, Shot; public Vector3 At, Dir; public float Pitch; public bool Shoulder, Closed, Tool, Stairs; }

    private static readonly Pose[] Poses =
    {
        new Pose { Name = "oda, kapıdan yeni girmiş, aleve bakar", Shot = "oda", Shoulder = true, At = new Vector3(3f, 4.15f, 6.4f), Dir = new Vector3(1f, -1.65f, 0f), Pitch = 14f },
        new Pose { Name = "oda, sırtı duvara dayalı", Shot = "duvar_dibi", At = new Vector3(5f, 4.45f, 6.4f), Dir = new Vector3(-0.3f, -1f, 0f), Pitch = 14f },
        new Pose { Name = "oda köşesi", At = new Vector3(5.95f, 4.45f, 6.4f), Dir = new Vector3(-1f, -1f, 0f), Pitch = 14f },
        new Pose { Name = "oda ortası", At = new Vector3(4f, 2.6f, 3.2f), Dir = new Vector3(0f, 1f, 0f), Pitch = 14f },
        new Pose { Name = "koridorda karşı kapıya bakar", At = new Vector3(3f, 6.3f, 6.4f), Dir = new Vector3(0f, 1f, 0f), Pitch = 14f },
        new Pose { Name = "koridorda sırtı duvarda", At = new Vector3(4.6f, 5.2f, 6.4f), Dir = new Vector3(0f, 1f, 0f), Pitch = 14f },
        new Pose { Name = "koridor boyunca", At = new Vector3(-0.5f, 6.1f, 6.4f), Dir = new Vector3(1f, 0f, 0f), Pitch = 14f },
        new Pose { Name = "merdiven sahanlığı, aşağı döner", Shot = "merdiven_sahanlik", Shoulder = true, Stairs = true, At = new Vector3(-0.8f, 11f, 4.8f), Dir = new Vector3(0f, -1f, 0f), Pitch = 14f },
        new Pose { Name = "merdiven sahanlığı, yana bakar", Shoulder = true, Stairs = true, At = new Vector3(1f, 10.9f, 4.8f), Dir = new Vector3(-1f, 0f, 0f), Pitch = 14f },
        new Pose { Name = "koridorda kapılar kapalı, karşı kapıya bakar", Shot = "koridor_dar", Closed = true, Shoulder = true, At = new Vector3(3f, 6.1f, 6.4f), Dir = new Vector3(0f, 1f, 0f), Pitch = 14f },
        new Pose { Name = "oda girişi, tüp elde", Shot = "tup_elde", Tool = true, Shoulder = true, At = new Vector3(3f, 4.15f, 6.4f), Dir = new Vector3(1f, -1.65f, 0f), Pitch = 14f },
        new Pose { Name = "merdiven sahanlığı, tüp elde", Stairs = true, Tool = true, Shoulder = true, At = new Vector3(-0.8f, 11f, 4.8f), Dir = new Vector3(0f, -1f, 0f), Pitch = 14f },
        new Pose { Name = "alt kolda çıkış", Stairs = true, At = new Vector3(0.85f, 8.7f, 4.05f), Dir = new Vector3(0f, 1f, 0f), Pitch = 10f },
        new Pose { Name = "alt kolda iniş", Shot = "merdiven_inis", Stairs = true, At = new Vector3(0.85f, 8.7f, 4.05f), Dir = new Vector3(0f, -1f, 0f), Pitch = 20f },
        new Pose { Name = "üst kolda çıkış", Shot = "merdiven_cikis", Stairs = true, At = new Vector3(-0.8f, 8.7f, 5.7f), Dir = new Vector3(0f, -1f, 0f), Pitch = 10f },
        new Pose { Name = "üst kolda iniş", Stairs = true, At = new Vector3(-0.8f, 8.7f, 5.7f), Dir = new Vector3(0f, 1f, 0f), Pitch = 20f },
        new Pose { Name = "sahanlık ortası, aşağı döner", Stairs = true, At = new Vector3(0.2f, 10.7f, 4.8f), Dir = new Vector3(0f, -1f, 0f), Pitch = 14f },
        new Pose { Name = "sahanlıkta alt kola bakar", Stairs = true, At = new Vector3(0.85f, 11f, 4.8f), Dir = new Vector3(0f, -1f, 0f), Pitch = 20f },
        new Pose { Name = "sahanlıkta öbür yana bakar", Stairs = true, At = new Vector3(-0.8f, 10.9f, 4.8f), Dir = new Vector3(1f, 0f, 0f), Pitch = 14f },
    };

    private static void SetDoors(bool open)
    {
        foreach (var door in doors.Keys)
        {
            door.SetOpen(open && doors[door]);
            door.Snap();
        }
        Physics.SyncTransforms();
    }
    private static Dictionary<HazardDoor, bool> doors; // kapı → sahnedeki ilk durumu

    // Tüpü gerçek alma yoluyla ele verir / bıraktırır
    private static Vector3 toolHome;
    private static void HoldTool(bool hold)
    {
        var tool = GameObject.Find(YanginSceneBuilder.LevelName + "/" + YanginSceneBuilder.PropsName + "/" + YanginSceneBuilder.ExtinguisherPrefix + "2").GetComponent<Extinguisher>();
        if ((player.HeldProp != null) == hold) return;
        if (hold)
        {
            toolHome = tool.transform.position;
            tool.transform.position = player.transform.position + player.transform.forward * 0.5f;
        }
        tool.Use(player);
        if (!hold) tool.transform.position = toolHome; // merdivende kalırsa yürüyüşün yolunu kapatır
        Check((player.HeldProp != null) == hold, hold ? "tüp ele alındı" : "tüp bırakıldı");
    }

    private static IEnumerable<object> Wait(float seconds)
    {
        for (float t = 0f; t < seconds; t += Dt) yield return null;
    }

    private static IEnumerable<object> Stand(Vector3 at, Vector3 dir, float pitch)
    {
        var look = Quaternion.LookRotation(Bolum1Coordinates.ToUnity(dir));
        player.Teleport(Bolum1Coordinates.ToUnity(at) + Vector3.up * 0.03f, look);
        orbit.Yaw = look.eulerAngles.y;
        orbit.Pitch = pitch + orbit.TiltOffset; // pitch oyuncunun kendi bakışı; dar yer eğimi üstüne eklenir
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

        doors = Object.FindObjectsByType<HazardDoor>(FindObjectsInactive.Exclude).ToDictionary(d => d, d => d.IsOpen);
        foreach (var pose in Poses)
        {
            SetDoors(!pose.Closed);
            orbit.tightFraming = false;
            foreach (var o in Stand(pose.At, pose.Dir, pose.Pitch)) yield return o;
            HoldTool(pose.Tool);
            var before = Measure();
            orbit.tightFraming = true;
            foreach (var o in Stand(pose.At, pose.Dir, pose.Pitch)) yield return o;
            var after = Measure();
            Info(pose.Name + " ÖNCE: " + before);
            // Arkada yer varsa karakter ortada ve küçüktür; yoksa karakter yana çıkar, orta açılır. Sırt duvardayken (arkada < 0,35 m)
            // karakterin kadrajda kalması geometrik olarak mümkün değildir, yalnız görüşün açık olması beklenir.
            bool framed = orbit.TightBlend < 0.5f ? after.InFrame > 0.8f && after.Cover < 0.1f : after.CenterClear;
            bool seen = after.Cover >= 0.02f || orbit.TightBlend < 0.5f || orbit.CurrentDistance < 0.35f;
            bool shown = after.Visibility > 0.99f || after.Visibility < 0.05f; // yarı saydam hayalet yok
            bool classic = !pose.Shoulder || after.HeadIn > 0.95f && after.Shoulders == 2 && after.Visibility > 0.99f && after.Cover >= 0.03f && after.Cover <= 0.25f;
            // Merdiven: kask küçük, bütünüyle görünür ve ekran ortası (nişan) açık
            bool stair = !pose.Stairs || after.HeadArea <= StairHeadArea && after.CenterClear && after.HeadIn > 0.95f && after.Shoulders == 2 && after.Visibility > 0.99f;
            bool tool = !pose.Tool || after.ToolIn > 0.6f;
            Check(framed && seen && shown && classic && stair && tool && after.Clean && after.Cover < 0.3f && !after.InWall,
                pose.Name + " SONRA: " + after + ", omuz " + F(orbit.ShoulderOffset) + " m, yukarı " + F(orbit.RaiseOffset) + " m, geri " + F(orbit.CurrentDistance) + " m");
            if (pose.Shot != null) foreach (var o in Capture(pose.Shot)) yield return o;
        }

        HoldTool(false);
        SetDoors(true);

        // Yerinde tam dönüş: kamera duvara girmez, sıçramaz, karakter kaybolmaz
        foreach (var (name, at) in new[] { ("oda", new Vector3(3f, 4.15f, 6.4f)), ("koridor", new Vector3(3f, 5.6f, 6.4f)), ("sahanlık", new Vector3(0.6f, 11f, 4.8f)) })
            foreach (bool tight in new[] { false, true })
            {
                orbit.tightFraming = tight;
                foreach (var o in Stand(at, new Vector3(0f, 1f, 0f), 14f)) yield return o;
                foreach (var o in Track(name + " içinde 360° dönüş (90°/sn)", 4f, tight, _ => orbit.Yaw += 90f * Dt)) yield return o;
            }

        // Yürüyüşler: koridordan odaya; 1. kattan 2. kata merdiven (alt kol, sahanlık, üst kol) ve tersi
        var stairs = new[] { new Vector3(0f, 6.1f, 3.2f), new Vector3(0.85f, 6.6f, 3.2f), new Vector3(0.85f, 10.9f, 4.8f), new Vector3(-0.85f, 10.9f, 4.8f), new Vector3(-0.85f, 6.6f, 6.4f), new Vector3(0f, 6.1f, 6.4f) };
        foreach (var (name, points, seconds) in new[]
        {
            ("koridordan odaya yürüyüş", new[] { new Vector3(0f, 6.1f, 6.4f), new Vector3(3f, 6.1f, 6.4f), new Vector3(3f, 4f, 6.4f), new Vector3(2.4f, 1.2f, 6.4f) }, 6f),
            ("merdiven çıkışı yürüyüşü", stairs, 9f),
            ("merdiven inişi yürüyüşü", stairs.Reverse().ToArray(), 9f),
        })
        foreach (bool tight in new[] { false, true })
        {
            orbit.tightFraming = tight;
            Vector3 first = points[1] - points[0];
            first.z = 0f;
            foreach (var o in Stand(points[0], first, 14f)) yield return o;
            var route = points.Skip(1).Select(Bolum1Coordinates.ToUnity).ToArray();
            int leg = 0;
            foreach (var o in Track(name, seconds, tight, _ =>
            {
                Vector3 to = route[Mathf.Min(leg, route.Length - 1)] - player.transform.position;
                to.y = 0f;
                if (to.magnitude < (stairs.Contains(points[0]) ? 0.3f : 0.12f)) leg++;
                bool walking = leg < route.Length;
                // Oyuncunun faresi gibi: hedef yöne saniyede en çok 180° döner
                if (walking) orbit.Yaw = Mathf.MoveTowardsAngle(orbit.Yaw, Quaternion.LookRotation(to).eulerAngles.y, 180f * Dt);
                player.SetMoveInput(walking ? new Vector2(0f, 1f) : Vector2.zero);
            })) yield return o;
            player.SetMoveInput(Vector2.zero);
            Check(leg >= route.Length, name + " bitti");
        }
    }

    private static float stepBefore; // aynı turun eski kameradaki en büyük kayması
    private static IEnumerable<object> Track(string name, float seconds, bool tight, Action<float> act)
    {
        int frames = 0, wall = 0, lost = 0, veiled = 0, covered = 0, centered = 0, cut = 0, hidden = 0, hiddenWithRoom = 0;
        float maxStep = 0f, minDistance = float.MaxValue, maxHead = 0f, headSum = 0f;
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
            // Bütünüyle gizleme yalnız arkada yer yokken beklenir; yakınlık saydamlığından ayrı sayılır
            bool hides = tight && fade.CurrentHide > 0.3f;
            if (hides) hidden++;
            else if (s.Visibility < 0.7f) veiled++;
            if (hides && orbit.CurrentDistance > 0.5f) hiddenWithRoom++;
            if (s.Cover > 0.35f) covered++;
            if (!s.Clean && s.Cover > 0.05f && s.Visibility > 0.5f) cut++;
            float shownHead = s.Visibility < 0.05f ? 0f : s.HeadArea;
            maxHead = Mathf.Max(maxHead, shownHead);
            headSum += shownHead;
            minDistance = Mathf.Min(minDistance, s.Distance);
            maxStep = Mathf.Max(maxStep, Vector3.Distance(Local(), last));
            last = Local();
        }
        string result = name + (tight ? " SONRA" : " ÖNCE") + ": duvarda " + wall + ", kadraj dışı " + lost + ", saydam " + veiled + ", ekranı kaplıyor " + covered + ", ortayı kapatıyor " + centered + ", kesik kask " + cut + ", gizli " + hidden + " (yer varken " + hiddenWithRoom + ")"
            + " / " + frames + " kare; kask alanı ortalama %" + (headSum / frames * 100f).ToString("F1") + ", en çok %" + (maxHead * 100f).ToString("F1") + "; en yakın " + F(minDistance) + " m, karede en büyük kayma " + F(maxStep) + " m";
        if (!tight) { Info(result); stepBefore = maxStep; yield break; }
        // Köşe kasası araya girince ani yaklaşma eski kamerada da var (duvarın içini göstermemek için); yeni kadraj artırmamalı
        bool stairWalk = !name.StartsWith("merdiven") || maxHead <= StairWalkHeadArea && hidden <= frames * StairWalkHidden;
        Check(stairWalk && wall == 0 && cut <= frames * 0.03f && hiddenWithRoom <= frames * 0.04f && lost <= frames * 0.05f && veiled <= frames * 0.1f && covered <= frames * 0.1f && centered <= frames * 0.15f && maxStep <= Mathf.Max(0.6f, stepBefore + 0.05f), result);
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
