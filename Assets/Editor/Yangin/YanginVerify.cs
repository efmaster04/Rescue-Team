using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Yangın apartmanı sahnesinin doğrulaması.
//  Edit aşaması: import ve materyaller, bina ölçüsü ve eksen dönüşümü, işaretler, CharacterController.Move ile yürüyüş
//  (iç merdiven, yangın merdiveni, odalar, balkonlar).
//  Play aşaması: sahnedeki gerçek oyuncu (ThirdPersonPlayer) aynı turu yürür; sonra üç ekran görüntüsü yazılır.
// Batchmode (-nographics olmadan): bash unity-kos.sh <proje> YanginVerify.Run <log>. YanginVerify.Shots yalnız görüntü yazar.
[InitializeOnLoad]
public static class YanginVerify
{
    private const string StageKey = "YanginVerify.Stage", FailsKey = "YanginVerify.Fails", ShotsOnlyKey = "YanginVerify.ShotsOnly";
    private const string ShotPrefix = "C:/tmp/yangin_unity_";
    private const float WalkSpeed = 2.4f, RunSpeed = 3.2f, Gravity = -20f, Dt = 1f / 60f;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static int fails;

    static YanginVerify()
    {
        if (SessionState.GetString(StageKey, "") == "play") EditorApplication.update += PlayTick;
    }

    [MenuItem("Rescue Team/Yangın/Doğrula")]
    public static void Run() { Begin(false); }
    public static void Shots() { Begin(true); }

    private static void Begin(bool shotsOnly)
    {
        if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        fails = 0;
        scenario = null; // Play'e girerken domain yeniden yüklenmez, eski koşunun durumu temizlenir
        lastFrame = -1;
        try
        {
            EditorSceneManager.OpenScene(YanginSceneBuilder.ScenePath, OpenSceneMode.Single);
            if (!shotsOnly) EditChecks();
        }
        catch (Exception e)
        {
            Check(false, "edit aşaması: " + e);
            Finish();
            return;
        }
        // Testin değiştirdiği nesneler sahneye yazılmaz; Play temiz sahneyle başlar.
        EditorSceneManager.OpenScene(YanginSceneBuilder.ScenePath, OpenSceneMode.Single);
        SessionState.SetInt(FailsKey, fails);
        SessionState.SetBool(ShotsOnlyKey, shotsOnly);
        SessionState.SetString(StageKey, "play");
        EditorApplication.update += PlayTick;
        EditorApplication.EnterPlaymode();
    }

    private static void Finish()
    {
        SessionState.EraseString(StageKey);
        OrbitCamera.IgnoreSavedMode = false;
        Debug.Log(fails == 0 ? "VERIFY OK: YanginVerify" : "VERIFY FAILED: YanginVerify (" + fails + ")");
        if (Application.isBatchMode) EditorApplication.Exit(fails == 0 ? 0 : 1);
        else if (EditorApplication.isPlaying) EditorApplication.isPlaying = false;
    }

    private static bool Check(bool ok, string what)
    {
        if (!ok) fails++;
        Debug.Log((ok ? "[OK] " : "[FAIL] ") + what);
        return ok;
    }

    private static void Info(string what) { Debug.Log("[BİLGİ] " + what); }
    private static string F(float v) { return v.ToString("F3", Inv); }
    private static Vector3 U(float x, float y, float z) { return Bolum1Coordinates.ToUnity(new Vector3(x, y, z)); }
    private static Vector3 ToBlender(Vector3 u) { return new Vector3(-u.x, -u.z, u.y); }

    // =====================================================================================
    // Edit aşaması
    // =====================================================================================

    private static Dictionary<string, object> dims;
    private static float Dim(string key) { return Convert.ToSingle(dims[key]); }

    private static void EditChecks()
    {
        var meta = Bolum1Coordinates.LoadJson(YanginSceneBuilder.MetaPath);
        var data = Bolum1Coordinates.LoadJson(YanginSceneBuilder.MarkersPath);
        dims = Bolum1Coordinates.Obj(meta, "dimensions");
        CheckModules(meta, data);
        CheckGeometry(data);
        CheckMarkers();
        CheckExtinguishers();
        CheckWalks();
    }

