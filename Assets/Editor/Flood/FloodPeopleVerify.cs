using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RescueFlood;
using SelVadisi;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Sel ilk dilimi P3 kabul testi: Sel Vadisi kişileri hareketli (taklit) botta oturabiliyor mu, çatıdan bota ve bottan Pad'e aktarılabiliyor mu.
// Batch: Unity.exe -batchmode -projectPath ... -executeMethod FloodPeopleVerify.Run -logFile <dosya>
// Rapor: Captures/Flood/floodpeople_report.txt, son satır FLOODPEOPLE VERIFY OK|FAILED. Sahne KAYDEDİLMEZ.
// Ölçümler sıra 1000'deki yardımcı bileşenin LateUpdate'inde alınır (PeopleAnimator 50'den sonra: o karenin son kemik pozu),
// ardından ana kamera bir RenderTexture'a çizdirilir (batchmode'da isVisible ancak böyle dolar; PeopleAnimator görünmeyeni canlandırmaz).

/// Her kare en sonda çağrılır: ölçüm + kamera çizimi.
[DefaultExecutionOrder(1000)]
public class FloodPeopleVerifyDriver : MonoBehaviour
{
    public Action onLate;
    private void LateUpdate() { if (onLate != null) onLate(); }
}

/// Kinematik taklit bot: yuvalar FloodBoatSpec'ten; hareket 6 m/s, yaw 20 °/s, roll/pitch/heave sinüsleri.
public class FloodPeopleVerifyMockBoat : MonoBehaviour, IFloodPassengerHost
{
    public Transform[] slots = new Transform[0];
    public float payload;
    public bool moving;
    public float speed = 6f, yawRate = 20f, rollAmp = 8f, pitchAmp = 5f, heaveAmp = 0.15f;
    private float yaw, tMove;
    private Vector3 flat;

    public Transform Root { get { return transform; } }
    public int PassengerSlotCount { get { return slots.Length; } }
    public Transform PassengerSlot(int i) { return i >= 0 && i < slots.Length ? slots[i] : null; }
    public float Payload { get { return payload; } set { payload = value; } }

    public void BuildSlots()
    {
        slots = new Transform[FloodBoatSpec.PassengerSlots];
        for (int i = 0; i < slots.Length; i++)
        {
            var s = new GameObject(FloodBoatSpec.SlotPrefix + i).transform;
            s.SetParent(transform, false);
            s.localPosition = FloodBoatSpec.SlotLocal[i];
            s.localRotation = Quaternion.Euler(0f, FloodBoatSpec.SlotYawDeg[i], 0f);
            slots[i] = s;
        }
    }

    public void Place(Vector3 xz, float yawDeg) { moving = false; flat = xz; yaw = yawDeg; Apply(0f, 0f, 0f); }
    public void StartMoving() { moving = true; tMove = Time.time; }
    public void Stop() { moving = false; Apply(0f, 0f, 0f); }

    private void Update()
    {
        if (!moving) return;
        float dt = Time.deltaTime, t = Time.time - tMove;
        yaw += yawRate * dt;
        flat += Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * (speed * dt);
        Apply(rollAmp * Mathf.Sin(2f * Mathf.PI * 1.3f * t), pitchAmp * Mathf.Sin(2f * Mathf.PI * 0.9f * t), heaveAmp * Mathf.Sin(2f * Mathf.PI * 0.7f * t));
    }

    private void Apply(float roll, float pitch, float heave)
    {
        transform.SetPositionAndRotation(
            new Vector3(flat.x, Valley.WaterLevel(flat.z) - FloodBoatSpec.DesignWaterlineY + heave, flat.z),
            Quaternion.Euler(pitch, yaw, roll));
    }
}

