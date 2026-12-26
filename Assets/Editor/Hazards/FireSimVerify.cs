// Yangın simülasyonu ve alev/duman görünümü doğrulaması (sahnesiz, kısa).
// Batchmode: bash unity-kos.sh <proje> FireSimVerify.Run <log>        → testler + önizleme
//            bash unity-kos.sh <proje> FireSimVerify.Preview <log>    → yalnız önizleme PNG'leri
using System;
using System.IO;
using System.Linq;
using RescueHazards;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

public static class FireSimVerify
{
    const string PreviewRoom = "C:/tmp/yangin_efekt.png";
    const string PreviewFacade = "C:/tmp/yangin_efekt_cephe.png";

    static int fails;

    [MenuItem("Rescue Team/Doğrula/Yangın Simülasyonu")]
    public static void Run()
    {
        fails = 0;
        Guard("Simülasyon", SimChecks);
        Guard("Bina grafı", GraphChecks);
        Guard("Koşucu ve duman", RunnerChecks);
        Guard("Görünüm", ViewChecks);
        if (Application.isBatchMode) Guard("Önizleme", RenderPreviews);
        Finish("FireSimVerify");
    }

    [MenuItem("Rescue Team/Doğrula/Yangın Efekti Önizleme")]
    public static void Preview()
    {
        fails = 0;
        if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Guard("Önizleme", RenderPreviews);
        Finish("FireSimVerify.Preview");
    }

    static void Finish(string name)
    {
        Debug.Log(fails == 0 ? "VERIFY OK: " + name : "VERIFY FAILED: " + name + " (" + fails + ")");
        if (Application.isBatchMode) EditorApplication.Exit(fails == 0 ? 0 : 1);
    }

    static void Guard(string label, Action body)
    {
        try { body(); }
        catch (Exception e) { Check(false, label + ": " + e); }
    }

    // ---- Simülasyon ----

    static FireGraph Pair(FireEdgeKind kind)
    {
        var g = new FireGraph();
        g.AddNode("a", "A_Salon");
        g.AddNode("b", "B_Salon", kind == FireEdgeKind.Stairwell || kind == FireEdgeKind.Ceiling ? 1 : 0);
        g.AddEdge(0, 1, kind, kind == FireEdgeKind.Door ? "door" : null);
        return g;
    }

    // b düğümünün tutuşma anı (sn); süre dolarsa sonsuz
    static float SpreadTime(FireEdgeKind kind, bool open, int seed)
    {
        var sim = new FireSim(Pair(kind), new FireSettings(), seed);
        if (kind == FireEdgeKind.Door) sim.SetDoorOpen("door", open);
        sim.Ignite(0);
        return RunUntil(sim, 1200f, () => sim.State(1) == FireState.Burning);
    }

    static float RunUntil(FireSim sim, float limit, Func<bool> done)
    {
        while (sim.Time < limit)
        {
            sim.Step();
            if (done()) return sim.Time;
        }
        return float.PositiveInfinity;
    }

