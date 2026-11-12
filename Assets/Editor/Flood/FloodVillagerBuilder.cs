using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RescueFlood;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// Sel köylüleri: Animator denetleyicisi (AC_FloodVillager), döngülü el sallama klibi (Villager_WaveLoop) ve 12 prefab.
/// Hasta prefab deseni (Bolum1AmbulanceBuilder.BuildPatientPrefab): FBX örneği + mevcut ragdoll kurucusu (kapalı). Patient EKLENMEZ.
/// İdempotent: ikinci koşu dosya değiştirmez (prefab buildStamp'i, denetleyici içerik karşılaştırması).
public static class FloodVillagerBuilder
{
    public const string ModelFolder = "Assets/Models/Characters/Villager/";
    public const string AnimFolder = "Assets/Animations/Flood/";
    public const string ControllerPath = AnimFolder + "AC_FloodVillager.controller";
    public const string WaveLoopPath = AnimFolder + "Villager_WaveLoop.anim";
    public const string ReportPath = "Captures/Flood/villager_build_report.txt";
    public const int BuildVersion = 2;   // 2: zemin yuvasında kol katmanı (Crouch_Idle gövde + Patient_SitDazed kollar), yavaşlatılmış el sallama
    public static readonly string[] BenchPreference = { "Patient_SitDazed", "Passenger_Seated", "Crouch_Idle" };
    public static readonly string[] FloorPreference = { "Crouch_Idle", "Patient_SitDazed", "Passenger_Seated" };
    public const string BenchClip = "Patient_SitDazed";   // V5 ölçümüne göre güncellenir (SEÇİM ÖNERİSİ)
    public const string FloorClip = "Crouch_Idle";        // V5 ölçümüne göre güncellenir
    public const string IdleClipPath = "Assets/Animations/RescueCrew/Mixamo_Idle.fbx";
    public const string WaveSourcePath = "Assets/Animations/RescueCrew/Mixamo_Waving.fbx";
    public const string WaveLoopName = "Villager_WaveLoop";
    public const float WaveLoopMinSeconds = 1.0f, WaveLoopMaxSeconds = 1.2f, WaveSeamMax = 0.02f;
    // Zemin yuvası (pruva): gövde ve bacaklar FloorClip'ten, kollar AvatarMask'li üst katmanla FloorArmsClip'ten (eller kucakta).
    // Ölçüm: tek başına Crouch_Idle'da kollar iki yana açılıyor (|x| taşma 0.153, komşuyla kapsül −0.100); kollar hariç tutuyordu.
    public const string FloorArmsClip = "Patient_SitDazed";
    public const string ArmsMaskPath = AnimFolder + "Villager_ArmsMask.mask";
    public const string ArmsLayerName = "Arms", ArmsStateNone = "ArmsNone", ArmsStateSit = "ArmsSit";
    public const float TotalMass = 70f;

    // Sanat kaynağı (rapor için): sanat deposu main 7a9e197, Export/Villager/A ve B (dosyalara son dokunan commit'ler).
    public const string SourceCommitA = "0f5fd0b (sanat deposu main 7a9e197, Export/Villager/A)";
    public const string SourceCommitB = "7a9e197 (sanat deposu main 7a9e197, Export/Villager/B)";
    private static readonly string[] SetA = { "Ciftci", "Dede", "Balikci", "Esnaf", "GencErkek", "Muhtar" };

    /// Ölçülen Humanoid kemikleri (19): V5-V7 ve bağ pozu karşılaştırması.
    public static readonly HumanBodyBones[] MeasuredBones =
    {
        HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head,
        HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm,
        HumanBodyBones.LeftHand, HumanBodyBones.RightHand,
        HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg,
        HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot,
        HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder,
    };

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string ModelPath(string variant) { return ModelFolder + "SK_Villager_" + variant + ".fbx"; }
    public static string PrefabPath(string variant) { return FloodSliceLayout.VillagerPrefabPath(variant); }
    public static string SourceCommitOf(string variant) { return Array.IndexOf(SetA, variant) >= 0 ? SourceCommitA : SourceCommitB; }
    public static bool IsSitClip(string clip) { return clip == "Patient_SitDazed" || clip == "Passenger_Seated"; }

