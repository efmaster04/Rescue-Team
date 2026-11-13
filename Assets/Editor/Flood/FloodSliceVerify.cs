using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using CompanySim;
using RescueFlood;
using SelVadisi;
using SelVadisi.EditorBuild;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;

/// N4 uçtan uca doğrulama: KAYDEDİLMİŞ Sel sahnesinde (SelVadisiMissionSetup'ın kurduğu) gerçek bot, köylüler ve görev.
/// Sahne değiştirilmez ve kaydedilmez. Üç Play turu:
///   Tur 1 — brief E3 a-j (test kancalarıyla: ışınlama + PressForTest): doğma, telsiz, biniş, sürüş, yükleme, botta oturma ölçümü,
///           indirme, iniş, masada rapor, sahte köprü oturumunda FieldMissionTracker sonucu; dört zorunlu görüntü.
///   Tur 2 — GERÇEK girdi yolu (InputSystem sanal klavye: W/A/S/D ikili + E; PressForTest / SetTestInput / ışınlama yok):
///           G3 demirde E ile in / bin (E aynı karede PlayerInteraction'a gidiyor mu), G1 demirden ilk gruba sür, yanaş, al, Pad'e dön,
///           indir, G4 in; G6 (bilgi) botu Pad kıyısına bindir; G2 akıntısı en güçlü gruba gerçek sürüşle yanaşma + yerinde tutma ölçümü.
///           Rota: collider'lara ışınla ölçülen derinlik + yapı açıklığı ızgarasında A*; izleme: saf takip, tuşlar ikili (klavye gibi).
///           Gerçek zamanlı fizik + basit otomatik sürücü: G1/G2/G4 süreleri ve sonuçları koşudan koşuya değişebilir.
///   Tur 3 — durum sızıntısı (her turun başında aynı başlangıç denetimi) + G5 kare süresi (ana kamera her kare 1920×1080'e çizdirilir).
///   N5 (oynanış düzeltmeleri): Tur 1 N5-4 (al ölçütü yanaşma noktası), N5-2 (gövde biniş noktasını kapatınca yedek iniş); Tur 2 N5-5 (W + A/D),
///           N5-1 (Pad kıyısı ve açık su sığlığından gerçek S ile kurtulma); Tur 3 N5-6 / N5-7 (koltuk / bot kapat-aç: zorunlu iniş, yolcu sıfırlama).
/// Batch (GRAFİKLİ; -nographics olmaz): -executeMethod FloodSliceVerify.Run → Captures/Flood/floodslice_report.txt, son satır
/// FLOODSLICE VERIFY OK|FAILED. Kurulum denetimi (edit): FloodSliceVerify.RunSetupCheck → Captures/Flood/floodslice_setup_report.txt,
/// son satır FLOODSLICE SETUP OK|FAILED (FLOOD_EXPECT_FAIL=1: köylüsüz kurulum beklenir).
/// Yalnız geliştirme: FLOODSLICE_DEV_SKIP=13 gibi bir değer o turları atlar ve her biri için FAIL yazar (kabul koşusu sayılmaz).
public static class FloodSliceVerify
{
    private const string OutDir = "Captures/Flood";
    private const string ReportPath = OutDir + "/floodslice_report.txt";
    private const string SetupReportPath = OutDir + "/floodslice_setup_report.txt";
    private const string MissionSetupReportPath = "Captures/SelVadisi/mission_setup_report.txt";
    private const string VerifyDir = SelVadisiMissionSetup.MissionDir + "/_Verify";
    private const string RoundKey = "FloodSliceVerify.round";
    private const string KeyboardName = "FloodSliceVerify_Keyboard";
    private const int Rounds = 3;
    private const float StartCheckAt = 2.5f;
    private const int PerfWidth = 1920, PerfHeight = 1080;
    private static readonly string[] OwnedFiles =
    {
        "Assets/Editor/SelVadisiMissionSetup.cs", "Assets/Editor/SelVadisiAutoSetup.cs", "Assets/Editor/SelVadisiVerify.cs",
        "Assets/Editor/Flood/FloodSliceVerify.cs", "Assets/Editor/Flood/FloodSliceVerify.cs.meta",
    };
    private static readonly string[] RequiredShots = { "dilim_cati", "dilim_yanasma", "dilim_botta_yan", "dilim_pad" };
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Doğrulama durumu (editör aracı; Play turları arasında burada tutulur — projede domain reload kapalı, Begin her şeyi sıfırlar).
    private static StringBuilder report;
    private static bool running, allOk, batch, finishing, scenarioCompleted, savedIgnoreMode, graphics;
    private static int round, lastFrame, exceptions;
    private static double enterStarted;
    private static IEnumerator scenario;
    private static readonly List<string> exceptionLines = new List<string>();
    private static readonly List<string> shotPaths = new List<string>();
    private static readonly List<Vector3> savedVillagerPos = new List<Vector3>();
    private static Vector3 savedSpawn, savedMooring;
    private static float savedOrbitDistance, savedOrbitPivot;
    private static int savedKeyboards;
    private static object prevInteraction, prevProgress, prevPeople;
    private static Keyboard virtualKeyboard;
    private static bool inputSaved;
    private static InputSettings.BackgroundBehavior savedBackground;
    private static InputSettings.EditorInputBehaviorInPlayMode savedEditorInput;

