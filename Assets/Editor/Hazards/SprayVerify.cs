// Püskürtme konisi ve yangın söndürücü doğrulaması (geçici sahne, Play yok).
// Batchmode: bash unity-kos.sh <proje> SprayVerify.Run <log>   → testler + C:/tmp/spray_onizleme.png
using System;
using System.Collections.Generic;
using System.Linq;
using RescueHazards;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

public static class SprayVerify
{
    const string ModelPath = "Assets/Models/Props/FireExtinguisher/SM_FireExtinguisher.fbx";
    const string PreviewPath = "C:/tmp/spray_onizleme.png";
    const float Dt = 0.02f;

    static int fails;

    sealed class FakeTarget : ISuppressible
    {
        public Vector3 Position;
        public float Dose;
        public Vector3 Center => Position;
        public void Suppress(float dose) => Dose += dose;
    }

    [MenuItem("Rescue Team/Doğrula/Yangın Söndürücü")]
    public static void Run()
    {
        fails = 0;
        if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Guard("Koni", ConeChecks);
        Guard("Tüp doluluğu", TankChecks);
        Guard("Gerçek yangın", FireChecks);
        Guard("Elde tutma", HoldChecks);
        Guard("Önizleme", RenderPreview);
        Debug.Log(fails == 0 ? "VERIFY OK: SprayVerify" : "VERIFY FAILED: SprayVerify (" + fails + ")");
        if (Application.isBatchMode) EditorApplication.Exit(fails == 0 ? 0 : 1);
    }

    static void Guard(string label, Action body)
    {
        ResetScene();
        try { body(); }
        catch (Exception e) { Check(false, label + ": " + e); }
    }

    // ---- Saf hesap ----

    static void ConeChecks()
    {
        var s = new SpraySettings();
        float W(float x, float y, float z) => SprayCone.Weight(s, Vector3.zero, Vector3.forward, new Vector3(x, y, z));
        float edge = 3f * Mathf.Tan(15f * Mathf.Deg2Rad) + s.targetRadius;
        Check(W(0, 0, 3f) == 1f && W(0, 0, 3.99f) > 0f && W(0, 0, 4.01f) == 0f, "menzil 4 m");
        Check(W(edge - 0.02f, 0, 3f) > 0f && W(edge + 0.02f, 0, 3f) == 0f && W(0, -edge - 0.02f, 3f) == 0f, $"yarım açı 15° (3 m'de kenar {edge:F2} m)");
        Check(W(0, 0, -0.2f) == 0f, "arkadaki hedef doz almaz");

        var hits = new List<SprayHit>();
        var middle = new FakeTarget { Position = new Vector3(0, 0, 2) };
        var left = new FakeTarget { Position = new Vector3(-0.5f, 0, 2.5f) };
        var right = new FakeTarget { Position = new Vector3(0.5f, 0, 2.5f) };
        var outside = new FakeTarget { Position = new Vector3(3, 0, 1) };
        var targets = new ISuppressible[] { left, middle, right, outside };
        SprayCone.Distribute(s, Vector3.zero, Vector3.forward, 1f, targets, (a, b) => false, hits);
        float DoseOf(ISuppressible t) => hits.Where(h => h.Target == t).Sum(h => h.Dose);
        Check(hits.Count == 3 && Mathf.Abs(hits.Sum(h => h.Dose) - 1f) < 1e-5f, $"doz 3 hedefe paylaştı, toplam {hits.Sum(h => h.Dose):F3}");
        Check(Mathf.Abs(DoseOf(left) - DoseOf(right)) < 1e-5f && DoseOf(middle) > DoseOf(left), "eş uzaklık eş pay, ortadaki daha çok");
        SprayCone.Distribute(s, Vector3.zero, Vector3.forward, 1f, targets, (a, b) => b == middle.Position, hits);
        Check(hits.Count == 2 && DoseOf(middle) == 0f && Mathf.Abs(hits.Sum(h => h.Dose) - 1f) < 1e-5f, "duvarın kestiği hedef pay almıyor");
        SprayCone.Distribute(s, Vector3.zero, Vector3.forward, 1f, targets, (a, b) => true, hits);
        Check(hits.Count == 0, "hepsi kapalıysa kimse almıyor (sıfıra bölme yok)");
    }