    public static float SeatSurface(string clip)
    {
        return IsSitClip(clip) ? Bolum1AnimBuilder.MetaFloat(clip, "seat_surface_root_local_z", 0.262f) : 0f;
    }

    /// Model yerel y: oturakta oturma klibi oturak üstüne oturur; zeminde oturma klibi zemine; çömelme klibi köke.
    public static float OffsetFor(string clip, bool bench)
    {
        if (!IsSitClip(clip)) return 0f;
        return bench ? FloodBoatSpec.SeatTopY - FloodBoatSpec.SlotLocal[0].y - SeatSurface(clip) : -SeatSurface(clip);
    }

    public static int BoardOrderOf(string variant)
    {
        if (variant == "Nine" || variant == "Dede") return 0;
        if (variant == "Teyze" || variant == "Muhtar") return 1;
        return 2;
    }

    public static AnimationClip LoadSitClip(string clip) { return Bolum1AnimBuilder.Clip(clip); }

    public static AnimationClip LoadFbxClip(string path)
    {
        return AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().FirstOrDefault(c => !c.name.StartsWith("__preview__"));
    }

    public static string Md5(string path)
    {
        using (var md5 = System.Security.Cryptography.MD5.Create())
            return BitConverter.ToString(md5.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant();
    }

    public static string[] Variants()
    {
        var v = new string[FloodSliceLayout.VillagerVariantCount];
        for (int i = 0; i < v.Length; i++) v[i] = FloodSliceLayout.VillagerVariant(i);
        return v;
    }

    // ------------------------------------------------------------------ import

    public static bool EnsureImported(StringBuilder report)
    {
        bool ok = true;
        foreach (string variant in Variants())
        {
            string path = ModelPath(variant);
            if (!File.Exists(path)) { report?.AppendLine("IMPORT FAIL " + variant + ": dosya yok " + path); ok = false; continue; }
            var importer = AssetImporter.GetAtPath(path) as ModelImporter;
            for (int round = 0; round < 2 && !FloodVillagerImportSettings.IsApplied(importer); round++)
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                importer = AssetImporter.GetAtPath(path) as ModelImporter;
            }
            if (!FloodVillagerImportSettings.IsApplied(importer)) { report?.AppendLine("IMPORT FAIL " + variant + ": ayarlar uygulanmadı (2 tur)"); ok = false; continue; }
            var avatar = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Avatar>().FirstOrDefault();
            if (avatar == null || !avatar.isValid || !avatar.isHuman)
            {
                report?.AppendLine("IMPORT FAIL " + variant + ": Avatar " + (avatar == null ? "yok" : "isValid " + avatar.isValid + ", isHuman " + avatar.isHuman));
                ok = false;
            }
        }
        return ok;
    }

    // ------------------------------------------------------------------ ölçüm (import edilmiş modelden, bağ pozu)

    public sealed class ModelInfo
    {
        public string variant;
        public bool loaded, avatarOk;
        public int mappedBones, triangles;
        public float minY, maxY, hipsY, bodyWidthX, bodyDepthZ;
        public Vector3[] bones = new Vector3[0];             // MeasuredBones sırasıyla, kök yerel (eşlenmeyen NaN)
        public List<string> smrNames = new List<string>();
        public List<string> allNames = new List<string>();   // düğüm, mesh ve malzeme adları
    }

    /// Pişirilmiş mesh köşeleri, verilen kökün yerel çerçevesinde (BuildPatientPrefab.HipsToBack deseni).
    public static void BakedVertices(SkinnedMeshRenderer smr, Transform root, Mesh scratch, List<Vector3> into)
    {
        smr.BakeMesh(scratch);
        var m = root.worldToLocalMatrix * Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
        var verts = scratch.vertices;
        for (int i = 0; i < verts.Length; i++) into.Add(m.MultiplyPoint3x4(verts[i]));
    }