public static class FloodPeopleVerify
{
    private const string ScenePath = "Assets/SelVadisi/SelVadisi_BuyukHarita.unity";
    private const string OutDir = "Captures/Flood";
    private const string RoundKey = "FloodPeopleVerify.Round";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] Owned =
    {
        "Assets/Scripts/Flood/People/PeopleAnimatorRescue.cs", "Assets/Scripts/Flood/People/PeopleAnimatorRescue.cs.meta",
        "Assets/Scripts/Flood/People/FloodPassengers.cs", "Assets/Scripts/Flood/People/FloodPassengers.cs.meta",
        "Assets/Editor/Flood/FloodPeopleVerify.cs", "Assets/Editor/Flood/FloodPeopleVerify.cs.meta",
    };

    private static StringBuilder report;
    private static bool allOk, batch, running;
    private static int round;
    private static Vector3[] editPos;          // sahne dosyasındaki kök konumları (edit modunda okunur)

    // tur durumu
    private static IEnumerator script;
    private static FloodPeopleVerifyDriver driver;
    private static FloodPeopleVerifyMockBoat boat;
    private static FloodPassengers pax;
    private static PeopleAnimator anim;
    private static Camera cam;
    private static RenderTexture rt;
    private static int camMode;                // 0 bot, 1 nokta, 2 ters yön
    private static Vector3 camFrom, camLook;
    private static int prevTargetFps;
    private static readonly Dictionary<int, float> leftT = new Dictionary<int, float>(), boardT = new Dictionary<int, float>(), unloadT = new Dictionary<int, float>();
    private static int leftCount;
    private static readonly List<BabyTrack> babies = new List<BabyTrack>();

    private sealed class BabyTrack { public int idx; public Transform baby; public bool on; public int frames, active; }

    private sealed class Track
    {
        public int idx; public Person p; public int slot; public Transform slotT;
        public readonly List<Vector3> pel = new List<Vector3>(), fl = new List<Vector3>(), fr = new List<Vector3>();
        public int frames, vis, sit, noBlend, boundsOk; public bool nan; public float pelYMax = float.NegativeInfinity;
        public readonly Vector3[] bl = new Vector3[SVSkel.Count];   // bot yerel kemik konumları (o kare)
    }

    private sealed class Group { public int key; public readonly List<int> members = new List<int>(); public bool baby; }

    // ------------------------------------------------------------------ giriş

    [MenuItem("Rescue Team/Sel Vadisi/Kişiler Botta Doğrula")]
    public static void Menu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Sel Vadisi", "Doğrulama Play modunu kendisi başlatır; önce Play modundan çıkın.", "Tamam"); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Begin(false);
    }

    public static void Run() { Begin(true); }

    private static void Begin(bool isBatch)
    {
        report = new StringBuilder(); allOk = true; batch = isBatch; running = true;
        Line("FLOODPEOPLE VERIFY " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv));
        try
        {
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            var a = UnityEngine.Object.FindAnyObjectByType<PeopleAnimator>();
            Check("hazırlık: sahnede PeopleAnimator", a != null && a.people.Count > 0, a != null ? a.people.Count + " kişi" : "yok");
            if (a == null) { Finish(); return; }
            editPos = new Vector3[a.people.Count];
            for (int i = 0; i < editPos.Length; i++) editPos[i] = a.people[i] != null && a.people[i].root != null ? a.people[i].root.position : Vector3.zero;
        }
        catch (Exception e) { Fail("hazırlık: " + e); Finish(); return; }
        round = 1; SessionState.SetInt(RoundKey, round);
        EditorApplication.playModeStateChanged -= OnPlayMode;
        EditorApplication.playModeStateChanged += OnPlayMode;
        EditorApplication.EnterPlaymode();
    }

    private static void OnPlayMode(PlayModeStateChange change)
    {
        if (!running) return;
        if (change == PlayModeStateChange.EnteredPlayMode)
        {
            try
            {
                round = Mathf.Max(1, SessionState.GetInt(RoundKey, round));
                Line("---- Play turu " + round + " ----");
                prevTargetFps = Application.targetFrameRate;
                Application.targetFrameRate = 60;
                script = Script();
                driver = new GameObject("FloodPeopleVerify_Driver").AddComponent<FloodPeopleVerifyDriver>();
                driver.onLate = Step;
            }
            catch (Exception e) { Fail("play girişi: " + e); EndRound(true); }
        }
        else if (change == PlayModeStateChange.EnteredEditMode)
        {
            script = null; driver = null; boat = null; pax = null; anim = null; cam = null;
            if (rt != null) { UnityEngine.Object.DestroyImmediate(rt); rt = null; }
            if (round == 1 && allOkToContinue)
            {
                round = 2; SessionState.SetInt(RoundKey, round);
                EditorApplication.delayCall += () => EditorApplication.EnterPlaymode();
            }
            else Finish();
        }
    }

    private static bool allOkToContinue = true;   // tur 1 istisnayla kesildiyse tur 2 koşmaz

    private static void Step()
    {
        try
        {
            for (int i = 0; i < babies.Count; i++)
            {
                var b = babies[i];
                if (!b.on || b.baby == null) continue;
                b.frames++; if (b.baby.gameObject.activeSelf) b.active++;
            }
            if (script == null || !script.MoveNext()) { EndRound(false); return; }
            RenderCam();
        }
        catch (Exception e) { Fail("tur " + round + ": " + e); EndRound(true); }
    }

    private static void EndRound(bool aborted)
    {
        if (aborted) allOkToContinue = false;
        if (driver != null) driver.onLate = null;
        script = null;
        Application.targetFrameRate = prevTargetFps;
        EditorApplication.ExitPlaymode();
    }

    private static void Finish()
    {
        running = false;
        EditorApplication.playModeStateChanged -= OnPlayMode;
        SessionState.EraseInt(RoundKey);
        allOkToContinue = true;
        try { GitCheck(); } catch (Exception e) { Fail("git status: " + e.Message); }
        Line(allOk ? "FLOODPEOPLE VERIFY OK" : "FLOODPEOPLE VERIFY FAILED");
        Directory.CreateDirectory(OutDir);
        File.WriteAllText(Path.Combine(OutDir, "floodpeople_report.txt"), report.ToString());
        Debug.Log(report.ToString());
        if (batch) { bool ok = allOk; EditorApplication.delayCall += () => EditorApplication.Exit(ok ? 0 : 1); }
    }

    private static void GitCheck()
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git", "status --porcelain --untracked-files=all")
        {
            WorkingDirectory = Directory.GetCurrentDirectory(), RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        };
        using (var pr = System.Diagnostics.Process.Start(psi))
        {
            string o = pr.StandardOutput.ReadToEnd();
            pr.WaitForExit(20000);
            var foreign = new List<string>();
            foreach (var raw in o.Split('\n'))
            {
                string l = raw.TrimEnd('\r');
                if (l.Length < 4) continue;
                string path = l.Substring(3).Trim().Trim('"');
                if (!Owned.Contains(path)) foreign.Add(l.Trim());
            }
            Check("git status --porcelain yalnız sahip dosyalar", foreign.Count == 0, foreign.Count == 0 ? "" : string.Join(" | ", foreign.Take(8)));
        }
    }

    // ------------------------------------------------------------------ kamera

    private static void RenderCam()
    {
        if (cam == null || boat == null) return;
        Vector3 from, look;
        if (camMode == 0)
        {
            Vector3 f = boat.transform.forward; f.y = 0f; f = f.sqrMagnitude > 1e-6f ? f.normalized : Vector3.forward;
            from = boat.transform.position - f * 6.5f + Vector3.up * 4.7f;      // 8 m arka-yukarı
            look = boat.transform.position + Vector3.up * 0.4f;
        }
        else if (camMode == 1) { from = camFrom; look = camLook; }
        else { from = boat.transform.position + Vector3.up * 300f; look = from + Vector3.up * 100f + Vector3.forward; }
        cam.transform.position = from;
        cam.transform.LookAt(look);
        if (rt == null) rt = new RenderTexture(640, 360, 24, RenderTextureFormat.ARGB32);
        cam.targetTexture = rt;
        cam.Render();
        cam.targetTexture = null;
    }

    private static void LookAtPoint(Vector3 look, Vector3 from) { camMode = 1; camLook = look; camFrom = from; }

    private static bool HasGraphics { get { return SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null; } }

    private static void Capture(string name, Vector3 from, Vector3 look)
    {
        var big = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
        cam.transform.position = from; cam.transform.LookAt(look);
        cam.targetTexture = big; cam.Render(); cam.targetTexture = null;
        var prev = RenderTexture.active; RenderTexture.active = big;
        var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0); tex.Apply();
        RenderTexture.active = prev;
        Directory.CreateDirectory(OutDir);
        string path = OutDir + "/" + name + ".png";
        File.WriteAllBytes(path, tex.EncodeToPNG());
        UnityEngine.Object.Destroy(tex); big.Release(); UnityEngine.Object.Destroy(big);
        Line("  görüntü: " + path);
    }

    // ------------------------------------------------------------------ senaryo

    private static IEnumerator Wait(float seconds) { float t = Time.time + seconds; while (Time.time < t) yield return null; }

    private static IEnumerator Script()
    {
        // --- ilk kare: kurulum
        leftT.Clear(); boardT.Clear(); unloadT.Clear(); leftCount = 0; babies.Clear();
        foreach (string n in new[] { "Flood_Kurtarma", FloodBoatSpec.RootName })
        {
            var real = GameObject.Find(n);
            if (real != null) { real.SetActive(false); Line("  gerçek dilim nesnesi kapatıldı: " + n); }
        }
        anim = UnityEngine.Object.FindAnyObjectByType<PeopleAnimator>();
        cam = Camera.main;
        Check("K0 PeopleAnimator ve ana kamera", anim != null && cam != null, "");
        if (anim == null || cam == null) yield break;
        var orbit = cam.GetComponent<OrbitCamera>();
        if (orbit != null) orbit.enabled = false;
        var people = anim.people;

        // K8: kişiler sahne dosyasındaki yerlerinde başlar (yürüyenler hariç: şeritte kök her kare yazılır)
        {
            float worst = 0f; int cnt = 0; string who = "";
            for (int i = 0; i < people.Count && editPos != null && i < editPos.Length; i++)
            {
                var p = people[i];
                if (p == null || p.root == null || (p.lane != null && p.lane.Length > 1)) continue;
                float d = Vector3.Distance(p.root.position, editPos[i]); cnt++;
                if (d > worst) { worst = d; who = p.root.name; }
            }
            Check("K8 tur " + round + ": kişiler sahne dosyasındaki yerlerinde başlıyor", cnt > 0 && worst <= 1e-3f, cnt + " kişi, en büyük sapma " + F(worst, 4) + " m " + who);
        }

        // K1: grup seçimi
        var groups = new List<Group>(); var byKey = new Dictionary<int, Group>();
        for (int i = 0; i < people.Count; i++)
        {
            var p = people[i];
            if (p == null || p.root == null) continue;
            string[] parts = p.root.name.Split('_');
            if (parts.Length < 2 || parts[1] != "Roof") continue;
            int key = p.group >= 0 ? p.group : -1 - i;
            if (!byKey.TryGetValue(key, out var g)) { g = new Group { key = key }; byKey[key] = g; groups.Add(g); }
            g.members.Add(i);
            if (FloodPassengers.HasBaby(p)) g.baby = true;
        }
        Group A = groups.FirstOrDefault(g => g.members.Count >= 4 && !g.baby) ?? groups.FirstOrDefault(g => g.members.Count >= 4) ?? groups.OrderByDescending(g => g.members.Count).FirstOrDefault();
        Group B = groups.FirstOrDefault(g => g.baby && g != A);
        Check("K1 çatı grubu seçildi", A != null && A.members.Count >= 4, A != null ? GroupInfo(A) : "çatı grubu yok (" + groups.Count + " grup)");
        if (A == null) yield break;
        Line("  K1 bebekli grup (K9): " + (B != null ? GroupInfo(B) : (A.baby ? "seçilen grubun kendisi" : "yok")));

        // taklit bot
        boat = new GameObject("FloodPeopleVerify_TaklitBot").AddComponent<FloodPeopleVerifyMockBoat>();
        boat.BuildSlots();
        BuildVisual(boat.transform);
        pax = boat.gameObject.AddComponent<FloodPassengers>();
        pax.animator = anim; pax.Bind(boat);
        Check("K0 FloodPassengers taklit bota bağlandı", ReferenceEquals(pax.Host, boat) && pax.FreeSlots == 4 && pax.Count == 0 && !pax.Busy, "boş yuva " + pax.FreeSlots);
        pax.LeftRoof += i => { leftT[i] = Time.time; leftCount++; foreach (var b in babies) if (b.idx == i) b.on = true; };
        pax.Boarded += i => { boardT[i] = Time.time; };
        pax.Unloaded += i => { unloadT[i] = Time.time; foreach (var b in babies) if (b.idx == i) b.on = false; };
        for (int i = 0; i < people.Count; i++)
        {
            var p = people[i];
            if (p == null || p.props == null) continue;
            foreach (var pr in p.props) if (pr != null && pr.kind == PropKind.Baby && pr.t != null) babies.Add(new BabyTrack { idx = i, baby = pr.t });
        }

        PlaceNear(A); camMode = 0;
        { var e = Wait(0.5f); while (e.MoveNext()) yield return null; }

        // --- K2: yükleme
        var chosen = Choose(A, 4);
        var rest = A.members.Where(i => !chosen.Contains(i)).ToList();
        var tracks = new List<Track>();
        { var e = Board("K2", chosen, A.members, tracks); while (e.MoveNext()) yield return null; }
        if (tracks.Count == 0) { Fail("K2: bota binen yok, kalan ölçümler yapılamıyor"); yield break; }

        // --- K5: çatıda kalanlar (yüklemeden sonraki 2 sn; kamera çatıya bakar)
        bool k5Measured = false;
        if (round == 1)
        {
            if (rest.Count > 0) { k5Measured = true; var e = K5Window("K5 çatıda kalanlar (" + GroupName(A) + ")", rest, 2f); while (e.MoveNext()) yield return null; }
            else { Line("  K5: seçilen grubun tamamı bindi, çatıda kalan yok (aşağıda başka grupla ölçülür)"); var e = Wait(2f); while (e.MoveNext()) yield return null; }
        }
        else { var e = Wait(2f); while (e.MoveNext()) yield return null; }

        // --- K3 / K4: hareketli botta kararlılık ve geometri
        camMode = 0;
        Vector3 moor = FloodSliceLayout.MooringPoint();
        boat.Place(new Vector3(moor.x + 20f, 0f, moor.z), 90f);      // demirden +x yönüne, su üstünde
        boat.StartMoving();
        yield return null;
        float dur = round == 1 ? 60f : 20f;
        var k4 = new K4();
        {
            float t0 = Time.time; bool shot = false;
            while (Time.time - t0 < dur)
            {
                SampleK3(tracks); k4.Sample(boat.transform, tracks);
                if (round == 1 && !shot && Time.time - t0 > 10f)
                {
                    shot = true;
                    if (HasGraphics)
                    {
                        Transform b = boat.transform; Vector3 c = b.position + Vector3.up * 0.5f;
                        Capture("kisiler_botta_yan", c + b.right * 4.2f + Vector3.up * 1.6f + b.forward * 0.6f, c + b.forward * 0.6f);
                        Capture("kisiler_botta_ust", c + Vector3.up * 5.5f - b.forward * 0.3f, c + b.forward * 0.5f);
                        Capture("kisiler_botta_arka", c - b.forward * 4.5f + Vector3.up * 2.2f, c + b.forward * 0.8f);
                    }
                    else Line("  K7 görüntü: grafik aygıtı yok, atlandı");
                }
                yield return null;
            }
        }
        ReportK3("K3 tur " + round + " (" + F(dur, 0) + " sn hareket)", tracks);
        bool k4Ok = k4.Report("K4 tur " + round, tracks);

        if (round == 2) { boat.Stop(); yield break; }

        // --- K4 tutmadıysa: yerel yuva tablosuyla yeniden ölç (öneri)
        if (!k4Ok) { var e = Suggest(tracks); while (e.MoveNext()) yield return null; }

        // --- K10: görünmezken anında poz
        {
            camMode = 2;
            int guard = 0;
            while (tracks.Any(t => t.p.smr != null && t.p.smr.isVisible) && guard++ < 90) yield return null;
            bool hidden = !tracks.Any(t => t.p.smr != null && t.p.smr.isVisible);
            var sb = new StringBuilder(); bool ok = hidden;
            foreach (var t in tracks)
            {
                anim.RestartPerson(t.idx, Beh.Stand);
                float yStand = t.slotT.InverseTransformPoint(t.p.bones[SVSkel.Pelvis].position).y;
                anim.RestartPerson(t.idx, Beh.Sit);
                float ySit = t.slotT.InverseTransformPoint(t.p.bones[SVSkel.Pelvis].position).y;
                if (!(ySit < 0.70f) || anim.CurrentBehaviour(t.idx) != Beh.Sit) ok = false;
                sb.Append(t.p.root.name + " ayakta " + F(yStand, 3) + " → otur " + F(ySit, 3) + "; ");
            }
            Check("K10 görünmezken RestartPerson(Sit) aynı karede pozu yazar (Pelvis yuva-yerel y < 0.70)", ok, (hidden ? "isVisible false" : "ÖN KOŞUL: kişi hâlâ görünür (Scene görünümü açık olabilir)") + "; " + sb);
            camMode = 0;
            yield return null;
        }

        // --- K6: indirme (demir noktasında, sonra 6 m açıkta)
        boat.Stop();
        { var e = UnloadCase("K6 demir noktasında", tracks, moor, 0); while (e.MoveNext()) yield return null; }
        {
            // yeniden bindir (Pad'den bota), bot demirden 6 m açığa
            boat.Place(new Vector3(moor.x, 0f, moor.z), FloodSliceLayout.MooringYawDeg);
            camMode = 0;
            var tracks2 = new List<Track>();
            var e = Board("K6b yeniden yükleme (Pad'den)", chosen, null, tracks2); while (e.MoveNext()) yield return null;
            e = UnloadCase("K6b demirden 6 m açıkta", tracks2, moor + new Vector3(6f, 0f, 0f), 0); while (e.MoveNext()) yield return null;
        }

        // --- K9: bebek
        if (B != null)
        {
            var mothers = B.members.Where(i => FloodPassengers.HasBaby(people[i])).ToList();
            int mother = mothers[0];
            PlaceNear(B);
            Vector3 cB = Centroid(B.members);
            LookAtPoint(cB + Vector3.up * 1f, boat.transform.position + Vector3.up * (cB.y - boat.transform.position.y + 3f));
            { var e = Wait(0.5f); while (e.MoveNext()) yield return null; }
            pax.SanitizeGroup(B.members);
            int fr = 0, good = 0, babyOn = 0; float tEnd = Time.time + 1.5f;
            var bt = babies.First(b => b.idx == mother);
            while (Time.time < tEnd)
            {
                var pm = people[mother]; fr++;
                Beh cb = anim.CurrentBehaviour(mother);
                if (pm.pool.Length == 2 && pm.pool[0] == Beh.HoldBaby && pm.pool[1] == Beh.WaveOne && (cb == Beh.HoldBaby || cb == Beh.WaveOne)) good++;
                if (bt.baby.gameObject.activeSelf) babyOn++;
                yield return null;
            }
            Check("K9 çatıda kalan bebekli Anne: havuz {HoldBaby, WaveOne}, bebek görünür", fr > 0 && good == fr && babyOn == fr,
                people[mother].root.name + " havuz [" + string.Join(",", people[mother].pool) + "], " + good + "/" + fr + " kare, bebek " + babyOn + "/" + fr);

            var chosenB = new List<int> { mother };
            foreach (int i in B.members) if (i != mother && chosenB.Count < 4) chosenB.Add(i);
            var restB = B.members.Where(i => !chosenB.Contains(i)).ToList();
            camMode = 0;
            var tracksB = new List<Track>();
            { var e = Board("K9 bebekli grup yükleme", chosenB, B.members, tracksB); while (e.MoveNext()) yield return null; }
            if (!k5Measured && restB.Count > 0) { k5Measured = true; var e = K5Window("K5 çatıda kalanlar (" + GroupName(B) + ")", restB, 2f); while (e.MoveNext()) yield return null; }
            camMode = 0;
            boat.Place(new Vector3(moor.x + 20f, 0f, moor.z), 90f); boat.StartMoving();
            yield return null;
            var k4b = new K4();
            { float t0 = Time.time; while (Time.time - t0 < 10f) { SampleK3(tracksB); k4b.Sample(boat.transform, tracksB); yield return null; } }
            ReportK3("K9 bebekli grup, 10 sn hareket (K3 ölçütleri)", tracksB);
            k4b.Report("K9 bebekli grup (K4 ölçütleri)", tracksB);
            if (HasGraphics)
            {
                Transform b = boat.transform; Vector3 c = b.position + Vector3.up * 0.5f;
                Capture("kisiler_botta_bebek", c + b.right * 3.2f + Vector3.up * 2.0f + b.forward * 1.5f, c + b.forward * 0.6f);
            }
            boat.Stop();
            { var e = UnloadCase("K9 bebekli grup indirme", tracksB, moor, 4); while (e.MoveNext()) yield return null; }
            Check("K9 taşınan bebekli Anne'nin Baby prop'u yolculuk boyunca etkin (çatıdan ayrılış → Pad'e iniş)", bt.frames > 0 && bt.active == bt.frames,
                bt.active + " / " + bt.frames + " kare; indikten sonra " + (bt.baby.gameObject.activeSelf ? "etkin" : "KAPALI") + ", davranış " + anim.CurrentBehaviour(mother));
        }
        else if (A.baby)
        {
            var bt = babies.FirstOrDefault(b => chosen.Contains(b.idx));
            Check("K9 taşınan bebekli Anne'nin Baby prop'u yolculuk boyunca etkin", bt != null && bt.frames > 0 && bt.active == bt.frames, bt != null ? bt.active + " / " + bt.frames + " kare" : "anne seçilmedi");
        }
        else Line("  K9 atlandı: sahnede bebekli çatı grubu yok");

        // --- K5 yedeği: hiçbir grupta çatıda kalan olmadıysa başka bir çatı grubunda yalnız SanitizeGroup
        if (!k5Measured)
        {
            Group C = groups.FirstOrDefault(g => g != A && g != B && g.members.Count >= 2 && g.members.Any(i => people[i].partner >= 0)) ?? groups.FirstOrDefault(g => g != A && g != B && g.members.Count >= 2);
            if (C != null)
            {
                pax.SanitizeGroup(C.members);
                var e = K5Window("K5 (binen yok, yalnız SanitizeGroup: " + GroupName(C) + ")", C.members, 2f); while (e.MoveNext()) yield return null;
            }
            else Fail("K5 ölçülemedi: çatıda kalan kişi yok ve yedek grup bulunamadı");
        }
    }

    // ------------------------------------------------------------------ adımlar

    private static IEnumerator Board(string label, List<int> persons, List<int> sanitize, List<Track> tracks)
    {
        var people = anim.people;
        foreach (int i in persons) { leftT.Remove(i); boardT.Remove(i); }
        int left0 = leftCount;
        float t0 = Time.time;
        int accepted = pax.BeginBoard(persons);
        if (sanitize != null) pax.SanitizeGroup(sanitize);
        float limit = persons.Count * pax.boardInterval + 2.5f;
        while (pax.Count < accepted && Time.time - t0 < limit + 2f) yield return null;
        float took = Time.time - t0;
        Check(label + ": " + persons.Count + " kişi ≤ " + F(limit, 1) + " sn içinde botta", accepted == persons.Count && pax.Count == persons.Count && took <= limit && !pax.Busy,
            "kabul " + accepted + ", Count " + pax.Count + ", süre " + F(took, 2) + " sn, boş yuva " + pax.FreeSlots);
        bool seatOk = true, flightOk = true; float worstPos = 0f, worstAng = 0f, fMin = float.PositiveInfinity, fMax = 0f; var seats = new StringBuilder();
        foreach (int i in persons)
        {
            var p = people[i]; int slot = -1;
            for (int s = 0; s < boat.PassengerSlotCount; s++) if (p.root.parent == boat.PassengerSlot(s)) slot = s;
            if (slot < 0) { seatOk = false; seats.Append(p.root.name + " YUVADA DEĞİL; "); continue; }
            float lp = p.root.localPosition.magnitude, la = Quaternion.Angle(p.root.localRotation, Quaternion.identity);
            worstPos = Mathf.Max(worstPos, lp); worstAng = Mathf.Max(worstAng, la);
            if (lp > 1e-4f || la > 0.01f) seatOk = false;
            seats.Append(p.root.name + "(" + p.role + ", s " + F(p.s, 2) + ")→yuva " + slot + "; ");
            tracks.Add(new Track { idx = i, p = p, slot = slot, slotT = boat.PassengerSlot(slot) });
            if (leftT.TryGetValue(i, out float a) && boardT.TryGetValue(i, out float b)) { float d = b - a; fMin = Mathf.Min(fMin, d); fMax = Mathf.Max(fMax, d); if (d < 1.0f || d > 2.5f) flightOk = false; }
            else flightOk = false;
        }
        Check(label + ": kökler yuvaya bağlı (yerel konum ≤ 1e-4, açı ≤ 0.01°)", seatOk, "en kötü " + F(worstPos, 6) + " m, " + F(worstAng, 4) + "°; " + seats);
        Check(label + ": her uçuş 1.0..2.5 sn, LeftRoof " + persons.Count + " kez", flightOk && leftCount - left0 == persons.Count,
            "uçuş " + F(fMin, 2) + ".." + F(fMax, 2) + " sn, LeftRoof " + (leftCount - left0) + ", Payload " + F(boat.payload, 0) + " kg");
    }

    private static IEnumerator K5Window(string label, List<int> who, float seconds)
    {
        var people = anim.people;
        Vector3 c = Centroid(who);
        Vector3 d = boat.transform.position - c; d.y = 0f; d = d.sqrMagnitude > 0.01f ? d.normalized : Vector3.forward;
        LookAtPoint(c + Vector3.up * 1f, c + d * 7.4f + Vector3.up * 3.2f);
        { var e = Wait(0.3f); while (e.MoveNext()) yield return null; }
        int frames = 0, vis = 0, visTotal = 0; float handMax = 0f; bool behOk = true, partnerOk = true; string bad = "";
        float tEnd = Time.time + seconds;
        while (Time.time < tEnd)
        {
            frames++;
            foreach (int i in who)
            {
                var p = people[i]; visTotal++;
                if (p.smr == null || p.smr.isVisible) vis++;
                float h = Mathf.Max(Vector3.Distance(p.bones[SVSkel.HandL].position, p.root.position), Vector3.Distance(p.bones[SVSkel.HandR].position, p.root.position)) ;
                if (h > handMax) handMax = h;
                Beh b = anim.CurrentBehaviour(i);
                bool baby = FloodPassengers.HasBaby(p);
                bool ok = baby ? (b == Beh.HoldBaby || b == Beh.WaveOne) : (b == Beh.Stand || b == Beh.WaveBoth || b == Beh.WaveOne);
                if (!ok) { behOk = false; bad = p.root.name + " " + b; }
                if (p.partner != -1 || p.adultInPair) partnerOk = false;
            }
            yield return null;
        }
        float ratio = visTotal > 0 ? vis / (float)visTotal : 0f;
        Check(label + ": görünürlük ön koşulu ≥ %90", ratio >= 0.90f, who.Count + " kişi, " + frames + " kare, isVisible %" + F(ratio * 100f, 1));
        Check(label + ": eller kökten ≤ 1.2 m, davranış havuzda, partner −1", handMax <= 1.2f && behOk && partnerOk && frames > 0,
            "en uzak el " + F(handMax, 3) + " m, davranış " + (behOk ? "uygun" : "UYGUNSUZ " + bad) + ", partner " + (partnerOk ? "−1" : "DOLU"));
    }

    private static IEnumerator UnloadCase(string label, List<Track> tracks, Vector3 boatAt, int dropBase)
    {
        var people = anim.people;
        boat.Place(new Vector3(boatAt.x, 0f, boatAt.z), FloodSliceLayout.MooringYawDeg);
        camMode = 0;
        var drops = new List<Transform>();
        var holder = new GameObject("FloodPeopleVerify_Indirme_" + Time.frameCount).transform;
        for (int k = 0; k < tracks.Count; k++)
        {
            var d = new GameObject("Indirme_" + (dropBase + k)).transform;
            d.SetParent(holder, false);
            d.position = FloodSliceLayout.DropPointBase(dropBase + k);
            d.rotation = Quaternion.Euler(0f, 90f, 0f);     // yüzü suya
            drops.Add(d);
        }
        { var e = Wait(0.3f); while (e.MoveNext()) yield return null; }
        var order = pax.AboardIndices.ToList();
        foreach (int i in order) unloadT.Remove(i);
        float t0 = Time.time;
        int accepted = pax.BeginUnload(drops);
        float limit = tracks.Count * pax.unloadInterval + 3f;
        float clearMin = float.PositiveInfinity; string clearWho = ""; int flightFrames = 0;
        while (pax.Count > 0 && Time.time - t0 < limit + 2f)
        {
            for (int k = 0; k < order.Count && k < drops.Count; k++)
            {
                var p = people[order[k]];
                if (p.root.parent != null || unloadT.ContainsKey(order[k])) continue;      // henüz kalkmadı ya da indi
                Vector3 r = p.root.position;
                if (Vector3.Distance(r, drops[k].position) < 0.10f) continue;               // iniş anı (kök hedef zemine değer)
                float cl = r.y - Valley.TerrainHeight(r.x, r.z); flightFrames++;
                if (cl < clearMin) { clearMin = cl; clearWho = p.root.name + " x " + F(r.x - Valley.PadEdgeX, 2) + " (PadEdgeX'e göre)"; }
            }
            yield return null;
        }
        float took = Time.time - t0;
        Check(label + ": " + tracks.Count + " kişi ≤ " + F(limit, 1) + " sn içinde indi, Payload 0", accepted == tracks.Count && pax.Count == 0 && took <= limit && boat.payload == 0f,
            "kabul " + accepted + ", Count " + pax.Count + ", süre " + F(took, 2) + " sn, Payload " + F(boat.payload, 3) + ", boş yuva " + pax.FreeSlots);
        Check(label + ": uçuşta kök y ≥ zemin + 0.05 (hedefe 0.10 m'den yakın iniş kareleri hariç)", flightFrames > 0 && clearMin >= 0.05f,
            "en küçük yer açıklığı " + F(clearMin, 3) + " m (" + clearWho + "), " + flightFrames + " kare");
        float worst = 0f; bool parentOk = pax.deliveredParent != null;
        for (int k = 0; k < order.Count && k < drops.Count; k++)
        {
            var p = people[order[k]];
            worst = Mathf.Max(worst, Vector3.Distance(p.root.position, drops[k].position));
            if (p.root.parent != pax.deliveredParent) parentOk = false;
        }
        Check(label + ": kökler indirme noktalarında (≤ 0.05 m), parent " + FloodPassengers.DeliveredRootName, worst <= 0.05f && parentOk && order.Count == tracks.Count,
            "en büyük uzaklık " + F(worst, 4) + " m, parent " + (parentOk ? "doğru" : "YANLIŞ"));
        Vector3 c = Vector3.zero; foreach (var d in drops) c += d.position; c /= Mathf.Max(1, drops.Count);
        LookAtPoint(c + Vector3.up * 0.6f, c + new Vector3(6.5f, 4.0f, -2.5f));
        { var e = Wait(2f); while (e.MoveNext()) yield return null; }
        float fMin = float.PositiveInfinity, fMax = float.NegativeInfinity; bool behOk = true; var behs = new StringBuilder(); int vis = 0;
        foreach (int i in order)
        {
            var p = people[i];
            foreach (int bone in new[] { SVSkel.FootL, SVSkel.FootR })
            {
                Vector3 f = p.bones[bone].position; float h = f.y - Valley.TerrainHeight(f.x, f.z);
                fMin = Mathf.Min(fMin, h); fMax = Mathf.Max(fMax, h);
            }
            Beh b = anim.CurrentBehaviour(i);
            bool baby = FloodPassengers.HasBaby(p);
            if (!(b == Beh.Sit || b == Beh.Shiver || b == Beh.Stand || (baby && b == Beh.HoldBaby))) behOk = false;
            behs.Append(b + " ");
            if (p.smr == null || p.smr.isVisible) vis++;
        }
        Check(label + ": 2 sn sonra ayak kemiği y − zemin ∈ [−0.05, 0.15], davranış ∈ {Sit, Shiver, Stand}", fMin >= -0.05f && fMax <= 0.15f && behOk,
            "ayak " + F(fMin, 3) + ".." + F(fMax, 3) + " m, davranış " + behs + ", görünür " + vis + "/" + order.Count);
    }

    // ------------------------------------------------------------------ K3

    private static void SampleK3(List<Track> tracks)
    {
        foreach (var t in tracks)
        {
            var p = t.p; t.frames++;
            if (p.smr == null || p.smr.isVisible) t.vis++;
            Vector3 pel = t.slotT.InverseTransformPoint(p.bones[SVSkel.Pelvis].position);
            t.pel.Add(pel); t.pelYMax = Mathf.Max(t.pelYMax, pel.y);
            t.fl.Add(t.slotT.InverseTransformPoint(p.bones[SVSkel.FootL].position));
            t.fr.Add(t.slotT.InverseTransformPoint(p.bones[SVSkel.FootR].position));
            if (anim.CurrentBehaviour(t.idx) == Beh.Sit) t.sit++;
            if (!anim.IsBlending(t.idx)) t.noBlend++;
            for (int b = 0; b < SVSkel.Count; b++)
            {
                var bt = p.bones[b];
                if (bt == null) continue;
                Vector3 w = bt.position; Quaternion q = bt.localRotation;
                if (float.IsNaN(w.x + w.y + w.z) || float.IsInfinity(w.x + w.y + w.z) || float.IsNaN(q.x + q.y + q.z + q.w)) t.nan = true;
            }
            if (p.smr != null && p.smr.bounds.Contains(p.bones[SVSkel.Pelvis].position)) t.boundsOk++;
        }
    }

    private static float MaxDev(List<Vector3> s)
    {
        if (s.Count == 0) return float.PositiveInfinity;
        Vector3 m = Vector3.zero; foreach (var v in s) m += v; m /= s.Count;
        float w = 0f; foreach (var v in s) w = Mathf.Max(w, Vector3.Distance(v, m));
        return w;
    }

    private static void ReportK3(string label, List<Track> tracks)
    {
        float visMin = 1f, pelDev = 0f, footDev = 0f, sitMin = 1f, blendMin = 1f, pelY = float.NegativeInfinity; bool nan = false, bounds = true; int frames = 0;
        foreach (var t in tracks)
        {
            float n = Mathf.Max(1, t.frames); frames = Mathf.Max(frames, t.frames);
            float vis = t.vis / n, pd = MaxDev(t.pel), fd = Mathf.Max(MaxDev(t.fl), MaxDev(t.fr));
            visMin = Mathf.Min(visMin, vis); pelDev = Mathf.Max(pelDev, pd); footDev = Mathf.Max(footDev, fd);
            sitMin = Mathf.Min(sitMin, t.sit / n); blendMin = Mathf.Min(blendMin, t.noBlend / n); pelY = Mathf.Max(pelY, t.pelYMax);
            if (t.nan) nan = true; if (t.boundsOk != t.frames) bounds = false;
            Line("    " + t.p.root.name + " (" + t.p.role + ", yuva " + t.slot + "): isVisible %" + F(vis * 100f, 1) + ", Pelvis sapma " + F(pd, 4) + " m, Ayak sapma " + F(fd, 4) + " m, Pelvis y en çok " + F(t.pelYMax, 3) +
                 ", Sit %" + F(100f * t.sit / n, 1) + ", karışımsız %" + F(100f * t.noBlend / n, 1) + ", bounds " + t.boundsOk + "/" + t.frames + (t.nan ? ", NaN!" : ""));
            t.pel.Clear(); t.fl.Clear(); t.fr.Clear(); t.frames = t.vis = t.sit = t.noBlend = t.boundsOk = 0; t.nan = false; t.pelYMax = float.NegativeInfinity;
        }
        Check(label + ": ön koşul görünürlük (isVisible ≥ %90, her kişi)", frames > 0 && visMin >= 0.90f, frames + " kare, en düşük %" + F(visMin * 100f, 1));
        Check(label + ": ön koşul Pelvis yuva-yerel y < 0.70", frames > 0 && pelY < 0.70f, "en yüksek " + F(pelY, 3) + " m");
        Check(label + ": Pelvis yuva-yerel sapma ≤ 0.05 m", pelDev <= 0.05f, "en kötü " + F(pelDev, 4) + " m");
        Check(label + ": FootL/FootR yuva-yerel sapma ≤ 0.06 m", footDev <= 0.06f, "en kötü " + F(footDev, 4) + " m");
        Check(label + ": davranış Sit ≥ %99, karışım yok ≥ %99", sitMin >= 0.99f && blendMin >= 0.99f, "Sit %" + F(sitMin * 100f, 1) + ", karışımsız %" + F(blendMin * 100f, 1));
        Check(label + ": NaN yok, smr.bounds Pelvis'i içeriyor", !nan && bounds, (nan ? "NaN VAR" : "NaN yok") + ", bounds " + (bounds ? "tamam" : "DIŞARIDA"));
    }

    // ------------------------------------------------------------------ K4

    private sealed class K4
    {
        public float benchMin = float.PositiveInfinity, benchMax = float.NegativeInfinity, floorMin = float.PositiveInfinity, floorMax = float.NegativeInfinity;
        public float footMin = float.PositiveInfinity, footMax = float.NegativeInfinity, xExcess = float.NegativeInfinity, zMin = float.PositiveInfinity, zMax = float.NegativeInfinity, pairMin = float.PositiveInfinity;
        public string benchWho = "", floorWho = "", footMinWho = "", footMaxWho = "", xWho = "", zWho = "", pairWho = "";
        public int frames;
        public float pairTarget = 0.10f;   // öneri aramasında şimşek irkilmesi payıyla 0.14
        /// Oturaktaki iki komşunun yanal iç içe geçmesi (m): soldakinin en sağ kemiği − sağdakinin en sol kemiği. > 0: kollar birbirinin içinden geçiyor.
        public float benchOverlap = float.NegativeInfinity;

        public void Sample(Transform boatT, List<Track> tracks)
        {
            frames++;
            foreach (var t in tracks)
            {
                var p = t.p;
                for (int b = 0; b < SVSkel.Count; b++)
                {
                    if (p.bones[b] == null) { t.bl[b] = new Vector3(float.NaN, 0f, 0f); continue; }
                    Vector3 l = boatT.InverseTransformPoint(p.bones[b].position); t.bl[b] = l;
                    float ex = Mathf.Abs(l.x) - (FloodBoatSpec.InteriorHalfWidthAt(l.z) + 0.05f);
                    if (ex > xExcess) { xExcess = ex; xWho = p.root.name + "/" + SVSkel.Names[b] + " x " + F(l.x, 3) + " z " + F(l.z, 3); }
                    if (l.z < zMin) { zMin = l.z; if (l.z < FloodBoatSpec.InteriorZMin) zWho = p.root.name + "/" + SVSkel.Names[b]; }
                    if (l.z > zMax) { zMax = l.z; if (l.z > FloodBoatSpec.InteriorZMax) zWho = p.root.name + "/" + SVSkel.Names[b]; }
                }
                Vector3 pel = t.bl[SVSkel.Pelvis];
                bool bench = t.slot < FloodBoatSpec.SlotOnBench.Length && FloodBoatSpec.SlotOnBench[t.slot];
                if (bench)
                {
                    float v = pel.y - FloodBoatSpec.SeatTopY;
                    if (v < benchMin) { benchMin = v; benchWho = p.root.name; }
                    if (v > benchMax) benchMax = v;
                }
                else
                {
                    float v = pel.y - FloodBoatSpec.DeckYAt(pel.z);
                    if (v < floorMin) { floorMin = v; floorWho = p.root.name; }
                    if (v > floorMax) floorMax = v;
                }
                foreach (int fb in new[] { SVSkel.FootL, SVSkel.FootR })
                {
                    Vector3 f = t.bl[fb]; float v = f.y - FloodBoatSpec.DeckYAt(f.z);
                    if (v < footMin) { footMin = v; footMinWho = p.root.name + " yuva " + t.slot + " z " + F(f.z, 3); }
                    if (v > footMax) { footMax = v; footMaxWho = p.root.name + " yuva " + t.slot + " z " + F(f.z, 3); }
                }
            }
            for (int a = 0; a < tracks.Count; a++)
                for (int c = 0; c < tracks.Count; c++)
                {
                    if (a == c || tracks[a].slot != 0 || tracks[c].slot != 1) continue;
                    float maxL = float.NegativeInfinity, minR = float.PositiveInfinity;
                    for (int i = 0; i < SVSkel.Count; i++)
                    {
                        if (!float.IsNaN(tracks[a].bl[i].x)) maxL = Mathf.Max(maxL, tracks[a].bl[i].x);
                        if (!float.IsNaN(tracks[c].bl[i].x)) minR = Mathf.Min(minR, tracks[c].bl[i].x);
                    }
                    benchOverlap = Mathf.Max(benchOverlap, maxL - minR);
                }
            for (int a = 0; a < tracks.Count; a++)
                for (int c = a + 1; c < tracks.Count; c++)
                {
                    var A = tracks[a].bl; var C = tracks[c].bl;
                    for (int i = 0; i < SVSkel.Count; i++)
                    {
                        if (float.IsNaN(A[i].x)) continue;
                        for (int j = 0; j < SVSkel.Count; j++)
                        {
                            if (float.IsNaN(C[j].x)) continue;
                            float d2 = (A[i] - C[j]).sqrMagnitude;
                            if (d2 < pairMin * pairMin)
                            {
                                pairMin = Mathf.Sqrt(d2);
                                pairWho = tracks[a].p.root.name + "/" + SVSkel.Names[i] + " (yuva " + tracks[a].slot + ") ↔ " + tracks[c].p.root.name + "/" + SVSkel.Names[j] + " (yuva " + tracks[c].slot + ")";
                            }
                        }
                    }
                }
        }

        public bool BenchOk { get { return float.IsInfinity(benchMin) || (benchMin >= 0f && benchMax <= 0.30f); } }
        public bool FloorOk { get { return float.IsInfinity(floorMin) || (floorMin >= 0f && floorMax <= 0.35f); } }
        public bool FootOk { get { return footMin >= -0.01f && footMax <= 0.20f; } }
        public bool InsideOk { get { return xExcess <= 0f && zMin >= FloodBoatSpec.InteriorZMin && zMax <= FloodBoatSpec.InteriorZMax; } }
        public bool PairOk { get { return pairMin >= 0.10f; } }
        public bool Ok { get { return frames > 0 && BenchOk && FloorOk && FootOk && InsideOk && PairOk; } }

        /// Toplam ihlal (m): öneri aramasında küçük olan iyi.
        public float Score
        {
            get
            {
                float s = 0f;
                if (!float.IsInfinity(benchMin)) s += Mathf.Max(0f, -benchMin) + Mathf.Max(0f, benchMax - 0.30f);
                if (!float.IsInfinity(floorMin)) s += Mathf.Max(0f, -floorMin) + Mathf.Max(0f, floorMax - 0.35f);
                s += Mathf.Max(0f, -0.01f - footMin) + Mathf.Max(0f, footMax - 0.20f);
                s += Mathf.Max(0f, xExcess) + Mathf.Max(0f, FloodBoatSpec.InteriorZMin - zMin) + Mathf.Max(0f, zMax - FloodBoatSpec.InteriorZMax);
                s += Mathf.Max(0f, pairTarget - pairMin);
                if (!float.IsInfinity(benchOverlap)) s += Mathf.Max(0f, benchOverlap);
                return s;
            }
        }

        public string Summary()
        {
            return "oturak Pelvis−SeatTop " + (float.IsInfinity(benchMin) ? "-" : F(benchMin, 3) + ".." + F(benchMax, 3)) +
                   ", zemin Pelvis−Deck " + (float.IsInfinity(floorMin) ? "-" : F(floorMin, 3) + ".." + F(floorMax, 3)) +
                   ", Ayak−Deck " + F(footMin, 3) + ".." + F(footMax, 3) + ", |x| taşma " + F(xExcess, 3) + ", z " + F(zMin, 3) + ".." + F(zMax, 3) + ", kişiler arası en küçük " + F(pairMin, 3) +
                   ", oturak yanal iç içe geçme " + (float.IsInfinity(benchOverlap) ? "-" : F(benchOverlap, 3));
        }

        public bool Report(string label, List<Track> tracks)
        {
            Check(label + ": oturak yuvası Pelvis y − SeatTopY ∈ [0, 0.30]", frames > 0 && BenchOk, float.IsInfinity(benchMin) ? "oturakta kişi yok" : F(benchMin, 3) + ".." + F(benchMax, 3) + " m (" + benchWho + ")");
            Check(label + ": zemin yuvası Pelvis y − DeckYAt(z) ∈ [0, 0.35]", frames > 0 && FloorOk, float.IsInfinity(floorMin) ? "zeminde kişi yok" : F(floorMin, 3) + ".." + F(floorMax, 3) + " m (" + floorWho + ")");
            Check(label + ": FootL/FootR y − DeckYAt(z) ∈ [−0.01, 0.20]", frames > 0 && FootOk, F(footMin, 3) + " (" + footMinWho + ") .. " + F(footMax, 3) + " (" + footMaxWho + ")");
            Check(label + ": 38 kemik iç sınırda (|x| ≤ yarı genişlik + 0.05, z ∈ [−1.80, 1.80])", frames > 0 && InsideOk,
                "|x| taşma en çok " + F(xExcess, 3) + " m (" + xWho + "), z " + F(zMin, 3) + ".." + F(zMax, 3) + (zWho.Length > 0 ? " (" + zWho + ")" : ""));
            Check(label + ": farklı kişilerin kemik pivotları arası ≥ 0.10 m", frames > 0 && PairOk, "en küçük " + F(pairMin, 3) + " m: " + pairWho);
            if (!float.IsInfinity(benchOverlap))
                Line("  " + label + " (bilgi): oturaktaki iki komşunun yanal iç içe geçmesi " + F(benchOverlap, 3) + " m (> 0: kollar birbirinin içinden geçiyor; pivot uzaklığı ölçütü bunu tek başına yakalamaz)");
            return Ok;
        }
    }

    // K4 tutmadı: yuva tablosunu yerelde tara (poz kök uzayında, tek kare yeter), en az ihlalli tabloyu 5 sn hareketle yeniden ölç.
    private static IEnumerator Suggest(List<Track> tracks)
    {
        var orig = new Vector3[boat.slots.Length];
        for (int s = 0; s < orig.Length; s++) orig[s] = boat.slots[s].localPosition;
        float[] bx = { 0.27f, 0.25f, 0.23f, 0.30f, 0.33f, 0.36f, 0.39f }, bz = { 0.45f, 0.40f, 0.35f, 0.50f };
        float[] fx = { 0.24f, 0.22f, 0.20f, 0.26f, 0.28f }, fy = { 0.19f, 0.20f, 0.22f, 0.24f }, fz = { 1.30f, 1.25f, 1.20f, 1.15f, 1.35f };
        // Geçme koşulu: K4 ölçütleri (kişiler arası 0.14: şimşek irkilmesi payı) + oturakta yanal iç içe geçme ≤ 0 (pivot uzaklığı, birbirinin içinden geçmiş kolları geçirebiliyor).
        int[] styles = { 2, 1, 4, 5 };
        string[] styleName = { "", "1 dirsekler dizde", "2 eller uylukta", "3 çay", "4 battaniye göğüste", "5 sallanma (kollar serbest)" };
        foreach (int style in styles)
        {
            Vector3[] best = null; float bestScore = float.PositiveInfinity, bestMove = float.PositiveInfinity; int tried = 0, passing = 0;
            foreach (float x0 in bx) foreach (float z0 in bz) foreach (float x1 in fx) foreach (float y1 in fy) foreach (float z1 in fz)
            {
                var cand = new[] { new Vector3(-x0, FloodBoatSpec.DeckMidY, z0), new Vector3(x0, FloodBoatSpec.DeckMidY, z0), new Vector3(-x1, y1, z1), new Vector3(x1, y1, z1) };
                ApplyTable(cand, tracks, style);
                var k = new K4 { pairTarget = 0.14f }; k.Sample(boat.transform, tracks); tried++;
                float move = 0f; for (int s = 0; s < 4; s++) move += Vector3.Distance(cand[s], orig[s]);
                float sc = k.Score; if (k.Ok && sc <= 0f) passing++;
                if (sc < bestScore - 1e-5f || (Mathf.Abs(sc - bestScore) <= 1e-5f && move < bestMove)) { bestScore = sc; bestMove = move; best = cand; }
            }
            ApplyTable(best, tracks, style);
            var k5 = new K4 { pairTarget = 0.14f }; float t0 = Time.time;
            yield return null;
            while (Time.time - t0 < 5f) { k5.Sample(boat.transform, tracks); yield return null; }
            bool pass = k5.Ok && k5.Score <= 0f;
            string tbl = string.Join(", ", best.Select(v => "(" + F(v.x, 2) + ", " + F(v.y, 3) + ", " + F(v.z, 2) + ")"));
            Line("  K4 öneri taraması, oturak sitStyle " + styleName[style] + ": " + tried + " tablo, tek karede geçen " + passing + ", en iyi ihlal toplamı " + F(bestScore, 3) + " m");
            Line("  " + (pass ? "SÖZLEŞME ÖNERİSİ" : "öneri adayı (GEÇMEZ)") + ": oturak sitStyle " + style + ", FloodBoatSpec.SlotLocal = { " + tbl + " } → 5 sn hareketli K4 " + (pass ? "GEÇER" : "GEÇMEZ") + " (" + k5.Summary() + ")");
        }
        ApplyTable(orig, tracks, pax.benchSitStyle);
        yield return null;
    }

    private static void ApplyTable(Vector3[] table, List<Track> tracks, int benchStyle)
    {
        for (int s = 0; s < boat.slots.Length && s < table.Length; s++) boat.slots[s].localPosition = table[s];
        foreach (var t in tracks)
        {
            bool bench = FloodBoatSpec.SlotOnBench[t.slot];
            t.p.seatH = bench ? FloodBoatSpec.SeatTopY - table[t.slot].y : 0f;
            t.p.sitStyle = bench ? benchStyle : 6;
            anim.RestartPerson(t.idx, Beh.Sit);
        }
    }

    // ------------------------------------------------------------------ yardımcılar

    private static List<int> Choose(Group g, int n)
    {
        var people = anim.people; var r = new List<int>();
        foreach (int i in g.members) if (FloodPassengers.HasBaby(people[i]) && r.Count < n) r.Add(i);
        foreach (int i in g.members) if (!r.Contains(i) && r.Count < n) r.Add(i);
        return r;
    }

    private static Vector3 Centroid(List<int> who)
    {
        Vector3 c = Vector3.zero; foreach (int i in who) c += anim.people[i].root.position;
        return c / Mathf.Max(1, who.Count);
    }

    private static string GroupName(Group g) { return "grup " + g.key; }

    private static string GroupInfo(Group g)
    {
        Vector3 c = Centroid(g.members);
        return "anahtar " + g.key + ", n " + g.members.Count + ", çatı − su " + F(c.y - Valley.WaterLevel(c.z), 2) + " m, bebek " + (g.baby ? "var" : "yok") +
               ", konum (" + F(c.x, 1) + ", " + F(c.y, 1) + ", " + F(c.z, 1) + "), üyeler " + string.Join(" ", g.members.Select(i => anim.people[i].root.name));
    }

    /// Botu grubun 8 m açığına, en derin suya, yan dönük ve durgun koyar.
    private static void PlaceNear(Group g)
    {
        Vector3 c = Centroid(g.members); float bestDepth = float.NegativeInfinity; Vector3 bestDir = Vector3.right;
        for (int k = 0; k < 24; k++)
        {
            float a = k * 15f * Mathf.Deg2Rad; Vector3 d = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            float depth = Valley.Depth(c.x + d.x * 8f, c.z + d.z * 8f);
            if (depth > bestDepth) { bestDepth = depth; bestDir = d; }
        }
        Vector3 at = c + bestDir * 8f;
        float yaw = Mathf.Atan2(bestDir.x, bestDir.z) * Mathf.Rad2Deg + 90f;
        boat.Place(new Vector3(at.x, 0f, at.z), yaw);
        Line("  taklit bot " + GroupName(g) + " ağırlık merkezinin 8 m açığında: (" + F(at.x, 1) + ", " + F(boat.transform.position.y, 2) + ", " + F(at.z, 1) + "), su derinliği " + F(bestDepth, 2) + " m");
    }

    /// Görüntü için gövde: bot FBX'i (çekme noktası TowLocal'e en yakın gelen yaw ile); yoksa basit kutular.
    private static void BuildVisual(Transform root)
    {
        var visual = new GameObject(FloodBoatSpec.VisualName).transform;
        visual.SetParent(root, false);
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(FloodBoatSpec.ModelPath);
        if (model != null)
        {
            var inst = UnityEngine.Object.Instantiate(model, visual);
            inst.transform.localPosition = Vector3.zero;
            foreach (var col in inst.GetComponentsInChildren<Collider>()) UnityEngine.Object.Destroy(col);
            Transform tow = inst.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == FloodBoatSpec.FbxTowPoint);
            Quaternion baseRot = inst.transform.localRotation; float bestErr = float.PositiveInfinity; Quaternion bestRot = baseRot;
            if (tow != null)
                for (int k = 0; k < 4; k++)
                {
                    inst.transform.localRotation = Quaternion.Euler(0f, 90f * k, 0f) * baseRot;
                    float err = Vector3.Distance(root.InverseTransformPoint(tow.position), FloodBoatSpec.TowLocal);
                    if (err < bestErr) { bestErr = err; bestRot = inst.transform.localRotation; }
                }
            inst.transform.localRotation = bestRot;
            Line("  taklit bot görseli: " + FloodBoatSpec.ModelPath + (tow != null ? ", çekme noktası hatası " + F(bestErr, 3) + " m" : ", çekme noktası bulunamadı"));
            return;
        }
        Box(visual, new Vector3(0f, 0.064f, 0f), new Vector3(1.2f, 0.128f, 3.6f));
        Box(visual, new Vector3(-0.78f, 0.42f, 0f), new Vector3(0.36f, 0.84f, 4.4f));
        Box(visual, new Vector3(0.78f, 0.42f, 0f), new Vector3(0.36f, 0.84f, 4.4f));
        Box(visual, new Vector3(0f, 0.37f, 0.45f - 0.30f), new Vector3(1.2f, 0.10f, 0.35f));
        Line("  taklit bot görseli: kutular (FBX bulunamadı)");
    }

    private static void Box(Transform parent, Vector3 pos, Vector3 size)
    {
        var g = GameObject.CreatePrimitive(PrimitiveType.Cube);
        UnityEngine.Object.Destroy(g.GetComponent<Collider>());
        g.transform.SetParent(parent, false); g.transform.localPosition = pos; g.transform.localScale = size;
    }

    private static void Check(string name, bool ok, string detail)
    {
        if (!ok) allOk = false;
        Line((ok ? "[OK] " : "[FAIL] ") + name + (string.IsNullOrEmpty(detail) ? "" : " — " + detail));
    }

    private static void Fail(string s) { allOk = false; Line("[FAIL] " + s); }
    private static void Line(string s) { report.AppendLine(s); }
    private static string F(float v, int digits) { return v.ToString("F" + digits, Inv); }
}
