using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RescueHazards;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Apartman kapılarının doğrulaması (Yangin_Apartman sahnesi, Play'de gerçek oyuncu ve gerçek yangın koşucusu).
// Başlangıç durumları, aç/kapa, geçit, yangın grafındaki kapı kenarı ve kapalı kapıda yayılma hızı.
// Batchmode: bash unity-kos.sh <proje> DoorVerify.Run <log>
[InitializeOnLoad]
public static class DoorVerify
{
    private const string StageKey = "DoorVerify.Stage";
    private const float Dt = 1f / 60f;
    private static int fails, lastFrame;
    private static double started;
    private static IEnumerator<object> scenario;

    static DoorVerify()
    {
        if (SessionState.GetString(StageKey, "") == "play") EditorApplication.update += Tick;
    }

    [MenuItem("Rescue Team/Doğrula/Yangın Kapıları")]
    public static void Run()
    {
        if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        fails = 0;
        lastFrame = -1;
        scenario = null;
        EditorSceneManager.OpenScene(YanginSceneBuilder.ScenePath, OpenSceneMode.Single);
        SessionState.SetString(StageKey, "play");
        EditorApplication.update += Tick;
        EditorApplication.EnterPlaymode();
    }

    // Kayıtlı kamera tercihi testte okunmaz ve değişmez
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void BeforeScene()
    {
        if (SessionState.GetString(StageKey, "") == "play") OrbitCamera.IgnoreSavedMode = true;
    }

    private static void Tick()
    {
        if (!EditorApplication.isPlaying || Time.frameCount < 5 || Time.frameCount == lastFrame) return;
        lastFrame = Time.frameCount;
        bool done;
        try
        {
            if (scenario == null)
            {
                started = EditorApplication.timeSinceStartup;
                Time.captureDeltaTime = Dt;
                scenario = Scenario();
            }
            done = !scenario.MoveNext();
            if (!done && EditorApplication.timeSinceStartup - started > 300) throw new Exception("zaman aşımı");
        }
        catch (Exception e)
        {
            Check(false, "senaryo: " + e);
            done = true;
        }
        if (!done) return;
        EditorApplication.update -= Tick;
        SessionState.EraseString(StageKey);
        Time.captureDeltaTime = 0f;
        OrbitCamera.IgnoreSavedMode = false;
        scenario = null;
        Debug.Log(fails == 0 ? "VERIFY OK: DoorVerify" : "VERIFY FAILED: DoorVerify (" + fails + ")");
        if (Application.isBatchMode) EditorApplication.Exit(fails == 0 ? 0 : 1);
        else EditorApplication.isPlaying = false;
    }

    private static bool Check(bool ok, string what)
    {
        if (!ok) fails++;
        Debug.Log((ok ? "[OK] " : "[FAIL] ") + what);
        return ok;
    }

    // ---- Yardımcılar ----

    private static ThirdPersonPlayer player;
    private static FireSimRunner fire;

    private static IEnumerable<object> Wait(float seconds)
    {
        for (float t = 0f; t < seconds; t += Dt) yield return null;
    }

    // Yangın grafındaki kapı kenarının durumu; kenar yoksa null. FireSim bunu dışarı açmadığı için alan doğrudan okunur.
    private static bool? EdgeOpen(string doorId)
    {
        var open = (bool[])typeof(FireSim).GetField("edgeOpen", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(fire.Sim);
        for (int e = 0; e < open.Length; e++)
            if (fire.Sim.Graph.Edges[e].DoorId == doorId) return open[e];
        return null;
    }

    private static BoxCollider LeafBox(HazardDoor d) { return d.Leaf.GetComponentInChildren<BoxCollider>(); }

    // Kapalı yaprağın ortası ve kapıya dik yön
    private static void Opening(HazardDoor d, out Vector3 floorCenter, out Vector3 through)
    {
        var box = LeafBox(d);
        Vector3 local = d.Leaf.InverseTransformPoint(box.transform.TransformPoint(box.center));
        floorCenter = d.transform.TransformPoint(new Vector3(local.x, 0f, 0f));
        through = d.transform.forward;
    }

    // Oyuncuyu kapının bir yanından öbür yanına yürütür; geçtiği yol (m) through ekseninde ölçülür
    private static float crossed;
    private static IEnumerable<object> WalkThrough(HazardDoor d, float side)
    {
        Opening(d, out Vector3 center, out Vector3 through);
        Vector3 dir = through * side;
        player.Teleport(center - dir * 0.7f + Vector3.up * 0.03f, Quaternion.LookRotation(dir));
        foreach (var o in Wait(0.2f)) yield return o;
        var orbit = UnityEngine.Object.FindAnyObjectByType<OrbitCamera>();
        for (float t = 0f; t < 1.2f; t += Dt)
        {
            Vector3 to = center + dir * 0.7f - player.transform.position;
            to.y = 0f;
            if (to.magnitude < 0.08f) break;
            orbit.Yaw = Quaternion.LookRotation(to).eulerAngles.y;
            player.SetMoveInput(new Vector2(0f, 1f));
            yield return null;
        }
        player.SetMoveInput(Vector2.zero);
        crossed = Vector3.Dot(player.transform.position - center, dir);
    }

    private static bool InsideLeaf(HazardDoor d)
    {
        var cc = player.GetComponent<CharacterController>();
        var box = LeafBox(d);
        Physics.SyncTransforms();
        return Physics.ComputePenetration(cc, cc.transform.position, cc.transform.rotation, box, box.transform.position, box.transform.rotation, out _, out float depth) && depth > 0.03f;
    }

    // ---- Senaryo ----

    private static IEnumerator<object> Scenario()
    {
        player = UnityEngine.Object.FindAnyObjectByType<ThirdPersonPlayer>();
        fire = UnityEngine.Object.FindAnyObjectByType<FireSimRunner>();
        player.GetComponent<PlayerInputReader>().enabled = false;
        // Test uzun sürer; yangın oyuncuyu ve ölçümleri etkilemesin, simülasyon elle yürütülür
        fire.enabled = false;
        var doors = UnityEngine.Object.FindObjectsByType<HazardDoor>(FindObjectsInactive.Include, FindObjectsSortMode.None).OrderBy(d => d.DoorId).ToList();

        // Başlangıç
        Check(doors.Count == 19 && doors.Select(d => d.DoorId).Distinct().Count() == 19 && doors.All(d => d.DoorId == d.name), "19 kapı, kimlikler tekil ve markers.json adıyla aynı");
        var expectedOpen = new HashSet<string> { "Door_F0_Entry_L", "Door_F0_Entry_R", "Door_F0_Exit", "Door_F1_Exit", "Door_F2_Exit", "Door_F2_B_Salon" };
        var wrong = doors.Where(d => d.IsOpen != expectedOpen.Contains(d.DoorId)).Select(d => d.DoorId).ToList();
        Check(wrong.Count == 0, "başlangıç durumu: giriş, yangın çıkışları ve yangının başladığı oda açık, öbürleri kapalı " + string.Join(", ", wrong));
        CheckEdges(doors, "başlangıçta");

        // Aç/kapa: tek kapıda süre, metin, kenar
        var door = doors.First(d => d.DoorId == "Door_F1_A_Salon");
        Check(door.CanUse(player) && !door.CanUse(null) && door.HoldSeconds == 0f && door.Hint == "Kapıyı aç", "kapalı kapı: kullanılabilir, ipucu \"" + door.Hint + "\"");
        door.Use(player);
        Check(door.IsOpen && EdgeOpen(door.DoorId) == true && door.Hint == "Kapıyı kapat", "Use: durum ve yangın kenarı hemen açıldı, ipucu \"" + door.Hint + "\"");
        float seconds = 0f;
        while (door.IsMoving && seconds < 2f) { yield return null; seconds += Dt; }
        float angle = Quaternion.Angle(door.Leaf.localRotation, Quaternion.identity);
        Check(Mathf.Abs(seconds - 0.4f) < 0.06f && Mathf.Abs(angle - 95f) < 0.5f, "yaprak " + seconds.ToString("F2") + " sn'de " + angle.ToString("F1") + "° açıldı");
        door.Use(player);
        Check(!door.IsOpen && EdgeOpen(door.DoorId) == false, "ikinci Use: kapandı, yangın kenarı kapalı");
        foreach (var o in Wait(0.6f)) yield return o;
        Check(Quaternion.Angle(door.Leaf.localRotation, Quaternion.identity) < 0.1f, "yaprak kapalı konuma döndü");

        // Geçit: her kapı kapalıyken durdurur, açıkken iki yönde geçirir. Giriş iki kanatlıdır, birlikte denenir.
        foreach (var d in doors)
        {
            var group = d.DoorId.Contains("_Entry_") ? doors.Where(x => x.DoorId.Contains("_Entry_")).ToList() : new List<HazardDoor> { d };
            foreach (var g in group) { g.SetOpen(false); g.Snap(); }
            yield return null;
            foreach (var o in WalkThrough(d, 1f)) yield return o;
            float closedA = crossed;
            foreach (var o in WalkThrough(d, -1f)) yield return o;
            float closedB = crossed;
            foreach (var g in group) { g.SetOpen(true); g.Snap(); }
            yield return null;
            foreach (var o in WalkThrough(d, 1f)) yield return o;
            float openA = crossed;
            foreach (var o in WalkThrough(d, -1f)) yield return o;
            float openB = crossed;
            Check(closedA < 0f && closedB < 0f && openA > 0.4f && openB > 0.4f, d.DoorId + " geçit: kapalı " + closedA.ToString("F2") + " / " + closedB.ToString("F2") + " m, açık " + openA.ToString("F2") + " / " + openB.ToString("F2") + " m");
        }

        // Yaprağın süpürdüğü yerde ve eşikte duran oyuncu yaprağın içinde kalmaz, binadan düşmez
        Opening(door, out Vector3 center, out Vector3 through);
        Vector3 swept = LeafBox(door).bounds.center; // kapı şu an açık: yaprağın durduğu yan odadır
        float roomSide = Mathf.Sign(Vector3.Dot(swept - center, through));
        foreach (var (name, at, open) in new[] { ("açılan kapının önünde", center + through * (roomSide * 0.45f), true), ("kapanan kapının eşiğinde", center, false) })
        {
            door.SetOpen(!open);
            door.Snap();
            player.Teleport(at + Vector3.up * 0.03f, Quaternion.identity);
            foreach (var o in Wait(0.3f)) yield return o;
            door.Use(player);
            foreach (var o in Wait(1.2f)) yield return o;
            Vector3 p = player.transform.position;
            Check(!InsideLeaf(door) && Mathf.Abs(p.y - center.y) < 0.1f && Vector3.Distance(p, at) < 1.5f, name + " duran oyuncu: yaprak dışında " + !InsideLeaf(door) + ", itilme " + Vector3.Distance(p, at).ToString("F2") + " m");
        }

        // Yangın: kapalı kapı yayılmayı yavaşlatır; yeni simülasyona kapı durumu kendiliğinden yazılır
        foreach (var d in doors) { d.SetOpen(false); d.Snap(); }
        var startDoor = doors.First(d => d.DoorId == "Door_F2_B_Salon");
        var times = new float[2];
        for (int i = 0; i < 2; i++)
        {
            startDoor.SetOpen(i == 0);
            fire.Initialize();
            yield return null;
            yield return null;
            CheckEdges(doors, "yeniden kurulan simülasyonda (" + (i == 0 ? "açık" : "kapalı") + ")");
            int corridor = fire.Sim.Graph.IndexOf("FireNode_20");
            while (fire.Sim.State(corridor) != FireState.Burning && fire.Sim.Time < 1200f) fire.Sim.Step();
            times[i] = fire.Sim.Time;
        }
        Check(times[0] < 1200f && times[1] > times[0] * 1.5f, "yangın koridora: kapı açıkken " + times[0].ToString("F0") + " sn, kapalıyken " + (times[1] >= 1200f ? "1200 sn'de ulaşmadı" : times[1].ToString("F0") + " sn"));
    }

    private static void CheckEdges(List<HazardDoor> doors, string when)
    {
        int edges = 0;
        var wrong = new List<string>();
        foreach (var d in doors)
        {
            bool? edge = EdgeOpen(d.DoorId);
            if (edge == null) continue;
            edges++;
            if (edge != d.IsOpen) wrong.Add(d.DoorId);
        }
        Check(edges == 10 && wrong.Count == 0, when + " yangın grafındaki " + edges + " kapı kenarı kapılarla aynı " + string.Join(", ", wrong));
    }
}
