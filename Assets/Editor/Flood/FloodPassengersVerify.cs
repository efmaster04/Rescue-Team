using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using RescueFlood;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// -executeMethod FloodPassengersVerify.Run; iki Play turu tamamlanmadan -quit kullanılmaz.
// Sahne/ProjectSettings kaydedilmez. SessionState, domain reload açık olsa da ikinci turu korur.
[InitializeOnLoad]
public static class FloodPassengersVerify
{
    private const string Key = "FloodPassengersVerify.";
    private const string ReportPath = "Captures/Flood/floodpassengers_report.txt";
    private const string RescueMeta = "Assets/Scripts/Flood/Rescue.meta";
    private static StringBuilder report;
    private static IEnumerator scenario;
    private static bool running, finishing, batch;
    private static int round, checks, failed;
    private static float startedAt, savedTimeScale;
    private static double watchdog;

    static FloodPassengersVerify()
    {
        if (SessionState.GetBool(Key + "running", false))
        {
            running = true;
            finishing = SessionState.GetBool(Key + "finishing", false);
            batch = SessionState.GetBool(Key + "batch", false);
            round = SessionState.GetInt(Key + "round", 1);
            checks = SessionState.GetInt(Key + "checks", 0);
            failed = SessionState.GetInt(Key + "failed", 0);
            savedTimeScale = SessionState.GetFloat(Key + "timeScale", 1f);
            report = new StringBuilder(SessionState.GetString(Key + "report", ""));
            Subscribe();
        }
    }

    [MenuItem("Rescue Team/Sel Vadisi/Yolcu Aktarımını Doğrula")]
    public static void Menu() { Begin(false); }
    public static void Run() { Begin(true); }

    private static void Begin(bool isBatch)
    {
        if (running || EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogError("FloodPassengersVerify: önce Play modundan çıkın.");
            return;
        }
        report = new StringBuilder();
        running = true; finishing = false; batch = isBatch; round = 1; checks = failed = 0;
        savedTimeScale = Time.timeScale;
        Line("FLOODPASSENGERS VERIFY " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        try
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
                Require(!SceneManager.GetSceneAt(i).isDirty, "Açık sahnede kaydedilmemiş değişiklik var; doğrulama sahne kaydetmez.");
            SessionState.SetString(Key + "rescueMeta", MetaHash());
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Subscribe();
            Persist();
            EditorApplication.EnterPlaymode();
        }
        catch (Exception e) { Fail("hazırlık: " + e); Complete(); }
    }

    private static void Subscribe()
    {
        EditorApplication.playModeStateChanged -= OnPlayMode;
        EditorApplication.playModeStateChanged += OnPlayMode;
        EditorApplication.update -= Watchdog;
        EditorApplication.update += Watchdog;
        Application.logMessageReceived -= OnLog;
        Application.logMessageReceived += OnLog;
        watchdog = EditorApplication.timeSinceStartup;
    }

    private static void Persist()
    {
        SessionState.SetBool(Key + "running", running);
        SessionState.SetBool(Key + "finishing", finishing);
        SessionState.SetBool(Key + "batch", batch);
        SessionState.SetInt(Key + "round", round);
        SessionState.SetInt(Key + "checks", checks);
        SessionState.SetInt(Key + "failed", failed);
        SessionState.SetFloat(Key + "timeScale", savedTimeScale);
        SessionState.SetString(Key + "report", report != null ? report.ToString() : "");
    }

    private static void OnPlayMode(PlayModeStateChange state)
    {
        if (!running) return;
        if (state == PlayModeStateChange.EnteredPlayMode)
        {
            try
            {
                finishing = false;
                Time.timeScale = 1f;
                startedAt = Time.time;
                watchdog = EditorApplication.timeSinceStartup;
                Line("Play turu " + round + "; EnterPlayModeOptions = " + EditorSettings.enterPlayModeOptions);
                scenario = Scenario();
                var driver = new GameObject("FloodPassengersVerify_Driver");
                driver.hideFlags = HideFlags.DontSave;
                driver.AddComponent<FloodPassengersVerifyDriver>();
                Persist();
            }
            catch (Exception e) { Fail("Play başlangıcı: " + e); EndPlay(); }
        }
        else if (state == PlayModeStateChange.ExitingPlayMode)
        {
            if (!finishing) Fail("Doğrulama bitmeden Play durduruldu.");
            finishing = true;
            DisposeScenario();
            Time.timeScale = savedTimeScale;
            Persist();
        }
        else if (state == PlayModeStateChange.EnteredEditMode)
        {
            if (round == 1 && failed == 0)
            {
                round = 2; finishing = false;
                Persist();
                EditorApplication.delayCall += SecondRound;
            }
            else Complete();
        }
    }

