// Elde taşınan prop'ların (Assets/Models/Props/<Asset>/) import doğrulaması.
// Meta'sında bounds_min_m / bounds_max_m olan her prop için: import ayarları, Blender sınırlarının Unity'ye
// doğru dönüşmesi (Blender (x,y,z) -> Unity (-x,z,-y)), Grip_* boşlarının konumu ve materyal sayısı.
// Batchmode: bash unity-kos.sh <proje> PropImportVerify.Run <log>
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

public static class PropImportVerify
{
    const string Root = "Assets/Models/Props";
    const float Tol = 0.002f; // 2 mm

    static int fails;

    [MenuItem("Rescue Team/Doğrula/Prop Import")]
    public static void Run()
    {
        fails = 0;
        int checkedProps = 0;
        foreach (var dir in Directory.GetDirectories(Root))
        {
            foreach (var metaPath in Directory.GetFiles(dir, "*_meta.json"))
            {
                string json = File.ReadAllText(metaPath);
                var min = ReadVec(json, "bounds_min_m");
                var max = ReadVec(json, "bounds_max_m");
                var file = Regex.Match(json, "\"file\"\\s*:\\s*\"([^\"]+)\"");
                if (min == null || max == null || !file.Success) continue; // eski biçimli meta: kapsam dışı
                checkedProps++;
                CheckProp(dir.Replace('\\', '/') + "/" + file.Groups[1].Value, json, min.Value, max.Value);
            }
        }
        Check(checkedProps > 0, "Doğrulanacak prop bulundu: " + checkedProps);
        Debug.Log(fails == 0 ? "VERIFY OK: PropImportVerify" : "VERIFY FAILED: PropImportVerify (" + fails + ")");
        if (Application.isBatchMode) EditorApplication.Exit(fails == 0 ? 0 : 1);
    }

    static void CheckProp(string fbxPath, string json, Vector3 bMin, Vector3 bMax)
    {
        string name = Path.GetFileNameWithoutExtension(fbxPath);
        var importer = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
        if (!Check(importer != null, name + ": FBX bulundu")) return;
        Check(Mathf.Approximately(importer.globalScale, 1f) && importer.useFileScale, name + ": ölçek 1, dosya ölçeği açık");
        Check(!importer.bakeAxisConversion, name + ": Bake Axis Conversion kapalı");

        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
        // Prefab kendi kök dönüşüyle örneklenir: Bake Axis kapalıyken FBX kökü (-90,0,0) taşır; identity bunu siler
        var go = (GameObject)Object.Instantiate(prefab);
        go.transform.position = Vector3.zero;
        try
        {
            var renderers = go.GetComponentsInChildren<Renderer>();
            if (!Check(renderers.Length > 0, name + ": renderer var")) return;
            var b = renderers[0].bounds;
            foreach (var r in renderers.Skip(1)) b.Encapsulate(r.bounds);
            // Blender -> Unity: (x,y,z) -> (-x, z, -y)
            var uMin = new Vector3(-bMax.x, bMin.z, -bMax.y);
            var uMax = new Vector3(-bMin.x, bMax.z, -bMin.y);
            Check(Near(b.min, uMin) && Near(b.max, uMax),
                $"{name}: sınırlar meta ile uyumlu (Unity {b.min:F3}..{b.max:F3}, beklenen {uMin:F3}..{uMax:F3})");

            foreach (Match g in Regex.Matches(json, "\"(Grip_\\w+)\"\\s*:\\s*\\{\\s*\"position_m\"\\s*:\\s*\\[([^\\]]+)\\]"))
            {
                var p = ParseVec(g.Groups[2].Value);
                var t = go.GetComponentsInChildren<Transform>().FirstOrDefault(x => x.name == g.Groups[1].Value);
                if (!Check(t != null, $"{name}: {g.Groups[1].Value} boşu var")) continue;
                var expected = new Vector3(-p.x, p.z, -p.y);
                Check(Near(t.position, expected), $"{name}: {g.Groups[1].Value} konumu {t.position:F3}, beklenen {expected:F3}");
            }

            // Materyal anahtarları ("M_...": ...) meta'nın neresinde olursa olsun benzersiz sayılır (iç içe biçim de var)
            var matKeys = Regex.Matches(json, "\"(M_\\w+)\"\\s*:").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();
            if (matKeys.Count > 0)
            {
                int expectedMats = matKeys.Count;
                int mats = renderers.SelectMany(r => r.sharedMaterials).Where(m => m != null).Select(m => m.name).Distinct().Count();
                Check(mats == expectedMats, $"{name}: materyal sayısı {mats} = meta {expectedMats}");
            }
        }
        finally { Object.DestroyImmediate(go); }
    }

    static bool Near(Vector3 a, Vector3 b) => (a - b).sqrMagnitude <= Tol * Tol * 3f;

    static Vector3? ReadVec(string json, string key)
    {
        var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\\[([^\\]]+)\\]");
        return m.Success ? ParseVec(m.Groups[1].Value) : (Vector3?)null;
    }

    static Vector3 ParseVec(string s)
    {
        var v = s.Split(',').Select(x => float.Parse(x.Trim(), CultureInfo.InvariantCulture)).ToArray();
        return new Vector3(v[0], v[1], v[2]);
    }

    static bool Check(bool ok, string label)
    {
        Debug.Log((ok ? "[OK] " : "[FAIL] ") + label);
        if (!ok) fails++;
        return ok;
    }
}