    static void SimChecks()
    {
        float minRatio = float.PositiveInfinity, openMin = float.PositiveInfinity, openMax = 0f, closedMin = float.PositiveInfinity;
        int closedSpread = 0;
        for (int seed = 1; seed <= 20; seed++)
        {
            float open = SpreadTime(FireEdgeKind.Door, true, seed), closed = SpreadTime(FireEdgeKind.Door, false, seed);
            openMin = Mathf.Min(openMin, open);
            openMax = Mathf.Max(openMax, open);
            closedMin = Mathf.Min(closedMin, closed);
            minRatio = Mathf.Min(minRatio, closed / open);
            if (!float.IsInfinity(closed)) closedSpread++;
        }
        Check(openMin >= 20f && openMax <= 70f, $"açık kapıdan yayılma {openMin:F0}-{openMax:F0} sn (20 tohum)");
        Check(minRatio >= 4f, $"kapalı kapı açıktan en az 4 kat yavaş (en küçük oran {minRatio:F1}, en hızlı kapalı {closedMin:F0} sn)");
        Check(closedSpread >= 10, "kapalı kapı yangını sonsuza dek durdurmuyor: " + closedSpread + "/20 tohumda geçti");
        float up = SpreadTime(FireEdgeKind.Stairwell, true, 1), ceiling = SpreadTime(FireEdgeKind.Ceiling, true, 1);
        Check(up < ceiling && !float.IsInfinity(ceiling), $"merdiven tavandan hızlı ({up:F0} sn / {ceiling:F0} sn)");

        // Islak düğüm: sürekli ıslatılırsa yanan komşuya rağmen tutuşmaz, aynı sürede kuru olan tutuşur
        var wet = new FireSim(Pair(FireEdgeKind.Opening), new FireSettings(), 3);
        wet.Ignite(0);
        bool wetBurned = false;
        for (int i = 0; i < 480; i++)
        {
            wet.Suppress(1, 0.1f);
            wet.Step();
            wetBurned |= wet.State(1) == FireState.Burning;
        }
        Check(!wetBurned && wet.Wet(1) >= wet.Settings.wetBlocksIgnition, $"ıslak düğüm 120 sn tutuşmadı (ıslaklık {wet.Wet(1):F2})");
        // Isısı eşiğin üstünde olsa bile ıslaklık tek başına engeller
        var hotSettings = new FireSettings { heatPerDose = 0f };
        var hotWet = new FireSim(Pair(FireEdgeKind.Opening), hotSettings, 3);
        hotWet.Ignite(0);
        RunUntil(hotWet, 25f, () => false);
        for (int i = 0; i < 1000 && hotWet.State(1) != FireState.Burning; i++)
        {
            if (hotWet.Wet(1) < 0.3f) hotWet.Suppress(1, 1f);
            hotWet.Step();
        }
        Check(hotWet.State(1) == FireState.Cold && hotWet.Heat(1) > 70f, $"ısı {hotWet.Heat(1):F0} iken de ıslaklık tutuşmayı engelliyor");

        // Söndürme: tam yanan oda, saniyede 1 doz
        var ext = new FireSim(Pair(FireEdgeKind.Opening), new FireSettings(), 5);
        ext.Ignite(0);
        RunUntil(ext, 15f, () => false);
        float burnBefore = ext.Burn(0), began = ext.Time;
        while (ext.State(0) == FireState.Burning && ext.Time - began < 60f)
        {
            ext.Suppress(0, FireSettings.StepSeconds);
            ext.Step();
        }
        float took = ext.Time - began;
        Check(burnBefore > 0.9f && ext.State(0) == FireState.Smoldering && ext.Burn(0) == 0f && ext.Wet(0) > 0.4f && took >= 3f && took <= 10f,
            $"tam yanan oda söndü: {took:F1} sn, ıslaklık {ext.Wet(0):F2}");
        // Komşu yanmıyorken kendiliğinden alevlenmez
        if (ext.State(1) == FireState.Burning) { ext.Suppress(1, 20f); ext.Step(); }
        Check(float.IsInfinity(RunUntil(ext, ext.Time + 300f, () => ext.Burn(0) > 0f)), "komşusu yanmayan sönmüş oda 300 sn sönük kaldı");

        // Yeniden alevlenme: iki oda yanar, biri söndürülür, komşusu yanmaya devam eder
        var re = new FireSim(Pair(FireEdgeKind.Opening), new FireSettings(), 7);
        re.Ignite(0);
        re.Ignite(1);
        re.Step();
        re.Suppress(1, 6f);
        re.Step();
        bool wasOut = re.State(1) == FireState.Smoldering;
        float again = RunUntil(re, 300f, () => re.State(1) == FireState.Burning);
        Check(wasOut && again > 10f && !float.IsInfinity(again), $"yanan komşu yeniden alevlendirdi ({again:F0} sn)");

        // Bozuk doz sayıları bozmaz
        re.Suppress(1, float.NaN);
        re.Suppress(1, -5f);
        Check(!float.IsNaN(re.Heat(1)) && re.Heat(1) > 0f, "NaN ve eksi doz yok sayılıyor");
    }

    // ---- Bina ----

    internal static string MarkersJson()
    {
        // Asset henüz projeye alınmadıysa sanat worktree'sindeki aynı dosya okunur
        string[] paths =
        {
            "Assets/Models/Environment/YanginApartman/markers.json",
            "C:/Users/W11/Projects/RescueTeam/.claude/worktrees/cool-hermann-3248fc/Export/YanginApartman/markers.json"
        };
        string path = paths.FirstOrDefault(File.Exists);
        if (path == null) throw new FileNotFoundException("YanginApartman/markers.json bulunamadı");
        Debug.Log("markers.json: " + path);
        return File.ReadAllText(path);
    }