    private static void SecondRound()
    {
        if (!running) return;
        try
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            watchdog = EditorApplication.timeSinceStartup;
            EditorApplication.EnterPlaymode();
        }
        catch (Exception e) { Fail("ikinci Play turu: " + e); Complete(); }
    }

    private static void Watchdog()
    {
        if (!running || EditorApplication.timeSinceStartup - watchdog < 120.0) return;
        Fail("120 saniye duvar saati zaman aşımı.");
        watchdog = EditorApplication.timeSinceStartup;
        if (EditorApplication.isPlaying) EndPlay(); else Complete();
    }

    private static void OnLog(string message, string trace, LogType type)
    {
        if (!running || (type != LogType.Exception && type != LogType.Error && type != LogType.Assert)) return;
        // Batch açılışında editörün arama dizini (SearchInit/SearchDatabase) bilinen, zararsız bir istisna atar;
        // yalnız bu yığın yolu ayıklanır, kaydı rapora yazılır.
        string all = message + "\n" + trace;
        if (all.Contains("UnityEditor.Search.SearchDatabase") && all.Contains("UnityEditor.Search.SearchInit"))
        {
            Line("YOK SAYILDI (editör arama dizini): " + message);
            return;
        }
        Fail("Unity " + type + ": " + message + "\n" + trace);
    }

    internal static void Tick()
    {
        if (!running || finishing || scenario == null) return;
        try
        {
            if (Time.time - startedAt > 80f) throw new TimeoutException("Play süresi 80 saniyeyi aştı.");
            if (!scenario.MoveNext()) EndPlay();
        }
        catch (Exception e) { Fail("Play: " + e); EndPlay(); }
    }

    private sealed class Fixture
    {
        public GameObject root;
        public FloodPassengersVerifyHost host;
        public FloodPassengers passengers;
        public readonly List<IFloodRescuable> people = new List<IFloodRescuable>();
        public readonly List<FloodPassengersVerifyPerson> fakes = new List<FloodPassengersVerifyPerson>();
        public readonly Dictionary<IFloodRescuable, float> starts = new Dictionary<IFloodRescuable, float>();
        public readonly Dictionary<IFloodRescuable, Vector3> startPositions = new Dictionary<IFloodRescuable, Vector3>();
        public int left, boarded, unloaded;
        public bool durations = true, arrival = true, ordered = true;

        public Fixture(string name, bool moving = false)
        {
            root = new GameObject(name);
            var boat = new GameObject("Konak");
            boat.transform.SetParent(root.transform, false);
            host = boat.AddComponent<FloodPassengersVerifyHost>();
            host.BuildSlots(); host.Moving = moving;
            passengers = boat.AddComponent<FloodPassengers>();
            passengers.Bind(host);
            for (int i = 0; i < 4; i++)
            {
                var person = GameObject.CreatePrimitive(PrimitiveType.Cube);
                person.name = "SahteKisi_" + i;
                person.transform.SetParent(root.transform, false);
                person.transform.position = new Vector3(6f + i, 3f + i * (4f / 3f), 0f);
                person.transform.localScale = new Vector3(0.4f, 1.5f, 0.3f);
                UnityEngine.Object.Destroy(person.GetComponent<Collider>());
                var fake = person.AddComponent<FloodPassengersVerifyPerson>();
                fake.mass = 60f + i * 10f; fake.order = i;
                people.Add(fake); fakes.Add(fake);
            }
            passengers.LeftSpot += p =>
            {
                ordered &= left < people.Count && ReferenceEquals(people[left], p);
                left++; starts[p] = Time.time; startPositions[p] = p.Root.position;
            };
            passengers.Boarded += p =>
            {
                boarded++;
                float duration = Time.time - starts[p];
                durations &= duration >= 1f && duration <= 2.5f;
                Transform slot = host.PassengerSlot(passengers.SlotOf(p));
                arrival &= slot != null && Vector3.Distance(p.Root.position, slot.position) <= 0.001f;
                Line(name + " biniş " + p.BoardOrder + ": süre " + F(duration) + ", yuva " + passengers.SlotOf(p));
            };
            passengers.Unloaded += p => { unloaded++; };
        }

        public void Destroy()
        {
            // Kökler uçuşta fixture'dan ayrılmış olabilir; her kişiyi ayrıca temizle.
            foreach (var p in fakes) if (p != null) UnityEngine.Object.Destroy(p.gameObject);
            if (passengers != null && passengers.deliveredParent != null)
                UnityEngine.Object.Destroy(passengers.deliveredParent.gameObject);
            UnityEngine.Object.Destroy(root);
        }
    }

    private static IEnumerator Scenario()
    {
        yield return null;
        var f = new Fixture(round == 2 ? "F8" : "F1");
        try
        {
            Check(round == 2 ? "F8 sıfırdan" : "F1 başlangıç", f.passengers.Count == 0 && f.passengers.InFlight == 0 &&
                !f.passengers.Busy && f.passengers.FreeSlots == 4 && Mathf.Abs(f.host.Payload) <= 0.001f,
                "Count " + f.passengers.Count + ", Payload " + F(f.host.Payload));
            int accepted = f.passengers.BeginBoard(f.people);
            float t0 = Time.time;
            while (f.passengers.Busy && Time.time - t0 <= 4f * 0.6f + 2.5f) yield return null;
            CheckBoard(round == 2 ? "F8 ikinci Play F1" : "F1 bindirme", f, accepted, 4, Time.time - t0, 4.9f);
            if (round == 2) yield break;
        }
        finally { f.Destroy(); }
        yield return null;

        f = new Fixture("F2", true);
        try
        {
            int accepted = f.passengers.BeginBoard(f.people);
            float t0 = Time.time;
            while (f.passengers.Busy && Time.time - t0 <= 4.9f) yield return null;
            CheckBoard("F2 hareketli konak", f, accepted, 4, Time.time - t0, 4.9f);
            f.host.Moving = false;
            var drops = new List<Transform>();
            var starts = new List<Vector3>();
            for (int i = 0; i < 4; i++)
            {
                var drop = new GameObject("Indirme_" + i).transform;
                drop.SetParent(f.root.transform, false);
                drop.position = f.host.Root.position + new Vector3(4f + i, 1.4f, 0f);
                drop.rotation = Quaternion.Euler(0f, 30f * i, 0f);
                drops.Add(drop); starts.Add(f.people[i].Root.position);
            }
            accepted = f.passengers.BeginUnload(drops);
            t0 = Time.time;
            bool above = true;
            while (f.passengers.Busy && Time.time - t0 <= 5f)
            {
                for (int i = 0; i < 4; i++)
                    if (f.people[i].Pose == RescuePose.Transfer)
                        above &= f.people[i].Root.position.y >= Mathf.Min(starts[i].y, drops[i].position.y) - 0.01f;
                yield return null;
            }
            bool landed = true, poses = true;
            for (int i = 0; i < 4; i++)
            {
                var p = f.fakes[i];
                landed &= Vector3.Distance(p.Root.position, drops[i].position) <= 0.05f &&
                    Quaternion.Angle(p.Root.rotation, drops[i].rotation) <= 0.01f &&
                    p.Root.parent != null && p.Root.parent.name == FloodPassengers.DeliveredRootName;
                poses &= p.calls.Count == 4 && p.calls[2].pose == RescuePose.Transfer && p.calls[2].slot == -1 &&
                    p.calls[2].parent == f.host.PassengerSlot(i) && p.calls[3].pose == RescuePose.Delivered && p.calls[3].slot == -1 &&
                    p.calls[3].parent != null && p.calls[3].parent.name == FloodPassengers.DeliveredRootName &&
                    Vector3.Distance(p.calls[3].worldPosition, drops[i].position) <= 0.05f;
            }
            Check("F3 indirme", accepted == 4 && !f.passengers.Busy && f.passengers.Count == 0 &&
                f.passengers.FreeSlots == 4 && f.unloaded == 4 && Time.time - t0 <= 5f && landed && poses && above &&
                Mathf.Abs(f.host.Payload) <= 0.001f, "kabul " + accepted + ", süre " + F(Time.time - t0) +
                ", konum " + landed + ", poz " + poses + ", yay " + above + ", yük " + F(f.host.Payload));
        }
        finally { f.Destroy(); }
        yield return null;

        f = new Fixture("F4");
        try
        {
            f.passengers.slotMaskOverride = 0b1100;
            int free = f.passengers.FreeSlots, accepted = f.passengers.BeginBoard(f.people);
            float t0 = Time.time;
            while (f.passengers.Busy && Time.time - t0 <= 4.9f) yield return null;
            Check("F4 maske", free == 2 && accepted == 2 && f.passengers.Count == 2 &&
                f.passengers.SlotOf(f.people[0]) == 2 && f.passengers.SlotOf(f.people[1]) == 3 &&
                f.fakes[2].calls.Count == 0 && f.fakes[3].calls.Count == 0 && FloodBoatSpec.EnabledSlotCount == 4,
                "FreeSlots " + free + ", kabul " + accepted + ", FloodBoatSpec.EnabledSlotCount " + FloodBoatSpec.EnabledSlotCount);
        }
        finally { f.passengers.slotMaskOverride = -1; f.Destroy(); }
        yield return null;

        f = new Fixture("F5");
        try
        {
            var original = new Vector3[4];
            for (int i = 0; i < 4; i++) original[i] = f.people[i].Root.position;
            int accepted = f.passengers.BeginBoard(f.people);
            float t0 = Time.time;
            while (f.passengers.InFlight == 0 && Time.time - t0 < 1f) yield return null;
            int flying = f.passengers.InFlight;
            f.passengers.CancelPending();
            while (f.passengers.Busy && Time.time - t0 < 4f) yield return null;
            bool untouched = true;
            for (int i = 1; i < 4; i++) untouched &= f.fakes[i].calls.Count == 0 &&
                Vector3.Distance(original[i], f.people[i].Root.position) <= 0.0001f;
            Check("F5 CancelPending", accepted == 4 && flying == 1 && !f.passengers.Busy && f.passengers.Count == 1 &&
                f.passengers.FreeSlots == 3 && f.left == 1 && f.boarded == 1 && untouched,
                "uçan " + flying + ", oturan " + f.passengers.Count + ", yerinde kalanlar " + untouched);
        }
        finally { f.Destroy(); }
        yield return null;

        f = new Fixture("F6");
        try
        {
            f.passengers.BeginBoard(new List<IFloodRescuable> { f.people[0] });
            float t0 = Time.time;
            while (f.passengers.InFlight == 0 && Time.time - t0 < 1f) yield return null;
            Require(f.passengers.InFlight == 1, "F6 uçuş başlayamadı.");
            int failuresBefore = failed;
            UnityEngine.Object.Destroy(f.fakes[0].gameObject);
            yield return null;
            yield return null;
            Check("F6 uçuşta yok edilen kişi", failed == failuresBefore && !f.passengers.Busy &&
                f.passengers.InFlight == 0 && f.passengers.Count == 0 && f.passengers.FreeSlots == 4 &&
                Mathf.Abs(f.host.Payload) <= 0.001f, "Busy " + f.passengers.Busy + ", boş " + f.passengers.FreeSlots);
        }
        finally { f.Destroy(); }
        yield return null;

        f = new Fixture("F7");
        try
        {
            f.host.Payload = 80f; // Başka sistemin/sürücünün yükü sıfırlamada korunmalı.
            f.passengers.BeginBoard(new List<IFloodRescuable> { f.people[0] });
            float t0 = Time.time;
            while (f.passengers.Busy && Time.time - t0 < 4f) yield return null;
            Require(f.passengers.Count == 1, "F7 sıfırlama öncesi kişi oturmalı.");
            Vector3 home0 = f.startPositions[f.people[0]];
            bool seatedBefore = f.people[0].Pose == RescuePose.Seated;
            f.passengers.enabled = false;
            f.passengers.enabled = true;
            bool reset = f.passengers.Count == 0 && f.passengers.FreeSlots == 4 && !f.passengers.Busy &&
                f.passengers.Aboard.Count == 0 && f.passengers.SlotOf(f.people[0]) == -1 && Mathf.Abs(f.host.Payload - 80f) <= 0.001f;
            // N5-7: sıfırlamada kişi tutarlı duruma döner — oturan kişi alındığı yerde, özgün ebeveyninde, Waiting.
            float homeErr0 = Vector3.Distance(f.people[0].Root.position, home0);
            bool person0 = seatedBefore && f.people[0].Pose == RescuePose.Waiting && f.people[0].Root.parent == f.root.transform && homeErr0 <= 0.001f && f.passengers.PendingRestores == 0;
            Check("F7 (N5-7) bileşen kapat/aç: oturan kişi Seated → Waiting, özgün ebeveyninde ve alındığı yerde (≤ 0.001 m)", person0,
                "önce Seated " + seatedBefore + ", sonra " + f.people[0].Pose + ", ebeveyn " + (f.people[0].Root.parent != null ? f.people[0].Root.parent.name : "(yok)") + ", yerine uzaklık " + F(homeErr0));
            // Uçuşun ortasında sıfırlama: kişi Transfer'de ve havada kalmaz.
            Vector3 home1 = f.people[1].Root.position;
            f.passengers.BeginBoard(new List<IFloodRescuable> { f.people[1] });
            t0 = Time.time;
            while (f.passengers.InFlight == 0 && Time.time - t0 < 2f) yield return null;
            float tf = Time.time;
            while (Time.time - tf < 0.4f) yield return null;
            bool midFlight = f.passengers.InFlight == 1 && f.people[1].Pose == RescuePose.Transfer;
            float airborne = Vector3.Distance(f.people[1].Root.position, home1);
            f.passengers.enabled = false;
            f.passengers.enabled = true;
            float homeErr1 = Vector3.Distance(f.people[1].Root.position, home1);
            bool person1 = midFlight && airborne > 0.05f && f.people[1].Pose == RescuePose.Waiting && homeErr1 <= 0.001f && !f.passengers.Busy && f.passengers.FreeSlots == 4 && Mathf.Abs(f.host.Payload - 80f) <= 0.001f;
            Check("F7 (N5-7) uçuşun ortasında kapat/aç: kişi Transfer → Waiting, alındığı yerde (≤ 0.001 m), kuyruk boş, yük değişmedi", person1,
                "uçuşta " + midFlight + " (yerinden " + F(airborne) + " m), sonra " + f.people[1].Pose + ", yerine uzaklık " + F(homeErr1) + ", Busy " + f.passengers.Busy + ", yük " + F(f.host.Payload));
            // Sıfırlanan kişiler yeniden yüklenebilir (yönetici yalnız Waiting kişileri alır); sonra başka konağa Bind: yine yerine döner.
            int again = f.passengers.BeginBoard(new List<IFloodRescuable> { f.people[0], f.people[1] });
            t0 = Time.time;
            while (f.passengers.Busy && Time.time - t0 < 6f) yield return null;
            bool reboarded = again == 2 && f.passengers.Count == 2 && f.people[0].Pose == RescuePose.Seated && f.people[1].Pose == RescuePose.Seated;
            var rebindGo = new GameObject("UcuncuKonak");
            rebindGo.transform.SetParent(f.root.transform, false);
            var rebindHost = rebindGo.AddComponent<FloodPassengersVerifyHost>();
            rebindHost.BuildSlots();
            f.passengers.Bind(rebindHost);
            float e0 = Vector3.Distance(f.people[0].Root.position, home0), e1 = Vector3.Distance(f.people[1].Root.position, home1);
            bool rebound = f.people[0].Pose == RescuePose.Waiting && f.people[1].Pose == RescuePose.Waiting && e0 <= 0.001f && e1 <= 0.001f && f.passengers.Count == 0 && Mathf.Abs(f.host.Payload - 80f) <= 0.001f;
            Check("F7 (N5-7) sıfırlanan kişiler yeniden yüklenir; oturanlar varken başka konağa Bind → hepsi Waiting ve yerinde, eski konağın yükü geri alındı", reboarded && rebound,
                "yeniden biniş " + again + " / oturan " + (reboarded ? 2 : f.passengers.Count) + ", Bind sonrası " + f.people[0].Pose + " / " + f.people[1].Pose + ", uzaklık " + F(e0) + " / " + F(e1) + ", eski konak yükü " + F(f.host.Payload));
            f.passengers.Bind(f.host);
            var other = new GameObject("IkinciKonak");
            other.transform.SetParent(f.root.transform, false);
            var otherHost = other.AddComponent<FloodPassengersVerifyHost>();
            otherHost.BuildSlots(); otherHost.slotCount = 2;
            f.passengers.Bind(otherHost);
            bool bound = ReferenceEquals(f.passengers.Host, otherHost) && f.passengers.FreeSlots == 2;
            otherHost.slotCount = 4;
            bound &= f.passengers.FreeSlots == 4;
            f.passengers.slotMaskOverride = 0b1100;
            f.passengers.enabled = false; f.passengers.enabled = true;
            bool overrideKept = f.passengers.slotMaskOverride == 0b1100 && f.passengers.FreeSlots == 2;
            f.passengers.slotMaskOverride = -1;
            Check("F7 OnEnable ve Bind", reset && bound && overrideKept, "sıfır " + reset + ", yeni konak " + bound + ", maske korundu " + overrideKept);
        }
        finally { f.Destroy(); }
    }

    private static void CheckBoard(string label, Fixture f, int accepted, int expected, float elapsed, float limit)
    {
        bool attached = true, poses = true;
        for (int i = 0; i < expected; i++)
        {
            var p = f.fakes[i];
            int s = f.passengers.SlotOf(p);
            var slot = f.host.PassengerSlot(s);
            attached &= slot != null && p.Root.parent == slot && p.Root.localPosition.magnitude <= 0.0001f &&
                Quaternion.Angle(p.Root.localRotation, Quaternion.identity) <= 0.01f && s == i;
            poses &= p.calls.Count == 2 && p.calls[0].pose == RescuePose.Transfer && p.calls[0].slot == -1 &&
                p.calls[0].parent == f.root.transform && p.calls[1].pose == RescuePose.Seated && p.calls[1].slot == s &&
                p.calls[1].parent == slot && p.calls[1].localPosition.magnitude <= 0.0001f;
        }
        Check(label, accepted == expected && !f.passengers.Busy && f.passengers.Count == expected &&
            f.passengers.Aboard.Count == expected && f.passengers.FreeSlots == 4 - expected &&
            f.left == expected && f.boarded == expected && elapsed <= limit && attached && poses &&
            f.durations && f.arrival && f.ordered && Mathf.Abs(f.host.Payload - 300f) <= 0.001f,
            "kabul " + accepted + ", oturan " + f.passengers.Count + ", süre " + F(elapsed) + ", bağlı " + attached +
            ", poz " + poses + ", uçuş süresi " + f.durations + ", varış " + f.arrival + ", sıra " + f.ordered + ", yük " + F(f.host.Payload));
    }

    private static void EndPlay()
    {
        if (finishing) return;
        finishing = true;
        DisposeScenario();
        Time.timeScale = savedTimeScale;
        Persist();
        EditorApplication.ExitPlaymode();
    }

    private static void DisposeScenario()
    {
        try { (scenario as IDisposable)?.Dispose(); }
        catch (Exception e) { Fail("temizlik: " + e); }
        scenario = null;
    }

    private static void Complete()
    {
        EditorApplication.playModeStateChanged -= OnPlayMode;
        EditorApplication.update -= Watchdog;
        Application.logMessageReceived -= OnLog;
        try
        {
            Check("F9 Rescue.meta değişmedi", MetaHash() == SessionState.GetString(Key + "rescueMeta", "-"), RescueMeta);
        }
        catch (Exception e) { Fail("F9 meta: " + e); }
        try { CheckGitStatus(); }
        catch (Exception e) { Fail("F9 git status: " + e.Message); }
        running = false;
        Line("Kontrol: " + checks + ", başarısız: " + failed + ", Play turu: " + round);
        Line(failed == 0 ? "FLOODPASSENGERS VERIFY OK" : "FLOODPASSENGERS VERIFY FAILED");
        Persist();
        Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
        File.WriteAllText(ReportPath, report.ToString(), new UTF8Encoding(false));
        Debug.Log(report.ToString());
        if (batch) EditorApplication.delayCall += () => EditorApplication.Exit(failed == 0 ? 0 : 1);
    }

    // Değişebilecek tek yollar N2'nin sahip dosyaları; gitignore'daki yollar (Captures, Library, Generated…) porcelain'de görünmez.
    private static readonly string[] OwnedPaths =
    {
        "Assets/Scripts/Flood/Rescue/FloodPassengers.cs", "Assets/Scripts/Flood/Rescue/FloodPassengers.cs.meta",
        "Assets/Editor/Flood/FloodPassengersVerify.cs", "Assets/Editor/Flood/FloodPassengersVerify.cs.meta",
        "Assets/Scripts/Mission/SelVadisiMission.cs", "Assets/Editor/Flood/FloodMissionLinkVerify.cs",
        "Assets/Scripts/Flood/Rescue/", // izlenmeyen klasör olarak görünürse (sahip dosyalar henüz eklenmemiş)
    };

    private static void CheckGitStatus()
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git", "status --porcelain")
        {
            WorkingDirectory = Directory.GetCurrentDirectory(), UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true,
        };
        string output;
        using (var p = System.Diagnostics.Process.Start(psi))
        {
            output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(30000);
            Require(p.ExitCode == 0, "çıkış kodu " + p.ExitCode + ": " + p.StandardError.ReadToEnd());
        }
        var lines = output.Replace("\r", "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var foreign = new List<string>();
        foreach (string l in lines)
        {
            string path = l.Length > 3 ? l.Substring(3).Trim('"') : l;
            if (Array.IndexOf(OwnedPaths, path) < 0) foreign.Add(l);
        }
        Check("F9 git status --porcelain: yalnız sahip dosyalar", foreign.Count == 0,
            foreign.Count + " yabancı satır; tüm çıktı: " + (lines.Length == 0 ? "(temiz)" : string.Join(" | ", lines)));
    }

    private static string MetaHash()
    {
        using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(RescueMeta)));
    }
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static void Check(string name, bool ok, string detail)
    {
        checks++; if (!ok) failed++;
        Line((ok ? "OK   " : "FAIL ") + name + " — " + detail);
    }
    private static void Fail(string message) { failed++; Line("FAIL " + message); }
    private static void Line(string message) { report.AppendLine(message); Persist(); }
    private static string F(float x) { return x.ToString("F3", CultureInfo.InvariantCulture); }
}

