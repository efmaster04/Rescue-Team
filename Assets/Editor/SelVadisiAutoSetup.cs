using System.IO;
using System.Linq;
using SelVadisi.EditorBuild;
using UnityEditor;
using UnityEngine;

// Sel Vadisi haritası kodla üretilir ve depoya girmez (üretilen meshler ~220 MB). Proje bir bilgisayarda ilk açıldığında harita
// yoksa ya da saha görevine çevrilmemişse (düz harita: görev nesnesi yok) bir kez sorulur; "Üret" haritayı kurar ve saha görevine
// çevirir (SelVadisiMissionSetup, yaklaşık 1 dakika). Batchmode'da soru sorulmaz.
// Görev sahnesi var ama sel ilk dilimi (kurtarma botu + köylüler) kurulu değilse (eski kurulum) ayrıca sorulur: "Kur" haritayı
// yeniden üretmeden yalnız saha görevini yeniden kurar.
// Elle: Rescue Team > Sel Vadisi > Haritayı Yeniden Üret ve Görevi Kur. Tools > Sel Vadisi menüleri de oyunda buraya yönlenir.
[InitializeOnLoad]
static class SelVadisiAutoSetup
{
    private const string AskedKey = "SelVadisi.AutoSetup.Asked";
    private const string MissionObject = "m_Name: SelVadisi_Gorev";
    private const string FloodDirectorObject = "m_Name: " + FloodSliceInstaller.DirectorName;
    private const string FloodVillagersObject = "m_Name: " + RescueFlood.FloodSliceLayout.VillagersRootName;

    static SelVadisiAutoSetup()
    {
        SVBuild.HostRebuild = SelVadisiMissionSetup.RebuildMenu;
        if (Application.isBatchMode) return;
        EditorApplication.delayCall += Ask;
    }

    // Sahne var ve görev kurulumu yapılmış mı (SelVadisiMissionSetup.Apply "SelVadisi_Gorev" nesnesini ekler)
    public static bool IsMissionScene()
    {
        if (!File.Exists(SVBuild.ScenePath)) return false;
        try { return File.ReadLines(SVBuild.ScenePath).Any(l => l.Trim() == MissionObject); }
        catch (IOException) { return true; }
    }

    // Kaydedilmiş Sel sahnesinde sel ilk dilimi kurulu mu: kurtarma yöneticisi VE köylü kökü (FloodSliceInstaller ikisini de yazar;
    // köylüler kurulamadıysa köylü kökü yoktur). Dosya okunamıyorsa (kilitli) true: boş yere soru sorulmaz.
    public static bool IsFloodSliceInstalled() { return IsFloodSliceInstalled(SVBuild.ScenePath); }

    internal static bool IsFloodSliceInstalled(string scenePath)
    {
        if (!File.Exists(scenePath)) return false;
        try
        {
            bool director = false, villagers = false;
            foreach (string l in File.ReadLines(scenePath))
            {
                string t = l.Trim();
                if (t == FloodDirectorObject) director = true;
                else if (t == FloodVillagersObject) villagers = true;
                if (director && villagers) return true;
            }
            return false;
        }
        catch (IOException) { return true; }
    }

    private static void Ask()
    {
        if (SessionState.GetBool(AskedKey, false)) return;
        SessionState.SetBool(AskedKey, true);
        bool exists = File.Exists(SVBuild.ScenePath);
        bool mission = exists && IsMissionScene();
        if (mission && IsFloodSliceInstalled()) return;
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        if (mission)
        {
            if (EditorUtility.DisplayDialog("Sel Vadisi", "Sel Vadisi sahnesinde kurtarma botu ve köylüler kurulu değil. Saha görevi yeniden kurulsun mu? (Harita yeniden üretilmez, ~20 sn)", "Kur", "Sonra"))
            {
                if (!UnityEditor.SceneManagement.EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
                SelVadisiMissionSetup.KeepingOpenScenes(() => SelVadisiMissionSetup.Apply(false));
            }
            return;
        }
        string why = exists
            ? "Sel Vadisi haritası var ama saha görevine çevrilmemiş (oyuncu, görev ve koordinasyon masası yok; büyük olasılıkla Tools > Sel Vadisi menüsüyle düz harita olarak üretildi). Bu hâliyle göreve çıkılırsa görev bitmez."
            : "Sel Vadisi saha görevinin haritası bu bilgisayarda henüz üretilmemiş (kodla üretilir, depoda yer kaplamaz).";
        if (EditorUtility.DisplayDialog("Sel Vadisi",
                why + "\n\nŞimdi üretilsin mi? Yaklaşık 1 dakika sürer; açık sahnedeki kaydedilmemiş değişiklikler için önce sorulur.",
                "Üret", "Sonra"))
        {
            if (!UnityEditor.SceneManagement.EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            SelVadisiMissionSetup.KeepingOpenScenes(() => SelVadisiMissionSetup.Apply(true));
        }
    }
}