    static void GraphChecks()
    {
        string json = MarkersJson();
        var g = FireGraph.FromMarkers(json);
        Check(g.Nodes.Count == 21, "21 düğüm: " + g.Nodes.Count);
        Check(g.IsConnected(), "graf bağlı (" + g.Edges.Count + " kenar)");
        Check(g.Edges.Count(e => e.Kind == FireEdgeKind.Door) == 10 && g.Edges.Count(e => e.Kind == FireEdgeKind.Stairwell) == 2,
            "10 kapı, 2 merdiven kenarı; tavan kenarı " + g.Edges.Count(e => e.Kind == FireEdgeKind.Ceiling));
        int start = g.IndexOf(g.StartNodeId);
        Check(start >= 0 && (g.Nodes[start].Position - new Vector3(-4f, 6.4f, -2.5f)).magnitude < 0.001f, "başlangıç düğümü Unity ekseninde: " + g.StartNodeId);

        var a = new FireSim(g, new FireSettings(), 42, true);
        var b = new FireSim(FireGraph.FromMarkers(json), new FireSettings(), 42, true);
        var other = new FireSim(g, new FireSettings(), 43, true);
        foreach (var s in new[] { a, b, other }) s.Ignite(start);
        bool same = true, differs = false, finite = true, spreads = false, smokeUp = false;
        int maxBurning = 0;
        for (int step = 0; step < 4 * 60 * 20; step++) // 20 dk
        {
            foreach (var s in new[] { a, b, other })
            {
                if (step == 400) s.SetDoorOpen("Door_F2_B_Salon", false);
                if (step > 200 && step < 230) s.Suppress(start, 0.25f);
                s.Step();
            }
            int burning = 0;
            for (int i = 0; i < a.Count; i++)
            {
                same &= a.Heat(i) == b.Heat(i) && a.Smoke(i) == b.Smoke(i) && a.State(i) == b.State(i) && a.Fuel(i) == b.Fuel(i) && a.Wet(i) == b.Wet(i);
                differs |= a.State(i) != other.State(i);
                finite &= a.Heat(i) >= 0f && a.Heat(i) <= 100f && a.Smoke(i) >= 0f && a.Smoke(i) <= 1f && a.Fuel(i) >= 0f && a.Wet(i) >= 0f && a.Wet(i) <= 1f;
                if (a.State(i) == FireState.Burning) burning++;
            }
            maxBurning = Mathf.Max(maxBurning, burning);
        }
        spreads = maxBurning >= 5;
        Check(same, "aynı tohum aynı sonuç (4800 adım, bit bit)");
        Check(differs, "farklı tohum farklı gidiş");
        Check(finite, "NaN yok, bütün değerler sınır içinde");
        Check(spreads, "yangın yayılıyor: aynı anda en çok " + maxBurning + " oda yandı");

        // Duman alttan üste çıkar, üstten alta hemen hemen inmez
        var rise = new FireSim(g, new FireSettings(), 1);
        rise.Ignite(g.IndexOf("FireNode_05"));
        RunUntil(rise, 60f, () => false);
        smokeUp = rise.Smoke(g.IndexOf("FireNode_13")) > 0.1f;
        var sink = new FireSim(g, new FireSettings(), 1);
        sink.Ignite(g.IndexOf("FireNode_21"));
        RunUntil(sink, 60f, () => false);
        Check(smokeUp && rise.Smoke(g.IndexOf("FireNode_13")) > 3f * sink.Smoke(g.IndexOf("FireNode_13")),
            $"duman merdivende yukarı gidiyor (yukarı {rise.Smoke(g.IndexOf("FireNode_13")):F2}, aşağı {sink.Smoke(g.IndexOf("FireNode_13")):F2})");
        Check(!a.SetDoorOpen("Door_F0_Exit", true), "yangını ilgilendirmeyen kapı false döndürüyor");
    }