// Botun pozu yolcu LateUpdate'inden önce yazılır; gerçek bot sırasına eşdeğer.
[DefaultExecutionOrder(-10)]
public sealed class FloodPassengersVerifyHost : MonoBehaviour, IFloodPassengerHost
{
    [SerializeField] private Transform[] slots = new Transform[4];
    public int slotCount = 4;
    public bool Moving;
    private float payload;
    private Vector3 origin;
    private float started;
    public Transform Root { get { return transform; } }
    public int PassengerSlotCount { get { return slotCount; } }
    public float Payload { get { return payload; } set { payload = value; } }
    public Transform PassengerSlot(int i) { return i >= 0 && i < slotCount && i < slots.Length ? slots[i] : null; }
    private void OnEnable() { payload = 0f; origin = transform.position; started = Time.time; }
    public void BuildSlots()
    {
        var body = GetComponent<Rigidbody>();
        if (body == null) body = gameObject.AddComponent<Rigidbody>();
        body.isKinematic = true; body.useGravity = false;
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] == null)
            {
                slots[i] = new GameObject("Yuva_" + i).transform;
                slots[i].SetParent(transform, false);
            }
            slots[i].localPosition = FloodBoatSpec.SlotLocal[i];
            slots[i].localRotation = Quaternion.Euler(0f, FloodBoatSpec.SlotYawDeg[i], 0f);
        }
    }
    private void LateUpdate()
    {
        if (!Moving) return;
        float t = Time.time - started;
        transform.SetPositionAndRotation(origin + new Vector3(6f * t, 0.15f * Mathf.Sin(2f * Mathf.PI * 0.7f * t), 0f),
            Quaternion.Euler(5f * Mathf.Sin(2f * Mathf.PI * 0.9f * t), 20f * t, 8f * Mathf.Sin(2f * Mathf.PI * 1.3f * t)));
    }
}

public sealed class FloodPassengersVerifyPerson : MonoBehaviour, IFloodRescuable
{
    public struct PoseCall
    {
        public RescuePose pose;
        public int slot;
        public Transform parent;
        public Vector3 localPosition, worldPosition;
    }
    public float mass;
    public int order;
    public readonly List<PoseCall> calls = new List<PoseCall>();
    public Transform Root { get { return transform; } }
    public int GroupKey { get { return 1; } }
    public string SpotLabel { get { return "Çatı"; } }
    public float Mass { get { return mass; } }
    public int BoardOrder { get { return order; } }
    public RescuePose Pose { get; private set; }
    private void OnEnable() { calls.Clear(); Pose = RescuePose.Waiting; }
    public void SetRescuePose(RescuePose pose, int slot)
    {
        calls.Add(new PoseCall { pose = pose, slot = slot, parent = Root.parent, localPosition = Root.localPosition, worldPosition = Root.position });
        Pose = pose;
    }
}

[DefaultExecutionOrder(1000)]
public sealed class FloodPassengersVerifyDriver : MonoBehaviour
{
    private void LateUpdate() { FloodPassengersVerify.Tick(); }
}
