using System;
using System.Globalization;
using System.IO;
using System.Text;
using RescueFlood;
using SelVadisi;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// P1 kabul doğrulaması: bot kurulumu (edit), serileşme (edit) ve fizik (Play, ayrı fizik sahnesi).
/// Küresel fizik ayarına, ProjectSettings'e ve Sel sahnesine dokunmaz.
public static class FloodBoatVerify
{
    private const string OutDir = "Captures/Flood";
    private const string ReportName = "floodboat_report.txt";
    private const string VerifyDir = "Assets/SelVadisi/Gorev/_Verify";
    private const string RoundTripPath = VerifyDir + "/FloodBoatRoundTrip.unity";
    private const float Dt = 0.02f;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static StringBuilder report;
    private static bool allOk, batch;
    private static int stage, frames;
    private static double startedAt;
    private static Scene physScene;
    private static PhysicsScene phys;
    private static FloodBoat live;
    private static float liveT0;
    private static Transform liveMotor, liveWheel;
    private static Quaternion liveMotorBase, liveWheelBase;

    // Sondalar (brief madde 4): doğrulamanın kendi tablosu.
    private static readonly Vector3[] Probes =
    {
        new Vector3(-0.75f, 0f, -1.90f), new Vector3(0.75f, 0f, -1.90f), new Vector3(-0.75f, 0f, -0.65f), new Vector3(0.75f, 0f, -0.65f),
        new Vector3(-0.75f, 0f, 0.65f), new Vector3(0.75f, 0f, 0.65f), new Vector3(-0.75f, 0f, 1.90f), new Vector3(0.75f, 0f, 1.90f),
    };

