using UnityEditor;

// Sel köylüsü FBX'leri (Assets/Models/Characters/Villager/SK_Villager_*.fbx) için import kuralı.
// Hasta klasörü deseni (Bolum1ImportSettings): ayarlar HER importta yazılır, işaret koşulsuz konur.
// Malzemelere dokunulmaz (FBX'e gömülü düz renkler, URP varsayılan dönüşümü).
internal class FloodVillagerImportSettings : AssetPostprocessor
{
    public const string AppliedMarker = "FloodVillagerDefaults:v1";

    public static bool IsVillagerModel(string path)
    {
        return path != null && path.StartsWith(FloodVillagerBuilder.ModelFolder, System.StringComparison.Ordinal)
            && path.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase);
    }

    public override uint GetVersion() { return 1; }

    private void OnPreprocessModel()
    {
        if (!IsVillagerModel(assetPath)) return;

        var importer = (ModelImporter)assetImporter;
        importer.globalScale = 1f;
        importer.useFileScale = true;          // Inspector'daki "Convert Units"
        importer.bakeAxisConversion = false;   // açıkken karakter ters dönüyor (RescueCrew README)
        importer.animationType = ModelImporterAnimationType.Human;
        importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
        importer.importAnimation = false;      // T-poz, klip yok
        importer.importBlendShapes = true;

        // İlk importta human listesi boş olabilir (Unity otomatik eşler, limitler zaten varsayılan); doluysa varsayılana çekilir.
        var description = importer.humanDescription;
        if (description.human != null && description.human.Length > 0)
        {
            var bones = description.human;
            for (int i = 0; i < bones.Length; i++)
            {
                var limit = bones[i].limit;
                limit.useDefaultValues = true;
                bones[i].limit = limit;
            }
            description.human = bones;
            importer.humanDescription = description;
        }
        importer.userData = AppliedMarker;
    }

    // İşaret + ayarlar (kas limitlerine bakmaz).
    public static bool IsApplied(ModelImporter importer)
    {
        return importer != null
            && importer.userData == AppliedMarker
            && importer.globalScale == 1f
            && importer.useFileScale
            && !importer.bakeAxisConversion
            && importer.animationType == ModelImporterAnimationType.Human
            && importer.avatarSetup == ModelImporterAvatarSetup.CreateFromThisModel
            && !importer.importAnimation
            && importer.importBlendShapes;
    }
}