    static void TankChecks()
    {
        // Aynı süre, farklı kare hızı: aynı tüketim
        var left = new List<int>();
        foreach (float dt in new[] { 1f / 24f, 1f / 60f, 1f / 144f })
        {
            var tank = new SprayTank(new SpraySettings());
            for (int i = 0; i < Mathf.RoundToInt(6f / dt); i++) tank.Advance(dt);
            left.Add(tank.StepsLeft);
        }
        Check(left.Max() - left.Min() <= 1 && Mathf.Abs(left[0] - 120) <= 1, "6 sn püskürtme tüpün yarısı; kare hızından bağımsız: " + string.Join("/", left));
        var taps = new SprayTank(new SpraySettings());
        int steps = 0;
        for (int i = 0; i < 100; i++) steps += taps.Advance(0.01f);
        Check(steps >= 19 && steps <= 20, "kısa basışlar da tüpten düşüyor: " + steps + " adım / 1 sn");
        Check(taps.Advance(float.NaN) == 0 && taps.Advance(-1f) == 0, "bozuk süre yok sayılıyor");
    }

    // ---- Gerçek FireSim ----

    sealed class Rig
    {
        public FireSimRunner Runner;
        public Extinguisher Tool;
        public int Node;
        public Vector3 Origin, Direction;
        float simClock;

        public FireState State => Runner.Sim.State(Node);
        public float Heat => Runner.Sim.Heat(Node);

        // Tüp ve yangını birlikte ilerletir (Play'deki sıra)
        public void Tick(bool held)
        {
            Tool.Use(held, Origin, Direction, Dt);
            simClock += Dt;
            if (simClock < FireSettings.StepSeconds - 1e-4f) return;
            simClock -= FireSettings.StepSeconds;
            Runner.Sim.Step();
        }

        // Sönene kadar geçen süre; süre dolarsa sonsuz
        public float SprayUntilOut(float limit)
        {
            for (float t = 0f; t < limit; t += Dt)
            {
                Tick(true);
                if (State != FireState.Burning) return t + Dt;
            }
            return float.PositiveInfinity;
        }
    }

    // Başlangıç odası tam yanıyor, tüp 2,5 m ötede alevin gövdesine nişanlı
    static Rig BuildRig()
    {
        var runner = new GameObject("Fire").AddComponent<FireSimRunner>();
        runner.markers = new TextAsset(FireSimVerify.MarkersJson());
        runner.Initialize();
        int node = runner.Sim.Graph.IndexOf("FireNode_16");
        for (int i = 0; i < 80; i++) runner.Sim.Step();
        Vector3 center = runner.Targets[node].Center;
        Vector3 origin = center + new Vector3(0f, 0.4f, 2.5f);
        return new Rig
        {
            Runner = runner, Tool = CreateTool(origin + Vector3.down), Node = node,
            Origin = origin, Direction = (center - origin).normalized
        };
    }