    static void RunnerChecks()
    {
        var root = new GameObject("FireVerify_Root");
        try
        {
            // Dönük kök ve FBX boşu gibi dönmüş hazır çocuk: ikisi de alevi yatırmamalı
            root.transform.SetPositionAndRotation(new Vector3(30f, 2f, -10f), Quaternion.Euler(0f, 90f, 0f));
            var existing = new GameObject("FireNode_16").transform;
            existing.SetParent(root.transform, false);
            existing.localPosition = new Vector3(-4f, 6.4f, -2.5f);
            existing.localRotation = Quaternion.Euler(-90f, 0f, 0f);
            existing.localScale = Vector3.one * 100f;
            var runner = root.AddComponent<FireSimRunner>();
            runner.markers = new TextAsset(MarkersJson());
            runner.Initialize();

            Check(runner.Views.Count == 21 && runner.Targets.Count == 21 && runner.Views[15].NodeId == "FireNode_16", "koşucu 21 görünüm ve 21 söndürme hedefi kurdu");
            var view = existing.GetComponentInChildren<FireNodeView>();
            Check(view != null && Vector3.Angle(view.transform.up, Vector3.up) < 0.1f && (view.transform.lossyScale - Vector3.one).magnitude < 0.01f, "hazır çocuk kullanıldı, görünüm dik ve 1:1");
            Check(root.GetComponentsInChildren<FireNodeView>().Length == 21 + 19, "19 cephe açıklığı (15 pencere, 4 balkon kapısı) kuruldu");
            Check(root.GetComponentsInChildren<Collider>().Length == 0, "collider eklenmedi");

            Vector3 Head(float h) => existing.position + new Vector3(1f, h, 1f);
            for (int i = 0; i < 60; i++) runner.Sim.Step(); // 15 sn: duman ~0,7
            bool standing = runner.Smoke.Sample(Head(1.5f), out var kind, out float dps);
            bool crouched = runner.Smoke.Sample(Head(1.02f), out _, out _);
            bool outside = runner.Smoke.Sample(existing.position + Vector3.right * 40f + Vector3.up * 1.5f, out _, out _);
            Check(standing && kind == EnvDamage.Smoke && dps > 0f, $"ayakta duman hasarı {dps:F1}/sn (duman {runner.Sim.Smoke(15):F2})");
            Check(!crouched && !outside, "eğilen oyuncu ve dışarısı güvende");

            // Alev teması: ayakta (baş ~1,38 m) ve eğik (~0,9 m) yanar, 2 m ötede ve alt/üst katta yanmaz
            Vector3 At(float x, float h) => existing.position + new Vector3(x, h, 0f);
            float Burned(Vector3 head) => runner.Flames.Sample(head, out var k, out float rate) && k == EnvDamage.Fire ? rate : 0f;
            float full = runner.Sim.Settings.flameDamagePerSecond * runner.Sim.Burn(15);
            Check(full > 20f && Mathf.Approximately(Burned(At(0f, 1.38f)), full) && Mathf.Approximately(Burned(At(0.9f, 0.9f)), full),
                $"alevin içinde ayakta ve eğik hasar {Burned(At(0f, 1.38f)):F1}/sn (alev {runner.Sim.Burn(15):F2})");
            Check(Burned(At(1.1f, 1.38f)) == 0f && Burned(At(2f, 1.38f)) == 0f, "1,1 m ve 2 m ötede alev hasarı yok");
            Check(Burned(At(0f, 1.38f - 3.2f)) == 0f && Burned(At(0f, 1.38f + 3.2f)) == 0f, "alt ve üst katta alev hasarı yok");
            Check(root.GetComponentsInChildren<IHazardVolume>(true).Count(v => ReferenceEquals(v, runner.Flames)) == 1, "HazardRegistrar'ın taramasında alev hacmi bulunuyor");

            var target = existing.GetComponent<FireNodeTarget>();
            bool burningBefore = target.IsBurning;
            target.Suppress(10f);
            runner.Sim.Step();
            Check(burningBefore && !target.IsBurning, "ISuppressible düğümü söndürdü");
            Check(Burned(At(0f, 1.38f)) == 0f, "sönünce alev hasarı 0");
            runner.Sim.Ignite(15);
            Check(Burned(At(0f, 1.38f)) > 0f && Burned(At(0f, 1.38f)) < full, $"yeni tutuşan küçük alev daha az yakar ({Burned(At(0f, 1.38f)):F1}/sn)");
        }
        finally { Object.DestroyImmediate(root); }
    }

    // ---- Görünüm ----

