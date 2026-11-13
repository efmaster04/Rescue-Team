using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RescueFlood;
using SelVadisi;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

/// Arkadaşın figür noktalarının (kök adı, grup, konum, yön) depoya giren PİŞMİŞ kopyası. Kurulum başarılı olunca figürler sahneden
/// silinir; sonraki kurulumlar köylü yerleşimini bu dosyadan çıkarır (aynı noktalar → aynı plan). Harita başka makinede yeniden
/// üretildiğinde figürler geri gelir: kurulum onları okur, bu dosyayla karşılaştırır (uyuşmuyorsa dosyayı günceller ve raporda uyarır),
/// sonra yine siler. Sayılar "R" biçiminde yazılır (float bit bit geri okunur).
public static class FloodFriendPoints
{
    public const string DataPath = "Assets/Editor/Flood/FloodFriendPoints.txt";
    /// Taze figür ile pişmiş nokta "aynı" sayılır: konum farkı ≤ PosTolerance (m), yön farkı ≤ YawTolerance (derece), ad ve grup eşit.
    public const float PosTolerance = 1e-3f, YawTolerance = 0.05f;
    public const string StandInNote = "test dublörü";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static bool Exists { get { return File.Exists(DataPath); } }

    /// Pişmiş noktalar (dosya sırası = arkadaşın kişi sırası). Dosya yoksa ya da bozuksa null; error nedeni taşır.
    public static List<FloodVillagerPlacer.FriendPerson> Load(out string error)
    {
        error = null;
        if (!File.Exists(DataPath)) { error = "pişmiş veri yok (" + DataPath + ")"; return null; }
        var list = new List<FloodVillagerPlacer.FriendPerson>();
        string[] lines = File.ReadAllText(DataPath, Encoding.UTF8).Replace("\r", "").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string l = lines[i];
            if (l.Length == 0 || l[0] == '#') continue;
            string[] f = l.Split('\t');
            if (f.Length != 6 || !int.TryParse(f[1], NumberStyles.Integer, Inv, out int group) ||
                !float.TryParse(f[2], NumberStyles.Float, Inv, out float x) || !float.TryParse(f[3], NumberStyles.Float, Inv, out float y) ||
                !float.TryParse(f[4], NumberStyles.Float, Inv, out float z) || !float.TryParse(f[5], NumberStyles.Float, Inv, out float yaw))
            {
                error = "pişmiş veri bozuk (" + DataPath + " satır " + (i + 1) + ")";
                return null;
            }
            string[] parts = f[0].Split('_');
            list.Add(new FloodVillagerPlacer.FriendPerson
            {
                name = f[0], group = group, position = new Vector3(x, y, z), yawDeg = yaw, loc = parts.Length >= 2 ? parts[1] : "",
            });
        }
        if (list.Count == 0) { error = "pişmiş veri boş (" + DataPath + ")"; return null; }
        return list;
    }

    /// Noktaları dosyaya yazar ve geri okuyup doğrular. Başarısızsa false (çağıran figürleri SİLMEMELİ).
    public static bool Save(List<FloodVillagerPlacer.FriendPerson> points, out string error)
    {
        foreach (var p in points)
            if (string.IsNullOrEmpty(p.name) || p.name.IndexOf('\t') >= 0 || p.name.IndexOf('\n') >= 0 || p.name[0] == '#') { error = "figür adı dosyaya yazılamaz: '" + p.name + "'"; return false; }
        var sb = new StringBuilder();
        sb.Append("# Sel Vadisi: arkadaşın figür noktaları (FloodSliceInstaller yazar; elle düzenlenmez).\n");
        sb.Append("# Köylü yerleşiminin kaynağı: figürler sahneden silindikten sonra plan bu noktalardan çıkarılır.\n");
        sb.Append("# ad\tgrup\tx\ty\tz\tyaw (float \"R\")\n");
        foreach (var p in points)
            sb.Append(p.name).Append('\t').Append(p.group.ToString(Inv)).Append('\t').Append(R(p.position.x)).Append('\t').Append(R(p.position.y)).Append('\t')
              .Append(R(p.position.z)).Append('\t').Append(R(p.yawDeg)).Append('\n');
        File.WriteAllText(DataPath, sb.ToString(), new UTF8Encoding(false));
        AssetDatabase.ImportAsset(DataPath);
        var back = Load(out error);
        if (back == null) return false;
        error = Compare(points, back, 0f, 0f);
        return error == null;
    }

    /// İki nokta listesi aynı mı (sıra, ad, grup; konum ve yön toleransla). Aynıysa null, değilse kısa açıklama.
    public static string Compare(List<FloodVillagerPlacer.FriendPerson> fresh, List<FloodVillagerPlacer.FriendPerson> baked)
    {
        return Compare(fresh, baked, PosTolerance, YawTolerance);
    }

    private static string Compare(List<FloodVillagerPlacer.FriendPerson> a, List<FloodVillagerPlacer.FriendPerson> b, float posTol, float yawTol)
    {
        if (a.Count != b.Count) return "nokta sayısı " + a.Count + " ≠ pişmiş " + b.Count;
        int diff = 0; string first = null; float maxPos = 0f, maxYaw = 0f;
        for (int i = 0; i < a.Count; i++)
        {
            float dp = Vector3.Distance(a[i].position, b[i].position), dy = Mathf.Abs(Mathf.DeltaAngle(a[i].yawDeg, b[i].yawDeg));
            bool same = a[i].name == b[i].name && a[i].group == b[i].group && dp <= posTol && dy <= yawTol;
            if (same) continue;
            diff++;
            maxPos = Mathf.Max(maxPos, dp); maxYaw = Mathf.Max(maxYaw, dy);
            if (first == null)
                first = "#" + i + " '" + a[i].name + "' / '" + b[i].name + "', grup " + a[i].group + " / " + b[i].group + ", Δkonum " + dp.ToString("F4", Inv) + " m, Δyön " + dy.ToString("F3", Inv) + "°";
        }
        if (diff == 0) return null;
        return diff + " / " + a.Count + " nokta farklı (en büyük Δkonum " + maxPos.ToString("F4", Inv) + " m, Δyön " + maxYaw.ToString("F3", Inv) + "°; ilk: " + first + ")";
    }

    /// YALNIZ DOĞRULAMALAR İÇİN: figürleri silinmiş sahnede "figürlü" ön koşulu (kurulumun başarısızlık yolu, telsiz yolu) kurmak üzere
    /// pişmiş noktalardan görünmez bir dublör kök üretir: sözleşmedeki adı taşıyan kök + KAPALI PeopleAnimator (Update çalışmaz) +
    /// her nokta için özgün adlı boş kök. Mesh, kemik, Renderer yoktur. Oyuna girmez; çağıran sahneyi asıl yoluna kaydetmemelidir.
    public static GameObject CreateStandIn(Scene scene, List<FloodVillagerPlacer.FriendPerson> points)
    {
        var root = new GameObject(FloodSliceLayout.FriendPeopleRootName);
        if (root.scene != scene) SceneManager.MoveGameObjectToScene(root, scene);
        var anim = root.AddComponent<PeopleAnimator>();
        anim.enabled = false;
        foreach (var p in points)
        {
            var t = new GameObject(p.name).transform;
            t.SetParent(root.transform, false);
            t.SetPositionAndRotation(p.position, Quaternion.Euler(0f, p.yawDeg, 0f));
            anim.people.Add(new Person { root = t, group = p.group, partner = -1 });
        }
        return root;
    }

    private static string R(float v) { return v.ToString("R", Inv); }
}