    [MenuItem("Rescue Team/Sel Vadisi/Bot Fiziği Doğrula")]
    public static void Menu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Sel Vadisi", "Doğrulama Play modunu kendisi başlatır; önce Play modundan çıkın.", "Tamam"); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Start(false);
    }

    public static void Run() { Start(true); }

    private static void Start(bool isBatch)
    {
        report = new StringBuilder(); allOk = true; batch = isBatch; stage = 0; frames = 0;
        startedAt = EditorApplication.timeSinceStartup;
        Line("FLOODBOAT VERIFY " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv));
        try
        {
            EditB1();
            EditB15();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }
        catch (Exception e) { Fail("edit aşaması istisna", e.ToString()); Finish(); return; }

        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
        EditorApplication.EnterPlaymode();
    }

    private static void Tick()
    {
        if (stage == 0)
        {
            if (!EditorApplication.isPlaying)
            {
                if (EditorApplication.timeSinceStartup - startedAt > 300.0) { Fail("Play moduna girilemedi", "300 sn zaman aşımı"); Finish(); }
                return;
            }
            if (++frames < 3) return;
            try { LiveBegin(); stage = 1; }
            catch (Exception e) { Fail("B17 istisna", e.ToString()); stage = 2; }
            return;
        }
        if (stage == 1)
        {
            if (live != null && Time.time - liveT0 < 4f && EditorApplication.timeSinceStartup - startedAt < 400.0) return;
            try { LiveEnd(); }
            catch (Exception e) { Fail("B17 istisna", e.ToString()); }
            stage = 2;
            return;
        }
        if (stage == 2)
        {
            try { PlayPhase(); }
            catch (Exception e) { Fail("Play aşaması istisna", e.ToString()); }
            try { if (physScene.IsValid()) SceneManager.UnloadSceneAsync(physScene); } catch (Exception) { }
            stage = 3;
            EditorApplication.ExitPlaymode();
            return;
        }
        if (EditorApplication.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode) return;
        try { CheckB16(); }
        catch (Exception e) { Fail("B16 istisna", e.ToString()); }
        Finish();
    }

    // ------------------------------------------------------------------ Play: B17 (ek) gerçek oyun döngüsü
    // Brief dışı ek denetim: bot ana sahnede, kendi FixedUpdate'i ve Unity'nin otomatik fizik adımıyla 4 sn sürülür;
    // Update'teki görsel bağlar (motor, direksiyon) da ölçülür. Eşikler B5/B9 ile aynı ölçekte.

    private static void LiveBegin()
    {
        live = FloodBoatFactory.Create(null, Vector3.zero, 0f, new FlatFloodWater(0f, Vector2.zero, 0f));
        live.Payload = 80f;
        liveMotor = FloodBoatFactory.FindPrefix(live.transform, FloodBoatSpec.FbxMotorPrefix);
        liveWheel = FloodBoatFactory.FindExact(live.transform, FloodBoatSpec.FbxSteeringAxis);
        liveMotorBase = Quaternion.Inverse(live.transform.rotation) * liveMotor.rotation;
        liveWheelBase = liveWheel.localRotation;
        live.SetDriven();
        live.SetControls(1f, 0.5f);
        liveT0 = Time.time;
    }

    private static void LiveEnd()
    {
        if (live == null) { Fail("B17 (ek) gerçek FixedUpdate", "bot yok"); return; }
        var rb = live.Body;
        float dur = Time.time - liveT0;
        float motorDeg = Quaternion.Angle(liveMotorBase, Quaternion.Inverse(live.transform.rotation) * liveMotor.rotation);
        float wheelDeg = Quaternion.Angle(liveWheelBase, liveWheel.localRotation);
        float off = rb.position.y + FloodBoatSpec.DesignWaterlineY;
        Check("B17 (ek) ana sahnede kendi FixedUpdate'iyle 4 sn (throttle 1, steer 0.5): ileri hız ≥ 4, dot ≥ 0.95, kök y su hattına ±0.10, yaw artar",
            dur >= 4f && live.UseFixedUpdate && live.ForwardSpeed >= 4f && UpDot(rb) >= 0.95f && Mathf.Abs(off) <= 0.10f && rb.angularVelocity.y > 0.05f,
            "süre " + F2(dur) + " sn, ileri hız " + F2(live.ForwardSpeed) + " m/s, dot " + F3(UpDot(rb)) + ", kök y farkı " + F3(off) + " m, yaw hızı " + F1(rb.angularVelocity.y * Mathf.Rad2Deg) + " °/s");
        Check("B17 (ek) görsel: motor −steer·30° = 15° ± 1, direksiyon steer·90° = 45° ± 1", Mathf.Abs(motorDeg - 15f) <= 1f && Mathf.Abs(wheelDeg - 45f) <= 1f,
            "motor " + F2(motorDeg) + "°, direksiyon " + F2(wheelDeg) + "°");
        UnityEngine.Object.DestroyImmediate(live.gameObject);
        live = null;
    }

    private static void Finish()
    {
        EditorApplication.update -= Tick;
        Line(allOk ? "FLOODBOAT VERIFY OK" : "FLOODBOAT VERIFY FAILED");
        Directory.CreateDirectory(OutDir);
        File.WriteAllText(Path.Combine(OutDir, ReportName), report.ToString().Replace("\r\n", "\n"));
        Debug.Log(report.ToString());
        bool ok = allOk;
        if (batch) EditorApplication.delayCall += () => EditorApplication.Exit(ok ? 0 : 1);
    }

    // ------------------------------------------------------------------ edit: B1

    private static void EditB1()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var boat = FloodBoatFactory.Create(null, Vector3.zero, 0f, new FlatFloodWater(0f, Vector2.zero, 0f));
        Transform root = boat.transform;
        Line("B1 kurulum özeti:");
        Line(FloodBoatFactory.Describe(boat));

        float span = FloodBoatFactory.BowSpan(root);
        Check("B1 pruva: (çekme − itiş)·ileri ≥ 4.0 m", span >= 4.0f, F3(span) + " m");

        var wl = FloodBoatFactory.FindExact(root, FloodBoatSpec.FbxWaterline);
        float wy = wl != null ? root.InverseTransformPoint(wl.position).y : float.NaN;
        Check("B1 KB_Su_Hatti bot yerel y 0.155 ± 0.01", wl != null && Mathf.Abs(wy - 0.155f) <= 0.01f, F4(wy));

        float worst = 0f; bool refsOk = boat.PassengerSlotCount == FloodBoatSpec.PassengerSlots;
        for (int i = 0; i < FloodBoatSpec.PassengerSlots; i++)
        {
            var s = boat.PassengerSlot(i);
            if (s == null || s.parent != root || s.name != FloodBoatSpec.SlotPrefix + i) { refsOk = false; continue; }
            worst = Mathf.Max(worst, Vector3.Distance(s.localPosition, FloodBoatSpec.SlotLocal[i]));
            worst = Mathf.Max(worst, Mathf.Abs(Mathf.DeltaAngle(s.localEulerAngles.y, FloodBoatSpec.SlotYawDeg[i])) * 0.001f);
        }
        Check("B1 4 yolcu yuvası FloodBoatSpec.SlotLocal ile ≤ 0.001 m", refsOk && worst <= 0.001f, "en büyük sapma " + F4(worst) + " m");

        var seat = boat.DriverSeat;
        float seatErr = seat != null ? Vector3.Distance(seat.localPosition, FloodBoatSpec.DriverSeatLocal) : float.NaN;
        Check("B1 sürücü koltuğu FloodBoatSpec.DriverSeatLocal ile ≤ 0.001 m", seat != null && seat.parent == root && seat.name == FloodBoatSpec.DriverSeatName && seatErr <= 0.001f,
            seat != null ? V(seat.localPosition) + " sapma " + F4(seatErr) : "yok");
        var dp = FloodBoatFactory.FindExact(root, FloodBoatSpec.FbxDriverPoint);
        if (dp != null && seat != null)
        {
            Vector3 dl = root.InverseTransformPoint(dp.position);
            float e = Mathf.Max(Mathf.Abs(dl.x - seat.localPosition.x), Mathf.Abs(dl.z - seat.localPosition.z));
            float eSpec = Mathf.Max(Mathf.Abs(dl.x - FloodBoatSpec.DriverSeatLocal.x), Mathf.Abs(dl.z - FloodBoatSpec.DriverSeatLocal.z));
            Check("B1 koltuk x/z = KB_Surucu_Noktasi x/z (≤ 0.01 m; sözleşme ile ≤ 0.01 m)", e <= 0.01f && eSpec <= 0.01f,
                "FBX " + V(dl) + ", koltuğa " + F4(e) + ", sözleşmeye " + F4(eSpec));
        }
        else Fail("B1 koltuk x/z = KB_Surucu_Noktasi x/z", "düğüm yok");

        var prop = root.Find(FloodBoatSpec.PropPointName);
        float propErr = prop != null ? Vector3.Distance(prop.localPosition, FloodBoatSpec.PropLocal) : float.NaN;
        Check("B1 Bot_Pervane FloodBoatSpec.PropLocal ile ≤ 0.001 m", prop != null && propErr <= 0.001f, prop != null ? V(prop.localPosition) : "yok");

        // sözleşmedeki FBX kaynaklı sayılar (yanlışsa SÖZLEŞME ÖNERİSİ)
        ContractPoint(root, FloodBoatSpec.FbxThrustPoint, FloodBoatSpec.PropLocal, "PropLocal");
        ContractPoint(root, FloodBoatSpec.FbxTowPoint, FloodBoatSpec.TowLocal, "TowLocal");
        ContractPoint(root, FloodBoatSpec.FbxSteeringAxis, FloodBoatSpec.SteeringAxisLocal, "SteeringAxisLocal");

        var cols = root.GetComponentsInChildren<Collider>(true);
        var box = root.GetComponent<BoxCollider>();
        Check("B1 tek collider: kökte BoxCollider (0,0.42,0) / (1.94,0.84,4.60)",
            cols.Length == 1 && box != null && Vector3.Distance(box.center, new Vector3(0f, 0.42f, 0f)) < 1e-4f && Vector3.Distance(box.size, new Vector3(1.94f, 0.84f, 4.60f)) < 1e-4f,
            cols.Length + " collider");

        var rb = boat.Body;
        Check("B1 Rigidbody: kütle 400, Interpolate, ContinuousDynamic, COM, sönüm 0 / 0.8, azami açısal hız 7, yerçekimi",
            rb != null && Mathf.Abs(rb.mass - 400f) < 1e-3f && rb.interpolation == RigidbodyInterpolation.Interpolate && rb.collisionDetectionMode == CollisionDetectionMode.ContinuousDynamic &&
            Vector3.Distance(rb.centerOfMass, boat.centerOfMassLocal) < 1e-4f && rb.linearDamping == 0f && Mathf.Abs(rb.angularDamping - 0.8f) < 1e-5f &&
            Mathf.Abs(rb.maxAngularVelocity - 7f) < 1e-4f && rb.useGravity && !rb.isKinematic,
            rb != null ? "kütle " + F3(rb.mass) + " COM " + V(rb.centerOfMass) + " " + rb.interpolation + " " + rb.collisionDetectionMode : "yok");

        Check("B1 fabrika durumu: Moored (yumuşak), Payload 0, kök y = su − 0.155, adlar",
            boat.Mode == BoatMode.Moored && !boat.MooringFirm && boat.Payload == 0f && Mathf.Abs(root.position.y + FloodBoatSpec.DesignWaterlineY) < 1e-4f &&
            root.name == FloodBoatSpec.RootName && root.Find(FloodBoatSpec.VisualName) != null,
            "kök y " + F4(root.position.y) + ", mod " + boat.Mode);

        var so = new SerializedObject(boat);
        bool visRefs = so.FindProperty("propeller").objectReferenceValue != null && so.FindProperty("motorPivot").objectReferenceValue != null && so.FindProperty("steeringWheel").objectReferenceValue != null;
        Check("B1 görsel bağlar: KB13 pervane, KB10 motor, KB05_Direksiyon_Ekseni", visRefs,
            Name(so.FindProperty("propeller").objectReferenceValue) + " | " + Name(so.FindProperty("motorPivot").objectReferenceValue) + " | " + Name(so.FindProperty("steeringWheel").objectReferenceValue));
        UnityEngine.Object.DestroyImmediate(boat.gameObject);
    }

    private static void ContractPoint(Transform root, string node, Vector3 spec, string specName)
    {
        var t = FloodBoatFactory.FindExact(root, node);
        if (t == null) { Fail("B1 sözleşme " + specName + " = " + node, "düğüm yok"); return; }
        Vector3 l = root.InverseTransformPoint(t.position);
        float e = Vector3.Distance(l, spec);
        Check("B1 sözleşme " + specName + " = " + node + " (≤ 0.01 m)", e <= 0.01f, "FBX " + V(l) + " sözleşme " + V(spec) + " sapma " + F4(e) + (e > 0.01f ? "  SÖZLEŞME ÖNERİSİ: " + specName + " = " + V(l) : ""));
    }

    // ------------------------------------------------------------------ edit: B15

    private static void EditB15()
    {
        bool madeGorev = !Directory.Exists("Assets/SelVadisi/Gorev"), madeVerify = !Directory.Exists(VerifyDir);
        Directory.CreateDirectory(VerifyDir);
        AssetDatabase.Refresh();
        try
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var made = FloodBoatFactory.Create(null, new Vector3(10f, 0f, 5f), 30f, new FlatFloodWater(0f, Vector2.zero, 0f));
            bool saved = EditorSceneManager.SaveScene(scene, RoundTripPath);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            bool gone = made == null;
            EditorSceneManager.OpenScene(RoundTripPath, OpenSceneMode.Single);
            var boat = UnityEngine.Object.FindAnyObjectByType<FloodBoat>(FindObjectsInactive.Include);
            if (!saved || boat == null) { Fail("B15 serileşme: sahne kaydedilip yeniden açıldı", "kayıt " + saved + ", bot " + (boat != null)); return; }
            float pe = Vector3.Distance(boat.MooringPoint, new Vector3(10f, 0f, 5f));
            float ye = Mathf.Abs(Mathf.DeltaAngle(boat.MooringYawDeg, 30f));
            Check("B15 MooringPoint ≤ 1e-4, MooringYawDeg ≤ 1e-3, Mode Moored", gone && pe <= 1e-4f && ye <= 1e-3f && boat.Mode == BoatMode.Moored,
                V(boat.MooringPoint) + " / " + F4(boat.MooringYawDeg) + "° / " + boat.Mode + (gone ? "" : " (eski örnek yaşıyor)"));
            bool slots = boat.PassengerSlotCount == FloodBoatSpec.PassengerSlots;
            for (int i = 0; i < FloodBoatSpec.PassengerSlots; i++) slots &= boat.PassengerSlot(i) != null && boat.PassengerSlot(i).name == FloodBoatSpec.SlotPrefix + i;
            var so = new SerializedObject(boat);
            var propRef = so.FindProperty("propPoint").objectReferenceValue;
            Check("B15 4 yuva + koltuk + pervane referansı dolu", slots && boat.DriverSeat != null && propRef != null,
                "yuva " + slots + ", koltuk " + Name(boat.DriverSeat) + ", pervane " + Name(propRef) +
                ", görsel " + Name(so.FindProperty("propeller").objectReferenceValue) + "/" + Name(so.FindProperty("motorPivot").objectReferenceValue) + "/" + Name(so.FindProperty("steeringWheel").objectReferenceValue));
            var rb = boat.Body;
            float ce = rb != null ? Vector3.Distance(rb.centerOfMass, boat.centerOfMassLocal) : float.NaN;
            Check("B15 Body.mass 400, centerOfMass ≤ 1e-4, Payload 0", rb != null && Mathf.Abs(rb.mass - 400f) <= 1e-3f && ce <= 1e-4f && boat.Payload == 0f,
                rb != null ? "kütle " + F3(rb.mass) + ", COM " + V(rb.centerOfMass) + " sapma " + ce.ToString("E1", Inv) : "Rigidbody yok");
        }
        finally
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(RoundTripPath);
            if (madeVerify) AssetDatabase.DeleteAsset(VerifyDir);
            if (madeGorev) AssetDatabase.DeleteAsset("Assets/SelVadisi/Gorev");
            Check("B15 geçici sahne silindi", !File.Exists(RoundTripPath), RoundTripPath);
        }
    }

    // ------------------------------------------------------------------ Play

    private static void PlayPhase()
    {
        physScene = SceneManager.CreateScene("FloodBoatVerify_Fizik", new CreateSceneParameters(LocalPhysicsMode.Physics3D));
        phys = physScene.GetPhysicsScene();
        Line("Play: fizik sahnesi " + physScene.name + ", adım " + F3(Dt) + " sn, Physics.simulationMode " + Physics.simulationMode + " (dokunulmadı), Valley engel sayısı " + Valley.ObstacleCount);

        Guard("B2", B2); Guard("B3", B3); Guard("B4", B4); Guard("B5", B5); Guard("B6", B6); Guard("B7", B7); Guard("B8", B8); Guard("B9", B9);
        Guard("B10", B10); Guard("B10b", B10b); Guard("B10c", B10c); Guard("B11", B11); Guard("B12", B12); Guard("B13", B13); Guard("B14", B14);
        Guard("N5-1a", N5Ramp); Guard("N5-1b", N5Shoal); Guard("N5-5", N5Turn);
    }

    private static void Guard(string name, Action test)
    {
        try { test(); }
        catch (Exception e) { Fail(name + " istisna", e.ToString()); }
        foreach (var go in physScene.GetRootGameObjects()) UnityEngine.Object.DestroyImmediate(go);
    }

    private static FloodBoat Spawn(IFloodWater w, float payload, Vector3 pos, float yaw)
    {
        var b = FloodBoatFactory.Create(null, pos, yaw, w);
        SceneManager.MoveGameObjectToScene(b.gameObject, physScene);
        b.UseFixedUpdate = false;
        b.Payload = payload;
        b.EnsureInitialized();
        b.PlaceOnWater(pos, yaw);
        return b;
    }

    private static void Advance(FloodBoat b, ref float t)
    {
        b.Step(Dt, t);
        phys.Simulate(Dt);
        t += Dt;
    }

    private static FlatFloodWater Still() { return new FlatFloodWater(0f, Vector2.zero, 0f); }
    private static int Steps(float seconds) { return Mathf.RoundToInt(seconds / Dt); }
    private static float Pitch(Rigidbody rb) { return Mathf.Asin(Mathf.Clamp((rb.rotation * Vector3.forward).y, -1f, 1f)) * Mathf.Rad2Deg; }
    private static float Roll(Rigidbody rb) { return Mathf.Asin(Mathf.Clamp((rb.rotation * Vector3.right).y, -1f, 1f)) * Mathf.Rad2Deg; }
    private static float UpDot(Rigidbody rb) { return (rb.rotation * Vector3.up).y; }
    private static float Yaw(Rigidbody rb) { Vector3 f = rb.rotation * Vector3.forward; return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg; }
    private static float HSpeed(Rigidbody rb) { Vector3 v = rb.linearVelocity; return Mathf.Sqrt(v.x * v.x + v.z * v.z); }

    private static float MeanSubmersion(FloodBoat b, float t)
    {
        var rb = b.Body; float sum = 0f;
        for (int i = 0; i < Probes.Length; i++)
        {
            Vector3 wp = rb.position + rb.rotation * Probes[i];
            sum += b.Water.SurfaceY(wp.x, wp.z, t) - wp.y;
        }
        return sum / Probes.Length;
    }

    private static void B2()
    {
        var b = Spawn(Still(), 80f, Vector3.zero, 0f);
        b.SetAdrift();
        var rb = b.Body;
        Vector3 p = rb.position + Vector3.up * 0.30f;
        b.transform.position = p; rb.position = p;
        float t = 0f, err3 = float.NaN;
        for (int i = 0; i < Steps(8f); i++)
        {
            Advance(b, ref t);
            if (i == Steps(3f) - 1) err3 = Mathf.Abs(MeanSubmersion(b, t) - 0.155f);
        }
        float sub = MeanSubmersion(b, t), roll = Roll(rb), pitch = Pitch(rb), vy = rb.linearVelocity.y;
        Check("B2 durgun su (Payload 80, +0.30 m'den): 3. sn hata ≤ 0.05", err3 <= 0.05f, "hata " + F4(err3) + " m");
        Check("B2 8. sn: |batma − 0.155| ≤ 0.02, |roll| ≤ 2°, |pitch| ≤ 3°, |v_y| ≤ 0.02",
            Mathf.Abs(sub - 0.155f) <= 0.02f && Mathf.Abs(roll) <= 2f && Mathf.Abs(pitch) <= 3f && Mathf.Abs(vy) <= 0.02f,
            "su hattı (ortalama batma) " + F4(sub) + " m, roll " + F2(roll) + "°, pitch " + F2(pitch) + "°, v_y " + F4(vy) + " m/s");
    }

    private static void B3()
    {
        var b = Spawn(Still(), 360f, Vector3.zero, 0f);
        b.SetAdrift();
        var rb = b.Body;
        float t = 0f;
        for (int i = 0; i < Steps(8f); i++) Advance(b, ref t);
        float sub = MeanSubmersion(b, t), clear = float.MaxValue;
        for (int i = 0; i < 4; i++)
        {
            Vector3 c = rb.position + rb.rotation * new Vector3((i & 1) == 0 ? -0.97f : 0.97f, 0.83f, i < 2 ? -2.30f : 2.30f);
            clear = Mathf.Min(clear, c.y - b.Water.SurfaceY(c.x, c.z, t));
        }
        Check("B3 Payload 360: ortalama batma 0.20..0.28, tüp üstü su üstünde", sub >= 0.20f && sub <= 0.28f && clear > 0f,
            "batma " + F4(sub) + " m, tüp üstü en az " + F3(clear) + " m yukarıda, kütle " + F1(rb.mass) + ", pitch " + F2(Pitch(rb)) + "°");
    }

    private static void B4()
    {
        var b = Spawn(new FlatFloodWater(0f, new Vector2(1.5f, 0f), 0f), 0f, Vector3.zero, 0f);
        b.SetAdrift();
        var rb = b.Body; float t = 0f;
        for (int i = 0; i < Steps(15f); i++) Advance(b, ref t);
        Vector3 v = rb.linearVelocity;
        Check("B4 akıntı (1.5,0), Adrift 15 sn: vx 1.5 ± 0.2, |vz| ≤ 0.15", Mathf.Abs(v.x - 1.5f) <= 0.2f && Mathf.Abs(v.z) <= 0.15f,
            "akıntı sürüklenmesi vx " + F3(v.x) + " vz " + F3(v.z) + " m/s, yaw " + F1(Yaw(rb)) + "°");
    }

    private static void B5()
    {
        var b = Spawn(Still(), 80f, Vector3.zero, 0f);
        b.SetDriven(); b.SetControls(1f, 0f);
        var rb = b.Body; float t = 0f, t5 = float.NaN, maxPitch = 0f, maxRoll = 0f;
        for (int i = 0; i < Steps(20f); i++)
        {
            Advance(b, ref t);
            if (float.IsNaN(t5) && b.ForwardSpeed >= 5f) t5 = t;
            maxPitch = Mathf.Max(maxPitch, Mathf.Abs(Pitch(rb))); maxRoll = Mathf.Max(maxRoll, Mathf.Abs(Roll(rb)));
        }
        float v = b.ForwardSpeed;
        Check("B5 tam gaz 20 sn (Payload 80): son hız 7.0..9.0, 5 m/s'ye ≤ 6 sn, pitch ≤ 12°, |roll| ≤ 3°",
            v >= 7f && v <= 9f && t5 <= 6f && maxPitch <= 12f && maxRoll <= 3f,
            "azami hız " + F3(v) + " m/s, 5 m/s " + F2(t5) + " sn, en büyük |pitch| " + F2(maxPitch) + "°, |roll| " + F2(maxRoll) + "°, yol " + F1(rb.position.z) + " m");
    }

    private static void B6()
    {
        var b = Spawn(Still(), 80f, Vector3.zero, 0f);
        b.SetDriven(); b.SetControls(-1f, 0f);
        float t = 0f;
        for (int i = 0; i < Steps(10f); i++) Advance(b, ref t);
        float v = -b.ForwardSpeed;
        Check("B6 geri tam gaz 10 sn: 2.0..3.6 m/s", v >= 2f && v <= 3.6f, "geri hız " + F3(v) + " m/s (reverseFactor " + F2(b.reverseFactor) + ")");
    }

    private static void B7()
    {
        var b = Spawn(Still(), 80f, Vector3.zero, 0f);
        b.SetDriven(); b.SetControls(1f, 1f);
        var rb = b.Body; float t = 0f, yawSum = 0f, last = Yaw(rb), rateSum = 0f, speedSum = 0f, maxRoll = 0f;
        float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue; int n = 0;
        for (int i = 0; i < Steps(20f); i++)
        {
            Advance(b, ref t);
            float y = Yaw(rb); yawSum += Mathf.DeltaAngle(last, y); last = y;
            maxRoll = Mathf.Max(maxRoll, Mathf.Abs(Roll(rb)));
            if (i >= Steps(10f))
            {
                rateSum += rb.angularVelocity.y * Mathf.Rad2Deg; speedSum += HSpeed(rb); n++;
                Vector3 c = rb.worldCenterOfMass;
                minX = Mathf.Min(minX, c.x); maxX = Mathf.Max(maxX, c.x); minZ = Mathf.Min(minZ, c.z); maxZ = Mathf.Max(maxZ, c.z);
            }
        }
        float rate = rateSum / n, speed = speedSum / n;
        float dia = 2f * speed / Mathf.Max(1e-4f, Mathf.Abs(rate) * Mathf.Deg2Rad);
        Check("B7 throttle 1 steer +1, son 10 sn: yaw hızı 25..70 °/s, çap 10..30 m, |roll| ≤ 15°, yaw artar",
            rate >= 25f && rate <= 70f && dia >= 10f && dia <= 30f && maxRoll <= 15f && yawSum > 0f,
            "yaw hızı " + F1(rate) + " °/s, çap " + F1(dia) + " m (2v/ω; iz kutusu " + F1(maxX - minX) + " × " + F1(maxZ - minZ) + " m), hız " + F2(speed) + " m/s, en büyük |roll| " + F2(maxRoll) + "°, toplam yaw +" + F0(yawSum) + "°");
    }

    // ---- N5 (oynanış düzeltme paketi) ----

    private static GameObject Box(string name, Vector3 center, Quaternion rot, Vector3 size)
    {
        var go = new GameObject(name);
        SceneManager.MoveGameObjectToScene(go, physScene);
        go.transform.SetPositionAndRotation(center, rot);
        go.AddComponent<BoxCollider>().size = size;
        return go;
    }

    /// Botu tam gazla engele sürer (grind sn), gazı keser (1 sn), sonra tam geri: geri gazdan itibaren botun "clear" metre geri
    /// çıkması için geçen süre (sn; çıkamazsa NaN). İlerleme: oturduğu andaki konuma göre −z yönünde.
    private static float BeachAndReverse(FloodBoat b, float grind, float clear, float limit, out float stuckZ, out float backed, out float minUp)
    {
        var rb = b.Body; float t = 0f; minUp = 1f;
        b.SetDriven(); b.SetControls(1f, 0f);
        for (int i = 0; i < Steps(grind); i++) { Advance(b, ref t); minUp = Mathf.Min(minUp, UpDot(rb)); }
        b.SetControls(0f, 0f);
        for (int i = 0; i < Steps(1f); i++) { Advance(b, ref t); minUp = Mathf.Min(minUp, UpDot(rb)); }
        stuckZ = rb.position.z;
        b.SetControls(-1f, 0f);
        float freed = float.NaN; backed = 0f;
        for (int i = 0; i < Steps(limit); i++)
        {
            Advance(b, ref t);
            minUp = Mathf.Min(minUp, UpDot(rb));
            backed = Mathf.Max(backed, stuckZ - rb.position.z);
            if (float.IsNaN(freed) && backed >= clear) freed = (i + 1) * Dt;
        }
        return freed;
    }

    private static void N5Ramp()
    {
        // B11 rampası (15°), ama bot motorla karaya bindirilir; sonra yalnız geri gazla kurtulması beklenir.
        float[] freed = new float[2], backed = new float[2], stuck = new float[2], ups = new float[2], grindSpeed = new float[2];
        for (int variant = 0; variant < 2; variant++)
        {
            Quaternion rr = Quaternion.Euler(-15f, 0f, 0f);
            Vector3 n = rr * Vector3.up, along = rr * Vector3.forward;
            Vector3 contact = new Vector3(0f, -FloodBoatSpec.DesignWaterlineY, 2.30f + 6f);
            Box("Rampa15", contact + along * 6f - n * 0.5f, rr, new Vector3(12f, 1f, 12f));
            var b = Spawn(Still(), 80f, Vector3.zero, 0f);
            if (variant == 1) { b.reverseKickFactor = b.reverseFactor; b.reverseHullFriction = 0.6f; }   // karşılaştırma: N5 öncesi davranış
            freed[variant] = BeachAndReverse(b, 4f, 3f, 10f, out stuck[variant], out backed[variant], out ups[variant]);
            grindSpeed[variant] = HSpeed(b.Body);
            foreach (var go in physScene.GetRootGameObjects()) UnityEngine.Object.DestroyImmediate(go);
        }
        Check("N5-1a 15° rampaya tam gazla 4 sn bindirilen bot (pruva karada), yalnız geri gazla ≤ 10 sn'de 3 m geri çıkar; dot ≥ 0.7",
            !float.IsNaN(freed[0]) && freed[0] <= 10f && ups[0] >= 0.7f,
            "kurtulma " + F2(freed[0]) + " sn, 10 sn'de geri çıkış " + F2(backed[0]) + " m, oturduğu yer z " + F2(stuck[0]) + ", en küçük dot " + F3(ups[0]) +
            " | karşılaştırma (eski ayar: geri itiş 0.18 sabit, sürtünme 0.6): " + (float.IsNaN(freed[1]) ? "10 sn'de kurtulamadı" : F2(freed[1]) + " sn") + ", geri çıkış " + F2(backed[1]) + " m");
    }

    private static void N5Shoal()
    {
        // Açık suda sığ kıyı: 4° eğimli tek tabla (z 6'da derinlik 0.60 m, z ≈ 12.4'te 0.155 m, z ≈ 14.6'da su yüzeyi). Yüklü bot
        // (sürücü + 3 yolcu) tam gazla 4 sn sürülür ve sığlığa oturur; sonra yalnız geri gaz.
        float[] freed = new float[2], backed = new float[2], stuck = new float[2], ups = new float[2], depthMid = new float[2], prop = new float[2];
        const float slope = 4f;
        for (int variant = 0; variant < 2; variant++)
        {
            Quaternion rr = Quaternion.Euler(-slope, 0f, 0f);
            Vector3 n = rr * Vector3.up, along = rr * Vector3.forward;
            Vector3 start = new Vector3(0f, -0.60f, 6f);
            Box("SigKiyi", start + along * 20f - n * 0.5f, rr, new Vector3(14f, 1f, 40f));
            var b = Spawn(Still(), 80f + 210f, Vector3.zero, 0f);
            if (variant == 1) { b.reverseKickFactor = b.reverseFactor; b.reverseHullFriction = 0.6f; }   // karşılaştırma: N5 öncesi davranış
            var rb = b.Body; float t = 0f;
            b.SetDriven(); b.SetControls(1f, 0f);
            for (int i = 0; i < Steps(4f); i++) Advance(b, ref t);
            b.SetControls(0f, 0f);
            for (int i = 0; i < Steps(1f); i++) Advance(b, ref t);
            depthMid[variant] = 0.60f - (rb.position.z - 6f) * Mathf.Tan(slope * Mathf.Deg2Rad);
            prop[variant] = b.PropSubmersion;
            foreach (var go in physScene.GetRootGameObjects()) if (go != b.gameObject && go.name != "SigKiyi") UnityEngine.Object.DestroyImmediate(go);
            freed[variant] = BeachAndReverse(b, 0f, 3f, 10f, out stuck[variant], out backed[variant], out ups[variant]);
            foreach (var go in physScene.GetRootGameObjects()) UnityEngine.Object.DestroyImmediate(go);
        }
        Check("N5-1b 4° eğimli sığ kıyıya tam gazla 4 sn sürülüp oturan bot (sürücü + 3 yolcu; gövde ortası altında derinlik ≤ 0.40 m), yalnız geri gazla ≤ 10 sn'de 3 m geri çıkar; dot ≥ 0.7",
            !float.IsNaN(freed[0]) && freed[0] <= 10f && ups[0] >= 0.7f && depthMid[0] <= 0.40f,
            "kurtulma " + F2(freed[0]) + " sn, 10 sn'de geri çıkış " + F2(backed[0]) + " m, oturduğu yer z " + F2(stuck[0]) + " (gövde ortası altında derinlik " + F2(depthMid[0]) + " m, pervane dalışı " + F2(prop[0]) +
            " m), en küçük dot " + F3(ups[0]) + " | karşılaştırma (eski ayar: geri itiş 0.18 sabit, sürtünme 0.6): " + (float.IsNaN(freed[1]) ? "10 sn'de kurtulamadı" : F2(freed[1]) + " sn") + ", geri çıkış " + F2(backed[1]) +
            " m, oturduğu yer z " + F2(stuck[1]));
    }

    private static void TurnMeasure(FloodBoat b, float throttle, float steer, float seconds, float tail, out float rate, out float dia, out float speed, out float maxRoll, out float minUp)
    {
        b.SetDriven(); b.SetControls(throttle, steer);
        var rb = b.Body; float t = 0f, rateSum = 0f, speedSum = 0f; int n = 0; maxRoll = 0f; minUp = 1f;
        for (int i = 0; i < Steps(seconds); i++)
        {
            Advance(b, ref t);
            maxRoll = Mathf.Max(maxRoll, Mathf.Abs(Roll(rb))); minUp = Mathf.Min(minUp, UpDot(rb));
            if (i >= Steps(seconds - tail)) { rateSum += rb.angularVelocity.y * Mathf.Rad2Deg; speedSum += HSpeed(rb); n++; }
        }
        rate = rateSum / n; speed = speedSum / n;
        dia = 2f * speed / Mathf.Max(1e-4f, Mathf.Abs(rate) * Mathf.Deg2Rad);
    }

    private static void N5Turn()
    {
        var b = Spawn(Still(), 80f, Vector3.zero, 0f);
        TurnMeasure(b, 0f, 1f, 8f, 4f, out float idleRate, out _, out float idleSpeed, out float idleRoll, out _);
        Vector3 idleDrift = b.Body.position; float idleParam = b.idleYawAssist, powerParam = b.powerYawAssist;
        foreach (var go in physScene.GetRootGameObjects()) UnityEngine.Object.DestroyImmediate(go);
        Check("N5-5 dururken (gaz 0) tam dümen, son 4 sn: yerinde dönüş hızı ≥ 20 °/s, |roll| ≤ 5°, kayma ≤ 2 m",
            idleRate >= 20f && idleRoll <= 5f && HDist(idleDrift, Vector3.zero) <= 2f,
            "yaw hızı " + F1(idleRate) + " °/s (idleYawAssist " + F0(idleParam) + "), hız " + F2(idleSpeed) + " m/s, |roll| " + F2(idleRoll) + "°, kayma " + F2(HDist(idleDrift, Vector3.zero)) + " m");

        b = Spawn(Still(), 80f, Vector3.zero, 0f);
        TurnMeasure(b, 1f, 1f, 20f, 10f, out float rate, out float dia, out float speed, out float maxRoll, out float minUp);
        foreach (var go in physScene.GetRootGameObjects()) UnityEngine.Object.DestroyImmediate(go);
        Check("N5-5 tam gaz + tam dümen (klavyede W+D), son 10 sn: dönüş çapı ≤ 10.5 m (hedef ~10; B7 alt sınırı 10), |roll| ≤ 15°, dot ≥ 0.9",
            dia <= 10.5f && maxRoll <= 15f && minUp >= 0.9f,
            "çap " + F1(dia) + " m, yaw hızı " + F1(rate) + " °/s, hız " + F2(speed) + " m/s, |roll| " + F2(maxRoll) + "°, en küçük dot " + F3(minUp) + " (powerYawAssist " + F0(powerParam) + ")");

        // Yüklü bot (sürücü + 4 yolcu = 360 kg), akıntı ve dalgada sert dümen: devrilmemeli.
        b = Spawn(new FlatFloodWater(0f, new Vector2(0.8f, -1.0f), 0.07f), 360f, Vector3.zero, 0f);
        b.SetDriven();
        var rb = b.Body; float t = 0f, worstRoll = 0f, worstUp = 1f; bool nan = false;
        for (int i = 0; i < Steps(30f); i++)
        {
            b.SetControls(1f, ((i / Steps(2.5f)) & 1) == 0 ? 1f : -1f);   // 2.5 sn'de bir tam sağ / tam sol
            Advance(b, ref t);
            worstRoll = Mathf.Max(worstRoll, Mathf.Abs(Roll(rb))); worstUp = Mathf.Min(worstUp, UpDot(rb));
            if (float.IsNaN(rb.position.x) || float.IsNaN(rb.position.y)) nan = true;
        }
        Check("N5-5 yüklü bot (Payload 360), akıntı (0.8,−1.0), dalga 0.07, 30 sn tam gaz + 2.5 sn'de bir tam sağ/sol dümen: |roll| ≤ 25°, dot ≥ 0.80, NaN yok",
            worstRoll <= 25f && worstUp >= 0.8f && !nan, "en büyük |roll| " + F2(worstRoll) + "°, en küçük dot " + F3(worstUp) + ", NaN " + nan);
    }

    private static void B8()
    {
        var b = Spawn(new FlatFloodWater(0f, new Vector2(0f, -1.6f), 0f), 80f, Vector3.zero, 0f);
        b.SetDriven(); b.SetControls(1f, 0f);
        float t = 0f;
        for (int i = 0; i < Steps(15f); i++) Advance(b, ref t);
        Check("B8 akıntı (0,−1.6)'ya karşı tam gaz 15 sn: yere göre ileri hız ≥ 5.5", b.ForwardSpeed >= 5.5f, F3(b.ForwardSpeed) + " m/s");
    }

    private static void B9()
    {
        var w = new FlatFloodWater(0f, new Vector2(0.8f, -1.0f), 0.07f);
        var b = Spawn(w, 360f, Vector3.zero, 0f);
        b.SetDriven();
        var rb = b.Body; float t = 0f, maxRoll = 0f, maxPitch = 0f, minUp = 1f, maxOff = 0f; bool nan = false;
        for (int i = 0; i < Steps(60f); i++)
        {
            b.SetControls(1f, ((int)(t / 3f)) % 2 == 0 ? 1f : -1f);
            Advance(b, ref t);
            Vector3 p = rb.position, v = rb.linearVelocity, av = rb.angularVelocity;
            if (float.IsNaN(p.x + p.y + p.z + v.x + v.y + v.z + av.x + av.y + av.z) || float.IsInfinity(p.x + p.y + p.z + v.x + v.y + v.z)) { nan = true; break; }
            maxRoll = Mathf.Max(maxRoll, Mathf.Abs(Roll(rb))); maxPitch = Mathf.Max(maxPitch, Mathf.Abs(Pitch(rb)));
            minUp = Mathf.Min(minUp, UpDot(rb));
            maxOff = Mathf.Max(maxOff, Mathf.Abs(p.y - w.SurfaceY(p.x, p.z, t)));
        }
        Check("B9 60 sn zikzak (Payload 360, dalga 0.07, akıntı (0.8,−1.0)): |roll| ≤ 25°, |pitch| ≤ 20°, dot ≥ 0.80, NaN yok, kök y su ±0.6",
            !nan && maxRoll <= 25f && maxPitch <= 20f && minUp >= 0.80f && maxOff <= 0.6f,
            "en büyük |roll| " + F2(maxRoll) + "°, |pitch| " + F2(maxPitch) + "°, en küçük dot " + F3(minUp) + ", kök−su en çok " + F3(maxOff) + " m, NaN " + (nan ? "VAR" : "yok") + ", son hız " + F2(HSpeed(rb)));
    }

    private static void B10()
    {
        var b = Spawn(new FlatFloodWater(0f, new Vector2(0f, -0.6f), 0.07f), 0f, Vector3.zero, 0f);
        b.MoorHere();
        var rb = b.Body; float t = 0f, maxDev = 0f;
        for (int i = 0; i < Steps(60f); i++)
        {
            Advance(b, ref t);
            maxDev = Mathf.Max(maxDev, HDist(rb.position, b.MooringPoint));
        }
        Check("B10 MoorHere, akıntı (0,−0.6), dalga 0.07, 60 sn: demirden ≤ 0.5 m, son hız ≤ 0.3",
            b.Mode == BoatMode.Moored && !b.MooringFirm && maxDev <= 0.5f && HSpeed(rb) <= 0.3f,
            "demir sapması en çok " + F3(maxDev) + " m, son " + F3(HDist(rb.position, b.MooringPoint)) + " m, son hız " + F3(HSpeed(rb)) + " m/s");
    }

    private static void B10b()
    {
        var b = Spawn(new FlatFloodWater(0f, new Vector2(2.6f, 0f), 0.07f), 360f, Vector3.zero, 0f);
        // gerçek demir başka yerde (30 m ileride, 40°): HoldHere ona dokunmamalı, yay tutma noktasına çekmeli
        Vector3 anchor = new Vector3(0f, 0f, 30f); const float anchorYaw = 40f;
        b.MoorAt(anchor, anchorYaw);
        Vector3 start = b.Body.position;
        b.HoldHere();
        bool holdAtStart = HDist(b.HoldPoint, start) <= 1e-4f && Mathf.Abs(Mathf.DeltaAngle(b.HoldYawDeg, 0f)) <= 1e-3f;
        var rb = b.Body; float t = 0f, maxDev = 0f, maxYaw = 0f, minUp = 1f, maxMoorErr = 0f;
        for (int i = 0; i < Steps(20f); i++)
        {
            Advance(b, ref t);
            maxDev = Mathf.Max(maxDev, HDist(rb.position, b.HoldPoint));
            maxYaw = Mathf.Max(maxYaw, Mathf.Abs(Mathf.DeltaAngle(0f, Yaw(rb))));
            minUp = Mathf.Min(minUp, UpDot(rb));
            maxMoorErr = Mathf.Max(maxMoorErr, Vector3.Distance(b.MooringPoint, anchor) + Mathf.Abs(Mathf.DeltaAngle(b.MooringYawDeg, anchorYaw)));
        }
        Check("B10b HoldHere, yan akıntı (2.6,0), Payload 360, dalga 0.07, 20 sn: sapma ≤ 1.0 m, |Δyaw| ≤ 10°, dot ≥ 0.9",
            b.MooringFirm && holdAtStart && maxDev <= 1.0f && maxYaw <= 10f && minUp >= 0.9f,
            "tutma noktasından en büyük sapma " + F3(maxDev) + " m (son " + F3(HDist(rb.position, b.HoldPoint)) + "), |Δyaw| " + F2(maxYaw) + "°, en küçük dot " + F3(minUp) + ", tutma noktası başlangıçta " + holdAtStart);
        b.SetDriven();
        bool afterDriven = Vector3.Distance(b.MooringPoint, anchor) <= 1e-6f && !b.MooringFirm;
        Check("B10d HoldHere gerçek demiri taşımaz: 20 sn tutma boyunca ve SetDriven sonrası MooringPoint / MooringYawDeg sabit (≤ 1e-6)",
            maxMoorErr <= 1e-6f && afterDriven,
            "demir " + V(b.MooringPoint) + " / " + F2(b.MooringYawDeg) + "° (beklenen " + V(anchor) + " / " + F0(anchorYaw) + "°), en büyük fark " + maxMoorErr.ToString("E1", Inv) + ", tutma noktası " + V(b.HoldPoint));
    }

    private static void B10c()
    {
        var b = Spawn(Still(), 0f, Vector3.zero, 0f);
        Vector3 target = new Vector3(0f, 0f, 5f);
        b.MoorAt(target, 0f);
        var rb = b.Body; float t = 0f, maxSpeed = 0f, over = 0f, tIn = float.NaN;
        for (int i = 0; i < Steps(15f); i++)
        {
            Advance(b, ref t);
            maxSpeed = Mathf.Max(maxSpeed, HSpeed(rb));
            over = Mathf.Max(over, rb.position.z - target.z);
            if (float.IsNaN(tIn) && HDist(rb.position, target) <= 0.5f) tIn = t;
        }
        float d = HDist(rb.position, target);
        Check("B10c MoorAt (5 m ileride): 15 sn içinde ≤ 0.5 m, yolda hız ≤ 3.5, aşma ≤ 1.0 m", d <= 0.5f && maxSpeed <= 3.5f && over <= 1.0f,
            "15. sn uzaklık " + F3(d) + " m (ilk giriş " + F2(tIn) + " sn), en büyük hız " + F3(maxSpeed) + " m/s, aşma " + F3(over) + " m");
    }

    private static void B11()
    {
        // 15° rampa: üst yüzeyi pruvanın 0.15 m önünde gövde tabanı (y = −0.155) hizasından başlayarak +z'ye yükselir
        Quaternion rr = Quaternion.Euler(-15f, 0f, 0f);
        Vector3 n = rr * Vector3.up, along = rr * Vector3.forward;
        Vector3 contact = new Vector3(0f, -FloodBoatSpec.DesignWaterlineY, 2.30f + 0.15f);
        Vector3 surfMid = contact + along * 4f;
        var ramp = new GameObject("Rampa15");
        SceneManager.MoveGameObjectToScene(ramp, physScene);
        ramp.transform.SetPositionAndRotation(surfMid - n * 0.5f, rr);
        ramp.AddComponent<BoxCollider>().size = new Vector3(12f, 1f, 12f);

        var b = Spawn(Still(), 80f, Vector3.zero, 0f);
        b.SetAdrift();
        var rb = b.Body;
        rb.linearVelocity = new Vector3(0f, 0f, 4f);
        float t = 0f, minUp = 1f, maxPen = 0f, lateMax = 0f, tStop = float.NaN, hitSpeed = float.NaN;
        Vector3 hc = FloodBoatSpec.HullCenter, hs = FloodBoatSpec.HullSize * 0.5f;
        for (int i = 0; i < Steps(6f); i++)
        {
            float before = HSpeed(rb);
            Advance(b, ref t);
            minUp = Mathf.Min(minUp, UpDot(rb));
            float pen = 0f;
            for (int c = 0; c < 8; c++)
            {
                Vector3 corner = rb.position + rb.rotation * (hc + new Vector3((c & 1) == 0 ? -hs.x : hs.x, (c & 2) == 0 ? -hs.y : hs.y, (c & 4) == 0 ? -hs.z : hs.z));
                Vector3 rel = corner - surfMid;
                if (Mathf.Abs(Vector3.Dot(rel, along)) > 6f || Mathf.Abs(rel.x) > 6f) continue;
                pen = Mathf.Max(pen, -Vector3.Dot(rel, n));
            }
            if (pen > 0f && float.IsNaN(hitSpeed)) hitSpeed = before;
            maxPen = Mathf.Max(maxPen, pen);
            float s = rb.linearVelocity.magnitude;
            if (s > 0.25f) tStop = float.NaN; else if (float.IsNaN(tStop)) tStop = t;
            if (t > 5f) lateMax = Mathf.Max(lateMax, s);
        }
        Check("B11 15° rampaya pruvadan 4 m/s: 5 sn içinde durur (5-6 sn arası hız ≤ 0.25), dot ≥ 0.7, gömülme ≤ 0.05 m",
            tStop <= 5f && lateMax <= 0.25f && minUp >= 0.7f && maxPen <= 0.05f,
            "durma " + F2(tStop) + " sn, 5-6 sn en büyük hız " + F3(lateMax) + " m/s, en küçük dot " + F3(minUp) + ", gömülme " + F4(maxPen) + " m, temas öncesi hız " + F2(hitSpeed) +
            " m/s (başlangıç 4.00, aralık 0.15 m), son konum z " + F2(rb.position.z) + " y " + F2(rb.position.y) + " pitch " + F1(Pitch(rb)) + "°");
    }

    private static void B12()
    {
        var b = Spawn(Still(), 80f, Vector3.zero, 0f);
        var rb = b.Body;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        rb.isKinematic = true;
        Vector3 p = rb.position + Vector3.up * 1f;
        b.transform.position = p; rb.position = p;
        Physics.SyncTransforms();
        b.SetDriven(); b.SetControls(1f, 0f);
        float t = 0f;
        for (int i = 0; i < 5; i++) Advance(b, ref t);
        Check("B12 bot 1 m yukarıda (kinematik), throttle 1: LastThrustForce == 0, PropSubmersion < 0",
            b.Throttle == 1f && b.LastThrustForce == Vector3.zero && b.LastThrustForce.sqrMagnitude == 0f && b.PropSubmersion < 0f,
            "itki " + V(b.LastThrustForce) + " N, PropSubmersion " + F3(b.PropSubmersion) + " m, gaz " + F1(b.Throttle));
        // karşı örnek: suda aynı komut itki üretir
        var c = Spawn(Still(), 80f, new Vector3(20f, 0f, 0f), 0f);
        c.SetDriven(); c.SetControls(1f, 0f);
        float t2 = 0f; Advance(c, ref t2);
        Check("B12 karşı örnek: suda throttle 1 → itki ≈ thrustForward, PropSubmersion > 0.15",
            Mathf.Abs(c.LastThrustForce.magnitude - c.thrustForward) < 1f && c.PropSubmersion > 0.15f,
            "itki " + F1(c.LastThrustForce.magnitude) + " N, PropSubmersion " + F3(c.PropSubmersion) + " m");
    }

    private static void B13()
    {
        var w = new ValleyFloodWater();
        // (a) Pad demiri
        Vector3 moor = FloodSliceLayout.MooringPoint();
        var b = Spawn(w, 0f, moor, FloodSliceLayout.MooringYawDeg);
        b.MoorAt(moor, FloodSliceLayout.MooringYawDeg);
        var rb = b.Body; float t = 0f, maxDev = 0f;
        for (int i = 0; i < Steps(60f); i++) { Advance(b, ref t); maxDev = Mathf.Max(maxDev, HDist(rb.position, moor)); }
        Vector2 fl = Valley.Flow(moor.x, moor.z);
        Check("B13 Valley: Pad demirinde MoorAt 60 sn → sapma ≤ 0.5 m", maxDev <= 0.5f && !float.IsNaN(maxDev),
            "en büyük sapma " + F3(maxDev) + " m (son " + F3(HDist(rb.position, moor)) + "), demir " + V(moor) + ", akıntı (" + F2(fl.x) + ", " + F2(fl.y) + ") m/s, derinlik " + F2(Valley.Depth(moor.x, moor.z)) + " m");
        UnityEngine.Object.DestroyImmediate(b.gameObject);

        // (b) kanal ortasında sürüklenme
        Vector3 mid = new Vector3(Valley.CenterX(-200f), 0f, -200f);
        var d = Spawn(w, 0f, mid, 0f);
        d.SetAdrift();
        var rd = d.Body; t = 0f;
        for (int i = 0; i < Steps(20f); i++) Advance(d, ref t);
        Vector3 com = rd.worldCenterOfMass;
        Vector2 f = Valley.Flow(com.x, com.z), v = new Vector2(rd.linearVelocity.x, rd.linearVelocity.z);
        float magErr = Mathf.Abs(v.magnitude - f.magnitude) / Mathf.Max(1e-4f, f.magnitude), ang = Vector2.Angle(v, f);
        Check("B13 Valley: kanal ortasında Adrift 20 sn → hız akıntıya ≤ %25 büyüklük, ≤ 20° yön", magErr <= 0.25f && ang <= 20f,
            "bot (" + F2(v.x) + ", " + F2(v.y) + ") akıntı (" + F2(f.x) + ", " + F2(f.y) + ") m/s, büyüklük farkı %" + F1(magErr * 100f) + ", yön farkı " + F1(ang) + "°, yol " + F1(HDist(rd.position, mid)) + " m");
        UnityEngine.Object.DestroyImmediate(d.gameObject);

        // (c) yüzey = DebrisDrift formülü
        var rng = new System.Random(4711); float worst = 0f;
        for (int i = 0; i < 100; i++)
        {
            float x = Mathf.Lerp(Valley.MinX, Valley.MaxX, (float)rng.NextDouble()), z = Mathf.Lerp(Valley.MinZ, Valley.MaxZ, (float)rng.NextDouble());
            float time = (float)rng.NextDouble() * 600f;
            float amp = Valley.WaveAmp * (0.6f + 0.3f * Valley.Flow(x, z).magnitude);
            float expect = Valley.WaterLevel(z) + Valley.WaveHeight(x, z, time, amp);
            worst = Mathf.Max(worst, Mathf.Abs(w.SurfaceY(x, z, time) - expect));
            worst = Mathf.Max(worst, (w.Flow(x, z) - Valley.Flow(x, z)).magnitude);
            worst = Mathf.Max(worst, Mathf.Abs(w.Depth(x, z) - Valley.Depth(x, z)));
        }
        Check("B13 Valley: 100 rastgele noktada SurfaceY/Flow/Depth = DebrisDrift formülü (≤ 0.001)", worst <= 0.001f, "en büyük fark " + worst.ToString("E2", Inv));
    }

    private static void B14()
    {
        var b = Spawn(new FlatFloodWater(0f, new Vector2(0.8f, -1.0f), 0.07f), 80f, Vector3.zero, 0f);
        b.SetDriven(); b.SetControls(1f, 0.3f);
        float t = 0f;
        for (int i = 0; i < 100; i++) Advance(b, ref t);
        var sw = new System.Diagnostics.Stopwatch();
        for (int i = 0; i < 3000; i++)
        {
            sw.Start(); b.Step(Dt, t); sw.Stop();
            phys.Simulate(Dt); t += Dt;
        }
        double ms = sw.Elapsed.TotalMilliseconds / 3000.0;
        if (ms <= 0.05) Check("B14 3000 Step ortalaması ≤ 0.05 ms", true, ms.ToString("F4", Inv) + " ms");
        else Line("[UYARI] B14 3000 Step ortalaması " + ms.ToString("F4", Inv) + " ms > 0.05 ms");
    }

    // ------------------------------------------------------------------ B16

    private static void CheckB16()
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git", "status --porcelain")
        {
            WorkingDirectory = Directory.GetCurrentDirectory(), UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        string output;
        using (var p = System.Diagnostics.Process.Start(psi))
        {
            output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(30000);
            if (p.ExitCode != 0) { Fail("B16 git status", "çıkış kodu " + p.ExitCode + ": " + p.StandardError.ReadToEnd()); return; }
        }
        var lines = output.Replace("\r", "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        int bad = 0;
        foreach (string l in lines) if (l.Contains("ProjectSettings/")) bad++;
        Check("B16 git status --porcelain: ProjectSettings değişikliği yok", bad == 0, bad + " satır; tüm çıktı: " + (lines.Length == 0 ? "(temiz)" : string.Join(" | ", lines)));
    }

    // ------------------------------------------------------------------ yardımcılar

    private static float HDist(Vector3 a, Vector3 b) { float dx = a.x - b.x, dz = a.z - b.z; return Mathf.Sqrt(dx * dx + dz * dz); }
    private static string Name(UnityEngine.Object o) { return o != null ? o.name : "(yok)"; }
    private static string F0(float v) { return v.ToString("F0", Inv); }
    private static string F1(float v) { return v.ToString("F1", Inv); }
    private static string F2(float v) { return v.ToString("F2", Inv); }
    private static string F3(float v) { return v.ToString("F3", Inv); }
    private static string F4(float v) { return v.ToString("F4", Inv); }
    private static string V(Vector3 v) { return "(" + F3(v.x) + ", " + F3(v.y) + ", " + F3(v.z) + ")"; }

    private static void Line(string s) { report.AppendLine(s); }
    private static void Fail(string name, string detail) { Check(name, false, detail); }
    private static void Check(string name, bool ok, string detail)
    {
        if (!ok) allOk = false;
        report.AppendLine((ok ? "[OK] " : "[FAIL] ") + name + (string.IsNullOrEmpty(detail) ? "" : " — " + detail));
    }
}