    static Extinguisher CreateTool(Vector3 position)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        var model = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        return Extinguisher.Create(model, null, position, Quaternion.identity);
    }

    static GameObject Wall(Vector3 position, bool trigger)
    {
        var wall = new GameObject("Wall");
        wall.transform.position = position;
        var box = wall.AddComponent<BoxCollider>();
        box.size = new Vector3(6f, 6f, 0.15f);
        box.isTrigger = trigger;
        Physics.SyncTransforms();
        return wall;
    }

    static void FireChecks()
    {
        var rig = BuildRig();
        Check(SuppressionTargets.All.Count == 21, "21 yangın düğümü hedef olarak kayıtlı: " + SuppressionTargets.All.Count);
        Check(rig.State == FireState.Burning && rig.Heat > 99f, "oda tam yanıyor (ısı " + rig.Heat.ToString("F0") + ")");

        // Duvar: 3 sn boyunca hiç doz geçmez; görsel de duvarda durur
        var wall = Wall(Vector3.Lerp(rig.Origin, rig.Runner.Targets[rig.Node].Center, 0.5f), false);
        float blocked = rig.SprayUntilOut(3f);
        Check(float.IsInfinity(blocked) && rig.Runner.Sim.Wet(rig.Node) == 0f && rig.Heat > 99f, "duvar arkasındaki alev doz almadı");
        Check(rig.Tool.SprayReach > 1f && rig.Tool.SprayReach < 1.5f, $"köpük duvarda duruyor ({rig.Tool.SprayReach:F2} m)");
        Object.DestroyImmediate(wall);

        // Trigger duvar sayılmaz; aynı yerden söndürür
        wall = Wall(rig.Origin + rig.Direction, true);
        rig.Tool.Refill();
        float took = rig.SprayUntilOut(10f);
        Check(took >= 2f && took <= 4f, $"tam yanan oda {took:F1} sn'de söndü (hedef ~3), tüpte kalan %{100f * rig.Tool.Fill01:F0}");
        Object.DestroyImmediate(wall);

        // Tüp 12 sn'de boşalır; boş tüp söndürmez
        rig.Tool.Refill();
        Vector3 aim = rig.Direction;
        rig.Direction = Vector3.up;
        float emptyAt = 0f;
        while (!rig.Tool.IsEmpty && emptyAt < 20f) { rig.Tick(true); emptyAt += Dt; }
        Check(Mathf.Abs(emptyAt - 12f) < 0.1f, $"tüp {emptyAt:F1} sn'de boşaldı");
        rig.Direction = aim;
        rig.Runner.Sim.Ignite(rig.Node);
        float heat = rig.Heat;
        Check(float.IsInfinity(rig.SprayUntilOut(5f)) && rig.Runner.Sim.Wet(rig.Node) == 0f && rig.Heat >= heat && !rig.Tool.IsSpraying, "boş tüp söndürmüyor, görsel kapalı");
        rig.Tool.Refill();
        rig.Tick(false);
        Check(rig.Tool.Fill01 == 1f && !rig.Tool.IsSpraying, "tuş bırakılınca tüketim yok");

        // Aynı girdi iki kez: bit bit aynı sonuç
        var results = new List<string>();
        for (int run = 0; run < 2; run++)
        {
            ResetScene();
            var r = BuildRig();
            for (int i = 0; i < 400; i++)
            {
                float angle = i * 0.01f;
                r.Direction = Quaternion.Euler(0f, Mathf.Sin(angle * 7f) * 12f, 0f) * r.Direction;
                r.Tick(i % 50 < 35);
            }
            results.Add(string.Join("|", Enumerable.Range(0, 21).Select(i => r.Runner.Sim.Heat(i).ToString("R") + "," + r.Runner.Sim.Wet(i).ToString("R") + "," + r.Runner.Sim.State(i))) + "|" + r.Tool.Fill01.ToString("R"));
        }
        Check(results[0] == results[1], "aynı girdi aynı sonuç (400 kare, 21 düğüm, bit bit)");
    }

    // Boş sahne; önceki testin hedefleri de silinir
    static void ResetScene()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        foreach (var t in SuppressionTargets.All.ToArray()) SuppressionTargets.Remove(t);
    }

    // ---- Alma, taşıma, bırakma ----

    static void HoldChecks()
    {
        FireSimVerify.Box(null, new Vector3(0f, -0.1f, 0f), new Vector3(20f, 0.2f, 20f), Color.gray);
        var player = new GameObject("Player").AddComponent<ThirdPersonPlayer>();
        var tool = CreateTool(new Vector3(0f, 0f, 0.8f));
        Physics.SyncTransforms();

        // Model ile kodda yazılı ölçü uyumlu mu
        var renderers = tool.GetComponentsInChildren<Renderer>();
        var bounds = renderers[0].bounds;
        foreach (var r in renderers) bounds.Encapsulate(r.bounds);
        var box = tool.GetComponent<BoxCollider>();
        Check((bounds.center - box.bounds.center).magnitude < 0.02f && (bounds.size - box.bounds.size).magnitude < 0.03f, $"collider modele oturuyor (model {bounds.size:F2}, kutu {box.bounds.size:F2})");
        var foamMaterial = new SerializedObject(tool.GetComponent<SprayVisual>()).FindProperty("foamMaterial").objectReferenceValue;
        Check(foamMaterial != null, "köpük materyali bileşene gömülü (shader build'e girer)");

        Check(tool.CanUse(player), "yakındaki tüp alınabilir");
        player.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
        Check(!tool.CanUse(player), "arkası dönük oyuncu alamaz");
        player.transform.rotation = Quaternion.identity;
        ((IWorldInteractable)tool).Use(player);
        Check(ReferenceEquals(player.HeldProp, tool) && tool.Holder == player && !box.enabled, "tüp ele alındı, collider kapalı");
        Check(player.HeldClass == CarryClass.Light && !tool.AllowThrow, "hafif sınıf, fırlatma kapalı");

        // CarryHandIK avucu kutunun tepesine göre verir: kulp avuca gelmeli
        Quaternion tilt = Quaternion.Euler(20f, 40f, 10f);
        Vector3 center = new Vector3(1f, 1f, 1f);
        tool.PlaceHeld(center, tilt);
        var grip = tool.GetComponentsInChildren<Transform>().First(t => t.name == "Grip_R");
        Check(Vector3.Distance(grip.position, center + tilt * Vector3.up * 0.23f) < 0.005f, "kulp (Grip_R) avuçta");

        // Taşıyan duvarın bu yanında, nişan noktası öbür yanında: söndürme geçmez
        var target = new FakeTarget { Position = new Vector3(0f, 0.8f, 2f) };
        SuppressionTargets.Add(target);
        Vector3 muzzle = new Vector3(0f, 0.8f, 0.5f);
        var wall = Wall(new Vector3(0f, 0.8f, 0.3f), false);
        for (int i = 0; i < 50; i++) tool.Use(true, muzzle, Vector3.forward, Dt);
        Check(target.Dose == 0f, "duvardan taşan tüp öbür odayı söndürmüyor");
        Object.DestroyImmediate(wall);
        for (int i = 0; i < 50; i++) tool.Use(true, muzzle, Vector3.forward, Dt);
        Check(Mathf.Abs(target.Dose - tool.settings.dosePerSecond) < 0.09f, $"duvar kalkınca 1 sn'de {target.Dose:F2} doz");

        // Duvar dibinde bırakma: tüp oyuncunun tarafında, dik ve yerde kalır
        wall = Wall(new Vector3(0f, 0.8f, 0.45f), false);
        ((IWorldInteractable)tool).Use(player);
        Check(player.HeldProp == null && tool.Holder == null && box.enabled && !tool.IsSpraying, "aynı eylemle bırakıldı");
        Check(tool.transform.position.z < 0.45f && Mathf.Abs(tool.transform.position.y) < 0.01f && tool.transform.up.y > 0.999f, "duvarın arkasına geçmedi, yerde dik: " + tool.transform.position.ToString("F2"));
    }

    // ---- Önizleme ----

    static void RenderPreview()
    {
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.45f, 0.44f, 0.46f);
        var sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.transform.rotation = Quaternion.Euler(45f, 200f, 0f);
        FireSimVerify.Box(null, new Vector3(0f, -0.1f, 0f), new Vector3(8f, 0.2f, 5f), new Color(0.55f, 0.36f, 0.22f));
        FireSimVerify.Box(null, new Vector3(0f, 1.5f, -2f), new Vector3(8f, 3f, 0.15f), new Color(0.7f, 0.5f, 0.38f));

        var fire = new GameObject("View").AddComponent<FireNodeView>();
        fire.transform.position = new Vector3(1.7f, 0f, 0f);
        fire.ConfigureRoom("onizleme", new Vector3(4f, 2.95f, 4f), Vector3.zero);
        fire.Apply(0.45f, 0f);
        fire.Simulate(5f, true);

        var tool = CreateTool(Vector3.zero);
        tool.transform.SetPositionAndRotation(new Vector3(-1.7f, 0.55f, 0.4f), Quaternion.LookRotation(Vector3.right));
        Vector3 origin = tool.NozzlePosition, direction = new Vector3(1.7f, 0.6f, 0f) - origin;
        tool.Use(true, origin, direction, Dt);
        var visual = tool.GetComponent<SprayVisual>();
        visual.Refresh();
        visual.Simulate(3f, true);
        int on = visual.ParticleCount;
        Vector3 from = new Vector3(-0.6f, 1.9f, 5.2f), look = new Vector3(0f, 0.8f, 0f);
        var pixels = FireSimVerify.Shoot(PreviewPath, from, look, 42f);
        int white = pixels.Count(c => c.r > 170 && Mathf.Max(c.r, Mathf.Max(c.g, c.b)) - Mathf.Min(c.r, Mathf.Min(c.g, c.b)) < 45);

        tool.Use(false, origin, direction, Dt);
        visual.Refresh();
        visual.Simulate(2f, false);
        var without = FireSimVerify.Shoot(null, from, look, 42f);
        int whiteOff = without.Count(c => c.r > 170 && Mathf.Max(c.r, Mathf.Max(c.g, c.b)) - Mathf.Min(c.r, Mathf.Min(c.g, c.b)) < 45);
        Check(on > 10 && white - whiteOff > 5000, $"köpük görünür: {on} parçacık, {white - whiteOff} beyaz piksel");
        Check(visual.ParticleCount == 0, "bırakınca köpük bitiyor");
    }

    static bool Check(bool ok, string label)
    {
        Debug.Log((ok ? "[OK] " : "[FAIL] ") + label);
        if (!ok) fails++;
        return ok;
    }
}
