using System;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.Rendering;

// Yangın apartmanı FBX'lerinin import ayarı (yalnız Assets/Models/Environment/YanginApartman/).
// Ortak kural: ölçek 1, Convert Units açık, Bake Axis Conversion kapalı, iskelet ve klip yok.
// Renk: FBX lineer DiffuseColor taşır, URP okuyucusu doğru sRGB'ye çevirir (Bolum1ImportSettings ile aynı ölçüm); renge dokunulmaz.
// Burada yalnız cam saydamlığı, parlaklık ve lamba ışıması ayarlanır.
internal class YanginImportSettings : AssetPostprocessor
{
    public const string Folder = "Assets/Models/Environment/YanginApartman/";
    public const string AppliedMarker = "YanginDefaults:v1";
    public const string GlassMaterial = "M_YA_Glass";
    public const float GlassAlpha = 0.38f; // yangin_apartman_meta.json glass_alpha

    // Materyal kuralı değişirse artır; Unity bu işlemcinin kapsadığı modelleri yeniden import eder.
    public override uint GetVersion() { return 1; }

    public static bool IsYanginModel(string path)
    {
        return path.StartsWith(Folder, StringComparison.Ordinal) && path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
    }

    private void OnPreprocessModel()
    {
        if (!IsYanginModel(assetPath)) return;
        var importer = (ModelImporter)assetImporter;
        if (importer.userData == AppliedMarker) return; // sonradan Inspector'dan yapılan değişiklik ezilmez
        importer.globalScale = 1f;
        importer.useFileScale = true;
        importer.bakeAxisConversion = false;
        importer.animationType = ModelImporterAnimationType.None;
        importer.importAnimation = false;
        importer.importCameras = false;
        importer.importLights = false;
        importer.userData = AppliedMarker;
    }

    public static bool IsApplied(ModelImporter importer)
    {
        return importer.userData == AppliedMarker && importer.globalScale == 1f && importer.useFileScale
            && !importer.bakeAxisConversion && !importer.importAnimation;
    }

    // URP'nin okuyucusu -980 sırasında çalışır, bu ondan sonra gelir.
    private void OnPreprocessMaterialDescription(MaterialDescription description, Material material, AnimationClip[] clips)
    {
        if (!IsYanginModel(assetPath) || !material.HasProperty("_BaseColor")) return;
        string name = description.materialName;
        material.SetFloat("_Smoothness", Smoothness(name));
        material.SetFloat("_Metallic", 0f);
        if (name == GlassMaterial) MakeGlass(material);
        else if (name == "M_YA_LampGlass")
        {
            material.EnableKeyword("_EMISSION");
            material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            material.SetColor("_EmissionColor", material.GetColor("_BaseColor") * 1.2f);
        }
    }

    private static float Smoothness(string name)
    {
        switch (name)
        {
            case GlassMaterial: return 0.85f;
            case "M_YA_GlassDark": return 0.7f;
            case "M_YA_Iron":
            case "M_YA_IronLight": return 0.4f;
            case "M_YA_Steel": return 0.5f;
            default: return 0.15f; // sıva, kiremit, taş, ahşap: mat
        }
    }

    // Inspector'daki Surface Type = Transparent, Blending = Alpha ile aynı ayarlar.
    private static void MakeGlass(Material m)
    {
        Color c = m.GetColor("_BaseColor");
        c.a = GlassAlpha;
        m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
        m.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_ZWrite", 0f);
        m.SetOverrideTag("RenderType", "Transparent");
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        m.SetShaderPassEnabled("DepthOnly", false);
        m.SetShaderPassEnabled("ShadowCaster", false);
        m.renderQueue = (int)RenderQueue.Transparent;
    }
}
