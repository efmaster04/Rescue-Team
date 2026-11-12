using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RescueFlood;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

/// N1 kabul doğrulaması: köylü FBX importu, biçim, denetleyici, prefab (edit) ve botta oturma ölçümü, bekleme davranışı,
/// görüntüler (Play, boş sahne). AssetDatabase.SaveAssets çağırmaz, ProjectSettings'e ve Sel sahnesine dokunmaz.
/// Eşikler brief'teki sayılardır; gevşetilmez.
public static class FloodVillagerVerify
{
    private const string OutDir = "Captures/Flood";
    private const string ReportName = "floodvillager_report.txt";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Regex Forbidden = new Regex("scarf|basort|başört|yazma|takke|kufi|headwrap|hijab|turban", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Ölçüm eşikleri (brief V5)
    private const float HipsLowY = 0.70f, FrameRatioMin = 0.99f;
    private const float HipsOverSurfaceMin = 0.00f, HipsOverSurfaceMax = 0.35f;
    private const float SideMargin = 0.05f, DeckMargin = 0.01f;
    private const float PivotMin = 0.10f, CapsuleMin = -0.02f;
    private const float HipsDriftMax = 0.05f, FootDriftMax = 0.06f;
    private const float WarmupSeconds = 1.0f, V5Seconds = 20f, V6Seconds = 60f, V8Seconds = 30f;
    private const float GarmentOverlapX = 0.02f, GarmentSideMargin = 0.08f;

    // Kapsül segmentleri (FloodVillagerBuilder.MeasuredBones indeksleri) ve yarıçapları
    private static readonly int[] SegA = { 0, 5, 6, 7, 8, 11, 12, 13, 14 };
    private static readonly int[] SegB = { 4, 7, 8, 9, 10, 13, 14, 15, 16 };
    private static readonly float[] SegR = { 0.14f, 0.05f, 0.05f, 0.045f, 0.045f, 0.07f, 0.07f, 0.055f, 0.055f };
    private const int HipsIndex = 0, LeftFootIndex = 15, RightFootIndex = 16;
    private static bool IsArmBone(int b) { return (b >= 5 && b <= 10) || b >= 17; }
    private static bool IsArmSegment(int s) { return s >= 1 && s <= 4; }

    private static StringBuilder report;
    private static bool allOk, batch;
    private static int stage, frames;
    private static double startedAt;
    private static float stageT0;
    private static List<FloodVillagerBuilder.ModelInfo> infos, ranked;
    private static FloodVillagerVerifyRunner runner;
    private static readonly List<Trial> trials = new List<Trial>();
    private static readonly List<GameObject> spawned = new List<GameObject>();
    private static Trial[] fixedTrials;                // [0] oturak, [1] zemin
    private static readonly List<Trial> scanTrials = new List<Trial>();
    private static Trial v6;
    private static Mesh scratch;
    private static readonly List<Vector3> scratchVerts = new List<Vector3>();
    private static bool graphics;

    // V7b
    private static readonly List<Person> v7People = new List<Person>();
    private static float[] v7MaxDev;
    private static float v7T0;
    // V8
    private static FloodVillager v8Waiter, v8Decor, v8Seq;
    private static float v8T0, v8LastSwitch;
    private static int v8LastAnim, v8Switches, v8Checks, v8ChecksOk, v8DecorFrames, v8DecorIdle;
    private static bool v8Pending, v8Done;
    private static float v8FractionAtEnd;
    // V9
    private static readonly List<Shot> shots = new List<Shot>();

    private sealed class Person
    {
        public string variant;
        public int slot;
        public bool bench;
        public string clip, state;
        public FloodVillager v;
        public Animator animator;
        public Transform slotT;
        public Transform[] bones;
        public Vector3[] local = new Vector3[FloodVillagerBuilder.MeasuredBones.Length];   // bot-yerel, son kare
        public SkinnedMeshRenderer[] garment;
        public readonly List<Vector3> hips = new List<Vector3>(), footL = new List<Vector3>(), footR = new List<Vector3>();
        public int hipsLow, stateOk;
        public float overSurfaceMin = float.MaxValue, overSurfaceMax = float.MinValue;
        public SkinnedMeshRenderer[] head;
        public float selfLeg = float.MaxValue, selfTorso = float.MaxValue, handKnee = float.MaxValue;   // bilgi: kendi önkolu ↔ kendi bacağı / gövdesi kapsül açıklığı, el ↔ diz pivot uzaklığı
        public int armsOk;
        public float gx0, gx1, hx0, hx1;
    }

    private sealed class Trial
    {
        public string label;
        public FloodBoat host;
        public bool moving, garment, done;
        public Vector3 origin, pos;
        public float t0, duration;
        public int counted, frame;
        public readonly List<Person> people = new List<Person>();
        public float xOver = float.MinValue, zMin = float.MaxValue, zMax = float.MinValue, yOverDeck = float.MaxValue;
        public float minPivot = float.MaxValue, minCapsule = float.MaxValue;
        public string xWorst = "", yWorst = "", pivotWorst = "", capsuleWorst = "";
        public bool nan;
        public float xOverBody = float.MinValue, minPivotBody = float.MaxValue, minCapsuleBody = float.MaxValue;   // bilgi: kol kemikleri hariç
        public int bakeFrames, overlapFrames, outsideFrames, headBenchFrames, headFloorFrames;
        public float maxOverlap = float.MinValue, maxOutside = float.MinValue, maxHeadBench = float.MinValue, maxHeadFloor = float.MinValue;
        // sonuç
        public bool passA, passB, passC, passD, passE, pass;
        public float hipsDrift, footDrift, lowRatio = 1f, stateRatio = 1f, overMin, overMax;
    }

    private sealed class Shot
    {
        public string name;
        public int w, h;
        public Camera cam;
        public RenderTexture rt;
    }

    [MenuItem("Rescue Team/Sel Vadisi/Köylüleri Doğrula")]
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
        trials.Clear(); spawned.Clear(); scanTrials.Clear(); v7People.Clear(); shots.Clear();
        fixedTrials = null; v6 = null; runner = null; v8Waiter = null; v8Decor = null; v8Done = false;
        Line("FLOODVILLAGER VERIFY " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv));
        Line("Seçili klipler: BenchClip " + FloodVillagerBuilder.BenchClip + " (Model y " + F3(FloodVillagerBuilder.OffsetFor(FloodVillagerBuilder.BenchClip, true)) + "), FloorClip "
            + FloodVillagerBuilder.FloorClip + " (Model y " + F3(FloodVillagerBuilder.OffsetFor(FloodVillagerBuilder.FloorClip, false)) + "); SlotEnabledMask 0b" + Convert.ToString(FloodBoatSpec.SlotEnabledMask, 2).PadLeft(4, '0'));
        Line("Not: brief ölçülen kemikleri 19 sayar, adıyla 17 kemik listeler; burada 17 + Left/Right Shoulder = 19 kemik ölçülür.");
        try
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditV1();
            EditV2();
            EditV3();
            EditV4();
            EditV7a();
            EditV10();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }
        catch (Exception e) { Fail("edit aşaması istisna", e.ToString()); Finish(); return; }

        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
        EditorApplication.EnterPlaymode();
    }

    private static void Finish()
    {
        EditorApplication.update -= Tick;
        Line(allOk ? "FLOODVILLAGER VERIFY OK" : "FLOODVILLAGER VERIFY FAILED");
        Directory.CreateDirectory(OutDir);
        File.WriteAllText(Path.Combine(OutDir, ReportName), report.ToString().Replace("\r\n", "\n"));
        Debug.Log(report.ToString());
        bool ok = allOk;
        if (batch) EditorApplication.delayCall += () => EditorApplication.Exit(ok ? 0 : 1);
    }

    // =====================================================================================
    // Edit aşaması
    // =====================================================================================

    private static void EditV1()
    {
        var sb = new StringBuilder();
        int files = FloodVillagerBuilder.Variants().Count(v => File.Exists(FloodVillagerBuilder.ModelPath(v)));
        Check("V1 12 köylü FBX'i var", files == FloodSliceLayout.VillagerVariantCount, files + "/" + FloodSliceLayout.VillagerVariantCount + " (" + FloodVillagerBuilder.ModelFolder + ")");
        bool ensured = FloodVillagerBuilder.EnsureImported(sb);
        Check("V1 EnsureImported", ensured, ensured ? "true" : sb.ToString().Replace("\n", " | "));
        int applied = 0;
        var notApplied = new List<string>();
        foreach (string v in FloodVillagerBuilder.Variants())
        {
            var imp = AssetImporter.GetAtPath(FloodVillagerBuilder.ModelPath(v)) as ModelImporter;
            if (FloodVillagerImportSettings.IsApplied(imp)) applied++; else notApplied.Add(v);
        }
        Check("V1 her importer IsApplied (işaret " + FloodVillagerImportSettings.AppliedMarker + ", Human, ölçek 1, klipsiz)", applied == 12, applied + "/12" + (notApplied.Count > 0 ? " eksik: " + string.Join(", ", notApplied) : ""));

        infos = FloodVillagerBuilder.Variants().Select(FloodVillagerBuilder.Measure).ToList();
        ranked = FloodVillagerBuilder.RankByBodyWidth(infos);
        var badAvatar = infos.Where(i => !i.avatarOk).Select(i => i.variant).ToList();
        Check("V1 Avatar isValid && isHuman", badAvatar.Count == 0, (12 - badAvatar.Count) + "/12" + (badAvatar.Count > 0 ? " bozuk: " + string.Join(", ", badAvatar) : ""));
        int need = FloodVillagerBuilder.MeasuredBones.Length;
        var badBones = infos.Where(i => i.mappedBones != need).Select(i => i.variant + " " + i.mappedBones).ToList();
        Check("V1 " + need + " kemik eşlenmiş", badBones.Count == 0, badBones.Count == 0 ? "12/12 varyantta " + need + "/" + need : string.Join(", ", badBones));
    }

    private static void EditV2()
    {
        Line("V2 tablo (import edilmiş model, bağ pozu): varyant | SMR | üçgen | taban y | boy | Hips y | gövde x genişliği / z derinliği");
        bool smrOk = true, solOk = true, heightOk = true, hipsOk = true, triOk = true, nameOk = true;
        var smrBad = new List<string>(); var nameBad = new List<string>();
        float minSole = float.MaxValue, maxSole = float.MinValue, minH = float.MaxValue, maxH = float.MinValue, minHips = float.MaxValue, maxHips = float.MinValue;
        int minTri = int.MaxValue, maxTri = int.MinValue, smrTotal = 0;
        foreach (var i in infos)
        {
            string p = "Villager_" + i.variant + "_";
            var required = new[] { p + "Head", p + "Torso", p + "LeftArm", p + "RightArm", p + "Legs" };
            foreach (string r in required) if (!i.smrNames.Contains(r)) { smrOk = false; smrBad.Add(i.variant + ": eksik " + r); }
            foreach (string n in i.smrNames) if (Array.IndexOf(required, n) < 0 && n != p + "Garment") { smrOk = false; smrBad.Add(i.variant + ": fazla " + n); }
            if (i.smrNames.Distinct().Count() != i.smrNames.Count) { smrOk = false; smrBad.Add(i.variant + ": yinelenen SMR adı"); }
            if (!(i.minY >= -0.01f && i.minY <= 0.01f)) solOk = false;
            if (!(i.maxY >= 1.47f && i.maxY <= 1.53f)) heightOk = false;
            if (!(i.hipsY >= 0.43f && i.hipsY <= 0.48f)) hipsOk = false;
            if (i.triangles < 5000 || i.triangles > 8500) triOk = false;
            foreach (string n in i.allNames.Distinct()) if (Forbidden.IsMatch(n)) { nameOk = false; nameBad.Add(i.variant + ": " + n); }
            minSole = Mathf.Min(minSole, i.minY); maxSole = Mathf.Max(maxSole, i.minY); minH = Mathf.Min(minH, i.maxY); maxH = Mathf.Max(maxH, i.maxY);
            minHips = Mathf.Min(minHips, i.hipsY); maxHips = Mathf.Max(maxHips, i.hipsY); minTri = Mathf.Min(minTri, i.triangles); maxTri = Mathf.Max(maxTri, i.triangles);
            smrTotal += i.smrNames.Count;
            Line("  " + i.variant.PadRight(10) + " | " + i.smrNames.Count + " | " + i.triangles + " | " + F4(i.minY) + " | " + F3(i.maxY) + " | " + F3(i.hipsY) + " | " + F3(i.bodyWidthX) + " / " + F3(i.bodyDepthZ));
        }
        Check("V2 SMR'ler: Head, Torso, LeftArm, RightArm, Legs (+ yalnız Garment)", smrOk, smrOk ? "toplam " + smrTotal + " SMR (12 varyant; Garment'lı: "
            + string.Join(", ", infos.Where(i => i.smrNames.Count == 6).Select(i => i.variant)) + ")" : string.Join("; ", smrBad));
        Check("V2 pişirilmiş mesh en alt y ∈ [−0.01, 0.01]", solOk, "aralık [" + F4(minSole) + ", " + F4(maxSole) + "] m");
        Check("V2 boy ∈ [1.47, 1.53]", heightOk, "aralık [" + F3(minH) + ", " + F3(maxH) + "] m");
        Check("V2 Hips bağ y ∈ [0.43, 0.48]", hipsOk, "aralık [" + F3(minHips) + ", " + F3(maxHips) + "] m");
        Check("V2 toplam üçgen ∈ [5000, 8500]", triOk, "aralık [" + minTri + ", " + maxTri + "]");
        Check("V2 yasak ad yok (scarf|basort|başört|yazma|takke|kufi|headwrap|hijab|turban)", nameOk, nameOk ? "0 eşleşme (" + infos.Sum(i => i.allNames.Distinct().Count()) + " ad tarandı)" : string.Join("; ", nameBad));
        Line("V5/V6 varyant sırası (gövde genişliği büyükten küçüğe): " + string.Join(", ", ranked.Select(r => r.variant + " " + F3(r.bodyWidthX))));
    }

    private static void EditV3()
    {
        var ac = AssetDatabase.LoadAssetAtPath<AnimatorController>(FloodVillagerBuilder.ControllerPath);
        if (ac == null) { Fail("V3 denetleyici", "yok: " + FloodVillagerBuilder.ControllerPath); return; }
        bool param = ac.parameters.Length == 1 && ac.parameters[0].name == FloodVillager.ParamPose && ac.parameters[0].type == AnimatorControllerParameterType.Int && ac.parameters[0].defaultInt == 0;
        Check("V3 parametre int Pose (0)", param, string.Join(", ", ac.parameters.Select(p => p.type + " " + p.name + "=" + p.defaultInt)));
        var sm = ac.layers.Length >= 1 ? ac.layers[0].stateMachine : null;
        if (sm == null) { Fail("V3 katman", ac.layers.Length + " katman"); return; }
        AnimationClip[] expected;
        try { expected = FloodVillagerBuilder.ExpectedClips(); }
        catch (Exception e) { Fail("V3 beklenen klipler", e.Message); return; }
        bool statesOk = sm.states.Length == 4, humanOk = true;
        var detail = new List<string>();
        for (int k = 0; k < 4; k++)
        {
            var st = sm.states.Select(s => s.state).FirstOrDefault(s => s.name == FloodVillagerBuilder.StateNames[k]);
            var clip = st != null ? st.motion as AnimationClip : null;
            if (st == null || clip == null || expected[k] == null || clip != expected[k]) statesOk = false;
            if (clip == null || !clip.isHumanMotion) humanOk = false;
            detail.Add(FloodVillagerBuilder.StateNames[k] + "=" + (clip != null ? clip.name : "(yok)"));
        }
        bool defaultOk = sm.defaultState != null && sm.defaultState.name == FloodVillager.StateIdle;
        Check("V3 4 durum ve motion'lar (Idle=Mixamo_Idle, Wave=Villager_WaveLoop, BenchSit=" + FloodVillagerBuilder.BenchClip + ", FloorSit=" + FloodVillagerBuilder.FloorClip + "), varsayılan Idle",
            statesOk && defaultOk && expected[0] != null && expected[0].name == "Mixamo_Idle" && expected[1] != null && expected[1].name == FloodVillagerBuilder.WaveLoopName
            && expected[2].name == FloodVillagerBuilder.BenchClip && expected[3].name == FloodVillagerBuilder.FloorClip,
            sm.states.Length + " durum: " + string.Join(", ", detail) + "; varsayılan " + (sm.defaultState != null ? sm.defaultState.name : "(yok)"));
        bool transOk = sm.anyStateTransitions.Length == 4;
        var td = new List<string>();
        for (int k = 0; k < 4 && transOk; k++)
        {
            var t = sm.anyStateTransitions.FirstOrDefault(x => x.destinationState != null && x.destinationState.name == FloodVillagerBuilder.StateNames[k]);
            bool ok = t != null && t.conditions.Length == 1 && t.conditions[0].mode == AnimatorConditionMode.Equals && t.conditions[0].parameter == FloodVillager.ParamPose
                && Mathf.Approximately(t.conditions[0].threshold, k) && !t.hasExitTime && !t.canTransitionToSelf && Mathf.Abs(t.duration - 0.15f) < 1e-4f && t.hasFixedDuration;
            if (!ok) transOk = false;
            td.Add(FloodVillagerBuilder.StateNames[k] + (ok ? " ok" : " HATALI"));
        }
        Check("V3 4 AnyState geçişi Pose == k (0.15 sn, exit time yok, kendine geçiş yok)", transOk, sm.anyStateTransitions.Length + " geçiş: " + string.Join(", ", td));
        var wave = AssetDatabase.LoadAssetAtPath<AnimationClip>(FloodVillagerBuilder.WaveLoopPath);
        bool waveOk = wave != null && AnimationUtility.GetAnimationClipSettings(wave).loopTime && wave.length > 0.5f;
        Check("V3 Villager_WaveLoop loopTime ve süre > 0.5 sn", waveOk, wave != null ? "loopTime " + AnimationUtility.GetAnimationClipSettings(wave).loopTime + ", süre " + F3(wave.length) + " sn" : "yok");
        if (wave != null)
        {
            float seam = FloodVillagerBuilder.WaveSeam(wave, out float travel);
            Check("V3 (şef eki) el sallama: süre ∈ [1.0, 1.2] sn, döngü dikişinde el farkı ≤ 0.02 m (şaklama yok), el yolu > 0.01 m (örnekleme poz uyguladı)",
                wave.length >= FloodVillagerBuilder.WaveLoopMinSeconds && wave.length <= FloodVillagerBuilder.WaveLoopMaxSeconds && seam <= FloodVillagerBuilder.WaveSeamMax && travel > 0.01f,
                "süre " + F3(wave.length) + " sn, dikiş " + F4(seam) + " m, el yolu " + F3(travel) + " m, loopBlend " + AnimationUtility.GetAnimationClipSettings(wave).loopBlend);
        }
        // Kol katmanı (şef kararı): zemin yuvasında kollar maskeli üst katmanla FloorArmsClip'ten.
        var mask = AssetDatabase.LoadAssetAtPath<AvatarMask>(FloodVillagerBuilder.ArmsMaskPath);
        bool armsOk = ac.layers.Length == 2 && ac.layers[1].name == FloodVillagerBuilder.ArmsLayerName && mask != null && ac.layers[1].avatarMask == mask && FloodVillagerBuilder.ArmsMaskOk(mask)
            && Mathf.Approximately(ac.layers[1].defaultWeight, 1f) && ac.layers[1].blendingMode == AnimatorLayerBlendingMode.Override && ac.layers[1].stateMachine != null;
        string armsDetail = ac.layers.Length + " katman";
        if (armsOk)
        {
            var asm = ac.layers[1].stateMachine;
            var sit = asm.states.Select(s => s.state).FirstOrDefault(s => s.name == FloodVillagerBuilder.ArmsStateSit);
            var none = asm.states.Select(s => s.state).FirstOrDefault(s => s.name == FloodVillagerBuilder.ArmsStateNone);
            var toSit = asm.anyStateTransitions.FirstOrDefault(x => x.destinationState == sit);
            var toNone = asm.anyStateTransitions.FirstOrDefault(x => x.destinationState == none);
            armsOk = asm.states.Length == 2 && sit != null && none != null && asm.defaultState == none && none.motion == null && sit.motion is AnimationClip sc && sc.name == FloodVillagerBuilder.FloorArmsClip && sc.isHumanMotion
                && asm.anyStateTransitions.Length == 2 && toSit != null && toNone != null
                && toSit.conditions.Length == 1 && toSit.conditions[0].mode == AnimatorConditionMode.Equals && Mathf.Approximately(toSit.conditions[0].threshold, FloodVillager.AnimFloorSit)
                && toNone.conditions.Length == 1 && toNone.conditions[0].mode == AnimatorConditionMode.NotEqual && Mathf.Approximately(toNone.conditions[0].threshold, FloodVillager.AnimFloorSit)
                && !toSit.hasExitTime && !toNone.hasExitTime && !toSit.canTransitionToSelf && !toNone.canTransitionToSelf;
            armsDetail += "; " + FloodVillagerBuilder.ArmsLayerName + ": " + FloodVillagerBuilder.ArmsStateNone + " (boş, varsayılan), " + FloodVillagerBuilder.ArmsStateSit + "=" + (sit != null && sit.motion != null ? sit.motion.name : "(yok)") + ", maske " + mask.name + " (yalnız kollar ve parmaklar)";
        }
        Check("V3 (şef eki) kol katmanı: maskeli Override katman, Pose == 3'te " + FloodVillagerBuilder.FloorArmsClip + " kolları, öbür pozlarda boş durum", armsOk, armsDetail);
        Check("V3 bütün motion'lar isHumanMotion", humanOk, humanOk ? "4/4" : string.Join(", ", detail));
    }

    private static void EditV4()
    {
        var ac = AssetDatabase.LoadAssetAtPath<AnimatorController>(FloodVillagerBuilder.ControllerPath);
        float benchY = FloodVillagerBuilder.OffsetFor(FloodVillagerBuilder.BenchClip, true), floorY = FloodVillagerBuilder.OffsetFor(FloodVillagerBuilder.FloorClip, false);
        int found = 0, fieldsOk = 0, animOk = 0, ragOk = 0, cleanOk = 0;
        var bad = new List<string>();
        foreach (string variant in FloodVillagerBuilder.Variants())
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FloodVillagerBuilder.PrefabPath(variant));
            if (prefab == null) { bad.Add(variant + ": prefab yok"); continue; }
            found++;
            var v = prefab.GetComponent<FloodVillager>();
            if (v == null) { bad.Add(variant + ": FloodVillager yok"); continue; }
            bool f = v.variant == variant && v.model != null && v.model.name == "Model" && v.model.parent == prefab.transform && v.animator != null && v.animator.transform == v.model
                && Mathf.Abs(v.mass - 70f) < 1e-4f && v.boardOrder == FloodVillagerBuilder.BoardOrderOf(variant)
                && Mathf.Abs(v.benchOffsetY - benchY) <= 1e-4f && Mathf.Abs(v.floorOffsetY - floorY) <= 1e-4f && !string.IsNullOrEmpty(v.buildStamp)
                && v.groupKey == -1 && !v.decor;
            if (f) fieldsOk++; else bad.Add(variant + ": alanlar (variant " + v.variant + ", mass " + F1(v.mass) + ", boardOrder " + v.boardOrder + ", bench " + F4(v.benchOffsetY) + ", floor " + F4(v.floorOffsetY) + ")");
            bool a = v.animator != null && v.animator.runtimeAnimatorController == ac && ac != null && !v.animator.applyRootMotion
                && v.animator.cullingMode == AnimatorCullingMode.AlwaysAnimate && v.animator.updateMode == AnimatorUpdateMode.Normal && v.animator.avatar != null && v.animator.avatar.isHuman;
            if (a) animOk++; else bad.Add(variant + ": Animator ayarı");
            bool r = v.ragdollBodies != null && v.ragdollBodies.Length == 11 && v.ragdollBodies.All(b => b != null && b.isKinematic && !b.useGravity)
                && v.ragdollColliders != null && v.ragdollColliders.Length == 11 && v.ragdollColliders.All(c => c != null && !c.enabled);
            if (r) ragOk++; else bad.Add(variant + ": ragdoll (" + (v.ragdollBodies != null ? v.ragdollBodies.Length : 0) + " gövde, " + (v.ragdollColliders != null ? v.ragdollColliders.Length : 0) + " collider)");
            int enabledColliders = prefab.GetComponentsInChildren<Collider>(true).Count(c => c.enabled);
            int foreign = prefab.GetComponentsInChildren<Component>(true).Count(c => c != null && (c.GetType().Name == "Patient" || c.GetType().Name == "NpcBody" || c.GetType().Name == "NavMeshAgent" || c.GetType().Name == "AudioSource"));
            var rootComponents = prefab.GetComponents<Component>();
            bool c0 = enabledColliders == 0 && foreign == 0 && prefab.GetComponent<Rigidbody>() == null && prefab.GetComponent<Collider>() == null
                && rootComponents.Length == 2 && prefab.transform.localScale == Vector3.one && prefab.name == "Villager_" + variant
                && prefab.GetComponentsInChildren<Rigidbody>(true).Length == 11 && prefab.GetComponentsInChildren<CharacterJoint>(true).Length == 10;
            if (c0) cleanOk++; else bad.Add(variant + ": etkin collider " + enabledColliders + ", yabancı bileşen " + foreign + ", kök bileşen " + rootComponents.Length);
        }
        string tail = bad.Count > 0 ? " — " + string.Join("; ", bad) : "";
        Check("V4 12 prefab", found == 12, found + "/12" + tail);
        Check("V4 FloodVillager alanları (variant, model, animator, mass 70, boardOrder, ofsetler ±1e-4, buildStamp)", fieldsOk == 12, fieldsOk + "/12; benchOffsetY " + F4(benchY) + ", floorOffsetY " + F4(floorY));
        Check("V4 Animator: AC_FloodVillager, applyRootMotion false, AlwaysAnimate", animOk == 12, animOk + "/12");
        Check("V4 ragdoll: 11 gövde kinematik ve yerçekimsiz, 11 collider kapalı", ragOk == 12, ragOk + "/12");
        Check("V4 etkin collider 0; Patient/NpcBody/NavMeshAgent/AudioSource 0; kökte Rigidbody/Collider 0; kök ölçek 1", cleanOk == 12, cleanOk + "/12");
    }

    private static void EditV7a()
    {
        var reference = infos.FirstOrDefault(i => i.variant == "Ciftci");
        if (reference == null || reference.bones.Length == 0) { Fail("V7a iskelet eşdeğerliği", "referans (Ciftci) ölçülemedi"); return; }
        float worst = 0f; string who = "";
        foreach (var i in infos)
            for (int b = 0; b < reference.bones.Length && b < i.bones.Length; b++)
            {
                float d = Vector3.Distance(i.bones[b], reference.bones[b]);
                if (float.IsNaN(d)) d = float.MaxValue;
                if (d > worst) { worst = d; who = i.variant + " " + FloodVillagerBuilder.MeasuredBones[b]; }
            }
        Check("V7a 12 varyantın " + reference.bones.Length + " kemiği bağ pozunda Ciftci'ye ≤ 0.005 m", worst <= 0.005f, "en büyük sapma " + F4(worst) + " m" + (who != "" ? " (" + who + ")" : ""));
    }

    private static void EditV10()
    {
        var owned = new List<string> { FloodVillagerBuilder.ControllerPath, FloodVillagerBuilder.WaveLoopPath, FloodVillagerBuilder.ArmsMaskPath };
        owned.AddRange(FloodVillagerBuilder.Variants().Select(FloodVillagerBuilder.PrefabPath));
        var before = new Dictionary<string, string>();
        foreach (string p in owned) before[p] = File.Exists(p) ? FloodVillagerBuilder.Md5(p) : "(yok)";
        bool built = FloodVillagerBuilder.BuildAll(false);
        var changed = owned.Where(p => (File.Exists(p) ? FloodVillagerBuilder.Md5(p) : "(yok)") != before[p] || before[p] == "(yok)").ToList();
        Check("V10 ikinci BuildAll(false): sahip asset içerikleri değişmedi (md5)", built && changed.Count == 0, "BuildAll " + built + ", " + (owned.Count - changed.Count) + "/" + owned.Count + " aynı"
            + (changed.Count > 0 ? "; değişen/eksik: " + string.Join(", ", changed) : ""));
        string[] lines = GitStatus(out string error);
        if (lines == null) { Fail("V10 git status", error); return; }
        var touched = lines.Where(l =>
        {
            string path = StatusPath(l);
            bool characterMeta = path.EndsWith(".meta", StringComparison.Ordinal) && (path.StartsWith("Assets/Models/Characters/Patient", StringComparison.Ordinal)
                || path.StartsWith("Assets/Models/Characters/RescueCrew", StringComparison.Ordinal) || path.StartsWith("Assets/Models/Characters/Thief", StringComparison.Ordinal));
            bool anim = path.StartsWith("Assets/Animations/", StringComparison.Ordinal) && !path.StartsWith("Assets/Animations/Flood", StringComparison.Ordinal);
            return characterMeta || anim;
        }).ToList();
        Check("V10 Patient/RescueCrew/Thief .meta'ları ve Assets/Animations/** (Flood hariç) değişmedi", touched.Count == 0, touched.Count + " satır" + (touched.Count > 0 ? ": " + string.Join(" | ", touched) : ""));
    }

    // =====================================================================================
    // Play aşaması: adım makinesi
    // =====================================================================================

    private static void Tick()
    {
        if (stage < 6 && EditorApplication.timeSinceStartup - startedAt > 1500.0)
        {
            Fail("zaman aşımı", "aşama " + stage + ", 1500 sn");
            stage = 6;
            Cleanup();
            if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
            return;
        }
        try
        {
            switch (stage)
            {
                case 0:
                    if (!EditorApplication.isPlaying) return;
                    if (++frames < 3) return;
                    SetupPlay();
                    BeginFixed();
                    stage = 1;
                    return;
                case 1:
                    if (!AllDone(fixedTrials)) return;
                    if (EndFixed()) stage = 2; else { BeginFinal(); stage = 3; }
                    return;
                case 2:
                    if (!AllDone(scanTrials)) return;
                    EndScan();
                    BeginFinal();
                    stage = 3;
                    return;
                case 3:
                    if (!v6.done || !v8Done) return;
                    EndFinal();
                    BeginShots();
                    stageT0 = Time.time;
                    stage = 4;
                    return;
                case 4:
                    if (Time.time - stageT0 < 2.0f) return;
                    TakeShots();
                    stage = 5;
                    return;
                case 5:
                    Cleanup();
                    stage = 6;
                    EditorApplication.ExitPlaymode();
                    return;
            }
        }
        catch (Exception e)
        {
            Fail("Play aşaması istisna (aşama " + stage + ")", e.ToString());
            Cleanup();
            stage = 6;
            if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
            return;
        }
        if (EditorApplication.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode) return;
        try { CheckV9(); CheckV11(); }
        catch (Exception e) { Fail("son denetimler istisna", e.ToString()); }
        Finish();
    }

    private static bool AllDone(IEnumerable<Trial> list) { return list.All(t => t == null || t.done); }

    private static void SetupPlay()
    {
        graphics = SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null;
        Time.captureFramerate = 60;   // belirlenimci kare adımı (1/60 sn); çıkışta 0'a döner. ProjectSettings'e yazılmaz.
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.62f, 0.62f, 0.64f);
        var lightGo = Track(new GameObject("FloodVillagerVerify_Isik"));
        var light = lightGo.AddComponent<Light>();
        light.type = LightType.Directional;
        light.intensity = 1.1f;
        light.shadows = LightShadows.Soft;
        lightGo.transform.rotation = Quaternion.Euler(32f, 200f, 0f);   // önden (+Z'den) ve hafif yandan
        var camGo = Track(new GameObject("FloodVillagerVerify_AnaKamera"));
        camGo.tag = "MainCamera";
        var cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.58f, 0.66f, 0.74f);
        camGo.transform.position = new Vector3(4f, 2f, -4f);
        camGo.transform.LookAt(new Vector3(0f, 0.6f, 0.6f));
        scratch = new Mesh();
        var runnerGo = Track(new GameObject("FloodVillagerVerify_Surucu"));
        runner = runnerGo.AddComponent<FloodVillagerVerifyRunner>();
        if (runner == null) throw new Exception("yardımcı bileşen eklenemedi (FloodVillagerVerifyRunner)");
        runner.onUpdate = OnUpdate;
        runner.onLate = OnLate;
        Line("Play: boş sahne, yönlü ışık + ana kamera, Time.captureFramerate 60 (dt " + F4(1f / 60f) + " sn), grafik aygıtı " + SystemInfo.graphicsDeviceType
            + "; konak FloodBoatFactory.Create + kinematik, ileri 6 m/s, yaw 20 °/s, roll 8°·sin(2π·1.3t), pitch 5°·sin(2π·0.9t), heave 0.15·sin(2π·0.7t)");
    }

    private static GameObject Track(GameObject go) { spawned.Add(go); return go; }

    private static void Cleanup()
    {
        Time.captureFramerate = 0;
        foreach (var s in shots)
        {
            if (s.cam != null) s.cam.targetTexture = null;
            if (s.rt != null) UnityEngine.Object.Destroy(s.rt);
        }
        shots.Clear();
        foreach (var go in spawned) if (go != null) UnityEngine.Object.Destroy(go);
        spawned.Clear();
        trials.Clear();
        v7People.Clear();
        if (scratch != null) UnityEngine.Object.Destroy(scratch);
        scratch = null;
        runner = null;
    }

    // ------------------------------------------------------------------ konak ve kişi kurulumu

    private static Trial NewTrial(string label, Vector3 origin, bool moving, float duration, bool garment)
    {
        var t = new Trial { label = label, origin = origin, pos = origin, moving = moving, duration = duration, garment = garment, t0 = Time.time };
        t.host = FloodBoatFactory.Create(null, origin, 0f, new FlatFloodWater(0f, Vector2.zero, 0f));
        Track(t.host.gameObject);
        t.host.UseFixedUpdate = false;
        var rb = t.host.Body;
        rb.interpolation = RigidbodyInterpolation.None;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        rb.isKinematic = true;
        t.host.transform.SetPositionAndRotation(origin, Quaternion.identity);
        trials.Add(t);
        return t;
    }

    /// Köylüyü yuvaya bağlar (N2 çekirdeğinin yaptığının aynısı): SetParent(slot, false), yerel sıfır, SetRescuePose(Seated, s).
    /// clip, seçili sabitten farklıysa AnimatorOverrideController ile değiştirilir ve Model ofseti OffsetFor(clip, bench) olur.
    private static Person Seat(Trial t, string variant, int slot, string clip)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FloodVillagerBuilder.PrefabPath(variant));
        if (prefab == null) throw new Exception("prefab yok: " + FloodVillagerBuilder.PrefabPath(variant));
        var slotT = t.host.PassengerSlot(slot);
        var go = UnityEngine.Object.Instantiate(prefab);
        go.name = prefab.name + "@" + slot;
        var v = go.GetComponent<FloodVillager>();
        bool bench = FloodBoatSpec.SlotOnBench[slot];
        string constant = bench ? FloodVillagerBuilder.BenchClip : FloodVillagerBuilder.FloorClip;
        if (clip != constant)
        {
            var over = new AnimatorOverrideController(v.animator.runtimeAnimatorController);
            var pairs = new List<KeyValuePair<AnimationClip, AnimationClip>> { new KeyValuePair<AnimationClip, AnimationClip>(FloodVillagerBuilder.LoadSitClip(constant), FloodVillagerBuilder.LoadSitClip(clip)) };
            over.ApplyOverrides(pairs);
            v.animator.runtimeAnimatorController = over;
            if (bench) v.benchOffsetY = FloodVillagerBuilder.OffsetFor(clip, true); else v.floorOffsetY = FloodVillagerBuilder.OffsetFor(clip, false);
        }
        go.transform.SetParent(slotT, false);
        go.transform.localPosition = Vector3.zero;
        go.transform.localRotation = Quaternion.identity;
        v.groupKey = 0;
        v.SetRescuePose(RescuePose.Seated, slot);
        var p = new Person
        {
            variant = variant, slot = slot, bench = bench, clip = clip, state = bench ? FloodVillager.StateBenchSit : FloodVillager.StateFloorSit, v = v, animator = v.animator, slotT = slotT,
            bones = FloodVillagerBuilder.MeasuredBones.Select(b => v.animator.GetBoneTransform(b)).ToArray(),
            garment = go.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(s => s.name.EndsWith("_Torso", StringComparison.Ordinal) || s.name.EndsWith("_Garment", StringComparison.Ordinal)).ToArray(),
            head = go.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(s => s.name.EndsWith("_Head", StringComparison.Ordinal)).ToArray(),
        };
        if (p.bones.Any(b => b == null)) throw new Exception(variant + ": ölçülen kemiklerden biri eşlenmemiş");
        t.people.Add(p);
        return p;
    }

    // ------------------------------------------------------------------ kare başına: sürüş ve ölçüm

    private static void OnUpdate()
    {
        float dt = Time.deltaTime;
        foreach (var t in trials)
        {
            if (t.host == null || !t.moving || t.done) continue;
            float e = Time.time - t.t0;
            float yaw = 20f * e;
            t.pos += Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * (6f * dt);
            float roll = 8f * Mathf.Sin(2f * Mathf.PI * 1.3f * e), pitch = 5f * Mathf.Sin(2f * Mathf.PI * 0.9f * e), heave = 0.15f * Mathf.Sin(2f * Mathf.PI * 0.7f * e);
            t.host.transform.SetPositionAndRotation(new Vector3(t.pos.x, t.origin.y + heave, t.pos.z), Quaternion.Euler(pitch, yaw, roll));
        }
    }

    private static void OnLate()
    {
        foreach (var t in trials) if (!t.done && t.host != null) Sample(t);
        SampleV7();
        SampleV8();
    }

    private static void Sample(Trial t)
    {
        float e = Time.time - t.t0;
        if (e >= t.duration) { t.done = true; return; }
        t.frame++;
        if (e < WarmupSeconds) return;
        t.counted++;
        Transform root = t.host.transform;
        foreach (var p in t.people)
        {
            for (int b = 0; b < p.bones.Length; b++)
            {
                Vector3 l = root.InverseTransformPoint(p.bones[b].position);
                p.local[b] = l;
                if (float.IsNaN(l.x) || float.IsNaN(l.y) || float.IsNaN(l.z) || float.IsInfinity(l.x) || float.IsInfinity(l.y) || float.IsInfinity(l.z)) { t.nan = true; continue; }
                float over = Mathf.Abs(l.x) - FloodBoatSpec.InteriorHalfWidthAt(l.z);
                if (over > t.xOver) { t.xOver = over; t.xWorst = p.variant + "@" + p.slot + " " + FloodVillagerBuilder.MeasuredBones[b]; }
                if (!IsArmBone(b) && over > t.xOverBody) t.xOverBody = over;
                if (l.z < t.zMin) t.zMin = l.z;
                if (l.z > t.zMax) t.zMax = l.z;
                float yo = l.y - FloodBoatSpec.DeckYAt(l.z);
                if (yo < t.yOverDeck) { t.yOverDeck = yo; t.yWorst = p.variant + "@" + p.slot + " " + FloodVillagerBuilder.MeasuredBones[b]; }
            }
            // a: animasyon uygulandı mı (yuva-yerel kalça yüksekliği, Animator durumu)
            Vector3 hipsSlot = p.slotT.InverseTransformPoint(p.bones[HipsIndex].position);
            if (hipsSlot.y < HipsLowY) p.hipsLow++;
            bool armsState = p.animator.layerCount < 2 || p.animator.GetCurrentAnimatorStateInfo(1).IsName(p.bench ? FloodVillagerBuilder.ArmsStateNone : FloodVillagerBuilder.ArmsStateSit);
            if (armsState) p.armsOk++;
            if (p.animator.GetCurrentAnimatorStateInfo(0).IsName(p.state) && armsState) p.stateOk++;
            // öz girişim (bilgi): önkol segmentleri (7→9, 8→10) ↔ kendi bacak segmentleri ve gövde kapsülü
            for (int arm = 3; arm <= 4; arm++)
            {
                for (int leg = 5; leg <= 8; leg++)
                {
                    float sd = SegmentDistance(p.local[SegA[arm]], p.local[SegB[arm]], p.local[SegA[leg]], p.local[SegB[leg]]) - SegR[arm] - SegR[leg];
                    if (sd < p.selfLeg) p.selfLeg = sd;
                }
                float td = SegmentDistance(p.local[SegA[arm]], p.local[SegB[arm]], p.local[SegA[0]], p.local[SegB[0]]) - SegR[arm] - SegR[0];
                if (td < p.selfTorso) p.selfTorso = td;
            }
            foreach (int hand in new[] { 9, 10 }) foreach (int knee in new[] { 13, 14 }) p.handKnee = Mathf.Min(p.handKnee, Vector3.Distance(p.local[hand], p.local[knee]));
            // b: taşıyıcı yüzey
            Vector3 hl = p.local[HipsIndex];
            float surface = FloodVillagerBuilder.IsSitClip(p.clip) && p.bench ? FloodBoatSpec.SeatTopY : FloodBoatSpec.DeckYAt(hl.z);
            float os = hl.y - surface;
            if (os < p.overSurfaceMin) p.overSurfaceMin = os;
            if (os > p.overSurfaceMax) p.overSurfaceMax = os;
            // e: kayma örnekleri (yuva yerel)
            p.hips.Add(hipsSlot);
            p.footL.Add(p.slotT.InverseTransformPoint(p.bones[LeftFootIndex].position));
            p.footR.Add(p.slotT.InverseTransformPoint(p.bones[RightFootIndex].position));
        }
        // d: girişim (farklı kişiler)
        for (int i = 0; i < t.people.Count; i++)
            for (int j = i + 1; j < t.people.Count; j++)
            {
                Person a = t.people[i], b = t.people[j];
                for (int x = 0; x < a.local.Length; x++)
                    for (int y = 0; y < b.local.Length; y++)
                    {
                        float d = Vector3.Distance(a.local[x], b.local[y]);
                        if (!IsArmBone(x) && !IsArmBone(y) && d < t.minPivotBody) t.minPivotBody = d;
                        if (d < t.minPivot) { t.minPivot = d; t.pivotWorst = a.variant + "@" + a.slot + " " + FloodVillagerBuilder.MeasuredBones[x] + " ↔ " + b.variant + "@" + b.slot + " " + FloodVillagerBuilder.MeasuredBones[y]; }
                    }
                for (int x = 0; x < SegA.Length; x++)
                    for (int y = 0; y < SegA.Length; y++)
                    {
                        float d = SegmentDistance(a.local[SegA[x]], a.local[SegB[x]], b.local[SegA[y]], b.local[SegB[y]]) - SegR[x] - SegR[y];
                        if (!IsArmSegment(x) && !IsArmSegment(y) && d < t.minCapsuleBody) t.minCapsuleBody = d;
                        if (d < t.minCapsule)
                        {
                            t.minCapsule = d;
                            t.capsuleWorst = a.variant + "@" + a.slot + " " + FloodVillagerBuilder.MeasuredBones[SegA[x]] + "→" + FloodVillagerBuilder.MeasuredBones[SegB[x]]
                                + " ↔ " + b.variant + "@" + b.slot + " " + FloodVillagerBuilder.MeasuredBones[SegA[y]] + "→" + FloodVillagerBuilder.MeasuredBones[SegB[y]];
                        }
                    }
            }
        if (t.garment && t.counted % 10 == 0) SampleGarment(t);
    }

    private static void SampleGarment(Trial t)
    {
        Transform root = t.host.transform;
        t.bakeFrames++;
        bool outside = false;
        foreach (var p in t.people)
        {
            p.gx0 = float.MaxValue; p.gx1 = float.MinValue;
            foreach (var smr in p.garment)
            {
                scratchVerts.Clear();
                FloodVillagerBuilder.BakedVertices(smr, root, scratch, scratchVerts);
                foreach (var v in scratchVerts)
                {
                    if (v.x < p.gx0) p.gx0 = v.x;
                    if (v.x > p.gx1) p.gx1 = v.x;
                    float o = Mathf.Abs(v.x) - FloodBoatSpec.InteriorHalfWidthAt(v.z);
                    if (o > t.maxOutside) t.maxOutside = o;
                    if (o > GarmentSideMargin) outside = true;
                }
            }
        }
        if (outside) t.outsideFrames++;
        foreach (var p in t.people)
        {
            p.hx0 = float.MaxValue; p.hx1 = float.MinValue;
            foreach (var smr in p.head)
            {
                scratchVerts.Clear();
                FloodVillagerBuilder.BakedVertices(smr, root, scratch, scratchVerts);
                foreach (var v in scratchVerts) { if (v.x < p.hx0) p.hx0 = v.x; if (v.x > p.hx1) p.hx1 = v.x; }
            }
        }
        var floor = t.people.Where(p => !p.bench).ToList();
        if (floor.Count == 2)
        {
            float ho = Mathf.Min(floor[0].hx1, floor[1].hx1) - Mathf.Max(floor[0].hx0, floor[1].hx0);
            if (ho > t.maxHeadFloor) t.maxHeadFloor = ho;
            if (ho > GarmentOverlapX) t.headFloorFrames++;
        }
        var bench = t.people.Where(p => p.bench).ToList();
        if (bench.Count == 2)
        {
            float ho = Mathf.Min(bench[0].hx1, bench[1].hx1) - Mathf.Max(bench[0].hx0, bench[1].hx0);
            if (ho > t.maxHeadBench) t.maxHeadBench = ho;
            if (ho > GarmentOverlapX) t.headBenchFrames++;
        }
        if (bench.Count == 2)
        {
            float overlap = Mathf.Min(bench[0].gx1, bench[1].gx1) - Mathf.Max(bench[0].gx0, bench[1].gx0);
            if (overlap > t.maxOverlap) t.maxOverlap = overlap;
            if (overlap > GarmentOverlapX) t.overlapFrames++;
        }
    }

    /// İki doğru parçası arasındaki en kısa uzaklık.
    private static float SegmentDistance(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
    {
        Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
        float s, u;
        if (a <= 1e-9f && e <= 1e-9f) return r.magnitude;
        if (a <= 1e-9f) { s = 0f; u = Mathf.Clamp01(f / e); }
        else
        {
            float c = Vector3.Dot(d1, r);
            if (e <= 1e-9f) { u = 0f; s = Mathf.Clamp01(-c / a); }
            else
            {
                float b = Vector3.Dot(d1, d2), denom = a * e - b * b;
                s = denom > 1e-9f ? Mathf.Clamp01((b * f - c * e) / denom) : 0f;
                u = (b * s + f) / e;
                if (u < 0f) { u = 0f; s = Mathf.Clamp01(-c / a); }
                else if (u > 1f) { u = 1f; s = Mathf.Clamp01((b - c) / a); }
            }
        }
        return Vector3.Distance(p1 + d1 * s, p2 + d2 * u);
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

    /// V5 a-e ölçütleri; rapora tek satır.
    private static bool Evaluate(Trial t, string prefix)
    {
        if (t.counted == 0 || t.people.Count == 0)
        {
            t.pass = false;
            Check(prefix + " " + t.label, false, "örnek yok (kare " + t.frame + ", sayılan " + t.counted + "): yardımcı bileşen çalışmadı");
            return false;
        }
        t.lowRatio = t.people.Min(p => p.hipsLow / (float)t.counted);
        t.stateRatio = t.people.Min(p => p.stateOk / (float)t.counted);
        t.overMin = t.people.Min(p => p.overSurfaceMin);
        t.overMax = t.people.Max(p => p.overSurfaceMax);
        t.hipsDrift = t.people.Max(p => MaxDeviation(p.hips));
        t.footDrift = t.people.Max(p => Mathf.Max(MaxDeviation(p.footL), MaxDeviation(p.footR)));
        t.passA = t.lowRatio >= FrameRatioMin && t.stateRatio >= FrameRatioMin;
        t.passB = t.overMin >= HipsOverSurfaceMin && t.overMax <= HipsOverSurfaceMax;
        t.passC = t.xOver <= SideMargin && t.zMin >= FloodBoatSpec.InteriorZMin && t.zMax <= FloodBoatSpec.InteriorZMax && t.yOverDeck >= -DeckMargin;
        t.passD = t.people.Count < 2 || (t.minPivot >= PivotMin && t.minCapsule >= CapsuleMin);
        t.passE = !t.nan && t.hipsDrift <= HipsDriftMax && t.footDrift <= FootDriftMax;
        t.pass = t.passA && t.passB && t.passC && t.passD && t.passE;
        string who = string.Join(", ", t.people.Select(p => p.variant + "@" + p.slot + "(" + p.clip + ")"));
        string detail = who + "; " + t.counted + " kare"
            + " | a kalça<0.70 " + Pct(t.lowRatio) + ", durum " + Pct(t.stateRatio) + (t.passA ? "" : " FAIL animasyon uygulanmadı")
            + " | b Hips−S [" + F3(t.overMin) + ", " + F3(t.overMax) + "] ∈ [0, 0.35]" + (t.passB ? "" : " FAIL")
            + " | c |x|−yarıGenişlik en çok " + F3(t.xOver) + " ≤ 0.05 (" + t.xWorst + "), z [" + F3(t.zMin) + ", " + F3(t.zMax) + "], y−zemin en az " + F3(t.yOverDeck) + " ≥ −0.01 (" + t.yWorst + ")" + (t.passC ? "" : " FAIL")
            + (t.people.Count >= 2 ? " | d kemik aralığı en az " + F3(t.minPivot) + " ≥ 0.10 (" + t.pivotWorst + "), kapsül açıklığı en az " + F3(t.minCapsule) + " ≥ −0.02 (" + t.capsuleWorst + ")" + (t.passD ? "" : " FAIL") : "")
            + " | e kök kayması kalça " + F4(t.hipsDrift) + " ≤ 0.05, ayak " + F4(t.footDrift) + " ≤ 0.06, NaN " + (t.nan ? "VAR" : "yok") + (t.passE ? "" : " FAIL");
        detail += " | öz girişim (bilgi): " + string.Join("; ", t.people.Select(p => p.variant + "@" + p.slot + " önkol↔bacak kapsül " + F3(p.selfLeg) + ", önkol↔gövde kapsül " + F3(p.selfTorso) + ", el↔diz pivot " + F3(p.handKnee)));
        if (!t.pass && t.people.Count >= 2)
            detail += " | bilgi (ölçüt değil), kol kemikleri hariç: |x|−yarıGenişlik en çok " + F3(t.xOverBody) + ", kemik aralığı en az " + F3(t.minPivotBody) + ", kapsül açıklığı en az " + F3(t.minCapsuleBody);
        Check(prefix + " " + t.label, t.pass, detail);
        return t.pass;
    }

    private static void DestroyTrial(Trial t)
    {
        if (t == null) return;
        if (t.host != null) UnityEngine.Object.Destroy(t.host.gameObject);
        t.host = null;
        t.done = true;
        trials.Remove(t);
    }

    // ------------------------------------------------------------------ V5

    private static string PoseLabel(bool bench, string clip) { return bench ? clip : clip + " + kollar " + FloodVillagerBuilder.FloorArmsClip + " (maskeli katman)"; }
    private static string TypeName(bool bench) { return bench ? "oturak (yuva 0,1)" : "zemin (yuva 2,3)"; }
    private static bool TypeEnabled(bool bench) { return bench ? FloodBoatSpec.SlotEnabled(0) || FloodBoatSpec.SlotEnabled(1) : FloodBoatSpec.SlotEnabled(2) || FloodBoatSpec.SlotEnabled(3); }

    private static Trial BeginPair(bool bench, string clip, Vector3 origin)
    {
        var t = NewTrial("V5 " + TypeName(bench) + " × " + PoseLabel(bench, clip), origin, true, V5Seconds, false);
        int s0 = bench ? 0 : 2;
        Seat(t, ranked[0].variant, s0, clip);
        Seat(t, ranked[1].variant, s0 + 1, clip);
        return t;
    }

    private static void BeginFixed()
    {
        if (ranked == null || ranked.Count < 4) throw new Exception("varyant sıralaması yok (" + (ranked != null ? ranked.Count : 0) + ")");
        // Sözleşmede kapatılmış yuva türü (SlotEnabledMask'te iki biti de 0) ölçülmez: o yuvalara kimse oturtulmaz.
        fixedTrials = new[]
        {
            TypeEnabled(true) ? BeginPair(true, FloodVillagerBuilder.BenchClip, new Vector3(0f, 0f, 0f)) : null,
            TypeEnabled(false) ? BeginPair(false, FloodVillagerBuilder.FloorClip, new Vector3(200f, 0f, 0f)) : null,
        };
    }

    /// true: tarama gerekiyor.
    private static bool EndFixed()
    {
        Line("V5 oturma ölçümü (20 sn hareketli konak, ilk 1.0 sn sayılmaz); yuva türü × klip → en kötü değerler");
        bool scan = false;
        int k = 0;
        for (int i = 0; i < 2; i++)
        {
            bool bench = i == 0;
            if (fixedTrials[i] == null)
            {
                Line("  V5 " + TypeName(bench) + ": yuva türü sözleşmede kapalı (SlotEnabledMask 0b" + Convert.ToString(FloodBoatSpec.SlotEnabledMask, 2).PadLeft(4, '0') + "), ölçülmedi; kapasite " + FloodBoatSpec.EnabledSlotCount);
                continue;
            }
            bool pass = Evaluate(fixedTrials[i], "sabit seçim:");
            string[] pref = bench ? FloodVillagerBuilder.BenchPreference : FloodVillagerBuilder.FloorPreference;
            string constant = bench ? FloodVillagerBuilder.BenchClip : FloodVillagerBuilder.FloorClip;
            foreach (string c in pref)
            {
                if (c == constant) continue;
                if (pass) Line("  V5 " + TypeName(bench) + " × " + c + ": taranmadı (sabit seçim geçti)");
                else { scanTrials.Add(BeginPair(bench, c, new Vector3(400f + 200f * k++, 0f, 0f))); scan = true; }
            }
            DestroyTrial(fixedTrials[i]);
        }
        return scan;
    }

    private static void EndScan()
    {
        int mask = FloodBoatSpec.SlotEnabledMask;
        bool anyClosed = false;
        foreach (bool bench in new[] { true, false })
        {
            var mine = scanTrials.Where(t => t.people.Count > 0 && t.people[0].bench == bench).ToList();
            if (mine.Count == 0) continue;
            string first = null;
            foreach (var t in mine)
            {
                // Tarama satırları bilgi amaçlıdır; kararı aşağıdaki SEÇİM/SÖZLEŞME satırı verir.
                bool saved = allOk;
                bool pass = Evaluate(t, "tarama:");
                allOk = saved;
                if (pass && first == null) first = t.people[0].clip;
            }
            if (first != null) Fail("V5 " + TypeName(bench), "SEÇİM ÖNERİSİ: " + (bench ? "BenchClip" : "FloorClip") + " = " + first);
            else
            {
                mask &= bench ? ~0b0011 : ~0b1100;
                anyClosed = true;
                Line("  V5 " + TypeName(bench) + ": hiçbir aday klip iki kişide tutmadı");
            }
        }
        if (anyClosed) Fail("V5 kapasite", "SÖZLEŞME ÖNERİSİ: FloodBoatSpec.SlotEnabledMask = 0b" + Convert.ToString(mask & 0b1111, 2).PadLeft(4, '0'));
        foreach (var t in scanTrials.ToList()) DestroyTrial(t);
    }

    // ------------------------------------------------------------------ V6 + V7b + V8

    private static void BeginFinal()
    {
        // V6
        v6 = NewTrial("V6 son ölçüm (60 sn, 4 yuva)", new Vector3(0f, 0f, 0f), true, V6Seconds, true);
        int r = 0;
        for (int s = 0; s < FloodBoatSpec.PassengerSlots; s++)
        {
            if (!FloodBoatSpec.SlotEnabled(s)) continue;
            Seat(v6, ranked[r++].variant, s, FloodBoatSpec.SlotOnBench[s] ? FloodVillagerBuilder.BenchClip : FloodVillagerBuilder.FloorClip);
        }
        v6.label = "V6 son ölçüm (60 sn, " + v6.people.Count + " kişi, SlotEnabledMask 0b" + Convert.ToString(FloodBoatSpec.SlotEnabledMask, 2).PadLeft(4, '0') + ", tüm çiftler)";

        // V7b: her varyant tek başına durgun konakta yuva 0
        v7People.Clear();
        var variants = FloodVillagerBuilder.Variants();
        for (int i = 0; i < variants.Length; i++)
        {
            var t = NewTrial("V7b " + variants[i], new Vector3(8f * i, 0f, -500f), false, 1.0f, false);
            v7People.Add(Seat(t, variants[i], 0, FloodVillagerBuilder.BenchClip));
        }
        v7MaxDev = new float[variants.Length];
        v7T0 = Time.time;

        // V8: bekleme
        var parent = Track(new GameObject("FloodVillagerVerify_Bekleyenler")).transform;
        parent.position = new Vector3(0f, 0f, -800f);
        v8Waiter = Spawn("Ciftci", parent, new Vector3(0f, 0f, 0f), 3, false);
        v8Decor = Spawn("Teyze", parent, new Vector3(1.5f, 0f, 0f), 4, true);
        v8T0 = Time.time; v8LastAnim = v8Waiter.AnimPose; v8LastSwitch = Time.time; v8Pending = true;
        v8Switches = 0; v8Checks = 0; v8ChecksOk = 0; v8DecorFrames = 0; v8DecorIdle = 0; v8Done = false;

        v8Seq = Spawn("Dede", parent, new Vector3(3.2f, 0.4f, 1.1f), 5, false);
    }

    // V8: SetRescuePose sırası (anlık; Animator ilklendikten sonra, EndFinal'da)
    private static void RunSequence()
    {
        var s8 = v8Seq;
        if (s8 == null) { Fail("V8 SetRescuePose sırası", "köylü yok"); return; }
        Vector3 pos0 = s8.transform.position; Quaternion rot0 = s8.transform.rotation; Transform par0 = s8.transform.parent;
        float benchY = FloodVillagerBuilder.OffsetFor(FloodVillagerBuilder.BenchClip, true), floorY = FloodVillagerBuilder.OffsetFor(FloodVillagerBuilder.FloorClip, false);
        var steps = new[]
        {
            (RescuePose.Transfer, -1, FloodVillager.AnimIdle, 0f), (RescuePose.Seated, 0, FloodVillager.AnimBenchSit, benchY),
            (RescuePose.Seated, 2, FloodVillager.AnimFloorSit, floorY), (RescuePose.Delivered, -1, FloodVillager.AnimIdle, 0f),
        };
        bool seqOk = s8.Pose == RescuePose.Waiting && s8.Slot == -1;
        var seq = new List<string> { "başlangıç Pose " + s8.Pose + ", Slot " + s8.Slot };
        foreach (var st in steps)
        {
            s8.SetRescuePose(st.Item1, st.Item2);
            Vector3 ml = s8.model.localPosition;
            bool ok = s8.Pose == st.Item1 && s8.Slot == st.Item2 && s8.AnimPose == st.Item3 && s8.animator.GetInteger(FloodVillager.ParamPose) == st.Item3
                && Mathf.Abs(ml.y - st.Item4) <= 1e-4f && Mathf.Abs(ml.x) <= 1e-6f && Mathf.Abs(ml.z) <= 1e-6f && s8.model.localRotation == Quaternion.identity
                && s8.transform.position == pos0 && s8.transform.rotation == rot0 && s8.transform.parent == par0;
            if (!ok) seqOk = false;
            seq.Add(st.Item1 + "(" + st.Item2 + ") → AnimPose " + s8.AnimPose + ", Model y " + F4(ml.y) + (ok ? "" : " HATALI"));
        }
        Check("V8 SetRescuePose sırası Transfer → Seated(0) → Seated(2) → Delivered: AnimPose, Slot, Model yerel y (≤ 1e-4); kök konum/dönüş/ebeveyn aynı", seqOk, string.Join("; ", seq));
    }

    private static FloodVillager Spawn(string variant, Transform parent, Vector3 localPos, int groupKey, bool decor)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FloodVillagerBuilder.PrefabPath(variant));
        if (prefab == null) throw new Exception("prefab yok: " + FloodVillagerBuilder.PrefabPath(variant));
        var go = UnityEngine.Object.Instantiate(prefab, parent);
        go.transform.localPosition = localPos;
        go.transform.localRotation = Quaternion.identity;
        var v = go.GetComponent<FloodVillager>();
        // Kurucu (N3) bu alanları edit modunda serileştirir; burada aynı durumu OnEnable'ı yeniden koşturarak kuruyoruz.
        v.enabled = false;
        v.groupKey = groupKey;
        v.decor = decor;
        v.enabled = true;
        return v;
    }

    private static void SampleV7()
    {
        if (v7People.Count == 0 || v7MaxDev == null) return;
        float e = Time.time - v7T0;
        if (e < 0.3f || e >= 1.0f) return;
        var reference = v7People.FirstOrDefault(p => p.variant == "Ciftci");
        if (reference == null || reference.v == null) return;
        Vector3 r = reference.slotT.InverseTransformPoint(reference.bones[HipsIndex].position);
        for (int i = 0; i < v7People.Count; i++)
        {
            if (v7People[i].v == null) continue;
            float d = Vector3.Distance(v7People[i].slotT.InverseTransformPoint(v7People[i].bones[HipsIndex].position), r);
            if (float.IsNaN(d)) d = float.MaxValue;
            if (d > v7MaxDev[i]) v7MaxDev[i] = d;
        }
    }

    private static string AnimState(int anim) { return anim == FloodVillager.AnimWave ? FloodVillager.StateWave : FloodVillager.StateIdle; }

    private static void SampleV8()
    {
        if (v8Done || v8Waiter == null || v8Decor == null) return;
        float now = Time.time;
        if (now - v8T0 >= V8Seconds)
        {
            v8FractionAtEnd = v8Waiter.WaveFraction;
            v8Done = true;
            return;
        }
        if (v8Waiter.AnimPose != v8LastAnim)
        {
            v8Switches++;
            v8LastAnim = v8Waiter.AnimPose;
            v8LastSwitch = now;
            v8Pending = true;
        }
        else if (v8Pending && now - v8LastSwitch >= 0.3f)
        {
            v8Pending = false;
            v8Checks++;
            var a = v8Waiter.animator;
            if (a.GetCurrentAnimatorStateInfo(0).IsName(AnimState(v8LastAnim)) && !a.IsInTransition(0) && a.GetInteger(FloodVillager.ParamPose) == v8LastAnim) v8ChecksOk++;
        }
        v8DecorFrames++;
        if (v8Decor.AnimPose == FloodVillager.AnimIdle && v8Decor.Pose == RescuePose.Waiting && v8Decor.animator.GetCurrentAnimatorStateInfo(0).IsName(FloodVillager.StateIdle) && !v8Decor.animator.IsInTransition(0)) v8DecorIdle++;
    }

    private static void EndFinal()
    {
        // V6
        Evaluate(v6, "");
        float overlapRatio = v6.bakeFrames > 0 ? v6.overlapFrames / (float)v6.bakeFrames : 0f, outsideRatio = v6.bakeFrames > 0 ? v6.outsideFrames / (float)v6.bakeFrames : 0f;
        Line("[UYARI] V6 giysi (Torso+Garment pişirilmiş mesh, " + v6.bakeFrames + " örnek kare): oturaktaki iki kişinin bot-yerel x örtüşmesi > 0.02 m olan kare oranı " + Pct(overlapRatio)
            + " (en büyük örtüşme " + F3(v6.maxOverlap) + " m); köşesi |x| > yarıGenişlik + 0.08 olan kare oranı " + Pct(outsideRatio) + " (en büyük taşma " + F3(v6.maxOutside) + " m)");
        Line("[UYARI] V6 kafa (Head pişirilmiş mesh, saç/şapka dahil): yan yana iki kişinin bot-yerel x örtüşmesi > 0.02 m olan kare oranı oturakta " + Pct(v6.bakeFrames > 0 ? v6.headBenchFrames / (float)v6.bakeFrames : 0f)
            + " (en büyük " + (v6.maxHeadBench > float.MinValue ? F3(v6.maxHeadBench) + " m" : "yok") + "), zeminde " + Pct(v6.bakeFrames > 0 ? v6.headFloorFrames / (float)v6.bakeFrames : 0f)
            + " (en büyük " + (v6.maxHeadFloor > float.MinValue ? F3(v6.maxHeadFloor) + " m" : "yok") + "); x örtüşmesi z ayrımını saymaz (üst sınır)");
        Line("V6 not: ölçüm iskelet düzeyinde; giysi hacmi pişirilmiş mesh UYARI'sı ve görüntüyle denetlendi");

        // V7b
        float worst = 0f; string who = "";
        for (int i = 0; i < v7People.Count; i++) if (v7MaxDev[i] > worst) { worst = v7MaxDev[i]; who = v7People[i].variant; }
        bool sampled = v7People.Count == 12 && v7People.All(p => p.v != null);
        Check("V7b her varyant tek başına durgun konakta yuva 0'da 1 sn " + FloodVillagerBuilder.BenchClip + ": Hips yuva-yerel konumu Ciftci'ninkine ≤ 0.01 m", sampled && worst <= 0.01f,
            v7People.Count + " varyant, en büyük sapma " + F4(worst) + " m" + (who != "" ? " (" + who + ")" : ""));
        foreach (var t in trials.Where(t => t != v6).ToList()) DestroyTrial(t);
        v7People.Clear();

        // V8
        Check("V8 bekleme 30 sn (decor false): Idle↔Wave geçişi ≥ 3, WaveFraction ∈ [0.40, 0.80], her geçişten 0.3 sn sonra Animator durumu tutarlı",
            v8Switches >= 3 && v8FractionAtEnd >= 0.40f && v8FractionAtEnd <= 0.80f && v8Checks >= v8Switches && v8ChecksOk == v8Checks,
            "geçiş " + v8Switches + ", WaveFraction " + F3(v8FractionAtEnd) + ", tutarlılık denetimi " + v8ChecksOk + "/" + v8Checks);
        Check("V8 decor köylü 30 sn %100 Idle", v8DecorFrames > 0 && v8DecorIdle == v8DecorFrames, v8DecorIdle + "/" + v8DecorFrames + " kare");
        RunSequence();
    }

    // ------------------------------------------------------------------ V9 görüntüler

    private static Shot AddShot(string name, int w, int h, Vector3 pos, Vector3 look, Vector3 up, float fov, float orthoSize)
    {
        var go = Track(new GameObject("FloodVillagerVerify_Kamera_" + name));
        var cam = go.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.60f, 0.68f, 0.76f);
        cam.nearClipPlane = 0.05f;
        cam.farClipPlane = 200f;
        if (orthoSize > 0f) { cam.orthographic = true; cam.orthographicSize = orthoSize; }
        else cam.fieldOfView = fov;
        go.transform.position = pos;
        go.transform.rotation = Quaternion.LookRotation(look - pos, up);
        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
        cam.targetTexture = rt;
        var s = new Shot { name = name, w = w, h = h, cam = cam, rt = rt };
        shots.Add(s);
        return s;
    }

    private static void BeginShots()
    {
        if (!graphics) return;
        // Bot: V6 düzeni, konak durdurulup dünya orijinine alınır (bot kökü = dünya çerçevesi).
        v6.moving = false;
        v6.host.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        AddShot("koylu_botta_yan", 1280, 720, new Vector3(4.6f, 1.25f, 0.55f), new Vector3(0f, 0.55f, 0.55f), Vector3.up, 36f, 0f);
        AddShot("koylu_botta_ust", 1280, 720, new Vector3(0f, 5.2f, 0.45f), new Vector3(0f, 0f, 0.45f), Vector3.right, 40f, 0f);
        AddShot("koylu_botta_arka", 1280, 720, new Vector3(0f, 1.9f, -3.4f), new Vector3(0f, 0.55f, 0.9f), Vector3.up, 36f, 0f);
        AddShot("koylu_botta_on", 1280, 720, new Vector3(1.2f, 1.5f, 4.6f), new Vector3(0f, 0.55f, 0.8f), Vector3.up, 30f, 0f);

        // Dizilim: 12 köylü Idle'da 0.9 m arayla; kamera önden (+Z'den) bakar, soldan sağa FloodSliceLayout sırası.
        Vector3 c = new Vector3(0f, 0f, 1000f);
        var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        Track(ground);
        ground.name = "FloodVillagerVerify_Zemin";
        ground.transform.position = c;
        ground.transform.localScale = new Vector3(4f, 1f, 4f);
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader != null)
        {
            var mat = new Material(shader);
            mat.SetColor("_BaseColor", new Color(0.50f, 0.52f, 0.50f));
            mat.SetFloat("_Smoothness", 0.05f);
            ground.GetComponent<Renderer>().sharedMaterial = mat;
        }
        var parent = Track(new GameObject("FloodVillagerVerify_Dizilim")).transform;
        parent.position = c;
        var names = new StringBuilder();
        names.AppendLine("koylu_dizilim.png: soldan sağa (0.9 m arayla, Idle, önden)");
        var variants = FloodVillagerBuilder.Variants();
        for (int i = 0; i < variants.Length; i++)
        {
            Spawn(variants[i], parent, new Vector3(-(i - 5.5f) * 0.9f, 0f, 0f), 0, true);
            names.AppendLine((i + 1) + ". " + variants[i]);
        }
        names.AppendLine("koylu_dizilim_a.png: 1-6, koylu_dizilim_b.png: 7-12 (yakın)");
        Directory.CreateDirectory(OutDir);
        File.WriteAllText(Path.Combine(OutDir, "koylu_dizilim.txt"), names.ToString().Replace("\r\n", "\n"));
        // Ek: el sallama pozu (iki köylü, Wave durumunda; FloodVillager kapatılıp Pose parametresi doğrudan yazılır)
        Vector3 w = new Vector3(0f, 0f, 1500f);
        var waveParent = Track(new GameObject("FloodVillagerVerify_ElSallama")).transform;
        waveParent.position = w;
        int wi = 0;
        foreach (string wv in new[] { "Ciftci", "Teyze", "Ogrenci" })
        {
            var fv = Spawn(wv, waveParent, new Vector3(0.9f - 0.9f * wi++, 0f, 0f), 0, true);
            fv.enabled = false;
            fv.animator.SetInteger(FloodVillager.ParamPose, FloodVillager.AnimWave);
        }
        AddShot("koylu_el_sallama", 1280, 720, w + new Vector3(0.6f, 1.0f, 4.2f), w + new Vector3(0f, 0.8f, 0f), Vector3.up, 30f, 0f);
        AddShot("koylu_dizilim", 1920, 1080, c + new Vector3(0f, 0.85f, 12f), c + new Vector3(0f, 0.85f, 0f), Vector3.up, 0f, 3.15f);
        AddShot("koylu_dizilim_a", 1920, 1080, c + new Vector3(2.7f, 0.82f, 12f), c + new Vector3(2.7f, 0.82f, 0f), Vector3.up, 0f, 1.50f);
        AddShot("koylu_dizilim_b", 1920, 1080, c + new Vector3(-2.7f, 0.82f, 12f), c + new Vector3(-2.7f, 0.82f, 0f), Vector3.up, 0f, 1.50f);
    }

    private static void TakeShots()
    {
        if (!graphics) return;
        Directory.CreateDirectory(OutDir);
        foreach (var s in shots)
        {
            s.cam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = s.rt;
            var tex = new Texture2D(s.w, s.h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, s.w, s.h), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            File.WriteAllBytes(Path.Combine(OutDir, s.name + ".png"), tex.EncodeToPNG());
            UnityEngine.Object.Destroy(tex);
        }
    }

    private static void CheckV9()
    {
        if (!graphics) { Fail("V9 görüntüler", "grafikli batch gerekli (grafik aygıtı Null; -nographics olmadan koşun)"); return; }
        var required = new[] { ("koylu_dizilim", 1920, 1080), ("koylu_botta_yan", 1280, 720), ("koylu_botta_ust", 1280, 720), ("koylu_botta_arka", 1280, 720) };
        bool ok = true;
        var detail = new List<string>();
        foreach (var r in required)
        {
            string path = Path.Combine(OutDir, r.Item1 + ".png");
            var fi = new FileInfo(path);
            bool fresh = fi.Exists && fi.Length > 50 * 1024 && (DateTime.Now - fi.LastWriteTime).TotalSeconds < 1800;
            int w = 0, h = 0;
            if (fi.Exists) PngSize(path, out w, out h);
            if (!fresh || w != r.Item2 || h != r.Item3) ok = false;
            detail.Add(r.Item1 + ".png " + (fi.Exists ? w + "×" + h + ", " + (fi.Length / 1024) + " KB" : "YOK"));
        }
        Check("V9 görüntüler var, doğru boyutta ve > 50 KB (bu koşuda üretildi)", ok, string.Join("; ", detail) + "; ek: koylu_botta_on.png, koylu_dizilim_a.png, koylu_dizilim_b.png, koylu_dizilim.txt");
    }

    private static void PngSize(string path, out int w, out int h)
    {
        w = 0; h = 0;
        using (var fs = File.OpenRead(path))
        {
            var head = new byte[24];
            if (fs.Read(head, 0, 24) < 24) return;
            w = (head[16] << 24) | (head[17] << 16) | (head[18] << 8) | head[19];
            h = (head[20] << 24) | (head[21] << 16) | (head[22] << 8) | head[23];
        }
    }

    // ------------------------------------------------------------------ V11

    private static readonly string[] OwnedPrefixes =
    {
        "Assets/Models/Characters/Villager", "Assets/Editor/Flood/FloodVillager", "Assets/Scripts/Flood/Villagers", "Assets/Prefabs/Flood", "Assets/Animations/Flood",
    };

    private static void CheckV11()
    {
        string[] lines = GitStatus(out string error);
        if (lines == null) { Fail("V11 git status", error); return; }
        var foreign = lines.Where(l => { string p = StatusPath(l); return !OwnedPrefixes.Any(o => p.StartsWith(o, StringComparison.Ordinal)); }).ToList();
        bool rescueMeta = lines.Any(l => StatusPath(l).StartsWith("Assets/Scripts/Flood/Rescue", StringComparison.Ordinal));
        Check("V11 git status --porcelain: yalnız sahip dosyalar; Rescue.meta değişmedi", foreign.Count == 0 && !rescueMeta,
            lines.Length + " satır, sahip olmayan " + foreign.Count + (foreign.Count > 0 ? ": " + string.Join(" | ", foreign) : "") + (lines.Length == 0 ? " (temiz)" : ""));
    }

    private static string StatusPath(string line)
    {
        string p = line.Length > 3 ? line.Substring(3) : line;
        int arrow = p.IndexOf(" -> ", StringComparison.Ordinal);
        if (arrow >= 0) p = p.Substring(arrow + 4);
        return p.Trim().Trim('"');
    }

    private static string[] GitStatus(out string error)
    {
        error = null;
        var psi = new System.Diagnostics.ProcessStartInfo("git", "status --porcelain")
        {
            WorkingDirectory = Directory.GetCurrentDirectory(), UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        using (var p = System.Diagnostics.Process.Start(psi))
        {
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(30000);
            if (p.ExitCode != 0) { error = "çıkış kodu " + p.ExitCode + ": " + p.StandardError.ReadToEnd(); return null; }
            return output.Replace("\r", "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }
    }

    // ------------------------------------------------------------------ yardımcılar

    private static string F1(float v) { return v.ToString("F1", Inv); }
    private static string F3(float v) { return v.ToString("F3", Inv); }
    private static string F4(float v) { return v.ToString("F4", Inv); }
    private static string Pct(float ratio) { return (ratio * 100f).ToString("F1", Inv) + "%"; }

    private static void Line(string s) { report.AppendLine(s); }
    private static void Fail(string name, string detail) { Check(name, false, detail); }
    private static void Check(string name, bool ok, string detail)
    {
        if (!ok) allOk = false;
        report.AppendLine((ok ? "[OK] " : "[FAIL] ") + name.Trim() + (string.IsNullOrEmpty(detail) ? "" : " — " + detail));
    }
}

/// Doğrulamanın yardımcı bileşeni: Update'te konakları sürer, LateUpdate'te (Animator'dan sonra) ölçüm alır.
[DefaultExecutionOrder(20000)]
internal sealed class FloodVillagerVerifyRunner : MonoBehaviour
{
    public Action onUpdate, onLate;
    private void Update() { if (onUpdate != null) onUpdate(); }
    private void LateUpdate() { if (onLate != null) onLate(); }
}