    [MenuItem("Rescue Team/Sel Vadisi/Bot Dilimini Doğrula")]
    public static void Menu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Sel Vadisi", "Doğrulama Play modunu kendisi başlatır; önce Play modundan çıkın.", "Tamam"); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Begin(false);
    }

    public static void Run() { Begin(true); }

    // ================================================================== kurulum denetimi (edit)

    public static void RunSetupCheck()
    {
        report = new StringBuilder(); allOk = true;
        bool expectFail = Environment.GetEnvironmentVariable("FLOOD_EXPECT_FAIL") == "1";
        Line("FLOODSLICE SETUP " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) + (expectFail ? " (beklenti: köylüler KURULAMADI — FLOOD_EXPECT_FAIL=1)" : " (beklenti: tam kurulum)"));
        try
        {
            if (!File.Exists(SVBuild.ScenePath)) Fail("Sel sahnesi var", SVBuild.ScenePath + " yok");
            else
            {
                var scene = EditorSceneManager.OpenScene(SVBuild.ScenePath, OpenSceneMode.Single);
                int nBoat = RootCount(scene, FloodBoatSpec.RootName), nDir = RootCount(scene, FloodSliceInstaller.DirectorName), nDrop = RootCount(scene, FloodSliceInstaller.DropRootName),
                    nSpot = RootCount(scene, FloodSliceInstaller.BoardingSpotName), nVil = RootCount(scene, FloodSliceLayout.VillagersRootName);
                var roster = UnityEngine.Object.FindAnyObjectByType<FloodVillagerRoster>(FindObjectsInactive.Include);
                var director = UnityEngine.Object.FindAnyObjectByType<FloodRescueDirector>(FindObjectsInactive.Include);
                var mission = UnityEngine.Object.FindAnyObjectByType<SelVadisiMission>(FindObjectsInactive.Include);
                var friends = UnityEngine.Object.FindObjectsByType<PeopleAnimator>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                int friendActive = friends.Count(f => f.gameObject.activeInHierarchy);
                int friendFigures = FloodVillagerPlacer.CountFriendFigures(scene, out _);
                bool friendRootObject = FloodSliceInstaller.FindInScene(scene, FloodSliceLayout.FriendPeopleRootName) != null;
                int rescuables = roster != null ? roster.Rescuables.Count : 0, decor = roster != null && roster.decor != null ? roster.decor.Count(d => d != null) : 0;
                int groups = roster != null && roster.groups != null ? roster.groups.Count : 0;
                int required = mission != null ? mission.requiredReports : -1;
                string setupReport = File.Exists(MissionSetupReportPath) ? File.ReadAllText(MissionSetupReportPath) : "";
                bool missionScene = SelVadisiAutoSetup.IsMissionScene(), sliceInstalled = SelVadisiAutoSetup.IsFloodSliceInstalled();
                Line("Kökler: " + FloodBoatSpec.RootName + " " + nBoat + ", " + FloodSliceInstaller.DirectorName + " " + nDir + ", " + FloodSliceInstaller.DropRootName + " " + nDrop + ", " +
                     FloodSliceInstaller.BoardingSpotName + " " + nSpot + ", " + FloodSliceLayout.VillagersRootName + " " + nVil);
                Line("Köylü " + rescuables + ", grup " + groups + ", dekor " + decor + "; arkadaşın figür kökü " + friends.Length + " (etkin " + friendActive + ", figür " + friendFigures + "); requiredReports " + required +
                     "; director.roster " + (director != null && director.roster != null ? "dolu" : "boş") + "; IsMissionScene " + missionScene + ", IsFloodSliceInstalled " + sliceInstalled);
                if (!expectFail)
                {
                    Check("E1 tam 1 SV_KurtarmaBotu, 1 Flood_Kurtarma, 1 Flood_IndirmeNoktalari, 1 Flood_BinisNoktasi, 1 Flood_Koyluler",
                        nBoat == 1 && nDir == 1 && nDrop == 1 && nSpot == 1 && nVil == 1, "bot " + nBoat + ", yönetici " + nDir + ", indirme " + nDrop + ", biniş " + nSpot + ", köylü kökü " + nVil);
                    Check("E1 köylü 20, dekor 5-6, yönetici köylü kadrosuna bağlı",
                        roster != null && rescuables == FloodSliceLayout.RescuePeople && decor >= FloodSliceLayout.DecorPeopleMin && decor <= FloodSliceLayout.DecorPeopleMax && director != null && director.roster == roster,
                        "köylü " + rescuables + ", dekor " + decor);
                    Check("E1 sahnede arkadaşın figürü 0 (PeopleAnimator 0, '" + FloodSliceLayout.FriendPeopleRootName + "' kökü yok); pişmiş nokta dosyası var",
                        friends.Length == 0 && friendFigures == 0 && !friendRootObject && FloodFriendPoints.Exists,
                        "PeopleAnimator " + friends.Length + ", figür " + friendFigures + ", kök nesne " + (friendRootObject ? "DURUYOR" : "yok") + ", " + FloodFriendPoints.DataPath + " " + (FloodFriendPoints.Exists ? "var" : "YOK"));
                    Check("E1 mission_setup_report.txt: \"Arkadaşın figürleri:\" satırı ve \"kurulumdan sonra sahnede figür 0, PeopleAnimator 0\"",
                        setupReport.Split('\n').Any(l => l.StartsWith("Arkadaşın figürleri:", StringComparison.Ordinal) && l.Contains("kurulumdan sonra sahnede figür 0, PeopleAnimator 0")), "");
                    Check("E1 requiredReports == RequiredReports(grup sayısı)", mission != null && groups > 0 && required == FloodSliceLayout.RequiredReports(groups),
                        "requiredReports " + required + ", grup " + groups + ", beklenen " + FloodSliceLayout.RequiredReports(groups));
                    bool hasSlice = setupReport.Contains("Sel dilimi:") && setupReport.Contains("Grup tablosu") && setupReport.Contains("demire m (yön)") && setupReport.Contains("Tahmini tam tur");
                    bool hasMission = setupReport.Split('\n').Any(l => l.StartsWith("Görev: çatı/balkon grubu", StringComparison.Ordinal) && l.Contains("tahmini tam tur"));
                    Check("E1 mission_setup_report.txt: \"Sel dilimi:\" (grup tablosu, uzaklık/yön, tahmini tam tur) ve \"Görev:\" satırı var, \"HATA\" yok",
                        hasSlice && hasMission && !setupReport.Contains("HATA"), "Sel dilimi " + hasSlice + ", Görev " + hasMission + ", HATA " + setupReport.Contains("HATA"));
                    Check("E4 kurulumdan sonra IsMissionScene() && IsFloodSliceInstalled()", missionScene && sliceInstalled, "görev " + missionScene + ", dilim " + sliceInstalled);
                    CheckStrippedCopy();
                }
                else
                {
                    // Figürler ancak başarılı kurulumda silinir. Başarısız kurulumda: sahnede figür varsa (harita yeni üretilmiş) hepsi açık kalır;
                    // yoksa (önceki başarılı kurulum silmiş) kurulum raporu bunu açıkça söylemelidir.
                    bool friendsKept = friends.Length >= 1 ? friendActive == friends.Length && friendFigures > 0 : setupReport.Contains("sahnede arkadaş figürü YOK");
                    Check("E1c figür kökü (varsa) açık ve figürler silinmemiş; yoksa rapor \"sahnede arkadaş figürü YOK\" der; Flood_Koyluler yok, SV_KurtarmaBotu ve Flood_Kurtarma var, director.roster boş",
                        friendsKept && nVil == 0 && roster == null && nBoat == 1 && nDir == 1 && director != null && director.roster == null,
                        "figür kökü " + friends.Length + " (etkin " + friendActive + ", figür " + friendFigures + "), köylü kökü " + nVil + ", bot " + nBoat + ", yönetici " + nDir);
                    Check("E1c requiredReports ∈ [4, 8] (telsiz yolu)", required >= 4 && required <= 8, "requiredReports " + required);
                    Check("E1c mission_setup_report.txt \"HATA: Sel dilimi köylüleri kurulamadı\" içerir", setupReport.Contains("HATA: Sel dilimi köylüleri kurulamadı"), "");
                    Check("E1c görev sahnesi ama dilim kurulu sayılmaz (AutoSetup yeniden kurmayı sorar)", missionScene && !sliceInstalled, "görev " + missionScene + ", dilim " + sliceInstalled);
                }
                foreach (string l in setupReport.Split('\n'))
                    if (l.StartsWith("Görev:", StringComparison.Ordinal) || l.StartsWith("HATA", StringComparison.Ordinal) || l.StartsWith("Tahmini tam tur", StringComparison.Ordinal) || l.StartsWith("Köylüler:", StringComparison.Ordinal) || l.StartsWith("Arkadaşın figürleri:", StringComparison.Ordinal))
                        Line("  kurulum raporu | " + l.TrimEnd());
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }
        catch (Exception e) { Fail("kurulum denetimi istisna", e.ToString()); }
        Line(allOk ? "FLOODSLICE SETUP OK" : "FLOODSLICE SETUP FAILED");
        Directory.CreateDirectory(OutDir);
        File.WriteAllText(SetupReportPath, report.ToString().Replace("\r\n", "\n"), new UTF8Encoding(false));
        Debug.Log(report.ToString());
        if (Application.isBatchMode) EditorApplication.Exit(allOk ? 0 : 1);
    }

    // E4: sahne metninin "m_Name: Flood_Koyluler" satırı çıkarılmış kopyasında dilim kurulu sayılmamalı.
    private static void CheckStrippedCopy()
    {
        bool madeDir = !Directory.Exists(VerifyDir);
        string path = VerifyDir + "/FloodSliceVerify_e4.txt";
        try
        {
            Directory.CreateDirectory(VerifyDir);
            string needle = "m_Name: " + FloodSliceLayout.VillagersRootName;
            int removed = 0;
            using (var w = new StreamWriter(path, false, new UTF8Encoding(false)))
                foreach (string l in File.ReadLines(SVBuild.ScenePath))
                {
                    if (l.Trim() == needle) { removed++; continue; }
                    w.WriteLine(l);
                }
            bool stripped = SelVadisiAutoSetup.IsFloodSliceInstalled(path);
            Check("E4 \"m_Name: Flood_Koyluler\" satırı çıkarılmış kopyada IsFloodSliceInstalled(path) false", removed >= 1 && !stripped, "çıkarılan satır " + removed + ", sonuç " + stripped);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".meta")) File.Delete(path + ".meta");
            if (madeDir && Directory.Exists(VerifyDir) && Directory.GetFileSystemEntries(VerifyDir).Length == 0)
            {
                Directory.Delete(VerifyDir);
                if (File.Exists(VerifyDir + ".meta")) File.Delete(VerifyDir + ".meta");
            }
        }
        Check("E4 kopya silindi", !File.Exists(path), path);
    }

    // ================================================================== başlangıç (edit)

    private static void Begin(bool isBatch)
    {
        if (running) { Debug.LogError("FloodSliceVerify zaten çalışıyor."); return; }
        report = new StringBuilder(); allOk = true; batch = isBatch; running = true; finishing = false; scenarioCompleted = false;
        round = 0; scenario = null; exceptions = 0; exceptionLines.Clear(); shotPaths.Clear(); savedVillagerPos.Clear();
        prevInteraction = prevProgress = prevPeople = null; virtualKeyboard = null; inputSaved = false;
        graphics = SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null;
        Line("FLOODSLICE VERIFY " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv));
        Line("Donanım: " + SystemInfo.graphicsDeviceName + " (" + SystemInfo.graphicsDeviceType + ", " + SystemInfo.graphicsMemorySize + " MB), " + SystemInfo.processorType + " (" + SystemInfo.processorCount +
             " iş parçacığı), RAM " + SystemInfo.systemMemorySize + " MB, " + SystemInfo.operatingSystem + ", Unity " + Application.unityVersion + (Application.isBatchMode ? ", batchmode" : ", editör"));
        Application.logMessageReceived -= OnLog;
        Application.logMessageReceived += OnLog;
        savedIgnoreMode = OrbitCamera.IgnoreSavedMode;

        bool ready = false;
        try
        {
            if (!graphics) Fail("grafik aygıtı", "grafikli batch gerekli (-nographics ile görüntü ve kare süresi alınamaz)");
            else
            {
                for (int i = 0; i < SceneManager.sceneCount; i++)
                    if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Açık sahnede kaydedilmemiş değişiklik var; doğrulama sahne kaydetmez.");
                ready = Prepare();
            }
        }
        catch (Exception e) { Fail("hazırlık istisna", e.ToString()); }

        if (!ready) { Complete(); return; }
        round = 1;
        SessionState.SetInt(RoundKey, round);
        OrbitCamera.IgnoreSavedMode = true;
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
        EditorApplication.playModeStateChanged -= OnPlayMode;
        EditorApplication.playModeStateChanged += OnPlayMode;
        enterStarted = EditorApplication.timeSinceStartup;
        EditorApplication.EnterPlaymode();
    }

    // Domain reload açılırsa (projede kapalı) tur verisi kaybolur: sürdürülemez.
    [InitializeOnLoadMethod]
    private static void Resume()
    {
        int r = SessionState.GetInt(RoundKey, 0);
        if (r <= 0 || running) return;
        SessionState.EraseInt(RoundKey);
        Debug.LogError("FloodSliceVerify: domain reload oldu (tur " + r + "); doğrulama sürdürülemez. FLOODSLICE VERIFY FAILED");
        if (Application.isBatchMode) EditorApplication.delayCall += () => EditorApplication.Exit(1);
    }

    private static void OnLog(string condition, string stack, LogType type)
    {
        if (type != LogType.Exception) return;
        if ((condition != null && condition.Contains("UnityEditor.Search")) || (stack != null && stack.Contains("UnityEditor.Search"))) return;
        exceptions++;
        if (exceptionLines.Count < 6) exceptionLines.Add(condition);
    }

    private static int RootCount(Scene scene, string name) { return scene.GetRootGameObjects().Count(g => g.name == name); }

    private static bool Prepare()
    {
        if (!File.Exists(SVBuild.ScenePath)) { Fail("Sel sahnesi", SVBuild.ScenePath + " yok (önce Rescue Team > Sel Vadisi > Saha Görevini Kur)"); return false; }
        var scene = EditorSceneManager.OpenScene(SVBuild.ScenePath, OpenSceneMode.Single);
        var director = UnityEngine.Object.FindAnyObjectByType<FloodRescueDirector>(FindObjectsInactive.Include);
        var hakem = UnityEngine.Object.FindAnyObjectByType<FloodInteraction>(FindObjectsInactive.Include);
        var mission = UnityEngine.Object.FindAnyObjectByType<SelVadisiMission>(FindObjectsInactive.Include);
        var orbit = UnityEngine.Object.FindAnyObjectByType<OrbitCamera>(FindObjectsInactive.Include);
        var spawn = GameObject.Find(SelVadisiMissionSetup.SpawnName);
        var roster = director != null ? director.roster : null;
        int nBoat = RootCount(scene, FloodBoatSpec.RootName), nDir = RootCount(scene, FloodSliceInstaller.DirectorName), nVil = RootCount(scene, FloodSliceLayout.VillagersRootName);
        bool ok = director != null && hakem != null && mission != null && orbit != null && spawn != null && roster != null && director.boat != null && director.seat != null && director.passengers != null &&
                  nBoat == 1 && nDir == 1 && nVil == 1 && roster.Rescuables.Count == FloodSliceLayout.RescuePeople;
        Check("Kaydedilmiş sahnede dilim kurulu (bot, yönetici, hakem, " + FloodSliceLayout.RescuePeople + " köylü, görev, doğma noktası)", ok,
            "bot " + nBoat + ", yönetici " + nDir + ", köylü kökü " + nVil + ", köylü " + (roster != null ? roster.Rescuables.Count : 0) + ", görev " + (mission != null) + ", requiredReports " + (mission != null ? mission.requiredReports : -1));
        if (!ok) return false;
        foreach (var g in roster.groups) foreach (var m in g.members) savedVillagerPos.Add(m.transform.position);
        foreach (var d in roster.decor) savedVillagerPos.Add(d.transform.position);
        savedSpawn = spawn.transform.position;
        savedMooring = director.mooringPoint;
        savedOrbitDistance = orbit.distance; savedOrbitPivot = orbit.pivotHeight;
        savedKeyboards = InputSystem.devices.Count(d => d is Keyboard);
        Line("Sahne: " + roster.groups.Count + " grup (" + string.Join("/", roster.groups.Select(g => g.members.Count.ToString(Inv))) + " kişi), dekor " + roster.decor.Count + ", demir " + V(savedMooring) +
             ", doğma " + V(savedSpawn) + ", requiredReports " + mission.requiredReports);
        for (int i = 0; i < roster.groups.Count; i++)
        {
            var g = roster.groups[i];
            Line("  grup " + (i + 1) + " key " + g.key + " " + g.spotLabel + " k " + g.members.Count + ": yanaşma " + V(g.dockPoint) + " / " + F0(g.dockYawDeg) + "°, demire " + F0(g.dockDistance) + " m, derinlik " +
                 F2(Valley.Depth(g.dockPoint.x, g.dockPoint.z)) + " m, akıntı " + F2(Valley.Flow(g.dockPoint.x, g.dockPoint.z).magnitude) + " m/s, kıyıdan görünür " + (g.visibleFromShore ? "evet" : "hayır"));
        }
        return true;
    }

    // ================================================================== Play adım makinesi

    private static void OnPlayMode(PlayModeStateChange state)
    {
        if (!running) return;
        if (state == PlayModeStateChange.EnteredPlayMode)
        {
            lastFrame = -1;
            try
            {
                Line("---- Tur " + round + ": Play (kare " + Time.frameCount + ") ----");
                string skip = Environment.GetEnvironmentVariable("FLOODSLICE_DEV_SKIP") ?? "";
                if (skip.Contains(round.ToString(Inv)))
                {
                    Fail("Tur " + round + " ATLANDI", "FLOODSLICE_DEV_SKIP=" + skip + " (yalnız geliştirme; bu koşu kabul sayılmaz)");
                    scenario = Skipped();
                }
                else scenario = round == 1 ? Round1() : round == 2 ? Round2() : Round3();
            }
            catch (Exception e) { Fail("Play başlangıcı istisna", e.ToString()); EndPlay(); }
        }
        else if (state == PlayModeStateChange.ExitingPlayMode)
        {
            if (!finishing) { Fail("Play doğrulama bitmeden durdu", "tur " + round); finishing = true; }
            scenario = null;
            RestoreInput();
        }
        else if (state == PlayModeStateChange.EnteredEditMode)
        {
            if (finishing && scenarioCompleted && round < Rounds)
            {
                round++; finishing = false; scenarioCompleted = false;
                enterStarted = EditorApplication.timeSinceStartup;   // önceki turun süresi "Play'e girilemedi" sayılmasın
                SessionState.SetInt(RoundKey, round);
                EditorApplication.delayCall += () =>
                {
                    if (!running) return;
                    try
                    {
                        enterStarted = EditorApplication.timeSinceStartup;
                        EditorApplication.EnterPlaymode();
                    }
                    catch (Exception e) { Fail("tur " + round + " hazırlığı istisna", e.ToString()); Complete(); }
                };
            }
            else Complete();
        }
    }

    private static void Tick()
    {
        if (!running) return;
        if (!EditorApplication.isPlaying)
        {
            if (!finishing && round > 0 && EditorApplication.timeSinceStartup - enterStarted > 300.0)
            {
                Fail("Play moduna girilemedi", "300 sn zaman aşımı (tur " + round + ")");
                Complete();
            }
            return;
        }
        if (finishing || scenario == null) return;
        if (Time.frameCount == lastFrame) return;   // oyun karesi başına bir adım
        lastFrame = Time.frameCount;
        try
        {
            if (EditorApplication.timeSinceStartup - enterStarted > 1800.0) throw new TimeoutException("Play 1800 sn'yi aştı (tur " + round + ")");
            if (!scenario.MoveNext()) { scenarioCompleted = true; EndPlay(); }
        }
        catch (Exception e) { Fail("Play istisna (tur " + round + ")", e.ToString()); scenarioCompleted = false; EndPlay(); }
    }

    private static IEnumerator Skipped()
    {
        yield return null;
    }

    private static void EndPlay()
    {
        if (finishing) return;
        finishing = true;
        scenario = null;
        RestoreInput();
        EditorApplication.ExitPlaymode();
    }

    private static IEnumerable Wait(float seconds)
    {
        float t = Time.time;
        while (Time.time - t < seconds) yield return null;
    }

    private static Quaternion FaceTo(Vector3 from, Vector3 to)
    {
        Vector3 d = to - from; d.y = 0f;
        return d.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(d.normalized, Vector3.up) : Quaternion.identity;
    }

    // ================================================================== ortak bağlam

    private sealed class Ctx
    {
        public SelVadisiMission mission; public FloodRescueDirector director; public FloodInteraction hakem; public FloodBoatSeat seat; public FloodPassengers pax;
        public FloodVillagerRoster roster; public FloodBoat boat; public ThirdPersonPlayer player; public PlayerInputReader reader; public PlayerInteraction pi;
        public PlayerFallRespawn fall; public OrbitCamera orbit; public CharacterController cc;
    }

    private static Ctx MakeCtx()
    {
        var c = new Ctx { mission = SelVadisiMission.Instance, director = UnityEngine.Object.FindAnyObjectByType<FloodRescueDirector>(), hakem = UnityEngine.Object.FindAnyObjectByType<FloodInteraction>() };
        if (c.mission == null || c.director == null || c.hakem == null) throw new InvalidOperationException("Görev / yönetici / hakem hazır değil.");
        c.seat = c.director.seat; c.pax = c.director.passengers; c.roster = c.director.roster; c.boat = c.director.boat; c.player = c.seat.player;
        if (c.seat == null || c.pax == null || c.roster == null || c.boat == null || c.player == null) throw new InvalidOperationException("Koltuk / yolcu çekirdeği / kadro / bot / oyuncu yok.");
        c.reader = c.player.GetComponent<PlayerInputReader>(); c.pi = c.player.GetComponent<PlayerInteraction>(); c.fall = c.player.GetComponent<PlayerFallRespawn>();
        c.cc = c.player.GetComponent<CharacterController>(); c.orbit = c.seat.orbitCamera;
        return c;
    }

    private static IEnumerable<FloodVillager> AllVillagers(FloodVillagerRoster roster)
    {
        foreach (var g in roster.groups) foreach (var m in g.members) yield return m;
        foreach (var d in roster.decor) yield return d;
    }

    /// Her turun başı (Time.time ≥ 2.5): E3a ölçütleri + bir önceki turdan durum sızmadığı.
    private static IEnumerable StartState(Ctx c, int r)
    {
        float maxMoorDev = 0f;
        while (Time.time < StartCheckAt) { maxMoorDev = Mathf.Max(maxMoorDev, HDist(c.boat.transform.position, savedMooring)); yield return null; }
        maxMoorDev = Mathf.Max(maxMoorDev, HDist(c.boat.transform.position, savedMooring));
        float spawnErr = Vector3.Distance(c.player.transform.position, savedSpawn);
        int notWaiting = 0, waving = 0, vi = 0; float maxPosErr = 0f;
        foreach (var v in AllVillagers(c.roster))
        {
            if (v == null) { notWaiting++; vi++; continue; }
            if (v.Pose != RescuePose.Waiting) notWaiting++;
            if (!v.decor && v.animator != null && v.animator.GetCurrentAnimatorStateInfo(0).IsName(FloodVillager.StateWave)) waving++;
            if (vi < savedVillagerPos.Count) maxPosErr = Mathf.Max(maxPosErr, Vector3.Distance(v.transform.position, savedVillagerPos[vi]));
            vi++;
        }
        string hud = c.mission.ObjectiveText ?? "";
        Check((r == 1 ? "E3a" : "Tur " + r + " başlangıcı") + " " + F1(StartCheckAt) + " sn: oyuncu doğma noktasında (≤ 0.1 m), bot demirde (≤ 0.3 m), WaterRespawns 0, HUD \"Kurtarılan: 0 / 20\", tüm köylüler Waiting, en az biri Wave",
            spawnErr <= 0.1f && maxMoorDev <= 0.3f && c.mission.WaterRespawns == 0 && hud.Contains(SelVadisiMission.HudRescuePrefix + "0 / " + FloodSliceLayout.RescuePeople) && notWaiting == 0 && waving >= 1,
            "oyuncu sapması " + F3(spawnErr) + " m, bot sapması en çok " + F3(maxMoorDev) + " m, su " + c.mission.WaterRespawns + ", Waiting olmayan " + notWaiting + ", Wave durumunda " + waving + ", HUD: " + hud.Replace("\n", " | "));

        // sızıntı: sayaçlar, bağlar, konumlar, oyuncu ve kamera, çalışma zamanı nesneleri, girdi aygıtları
        bool links = ReferenceEquals(FloodLink.Interaction, c.hakem) && ReferenceEquals(FloodLink.Progress, c.director) && ReferenceEquals(FloodLink.People, c.roster);
        bool fresh = r == 1 || (!ReferenceEquals(FloodLink.Interaction, prevInteraction) && !ReferenceEquals(FloodLink.Progress, prevProgress) && !ReferenceEquals(FloodLink.People, prevPeople));
        int beacons = UnityEngine.Object.FindObjectsByType<SelVadisiBeacon>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length;
        int trackers = UnityEngine.Object.FindObjectsByType<FieldMissionTracker>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length;
        int markers = UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None).Count(t => t.name == FloodRescueDirector.MarkerName);
        var deliveredRoot = GameObject.Find(FloodPassengers.DeliveredRootName);
        int deliveredChildren = deliveredRoot != null ? deliveredRoot.transform.childCount : 0;
        int keyboards = InputSystem.devices.Count(d => d is Keyboard);
        bool playerFree = c.player.transform.parent == null && c.player.enabled && (c.reader == null || c.reader.enabled) && (c.pi == null || c.pi.enabled) && (c.cc == null || c.cc.enabled) && !c.player.IsDown;
        bool camOk = c.orbit == null || (Mathf.Approximately(c.orbit.distance, savedOrbitDistance) && Mathf.Approximately(c.orbit.pivotHeight, savedOrbitPivot) && c.orbit.obstructionIgnoreRoot != c.boat.transform);
        bool counters = c.director.Delivered == 0 && c.director.GroupsDelivered == 0 && c.director.Aboard == 0 && c.director.Recoveries == 0 && c.director.TargetIndex == 0 && !c.director.TargetTouched && !c.director.Busy &&
                        !c.director.AutoMoored && c.pax.Count == 0 && c.seat.Boardings == 0 && c.seat.Exits == 0 && !c.seat.PlayerAboard && !FloodLink.PlayerAboard && !FloodLink.RescueComplete &&
                        c.mission.Reported == 0 && c.mission.PeopleReported == 0 && !c.mission.IsFinished && !c.mission.Succeeded && c.mission.DownedRespawns == 0 && (c.fall == null || c.fall.Respawns == 0);
        bool boatOk = c.boat.Mode == BoatMode.Moored && Mathf.Abs(c.boat.Payload) <= 1e-3f && Mathf.Abs(c.boat.Body.mass - c.boat.hullMass) <= 1e-3f && Vector3.Distance(c.boat.MooringPoint, savedMooring) <= 1e-3f &&
                      Vector3.Dot(c.boat.transform.up, Vector3.up) >= 0.98f;
        Check("Tur " + r + " durum sızıntısı yok: FloodLink bu turun bileşenleri" + (r > 1 ? " (öncekilerden farklı)" : "") + ", sayaçlar 0, köylüler kurulum konumunda (≤ 1e-3), bot demirde/boş, oyuncu ve kamera serbest, işaret/sanal klavye artığı yok",
            links && fresh && counters && boatOk && playerFree && camOk && maxPosErr <= 1e-3f && vi == savedVillagerPos.Count && beacons == 0 && trackers == 0 && markers == 1 && deliveredChildren == 0 && keyboards == savedKeyboards,
            "bağlar " + links + ", yeni örnek " + fresh + ", sayaçlar " + counters + " (Delivered " + c.director.Delivered + ", Reported " + c.mission.Reported + ", biniş " + c.seat.Boardings + ", bitti " + c.mission.IsFinished +
            "), bot " + boatOk + " (mod " + c.boat.Mode + ", yük " + F1(c.boat.Payload) + ", kütle " + F1(c.boat.Body.mass) + "), oyuncu serbest " + playerFree + ", kamera " + camOk + ", köylü konum sapması " +
            maxPosErr.ToString("E1", Inv) + " (" + vi + "/" + savedVillagerPos.Count + "), turuncu işaret " + beacons + ", takipçi " + trackers + ", mavi işaret " + markers + ", kurtarılan kökü çocuğu " + deliveredChildren +
            ", klavye " + keyboards + "/" + savedKeyboards + ", son bildirim '" + GameNotice.LastMessage + "'");
        prevInteraction = FloodLink.Interaction; prevProgress = FloodLink.Progress; prevPeople = FloodLink.People;
    }

    // ================================================================== görüntü

    private static void Shoot(string name, Vector3 pos, Vector3 look, float fov, int w = 1280, int h = 720)
    {
        if (!graphics) return;
        var go = new GameObject("FloodSliceVerify_Kamera");
        try
        {
            var cam = go.AddComponent<Camera>();
            cam.nearClipPlane = 0.1f; cam.farClipPlane = 900f; cam.fieldOfView = fov;
            go.transform.position = pos;
            go.transform.rotation = Quaternion.LookRotation(look - pos, Vector3.up);
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = rt;
            cam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            Directory.CreateDirectory(OutDir);
            string path = OutDir + "/" + name + ".png";
            File.WriteAllBytes(path, tex.EncodeToPNG());
            shotPaths.Add(path);
            cam.targetTexture = null;
            UnityEngine.Object.Destroy(tex);
            rt.Release();
            UnityEngine.Object.Destroy(rt);
        }
        catch (Exception e) { Warn("görüntü alınamadı: " + name, e.Message); }
        finally { UnityEngine.Object.Destroy(go); }
    }

    // ================================================================== kare süresi

    private sealed class FrameStats
    {
        private readonly List<double> ms = new List<double>();
        private double last = -1.0;
        public int Count { get { return ms.Count; } }
        public void Reset() { last = -1.0; }
        public void Mark()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (last >= 0.0) ms.Add((now - last) * 1000.0);
            last = now;
        }
        public string Summary()
        {
            if (ms.Count == 0) return "örnek yok";
            var sorted = ms.OrderBy(x => x).ToList();
            double mean = sorted.Average();
            int worstN = Mathf.Max(1, Mathf.CeilToInt(sorted.Count * 0.01f));
            double worstMean = sorted.Skip(sorted.Count - worstN).Average();
            double p99 = sorted[Mathf.Clamp(Mathf.CeilToInt(sorted.Count * 0.99f) - 1, 0, sorted.Count - 1)];
            return sorted.Count + " kare, ortalama " + mean.ToString("F2", Inv) + " ms (" + (1000.0 / mean).ToString("F0", Inv) + " kare/sn), ortanca " + sorted[sorted.Count / 2].ToString("F2", Inv) +
                   " ms, %99 " + p99.ToString("F2", Inv) + " ms, en kötü %1 ortalaması " + worstMean.ToString("F2", Inv) + " ms (" + worstN + " kare), en kötü " + sorted[sorted.Count - 1].ToString("F2", Inv) + " ms";
        }
    }

    private static void ForceRender(Camera cam, RenderTexture rt, Texture2D one)
    {
        var prevTarget = cam.targetTexture;
        cam.targetTexture = rt;
        cam.Render();
        cam.targetTexture = prevTarget;
        cam.ResetAspect();
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        one.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);   // GPU'nun kareyi bitirmesini bekletir
        RenderTexture.active = prev;
    }

    // ================================================================== ışınlamalı yardımcılar (test kancası)

    private sealed class LoadResult { public int k; public float seenAt = -1f, seconds = -1f; public string hint = ""; }

    private static IEnumerable TeleportLoad(Ctx c, LoadResult res, Action atDock = null)
    {
        c.seat.SetTestInput(false);
        c.boat.PlaceOnWater(c.director.DockPoint, c.director.DockYawDeg);
        float t0 = Time.time;
        while (Time.time - t0 < 1.5f)
        {
            yield return null;
            if (c.hakem.Current == FloodInteraction.FloodAction.Load) { res.seenAt = Time.time - t0; res.hint = c.hakem.Hint; break; }
        }
        if (atDock != null) atDock();
        if (!c.director.CanLoad(out int want)) yield break;
        res.k = want;
        c.hakem.PressForTest();
        t0 = Time.time;
        while (Time.time - t0 < 0.6f * want + 2.5f + 5f)
        {
            yield return null;
            if (c.pax.Count == want && !c.pax.Busy) { res.seconds = Time.time - t0; break; }
        }
        yield return null; yield return null;
    }

    private sealed class UnloadResult { public int k, before, after; public float seenAt = -1f, seconds = -1f; }

    private static IEnumerable TeleportUnload(Ctx c, UnloadResult res)
    {
        c.seat.SetTestInput(false);
        c.boat.PlaceOnWater(c.director.mooringPoint, c.director.mooringYawDeg);
        float t0 = Time.time;
        while (Time.time - t0 < 1.5f)
        {
            yield return null;
            if (c.hakem.Current == FloodInteraction.FloodAction.Unload) { res.seenAt = Time.time - t0; break; }
        }
        res.k = c.pax.Count; res.before = c.director.Delivered;
        c.hakem.PressForTest();
        t0 = Time.time;
        while (Time.time - t0 < 0.5f * res.k + 3f + 5f)
        {
            yield return null;
            if (c.director.Delivered == res.before + res.k && c.director.Aboard == 0 && !c.pax.Busy) { res.seconds = Time.time - t0; break; }
        }
        yield return null; yield return null;
        res.after = c.director.Delivered;
    }

    // Göz noktasından verilen gruba bakışta başka bir bildirilmemiş grup bakış konisine giriyor mu (ReportAlong yanlış grubu seçmesin).
    private static bool OtherGroupInCone(SelVadisiMission mission, int target, Vector3 eye)
    {
        Vector3 f = (mission.GroupCenter(target) - eye).normalized;
        for (int j = 0; j < mission.GroupCount; j++)
        {
            if (j == target || mission.GroupReported(j)) continue;
            Vector3 d = mission.GroupCenter(j) - eye;
            float dist = d.magnitude;
            if (dist > mission.reportRange + 2f || dist < 0.5f) continue;
            float limit = mission.aimAngle + 12f * Mathf.Clamp01(1f - dist / 15f);
            if (Vector3.Angle(f, d) <= limit + 2f) return true;
        }
        return false;
    }

    private static int MissionIndex(SelVadisiMission mission, int key)
    {
        for (int i = 0; i < mission.GroupCount; i++) if (mission.GroupKey(i) == key) return i;
        return -1;
    }

    // ================================================================== botta oturma ölçümü (E3f)

    private sealed class SeatSample
    {
        public FloodVillager v; public int slot; public bool bench; public Transform slotT; public Transform[] bones;
        public int hipsLow, stateOk;
        public readonly List<Vector3> hips = new List<Vector3>(), footL = new List<Vector3>(), footR = new List<Vector3>();
        public Vector3[] local;
    }

    private static float MaxDeviation(List<Vector3> samples)
    {
        if (samples.Count == 0) return float.MaxValue;
        Vector3 mean = Vector3.zero;
        foreach (var s in samples) mean += s;
        mean /= samples.Count;
        float worst = 0f;
        foreach (var s in samples) worst = Mathf.Max(worst, Vector3.Distance(s, mean));
        return worst;
    }

    // ================================================================== tur 1: brief E3 a-j

    private static IEnumerator Round1()
    {
        yield return null;
        var c = MakeCtx();
        var mission = c.mission; var director = c.director; var hakem = c.hakem; var seat = c.seat; var pax = c.pax; var roster = c.roster; var boat = c.boat; var player = c.player;
        // ofisten gelinmiş gibi bir köprü oturumu (SelVadisiVerify ile aynı): takipçi görevi FieldMission.Current üzerinden okur
        var session = new MissionBridge.Session { jobId = "selvadisi", jobTitle = "Sel Vadisi: Mahsur Kalanlar", fieldScene = SelVadisiMissionSetup.SceneName, officeScene = "-", jobPayment = 1900, distanceKm = 64f };
        Vector3 moor = director.mooringPoint; float moorYaw = director.mooringYawDeg;
        Vector3 openWater = moor + new Vector3(30f, 0f, 0f);
        int G = roster.groups.Count;

        // ---- a ----
        foreach (var w in StartState(c, 1)) yield return null;
        var tracker = new GameObject("FloodSliceVerify_FieldTracker").AddComponent<FieldMissionTracker>();
        tracker.Setup(session);
        Check("E3a başlangıç bildirimi ve hedef: ilk grup, TargetCount 20, görev grupları köylülerden",
            director.HasTarget && director.TargetIndex == 0 && director.TargetCount == FloodSliceLayout.RescuePeople && mission.GroupsFromRescuables && mission.GroupCount == G,
            "hedef " + director.TargetIndex + " (" + director.TargetLabel + "), TargetCount " + director.TargetCount + ", görev grubu " + mission.GroupCount + " / " + G + ", gereken bildirim " + mission.Required);
        {
            var g = roster.groups[0];
            Vector3 dir = g.dockPoint - g.center; dir.y = 0f; dir.Normalize();
            Shoot("dilim_cati", g.center + dir * 5.5f + Vector3.up * 1.2f, g.center - Vector3.up * 0.35f, 50f);
        }
        for (int i = 0; i < 5; i++) yield return null;

        // ---- b: telsiz (hedef olmayan, kıyıdan görülen grup) ----
        int reportedGroup = -1; Vector3 reportEye = Vector3.zero; int tried = 0;
        for (int gi = 1; gi < G && reportedGroup < 0; gi++)
        {
            int mi = MissionIndex(mission, roster.groups[gi].key);
            if (mi < 0 || roster.groups[gi].key == director.TargetGroupKey) continue;
            Vector3 ctr = mission.GroupCenter(mi);
            float range = mission.reportRange - 2f;
            var cands = new List<Vector3>();
            for (float x = ctr.x - range; x <= ctr.x + range; x += 3f)
                for (float z = ctr.z - range; z <= ctr.z + range; z += 3f)
                    if (Valley.Depth(x, z) < -0.3f)
                    {
                        Vector3 eye = new Vector3(x, Valley.TerrainHeight(x, z) + 1.4f, z);
                        if ((eye - ctr).magnitude <= range) cands.Add(eye);
                    }
            foreach (var eye in cands.OrderBy(e => (e - ctr).sqrMagnitude))
            {
                tried++;
                if (!mission.GroupVisibleFrom(mi, eye) || OtherGroupInCone(mission, mi, eye)) continue;
                if (mission.ReportAlong(eye, ctr - eye) && mission.GroupReported(mi)) { reportedGroup = gi; reportEye = eye; }
                break;
            }
        }
        yield return null;
        int beaconsB = UnityEngine.Object.FindObjectsByType<SelVadisiBeacon>().Length;
        Check("E3b telsiz: hedef OLMAYAN, kıyıdan görülen bir gruba ReportAlong → Reported 1",
            reportedGroup > 0 && mission.Reported == 1 && beaconsB == 1 && roster.groups[reportedGroup].key != director.TargetGroupKey,
            reportedGroup > 0 ? "grup " + (reportedGroup + 1) + " (key " + roster.groups[reportedGroup].key + "), kuru göz noktası " + V(reportEye) + " (" + F0(Vector3.Distance(reportEye, roster.groups[reportedGroup].center)) + " m), bildirilen " +
                                mission.Reported + " / " + mission.Required + ", işaret " + beaconsB : "bildirilebilen hedef dışı grup bulunamadı (" + tried + " göz noktası denendi), bildirilen " + mission.Reported);

        // ---- c: biniş ----
        Vector3 spot = seat.boardingSpot.position;
        player.Teleport(spot, FaceTo(spot, boat.transform.position));
        float t = Time.time; string missionHint = "";
        while (Time.time - t < 2f)
        {
            yield return null;
            if (hakem.Current == FloodInteraction.FloodAction.Board) { yield return null; missionHint = mission.Hint; break; }
        }
        int reported0 = mission.Reported, presses0 = c.reader != null ? c.reader.InteractPresses : -1;
        hakem.PressForTest();
        t = Time.time;
        while (Time.time - t < 1f) { yield return null; if (seat.PlayerAboard) break; }
        Check("E3c biniş noktasında (yüz bota) mission.Hint == \"E: Bota bin\"; PressForTest → PlayerAboard; Reported değişmedi",
            missionHint == FloodRescueDirector.HintBoard && seat.PlayerAboard && FloodLink.PlayerAboard && mission.Reported == reported0 && boat.Mode == BoatMode.Driven && (c.reader == null || c.reader.InteractPresses == presses0),
            "görev ipucu '" + missionHint + "', botta " + seat.PlayerAboard + ", bildirilen " + reported0 + " → " + mission.Reported + ", mod " + boat.Mode);

        // ---- d: gerçek fizikle 20 sn sürüş (boş bot) + j kare süresi ----
        foreach (var w in Wait(seat.lockoutSeconds + 0.1f)) yield return null;
        boat.PlaceOnWater(openWater, 0f);
        yield return null;
        int water0 = mission.WaterRespawns, rec0 = director.Recoveries;
        float minUp = 1f, maxSpeed = 0f; int framesD = 0;
        var statsD = new FrameStats();
        float tD = Time.time; Vector3 startD = boat.transform.position;
        while (Time.time - tD < 20f)
        {
            seat.SetTestInput(true, 1f, 0.6f * Mathf.Sin(2f * Mathf.PI * 0.2f * (Time.time - tD)));
            yield return null;
            statsD.Mark();
            framesD++;
            minUp = Mathf.Min(minUp, Vector3.Dot(boat.transform.up, Vector3.up));
            maxSpeed = Mathf.Max(maxSpeed, boat.HorizontalSpeed);
        }
        seat.SetTestInput(false);
        int animators = UnityEngine.Object.FindObjectsByType<Animator>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Count(a => a.isActiveAndEnabled);
        Check("E3d demir + 30 m x'ten 20 sn SetTestInput(true, 1, 0.6·sin(2π·0.2t)) gerçek fizik: her kare dot(up_bot, up) ≥ 0.85; WaterRespawns 0",
            minUp >= 0.85f && mission.WaterRespawns == water0 && mission.WaterRespawns == 0 && director.Recoveries == rec0 && framesD > 100 && seat.PlayerAboard,
            "en küçük up·y " + F3(minUp) + ", " + framesD + " kare, en yüksek hız " + F2(maxSpeed) + " m/s, yol (kuş uçuşu) " + F0(HDist(startD, boat.transform.position)) + " m, su " + mission.WaterRespawns + ", demire çekme " + (director.Recoveries - rec0));
        Line("  E3j (bilgi, çizim zorlanmadan; batchmode oyun görünümü çizmez): " + statsD.Summary() + "; sahnedeki etkin Animator " + animators);

        // ---- N5-4: "bota al" ölçütü yanaşma noktası — evin arkasından (grup merkezine ≤ 13 m ama yanaşma noktasından uzak) açılmaz ----
        {
            var n4g = roster.groups[director.TargetIndex];
            Vector3 n4Best = Vector3.zero; float n4Dock = -1f; int n4Cand = 0;
            for (float r = 4f; r <= 12.5f; r += 1.5f)
                for (int a = 0; a < 24; a++)
                {
                    float ang = a * 15f * Mathf.Deg2Rad;
                    Vector3 p = new Vector3(n4g.center.x + Mathf.Sin(ang) * r, 0f, n4g.center.z + Mathf.Cos(ang) * r);
                    float dd = HDist(p, n4g.dockPoint);
                    if (dd < director.loadRange + 1.5f) continue;
                    if (ProbeDepthMin(c, p.x, p.z, 1.5f) < 1.0f || BoxBlocked(c, p.x, p.z, 2.6f)) continue;
                    n4Cand++;
                    if (dd > n4Dock) { n4Dock = dd; n4Best = p; }
                }
            if (n4Dock < 0f) Fail("N5-4 evin arkasında ölçüm noktası", "grup merkezine ≤ 12.5 m, yanaşma noktasına > " + F1(director.loadRange + 1.5f) + " m, derin ve boş su noktası bulunamadı");
            else
            {
                seat.SetTestInput(false);
                boat.PlaceOnWater(n4Best, n4g.dockYawDeg);
                float n4T = Time.time, n4Speed = 0f; int n4Frames = 0, n4Load = 0; string n4Hint = "";
                while (Time.time - n4T < 2f)
                {
                    yield return null;
                    n4Frames++;
                    if (hakem.Current == FloodInteraction.FloodAction.Load) n4Load++;
                    n4Speed = Mathf.Max(n4Speed, boat.HorizontalSpeed);
                    n4Hint = hakem.Hint;
                }
                Vector3 n4Pos = boat.transform.position;
                float n4Center = HDist(n4Pos, n4g.center), n4DockNow = HDist(n4Pos, n4g.dockPoint);
                var n4Marker = GameObject.Find(FloodRescueDirector.MarkerName);
                Transform n4Buoy = n4Marker != null ? n4Marker.transform.Find(FloodRescueDirector.DockMarkerName) : null;
                float n4BuoyErr = n4Buoy != null ? HDist(n4Buoy.position, n4g.dockPoint) : float.MaxValue;
                Check("N5-4 evin arkasında (grup merkezine ≤ 13 m — eski kuralla açılırdı —, yanaşma noktasına > loadRange " + F0(director.loadRange) + " m), bot durgun (≤ " + F1(director.dockMaxSpeed) +
                      " m/s): 2 sn boyunca 'al' AÇILMADI; ipucu yanaşma noktasını gösteriyor; mavi şamandıra yanaşma noktasında (≤ 0.05 m)",
                    n4Load == 0 && n4Frames > 20 && n4Center <= 13f && n4DockNow > director.loadRange && n4Speed <= director.dockMaxSpeed && n4Hint.StartsWith(FloodRescueDirector.HintDockPrefix, StringComparison.Ordinal) &&
                    n4BuoyErr <= 0.05f && n4Buoy.GetComponentsInChildren<Renderer>().Length >= 2,
                    "bot " + V(n4Pos) + ": grup merkezine " + F1(n4Center) + " m, yanaşma noktasına " + F1(n4DockNow) + " m, en yüksek hız " + F2(n4Speed) + " m/s, 'al' açık kare " + n4Load + " / " + n4Frames + ", ipucu '" + n4Hint +
                    "', şamandıra sapması " + (n4Buoy != null ? F3(n4BuoyErr) + " m" : "şamandıra yok") + ", aday nokta " + n4Cand);
            }
        }

        // ---- e-h: yükle, (ilk seferde f: botta oturma), indir; hedef grup tamamlanana dek ----
        int trips = 0; bool seatMeasured = false;
        int targetKey0 = director.TargetGroupKey;
        while (director.GroupsDelivered < 1 && trips < 3)
        {
            trips++;
            var g = roster.groups[director.TargetIndex];
            int kWant = Mathf.Min(director.RemainingAtSpot, FloodBoatSpec.EnabledSlotCount);
            var load = new LoadResult();
            Action atDock = null;
            if (trips == 1)
                atDock = () =>
                {
                    Vector3 away = g.dockPoint - g.center; away.y = 0f; away.Normalize();
                    Shoot("dilim_yanasma", g.dockPoint + away * 10f + Vector3.up * (g.center.y - g.dockPoint.y + 3f), g.center - Vector3.up * 0.5f, 55f);
                };
            foreach (var w in TeleportLoad(c, load, atDock)) yield return null;
            int mg = MissionIndex(mission, g.key);
            Vector3 eye = boat.transform.position + Vector3.up * 2.5f;
            bool coneClean = mg >= 0 && !OtherGroupInCone(mission, mg, eye);
            int rep0 = mission.Reported;
            bool along = coneClean && mission.ReportAlong(eye, mission.GroupCenter(mg) - eye);
            Check("E3e sefer " + trips + ": PlaceOnWater(DockPoint) → PressForTest → k = min(hedef grup kişi, kapasite) kişi ≤ 0.6k + 2.5 sn içinde botta; hedef grup telsizle bildirilemez",
                load.k == kWant && load.k > 0 && load.seconds >= 0f && load.seconds <= 0.6f * load.k + 2.5f && pax.Count == load.k && mg >= 0 && coneClean && !along && !mission.GroupReported(mg) && mission.Reported == rep0 &&
                FloodLink.IsRescueGroup(g.key),
                "grup " + (director.TargetIndex + 1) + " key " + g.key + ", k " + load.k + " (beklenen " + kWant + "), Load ipucu " + (load.seenAt >= 0f ? F3(load.seenAt) + " sn'de '" + load.hint + "'" : "görülmedi") + ", biniş süresi " + F2(load.seconds) +
                " sn (sınır " + F1(0.6f * load.k + 2.5f) + "), ReportAlong " + along + (coneClean ? "" : " (bakış konisinde başka grup: ölçülemedi)") + ", bildirilen " + rep0 + " → " + mission.Reported);

            if (!seatMeasured && pax.Count > 0)
            {
                // ---- f: gerçek botta oturma ----
                seatMeasured = true;
                var people = new List<SeatSample>();
                foreach (var v in pax.Aboard.OfType<FloodVillager>())
                {
                    int s = pax.SlotOf(v);
                    var p = new SeatSample { v = v, slot = s, bench = s >= 0 && FloodBoatSpec.SlotOnBench[s], slotT = boat.PassengerSlot(s) };
                    p.bones = FloodVillagerBuilder.MeasuredBones.Select(b => v.animator != null ? v.animator.GetBoneTransform(b) : null).ToArray();
                    p.local = new Vector3[p.bones.Length];
                    people.Add(p);
                }
                bool bonesOk = people.Count > 0 && people.All(p => p.slotT != null && p.bones.All(b => b != null));
                boat.PlaceOnWater(openWater, 0f);
                yield return null;
                float tF = Time.time, xOver = float.MinValue, zMin = float.MaxValue, zMax = float.MinValue, minPivot = float.MaxValue, minUpF = 1f;
                string xWorst = "", pivotWorst = ""; bool nan = false; int counted = 0;
                int hipsIndex = Array.IndexOf(FloodVillagerBuilder.MeasuredBones, HumanBodyBones.Hips), lf = Array.IndexOf(FloodVillagerBuilder.MeasuredBones, HumanBodyBones.LeftFoot),
                    rf = Array.IndexOf(FloodVillagerBuilder.MeasuredBones, HumanBodyBones.RightFoot);
                while (bonesOk && Time.time - tF < 20f)
                {
                    seat.SetTestInput(true, 1f, 0.6f * Mathf.Sin(2f * Mathf.PI * 0.2f * (Time.time - tF)));
                    yield return null;
                    minUpF = Mathf.Min(minUpF, Vector3.Dot(boat.transform.up, Vector3.up));
                    if (Time.time - tF < 1f) continue;   // ısınma
                    counted++;
                    Transform root = boat.transform;
                    foreach (var p in people)
                    {
                        for (int b = 0; b < p.bones.Length; b++)
                        {
                            Vector3 l = root.InverseTransformPoint(p.bones[b].position);
                            p.local[b] = l;
                            if (float.IsNaN(l.x) || float.IsNaN(l.y) || float.IsNaN(l.z) || float.IsInfinity(l.x) || float.IsInfinity(l.y) || float.IsInfinity(l.z)) { nan = true; continue; }
                            float over = Mathf.Abs(l.x) - FloodBoatSpec.InteriorHalfWidthAt(l.z);
                            if (over > xOver) { xOver = over; xWorst = p.v.variant + "@" + p.slot + " " + FloodVillagerBuilder.MeasuredBones[b]; }
                            if (l.z < zMin) zMin = l.z;
                            if (l.z > zMax) zMax = l.z;
                        }
                        Vector3 hipsSlot = p.slotT.InverseTransformPoint(p.bones[hipsIndex].position);
                        if (hipsSlot.y < 0.70f) p.hipsLow++;
                        if (p.v.animator.GetCurrentAnimatorStateInfo(0).IsName(p.bench ? FloodVillager.StateBenchSit : FloodVillager.StateFloorSit)) p.stateOk++;
                        p.hips.Add(hipsSlot);
                        p.footL.Add(p.slotT.InverseTransformPoint(p.bones[lf].position));
                        p.footR.Add(p.slotT.InverseTransformPoint(p.bones[rf].position));
                    }
                    for (int i = 0; i < people.Count; i++)
                        for (int j = i + 1; j < people.Count; j++)
                            for (int x = 0; x < people[i].local.Length; x++)
                                for (int y = 0; y < people[j].local.Length; y++)
                                {
                                    float d = Vector3.Distance(people[i].local[x], people[j].local[y]);
                                    if (d < minPivot)
                                    {
                                        minPivot = d;
                                        pivotWorst = people[i].v.variant + "@" + people[i].slot + " " + FloodVillagerBuilder.MeasuredBones[x] + " ↔ " + people[j].v.variant + "@" + people[j].slot + " " + FloodVillagerBuilder.MeasuredBones[y];
                                    }
                                }
                }
                {
                    Transform bt = boat.transform;
                    Shoot("dilim_botta_yan", bt.position + bt.right * 4.2f + bt.forward * 3.0f + Vector3.up * 2.1f, bt.position + bt.forward * 0.4f + Vector3.up * 0.7f, 45f);
                }
                seat.SetTestInput(false);
                float lowRatio = counted > 0 && people.Count > 0 ? people.Min(p => p.hipsLow / (float)counted) : 0f, stateRatio = counted > 0 && people.Count > 0 ? people.Min(p => p.stateOk / (float)counted) : 0f;
                float hipsDev = people.Count > 0 ? people.Max(p => MaxDeviation(p.hips)) : float.MaxValue, footDev = people.Count > 0 ? people.Max(p => Mathf.Max(MaxDeviation(p.footL), MaxDeviation(p.footR))) : float.MaxValue;
                bool stillSeated = people.All(p => p.v.Pose == RescuePose.Seated && p.v.transform.parent == p.slotT && p.v.transform.localPosition.magnitude <= 1e-4f);
                string who = string.Join(", ", people.Select(p => p.v.variant + "@" + p.slot + (p.bench ? "(oturak)" : "(zemin)")));
                Check("E3f ön koşul: her yolcuda Hips yuva-yerel y < 0.70 ve Animator durumu BenchSit/FloorSit (≥ %99 kare)", bonesOk && counted > 100 && lowRatio >= 0.99f && stateRatio >= 0.99f,
                    who + "; kalça alçak oranı en az %" + F1(lowRatio * 100f) + ", durum oranı en az %" + F1(stateRatio * 100f) + ", " + counted + " kare, kemikler eşli " + bonesOk);
                Check("E3f gerçek botta 20 sn sürüş: Hips yuva-yerel sapma ≤ 0.06 m, Foot ≤ 0.08 m, NaN yok, 19 kemik bot yerel |x| ≤ yarı genişlik + 0.05 ve z ∈ [" + F2(FloodBoatSpec.InteriorZMin) + ", " + F2(FloodBoatSpec.InteriorZMax) +
                      "]" + (people.Count >= 2 ? ", kişiler arası kemik ≥ 0.10 m" : ""),
                    bonesOk && counted > 100 && !nan && hipsDev <= 0.06f && footDev <= 0.08f && xOver <= 0.05f && zMin >= FloodBoatSpec.InteriorZMin && zMax <= FloodBoatSpec.InteriorZMax && (people.Count < 2 || minPivot >= 0.10f) && stillSeated,
                    "Hips sapması en çok " + F3(hipsDev) + " m, Foot " + F3(footDev) + " m, NaN " + nan + ", |x| − yarı genişlik en çok " + F3(xOver) + " (" + xWorst + "), z [" + F3(zMin) + ", " + F3(zMax) + "]" +
                    (people.Count >= 2 ? ", kişiler arası en yakın kemik " + F3(minPivot) + " m (" + pivotWorst + ")" : "") + ", sürüşte en küçük up·y " + F3(minUpF) + ", sonda yuvada " + stillSeated);
            }

            // ---- h: indirme ----
            var unload = new UnloadResult();
            foreach (var w in TeleportUnload(c, unload)) yield return null;
            string hud = mission.ObjectiveText ?? "";
            Check("E3h sefer " + trips + ": PlaceOnWater(mooringPoint) → PressForTest (indir) → Delivered == k; HUD \"Kurtarılan: k / 20\"",
                unload.k == load.k && unload.seconds >= 0f && unload.after == unload.before + unload.k && director.Aboard == 0 && hud.Contains(SelVadisiMission.HudRescuePrefix + director.Delivered + " / " + FloodSliceLayout.RescuePeople),
                "Unload ipucu " + (unload.seenAt >= 0f ? F3(unload.seenAt) + " sn'de" : "görülmedi") + ", iniş süresi " + F2(unload.seconds) + " sn, Delivered " + unload.before + " → " + unload.after + ", HUD: " + hud.Replace("\n", " | "));
        }
        Check("E3h hedef grup tamam: GroupsDelivered 1, mission.RescueComplete, yeni hedef sıradaki grup", director.GroupsDelivered == 1 && mission.RescueComplete && director.TargetGroupKey != targetKey0 && director.TargetIndex == 1,
            trips + " sefer, GroupsDelivered " + director.GroupsDelivered + ", RescueComplete " + mission.RescueComplete + ", hedef indeks " + director.TargetIndex + ", bildirim '" + GameNotice.LastMessage + "'");
        {
            float ex = Valley.PadEdgeX, zc = FloodSliceLayout.PadCenterZ, wl = Valley.WaterLevel(zc);
            Shoot("dilim_pad", new Vector3(ex + 4.5f, wl + 4.5f, zc - 2.5f), new Vector3(ex - 10f, wl + 1.0f, zc - 9.5f), 60f);
        }

        // ---- N5-2: indirmeden sonra otomatik demirde, bot biniş noktasını kendi gövdesiyle kapatsa da "in" açılır ve güvenli yere inilir ----
        {
            Vector3[] n2Off = { new Vector3(-0.95f, 0f, -0.8f), new Vector3(-0.6f, 0f, 0f), new Vector3(-0.9f, 0f, 0.9f), new Vector3(0f, 0f, 0f), new Vector3(-0.4f, 0f, -0.5f), new Vector3(0.3f, 0f, 0.5f) };
            float[] n2Yaw = { -59f, -90f, -120f, 0f, 180f, 90f };
            int n2Ok = 0, n2Alt = 0, n2Covered = 0; var n2Notes = new List<string>();
            for (int k = 0; k < n2Off.Length && seat.PlayerAboard; k++)
            {
                seat.SetTestInput(false);
                boat.PlaceOnWater(moor + n2Off[k], n2Yaw[k]);
                // otomatik demir devreye girene dek bekle (girdisiz 1.5 sn), sonra "in" en geç 6 sn içinde açık olmalı
                float n2T = Time.time, n2Open = -1f; bool n2Auto = false, n2CoveredAtOpen = false;
                while (Time.time - n2T < 9f)
                {
                    yield return null;
                    n2Auto |= director.AutoMoored;
                    if (Time.time - n2T >= 3f && n2Auto && hakem.Current == FloodInteraction.FloodAction.Exit) { n2Open = Time.time - n2T; break; }
                }
                Vector3 n2Boat = boat.transform.position; float n2Head = HeadingOf(boat.transform);
                n2CoveredAtOpen = seat.HullDistance(spot, out _) < 0.35f;
                if (n2CoveredAtOpen) n2Covered++;
                int n2Water = mission.WaterRespawns, n2Exits = seat.Exits, n2Fall = c.fall != null ? c.fall.Respawns : 0;
                hakem.PressForTest();
                yield return null; yield return null;
                bool n2Out = !seat.PlayerAboard && seat.Exits == n2Exits + 1;
                Vector3 n2Land = seat.LastExitPoint;
                float n2Hull = n2Out ? seat.HullDistance(n2Land, out _) : -1f, n2Depth = Valley.WaterLevel(n2Land.z) - n2Land.y;
                foreach (var w in Wait(1.5f)) yield return null;
                float n2Moved = n2Out ? HDist(player.transform.position, n2Land) : -1f;
                bool n2Safe = n2Out && mission.WaterRespawns == n2Water && (c.fall == null || c.fall.Respawns == n2Fall) && n2Depth <= seat.exitWadeDepth + 0.01f && n2Hull >= 0.35f && n2Moved <= 1.0f &&
                              (c.cc == null || c.cc.enabled) && player.transform.parent == null;
                bool n2AtSpot = n2Out && HDist(n2Land, spot) <= 0.05f;
                if (n2Open >= 0f && n2Safe) n2Ok++;
                if (n2Out && !n2AtSpot) n2Alt++;
                n2Notes.Add("[" + F0(n2Yaw[k]) + "° → bot " + V(n2Boat) + " başlık " + F0(n2Head) + "°, biniş noktası gövdenin altında " + (n2CoveredAtOpen ? "EVET" : "hayır") + ": 'in' " + (n2Open >= 0f ? F1(n2Open) + " sn'de açık" : "AÇILMADI") +
                            ", " + (n2Out ? (n2AtSpot ? "biniş noktasına" : "yedek noktaya " + V(n2Land) + " (biniş noktasına " + F2(HDist(n2Land, spot)) + " m)") + " inildi, gövdeye " + F2(n2Hull) + " m, su derinliği " + F2(n2Depth) +
                            " m, 1.5 sn'de kayma " + F2(n2Moved) + " m, su " + n2Water + " → " + mission.WaterRespawns : "İNİLEMEDİ (" + ExitDiagnosis(c) + ")") + "]");
                if (seat.PlayerAboard) break;
                // yeniden bin (bot demire konur; oyuncu biniş noktasına ışınlanır — bu kısım ölçüm değil, hazırlık)
                boat.PlaceOnWater(moor, moorYaw);
                foreach (var w in Wait(0.6f)) yield return null;
                player.Teleport(spot, FaceTo(spot, boat.transform.position));
                float n2B = Time.time;
                while (Time.time - n2B < 3f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Board) break; }
                hakem.PressForTest();
                n2B = Time.time;
                while (Time.time - n2B < 1f) { yield return null; if (seat.PlayerAboard) break; }
                if (!seat.PlayerAboard) break;
                foreach (var w in Wait(seat.lockoutSeconds + 0.1f)) yield return null;
            }
            Check("N5-2 indirmeden sonra, girdisiz bot otomatik demirdeyken " + n2Off.Length + " başlık / konumda (ilki bulgudaki poz: demire (−0.95, −0.8), başlık −59°): 'in' ≤ 9 sn içinde açık, E ile inilir; iniş noktası gövde dışında (≥ 0.35 m), " +
                  "su derinliği ≤ " + F2(seat.exitWadeDepth) + " m, oyuncu suya düşmez / savrulmaz; en az bir pozda biniş noktası gövdenin altındayken yedek noktaya inildi",
                n2Ok == n2Off.Length && n2Alt >= 1 && n2Covered >= 1 && seat.PlayerAboard,
                n2Ok + " / " + n2Off.Length + " poz başarılı, yedek noktaya iniş " + n2Alt + ", biniş noktası gövde altında kalan poz " + n2Covered + "; " + string.Join(" ", n2Notes));
            if (!seat.PlayerAboard) { Fail("Tur 1 sürdürülemiyor", "N5-2 sonrasında oyuncu botta değil"); yield break; }
            boat.PlaceOnWater(moor, moorYaw);
            foreach (var w in Wait(0.5f)) yield return null;
        }

        // ---- i: in, masada rapor, takipçi sonucu ----
        t = Time.time; float exitSeenAt = -1f;
        while (Time.time - t < 8f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Exit) { exitSeenAt = Time.time - t; break; } }
        seat.GroundedExitPoint(out Vector3 land);
        int waterI = mission.WaterRespawns;
        hakem.PressForTest();
        t = Time.time; float reachedAt = -1f;
        while (Time.time - t < 1.5f)
        {
            yield return null;
            if (reachedAt < 0f && !seat.PlayerAboard && Vector3.Distance(player.transform.position, land) <= 0.1f) reachedAt = Time.time - t;
        }
        Check("E3i bot durunca PressForTest (in) → oyuncu biniş noktasında (≤ 0.1 m), WaterRespawns 0",
            exitSeenAt >= 0f && reachedAt >= 0f && !seat.PlayerAboard && mission.WaterRespawns == waterI && mission.WaterRespawns == 0 && HDist(land, spot) <= 1e-3f && boat.Mode == BoatMode.Moored,
            "Exit ipucu " + (exitSeenAt >= 0f ? F2(exitSeenAt) + " sn'de" : "görülmedi (hakem " + hakem.Current + ", iniş hızı " + F2(seat.ExitSpeed) + " m/s, demire " + F2(HDist(boat.transform.position, moor)) + " m)") +
            ", " + (reachedAt >= 0f ? F2(reachedAt) + " sn'de vardı" : "varmadı (sapma " + F2(Vector3.Distance(player.transform.position, land)) + " m)") + ", su " + mission.WaterRespawns);
        Vector3 desk = mission.reportDesk != null ? mission.reportDesk.position : Vector3.zero;
        Vector3 at = desk + new Vector3(-1.6f, 0f, 0f); at.y = Valley.TerrainHeight(at.x, at.z) + 0.05f;
        player.Teleport(at, FaceTo(at, desk));
        t = Time.time; bool deskHint = false;
        while (Time.time - t < 1f) { yield return null; if (mission.Hint == SelVadisiMission.HintDesk) { deskHint = true; break; } }
        bool finished = mission.TryFinishAtDesk();
        string notice = GameNotice.LastMessage ?? "";
        float tFin = Time.time;
        while (Time.time - tFin < 0.6f) yield return null;
        yield return null;
        Check("E3i masada mission.Hint == HintDesk; TryFinishAtDesk → Succeeded; bildirim \"kişi bot ile kurtarıldı\" ve \"Telsiz: 1 grup\" içerir",
            mission.reportDesk != null && deskHint && finished && mission.IsFinished && mission.Succeeded && notice.Contains("kişi bot ile kurtarıldı") && notice.Contains("Telsiz: 1 grup") && mission.Reported == 1,
            "masa ipucu " + deskHint + ", bitti " + finished + ", bildirim '" + notice + "', süre " + F1(mission.Elapsed) + " sn");
        Check("E3i 0.6 sn sonra tracker.ResultComputed ve session.result.succeeded", tracker.ResultComputed && session.result != null && session.result.succeeded,
            session.result != null ? "bonus " + session.result.bonus + ", gider " + session.result.expenses + ", araç aşınması " + F1(session.result.vehicleWear) : "sonuç yok");

        // ---- g: görüntüler ----
        var missing = new List<string>();
        foreach (string name in RequiredShots)
        {
            string path = OutDir + "/" + name + ".png";
            long size = shotPaths.Contains(path) && File.Exists(path) ? new FileInfo(path).Length : 0;
            if (size <= 50 * 1024) missing.Add(name + " (" + (size / 1024) + " KB)");
        }
        Check("E3g görüntüler: dilim_botta_yan, dilim_yanasma, dilim_pad, dilim_cati 1280×720, her biri > 50 KB", missing.Count == 0,
            missing.Count == 0 ? string.Join(", ", RequiredShots.Select(n => n + " " + (new FileInfo(OutDir + "/" + n + ".png").Length / 1024) + " KB")) : "eksik/küçük: " + string.Join(", ", missing));
        Check("Tur 1 istisna yok", exceptions == 0, exceptions + " istisna" + (exceptionLines.Count > 0 ? ": " + string.Join(" | ", exceptionLines) : ""));
    }

    // ================================================================== gerçek girdi: sanal klavye

    private sealed class Keys
    {
        public bool w, a, s, d, e;
        private readonly List<Key> list = new List<Key>(5);
        public void None() { w = a = s = d = e = false; }
        public void Send()
        {
            if (virtualKeyboard == null) return;
            list.Clear();
            if (w) list.Add(Key.W);
            if (a) list.Add(Key.A);
            if (s) list.Add(Key.S);
            if (d) list.Add(Key.D);
            if (e) list.Add(Key.E);
            InputSystem.QueueStateEvent(virtualKeyboard, new KeyboardState(list.ToArray()));
        }
    }

    private static void SetupInput()
    {
        var settings = InputSystem.settings;
        savedBackground = settings.backgroundBehavior;
        savedEditorInput = settings.editorInputBehaviorInPlayMode;
        inputSaved = true;
        settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        virtualKeyboard = InputSystem.AddDevice<Keyboard>(KeyboardName);
        virtualKeyboard.MakeCurrent();
    }

    private static void RestoreInput()
    {
        try
        {
            if (virtualKeyboard != null)
            {
                if (virtualKeyboard.added)
                {
                    InputSystem.QueueStateEvent(virtualKeyboard, new KeyboardState());
                    InputSystem.RemoveDevice(virtualKeyboard);
                }
                virtualKeyboard = null;
            }
            if (inputSaved)
            {
                InputSystem.settings.backgroundBehavior = savedBackground;
                InputSystem.settings.editorInputBehaviorInPlayMode = savedEditorInput;
                inputSaved = false;
            }
        }
        catch (Exception e) { Debug.LogWarning("FloodSliceVerify: girdi ayarları geri yüklenemedi: " + e.Message); }
    }

    private sealed class EPress
    {
        public string label = ""; public FloodInteraction.FloodAction before, expect;
        public int frame, consumed, readerBefore, readerAtPress, readerAfterHold, reportedBefore, reportedAfter, boardingsBefore, boardingsAfter, exitsBefore, exitsAfter;
        public bool readerEnabledAtPress, finishedAfter; public string piHintAtPress = "", piHintAfter = "";
        public bool Clean { get { return before == expect && consumed == frame && readerAtPress == readerBefore && readerAfterHold == readerBefore && reportedAfter == reportedBefore && !finishedAfter; } }
        public string Detail()
        {
            return label + ": hakem '" + before + "', E karesi " + frame + ", hakemin ConsumedFrame değeri " + consumed + ", PlayerInputReader.InteractPresses " + readerBefore + " → " + readerAtPress +
                   " (aynı kare) → " + readerAfterHold + " (E basılı tutulurken ve bırakılınca), o karede okuyucu etkin " + readerEnabledAtPress + ", PlayerInteraction ipucu '" + piHintAtPress + "' → '" + piHintAfter +
                   "', bildirilen " + reportedBefore + " → " + reportedAfter + ", biniş " + boardingsBefore + " → " + boardingsAfter + ", iniş " + exitsBefore + " → " + exitsAfter;
        }
    }

    /// Gerçek E: sanal klavyede E basılır (holdFrames kare basılı), bırakılır. Öbür tuşlar olduğu gibi kalır.
    private static IEnumerable PressE(Ctx c, Keys keys, EPress p, int holdFrames = 6)
    {
        p.before = c.hakem.Current;
        p.readerBefore = c.reader != null ? c.reader.InteractPresses : 0;
        p.reportedBefore = c.mission.Reported; p.boardingsBefore = c.seat.Boardings; p.exitsBefore = c.seat.Exits;
        keys.e = true; keys.Send();
        yield return null;                          // bu kare: E "bu karede basıldı"
        p.frame = Time.frameCount;
        p.consumed = c.hakem.ConsumedFrame;
        p.readerAtPress = c.reader != null ? c.reader.InteractPresses : 0;
        p.readerEnabledAtPress = c.reader != null && c.reader.isActiveAndEnabled;
        p.piHintAtPress = c.pi != null ? c.pi.CurrentHint ?? "" : "";
        for (int i = 1; i < holdFrames; i++) { keys.Send(); yield return null; }
        keys.e = false; keys.Send();
        for (int i = 0; i < 4; i++) yield return null;
        p.readerAfterHold = c.reader != null ? c.reader.InteractPresses : 0;
        p.piHintAfter = c.pi != null ? c.pi.CurrentHint ?? "" : "";
        p.reportedAfter = c.mission.Reported; p.boardingsAfter = c.seat.Boardings; p.exitsAfter = c.seat.Exits;
        p.finishedAfter = c.mission.IsFinished;
    }

    // ================================================================== rota (A*) ve sürücü

    private sealed class Route
    {
        public List<Vector3> pts = new List<Vector3>(); public float[] cum; public float length; public int softCells, cells, evaluated;
        public void Build()
        {
            cum = new float[pts.Count];
            for (int i = 1; i < pts.Count; i++) cum[i] = cum[i - 1] + HDist(pts[i - 1], pts[i]);
            length = pts.Count > 0 ? cum[pts.Count - 1] : 0f;
        }
        public Vector3 At(float s)
        {
            if (pts.Count == 0) return Vector3.zero;
            if (s <= 0f) return pts[0];
            if (s >= length) return pts[pts.Count - 1];
            int i = 1;
            while (i < pts.Count - 1 && cum[i] < s) i++;
            float seg = cum[i] - cum[i - 1];
            return seg <= 1e-5f ? pts[i] : Vector3.Lerp(pts[i - 1], pts[i], (s - cum[i - 1]) / seg);
        }
        /// (x, z)'ye en yakın yol parametresi; from'dan geriye gitmez (ileri pencere 30 m).
        public float Closest(Vector3 p, float from)
        {
            float best = from, bd = float.PositiveInfinity;
            for (int i = 1; i < pts.Count; i++)
            {
                if (cum[i] < from - 0.01f) continue;
                if (cum[i - 1] > from + 30f) break;
                Vector3 a = pts[i - 1], b = pts[i];
                float abx = b.x - a.x, abz = b.z - a.z, len2 = abx * abx + abz * abz;
                float u = len2 <= 1e-8f ? 0f : Mathf.Clamp01(((p.x - a.x) * abx + (p.z - a.z) * abz) / len2);
                float s = cum[i - 1] + u * (cum[i] - cum[i - 1]);
                if (s < from) continue;
                float dx = a.x + abx * u - p.x, dz = a.z + abz * u - p.z, d = dx * dx + dz * dz;
                if (d < bd) { bd = d; best = s; }
            }
            return best;
        }
    }

    private static bool BoxBlocked(Ctx c, float x, float z, float half)
    {
        float wl = Valley.WaterLevel(z);
        foreach (var h in Physics.OverlapBox(new Vector3(x, wl + 0.65f, z), new Vector3(half, 0.85f, half), Quaternion.identity, ~0, QueryTriggerInteraction.Ignore))
        {
            if (h.attachedRigidbody != null) continue;                       // bot ve öbür dinamik gövdeler
            if (h.transform.IsChildOf(c.player.transform)) continue;
            return true;
        }
        return false;
    }

    private static readonly RaycastHit[] probeHits = new RaycastHit[24];

    /// Su yüzeyinin altındaki ilk katı yüzeye derinlik (m): gerçek collider'lara yukarıdan ışın (analitik zemin değil; batık nesneler ve
    /// arazi mesh'i farkı da görülür). Negatif = su üstünde engel. Çarpan yoksa (9 m'den derin) analitik derinlik.
    private static float ProbeDepth(Ctx c, float x, float z, out Collider top)
    {
        top = null;
        float wl = Valley.WaterLevel(z), best = float.PositiveInfinity;
        int n = Physics.RaycastNonAlloc(new Vector3(x, wl + 3f, z), Vector3.down, probeHits, 12f, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var col = probeHits[i].collider;
            if (col == null || col.attachedRigidbody != null || col.transform.IsChildOf(c.player.transform)) continue;
            if (probeHits[i].distance < best) { best = probeHits[i].distance; top = col; }
        }
        return float.IsInfinity(best) ? Mathf.Max(Valley.Depth(x, z), 9f) : best - 3f;
    }

    private static float ProbeDepthMin(Ctx c, float x, float z, float r)
    {
        float d = ProbeDepth(c, x, z, out _);
        d = Mathf.Min(d, ProbeDepth(c, x - r, z - r, out _));
        d = Mathf.Min(d, ProbeDepth(c, x + r, z - r, out _));
        d = Mathf.Min(d, ProbeDepth(c, x - r, z + r, out _));
        d = Mathf.Min(d, ProbeDepth(c, x + r, z + r, out _));
        return d;
    }

    private static string PathOf(Transform t)
    {
        string s = t.name;
        for (var p = t.parent; p != null && s.Length < 90; p = p.parent) s = p.name + "/" + s;
        return s;
    }

    /// Gövde kutusuna (0.25 m payla) değen statik collider adları ("yok" = serbest suda).
    private static string HullContact(Ctx c)
    {
        Transform bt = c.boat.transform;
        var names = new List<string>();
        foreach (var h in Physics.OverlapBox(bt.position + Vector3.up * 0.42f, FloodBoatSpec.HullSize * 0.5f + new Vector3(0.25f, 0.2f, 0.25f), bt.rotation, ~0, QueryTriggerInteraction.Ignore))
        {
            if (h.attachedRigidbody != null || h.transform.IsChildOf(c.player.transform)) continue;
            if (!names.Contains(h.name) && names.Count < 3) names.Add(h.name);
        }
        return names.Count > 0 ? string.Join(", ", names) : "yok";
    }

    /// Takılma teşhisi: gövde altındaki derinlikler ve gövdeye değen statik collider'lar.
    private static string StuckDiagnosis(Ctx c)
    {
        Transform bt = c.boat.transform;
        Vector3 p = bt.position, f = bt.forward; f.y = 0f; f.Normalize();
        float dc = ProbeDepth(c, p.x, p.z, out Collider cc), db = ProbeDepth(c, p.x + f.x * 2.2f, p.z + f.z * 2.2f, out Collider cb), ds = ProbeDepth(c, p.x - f.x * 2.2f, p.z - f.z * 2.2f, out Collider cs);
        var names = new List<string>();
        foreach (var h in Physics.OverlapBox(p + Vector3.up * 0.42f, FloodBoatSpec.HullSize * 0.5f + new Vector3(0.25f, 0.2f, 0.25f), bt.rotation, ~0, QueryTriggerInteraction.Ignore))
        {
            if (h.attachedRigidbody != null || h.transform.IsChildOf(c.player.transform)) continue;
            string n = PathOf(h.transform);
            if (!names.Contains(n) && names.Count < 4) names.Add(n);
        }
        return "bot y " + F2(p.y) + " (su " + F2(Valley.WaterLevel(p.z)) + "), analitik derinlik " + F2(Valley.Depth(p.x, p.z)) + ", sonda derinlik orta " + F2(dc) + " (" + (cc != null ? cc.name : "-") + ") / pruva " + F2(db) + " (" +
               (cb != null ? cb.name : "-") + ") / kıç " + F2(ds) + " (" + (cs != null ? cs.name : "-") + "), pervane dalışı " + F2(c.boat.PropSubmersion) + ", gövdeye değen: " + (names.Count > 0 ? string.Join("; ", names) : "yok");
    }

    /// Su ızgarasında A* (hücre 2.5 m). Hücre: 1 serbest, 2 dar/sığ (maliyet ×5), 3 kapalı; derinlik collider'lara ışınla ölçülür (ProbeDepth).
    /// Uç noktaların 4 m yakınında yalnız gövde eni açıklığı aranır.
    private static Route PlanRoute(Ctx c, Vector3 start, Vector3 goal)
    {
        const float cell = 2.5f, margin = 100f;
        float x0 = Mathf.Max(Valley.MinX + 35f, Mathf.Min(start.x, goal.x) - margin), x1 = Mathf.Min(Valley.MaxX - 35f, Mathf.Max(start.x, goal.x) + margin);
        float z0 = Mathf.Max(Valley.MinZ + 35f, Mathf.Min(start.z, goal.z) - margin), z1 = Mathf.Min(Valley.MaxZ - 35f, Mathf.Max(start.z, goal.z) + margin);
        int nx = Mathf.CeilToInt((x1 - x0) / cell) + 1, nz = Mathf.CeilToInt((z1 - z0) / cell) + 1;
        var state = new byte[nx * nz];
        var gCost = new float[nx * nz];
        var parent = new int[nx * nz];
        var closed = new bool[nx * nz];
        for (int i = 0; i < gCost.Length; i++) { gCost[i] = float.PositiveInfinity; parent[i] = -1; }
        int sx = Mathf.Clamp(Mathf.RoundToInt((start.x - x0) / cell), 0, nx - 1), sz = Mathf.Clamp(Mathf.RoundToInt((start.z - z0) / cell), 0, nz - 1);
        int gx = Mathf.Clamp(Mathf.RoundToInt((goal.x - x0) / cell), 0, nx - 1), gz = Mathf.Clamp(Mathf.RoundToInt((goal.z - z0) / cell), 0, nz - 1);
        int sId = sz * nx + sx, gId = gz * nx + gx;
        var route = new Route();
        Func<int, byte> eval = id =>
        {
            if (state[id] != 0) return state[id];
            route.evaluated++;
            float x = x0 + (id % nx) * cell, z = z0 + (id / nx) * cell;
            byte s;
            if (id == sId || id == gId) s = 1;
            else
            {
                Vector3 p = new Vector3(x, 0f, z);
                if (HDist(p, start) < 4f || HDist(p, goal) < 4f) s = ProbeDepth(c, x, z, out _) < 0.45f || BoxBlocked(c, x, z, 1.0f) ? (byte)3 : (byte)1;
                else
                {
                    float depth = ProbeDepthMin(c, x, z, 1.25f);
                    if (depth < 0.6f || BoxBlocked(c, x, z, 1.6f)) s = 3;
                    else if (depth < 1.6f || BoxBlocked(c, x, z, 3.6f)) s = 2;   // kıyı sığlığından uzak dur: karaya değen bot kurtulmuyor
                    else s = 1;
                }
            }
            state[id] = s;
            return s;
        };
        var open = new SortedSet<(float f, int id)>();
        gCost[sId] = 0f;
        open.Add((0f, sId));
        bool found = false;
        while (open.Count > 0)
        {
            var cur = open.Min; open.Remove(cur);
            int id = cur.id;
            if (closed[id]) continue;
            closed[id] = true;
            if (id == gId) { found = true; break; }
            int cx = id % nx, cz = id / nx;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    int ax = cx + dx, az = cz + dz;
                    if (ax < 0 || az < 0 || ax >= nx || az >= nz) continue;
                    int nid = az * nx + ax;
                    if (closed[nid]) continue;
                    byte s = eval(nid);
                    if (s == 3) continue;
                    if (dx != 0 && dz != 0 && (eval(cz * nx + ax) == 3 || eval(az * nx + cx) == 3)) continue;   // köşeden kesme yok
                    float step = cell * (dx != 0 && dz != 0 ? 1.41421f : 1f) * (s == 2 ? 5f : 1f);
                    float ng = gCost[id] + step;
                    if (ng >= gCost[nid]) continue;
                    gCost[nid] = ng; parent[nid] = id;
                    float hx = (ax - gx) * cell, hz = (az - gz) * cell;
                    open.Add((ng + Mathf.Sqrt(hx * hx + hz * hz), nid));
                }
        }
        if (!found) return null;
        var rev = new List<int>();
        for (int id = gId; id >= 0; id = parent[id]) rev.Add(id);
        rev.Reverse();
        var raw = new List<Vector3> { new Vector3(start.x, 0f, start.z) };
        for (int i = 1; i < rev.Count - 1; i++)
        {
            float x = x0 + (rev[i] % nx) * cell, z = z0 + (rev[i] / nx) * cell;
            raw.Add(new Vector3(x, 0f, z));
            if (state[rev[i]] == 2) route.softCells++;
        }
        raw.Add(new Vector3(goal.x, 0f, goal.z));
        route.cells = rev.Count;
        for (int pass = 0; pass < 2; pass++)           // ızgara basamaklarını yumuşat (uçlar sabit)
        {
            var sm = new List<Vector3>(raw);
            for (int i = 1; i < raw.Count - 1; i++) sm[i] = (raw[i - 1] + 2f * raw[i] + raw[i + 1]) * 0.25f;
            raw = sm;
        }
        route.pts = raw;
        route.Build();
        return route;
    }

    private static float HeadingOf(Transform t)
    {
        Vector3 f = t.forward; f.y = 0f;
        return f.sqrMagnitude > 1e-6f ? Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg : 0f;
    }

    private static Vector3 Upstream(Vector3 p, float fallbackYawDeg)
    {
        Vector2 flow = Valley.Flow(p.x, p.z);
        if (flow.magnitude > 0.2f) return new Vector3(-flow.x, 0f, -flow.y).normalized;
        return Quaternion.Euler(0f, fallbackYawDeg, 0f) * Vector3.forward;
    }

    private sealed class Leg
    {
        public string label = ""; public Vector3 goal; public float goalYaw; public FloodInteraction.FloodAction want; public float pressRadius = 3f, pressAfterAvail = 6f, anywhereAfter = 9999f;
        public bool stationTest, useApproach, approachUsed; public float approachYaw;
        // sonuç
        public bool planned, pressed, timedOut; public Route route;
        public float pressFlow, maxBoth;   // maxBoth: aynı karede min(|gaz|, |dümen|) en büyüğü (klavye W + A/D birbirini kısmıyor mu)
        public float driveSeconds, maxSpeed, pathDriven, firstActionAt = -1f, firstActionDist, firstActionCenter, firstActionSpeed, pressDist, pressSpeed, pressForward, pressHeadingErr, pressCenter, minUp = 1f;
        public int stuck, replans, recoveries, unstucks, frames, uTurnFrames, inPlaceFrames;
        public EPress press;
        public string stationContact = "", driftContact = "";
        public float stationDist, stationFlow;
        public float stationSeconds, stationAvail, stationSpeedMean, stationSpeedMax, stationDistMax, driftSeconds, driftAvail, driftLostAt = -1f, driftDist, driftSpeedEnd;
        public readonly List<string> trace = new List<string>();
        public string RouteText()
        {
            if (route == null || route.pts.Count == 0) return "rota yok";
            var sb = new StringBuilder();
            float next = 0f;
            for (int i = 0; i < route.pts.Count; i++)
            {
                if (route.cum[i] < next && i != route.pts.Count - 1) continue;
                next = route.cum[i] + 10f;
                sb.Append("(" + F0(route.pts[i].x) + ", " + F0(route.pts[i].z) + ") ");
            }
            return sb.ToString().TrimEnd();
        }
        public string Summary()
        {
            return label + ": rota " + (route != null ? F0(route.length) + " m (" + route.cells + " hücre, dar " + route.softCells + ", ölçülen hücre " + route.evaluated + (approachUsed ? ", teğet yaklaşma noktasıyla" : "") + ")" : "YOK") + ", sürüş " + F1(driveSeconds) + " sn, gidilen yol " + F0(pathDriven) +
                   " m, ortalama " + (driveSeconds > 0f ? F1(pathDriven / driveSeconds) : "-") + " m/s, en yüksek " + F1(maxSpeed) + " m/s, takılma " + stuck + ", U dönüşü " + uTurnFrames + " kare, yerinde dönüş " + inPlaceFrames + " kare, yeniden rota " + replans + ", demire çekme " + recoveries + " (sıkışmadan açık suya " + unstucks + "), en küçük up·y " + F2(minUp) +
                   "; '" + want + "' ipucu ilk " + (firstActionAt >= 0f ? F1(firstActionAt) + " sn'de (hedefe " + F1(firstActionDist) + " m" + (want == FloodInteraction.FloodAction.Load ? ", grup merkezine " + F1(firstActionCenter) + " m" : "") + ", hız " +
                   F2(firstActionSpeed) + " m/s)" : "GÖRÜLMEDİ") + "; E anında hedefe " + F2(pressDist) + " m" + (want == FloodInteraction.FloodAction.Load ? ", grup merkezine " + F1(pressCenter) + " m" : "") + ", yere göre hız " + F2(pressSpeed) +
                   " m/s (ileri " + F2(pressForward) + "), başlık farkı " + F0(pressHeadingErr) + "°, o noktada akıntı " + F2(pressFlow) + " m/s";
        }
    }

    /// Yanaşma yaklaşma noktası: hedefin başlığına göre 10 m (olmazsa 6 m) gerisi — teknenin hedefe teğet/kıyıya paralel girmesi için.
    private static bool ApproachPoint(Ctx c, Vector3 goal, float yawDeg, out Vector3 point)
    {
        Vector3 dir = Quaternion.Euler(0f, yawDeg, 0f) * Vector3.forward;
        foreach (float back in new[] { 10f, 6f })
        {
            point = goal - dir * back;
            bool free = true;
            for (float u = 0f; u <= back + 0.01f && free; u += 2f)
            {
                Vector3 q = goal - dir * u;
                if (ProbeDepthMin(c, q.x, q.z, 1.0f) < 0.6f || (u >= 4f && BoxBlocked(c, q.x, q.z, 1.6f))) free = false;
            }
            if (free) return true;
        }
        point = goal;
        return false;
    }

    private static Route PlanLeg(Ctx c, Leg leg)
    {
        Vector3 from = c.boat.transform.position;
        if (leg.useApproach && ApproachPoint(c, leg.goal, leg.approachYaw, out Vector3 ap) && HDist(from, leg.goal) > HDist(ap, leg.goal) + 4f)
        {
            var r = PlanRoute(c, from, ap);
            if (r != null)
            {
                r.pts.Add(new Vector3(leg.goal.x, 0f, leg.goal.z));
                r.Build();
                leg.approachUsed = true;
                return r;
            }
        }
        return PlanRoute(c, from, leg.goal);
    }

    /// Bottan verilen yöne (derece) ilk engele / sığlığa kadar serbest mesafe (1.5 m adım, en çok max m).
    private static float FreeDistance(Ctx c, float yawDeg, float max = 12f)
    {
        Vector3 pos = c.boat.transform.position, d = Quaternion.Euler(0f, yawDeg, 0f) * Vector3.forward;
        for (float u = 3f; u <= max + 0.01f; u += 1.5f)
        {
            Vector3 q = pos + d * u;
            if (BoxBlocked(c, q.x, q.z, 1.2f) || ProbeDepth(c, q.x, q.z, out _) < 0.5f) return u - 1.5f;
        }
        return max;
    }

    // Tam gazda U dönüşü (N5'ten sonra çap ~10 m) için o yanda yer var mı
    private static bool SideRoom(Ctx c, float heading, int side)
    {
        return FreeDistance(c, heading, 20f) >= 7f && FreeDistance(c, heading + side * 45f, 20f) >= 9f && FreeDistance(c, heading + side * 90f, 20f) >= 12f;
    }

    /// Tuşlarla (W/A/S/D ikili) rotayı izler; hedef eylem (al / indir) açıkken ve hedefe pressRadius içinde iken (ya da eylem pressAfterAvail
    /// sn'dir açıkken) gerçek E'ye basar. Fren (S) yalnız dümen ortadayken: geri itiş dümenin etkisini ters çevirir.
    private static IEnumerable DriveLeg(Ctx c, Keys keys, Leg leg)
    {
        var boat = c.boat; var director = c.director; var hakem = c.hakem;
        leg.route = PlanLeg(c, leg);
        leg.planned = leg.route != null;
        if (!leg.planned) yield break;
        int rec0 = director.Recoveries, uns0 = director.Unstucks;
        float t0 = Time.time, sArc = 0f, stuckTimer = 0f, reverseUntil = -1f, availSince = -1f, nextTrace = 0f, lastErr = 0f, turnEnd = 0f, slowTurn = 0f;
        float lastHeading = HeadingOf(boat.transform);
        int uSide = 0, turn = 0; string lastKeys = "";   // turn: 0 yok, 1 geri çık, 2 dur ve seç, 3 U dönüşü, 4 yerinde dönüş
        Vector3 last = boat.transform.position;
        Vector3 center = leg.want == FloodInteraction.FloodAction.Load ? director.TargetCenter : leg.goal;
        const float lookahead = 7f, timeout = 180f;
        bool stationDone = !leg.stationTest;
        while (true)
        {
            float now = Time.time - t0;
            Vector3 pos = boat.transform.position;
            float heading = HeadingOf(boat.transform), speed = boat.HorizontalSpeed, vF = boat.ForwardSpeed;
            float dGoal = HDist(pos, leg.goal);
            leg.pathDriven += HDist(pos, last); last = pos;
            leg.maxSpeed = Mathf.Max(leg.maxSpeed, speed);
            leg.minUp = Mathf.Min(leg.minUp, Vector3.Dot(boat.transform.up, Vector3.up));
            leg.maxBoth = Mathf.Max(leg.maxBoth, Mathf.Min(Mathf.Abs(boat.Throttle), Mathf.Abs(boat.Steer)));
            leg.frames++;
            bool avail = hakem.Current == leg.want;
            if (avail && leg.firstActionAt < 0f) { leg.firstActionAt = now; leg.firstActionDist = dGoal; leg.firstActionCenter = HDist(pos, center); leg.firstActionSpeed = speed; }
            if (avail) { if (availSince < 0f) availSince = now; } else availSince = -1f;
            if (now >= nextTrace)
            {
                nextTrace = now + 4f;
                if (leg.trace.Count < 80) leg.trace.Add(F0(now) + " sn " + V(pos) + " hız " + F1(speed) + " başlık " + F0(heading) + "° (hata " + F0(lastErr) + "°, tuş " + lastKeys + ") yolda " + F0(sArc) + "/" + F0(leg.route.length) +
                    " m, hedefe " + F0(dGoal) + " m, hakem " + hakem.Current);
            }
            if (now > timeout || leg.stuck > 6) { leg.timedOut = true; break; }

            // ---- istasyon denemesi (hedefe ilk varışta): 10 sn tuşlarla yerinde tutma, 12 sn tuşsuz sürüklenme ----
            if (!stationDone && avail && (dGoal <= leg.pressRadius || now > leg.anywhereAfter))
            {
                stationDone = true;
                leg.stationDist = dGoal; leg.stationFlow = Valley.Flow(pos.x, pos.z).magnitude;
                Vector3 hold = dGoal <= leg.pressRadius ? leg.goal : new Vector3(pos.x, leg.goal.y, pos.z);   // hedefe varılamadıysa bulunduğu yerde tut
                Vector3 up0 = Upstream(hold, leg.goalYaw);
                float ts = Time.time, sum = 0f; int n = 0, av = 0;
                while (Time.time - ts < 10f)
                {
                    Vector3 p = boat.transform.position;
                    Vector3 aim = hold + up0 * 6f;
                    float errS = Mathf.DeltaAngle(HeadingOf(boat.transform), Mathf.Atan2(aim.x - p.x, aim.z - p.z) * Mathf.Rad2Deg);
                    Vector3 fwd = boat.transform.forward; fwd.y = 0f; fwd.Normalize();
                    float along = Vector3.Dot(hold - p, fwd), vf = boat.ForwardSpeed;
                    keys.None();
                    keys.d = errS > 6f; keys.a = errS < -6f;
                    keys.w = (along > 0.4f && vf < 0.8f) || vf < -0.3f;
                    keys.s = !keys.w && !keys.a && !keys.d && along < -1.0f && vf > -0.3f;
                    keys.Send();
                    yield return null;
                    n++; if (hakem.Current == leg.want) av++;
                    float sp = boat.HorizontalSpeed;
                    sum += sp; leg.stationSpeedMax = Mathf.Max(leg.stationSpeedMax, sp);
                    leg.stationDistMax = Mathf.Max(leg.stationDistMax, HDist(boat.transform.position, hold));
                }
                leg.stationSeconds = Time.time - ts; leg.stationAvail = n > 0 ? av / (float)n : 0f; leg.stationSpeedMean = n > 0 ? sum / n : 0f;
                leg.stationContact = HullContact(c);
                keys.None(); keys.Send();
                Vector3 d0 = boat.transform.position;
                ts = Time.time; n = 0; av = 0;
                while (Time.time - ts < 12f)
                {
                    yield return null;
                    n++;
                    if (hakem.Current == leg.want) av++;
                    else if (leg.driftLostAt < 0f) leg.driftLostAt = Time.time - ts;
                }
                leg.driftSeconds = Time.time - ts; leg.driftAvail = n > 0 ? av / (float)n : 0f; leg.driftDist = HDist(boat.transform.position, d0); leg.driftSpeedEnd = boat.HorizontalSpeed;
                leg.driftContact = HullContact(c);
                var again = PlanLeg(c, leg);
                if (again != null) { leg.route = again; sArc = 0f; leg.replans++; }
                last = boat.transform.position;
                continue;
            }

            // ---- E: eylem açık ve hedefe yeterince yakın (ya da eylem pressAfterAvail sn'dir açık) ----
            if (stationDone && avail && (dGoal <= leg.pressRadius || now - availSince > leg.pressAfterAvail || now > leg.anywhereAfter))
            {
                leg.driveSeconds = now;
                leg.pressDist = dGoal; leg.pressSpeed = speed; leg.pressForward = vF; leg.pressCenter = HDist(pos, center);
                leg.pressHeadingErr = Mathf.Abs(Mathf.DeltaAngle(heading, leg.goalYaw));
                leg.pressFlow = Valley.Flow(pos.x, pos.z).magnitude;
                keys.None();
                leg.press = new EPress { label = leg.label + " E", expect = leg.want };
                foreach (var w in PressE(c, keys, leg.press)) yield return null;
                leg.pressed = true;
                break;
            }

            // ---- sürüş ----
            keys.None();
            sArc = leg.route.Closest(pos, sArc);
            float remaining = Mathf.Clamp(leg.route.length - sArc, dGoal, dGoal + 4f);   // köşe kesilince yol parametresi geride kalır: hedefe uzaklık esas
            Vector3 look = leg.route.length - sArc <= lookahead ? leg.goal : leg.route.At(sArc + lookahead);
            float err = Mathf.DeltaAngle(heading, Mathf.Atan2(look.x - pos.x, look.z - pos.z) * Mathf.Rad2Deg);
            lastErr = err;
            float absErr = Mathf.Abs(err);
            float yawRate = Mathf.Abs(Mathf.DeltaAngle(lastHeading, heading)) / Mathf.Max(Time.deltaTime, 1e-4f);
            lastHeading = heading;
            if (now < reverseUntil)
            {
                keys.s = true;                                   // takıldı: düz geri (dümen ortada)
            }
            else
            {
                // Tekne yalnız itiş altında hızlı döner (W+A/D: ~38°/sn, tam gazda dönüş yarıçapı ~8.5 m; yavaşken daha geniş), itişsiz yalnız
                // dümenle yerinde yavaş döner (~5-9°/sn). Yol arkadaysa: geri çık → dur → yer varsa tam gaz U dönüşü, yoksa yerinde dön.
                if (turn == 0 && absErr > 100f) { turn = FreeDistance(c, heading) < 12f ? 1 : 2; turnEnd = now + 6f; }
                if (turn == 1)
                {
                    if (now > turnEnd || absErr < 80f || FreeDistance(c, heading) >= 12f) turn = 2;
                    else keys.s = true;
                }
                if (turn == 2)
                {
                    if (absErr < 80f) turn = 0;
                    else if (vF < -0.4f) keys.w = true;
                    else if (vF > 1.0f) keys.s = true;
                    else
                    {
                        int pref = err >= 0f ? 1 : -1;
                        if (remaining >= 12f && SideRoom(c, heading, pref)) { turn = 3; uSide = pref; }
                        else if (remaining >= 12f && SideRoom(c, heading, -pref)) { turn = 3; uSide = -pref; }
                        else turn = 4;
                        slowTurn = 0f;
                    }
                }
                if (turn == 3)
                {
                    if (absErr < 60f) turn = 0;
                    else if (FreeDistance(c, heading) < 5f) { turn = 4; slowTurn = 0f; }
                    else { keys.d = uSide > 0; keys.a = uSide < 0; keys.w = true; leg.uTurnFrames++; }
                }
                if (turn == 4)
                {
                    if (absErr < 60f) turn = 0;
                    else if (vF > 1.0f) keys.s = true;
                    else if (vF < -1.0f) keys.w = true;
                    else
                    {
                        keys.d = err > 0f; keys.a = err < 0f; leg.inPlaceFrames++;
                        slowTurn = yawRate < 1.5f ? slowTurn + Time.deltaTime : 0f;
                        if (slowTurn > 4f && dGoal > 6f)
                        {
                            slowTurn = 0f; leg.stuck++; turn = 0;
                            reverseUntil = now + 5f;
                            if (leg.trace.Count < 80) leg.trace.Add(F0(now) + " sn TAKILDI (yerinde dönemiyor) " + V(pos) + " hedefe " + F0(dGoal) + " m; " + StuckDiagnosis(c));
                        }
                    }
                }
                if (turn == 0)
                {
                    float vT = Mathf.Clamp(0.35f * (remaining - 1.5f), 0.5f, 6f);
                    // önü kapanıyorsa (kıyı / yapı) yavaşla: karaya oturan bot geri vitesle kurtulmuyor
                    vT = Mathf.Max(0.5f, Mathf.Min(vT, 0.6f * FreeDistance(c, heading)));
                    if (absErr > 15f)
                    {
                        if (vF > vT + 1.0f) keys.s = true;
                        else { keys.d = err > 0f; keys.a = err < 0f; keys.w = true; }
                    }
                    else
                    {
                        keys.d = err > 5f; keys.a = err < -5f;
                        keys.w = vF < vT;
                        keys.s = !keys.w && !keys.a && !keys.d && vF > vT + 0.4f;
                    }
                    stuckTimer = keys.w && speed < 0.25f && now > 3f && dGoal > 6f ? stuckTimer + Time.deltaTime : 0f;
                    if (stuckTimer > 3f)
                    {
                        stuckTimer = 0f; leg.stuck++;
                        reverseUntil = now + 5f;
                        if (leg.trace.Count < 80) leg.trace.Add(F0(now) + " sn TAKILDI " + V(pos) + " hedefe " + F0(dGoal) + " m; " + StuckDiagnosis(c));
                    }
                }
            }
            lastKeys = (keys.w ? "W" : "") + (keys.s ? "S" : "") + (keys.a ? "A" : "") + (keys.d ? "D" : "");
            keys.Send();
            yield return null;
            if (reverseUntil > 0f && Time.time - t0 >= reverseUntil)
            {
                reverseUntil = -1f;
                var again = PlanLeg(c, leg);
                if (again != null) { leg.route = again; sArc = 0f; leg.replans++; }
            }
        }
        if (!leg.pressed) leg.driveSeconds = Time.time - t0;
        leg.recoveries = director.Recoveries - rec0;
        leg.unstucks = director.Unstucks - uns0;
        keys.None(); keys.Send();
    }

    /// "in" eylemi neden kapalı: koltuğun iniş koşulları ve iniş kapsülüne değen collider'lar (koltuk yalnız oyuncunun kendi collider'larını saymaz).
    private static string ExitDiagnosis(Ctx c)
    {
        bool can = c.seat.CanExit(out Vector3 pt);
        Transform bt = c.boat.transform;
        var names = new List<string>();
        foreach (var h in Physics.OverlapCapsule(pt + Vector3.up * 0.35f, pt + Vector3.up * 1.4f, 0.3f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (h.transform.IsChildOf(c.player.transform)) continue;
            string n = PathOf(h.transform);
            if (!names.Contains(n) && names.Count < 4) names.Add(n);
        }
        return "CanExit " + can + ", hakem " + c.hakem.Current + ", iniş hızı " + F2(c.seat.ExitSpeed) + " m/s (sınır " + F1(c.seat.exitMaxSpeed) + "), bot → botun demir noktası " + F2(HDist(bt.position, c.boat.MooringPoint)) + " m (sınır " +
               F1(c.seat.exitNearMooring) + "), bot " + V(bt.position) + " başlık " + F0(HeadingOf(bt)) + "°, mod " + c.boat.Mode + ", otomatik demir " + c.director.AutoMoored + ", iniş noktası " + V(pt) + ", iniş kapsülüne değen: " +
               (names.Count > 0 ? string.Join("; ", names) : "yok") + "; " + StuckDiagnosis(c);
    }

    // ================================================================== tur 2: gerçek girdi yolu

    private static IEnumerator Round2()
    {
        yield return null;
        var c = MakeCtx();
        var mission = c.mission; var director = c.director; var hakem = c.hakem; var seat = c.seat; var pax = c.pax; var roster = c.roster; var boat = c.boat; var player = c.player;
        foreach (var w in StartState(c, 2)) yield return null;
        Vector3 moor = director.mooringPoint; float moorYaw = director.mooringYawDeg;
        int G = roster.groups.Count;
        var keys = new Keys();
        SetupInput();
        yield return null;
        Line("  Gerçek girdi: InputSystem sanal klavyesi '" + KeyboardName + "' (W/A/S/D ikili + E; PressForTest ve SetTestInput kullanılmaz; botun yeri değiştirilmez). Oyuncunun biniş noktasına yürüyüşü ölçülmez (ışınlanır).");

        // ---- biniş (gerçek E) ----
        Vector3 spot = seat.boardingSpot.position;
        player.Teleport(spot, FaceTo(spot, boat.transform.position));
        float t = Time.time; bool boardSeen = false;
        while (Time.time - t < 2f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Board) { boardSeen = true; break; } }
        float tourT0 = Time.time;
        var eBoard = new EPress { label = "biniş E", expect = FloodInteraction.FloodAction.Board };
        foreach (var w in PressE(c, keys, eBoard)) yield return null;
        Check("G3 gerçek E ile biniş: o karede hakem tüketti, PlayerInputReader/PlayerInteraction'a gitmedi, oyuncu botta", boardSeen && eBoard.Clean && seat.PlayerAboard && eBoard.boardingsAfter == eBoard.boardingsBefore + 1, eBoard.Detail());
        if (!seat.PlayerAboard) { Fail("Tur 2 sürdürülemiyor", "gerçek E ile binilemedi (sanal klavye girdisi oyuna ulaşmıyor olabilir)"); yield break; }
        foreach (var w in Wait(seat.lockoutSeconds + 0.1f)) yield return null;

        // ---- G3: iniş (gerçek E), bot demirden hiç oynamadan — sürüşten bağımsız ölçüm ----
        {
            t = Time.time; float open0 = -1f;
            while (Time.time - t < 5f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Exit) { open0 = Time.time - t; break; } }
            seat.GroundedExitPoint(out Vector3 land0);
            int w0 = mission.WaterRespawns;
            bool readerOff0 = c.reader != null && !c.reader.enabled;
            var eExit0 = new EPress { label = "iniş E (demirde)", expect = FloodInteraction.FloodAction.Exit };
            foreach (var w in PressE(c, keys, eExit0)) yield return null;
            float landErr0 = Vector3.Distance(player.transform.position, land0);
            foreach (var w in Wait(1.0f)) yield return null;
            Check("G3 gerçek E ile iniş (demirde): E aynı karede PlayerInputReader/PlayerInteraction'a GİTMEDİ (InteractPresses değişmedi), çifte eylem yok (yeniden biniş / telsiz / masa yok), oyuncu biniş noktasında",
                open0 >= 0f && eExit0.Clean && eExit0.exitsAfter == eExit0.exitsBefore + 1 && eExit0.boardingsAfter == eExit0.boardingsBefore && !seat.PlayerAboard && landErr0 <= 0.15f && mission.WaterRespawns == w0 &&
                seat.Boardings == eExit0.boardingsBefore && string.IsNullOrEmpty(eExit0.piHintAfter),
                eExit0.Detail() + "; inişten önce okuyucu kapalıydı " + readerOff0 + "; oyuncu iniş noktasına " + F3(landErr0) + " m, su " + w0 + " → " + mission.WaterRespawns);
            t = Time.time; bool again0 = false;
            while (Time.time - t < 3f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Board) { again0 = true; break; } }
            var eBoard0 = new EPress { label = "yeniden biniş E", expect = FloodInteraction.FloodAction.Board };
            foreach (var w in PressE(c, keys, eBoard0)) yield return null;
            Check("G3 inişten sonra gerçek E ile yeniden biniş", again0 && eBoard0.Clean && seat.PlayerAboard, eBoard0.Detail());
            if (!seat.PlayerAboard) { Fail("Tur 2 sürdürülemiyor", "yeniden binilemedi"); yield break; }
            foreach (var w in Wait(seat.lockoutSeconds + 0.1f)) yield return null;
            tourT0 = Time.time;
        }

        // ---- G1: demir → ilk grup (gerçek sürüş), al ----
        int strongest = 0; float strongestFlow = -1f;
        for (int i = 0; i < G; i++)
        {
            float f = Valley.Flow(roster.groups[i].dockPoint.x, roster.groups[i].dockPoint.z).magnitude;
            if (f > strongestFlow) { strongestFlow = f; strongest = i; }
        }
        var g0 = roster.groups[0];
        var out1 = new Leg { label = "G1 demir → grup 1 (key " + g0.key + ")", goal = director.DockPoint, goalYaw = director.DockYawDeg, want = FloodInteraction.FloodAction.Load, stationTest = strongest == 0 };
        int k0 = Mathf.Min(g0.members.Count, FloodBoatSpec.EnabledSlotCount);
        foreach (var w in DriveLeg(c, keys, out1)) yield return null;
        float loadSeconds = -1f, loadDrift = 0f;
        if (out1.pressed)
        {
            Vector3 hold = boat.transform.position; float tl = Time.time;
            while (Time.time - tl < 0.6f * k0 + 2.5f + 5f)
            {
                yield return null;
                loadDrift = Mathf.Max(loadDrift, HDist(boat.transform.position, hold));
                if (pax.Count == k0 && !pax.Busy && !director.Busy) { loadSeconds = Time.time - tl; break; }
            }
        }
        Line("  " + out1.Summary());
        Line("    rota (her ~10 m): " + out1.RouteText());
        Check("G1 gerçek sürüşle (ışınlama yok) demirden ilk gruba yanaşıldı: 'al' eylemi açıldı, yanaşma noktasına ≤ 3 m, bot demire çekilmedi / devrilmedi",
            out1.planned && out1.pressed && !out1.timedOut && out1.pressDist <= 3f && out1.recoveries == 0 && out1.minUp >= 0.85f,
            out1.planned ? (out1.pressed ? "E anında yanaşma noktasına " + F2(out1.pressDist) + " m, hız " + F2(out1.pressSpeed) + " m/s, sürüş " + F1(out1.driveSeconds) + " sn" : "E'ye basılamadı (zaman aşımı " + out1.timedOut + ")") : "rota bulunamadı");
        if (!out1.pressed || out1.stuck > 0) foreach (string l in out1.trace) Line("    iz " + l);
        Check("G1/G3 gerçek E ile alma: o karede hakem tüketti; k kişi ≤ 0.6k + 2.5 sn içinde botta; alma sırasında bot ≤ 1.0 m kaydı",
            out1.pressed && out1.press.Clean && loadSeconds >= 0f && loadSeconds <= 0.6f * k0 + 2.5f && pax.Count == k0 && loadDrift <= 1.0f,
            (out1.press != null ? out1.press.Detail() : "E yok") + "; k " + pax.Count + " / " + k0 + ", alma süresi " + F2(loadSeconds) + " sn (sınır " + F1(0.6f * k0 + 2.5f) + "), bot kayması " + F2(loadDrift) + " m");
        Check("N5-5 gerçek klavyede W + A/D birlikte: aynı karede |gaz| ve |dümen| ≥ 0.99 (eksenler birbirini kısmıyor; eskiden 0.71)", out1.maxBoth >= 0.99f,
            "sürüş boyunca aynı karede min(|gaz|, |dümen|) en çok " + F2(out1.maxBoth));
        if (pax.Count == 0) { Fail("Tur 2 sürdürülemiyor", "ilk grup alınamadı"); yield break; }

        // ---- G1: grup 1 → Pad (gerçek sürüş), indir ----
        var back1 = new Leg { label = "G1 grup 1 → Pad demiri", goal = moor, goalYaw = moorYaw, want = FloodInteraction.FloodAction.Unload, pressRadius = 0f, pressAfterAvail = 0.5f };
        int delivered0 = director.Delivered, kAboard = pax.Count;
        foreach (var w in DriveLeg(c, keys, back1)) yield return null;
        float unloadSeconds = -1f;
        if (back1.pressed)
        {
            float tu = Time.time;
            while (Time.time - tu < 0.5f * kAboard + 3f + 5f)
            {
                yield return null;
                if (director.Delivered == delivered0 + kAboard && director.Aboard == 0 && !pax.Busy && !director.Busy) { unloadSeconds = Time.time - tu; break; }
            }
        }
        float tUnloaded = Time.time;
        Line("  " + back1.Summary());
        Line("    rota (her ~10 m): " + back1.RouteText());
        Check("G1 gerçek sürüşle Pad'e dönüldü: 'indir' eylemi açıldı (demire ≤ unloadRange " + F0(director.unloadRange) + " m; ipucu 0.5 sn açık kalınca E), bot demire çekilmedi / devrilmedi",
            back1.planned && back1.pressed && !back1.timedOut && back1.pressDist <= director.unloadRange && back1.recoveries == 0 && back1.minUp >= 0.85f,
            back1.planned ? (back1.pressed ? "E anında demire " + F2(back1.pressDist) + " m, hız " + F2(back1.pressSpeed) + " m/s, sürüş " + F1(back1.driveSeconds) + " sn" : "E'ye basılamadı (zaman aşımı " + back1.timedOut + ")") : "rota bulunamadı");
        if (!back1.pressed || back1.stuck > 0) foreach (string l in back1.trace) Line("    iz " + l);
        Check("G1/G3 gerçek E ile indirme: o karede hakem tüketti; Delivered == k ≤ 0.5k + 3 sn; grup tamam (GroupsDelivered 1)",
            back1.pressed && back1.press.Clean && unloadSeconds >= 0f && unloadSeconds <= 0.5f * kAboard + 3f && director.Delivered == delivered0 + kAboard && director.GroupsDelivered == 1 && mission.RescueComplete,
            (back1.press != null ? back1.press.Detail() : "E yok") + "; Delivered " + delivered0 + " → " + director.Delivered + ", indirme süresi " + F2(unloadSeconds) + " sn (sınır " + F1(0.5f * kAboard + 3f) + "), GroupsDelivered " + director.GroupsDelivered);

        // ---- G3: iniş (gerçek E) — tuşsuz bekle, otomatik demir, "in" ----
        keys.None(); keys.Send();
        t = Time.time; float exitAt = -1f;
        while (Time.time - t < 20f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Exit) { exitAt = Time.time - t; break; } }
        float exitMoorDist = HDist(boat.transform.position, moor), exitSpeed = seat.ExitSpeed; bool autoMoored = director.AutoMoored;
        bool exitNeededReverse = false;
        if (exitAt < 0f)
        {
            exitNeededReverse = true;
            string why = ExitDiagnosis(c);
            float ts = Time.time;
            while (Time.time - ts < 3f) { keys.None(); keys.s = true; keys.Send(); yield return null; }
            keys.None(); keys.Send();
            float tw = Time.time, reopenAt = -1f;
            while (Time.time - tw < 15f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Exit) { reopenAt = Time.time - tw; break; } }
            Warn("G4 indirmeden sonra 'in' eylemi 20 sn tuşsuz beklemede AÇILMADI", why + " → S ile 3 sn geri + tuşsuz bekleme: 'in' " +
                (reopenAt >= 0f ? F1(reopenAt) + " sn sonra açıldı" : "15 sn içinde yine açılmadı (" + ExitDiagnosis(c) + ")"));
            if (reopenAt >= 0f) exitAt = 20f + 3f + reopenAt;
            exitMoorDist = HDist(boat.transform.position, moor); exitSpeed = seat.ExitSpeed; autoMoored = director.AutoMoored;
        }
        seat.GroundedExitPoint(out Vector3 land);
        int water0 = mission.WaterRespawns;
        var eExit = new EPress { label = "iniş E", expect = FloodInteraction.FloodAction.Exit };
        bool readerWasOff = c.reader != null && !c.reader.enabled;
        foreach (var w in PressE(c, keys, eExit)) yield return null;
        float tourSeconds = Time.time - tourT0;
        float landErr = Vector3.Distance(player.transform.position, land);
        foreach (var w in Wait(1.0f)) yield return null;
        Check("G4 tur sonunda (indirmeden sonra) 'in' eylemi kendiliğinden açıldı ve gerçek E ile inildi (çifte eylem yok, oyuncu biniş noktasında)",
            exitAt >= 0f && !exitNeededReverse && eExit.Clean && eExit.exitsAfter == eExit.exitsBefore + 1 && eExit.boardingsAfter == eExit.boardingsBefore && !seat.PlayerAboard && landErr <= 0.15f && mission.WaterRespawns == water0 && seat.Boardings == eExit.boardingsBefore &&
            string.IsNullOrEmpty(eExit.piHintAfter),
            eExit.Detail() + "; inişten önce okuyucu kapalıydı " + readerWasOff + (exitNeededReverse ? "; 'in' 20 sn içinde kendiliğinden açılmadı (ayrıntı yukarıdaki UYARI satırında)" : "") + "; 'in' ipucu indirmeden " + (exitAt >= 0f ? F1(exitAt + (t - tUnloaded)) + " sn sonra açıldı" : "AÇILMADI (hakem " + hakem.Current + ")") + " (demire " + F2(exitMoorDist) +
            " m, iniş hızı " + F2(exitSpeed) + " m/s, otomatik demir " + autoMoored + "), oyuncu iniş noktasına " + F3(landErr) + " m, su " + water0 + " → " + mission.WaterRespawns);
        Line("  G1 ÖZET ilk grup gerçek sürüş turu (bin E → sür → al E → dön → indir E → in E): toplam " + F1(tourSeconds) + " sn = gidiş sürüşü " + F1(out1.driveSeconds) + " + alma " + F2(loadSeconds) + " + dönüş sürüşü " + F1(back1.driveSeconds) +
             " + indirme " + F2(unloadSeconds) + " + iniş beklemesi " + (exitAt >= 0f ? F1(exitAt + (t - tUnloaded)) : "-") + " sn; yanaşmada hız " + F2(out1.pressSpeed) + " m/s (alma eşiği " + F1(director.dockMaxSpeed) + "), Pad'de hız " + F2(back1.pressSpeed) +
             " m/s; kurucunun bu grup için tahmini " + F0(2f * g0.dockDistance / FloodSliceInstaller.CruiseSpeed + 0.6f * k0 + 2.5f + 0.5f * k0 + 3f) + " sn");

        // ---- G2: akıntısı en güçlü grup ----
        if (strongest == 0)
        {
            Line("  G2 akıntısı en güçlü grup zaten ilk grup: istasyon denemesi G1 gidişinde yapıldı.");
            ReportStation(out1, strongestFlow, director);
        }
        else
        {
            // (inildiyse) yeniden bin (gerçek E), aradaki grupları test kancasıyla teslim et, demire dön, gerçek sürüşle en güçlü akıntılı gruba git
            bool exitedTour = !seat.PlayerAboard;
            if (exitedTour)
            {
                t = Time.time; bool boardAgain = false;
                while (Time.time - t < 3f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Board) { boardAgain = true; break; } }
                var eBoard2 = new EPress { label = "tur sonrası biniş E", expect = FloodInteraction.FloodAction.Board };
                foreach (var w in PressE(c, keys, eBoard2)) yield return null;
                Check("G4 tur sonunda inişten sonra gerçek E ile yeniden biniş", boardAgain && eBoard2.Clean && seat.PlayerAboard, eBoard2.Detail());
                if (!seat.PlayerAboard) { Fail("G2 sürdürülemiyor", "yeniden binilemedi"); yield break; }
                foreach (var w in Wait(seat.lockoutSeconds + 0.1f)) yield return null;
            }
            else Line("  G2 öncesi: tur sonunda inilemedi (oyuncu hâlâ botta); G6 atlandı, G2 hazırlığı test kancasıyla sürüyor.");

            // ---- G6 (bilgi; eşik yok): bot Pad kıyısına, biniş noktasına doğru burundan bindirilir (kıyıya burundan yanaşan oyuncu), tuşlar bırakılır ----
            if (exitedTour)
            {
                float tb = Time.time, bowDist = float.PositiveInfinity;
                while (Time.time - tb < 12f)
                {
                    Transform bt = boat.transform;
                    Vector3 bp = bt.position, bf = bt.forward; bf.y = 0f; bf.Normalize();
                    bowDist = HDist(bp + bf * 2.3f, spot);
                    if (bowDist < 0.4f) break;
                    float berr = Mathf.DeltaAngle(HeadingOf(bt), Mathf.Atan2(spot.x - bp.x, spot.z - bp.z) * Mathf.Rad2Deg);
                    keys.None();
                    keys.d = berr > 6f; keys.a = berr < -6f;
                    keys.w = Mathf.Abs(berr) < 25f ? boat.ForwardSpeed < 1.5f : boat.ForwardSpeed < 0.6f;
                    keys.Send();
                    yield return null;
                }
                float tp = Time.time;
                while (Time.time - tp < 1.0f) { keys.None(); keys.w = true; keys.Send(); yield return null; }   // kıyıya dayandıktan sonra 1 sn daha gaz
                keys.None(); keys.Send();
                float tw = Time.time, openAt = -1f;
                while (Time.time - tw < 10f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Exit) { openAt = Time.time - tw; break; } }
                {
                    Transform bt = boat.transform; Vector3 bf = bt.forward; bf.y = 0f; bf.Normalize();
                    bowDist = HDist(bt.position + bf * 2.3f, spot);
                }
                string beached = "bot " + V(boat.transform.position) + " başlık " + F0(HeadingOf(boat.transform)) + "°, demire " + F2(HDist(boat.transform.position, moor)) + " m, pruva ucu biniş noktasına " + F2(bowDist) + " m";
                string why = openAt >= 0f ? "" : ExitDiagnosis(c);
                string ground = StuckDiagnosis(c);
                Vector3 before = boat.transform.position;
                int recPad = director.Recoveries;
                float ts = Time.time, freedPad = -1f;
                while (Time.time - ts < 10f)
                {
                    keys.None(); keys.s = true; keys.Send(); yield return null;
                    if (HDist(boat.transform.position, before) >= 3f || director.Recoveries > recPad) { freedPad = Time.time - ts; break; }
                }
                keys.None(); keys.Send();
                float backed = HDist(boat.transform.position, before);
                tw = Time.time; float reopenAt = -1f;
                while (Time.time - tw < 15f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Exit) { reopenAt = Time.time - tw; break; } }
                string after = "; " + ground + "; sonra S: bot " + (freedPad >= 0f ? F1(freedPad) + " sn'de " : "10 sn'de yalnız ") + F2(backed) + " m geri çıktı (kurtarma " + (director.Recoveries - recPad) + "), tuşsuz beklemede 'in' " +
                               (reopenAt >= 0f ? F1(reopenAt) + " sn sonra açık" : "15 sn içinde açılmadı (" + ExitDiagnosis(c) + ")");
                Check("N5-1 Pad kıyısına burundan bindirilen bot (gerçek W; kıyıya dayandıktan sonra 1 sn daha gaz): 'in' ≤ 10 sn içinde açılır VE gerçek S ile ≤ 10 sn'de 3 m geri çıkar (ya da kurtarma tetiklenir). Geri çıktıktan sonraki 'in' durumu yalnız bilgidir (bot derin suda, demire > 5 m durursa 'in' kurala göre kapalıdır)",
                    openAt >= 0f && freedPad >= 0f,
                    "'in' " + (openAt >= 0f ? F1(openAt) + " sn sonra açıldı" : "10 sn içinde AÇILMADI (" + why + ")") + "; " + beached + after);
            }

            // ---- N5-1: açık sudaki sığlık (bulgu: (−112, −232) çevresi, derinlik 0.1–0.4 m) — bilerek sok, gerçek S ile kurtul ----
            if (seat.PlayerAboard)
            {
                Vector3 shoal = Vector3.zero; float shoalDepth = float.PositiveInfinity; bool shoalFound = false;
                for (float dx = -8f; dx <= 8f; dx += 1f)
                    for (float dz = -8f; dz <= 8f; dz += 1f)
                    {
                        float x = -112f + dx, z = -232f + dz;
                        if (BoxBlocked(c, x, z, 1.0f)) continue;
                        float d = ProbeDepth(c, x, z, out _);
                        float score = Mathf.Abs(d - 0.2f);
                        if (d >= 0.05f && d <= 0.40f && score < Mathf.Abs(shoalDepth - 0.2f)) { shoalDepth = d; shoal = new Vector3(x, 0f, z); shoalFound = true; }
                    }
                Vector3 from = Vector3.zero; bool fromFound = false;
                if (shoalFound)
                    for (float r = 12f; r <= 20f && !fromFound; r += 2f)
                        for (int a = 0; a < 24 && !fromFound; a++)
                        {
                            float ang = a * 15f * Mathf.Deg2Rad;
                            Vector3 p = shoal + new Vector3(Mathf.Sin(ang) * r, 0f, Mathf.Cos(ang) * r);
                            if (ProbeDepthMin(c, p.x, p.z, 1.5f) < 1.2f || BoxBlocked(c, p.x, p.z, 2.6f)) continue;
                            bool clear = true;
                            for (float u = 2f; u < r - 0.5f && clear; u += 1.5f)
                            {
                                Vector3 q = Vector3.Lerp(p, shoal, u / r);
                                if (BoxBlocked(c, q.x, q.z, 1.2f)) clear = false;
                            }
                            if (clear) { from = p; fromFound = true; }
                        }
                if (!shoalFound || !fromFound)
                    Fail("N5-1 sığlık (−112, −232)", shoalFound ? "sığlığa " + V(shoal) + " (derinlik " + F2(shoalDepth) + " m) düz, derin bir yaklaşma hattı bulunamadı" : "çevresinde (±8 m) derinliği 0.05–0.40 m olan nokta bulunamadı (harita değişmiş olabilir)");
                else
                {
                    // hazırlık: bot sığlığın 12–20 m açığındaki derin suya konur (yol ölçülmez); buradan sonrası gerçek tuşlar
                    boat.PlaceOnWater(from, Mathf.Atan2(shoal.x - from.x, shoal.z - from.z) * Mathf.Rad2Deg);
                    foreach (var w in Wait(0.4f)) yield return null;
                    int recShoal = director.Recoveries;
                    float tIn = Time.time, slow = 0f, maxIn = 0f; bool grounded = false;
                    while (Time.time - tIn < 12f)
                    {
                        Vector3 bp = boat.transform.position;
                        float berr = Mathf.DeltaAngle(HeadingOf(boat.transform), Mathf.Atan2(shoal.x - bp.x, shoal.z - bp.z) * Mathf.Rad2Deg);
                        keys.None();
                        keys.w = true; keys.d = berr > 6f && HDist(bp, shoal) > 3f; keys.a = berr < -6f && HDist(bp, shoal) > 3f;
                        keys.Send();
                        yield return null;
                        maxIn = Mathf.Max(maxIn, boat.HorizontalSpeed);
                        slow = Time.time - tIn > 1.5f && boat.HorizontalSpeed < 0.2f ? slow + Time.deltaTime : 0f;
                        if (slow >= 1.0f) { grounded = true; break; }
                        if (director.Recoveries > recShoal) break;
                    }
                    keys.None(); keys.Send();
                    foreach (var w in Wait(1.0f)) yield return null;
                    Vector3 stuckPos = boat.transform.position;
                    string stuckDiag = StuckDiagnosis(c);
                    bool shallows = seat.HullInShallows, exitOpen = hakem.Current == FloodInteraction.FloodAction.Exit;
                    float tOut = Time.time, freed = -1f; int recBefore = director.Recoveries;
                    while (Time.time - tOut < 10f)
                    {
                        keys.None(); keys.s = true; keys.Send(); yield return null;
                        if (HDist(boat.transform.position, stuckPos) >= 3f || director.Recoveries > recBefore) { freed = Time.time - tOut; break; }
                    }
                    keys.None(); keys.Send();
                    float outDist = HDist(boat.transform.position, stuckPos);
                    foreach (var w in Wait(0.5f)) yield return null;
                    Check("N5-1 açık sudaki sığlığa (derinlik 0.05–0.40 m) gerçek W ile bilerek sokulan bot: oturdu; durmuşken 'in' açık (kilit yok); gerçek S ile ≤ 10 sn'de 3 m geri çıktı ya da kurtarma tetiklendi; devrilmedi",
                        grounded && shallows && exitOpen && freed >= 0f && Vector3.Dot(boat.transform.up, Vector3.up) >= 0.85f,
                        "sığlık " + V(shoal) + " (ışınla ölçülen derinlik " + F2(shoalDepth) + " m), yaklaşma " + V(from) + "; giriş hızı en çok " + F1(maxIn) + " m/s, oturdu " + grounded + " → bot " + V(stuckPos) + ", gövde sığlıkta " + shallows +
                        ", durmuşken hakem " + (exitOpen ? "Exit ('in' açık)" : hakem.Current.ToString()) + "; S: " + (freed >= 0f ? F1(freed) + " sn'de " + F2(outDist) + " m" : "10 sn'de yalnız " + F2(outDist) + " m") + ", kurtarma (giriş / çıkış) " +
                        (recBefore - recShoal) + " / " + (director.Recoveries - recBefore) + "; " + stuckDiag);
                    // derin suda (yanaşma noktası) iniş kapalı kalmalı
                    boat.PlaceOnWater(director.DockPoint, director.DockYawDeg);
                    foreach (var w in Wait(1.0f)) yield return null;
                    bool deepExit = hakem.Current == FloodInteraction.FloodAction.Exit || seat.CanExit(out _);
                    Check("N5-1 karşı örnek: derin suda (hedef grubun yanaşma noktası) durgun botta 'in' KAPALI", !deepExit && !seat.HullInShallows,
                        "yanaşma noktası derinliği " + F2(Valley.Depth(director.DockPoint.x, director.DockPoint.z)) + " m, hakem " + hakem.Current + ", CanExit " + seat.CanExit(out _) + ", gövde sığlıkta " + seat.HullInShallows);
                }
            }
            keys.None(); keys.Send();
            if (pax.Count > 0)
            {
                var ur0 = new UnloadResult();
                foreach (var w in TeleportUnload(c, ur0)) yield return null;
            }
            int guard = 0;
            while (director.HasTarget && director.TargetIndex < strongest && guard++ < 12)
            {
                var lr = new LoadResult(); var ur = new UnloadResult();
                foreach (var w in TeleportLoad(c, lr)) yield return null;
                foreach (var w in TeleportUnload(c, ur)) yield return null;
                if (lr.k == 0 || ur.seconds < 0f) break;
            }
            Line("  G2 hazırlık: aradaki gruplar test kancasıyla teslim edildi (Delivered " + director.Delivered + ", hedef indeks " + director.TargetIndex + " / beklenen " + strongest + "); bot demire kondu, buradan sonrası gerçek sürüş.");
            if (director.TargetIndex != strongest) { Fail("G2 hazırlık: hedef akıntısı en güçlü grup olmadı", "hedef indeks " + director.TargetIndex + ", beklenen " + strongest); yield break; }
            boat.PlaceOnWater(moor, moorYaw);
            foreach (var w in Wait(0.5f)) yield return null;
            var gs = roster.groups[strongest];
            int ks = Mathf.Min(gs.members.Count, FloodBoatSpec.EnabledSlotCount);
            var legS = new Leg { label = "G2 demir → grup " + (strongest + 1) + " (key " + gs.key + ", akıntı " + F2(strongestFlow) + " m/s)", goal = director.DockPoint, goalYaw = director.DockYawDeg, want = FloodInteraction.FloodAction.Load, stationTest = true,
                                 pressAfterAvail = 9999f, anywhereAfter = 90f, useApproach = true, approachYaw = director.DockYawDeg };   // akıntıya karşı (yanaşma başlığıyla) gir
            foreach (var w in DriveLeg(c, keys, legS)) yield return null;
            float loadS = -1f, driftS = 0f;
            if (legS.pressed)
            {
                Vector3 hold = boat.transform.position; float tl = Time.time;
                while (Time.time - tl < 0.6f * ks + 2.5f + 5f)
                {
                    yield return null;
                    driftS = Mathf.Max(driftS, HDist(boat.transform.position, hold));
                    if (pax.Count == ks && !pax.Busy && !director.Busy) { loadS = Time.time - tl; break; }
                }
            }
            Line("  " + legS.Summary());
            Line("    rota (her ~10 m): " + legS.RouteText());
            ReportStation(legS, strongestFlow, director);
            Check("G2 akıntısı en güçlü gruba (yanaşma noktasında " + F2(strongestFlow) + " m/s) gerçek sürüşle varıldı ve 'al' eylemi açıldı (oyunun kuralı, N5: YANAŞMA NOKTASINA ≤ " + F0(director.loadRange) + " m ve yere göre hız ≤ " +
                  F1(director.dockMaxSpeed) + " m/s; demire çekme / devrilme yok)",
                legS.planned && legS.pressed && !legS.timedOut && legS.firstActionAt >= 0f && legS.pressDist <= director.loadRange && legS.firstActionDist <= director.loadRange + 0.5f && legS.recoveries == 0 && legS.minUp >= 0.85f,
                legS.planned ? (legS.pressed ? "'al' ilk " + F1(legS.firstActionAt) + " sn'de açıldı (yanaşma noktasına " + F1(legS.firstActionDist) + " m, grup merkezine " + F1(legS.firstActionCenter) + " m, hız " + F2(legS.firstActionSpeed) +
                    " m/s); E anında yanaşma noktasına " + F2(legS.pressDist) + " m, grup merkezine " + F1(legS.pressCenter) + " m, yere göre hız " + F2(legS.pressSpeed) + " m/s, o noktada akıntı " + F2(legS.pressFlow) + " m/s, sürüş " + F1(legS.driveSeconds) + " sn" :
                    "E'ye basılamadı (zaman aşımı " + legS.timedOut + ", 'al' ilk " + (legS.firstActionAt >= 0f ? F1(legS.firstActionAt) + " sn'de" : "hiç") + ")") : "rota bulunamadı");
            if (legS.pressed && legS.pressDist <= 3f) Line("  G2 hassas yanaşma: yanaşma noktasına ≤ 3 m varıldı (" + F2(legS.pressDist) + " m), ölçüm yanaşma noktasında yapıldı.");
            else Warn("G2 hassas yanaşma BAŞARILAMADI: otomatik sürücü " + F0(legS.anywhereAfter) + " sn içinde yanaşma noktasına ≤ 3 m varamadı",
                "E anında yanaşma noktasına " + F2(legS.pressDist) + " m; istasyon ölçümü 'al' eyleminin açık olduğu yerde yapıldı (yanaşma noktasındaki " + F2(strongestFlow) + " m/s akıntıyı temsil etmeyebilir)");
            if (!legS.pressed || legS.stuck > 0) foreach (string l in legS.trace) Line("    iz " + l);
            Check("G2 güçlü akıntıda gerçek E ile alma: k kişi ≤ 0.6k + 2.5 sn içinde botta; alma sırasında bot ≤ 1.0 m kaydı",
                legS.pressed && legS.press.Clean && loadS >= 0f && loadS <= 0.6f * ks + 2.5f && pax.Count == ks && driftS <= 1.0f,
                (legS.press != null ? legS.press.Detail() : "E yok") + "; k " + pax.Count + " / " + ks + ", alma süresi " + F2(loadS) + " sn (sınır " + F1(0.6f * ks + 2.5f) + "), bot kayması " + F2(driftS) + " m");
        }
        keys.None(); keys.Send();
        yield return null;
        Check("Tur 2 istisna yok", exceptions == 0, exceptions + " istisna" + (exceptionLines.Count > 0 ? ": " + string.Join(" | ", exceptionLines) : ""));
        // Tur bilerek "kirli" bırakılır (oyuncu ve yolcular botta, açık suda): tur 3'ün sızıntı denetimi bunu sınar.
    }

    private static void ReportStation(Leg leg, float flow, FloodRescueDirector director)
    {
        if (leg.stationSeconds <= 0f) { Line("  G2 istasyon denemesi yapılamadı (yanaşma noktasına varılamadı)."); return; }
        Line("  G2 ölçüm (yanaşma noktasındaki akıntı " + F2(flow) + " m/s, alma hız eşiği " + F1(director.dockMaxSpeed) + " m/s, menzil yanaşma noktasına " + F0(director.loadRange) + " m): ölçüm yanaşma noktasına " + F1(leg.stationDist) +
             " m uzakta başladı (oradaki akıntı " + F2(leg.stationFlow) + " m/s); tuşlarla yerinde tutma " + F1(leg.stationSeconds) + " sn → 'al' açık kalma oranı %" +
             F0(leg.stationAvail * 100f) + ", yere göre hız ortalama " + F2(leg.stationSpeedMean) + " / en çok " + F2(leg.stationSpeedMax) + " m/s, tutma noktasından en çok " + F1(leg.stationDistMax) + " m; tuşlar bırakılınca " +
             F1(leg.driftSeconds) + " sn → 'al' açık kalma oranı %" + F0(leg.driftAvail * 100f) + (leg.driftLostAt >= 0f ? " (ilk " + F2(leg.driftLostAt) + " sn'de kapandı)" : " (hiç kapanmadı)") + ", sürüklenme " + F1(leg.driftDist) +
             " m, sondaki hız " + F2(leg.driftSpeedEnd) + " m/s; gövde teması: tutmanın sonunda " + leg.stationContact + ", sürüklenmenin sonunda " + leg.driftContact +
             (leg.stationContact != "yok" || leg.driftContact != "yok" ? " (DİKKAT: bot bir yüzeye dayalıyken ölçüldü; serbest su ölçümü değil)" : ""));
    }

    // ================================================================== tur 3: sızıntı + kare süresi

    private static IEnumerator Round3()
    {
        yield return null;
        var c = MakeCtx();
        var mission = c.mission; var director = c.director; var hakem = c.hakem; var seat = c.seat; var pax = c.pax; var boat = c.boat; var player = c.player;
        foreach (var w in StartState(c, 3)) yield return null;

        var cam = Camera.main;
        if (cam == null) { Fail("G5 ana kamera", "Camera.main yok"); yield break; }
        var rt = new RenderTexture(PerfWidth, PerfHeight, 24, RenderTextureFormat.ARGB32);
        var one = new Texture2D(1, 1, TextureFormat.RGB24, false);
        int animators = UnityEngine.Object.FindObjectsByType<Animator>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Count(a => a.isActiveAndEnabled);
        int renderers = UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Count(r => r.enabled);
        Line("  G5 yöntem: batchmode oyun görünümü çizmez; ana kamera (URP, uzak " + F0(cam.farClipPlane) + " m) her kare elle " + PerfWidth + "×" + PerfHeight + " RenderTexture'a çizdirildi ve 1 piksel geri okunarak GPU beklendi. " +
             "Kare süresi = ardışık oyun kareleri arası gerçek zaman (editör yükü dahil; oyuncu derlemesi değil; HUD tuvali dahil değil). vSync " + QualitySettings.vSyncCount + ", hedef kare hızı " + Application.targetFrameRate +
             ", kalite '" + QualitySettings.names[QualitySettings.GetQualityLevel()] + "', etkin Animator " + animators + ", etkin Renderer " + renderers);
        for (int i = 0; i < 10; i++) { ForceRender(cam, rt, one); yield return null; }   // ısınma (shader derleme vb.)

        // (i) yaya, doğma noktasında (kamera oyuncunun arkasında, Pad ve köye bakar)
        var statsFoot = new FrameStats();
        float t = Time.time;
        while (Time.time - t < 10f) { ForceRender(cam, rt, one); yield return null; statsFoot.Mark(); }
        Line("  G5 yaya, doğma noktasında 10 sn, çizim " + PerfWidth + "×" + PerfHeight + ": " + statsFoot.Summary());

        // (ii) botta, yolcularla sürüş
        Vector3 spot = seat.boardingSpot.position;
        player.Teleport(spot, FaceTo(spot, boat.transform.position));
        t = Time.time;
        while (Time.time - t < 2f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Board) break; }
        hakem.PressForTest();
        t = Time.time;
        while (Time.time - t < 1f) { yield return null; if (seat.PlayerAboard) break; }
        if (!seat.PlayerAboard) { Fail("G5 biniş", "PressForTest ile binilemedi"); yield break; }
        foreach (var w in Wait(seat.lockoutSeconds + 0.1f)) yield return null;
        var lr = new LoadResult();
        foreach (var w in TeleportLoad(c, lr)) yield return null;
        boat.PlaceOnWater(director.mooringPoint + new Vector3(30f, 0f, 0f), 0f);
        yield return null;
        var statsDrive = new FrameStats();
        float tD = Time.time;
        while (Time.time - tD < 20f)
        {
            seat.SetTestInput(true, 1f, 0.6f * Mathf.Sin(2f * Mathf.PI * 0.2f * (Time.time - tD)));
            ForceRender(cam, rt, one);
            yield return null;
            statsDrive.Mark();
        }
        Line("  G5 botta " + pax.Count + " yolcuyla 20 sn sürüş (20 köylü + bot + harita), çizim " + PerfWidth + "×" + PerfHeight + ": " + statsDrive.Summary());
        var statsBare = new FrameStats();
        tD = Time.time;
        while (Time.time - tD < 8f)
        {
            seat.SetTestInput(true, 1f, 0.6f * Mathf.Sin(2f * Mathf.PI * 0.2f * (Time.time - tD)));
            yield return null;
            statsBare.Mark();
        }
        seat.SetTestInput(false);
        Line("  G5 karşılaştırma, aynı sürüş çizim zorlanmadan 8 sn (yalnız simülasyon + editör): " + statsBare.Summary());
        Check("G5 kare süresi ölçüldü (eşik yok; yalnız ölçüm)", statsFoot.Count > 50 && statsDrive.Count > 100 && pax.Count > 0, "yaya " + statsFoot.Count + " kare, sürüş " + statsDrive.Count + " kare, yolcu " + pax.Count);
        rt.Release();
        UnityEngine.Object.Destroy(rt);
        UnityEngine.Object.Destroy(one);
        // ---- N5-6 / N5-7: oyuncu ve yolcular bottayken koltuk bileşeni / bot GameObject'i kapatılıp açılır ----
        {
            boat.PlaceOnWater(director.mooringPoint, director.mooringYawDeg);
            foreach (var w in Wait(1.0f)) yield return null;
            // (a) yalnız koltuk bileşeni
            float pay0 = boat.Payload; int ex0 = seat.Exits, water6 = mission.WaterRespawns;
            bool aboard0 = seat.PlayerAboard && player.transform.parent == boat.DriverSeat;
            seat.enabled = false;
            bool relA = !seat.PlayerAboard && !FloodLink.PlayerAboard && player.transform.parent == null && player.enabled && (c.cc == null || c.cc.enabled) && (c.reader == null || c.reader.enabled) && (c.pi == null || c.pi.enabled) &&
                        Mathf.Abs(boat.Payload - (pay0 - seat.driverMass)) <= 1e-3f &&
                        (c.orbit == null || (Mathf.Approximately(c.orbit.distance, savedOrbitDistance) && Mathf.Approximately(c.orbit.pivotHeight, savedOrbitPivot) && c.orbit.obstructionIgnoreRoot != boat.transform));
            Vector3 landA = player.transform.position;
            float depthA = Valley.WaterLevel(landA.z) - landA.y, hullA = seat.HullDistance(landA, out _);
            seat.enabled = true;
            foreach (var w in Wait(1.5f)) yield return null;
            bool stayedA = HDist(player.transform.position, landA) <= 1.0f && mission.WaterRespawns == water6;
            player.Teleport(spot, FaceTo(spot, boat.transform.position));
            t = Time.time;
            while (Time.time - t < 3f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Board) break; }
            hakem.PressForTest();
            t = Time.time;
            while (Time.time - t < 1f) { yield return null; if (seat.PlayerAboard) break; }
            bool reboardA = seat.PlayerAboard && boat.Mode == BoatMode.Driven;
            Check("N5-6 oyuncu bottayken koltuk bileşeni kapatılınca aynı çağrıda zorunlu iniş: oyuncu koltuktan ayrıldı (ebeveyn yok), hareket bileşenleri / CharacterController / kamera geri yüklendi, sürücü yükü çıktı, suya düşmedi; bileşen açılınca yeniden binilebiliyor",
                aboard0 && relA && depthA <= seat.exitWadeDepth + 0.01f && hullA >= 0.35f && stayedA && reboardA,
                "önce botta " + aboard0 + ", kapatınca serbest " + relA + " (botta " + seat.PlayerAboard + ", yük " + F1(pay0) + " → beklenen " + F1(pay0 - seat.driverMass) + "), iniş " + V(landA) + " (su derinliği " + F2(depthA) + " m, gövdeye " + F2(hullA) +
                " m), 1.5 sn sonra yerinde " + stayedA + ", su " + water6 + " → " + mission.WaterRespawns + ", yeniden biniş " + reboardA + ", iniş sayısı " + ex0 + " → " + seat.Exits);
            if (!seat.PlayerAboard) { Fail("N5-6 sürdürülemiyor", "yeniden binilemedi"); yield break; }
            foreach (var w in Wait(seat.lockoutSeconds + 0.1f)) yield return null;

            // (b) bot GameObject'i (oyuncu + yolcular içinde)
            var seated = pax.Aboard.OfType<FloodVillager>().ToList();
            var all = AllVillagers(c.roster).ToList();
            int waiting0 = director.RemainingAtSpot, target0 = director.TargetIndex;
            water6 = mission.WaterRespawns;
            boat.gameObject.SetActive(false);
            yield return null; yield return null;
            boat.gameObject.SetActive(true);
            for (int i = 0; i < 4; i++) yield return null;
            bool relB = !seat.PlayerAboard && player.transform.parent == null && player.gameObject.activeInHierarchy && player.enabled && (c.cc == null || c.cc.enabled) && (c.reader == null || c.reader.enabled) && (c.pi == null || c.pi.enabled) &&
                        (c.orbit == null || (Mathf.Approximately(c.orbit.distance, savedOrbitDistance) && c.orbit.obstructionIgnoreRoot != boat.transform));
            float worstHome = 0f; int notWaiting = 0, stillChild = 0;
            foreach (var v in seated)
            {
                int idx = all.IndexOf(v);
                if (v.Pose != RescuePose.Waiting) notWaiting++;
                if (v.transform.IsChildOf(boat.transform)) stillChild++;
                if (idx >= 0 && idx < savedVillagerPos.Count) worstHome = Mathf.Max(worstHome, Vector3.Distance(v.transform.position, savedVillagerPos[idx]));
            }
            bool massOk = Mathf.Abs(boat.Payload) <= 1e-3f && Mathf.Abs(boat.Body.mass - boat.hullMass) <= 1e-3f;
            foreach (var w in Wait(1.5f)) yield return null;
            Check("N5-6 bot GameObject'i (oyuncu + " + seated.Count + " yolcu içinde) kapatılıp açılınca ilk karelerde zorunlu iniş: oyuncu serbest ve etkin, bileşenleri açık, kamera geri yüklendi, suya düşmedi",
                seated.Count > 0 && relB && mission.WaterRespawns == water6,
                "serbest " + relB + " (botta " + seat.PlayerAboard + ", ebeveyn " + (player.transform.parent != null ? player.transform.parent.name : "yok") + "), oyuncu " + V(player.transform.position) + ", su " + water6 + " → " + mission.WaterRespawns);
            Check("N5-7 aynı kapat/aç: oturan yolcular Seated → Waiting, botun çocuğu değil, kurulum konumunda (≤ 1e-3 m); yolcu kaydı ve yükü sıfır (kütle = gövde); hedef grupta bekleyen sayısı geri geldi",
                seated.Count > 0 && notWaiting == 0 && stillChild == 0 && worstHome <= 1e-3f && pax.Count == 0 && !pax.Busy && pax.PendingRestores == 0 && massOk && director.TargetIndex == target0 &&
                director.RemainingAtSpot == waiting0 + seated.Count,
                seated.Count + " yolcu: Waiting olmayan " + notWaiting + ", hâlâ botun çocuğu " + stillChild + ", konum sapması en çok " + worstHome.ToString("E1", Inv) + " m, yolcu kaydı " + pax.Count + ", yük " + F1(boat.Payload) + ", kütle " +
                F1(boat.Body.mass) + ", bekleyen " + waiting0 + " → " + director.RemainingAtSpot);
            // grup yeniden yüklenebilir (hata buydu: Seated kalan kişiler bir daha alınamıyordu)
            player.Teleport(spot, FaceTo(spot, boat.transform.position));
            t = Time.time;
            while (Time.time - t < 3f) { yield return null; if (hakem.Current == FloodInteraction.FloodAction.Board) break; }
            hakem.PressForTest();
            t = Time.time;
            while (Time.time - t < 1f) { yield return null; if (seat.PlayerAboard) break; }
            var lr7 = new LoadResult();
            if (seat.PlayerAboard)
            {
                foreach (var w in Wait(seat.lockoutSeconds + 0.1f)) yield return null;
                foreach (var w in TeleportLoad(c, lr7)) yield return null;
            }
            Check("N5-7 sıfırlanan grup yeniden bota alınabiliyor (PlaceOnWater(DockPoint) → PressForTest → k kişi botta)", seat.PlayerAboard && lr7.k == seated.Count && lr7.seconds >= 0f && pax.Count == seated.Count,
                "botta " + seat.PlayerAboard + ", k " + lr7.k + " / " + seated.Count + ", süre " + F2(lr7.seconds) + " sn, botta oturan " + pax.Count);
        }
        Check("Tur 3 istisna yok (üç tur)", exceptions == 0, exceptions + " istisna" + (exceptionLines.Count > 0 ? ": " + string.Join(" | ", exceptionLines) : ""));
    }

    // ================================================================== bitiş

    private static void Complete()
    {
        EditorApplication.update -= Tick;
        EditorApplication.playModeStateChanged -= OnPlayMode;
        Application.logMessageReceived -= OnLog;
        OrbitCamera.IgnoreSavedMode = savedIgnoreMode;
        RestoreInput();
        try
        {
            bool dirty = false;
            for (int i = 0; i < SceneManager.sceneCount; i++) dirty |= SceneManager.GetSceneAt(i).isDirty;
            Check("Sel sahnesi değiştirilmedi (Play sonrası kirli değil, kaydedilmedi)", !dirty, "kirli " + dirty);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Check("Sanal klavye kaldırıldı", InputSystem.devices.Count(d => d is Keyboard) == savedKeyboards || savedVillagerPos.Count == 0, "klavye " + InputSystem.devices.Count(d => d is Keyboard) + " / " + savedKeyboards);
        }
        catch (Exception e) { Fail("temizlik istisna", e.ToString()); }
        try { CheckGit(); }
        catch (Exception e) { Fail("git status istisna", e.ToString()); }
        if (shotPaths.Count > 0) Line("Görüntüler: " + string.Join(", ", shotPaths));
        else Line("Görüntü yok (" + (graphics ? "alınamadı" : "grafik aygıtı yok") + ")");

        running = false; round = 0;
        SessionState.EraseInt(RoundKey);
        Line(allOk ? "FLOODSLICE VERIFY OK" : "FLOODSLICE VERIFY FAILED");
        Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
        File.WriteAllText(ReportPath, report.ToString().Replace("\r\n", "\n"), new UTF8Encoding(false));
        Debug.Log(report.ToString());
        bool ok = allOk;
        if (batch) EditorApplication.delayCall += () => EditorApplication.Exit(ok ? 0 : 1);
    }

    private static void CheckGit()
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git", "-c core.quotepath=false status --porcelain --untracked-files=all")
        {
            WorkingDirectory = Directory.GetCurrentDirectory(), UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        string output;
        using (var p = System.Diagnostics.Process.Start(psi))
        {
            output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(30000);
            if (p.ExitCode != 0) { Fail("git status", "çıkış kodu " + p.ExitCode + ": " + p.StandardError.ReadToEnd()); return; }
        }
        var lines = output.Replace("\r", "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var foreign = new List<string>();
        foreach (string l in lines)
        {
            string path = l.Length > 3 ? l.Substring(3).Trim().Trim('"') : l;
            if (Array.IndexOf(OwnedFiles, path) < 0) foreign.Add(l.Trim());
        }
        Check("git status --porcelain: yalnız sahip dosyalar (+ gitignore yolları)", foreign.Count == 0,
            lines.Length + " satır, yabancı " + foreign.Count + (foreign.Count > 0 ? ": " + string.Join(" | ", foreign.Take(12)) : ""));
    }

    // ================================================================== yardımcılar

    private static float HDist(Vector3 a, Vector3 b) { float dx = a.x - b.x, dz = a.z - b.z; return Mathf.Sqrt(dx * dx + dz * dz); }
    private static string F0(float v) { return v.ToString("F0", Inv); }
    private static string F1(float v) { return v.ToString("F1", Inv); }
    private static string F2(float v) { return v.ToString("F2", Inv); }
    private static string F3(float v) { return v.ToString("F3", Inv); }
    private static string V(Vector3 v) { return "(" + F2(v.x) + ", " + F2(v.y) + ", " + F2(v.z) + ")"; }

    private static void Line(string s) { report.AppendLine(s); }
    private static void Warn(string name, string detail) { report.AppendLine("[UYARI] " + name + (string.IsNullOrEmpty(detail) ? "" : " — " + detail)); }
    private static void Fail(string name, string detail) { Check(name, false, detail); }
    private static void Check(string name, bool ok, string detail)
    {
        if (!ok) allOk = false;
        report.AppendLine((ok ? "[OK] " : "[FAIL] ") + name + (string.IsNullOrEmpty(detail) ? "" : " — " + detail));
    }
}