    static void ViewChecks()
    {
        foreach (var mesh in new[] { FireVisualAssets.FlameMesh, FireVisualAssets.SmokeMesh })
            Check(mesh.GetVertexAttributeFormat(VertexAttribute.Color) == VertexAttributeFormat.UNorm8, mesh.name + ": köşe rengi UNorm8 (ParticleSystem'in okuduğu biçim)");
        foreach (bool facade in new[] { false, true })
        {
            string tag = facade ? "cephe" : "oda";
            var go = new GameObject("FireVerify_View");
            try
            {
                var view = go.AddComponent<FireNodeView>();
                if (facade) view.ConfigureFacade("t"); else view.ConfigureRoom("t", new Vector3(4.5f, 2.95f, 4.4f), Vector3.zero);
                view.Apply(0f, 0f);
                view.Simulate(3f, true);
                Check(view.ParticleCount == 0 && !view.LightOn, tag + ": burn 0 → parçacık ve ışık yok");
                view.Apply(1f, 1f);
                view.Simulate(3f, true);
                int full = view.ParticleCount;
                Check(full > 10 && view.LightOn, tag + ": burn 1 → " + full + " parçacık, ışık açık");
                foreach (var r in go.GetComponentsInChildren<ParticleSystemRenderer>())
                    Check(r.enabled && r.sharedMaterial != null && FireVisualAssets.IsCurrent(r.sharedMaterial) && r.sharedMaterial.shader.isSupported,
                        tag + ": " + r.name + " shader " + (r.sharedMaterial != null ? r.sharedMaterial.shader.name : "YOK"));
                view.Apply(0f, 0f);
                view.Simulate(10f, false);
                Check(view.ParticleCount == 0 && !view.LightOn, tag + ": sönünce tamamen kapandı");
            }
            finally { Object.DestroyImmediate(go); }
        }
    }

    // ---- Önizleme ----