    private static void CheckModules(Dictionary<string, object> meta, Dictionary<string, object> data)
    {
        var hexes = Bolum1Coordinates.Obj(meta, "materials");
        var modules = GameObject.Find(YanginSceneBuilder.LevelName + "/" + YanginSceneBuilder.ModulesName).transform;
        var used = new HashSet<string>();
        int bad = 0, count = 0;
        foreach (var kv in Bolum1Coordinates.Obj(meta, "modules"))
        {
            string path = YanginSceneBuilder.ModelFolder + (string)((Dictionary<string, object>)kv.Value)["fbx"];
            var importer = AssetImporter.GetAtPath(path) as ModelImporter;
            Check(importer != null && YanginImportSettings.IsApplied(importer), kv.Key + ": FBX ve import ayarı");
            var objects = Bolum1Coordinates.Obj(kv.Value, "objects").Keys;
            var root = kv.Key == YanginSceneBuilder.DoorModule ? GameObject.Find(YanginSceneBuilder.LevelName + "/" + YanginSceneBuilder.DoorsName).transform
                : modules.Find(YanginSceneBuilder.Prefix + kv.Key);
            var names = root == null ? new HashSet<string>() : new HashSet<string>(root.GetComponentsInChildren<MeshRenderer>().Select(r => r.name));
            var missing = objects.Where(o => !names.Contains(o)).ToList();
            Check(root != null && missing.Count == 0, kv.Key + ": sahnede, " + objects.Count + " obje" + (missing.Count > 0 ? " EKSİK " + string.Join(", ", missing) : ""));
            if (root == null) continue;
            count++;
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>())
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null || m.shader == null || m.shader.name != "Universal Render Pipeline/Lit" || !m.shader.isSupported) { bad++; Info("bozuk materyal: " + r.name + " / " + (m == null ? "yok" : m.name + " " + m.shader)); continue; }
                    used.Add(m.name);
                    if (!hexes.ContainsKey(m.name) || !ColorUtility.TryParseHtmlString((string)hexes[m.name], out Color want)) { bad++; Info("meta'da olmayan materyal: " + m.name); continue; }
                    Color got = m.GetColor("_BaseColor");
                    float diff = Mathf.Max(Mathf.Abs(got.r - want.r), Mathf.Max(Mathf.Abs(got.g - want.g), Mathf.Abs(got.b - want.b)));
                    float alpha = m.name == YanginImportSettings.GlassMaterial ? YanginImportSettings.GlassAlpha : 1f;
                    if (diff > 3f / 255f || Mathf.Abs(got.a - alpha) > 0.01f) { bad++; Info("renk farkı: " + m.name + " " + got + " beklenen " + want); }
                }
        }
        Check(count == 11, "11 modül var: " + count);
        Check(bad == 0, "materyaller URP Lit, rengi meta ile aynı, cam saydam (" + used.Count + " materyal, " + bad + " hatalı)");
        int doors = GameObject.Find(YanginSceneBuilder.LevelName + "/" + YanginSceneBuilder.DoorsName).transform.childCount;
        Check(doors == ((List<object>)data["doors"]).Count, "kapı sayısı " + doors);
    }

    private static void CheckGeometry(Dictionary<string, object> data)
    {
        var modules = GameObject.Find(YanginSceneBuilder.LevelName + "/" + YanginSceneBuilder.ModulesName).transform;
        Bounds Of(string module)
        {
            var rs = modules.Find(YanginSceneBuilder.Prefix + module).GetComponentsInChildren<Renderer>();
            var b = rs[0].bounds;
            foreach (var r in rs) b.Encapsulate(r.bounds);
            return b;
        }
        for (int f = 0; f < 4; f++)
        {
            var b = Of("Shell_F" + f);
            Vector3 lo = U(Dim("W"), Dim("D"), 0f), hi = U(-Dim("W"), 0f, 0f);
            Check(Mathf.Abs(b.min.x - lo.x) < 0.1f && Mathf.Abs(b.max.x - hi.x) < 0.1f && Mathf.Abs(b.min.z - lo.z) < 0.1f && Mathf.Abs(b.max.z - hi.z) < 0.1f,
                "Shell_F" + f + " sınırı " + b.min.ToString("F2") + " … " + b.max.ToString("F2") + " (" + F(b.size.x) + " × " + F(b.size.z) + ", beklenen 13,0 × 12,1)");
        }
        // Eksen yönü: yangın merdiveni Blender +X, Unity -X tarafında; sokak +Z tarafında.
        var escape = Of("FireEscape");
        Check(Mathf.Abs(escape.min.x + Dim("W") + Dim("escape_out")) < 0.1f && escape.max.x < -6f, "yangın merdiveni Unity -X tarafında: x " + F(escape.min.x) + " … " + F(escape.max.x));

        // Görünen yüzey ile collider aynı yükseklikte mi: aynı dikey ışın önce mesh'e, sonra collider'lara atılır.
        var temp = new List<MeshCollider>();
        foreach (string module in new[] { "Shell_F0", "Shell_F1", "Shell_F2", "Facade", "Stairs", "FireEscape", "Street" })
            foreach (var mf in modules.Find(YanginSceneBuilder.Prefix + module).GetComponentsInChildren<MeshFilter>())
            {
                var mc = mf.gameObject.AddComponent<MeshCollider>();
                mc.sharedMesh = mf.sharedMesh;
                temp.Add(mc);
            }
        Physics.SyncTransforms();
        var probes = new List<(string, Vector3, float)>();
        for (int f = 0; f < 3; f++)
        {
            float z = f * Dim("step");
            probes.Add(("koridor F" + f, new Vector3(3f, Dim("mid"), z), 0.03f));
            probes.Add(("B salon F" + f, new Vector3(4f, 2.5f, z), 0.03f));
            probes.Add(("B yatak F" + f, new Vector3(4f, 9.65f, z), 0.03f));
            if (f > 0) { probes.Add(("balkon F" + f, new Vector3(-4f, -0.6f, z), 0.03f)); probes.Add(("yangın sahanlığı F" + f, new Vector3(7f, 6f, z), 0.03f)); }
            if (f < 2)
            {
                probes.Add(("merdiven sahanlığı F" + f, new Vector3(0.6f, 11.2f, z + Dim("half")), 0.03f));
                // Rampa düzdür, görünen basamak ±yarım rıht sapar
                probes.Add(("iç merdiven kolu F" + f, new Vector3(0.85f, Dim("cor1") + Dim("run") / 2f, z + Dim("half") / 2f), 0.13f));
                probes.Add(("yangın kolu F" + (f + 1), new Vector3(7.95f, (Dim("esc1") + Dim("esc2")) / 2f, z + Dim("half") * 1.5f), 0.13f));
            }
        }
        probes.Add(("kaldırım", new Vector3(1f, -2f, 0f), 0.03f));
        probes.Add(("yol", new Vector3(1f, -7.2f, -Dim("curb")), 0.03f));
        foreach (var (name, p, tolerance) in probes)
        {
            float mesh = float.NaN, box = float.NaN, meshDistance = float.MaxValue, boxDistance = float.MaxValue;
            foreach (var h in Physics.RaycastAll(U(p.x, p.y, p.z + 0.6f), Vector3.down, 1.5f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (h.collider is MeshCollider) { if (h.distance < meshDistance) { meshDistance = h.distance; mesh = h.point.y; } }
                else if (h.distance < boxDistance) { boxDistance = h.distance; box = h.point.y; }
            }
            Check(Mathf.Abs(mesh - p.z) <= tolerance && Mathf.Abs(box - p.z) <= tolerance && Mathf.Abs(mesh - box) <= tolerance,
                "yükseklik " + name + ": mesh " + F(mesh) + ", collider " + F(box) + ", beklenen " + F(p.z));
        }
        foreach (var mc in temp) UnityEngine.Object.DestroyImmediate(mc);

        var colliders = GameObject.Find(YanginSceneBuilder.LevelName + "/" + YanginSceneBuilder.CollidersName).GetComponentsInChildren<BoxCollider>();
        Physics.SyncTransforms();
        Check(colliders.Length == ((List<object>)data["colliders"]).Count, "collider sayısı " + colliders.Length);
        float maxSlope = 0f;
        int ramps = 0;
        foreach (var o in (List<object>)data["colliders"])
        {
            var d = (Dictionary<string, object>)o;
            if ((string)d["kind"] != "ramp") continue;
            ramps++;
            var c = colliders.First(x => x.name == (string)d["name"]);
            maxSlope = Mathf.Max(maxSlope, Vector3.Angle(c.transform.up, Vector3.up));
        }
        Check(ramps == 8 && maxSlope <= 35f, ramps + " rampa, en dik " + F(maxSlope) + "° (sınır 35°)");
        // 3. katta yalnız 2. katın tavanı ve üstteki sahanlıkların altı var; onun üstünde collider olmaz.
        float top = colliders.Where(c => c.transform.parent.name.StartsWith("Floor_")).Max(c => c.bounds.max.y);
        Check(top <= 3f * Dim("step") + 0.01f, "3. kat içinde collider yok (en üst " + F(top) + ")");
    }

    private static void CheckMarkers()
    {
        var level = GameObject.Find(YanginSceneBuilder.LevelName).GetComponent<YanginLevelData>();
        Check(level != null && level.markers != null && level.meta != null && level.fireNodesRoot != null && level.residentsRoot != null && level.markersRoot != null && level.doorsRoot != null, "YanginLevelData başvuruları dolu");
        CheckRooms(level.fireNodesRoot, 21, "FireNode");
        CheckRooms(level.residentsRoot, 7, "Resident");
        var ids = new HashSet<string>(level.fireNodesRoot.Cast<Transform>().Select(t => t.name));
        int broken = 0;
        foreach (var m in level.fireNodesRoot.GetComponentsInChildren<YanginRoomMarker>())
            foreach (var n in m.neighbours)
            {
                var other = level.fireNodesRoot.Find(n.node);
                bool back = other != null && other.GetComponent<YanginRoomMarker>().neighbours.Any(k => k.node == m.id);
                if (!ids.Contains(n.node) || !back || (n.via == "door" && level.doorsRoot.Find(n.door) == null)) { broken++; Info("kopuk komşuluk " + m.id + " -> " + n.node); }
            }
        Check(broken == 0, "yangın düğümü komşulukları iki yönlü, kapıları sahnede");
        foreach (string n in new[] { "FireStart", "VisualFlame_01", "VisualFlame_04", "Trampoline", "Hydrant", "PlayerSpawn", "DeliveryArea", "Minivan", "Ambulance" })
            Check(level.markersRoot.Find(n) != null, "işaret " + n);
        var spawn = level.markersRoot.Find("PlayerSpawn");
        Check(spawn.forward.z < -0.99f, "PlayerSpawn binaya bakıyor");
    }

    // Tüpler zeminde, dik, duvara ve kapı geçidine girmeden durur
    private static void CheckExtinguishers()
    {
        var level = GameObject.Find(YanginSceneBuilder.LevelName).transform;
        Check(level.GetComponent<RescueHazards.HazardRegistrar>() != null, "bölüm kökünde HazardRegistrar var");
        var props = level.Find(YanginSceneBuilder.PropsName);
        var tools = props.GetComponentsInChildren<RescueHazards.Extinguisher>();
        Check(tools.Length == YanginSceneBuilder.ExtinguisherCount, "tüp sayısı " + tools.Length);
        foreach (var tool in tools)
        {
            var box = tool.GetComponent<BoxCollider>();
            Vector3 center = tool.transform.TransformPoint(box.center), half = box.size * 0.5f;
            box.enabled = false;
            Physics.SyncTransforms();
            bool free = !Physics.CheckBox(center + Vector3.up * 0.01f, new Vector3(half.x, half.y - 0.01f, half.z), tool.transform.rotation, ~0, QueryTriggerInteraction.Ignore);
            bool floor = Physics.Raycast(tool.transform.position + Vector3.up * 0.3f, Vector3.down, out RaycastHit hit, 0.6f) && Mathf.Abs(hit.point.y - tool.transform.position.y) < 0.01f;
            // Modelin görünen sınırı collider ile aynı mı (eksen dönüşü bozulursa ayrılır)
            var seen = tool.GetComponentInChildren<Renderer>().bounds;
            box.enabled = true;
            Physics.SyncTransforms();
            bool upright = Vector3.Distance(seen.center, box.bounds.center) < 0.06f && Vector3.Distance(seen.size, box.bounds.size) < 0.1f;
            Check(free && floor && upright, tool.name + " " + ToBlender(tool.transform.position).ToString("F2") + ": boş yerde " + free + ", zemin " + floor + ", model dik " + upright);
        }
    }

    private static void CheckRooms(Transform root, int expected, string label)
    {
        var all = root.GetComponentsInChildren<YanginRoomMarker>();
        Check(all.Length == expected, label + " sayısı " + all.Length);
        foreach (var m in all)
        {
            Vector3 p = m.transform.position;
            var b = m.roomBounds;
            b.Expand(0.02f);
            bool inside = b.Contains(p);
            string note = "";
            // 2. kattan yukarı kol yok: kaynak betik bu düğümü bilerek iniş kolunun başına, koridor kenarına koyar.
            if (!inside && m.room == "Stairs" && m.floor == 2)
            {
                b.Expand(new Vector3(0f, 0f, 0.8f));
                inside = b.Contains(p);
                note = " (merdiven başında, oda sınırının 0,35 m dışında; kaynakta bilerek böyle)";
            }
            bool floorBelow = Physics.Raycast(p + Vector3.up * 0.3f, Vector3.down, out RaycastHit hit, 0.6f) && Mathf.Abs(hit.point.y - p.y) < 0.05f;
            bool free = !Physics.CheckSphere(p + Vector3.up * 0.8f, 0.3f, ~0, QueryTriggerInteraction.Ignore);
            Check(inside && floorBelow && free, m.id + " " + m.room + " F" + m.floor + ": oda içinde " + inside + ", zemin " + floorBelow + ", boş alan " + free + note);
        }
    }

    // ---- Yürüyüş rotaları (Blender koordinatı, z = beklenen ayak yüksekliği) ----

    private static Vector3 P(float x, float y, float z) { return new Vector3(x, y, z); }

    private static List<Vector3> StairsUp()
    {
        var r = new List<Vector3> { P(1f, -7.2f, -0.12f), P(0f, -1.5f, 0f), P(0f, 2.5f, 0f), P(0f, 6.1f, 0f) };
        for (int f = 0; f < 2; f++)
        {
            float z = f * 3.2f;
            r.AddRange(new[] { P(0.85f, 6.6f, z), P(0.85f, 10.9f, z + 1.6f), P(-0.85f, 10.9f, z + 1.6f), P(-0.85f, 6.6f, z + 3.2f), P(0f, 6.1f, z + 3.2f) });
        }
        return r;
    }

    private static List<Vector3> EscapeDown()
    {
        var r = new List<Vector3> { P(0f, 6.1f, 6.4f), P(5.8f, 6.1f, 6.4f), P(7f, 6.1f, 6.4f) };
        for (int f = 2; f > 0; f--)
        {
            float z = f * 3.2f;
            r.AddRange(new[] { P(7.95f, 6.1f, z), P(7.95f, 9.9f, z - 1.6f), P(6.95f, 9.9f, z - 1.6f), P(6.95f, 6.1f, z - 3.2f) });
        }
        // Açık zemin çıkış kanadının ve sokak lambasının çevresinden dolaşır
        r.AddRange(new[] { P(8f, 6.1f, 0f), P(8.2f, 4.8f, 0f), P(8.2f, -2.5f, 0f), P(1f, -3f, 0f), P(1f, -7.2f, -0.12f) });
        return r;
    }

    private static CharacterController walker;
    private static float vertical;
    private static int ceilingHits, airFrames, maxAirFrames;

    private static CollisionFlags Step(Vector3 horizontal, bool jump = false)
    {
        if (walker.isGrounded && vertical <= 0f) vertical = jump ? Mathf.Sqrt(2f * -Gravity * 0.8f) : -2f;
        vertical += Gravity * Dt;
        var flags = walker.Move(horizontal * Dt + Vector3.up * vertical * Dt);
        if ((flags & CollisionFlags.Above) != 0) ceilingHits++;
        airFrames = walker.isGrounded ? 0 : airFrames + 1;
        maxAirFrames = Mathf.Max(maxAirFrames, airFrames);
        return flags;
    }

    private static void Place(Vector3 blender)
    {
        walker.enabled = false;
        walker.transform.position = Bolum1Coordinates.ToUnity(blender) + Vector3.up * 0.03f;
        walker.enabled = true;
        Physics.SyncTransforms();
        vertical = 0f;
        for (int i = 0; i < 20; i++) Step(Vector3.zero);
        ceilingHits = airFrames = maxAirFrames = 0;
    }

    private static bool Walk(string name, List<Vector3> route, float speed)
    {
        Place(route[0]);
        for (int i = 1; i < route.Count; i++)
        {
            Vector3 target = Bolum1Coordinates.ToUnity(route[i]);
            float budget = Vector3.Distance(target, walker.transform.position) / speed * 1.6f + 0.5f;
            bool reached = false;
            for (float t = 0f; t < budget && !reached; t += Dt)
            {
                Vector3 to = target - walker.transform.position;
                to.y = 0f;
                reached = to.magnitude < 0.08f;
                if (!reached) Step(to.normalized * Mathf.Min(speed, to.magnitude / Dt));
            }
            float dy = walker.transform.position.y - target.y;
            if (reached && Mathf.Abs(dy) < 0.12f) continue;
            return Check(false, name + ": " + i + ". nokta " + route[i] + (reached ? " yükseklik farkı " + F(dy) : " TAKILDI") + ", ayak " + ToBlender(walker.transform.position).ToString("F2"));
        }
        // 0,25 sn'den uzun havada kalma düşme sayılır (bordürden iniş ~0,1 sn)
        return Check(ceilingHits == 0 && maxAirFrames * Dt < 0.25f, name + ": " + route.Count + " nokta, tavana çarpma " + ceilingHits + ", en uzun havada kalma " + F(maxAirFrames * Dt) + " sn");
    }

    private static List<Vector3> Reversed(List<Vector3> r) { var c = new List<Vector3>(r); c.Reverse(); return c; }

    // ThirdPersonPlayer ayak altını tek ışınla arar (GroundProbe). Işın iki kutu arasındaki boşluğa düşerse eğik kutunun dik uç yüzüne
    // çarpar, oyuncu "dik yamaçta" sayılıp geri kaydırılır. Rota boyunca her 2 cm'de yürünebilir zemin olmalı.
    private static void CheckGroundContinuity(string name, List<Vector3> route)
    {
        int holes = 0;
        string where = "";
        float y = Bolum1Coordinates.ToUnity(route[0]).y;
        for (int i = 1; i < route.Count; i++)
        {
            Vector3 a = Bolum1Coordinates.ToUnity(route[i - 1]), b = Bolum1Coordinates.ToUnity(route[i]);
            int n = Mathf.CeilToInt(Vector3.Distance(a, b) / 0.02f);
            for (int k = 0; k <= n; k++)
            {
                Vector3 p = Vector3.Lerp(a, b, k / (float)n);
                bool found = GroundProbe.Find(new Vector3(p.x, y + 0.2f, p.z), 0.55f, out RaycastHit hit);
                if (found && Vector3.Angle(hit.normal, Vector3.up) <= 35f && hit.distance < 0.35f) { y = hit.point.y; continue; }
                holes++;
                if (where.Length < 400) where += " " + ToBlender(new Vector3(p.x, y, p.z)).ToString("F2") + (found ? " " + hit.collider.name + " " + Vector3.Angle(hit.normal, Vector3.up).ToString("F0", Inv) + "°" : " zemin yok");
            }
        }
        Check(holes == 0, "zemin sürekli: " + name + ", boş nokta " + holes + where);
    }

    private static void CheckWalks()
    {
        var player = GameObject.Find(YanginSceneBuilder.PlayerName);
        var source = player.GetComponent<CharacterController>();
        Check(source.slopeLimit <= 35f && Mathf.Abs(player.transform.position.y + 0.12f) < 0.1f, "oyuncu PlayerSpawn'da, eğim sınırı " + F(source.slopeLimit) + "°");
        walker = new GameObject("YanginVerify_Walker").AddComponent<CharacterController>();
        walker.height = source.height; walker.radius = source.radius; walker.center = source.center; walker.skinWidth = source.skinWidth;
        walker.slopeLimit = source.slopeLimit; walker.stepOffset = source.stepOffset; walker.minMoveDistance = 0f;
        player.SetActive(false);

        CheckGroundContinuity("iç merdiven", StairsUp());
        CheckGroundContinuity("yangın merdiveni", EscapeDown());
        for (int f = 1; f < 3; f++)
            foreach (int side in new[] { -1, 1 })
                CheckGroundContinuity("balkon eşiği " + (side < 0 ? "A" : "B") + " F" + f, new List<Vector3> { P(side * 4f, 1.6f, f * 3.2f), P(side * 4f, -0.9f, f * 3.2f) });
        foreach (float speed in new[] { WalkSpeed, RunSpeed })
        {
            string s = " (" + speed.ToString("F1", Inv) + " m/sn)";
            Walk("sokak -> 2. kat, iç merdiven" + s, StairsUp(), speed);
            Walk("2. kat -> sokak, iç merdiven" + s, Reversed(StairsUp()), speed);
            Walk("2. kat -> sokak, yangın merdiveni" + s, EscapeDown(), speed);
            Walk("sokak -> 2. kat, yangın merdiveni" + s, Reversed(EscapeDown()), speed);
        }
        // Merdiven turu kapıların başlangıç durumuyla yürünür; oda turu için kapalı kapılar açılır (sahne kaydedilmez)
        foreach (var door in GameObject.Find(YanginSceneBuilder.LevelName).GetComponentsInChildren<RescueHazards.HazardDoor>())
        {
            door.SetOpen(true);
            door.Snap();
        }
        Physics.SyncTransforms();
        for (int f = 0; f < 3; f++)
        {
            float z = f * 3.2f;
            if (f > 0) Walk("koridor boyunca F" + f, new List<Vector3> { P(5.9f, 6.1f, z), P(-5.9f, 6.1f, z), P(5.9f, 6.1f, z) }, WalkSpeed);
            foreach (int side in f == 0 ? new[] { 1 } : new[] { -1, 1 })
            {
                string flat = side < 0 ? "A" : "B";
                Walk("yatak odası kapısı " + flat + " F" + f, new List<Vector3> { P(side * 3f, 6.1f, z), P(side * 3f, 9f, z), P(side * 3f, 6.1f, z) }, WalkSpeed);
                var salon = new List<Vector3> { P(side * 3f, 6.1f, z), P(side * 3f, 3.2f, z) };
                if (f > 0) salon.AddRange(new[] { P(side * 4f, 1.6f, z), P(side * 4f, -0.55f, z), P(side * 4f, 1.6f, z) });
                salon.AddRange(new[] { P(side * 3f, 3.2f, z), P(side * 3f, 6.1f, z) });
                Walk("salon" + (f > 0 ? " ve balkon" : "") + " kapısı " + flat + " F" + f, salon, WalkSpeed);
                if (f > 0) CheckRailing(flat + " F" + f, P(side * 4f, -0.55f, z));
            }
        }
        // Yangın merdiveni sahanlıklarında dışa itme
        foreach (var p in new[] { P(7.95f, 6.1f, 6.4f), P(7.5f, 9.9f, 4.8f), P(7.95f, 6.1f, 3.2f), P(7.5f, 9.9f, 1.6f) }) Push("yangın sahanlığı z " + F(p.z), p, new Vector3(1f, 0f, 0f), true, false);

        UnityEngine.Object.DestroyImmediate(walker.gameObject);
        player.SetActive(true);
    }

    private static void CheckRailing(string name, Vector3 center)
    {
        foreach (var dir in new[] { new Vector3(0f, -1f, 0f), new Vector3(1f, 0f, 0f), new Vector3(-1f, 0f, 0f) })
            Push("balkon " + name, center, dir, true, false);
        Push("balkon " + name + " zıplayarak", center, new Vector3(0f, -1f, 0f), false, true);
    }

    // Korkuluğa 2 sn koşarak yaslanır; ayak kat hizasında kalmalı. Zıplayarak aşma yalnız bilgidir (oyun kararı).
    private static void Push(string name, Vector3 from, Vector3 blenderDir, bool required, bool jump)
    {
        Place(from);
        Vector3 dir = Bolum1Coordinates.ToUnity(blenderDir);
        for (float t = 0f; t < 2f; t += Dt) Step(dir * RunSpeed, jump);
        Vector3 end = ToBlender(walker.transform.position);
        bool held = end.z > from.z - 0.1f && (jump || end.z < from.z + 0.1f);
        string text = name + " korkuluğu yön (" + blenderDir.x + ", " + blenderDir.y + "): " + (held ? "tutuyor" : "TUTMUYOR") + ", son konum " + end.ToString("F2");
        if (required) Check(held, text); else Info(text);
    }

    // =====================================================================================
    // Play aşaması
    // =====================================================================================

    // Kayıtlı kamera modu ve yakınlaştırma test sırasında yok sayılır (kullanıcının tercihi değişmez).
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void BeforeScene()
    {
        if (SessionState.GetString(StageKey, "") == "play") OrbitCamera.IgnoreSavedMode = true;
    }

    private static IEnumerator<object> scenario;
    private static int lastFrame = -1;
    private static double started = -1;

    private static void PlayTick()
    {
        if (!EditorApplication.isPlaying || Time.frameCount < 5 || Time.frameCount == lastFrame) return;
        lastFrame = Time.frameCount;
        bool done = false;
        try
        {
            if (scenario == null)
            {
                fails = SessionState.GetInt(FailsKey, 0);
                started = EditorApplication.timeSinceStartup;
                Time.captureDeltaTime = Dt; // sabit adım: sonuç makine hızına bağlı olmaz
                scenario = PlayScenario(SessionState.GetBool(ShotsOnlyKey, false));
            }
            done = !scenario.MoveNext();
            if (!done && EditorApplication.timeSinceStartup - started > 600) throw new Exception("zaman aşımı");
        }
        catch (Exception e)
        {
            Check(false, "play aşaması: " + e);
            done = true;
        }
        if (!done) return;
        EditorApplication.update -= PlayTick;
        Time.captureDeltaTime = 0f;
        scenario = null;
        Finish();
    }

    private static IEnumerator<object> PlayScenario(bool shotsOnly)
    {
        var player = GameObject.Find(YanginSceneBuilder.PlayerName).GetComponent<ThirdPersonPlayer>();
        var orbit = UnityEngine.Object.FindAnyObjectByType<OrbitCamera>();
        player.GetComponent<PlayerInputReader>().enabled = false; // girdiyi test verir
        player.GetComponent<RescueHazards.PlayerHazardSensor>().enabled = false; // bu tur geçitleri ölçer; duman hasarı YanginPlayVerify'da
        for (int i = 0; i < 30; i++) yield return null;
        if (!shotsOnly)
        {
            Check(player.HasControl && Mathf.Abs(player.transform.position.y + 0.12f) < 0.06f, "Play: oyuncu yolda duruyor, y " + F(player.transform.position.y));
            var loop = StairsUp();
            loop.AddRange(EscapeDown().Skip(1));
            var both = new List<Vector3>(loop);
            both.AddRange(Reversed(loop).Skip(1));
            float minCamera = float.MaxValue, minCorridor = float.MaxValue;
            int slides = player.SlideStarts;
            bool ok = true;
            for (int i = 1; i < both.Count && ok; i++)
            {
                Vector3 target = Bolum1Coordinates.ToUnity(both[i]);
                float budget = Vector3.Distance(target, player.transform.position) / player.moveSpeed * 1.8f + 1f, t = 0f;
                while (true)
                {
                    Vector3 to = target - player.transform.position;
                    to.y = 0f;
                    if (to.magnitude < 0.12f || t > budget || player.IsDown) break;
                    orbit.Yaw = Quaternion.LookRotation(to).eulerAngles.y;
                    player.SetMoveInput(new Vector2(0f, 1f));
                    t += Time.deltaTime;
                    yield return null;
                    minCamera = Mathf.Min(minCamera, orbit.CurrentDistance);
                    if (Mathf.Abs(both[i].y - 6.1f) < 0.01f && Mathf.Abs(both[i - 1].y - 6.1f) < 0.01f) minCorridor = Mathf.Min(minCorridor, orbit.CurrentDistance);
                }
                Vector3 at = player.transform.position;
                ok = !player.IsDown && t <= budget && Mathf.Abs(at.y - target.y) < 0.15f;
                if (!ok) Check(false, "Play: " + i + ". nokta " + both[i] + ", oyuncu " + ToBlender(at).ToString("F2") + ", yerde " + player.IsDown);
            }
            player.SetMoveInput(Vector2.zero);
            if (ok) Check(player.SlideStarts == slides, "Play: gerçek oyuncu sokak -> 2. kat -> yangın merdiveni -> sokak ve tersini yürüdü, kayma " + (player.SlideStarts - slides));
            Info("Play: kamera en yakın " + F(minCamera) + " m, koridor boyunca en yakın " + F(minCorridor) + " m (istenen " + F(orbit.distance) + ")");
        }

        // Render'lardaki kadrajlar (build_yangin_apartman.py render_views); koridor ve merdivende oyunun kendi kamerası
        foreach (var o in Pose(player, orbit, P(-2.4f, 6.1f, 3.2f), new Vector3(1f, 0f, 0f))) yield return o;
        Info("koridor kamera uzaklığı " + F(orbit.CurrentDistance) + " m, engel " + (orbit.Obstructed ? orbit.LastObstacle : "yok"));
        foreach (var o in Capture(orbit.GetComponent<Camera>(), "koridor")) yield return o;
        foreach (var o in Pose(player, orbit, P(0.85f, 8.55f, 0.75f), new Vector3(0f, 1f, 0f))) yield return o;
        Info("merdiven kamera uzaklığı " + F(orbit.CurrentDistance) + " m, engel " + (orbit.Obstructed ? orbit.LastObstacle : "yok"));
        foreach (var o in Capture(orbit.GetComponent<Camera>(), "merdiven")) yield return o;
        foreach (var o in Pose(player, orbit, P(1f, -7.2f, -0.12f), new Vector3(0f, 1f, 0f))) yield return o;
        foreach (var o in Capture(orbit.GetComponent<Camera>(), "oyuncu")) yield return o;

        var street = new GameObject("StreetShot").AddComponent<Camera>();
        street.CopyFrom(orbit.GetComponent<Camera>());
        street.fieldOfView = 2f * Mathf.Atan(18f / 31.5f * 9f / 16f) * Mathf.Rad2Deg; // Blender 31,5 mm, 36 mm algılayıcı
        street.transform.position = U(22.5f, -27.5f, 12.4f);
        street.transform.LookAt(U(0.6f, 0f, 5.9f));
        yield return null;
        foreach (var o in Capture(street, "sokak")) yield return o;
    }

    private static IEnumerable<object> Pose(ThirdPersonPlayer player, OrbitCamera orbit, Vector3 blender, Vector3 blenderDir)
    {
        var look = Quaternion.LookRotation(Bolum1Coordinates.ToUnity(blenderDir));
        player.Teleport(Bolum1Coordinates.ToUnity(blender) + Vector3.up * 0.05f, look);
        orbit.Yaw = look.eulerAngles.y;
        orbit.Pitch = 12f;
        for (int i = 0; i < 120; i++) yield return null;
    }

    private static float Share(Color32[] pixels, Func<Color32, bool> match) { return pixels.Count(match) / (float)pixels.Length; }

    // GPU Resident Drawer batchmode'da ilk çizimde kurulur; nesne ve materyal verisi sonraki karelerde yüklenir. Isınmadan alınan
    // görüntüde renkler karışır ya da bina hiç çıkmaz (ölçüldü). Bu yüzden önce birkaç kare boşa çizilir.
    private static IEnumerable<object> Capture(Camera cam, string name)
    {
        var rt = new RenderTexture(1600, 900, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var old = cam.targetTexture;
        cam.targetTexture = rt;
        for (int i = 0; i < 12; i++) { cam.Render(); yield return null; }
        cam.Render();
        cam.targetTexture = old;
        RenderTexture.active = rt;
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        string path = ShotPrefix + name + ".png";
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, tex.EncodeToPNG());
        float sum = 0f;
        var pixels = tex.GetPixels32();
        for (int i = 0; i < pixels.Length; i += 97) sum += pixels[i].r + pixels[i].g + pixels[i].b;
        float mean = sum / (pixels.Length / 97 + 1) / 765f;
        // Bozuk çizimin iki belirtisi: koridorda yeşil duvar kuşağı yok, merdivende bina yerine ufuk rengi görünüyor
        if (name == "koridor") Check(Share(pixels, c => c.g >= c.r - 4 && c.g > c.b + 12) > 0.03f, "koridor görüntüsünde yeşil duvar kuşağı var");
        if (name == "merdiven") Check(Share(pixels, c => Mathf.Abs(c.r - 243) < 4 && Mathf.Abs(c.g - 190) < 4 && Mathf.Abs(c.b - 132) < 4) < 0.05f, "merdiven görüntüsünde bina çizilmiş");
        Check(mean > 0.2f && mean < 0.95f, "görüntü " + path + ", ortalama parlaklık " + F(mean));
        UnityEngine.Object.Destroy(tex);
        rt.Release();
    }
}