    public static bool IsBodyMesh(string smrName)
    {
        return smrName.EndsWith("_Torso", StringComparison.Ordinal) || smrName.EndsWith("_Legs", StringComparison.Ordinal) || smrName.EndsWith("_Garment", StringComparison.Ordinal);
    }

    public static ModelInfo Measure(string variant)
    {
        var info = new ModelInfo { variant = variant, minY = float.NaN, maxY = float.NaN, hipsY = float.NaN };
        var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath(variant));
        if (fbx == null) return info;
        info.loaded = true;
        var go = UnityEngine.Object.Instantiate(fbx);
        go.hideFlags = HideFlags.HideAndDontSave;
        var scratch = new Mesh();
        try
        {
            go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            var animator = go.GetComponent<Animator>();
            info.avatarOk = animator != null && animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman;
            info.bones = new Vector3[MeasuredBones.Length];
            for (int i = 0; i < MeasuredBones.Length; i++)
            {
                Transform t = info.avatarOk ? animator.GetBoneTransform(MeasuredBones[i]) : null;
                info.bones[i] = t != null ? go.transform.InverseTransformPoint(t.position) : new Vector3(float.NaN, float.NaN, float.NaN);
                if (t != null) info.mappedBones++;
            }
            if (info.mappedBones > 0) info.hipsY = info.bones[0].y;

            foreach (var t in go.GetComponentsInChildren<Transform>(true)) info.allNames.Add(t.name);
            float minY = float.MaxValue, maxY = float.MinValue, bx0 = float.MaxValue, bx1 = float.MinValue, bz0 = float.MaxValue, bz1 = float.MinValue;
            var verts = new List<Vector3>();
            foreach (var smr in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                info.smrNames.Add(smr.name);
                if (smr.sharedMesh == null) continue;
                info.allNames.Add(smr.sharedMesh.name);
                foreach (var mat in smr.sharedMaterials) if (mat != null) info.allNames.Add(mat.name);
                for (int s = 0; s < smr.sharedMesh.subMeshCount; s++) info.triangles += (int)(smr.sharedMesh.GetIndexCount(s) / 3);
                verts.Clear();
                BakedVertices(smr, go.transform, scratch, verts);
                bool body = IsBodyMesh(smr.name);
                foreach (var p in verts)
                {
                    if (p.y < minY) minY = p.y;
                    if (p.y > maxY) maxY = p.y;
                    if (!body) continue;
                    if (p.x < bx0) bx0 = p.x;
                    if (p.x > bx1) bx1 = p.x;
                    if (p.z < bz0) bz0 = p.z;
                    if (p.z > bz1) bz1 = p.z;
                }
            }
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                if (!(r is SkinnedMeshRenderer)) info.smrNames.Add("(SMR değil) " + r.name);
            if (minY < float.MaxValue) { info.minY = minY; info.maxY = maxY; }
            if (bx0 < float.MaxValue) { info.bodyWidthX = bx1 - bx0; info.bodyDepthZ = bz1 - bz0; }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(scratch);
            UnityEngine.Object.DestroyImmediate(go);
        }
        return info;
    }

    /// Gövdesi en geniş varyantlar (bağ pozu Torso+Legs(+Garment) x genişliği; eşitlikte z derinliği, sonra ad).
    public static List<ModelInfo> RankByBodyWidth(IEnumerable<ModelInfo> infos)
    {
        var list = infos.Where(i => i.loaded).ToList();
        list.Sort((a, b) =>
        {
            if (Mathf.Abs(a.bodyWidthX - b.bodyWidthX) > 1e-5f) return b.bodyWidthX.CompareTo(a.bodyWidthX);
            if (Mathf.Abs(a.bodyDepthZ - b.bodyDepthZ) > 1e-5f) return b.bodyDepthZ.CompareTo(a.bodyDepthZ);
            return string.CompareOrdinal(a.variant, b.variant);
        });
        return list;
    }

    // ------------------------------------------------------------------ kurulum

    [MenuItem("Rescue Team/Sel Vadisi/Köylü Prefablarını Kur")]
    public static void Menu()
    {
        bool ok = BuildAll(false);
        EditorUtility.DisplayDialog("Sel Vadisi", ok ? "Köylü prefabları hazır. Rapor: " + ReportPath : "Köylü kurulumu BAŞARISIZ. Rapor: " + ReportPath, "Tamam");
    }

    public static void BuildBatch()
    {
        bool ok = false;
        try { ok = BuildAll(Environment.GetEnvironmentVariable("FLOOD_VILLAGER_FORCE") == "1"); }
        catch (Exception e) { Debug.LogError("FLOODVILLAGER BUILD FAILED: " + e); }
        EditorApplication.Exit(ok ? 0 : 1);
    }

    public static bool BuildAll(bool force = false)
    {
        var report = new StringBuilder();
        report.AppendLine("FLOODVILLAGER BUILD " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) + " (force " + force + ", BuildVersion " + BuildVersion + ")");
        report.AppendLine("Kaynak A: " + SourceCommitA);
        report.AppendLine("Kaynak B: " + SourceCommitB);
        bool ok = true, wrote = false;
        try
        {
            if (!EnsureImported(report)) ok = false;
            else
            {
                EnsureFolder("Assets/Animations", "Flood");
                EnsureFolder("Assets/Prefabs", "Flood");
                ok &= BuildWaveLoop(force, report, ref wrote);
                ok &= BuildArmsMask(force, report, ref wrote);
                ok &= BuildController(force, report, ref wrote);
                if (ok)
                {
                    string controllerGuid = AssetDatabase.AssetPathToGUID(ControllerPath);
                    foreach (string variant in Variants()) ok &= BuildPrefab(variant, controllerGuid, force, report, ref wrote);
                }
            }
        }
        catch (Exception e)
        {
            ok = false;
            report.AppendLine("FAIL istisna: " + e);
        }
        if (wrote) AssetDatabase.SaveAssets();
        report.AppendLine(ok ? "FLOODVILLAGER BUILD OK" : "FLOODVILLAGER BUILD FAILED");
        Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
        File.WriteAllText(ReportPath, report.ToString().Replace("\r\n", "\n"));
        Debug.Log(report.ToString());
        return ok;
    }

    private static void EnsureFolder(string parent, string name)
    {
        if (!AssetDatabase.IsValidFolder(parent + "/" + name)) AssetDatabase.CreateFolder(parent, name);
    }

    // Mixamo_Waving (16 kare, 0.533 sn, loopTime 0) kopyası, döngülü ve ~1.07 sn. Kaynak FBX'e dokunulmaz (RescueCrewClipFixes deseni).
    // Kaynağın başı ile sonu arasındaki el farkı küçükse klip 2 kat yavaşlatılır (hız 0.5, loopBlend); değilse ileri-geri
    // (ping-pong) dizilir: dikiş yerinde poz birebir aynı olduğundan kol şaklamaz.
    private static bool BuildWaveLoop(bool force, StringBuilder report, ref bool wrote)
    {
        var existing = AssetDatabase.LoadAssetAtPath<AnimationClip>(WaveLoopPath);
        if (existing != null && !force && existing.length >= WaveLoopMinSeconds && existing.length <= WaveLoopMaxSeconds)
        {
            report.AppendLine("Dalga döngüsü: atlandı (var) " + WaveLoopPath + ", süre " + existing.length.ToString("F3", Inv) + " sn");
            return true;
        }
        var source = LoadFbxClip(WaveSourcePath);
        if (source == null) { report.AppendLine("FAIL dalga kaynağı yok: " + WaveSourcePath); return false; }
        float sourceSeam = WaveSeam(source, out float sourceTravel);
        bool pingPong = !(sourceSeam <= WaveSeamMax);
        float scale = pingPong ? 1f : 2f;
        float length = source.length * 2f;

        AnimationClip copy = UnityEngine.Object.Instantiate(source);
        copy.name = WaveLoopName;
        copy.frameRate = source.frameRate;
        float L = source.length;
        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(source))
        {
            Keyframe[] keys = AnimationUtility.GetEditorCurve(source, binding).keys;
            var list = new List<Keyframe>();
            for (int i = 0; i < keys.Length; i++)
            {
                Keyframe k = keys[i];
                bool turn = pingPong && i == keys.Length - 1;
                list.Add(new Keyframe(k.time * scale, k.value, k.inTangent / scale, turn ? -k.inTangent / scale : k.outTangent / scale));
            }
            if (pingPong)
                for (int i = keys.Length - 2; i >= 0; i--)
                {
                    Keyframe k = keys[i];
                    list.Add(new Keyframe(2f * L - k.time, k.value, -k.outTangent, i == 0 ? k.outTangent : -k.inTangent));
                }
            AnimationUtility.SetEditorCurve(copy, binding, new AnimationCurve(list.ToArray()));
        }
        var settings = AnimationUtility.GetAnimationClipSettings(source);
        settings.loopTime = true;
        settings.loopBlend = !pingPong;
        settings.startTime = 0f;
        settings.stopTime = length;
        AnimationUtility.SetAnimationClipSettings(copy, settings);
        if (existing != null)
        {
            EditorUtility.CopySerialized(copy, existing);   // GUID korunur
            UnityEngine.Object.DestroyImmediate(copy);
            EditorUtility.SetDirty(existing);
        }
        else AssetDatabase.CreateAsset(copy, WaveLoopPath);
        wrote = true;
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(WaveLoopPath);
        float seam = WaveSeam(clip, out float travel);
        report.AppendLine("Dalga döngüsü: kuruldu " + WaveLoopPath + " ← " + WaveSourcePath + " (" + source.length.ToString("F3", Inv) + " sn, baş-son el farkı " + sourceSeam.ToString("F4", Inv)
            + " m, el yolu " + sourceTravel.ToString("F3", Inv) + " m) → " + (pingPong ? "ileri-geri" : "hız 0.5") + ", süre " + clip.length.ToString("F3", Inv) + " sn, dikiş el farkı " + seam.ToString("F4", Inv)
            + " m, el yolu " + travel.ToString("F3", Inv) + " m, loopTime " + AnimationUtility.GetAnimationClipSettings(clip).loopTime + ", isHumanMotion " + clip.isHumanMotion);
        return true;
    }

    /// Klibin başı (t=0) ile sonu (t=length) arasında el konumu farkı (m; iki elin büyüğü, kök yerel). travel: elin t=0 pozundan en çok uzaklaştığı mesafe
    /// (örnekleme gerçekten poz uyguladı mı denetimi). Ölçüm Ciftci modelinde, edit modunda SampleAnimation ile.
    public static float WaveSeam(AnimationClip clip, out float travel)
    {
        travel = 0f;
        var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath("Ciftci"));
        if (fbx == null || clip == null) return float.NaN;
        var go = UnityEngine.Object.Instantiate(fbx);
        go.hideFlags = HideFlags.HideAndDontSave;
        try
        {
            var animator = go.GetComponent<Animator>();
            Transform lh = animator.GetBoneTransform(HumanBodyBones.LeftHand), rh = animator.GetBoneTransform(HumanBodyBones.RightHand), hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            Vector3 l0 = Vector3.zero, r0 = Vector3.zero;
            float seam = 0f;
            const int steps = 32;
            for (int i = 0; i <= steps; i++)
            {
                clip.SampleAnimation(go, clip.length * i / steps);
                Vector3 l = lh.position - hips.position, r = rh.position - hips.position;
                if (i == 0) { l0 = l; r0 = r; continue; }
                float d = Mathf.Max(Vector3.Distance(l, l0), Vector3.Distance(r, r0));
                if (d > travel) travel = d;
                if (i == steps) seam = d;
            }
            return seam;
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
    }

    // Kol maskesi (Humanoid): yalnız iki kol ve parmaklar etkin (omuz, kol, ön kol, el kol bölümündedir).
    private static bool BuildArmsMask(bool force, StringBuilder report, ref bool wrote)
    {
        var existing = AssetDatabase.LoadAssetAtPath<AvatarMask>(ArmsMaskPath);
        if (existing != null && !force && ArmsMaskOk(existing))
        {
            report.AppendLine("Kol maskesi: atlandı (güncel) " + ArmsMaskPath);
            return true;
        }
        var mask = new AvatarMask { name = "Villager_ArmsMask" };
        for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++) mask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, IsArmPart((AvatarMaskBodyPart)i));
        if (existing != null)
        {
            EditorUtility.CopySerialized(mask, existing);
            UnityEngine.Object.DestroyImmediate(mask);
            EditorUtility.SetDirty(existing);
        }
        else AssetDatabase.CreateAsset(mask, ArmsMaskPath);
        wrote = true;
        report.AppendLine("Kol maskesi: kuruldu " + ArmsMaskPath + " (LeftArm, RightArm, LeftFingers, RightFingers)");
        return true;
    }

    public static bool IsArmPart(AvatarMaskBodyPart p)
    {
        return p == AvatarMaskBodyPart.LeftArm || p == AvatarMaskBodyPart.RightArm || p == AvatarMaskBodyPart.LeftFingers || p == AvatarMaskBodyPart.RightFingers;
    }

    public static bool ArmsMaskOk(AvatarMask mask)
    {
        if (mask == null) return false;
        for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
            if (mask.GetHumanoidBodyPartActive((AvatarMaskBodyPart)i) != IsArmPart((AvatarMaskBodyPart)i)) return false;
        return true;
    }

    public static readonly string[] StateNames = { FloodVillager.StateIdle, FloodVillager.StateWave, FloodVillager.StateBenchSit, FloodVillager.StateFloorSit };

    /// Durum sırasıyla (Idle, Wave, BenchSit, FloorSit) beklenen klipler.
    public static AnimationClip[] ExpectedClips()
    {
        return new[] { LoadFbxClip(IdleClipPath), AssetDatabase.LoadAssetAtPath<AnimationClip>(WaveLoopPath), LoadSitClip(BenchClip), LoadSitClip(FloorClip) };
    }

    private static bool ControllerMatches(AnimatorController ac, AnimationClip[] clips)
    {
        if (ac.layers.Length != 2 || ac.parameters.Length != 1 || ac.parameters[0].name != FloodVillager.ParamPose) return false;
        var sm = ac.layers[0].stateMachine;
        if (sm == null || sm.states.Length != StateNames.Length || sm.anyStateTransitions.Length != StateNames.Length) return false;
        for (int k = 0; k < StateNames.Length; k++)
        {
            var st = sm.states.Select(s => s.state).FirstOrDefault(s => s.name == StateNames[k]);
            if (st == null || st.motion != clips[k]) return false;
        }
        if (sm.defaultState == null || sm.defaultState.name != FloodVillager.StateIdle) return false;
        var arms = ac.layers[1];
        if (arms.name != ArmsLayerName || arms.avatarMask != AssetDatabase.LoadAssetAtPath<AvatarMask>(ArmsMaskPath) || arms.avatarMask == null || arms.stateMachine == null) return false;
        var asm = arms.stateMachine;
        var sit = asm.states.Select(s => s.state).FirstOrDefault(s => s.name == ArmsStateSit);
        var none = asm.states.Select(s => s.state).FirstOrDefault(s => s.name == ArmsStateNone);
        return asm.states.Length == 2 && asm.anyStateTransitions.Length == 2 && sit != null && none != null && sit.motion == LoadSitClip(FloorArmsClip) && none.motion == null
            && asm.defaultState == none && Mathf.Approximately(arms.defaultWeight, 1f);
    }

    private static bool BuildController(bool force, StringBuilder report, ref bool wrote)
    {
        var clips = ExpectedClips();
        var armsClip = LoadSitClip(FloorArmsClip);
        var mask = AssetDatabase.LoadAssetAtPath<AvatarMask>(ArmsMaskPath);
        bool ok = true;
        for (int k = 0; k < clips.Length; k++)
        {
            if (clips[k] == null) { report.AppendLine("FAIL denetleyici: " + StateNames[k] + " klibi yok"); ok = false; }
            else if (!clips[k].isHumanMotion) { report.AppendLine("FAIL denetleyici: " + StateNames[k] + " ← " + clips[k].name + " isHumanMotion değil"); ok = false; }
        }
        if (mask == null) { report.AppendLine("FAIL denetleyici: kol maskesi yok " + ArmsMaskPath); ok = false; }
        if (armsClip == null || !armsClip.isHumanMotion) { report.AppendLine("FAIL denetleyici: kol klibi yok ya da Humanoid değil: " + FloorArmsClip); ok = false; }
        if (!ok) return false;

        var ac = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        if (ac != null && !force && ControllerMatches(ac, clips))
        {
            report.AppendLine("Denetleyici: atlandı (güncel) " + ControllerPath);
            return true;
        }
        if (ac == null) ac = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
        // Baştan kur: alt varlıklar (durum makinesi, durumlar, geçişler) silinir, ana varlık ve GUID kalır.
        foreach (var o in AssetDatabase.LoadAllAssetsAtPath(ControllerPath))
            if (o != null && o != ac) UnityEngine.Object.DestroyImmediate(o, true);
        ac.layers = new AnimatorControllerLayer[0];
        ac.parameters = new AnimatorControllerParameter[0];
        ac.AddLayer("Base Layer");
        ac.AddParameter(new AnimatorControllerParameter { name = FloodVillager.ParamPose, type = AnimatorControllerParameterType.Int, defaultInt = 0 });
        var sm = ac.layers[0].stateMachine;
        for (int k = 0; k < StateNames.Length; k++)
        {
            var state = sm.AddState(StateNames[k], new Vector3(300f, 70f * k));
            state.motion = clips[k];
            state.writeDefaultValues = true;
            if (k == 0) sm.defaultState = state;
            var t = sm.AddAnyStateTransition(state);
            t.AddCondition(AnimatorConditionMode.Equals, k, FloodVillager.ParamPose);
            t.duration = 0.15f;
            t.hasFixedDuration = true;
            t.hasExitTime = false;
            t.canTransitionToSelf = false;
        }

        // Kol katmanı: yalnız zemin yuvasında (Pose == AnimFloorSit) kolları FloorArmsClip'ten alır; öbür pozlarda boş durum (alt katman aynen geçer).
        ac.AddLayer(ArmsLayerName);
        var layers = ac.layers;
        layers[1].avatarMask = mask;
        layers[1].defaultWeight = 1f;
        layers[1].blendingMode = AnimatorLayerBlendingMode.Override;
        ac.layers = layers;
        var asm = ac.layers[1].stateMachine;
        var none = asm.AddState(ArmsStateNone, new Vector3(300f, 0f));
        none.motion = null;
        none.writeDefaultValues = true;
        asm.defaultState = none;
        var sit = asm.AddState(ArmsStateSit, new Vector3(300f, 70f));
        sit.motion = armsClip;
        sit.writeDefaultValues = true;
        foreach (var pair in new[] { (sit, AnimatorConditionMode.Equals), (none, AnimatorConditionMode.NotEqual) })
        {
            var t = asm.AddAnyStateTransition(pair.Item1);
            t.AddCondition(pair.Item2, FloodVillager.AnimFloorSit, FloodVillager.ParamPose);
            t.duration = 0.15f;
            t.hasFixedDuration = true;
            t.hasExitTime = false;
            t.canTransitionToSelf = false;
        }
        EditorUtility.SetDirty(ac);
        wrote = true;
        report.AppendLine("Denetleyici: kuruldu " + ControllerPath + " (Idle ← " + clips[0].name + ", Wave ← " + clips[1].name + ", BenchSit ← " + clips[2].name
            + ", FloorSit ← " + clips[3].name + " + kol katmanı " + ArmsLayerName + " ← " + armsClip.name + " (maske " + mask.name + "); int " + FloodVillager.ParamPose + ", 4 + 2 AnyState geçişi 0.15 sn)");
        return true;
    }

    public static string StampFor(string variant, string controllerGuid)
    {
        return Md5(ModelPath(variant)) + "|v" + BuildVersion + "|" + BenchClip + "|" + FloorClip + "+" + FloorArmsClip + "|" + controllerGuid;
    }

    private static bool BuildPrefab(string variant, string controllerGuid, bool force, StringBuilder report, ref bool wrote)
    {
        string modelPath = ModelPath(variant), prefabPath = PrefabPath(variant);
        string md5 = Md5(modelPath);
        string stamp = StampFor(variant, controllerGuid);
        var info = Measure(variant);
        string row = variant + ": kaynak " + SourceCommitOf(variant) + ", md5 " + md5 + ", üçgen " + info.triangles + ", SMR " + info.smrNames.Count
            + ", boy " + info.maxY.ToString("F3", Inv) + " m, taban " + info.minY.ToString("F4", Inv) + " m, Hips bağ y " + info.hipsY.ToString("F3", Inv)
            + " m, gövde x " + info.bodyWidthX.ToString("F3", Inv) + " m";

        var existing = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        var existingVillager = existing != null ? existing.GetComponent<FloodVillager>() : null;
        if (!force && existingVillager != null && existingVillager.buildStamp == stamp)
        {
            report.AppendLine(row + ", ragdoll " + (existingVillager.ragdollBodies != null ? existingVillager.ragdollBodies.Length : 0) + " gövde, atlandı");
            return true;
        }

        var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
        if (fbx == null) { report.AppendLine("FAIL " + variant + ": model yüklenemedi " + modelPath); return false; }
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        var root = new GameObject("Villager_" + variant);
        try
        {
            var model = (GameObject)PrefabUtility.InstantiatePrefab(fbx);
            PrefabUtility.UnpackPrefabInstance(model, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            model.name = "Model";
            model.transform.SetParent(root.transform, false);
            model.transform.localPosition = Vector3.zero;
            model.transform.localRotation = Quaternion.identity;
            model.transform.localScale = Vector3.one;

            var animator = model.GetComponent<Animator>();
            if (animator == null) throw new Exception("modelde Animator yok");
            if (animator.GetBoneTransform(HumanBodyBones.Hips) == null) throw new Exception("modelde Humanoid Hips yok");
            animator.runtimeAnimatorController = controller;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.updateMode = AnimatorUpdateMode.Normal;

            var v = root.AddComponent<FloodVillager>();
            v.variant = variant;
            v.model = model.transform;
            v.animator = animator;
            v.mass = TotalMass;
            v.boardOrder = BoardOrderOf(variant);
            v.benchOffsetY = OffsetFor(BenchClip, true);
            v.floorOffsetY = OffsetFor(FloorClip, false);
            Bolum1AmbulanceBuilder.BuildRagdoll(animator, TotalMass, out v.ragdollBodies, out v.ragdollColliders);
            v.buildStamp = stamp;

            PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            wrote = true;
            report.AppendLine(row + ", ragdoll " + v.ragdollBodies.Length + " gövde / " + v.ragdollColliders.Length + " collider, kuruldu → " + prefabPath);
            return true;
        }
        catch (Exception e)
        {
            report.AppendLine("FAIL " + variant + ": " + e.Message);
            return false;
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
        }
    }
}