    static void RenderPreviews()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.34f, 0.33f, 0.36f);
        var sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.intensity = 0.7f;
        sun.color = Color.white; // nötr: duman tonu ölçülebilsin
        sun.transform.rotation = Quaternion.Euler(45f, 160f, 0f);

        // Önü açık kutu oda + 1,5 m'lik oyuncu ölçüsü
        var size = new Vector3(4.5f, 2.95f, 4.4f);
        var room = new GameObject("Room").transform;
        Box(room, new Vector3(0f, -0.1f, 0f), new Vector3(size.x, 0.2f, size.z), new Color(0.55f, 0.36f, 0.22f));
        Box(room, new Vector3(0f, size.y + 0.1f, 0f), new Vector3(size.x, 0.2f, size.z), new Color(0.8f, 0.76f, 0.68f));
        Box(room, new Vector3(0f, size.y * 0.5f, -size.z * 0.5f), new Vector3(size.x, size.y, 0.15f), new Color(0.86f, 0.72f, 0.52f));
        Box(room, new Vector3(-size.x * 0.5f, size.y * 0.5f, 0f), new Vector3(0.15f, size.y, size.z), new Color(0.86f, 0.72f, 0.52f));
        Box(room, new Vector3(size.x * 0.5f, size.y * 0.5f, 0f), new Vector3(0.15f, size.y, size.z), new Color(0.86f, 0.72f, 0.52f));
        Box(room, new Vector3(1.75f, 0.75f, 1f), new Vector3(0.45f, 1.5f, 0.35f), new Color(0.15f, 0.35f, 0.75f));

        var view = new GameObject("View").AddComponent<FireNodeView>();
        view.ConfigureRoom("FireNode_16", size, Vector3.zero);
        foreach (var (burn, smoke, file) in new[]
        {
            (1f, 1f, PreviewRoom), (1f, 0.45f, PreviewRoom.Replace(".png", "_duman045.png")), (0.35f, 0.15f, PreviewRoom.Replace(".png", "_kucuk.png"))
        })
        {
            view.Apply(burn, smoke);
            view.Simulate(6f, true);
            ShootAndCheck(file, view, room.gameObject, new Vector3(0.6f, 1.75f, 6.6f), new Vector3(0f, 1.35f, 0f), 45f);
        }
        Object.DestroyImmediate(view.gameObject);
        Object.DestroyImmediate(room.gameObject);

        // Cephe: penceresi olan duvar, sokaktan bakış
        var wall = new GameObject("Wall").transform;
        Box(wall, new Vector3(0f, 0f, -0.2f), new Vector3(9f, 9f, 0.2f), new Color(0.82f, 0.5f, 0.36f));
        Box(wall, new Vector3(0f, 0.65f, -0.08f), new Vector3(1.2f, 1.3f, 0.05f), new Color(0.08f, 0.06f, 0.06f));
        var facade = new GameObject("Facade").AddComponent<FireNodeView>();
        facade.ConfigureFacade("VisualFlame_03");
        facade.Apply(1f, 1f);
        facade.Simulate(8f, true);
        ShootAndCheck(PreviewFacade, facade, wall.gameObject, new Vector3(4f, -2f, 13f), new Vector3(0f, 2.6f, 0f), 48f);
    }

    internal static void Box(Transform parent, Vector3 position, Vector3 scale, Color color)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = scale;
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        m.SetColor("_BaseColor", color);
        m.SetFloat("_Smoothness", 0.1f);
        go.GetComponent<Renderer>().sharedMaterial = m;
    }

    // Önizlemeyi yazar ve renkleri ölçer. Alev ve duman bölgeleri ayrı ayrı, siyah önünde çizilerek bulunur;
    // alev rengi asıl PNG'nin o bölgesinden, dumanın kendi tonu turuncu ışık kapalıyken okunur.
    static void ShootAndCheck(string file, FireNodeView view, GameObject scenery, Vector3 position, Vector3 look, float fov)
    {
        var image = Shoot(file, position, look, fov);
        var renderers = view.GetComponentsInChildren<ParticleSystemRenderer>();
        var glow = view.GetComponentInChildren<Light>();
        scenery.SetActive(false);
        glow.enabled = false;
        Color32[] Only(params string[] names)
        {
            foreach (var r in renderers) r.enabled = names.Contains(r.name);
            return Shoot(null, position, look, fov);
        }
        var flameOnly = Only("Flames");
        var smokeOnly = Only("Plume", "SmokeLayer");
        foreach (var r in renderers) r.enabled = true;
        glow.enabled = true;
        scenery.SetActive(true);

        double fr = 0, fg = 0, fb = 0, saturation = 0, sr = 0;
        int flame = 0, smoke = 0, blue = 0, colorful = 0;
        for (int i = 0; i < image.Length; i++)
        {
            bool isSmoke = Lit(smokeOnly[i]);
            if (Lit(flameOnly[i]) && !isSmoke)
            {
                var c = image[i];
                fr += c.r; fg += c.g; fb += c.b;
                flame++;
                if (c.b > c.g || c.b > c.r) blue++;
            }
            if (!isSmoke) continue;
            var s = smokeOnly[i];
            float max = Mathf.Max(s.r, Mathf.Max(s.g, s.b)), sat = (max - Mathf.Min(s.r, Mathf.Min(s.g, s.b))) / max;
            saturation += sat;
            sr += max;
            smoke++;
            if (sat > 0.3f) colorful++; // ortalama gri olsa bile alacalı üçgenler burada yakalanır
        }
        string name = Path.GetFileName(file);
        if (!Check(flame > 300 && smoke > 300, $"{name}: alev {flame}, duman {smoke} piksel")) return;
        fr /= flame; fg /= flame; fb /= flame;
        Check(fr > 200 && fr > fg * 1.15 && fg > fb * 1.3 && blue < flame * 0.02, $"{name}: alev turuncu-sarı, ortalama RGB {fr:F0},{fg:F0},{fb:F0}, mavimsi piksel %{100f * blue / flame:F1}");
        Check(saturation / smoke < 0.15 && colorful < smoke * 0.02 && sr / smoke < 150, $"{name}: duman koyu gri, doygunluk {saturation / smoke:F2}, parlaklık {sr / smoke:F0}, renkli piksel %{100f * colorful / smoke:F1}");
    }

    static bool Lit(Color32 c) => c.r > 16 || c.g > 16 || c.b > 16;

    // file null ise siyah önünde çizer ve dosya yazmaz
    internal static Color32[] Shoot(string file, Vector3 position, Vector3 look, float fov)
    {
        const int w = 1280, h = 720;
        var go = new GameObject("PreviewCam");
        var cam = go.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = file == null ? Color.black : new Color(0.93f, 0.74f, 0.52f);
        cam.fieldOfView = fov;
        cam.nearClipPlane = 0.05f;
        go.transform.position = position;
        go.transform.LookAt(look);
        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
        cam.targetTexture = rt;
        cam.Render(); // ısınma: yeni materyallerin renkleri ilk karede henüz yüklenmemiş olabiliyor
        cam.Render();
        var previous = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        RenderTexture.active = previous;
        var pixels = tex.GetPixels32();
        if (file != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllBytes(file, tex.EncodeToPNG());
        }
        cam.targetTexture = null;
        Object.DestroyImmediate(rt);
        Object.DestroyImmediate(tex);
        Object.DestroyImmediate(go);
        return pixels;
    }

    static bool Check(bool ok, string label)
    {
        Debug.Log((ok ? "[OK] " : "[FAIL] ") + label);
        if (!ok) fails++;
        return ok;
    }
}
