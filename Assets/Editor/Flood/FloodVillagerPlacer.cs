using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using RescueFlood;
using SelVadisi;
using UnityEngine;
using UnityEngine.SceneManagement;

/// Köylü YERLEŞİM PLANI (K-YERLEŞİM kapısı): arkadaşın figür noktalarından 20 kurtarılacak köylünün (grup × 2-4) ve Pad'deki
/// dekor köylülerin yerini hesaplar. Sahneye nesne KOYMAZ, figürleri SİLMEZ, sahneyi DEĞİŞTİRMEZ (yalnız okur ve fizik sorgular).
/// Nokta kaynağı (ReadLayout): sahnede figür varsa onlar (pişmiş veriyle karşılaştırılır), yoksa pişmiş veri (FloodFriendPoints).
/// Sayılar FloodSliceLayout'tan; eşik gevşetme yok: plan tutmazsa ok = false ve rapora "SÖZLEŞME ÖNERİSİ" yazılır.
public static class FloodVillagerPlacer
{
    public struct FriendPerson { public Vector3 position; public float yawDeg; public int group; public string loc; public string name; }
    /// yawDeg: kurtarılacakta grubun yanaşma noktasına, dekorda demire (suya/iskeleye) dönük; clearance: StructureClearance (m).
    public sealed class Spot { public Vector3 position; public float yawDeg; public float clearance; }
    public sealed class Candidate
    {
        public int key; public string loc; public string spotLabel;            // loc "Roof"|"Balcony"; spotLabel "Çatı"|"Balkon"
        public int friendCount;                                                // arkadaşın gruptaki kişi sayısı
        public List<Spot> spots = new List<Spot>();                            // zemine oturtulmuş, aralık ayıklanmış, docka yakından uzağa
        public Vector3 center, top;                                            // center = spots ortalaması + up·1.1; top = en yüksek spot
        public bool hasDock; public Vector3 dock; public float dockYawDeg, dockDistance, dockDepth, dockFlow, minDockDepthUsed;
        public bool visibleFromShore; public Vector3 seenFrom; public string why;
        public int Capacity { get { return Mathf.Min(spots.Count, FloodSliceLayout.GroupSizeMax); } }
        // tablo için ara sayılar (sözleşme dışı)
        public int groundedCount;                                              // GroundSpot'tan ve yapı açıklığından geçen nokta
        public int clearanceDropped;                                           // yapı açıklığı < StructureClearanceMin yüzünden düşen nokta
    }
    public sealed class PlannedGroup
    {
        public Candidate source;
        public List<Spot> spots = new List<Spot>();      // k nokta
        public List<string> variants = new List<string>(); // k varyant, tekrar yok
    }
    public sealed class Plan
    {
        public bool ok; public string failReason;
        public List<PlannedGroup> groups = new List<PlannedGroup>();   // dockDistance artan (= kurtarma sırası)
        public List<Spot> decor = new List<Spot>();
        public List<string> decorVariants = new List<string>();
        public List<Candidate> candidates = new List<Candidate>();      // tüm Roof/Balcony grupları (tablo)
        public int friendPeople; public int visibleGroups; public int rescuableCount;   // friendPeople: plana giren kişi noktası sayısı
        public Layout layout;                                            // noktaların kaynağı
        public string report;                                            // aday tablosu + seçim + uyarılar
    }

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const float ReportEyeRange = 73f;          // SelVadisiMission.reportRange (75) − 2
    private const int EyeCandidatesMax = 240;
    private const float DockDepthFirst = 1.0f, DockDepthSecond = 0.7f;
    private static readonly float[] DockRadii = { 6f, 7f, 8f, 9f, 10f };
    private const float DockAngleStepDeg = 15f;
    private static readonly int[] GroupCountOrder = { 7, 6, 8, 9, 10 };
    /// Köylü kökü ile en yakın statik collider (korkuluk, sütun, duvar) arasındaki en küçük yatay açıklık (m).
    public const float StructureClearanceMin = 0.30f;
    /// Açıklık ölçümünün düşey bandı (köke göre m): ayak altındaki zemin/çatı yüzeyi bandın altında kalır.
    public const float ClearanceBandLow = 0.30f, ClearanceBandHigh = 1.90f;
    private const float ClearanceMax = 0.80f;
    private const string ClearanceDropReason = "yapıya < 0.30 m";

    // Kuru ızgara (Valley analitik: her makinede ve her çağrıda aynı). Yalnız editör önbelleği.
    private static List<Vector3> dryGrid;
    private static readonly RaycastHit[] losHits = new RaycastHit[16];

    // ------------------------------------------------------------------ okuma

    /// Arkadaşın figürlerini okur (kök kapalı olsa da). friendRoot = PeopleAnimator nesnesi (bulunamazsa null).
    public static List<FriendPerson> ReadFriendPeople(Scene scene, out GameObject friendRoot)
    {
        friendRoot = null;
        var list = new List<FriendPerson>();
        PeopleAnimator anim = null;
        foreach (var a in Object.FindObjectsByType<PeopleAnimator>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (a == null || a.gameObject.scene != scene) continue;
            // birden çoksa: sözleşmedeki adı taşıyan, yoksa hiyerarşi yolu en küçük olan (belirlenimci)
            if (anim == null) { anim = a; continue; }
            bool aNamed = a.name == FloodSliceLayout.FriendPeopleRootName, curNamed = anim.name == FloodSliceLayout.FriendPeopleRootName;
            if (aNamed && !curNamed) anim = a;
            else if (aNamed == curNamed && string.CompareOrdinal(PathOf(a.transform), PathOf(anim.transform)) < 0) anim = a;
        }
        if (anim == null || anim.people == null) return list;
        friendRoot = anim.gameObject;
        for (int i = 0; i < anim.people.Count; i++)
        {
            var p = anim.people[i];
            if (p == null || p.root == null) continue;
            string[] parts = p.root.name.Split('_');
            list.Add(new FriendPerson
            {
                position = p.root.position,
                yawDeg = p.root.eulerAngles.y,
                group = p.group,
                loc = parts.Length >= 2 ? parts[1] : "",
                name = p.root.name,
            });
        }
        return list;
    }

    /// Yerleşim noktalarının kaynağı. points: plana giren noktalar; sceneFigures: sahnede okunan figür sayısı (0 = figür yok).
    public sealed class Layout
    {
        public List<FriendPerson> points = new List<FriendPerson>();
        public List<FriendPerson> scenePoints = new List<FriendPerson>();   // sahnedeki figürlerden taze okunan (pişirmek için)
        public GameObject friendRoot;
        public int sceneFigures;
        public bool fromBaked;          // points pişmiş veriden (figür yok ya da figürler pişmiş veriyle aynı)
        public bool bakedExists;
        public string mismatch;         // figür var ve pişmiş veriyle uyuşmuyor / pişmiş veri yok ya da bozuk: neden (yoksa null)
        public string describe;         // rapor metni
    }

    /// Yerleşim noktaları: sahnede figür varsa onlardan (pişmiş veriyle toleransla aynıysa pişmiş değerler kullanılır: figürlü ve
    /// figürsüz kurulum bit bit aynı plana varır), figür yoksa pişmiş veriden. Sahneyi ve dosyayı DEĞİŞTİRMEZ.
    public static Layout ReadLayout(Scene scene)
    {
        var lay = new Layout();
        lay.scenePoints = ReadFriendPeople(scene, out lay.friendRoot);
        lay.sceneFigures = lay.scenePoints.Count;
        var baked = FloodFriendPoints.Load(out string bakedError);
        lay.bakedExists = baked != null;
        if (lay.sceneFigures > 0)
        {
            lay.mismatch = baked == null ? bakedError : FloodFriendPoints.Compare(lay.scenePoints, baked);
            lay.fromBaked = lay.mismatch == null;
            lay.points = lay.fromBaked ? baked : lay.scenePoints;
            lay.describe = "sahnedeki figürler (" + lay.sceneFigures + (lay.fromBaked ? "; pişmiş veriyle aynı" : baked == null ? "; " + bakedError : "; PİŞMİŞ VERİYLE UYUŞMUYOR: " + lay.mismatch) + ")";
        }
        else if (baked != null)
        {
            lay.fromBaked = true;
            lay.points = baked;
            lay.describe = "pişmiş veri (" + baked.Count + " nokta, " + FloodFriendPoints.DataPath + "; sahnede figür yok)";
        }
        else lay.describe = "YOK (sahnede figür yok; " + bakedError + ")";
        return lay;
    }

    /// Sahnede kalan arkadaş figürü: tüm PeopleAnimator'lardaki kökü dolu kişiler. animators = PeopleAnimator sayısı (kapalılar dahil).
    public static int CountFriendFigures(Scene scene, out int animators)
    {
        animators = 0;
        int n = 0;
        foreach (var a in Object.FindObjectsByType<PeopleAnimator>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (a == null || a.gameObject.scene != scene) continue;
            animators++;
            if (a.people == null) continue;
            foreach (var p in a.people) if (p != null && p.root != null) n++;
        }
        return n;
    }

    private static string PathOf(Transform t)
    {
        var sb = new StringBuilder();
        for (var c = t; c != null; c = c.parent) sb.Insert(0, "/" + c.GetSiblingIndex().ToString("D5", Inv));
        return sb.ToString();
    }

    // ------------------------------------------------------------------ fizik yardımcıları

    private static bool Under(Collider c, string prefix)
    {
        if (c == null) return false;
        for (var t = c.transform; t != null; t = t.parent)
            if (t.name.StartsWith(prefix, System.StringComparison.Ordinal)) return true;
        return false;
    }
    private static bool IsStructure(Collider c) { return Under(c, "Yapilar"); }
    private static bool IsWorld(Collider c) { return Under(c, "Arazi") || Under(c, "Yapilar"); }

    /// Işının Arazi/Yapilar'a ilk isabeti.
    private static bool RaycastWorld(Vector3 origin, Vector3 dir, float len, out RaycastHit best)
    {
        best = default;
        float bd = float.PositiveInfinity;
        foreach (var h in Physics.RaycastAll(origin, dir, len, ~0, QueryTriggerInteraction.Ignore))
            if (h.distance < bd && IsWorld(h.collider)) { bd = h.distance; best = h; }
        return bd < float.PositiveInfinity;
    }

    private static bool RayHitsStructure(Vector3 origin, Vector3 dir, float len)
    {
        foreach (var h in Physics.RaycastAll(origin, dir, len, ~0, QueryTriggerInteraction.Ignore))
            if (IsStructure(h.collider)) return true;
        return false;
    }

    private static bool CapsuleTouchesStructure(Vector3 p)
    {
        foreach (var c in Physics.OverlapCapsule(p + Vector3.up * 0.35f, p + Vector3.up * 1.25f, 0.22f, ~0, QueryTriggerInteraction.Ignore))
            if (IsStructure(c)) return true;
        return false;
    }

    /// Kişi noktasını zemine oturtur: kök + up·1.2'den aşağı 3 m Raycast (yalnız adı "Arazi"/"Yapilar" ile başlayan atanın collider'ları);
    /// |isabet.y − kök.y| ≤ 0.6 ve CheckCapsule(p + up·0.35, p + up·1.25, 0.22) Yapilar'a değmiyorsa true.
    public static bool GroundSpot(Vector3 root, out Vector3 ground)
    {
        return GroundSpot(root, out ground, out _);
    }

    private static bool GroundSpot(Vector3 root, out Vector3 ground, out string why)
    {
        ground = root; why = "";
        if (!RaycastWorld(root + Vector3.up * 1.2f, Vector3.down, 3f, out RaycastHit hit)) { why = "zemin yok"; return false; }
        if (Mathf.Abs(hit.point.y - root.y) > 0.6f) { why = "zemin farkı"; return false; }
        ground = hit.point;
        if (CapsuleTouchesStructure(ground)) { why = "yapıya değiyor"; return false; }
        return true;
    }

    private static float HDist(Vector3 a, Vector3 b) { float dx = a.x - b.x, dz = a.z - b.z; return Mathf.Sqrt(dx * dx + dz * dz); }

    /// Statik collider: tetikleyici değil, Rigidbody'ye bağlı değil, köylü / oyuncu / arkadaşın figürleri altında değil.
    public static bool IsStaticObstacle(Collider c)
    {
        if (c == null || c.isTrigger || c.attachedRigidbody != null) return false;
        if (c.GetComponentInParent<FloodVillager>(true) != null || c.GetComponentInParent<ThirdPersonPlayer>(true) != null || c.GetComponentInParent<PeopleAnimator>(true) != null) return false;
        return true;
    }

    /// Kök ekseni çevresinde r yarıçaplı düşey kapsül (kökün ClearanceBandLow..ClearanceBandHigh üstü) bir statik collider'a değiyor mu.
    public static bool ObstacleWithin(Vector3 root, float r)
    {
        r = Mathf.Max(r, 1e-3f);
        foreach (var c in Physics.OverlapCapsule(root + Vector3.up * (ClearanceBandLow + r), root + Vector3.up * (ClearanceBandHigh - r), r, ~0, QueryTriggerInteraction.Ignore))
            if (IsStaticObstacle(c)) return true;
        return false;
    }

    /// Kökten en yakın statik collider'a yatay açıklık (m; bant içinde, ikiye bölmeyle ±1 mm). Hiçbir şey yoksa ClearanceMax (0.80).
    public static float StructureClearance(Vector3 root)
    {
        if (!ObstacleWithin(root, ClearanceMax)) return ClearanceMax;
        float lo = 0f, hi = ClearanceMax;
        while (hi - lo > 1e-3f)
        {
            float mid = 0.5f * (lo + hi);
            if (ObstacleWithin(root, mid)) hi = mid; else lo = mid;
        }
        return lo;
    }

    /// from'dan to'ya yatay yön (derece, dünya y; +z = 0).
    public static float YawTo(Vector3 from, Vector3 to)
    {
        float dx = to.x - from.x, dz = to.z - from.z;
        return dx * dx + dz * dz < 1e-8f ? 0f : Mathf.Atan2(dx, dz) * Mathf.Rad2Deg;
    }

    // ------------------------------------------------------------------ yanaşma

    public static bool FindDock(Vector3 center, Vector3 mooring, float minDockDepth, out Vector3 dock, out float dockYawDeg, out string why)
    {
        dock = Vector3.zero; dockYawDeg = 0f;
        Physics.SyncTransforms();
        int[] fail = new int[6];
        int total = 0;
        float best = float.PositiveInfinity;
        Vector3 half = FloodBoatSpec.HullSize * 0.5f;
        foreach (float r in DockRadii)
            for (float deg = 0f; deg < 359.9f; deg += DockAngleStepDeg)
            {
                total++;
                float th = deg * Mathf.Deg2Rad;
                Vector3 radial = new Vector3(Mathf.Cos(th), 0f, Mathf.Sin(th));
                Vector3 tangent = new Vector3(-radial.z, 0f, radial.x);
                float x = center.x + r * radial.x, z = center.z + r * radial.z;
                Vector3 P = new Vector3(x, Valley.WaterLevel(z), z);
                // (a) derinlik
                if (!(Valley.Depth(x, z) >= minDockDepth)) { fail[0]++; continue; }
                // (b) teğet ±2.3 m (pruva/kıç) derinliği
                if (!(Valley.Depth(x + tangent.x * 2.3f, z + tangent.z * 2.3f) >= 0.9f && Valley.Depth(x - tangent.x * 2.3f, z - tangent.z * 2.3f) >= 0.9f)) { fail[1]++; continue; }
                // (c) akıntı
                if (!(Valley.Flow(x, z).magnitude <= 1.5f)) { fail[2]++; continue; }
                // (d) gövde kutusu Arazi/Yapilar'a çarpmaz
                bool boxHit = false;
                foreach (var c in Physics.OverlapBox(P + Vector3.up * 0.42f, half, Quaternion.LookRotation(tangent, Vector3.up), ~0, QueryTriggerInteraction.Ignore))
                    if (IsWorld(c)) { boxHit = true; break; }
                if (boxHit) { fail[3]++; continue; }
                // (e) üstü açık (saçak/balkon/çatı altı değil)
                if (RayHitsStructure(P + Vector3.up * 8f, Vector3.down, 8f)) { fail[4]++; continue; }
                // (f) dışa doğru 4 m açık
                if (RayHitsStructure(P + Vector3.up * 0.6f, radial, 4f)) { fail[5]++; continue; }
                float score = HDist(P, mooring);
                if (score < best)
                {
                    best = score;
                    dock = P;
                    // pruva akıntıya karşı (akıntı yoksa +z'ye yakın olan teğet)
                    Vector2 flow = Valley.Flow(x, z);
                    float against = -(tangent.x * flow.x + tangent.z * flow.y);
                    Vector3 bow = (Mathf.Abs(against) > 1e-4f ? against > 0f : tangent.z >= 0f) ? tangent : -tangent;
                    dockYawDeg = Mathf.Atan2(bow.x, bow.z) * Mathf.Rad2Deg;
                }
            }
        if (best < float.PositiveInfinity) { why = ""; return true; }
        why = "yanaşma yok (" + total + " aday; a derinlik " + fail[0] + ", b uç derinliği " + fail[1] + ", c akıntı " + fail[2] +
              ", d gövde çarpıyor " + fail[3] + ", e üstü kapalı " + fail[4] + ", f dışı kapalı " + fail[5] + ")";
        return false;
    }

    // ------------------------------------------------------------------ görüş

    private static List<Vector3> DryGrid()
    {
        if (dryGrid != null) return dryGrid;
        var dry = new List<Vector3>();
        for (float x = -520f; x <= 520f; x += 3f)
            for (float z = -760f; z <= 760f; z += 3f)
                if (Valley.Depth(x, z) < -0.3f) dry.Add(new Vector3(x, Valley.TerrainHeight(x, z), z));
        dryGrid = dry;
        return dry;
    }

    private static bool SeenFrom(Vector3 eye, IList<Vector3> memberRoots, Transform ignoreRoot)
    {
        if (memberRoots.Count == 0) return true;
        for (int m = 0; m < memberRoots.Count; m++)
        {
            Vector3 d = memberRoots[m] + Vector3.up * 1.6f - eye;
            float len = d.magnitude;
            if (len < 0.3f) return true;
            int n = Physics.RaycastNonAlloc(eye, d / len, losHits, len - 0.25f, ~0, QueryTriggerInteraction.Ignore);
            bool blocked = false;
            for (int i = 0; i < n && !blocked; i++)
                blocked = ignoreRoot == null || !losHits[i].collider.transform.IsChildOf(ignoreRoot);
            if (!blocked) return true;
        }
        return false;
    }

    /// SelVadisiVerify/SelVadisiMission görüş kuralı. ignoreRoot = oyuncu kökü (collider'ları sayılmaz).
    /// Göz adayları: en yakın kuru nokta (yatay ≤ 73 m ise), sonra göze 3B ≤ 73 m kuru noktalar (yatay yakından uzağa, en çok 240, seyreltilmiş).
    public static bool VisibleFromShore(IList<Vector3> memberRoots, Transform ignoreRoot, out Vector3 eye)
    {
        eye = Vector3.zero;
        if (memberRoots == null || memberRoots.Count == 0) return false;
        Physics.SyncTransforms();
        Vector3 c = Vector3.zero;
        for (int i = 0; i < memberRoots.Count; i++) c += memberRoots[i];
        c = c / memberRoots.Count + Vector3.up * 1.1f;

        var dry = DryGrid();
        Vector3 nearest = Vector3.zero; float bd = float.PositiveInfinity;
        foreach (var p in dry)
        {
            float dx = p.x - c.x, dz = p.z - c.z, d = dx * dx + dz * dz;
            if (d < bd) { bd = d; nearest = p; }
        }
        if (bd < float.PositiveInfinity && Mathf.Sqrt(bd) <= ReportEyeRange)
        {
            Vector3 e = nearest + Vector3.up * 1.4f;
            if (SeenFrom(e, memberRoots, ignoreRoot)) { eye = e; return true; }
        }
        float r2 = ReportEyeRange * ReportEyeRange;
        var near = dry.Where(p => (p + Vector3.up * 1.4f - c).sqrMagnitude <= r2)
                      .OrderBy(p => (p.x - c.x) * (p.x - c.x) + (p.z - c.z) * (p.z - c.z)).ToList();
        if (near.Count > EyeCandidatesMax)
        {
            float step = near.Count / (float)EyeCandidatesMax;
            near = Enumerable.Range(0, EyeCandidatesMax).Select(k => near[Mathf.Min(near.Count - 1, Mathf.FloorToInt(k * step))]).ToList();
        }
        foreach (var cand in near)
        {
            Vector3 e = cand + Vector3.up * 1.4f;
            if (SeenFrom(e, memberRoots, ignoreRoot)) { eye = e; return true; }
        }
        return false;
    }

    // ------------------------------------------------------------------ adaylar

    public static List<Candidate> Candidates(List<FriendPerson> people, Vector3 mooring, Transform ignoreRoot)
    {
        Physics.SyncTransforms();
        var result = new List<Candidate>();
        var byKey = new SortedDictionary<int, List<FriendPerson>>();
        foreach (var p in people)
        {
            if (p.group < 0 || (p.loc != "Roof" && p.loc != "Balcony")) continue;
            if (!byKey.TryGetValue(p.group, out var l)) { l = new List<FriendPerson>(); byKey[p.group] = l; }
            l.Add(p);
        }
        foreach (var kv in byKey)
        {
            var members = kv.Value;
            var c = new Candidate
            {
                key = kv.Key, loc = members[0].loc, spotLabel = members[0].loc == "Roof" ? "Çatı" : "Balkon",
                friendCount = members.Count, why = "",
            };
            var reasons = new List<string>();
            var grounded = new List<Spot>();
            var dropped = new Dictionary<string, int>();
            foreach (var m in members)
            {
                // zemin + kapsül (GroundSpot), sonra korkuluk/sütun/duvar açıklığı ≥ StructureClearanceMin
                bool okSpot = GroundSpot(m.position, out Vector3 g, out string gw);
                if (okSpot && ObstacleWithin(g, StructureClearanceMin)) { okSpot = false; gw = ClearanceDropReason; c.clearanceDropped++; }
                if (okSpot) grounded.Add(new Spot { position = g, yawDeg = m.yawDeg, clearance = StructureClearance(g) });
                else dropped[gw] = (dropped.TryGetValue(gw, out int n) ? n : 0) + 1;
            }
            c.groundedCount = grounded.Count;
            if (dropped.Count > 0) reasons.Add("düşen nokta: " + string.Join(", ", dropped.OrderBy(d => d.Key, System.StringComparer.Ordinal).Select(d => d.Key + " ×" + d.Value)));
            if (grounded.Count == 0)
            {
                reasons.Insert(0, "nokta yok");
                c.center = Mean(members.Select(m => m.position)) + Vector3.up * 1.1f;
                c.top = c.center;
                c.why = string.Join("; ", reasons);
                result.Add(c);
                continue;
            }

            Vector3 tmpCenter = Mean(grounded.Select(s => s.position)) + Vector3.up * 1.1f;
            c.minDockDepthUsed = DockDepthFirst;
            c.hasDock = FindDock(tmpCenter, mooring, DockDepthFirst, out c.dock, out c.dockYawDeg, out string dockWhy);
            if (!c.hasDock)
            {
                c.minDockDepthUsed = DockDepthSecond;
                c.hasDock = FindDock(tmpCenter, mooring, DockDepthSecond, out c.dock, out c.dockYawDeg, out string dockWhy2);
                if (!c.hasDock) reasons.Add(dockWhy2 + " [derinlik 0.7 ile; 1.0 ile: " + dockWhy + "]");
            }

            // docka (yoksa demire) yatay yakından uzağa; açgözlü aralık ayıklaması
            Vector3 sortFrom = c.hasDock ? c.dock : mooring;
            var ordered = grounded.Select((s, i) => new { s, i }).OrderBy(a => HDist(a.s.position, sortFrom)).ThenBy(a => a.i).Select(a => a.s).ToList();
            foreach (var s in ordered)
            {
                bool tooClose = false;
                foreach (var a in c.spots) if (HDist(a.position, s.position) < FloodSliceLayout.SpotMinSpacing) { tooClose = true; break; }
                if (!tooClose) c.spots.Add(s);
            }
            // her köylü kendi grubunun yanaşma noktasına (bota/suya) dönük; yanaşma yoksa arkadaşın figür yönü kalır (grup zaten uygun değil)
            if (c.hasDock) foreach (var s in c.spots) s.yawDeg = YawTo(s.position, c.dock);
            if (c.spots.Count < grounded.Count) reasons.Add("aralık ayıklaması " + grounded.Count + " → " + c.spots.Count);
            if (c.spots.Count < FloodSliceLayout.GroupSizeMin) reasons.Insert(0, "aralık sonrası nokta < " + FloodSliceLayout.GroupSizeMin);

            c.center = Mean(c.spots.Select(s => s.position)) + Vector3.up * 1.1f;
            c.top = c.spots[0].position;
            foreach (var s in c.spots) if (s.position.y > c.top.y) c.top = s.position;
            c.visibleFromShore = VisibleFromShore(c.spots.Select(s => s.position).ToList(), ignoreRoot, out c.seenFrom);
            if (c.hasDock)
            {
                c.dockDistance = HDist(c.dock, mooring);
                c.dockDepth = Valley.Depth(c.dock.x, c.dock.z);
                c.dockFlow = Valley.Flow(c.dock.x, c.dock.z).magnitude;
                if (c.dockDistance > FloodSliceLayout.DockDistanceMax) reasons.Add("uzak (" + c.dockDistance.ToString("F0", Inv) + " m > " + FloodSliceLayout.DockDistanceMax.ToString("F0", Inv) + ")");
            }
            if (!c.visibleFromShore) reasons.Add("kıyıdan görünmez");
            c.why = string.Join("; ", reasons);
            result.Add(c);
        }
        return result;
    }

    private static Vector3 Mean(IEnumerable<Vector3> pts)
    {
        Vector3 s = Vector3.zero; int n = 0;
        foreach (var p in pts) { s += p; n++; }
        return n > 0 ? s / n : s;
    }

    private static bool Eligible(Candidate c, float dockMax)
    {
        return c.spots.Count >= FloodSliceLayout.GroupSizeMin && c.hasDock && c.dockDistance <= dockMax;
    }

    // ------------------------------------------------------------------ plan

    /// Tam plan. desk/spawn/boarding: dekor uzaklık kuralları için. Sahneyi DEĞİŞTİRMEZ.
    public static Plan MakePlan(Scene scene, Vector3 mooring, Vector3 desk, Vector3 spawn, Vector3 boardingSpot)
    {
        var plan = new Plan { failReason = "" };
        var sb = new StringBuilder();
        var warnings = new List<string>();
        Physics.SyncTransforms();

        var layout = ReadLayout(scene);
        var people = layout.points;
        GameObject friendRoot = layout.friendRoot;
        plan.layout = layout;
        plan.friendPeople = people.Count;
        if (people.Count == 0)
        {
            plan.ok = false;
            plan.failReason = "kişi noktası yok";
            sb.AppendLine("YERLEŞİM PLANI: kişi noktası yok — kaynak " + layout.describe + " (PeopleAnimator " + (friendRoot != null ? "boş" : "bulunamadı") +
                          "; haritayı yeniden üretin: Rescue Team > Sel Vadisi > Haritayı Yeniden Üret ve Görevi Kur)");
            plan.report = sb.ToString();
            return plan;
        }

        Transform ignoreRoot = null;
        foreach (var tp in Object.FindObjectsByType<ThirdPersonPlayer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (tp != null && tp.gameObject.scene == scene) { ignoreRoot = tp.transform; break; }

        plan.candidates = Candidates(people, mooring, ignoreRoot);
        var eligible = plan.candidates.Where(c => Eligible(c, FloodSliceLayout.DockDistanceMax)).OrderBy(c => c.dockDistance).ThenBy(c => c.key).ToList();
        var eligibleVisible = eligible.Where(c => c.visibleFromShore).ToList();

        // ---- seçim: G sırayla 7, 6, 8, 9, 10 ----
        List<Candidate> chosen = null;
        int G = 0, V = 0;
        foreach (int g in GroupCountOrder)
        {
            int v = FloodSliceLayout.VisibleGroupsMin(g);
            var pick = eligibleVisible.Take(v).ToList();
            if (pick.Count < v) continue;
            pick.AddRange(eligible.Where(c => !pick.Contains(c)).Take(g - v));
            if (pick.Count != g) continue;
            if (pick.Sum(c => c.Capacity) < FloodSliceLayout.RescuePeople) continue;
            chosen = pick; G = g; V = v;
            break;
        }
        bool strict = chosen != null;
        if (!strict)
        {
            // En yakın uygulanabilir plan (yalnız rapor için; ok = false): önce görünürler, sonra kalan uygun adaylar; en çok RescueGroupsWarnMax grup.
            chosen = eligibleVisible.Concat(eligible.Where(c => !c.visibleFromShore)).Take(FloodSliceLayout.RescueGroupsWarnMax).ToList();
            // 20 kişiye yeten en küçük önek (görünür kotasını bozmadan kısaltılamıyorsa hepsi kalır)
            int need = 0, cap = 0;
            for (int i = 0; i < chosen.Count && cap < FloodSliceLayout.RescuePeople; i++) { cap += chosen[i].Capacity; need = i + 1; }
            if (cap >= FloodSliceLayout.RescuePeople && need >= FloodSliceLayout.RescueGroupsMin) chosen = chosen.Take(need).ToList();
            G = chosen.Count;
            V = FloodSliceLayout.VisibleGroupsMin(G);
        }
        chosen = chosen.OrderBy(c => c.dockDistance).ThenBy(c => c.key).ToList();

        // ---- dağıtım: her gruba 2, kalan yakından uzağa tur tur ----
        int[] k = new int[chosen.Count];
        int placed = 0;
        for (int i = 0; i < chosen.Count; i++) { k[i] = Mathf.Min(FloodSliceLayout.GroupSizeMin, chosen[i].Capacity); placed += k[i]; }
        bool progress = true;
        while (placed < FloodSliceLayout.RescuePeople && progress)
        {
            progress = false;
            for (int i = 0; i < chosen.Count && placed < FloodSliceLayout.RescuePeople; i++)
                if (k[i] < chosen[i].Capacity) { k[i]++; placed++; progress = true; }
        }

        // ---- varyantlar: genel sayaç; grupta çakışırsa ilerlet ----
        int vc = 0;
        for (int i = 0; i < chosen.Count; i++)
        {
            var pg = new PlannedGroup { source = chosen[i] };
            for (int j = 0; j < k[i]; j++)
            {
                pg.spots.Add(chosen[i].spots[j]);
                for (int step = 0; step < FloodSliceLayout.VillagerVariantCount && pg.variants.Contains(FloodSliceLayout.VillagerVariant(vc)); step++) vc++;
                pg.variants.Add(FloodSliceLayout.VillagerVariant(vc));
                vc++;
            }
            plan.groups.Add(pg);
        }
        plan.rescuableCount = placed;
        plan.visibleGroups = chosen.Count(c => c.visibleFromShore);

        // ---- dekor: Pad noktaları ----
        var decorCand = new List<Spot>();
        int padPeople = 0;
        var decorDrop = new Dictionary<string, int>();
        foreach (var p in people)
        {
            if (p.loc != "Pad") continue;
            padPeople++;
            string why = null;
            if (!GroundSpot(p.position, out Vector3 g, out string gw)) why = "zemin: " + gw;
            else if (ObstacleWithin(g, StructureClearanceMin)) why = ClearanceDropReason;
            else if (HDist(g, desk) < 2.5f) why = "masaya < 2.5";
            else if (HDist(g, spawn) < 2.5f) why = "doğmaya < 2.5";
            else if (HDist(g, boardingSpot) < 2.5f) why = "binişe < 2.5";
            else if (Valley.Depth(g.x, g.z) > -0.5f) why = "suya yakın (Depth > −0.5)";
            else
                for (int i = 0; i < FloodSliceLayout.DropPointCount; i++)
                    if (HDist(g, FloodSliceLayout.DropPointBase(i)) < 1.5f) { why = "indirme noktasına < 1.5"; break; }
            if (why != null) { decorDrop[why] = (decorDrop.TryGetValue(why, out int n) ? n : 0) + 1; continue; }
            decorCand.Add(new Spot { position = g, yawDeg = YawTo(g, mooring), clearance = StructureClearance(g) });   // suya / iskeleye (demire) dönük
        }
        int spacingDrop = 0;
        foreach (var s in decorCand.Select((s, i) => new { s, i }).OrderBy(a => HDist(a.s.position, desk)).ThenBy(a => a.i).Select(a => a.s))
        {
            bool tooClose = false;
            foreach (var a in plan.decor) if (HDist(a.position, s.position) < FloodSliceLayout.DecorMinSpacing) { tooClose = true; break; }
            if (tooClose) { spacingDrop++; continue; }
            if (plan.decor.Count >= FloodSliceLayout.DecorPeopleMax) break;
            plan.decor.Add(s);
        }
        foreach (var s in plan.decor) plan.decorVariants.Add(FloodSliceLayout.VillagerVariant(vc++));
        if (plan.decor.Count < FloodSliceLayout.DecorPeopleMin)
            warnings.Add("UYARI dekor köylü " + plan.decor.Count + " < " + FloodSliceLayout.DecorPeopleMin);

        // ---- sonuç ----
        int sumCap = chosen.Sum(c => c.Capacity);
        var fails = new List<string>();
        if (!strict)
            fails.Add("seçim tutmadı: uygun aday " + eligible.Count + ", görünür uygun " + eligibleVisible.Count + ", Σ kapasite (tüm uygun) " + eligible.Sum(c => c.Capacity));
        if (G < FloodSliceLayout.RescueGroupsMin || G > FloodSliceLayout.RescueGroupsWarnMax)
            fails.Add("grup sayısı " + G + " ∉ [" + FloodSliceLayout.RescueGroupsMin + ", " + FloodSliceLayout.RescueGroupsWarnMax + "]");
        if (placed != FloodSliceLayout.RescuePeople) fails.Add("Σ kişi " + placed + " ≠ " + FloodSliceLayout.RescuePeople);
        if (plan.visibleGroups < V) fails.Add("görünür seçilen " + plan.visibleGroups + " < " + V);
        plan.ok = fails.Count == 0;
        plan.failReason = string.Join("; ", fails);
        if (plan.ok && G > FloodSliceLayout.RescueGroupsMax)
            warnings.Add("UYARI grup sayısı " + G + " (hedef " + FloodSliceLayout.RescueGroupsMin + "-" + FloodSliceLayout.RescueGroupsMax + "): 7 ve 6 grupla görünürlük kotası ya da Σ kapasite ≥ " + FloodSliceLayout.RescuePeople + " tutmadı");

        // ---- rapor ----
        sb.AppendLine("YERLEŞİM PLANI (K-YERLEŞİM) — demir " + V3(mooring) + ", figür kökü " + (friendRoot != null ? "'" + friendRoot.name + "' (" + (friendRoot.activeInHierarchy ? "açık" : "kapalı") + ")" : "yok") +
                      ", nokta kaynağı " + layout.describe + ", kişi noktası " + people.Count + " (Roof " + people.Count(p => p.loc == "Roof") + ", Balcony " + people.Count(p => p.loc == "Balcony") + ", Pad " + padPeople + ")");
        sb.AppendLine("Aday tablosu (Roof/Balcony, group ≥ 0): " + plan.candidates.Count + " grup; uygun (nokta ≥ " + FloodSliceLayout.GroupSizeMin + ", yanaşma var, ≤ " +
                      FloodSliceLayout.DockDistanceMax.ToString("F0", Inv) + " m) " + eligible.Count + ", bunların görünürü " + eligibleVisible.Count + ", Σ kapasite " + eligible.Sum(c => c.Capacity));
        sb.AppendLine("  key | yer    | arkadaş | zemin | nokta | yanaşma | demire m (yön) | derinlik | akıntı | minDerinlik | görünür | neden");
        foreach (var c in plan.candidates.OrderBy(c => c.hasDock ? 0 : 1).ThenBy(c => c.hasDock ? c.dockDistance : HDist(c.center, mooring)).ThenBy(c => c.key))
        {
            sb.AppendLine("  " + c.key.ToString(Inv).PadLeft(3) + " | " + c.spotLabel.PadRight(6) + " | " + c.friendCount.ToString(Inv).PadLeft(7) + " | " +
                c.groundedCount.ToString(Inv).PadLeft(5) + " | " + c.spots.Count.ToString(Inv).PadLeft(5) + " | " + (c.hasDock ? "var    " : "YOK    ") + " | " +
                (c.hasDock ? (c.dockDistance.ToString("F0", Inv) + " " + Compass(mooring, c.dock)).PadLeft(14) : ("(" + HDist(c.center, mooring).ToString("F0", Inv) + " " + Compass(mooring, c.center) + ")").PadLeft(14)) + " | " +
                (c.hasDock ? c.dockDepth.ToString("F2", Inv).PadLeft(8) : "       -") + " | " + (c.hasDock ? c.dockFlow.ToString("F2", Inv).PadLeft(6) : "     -") + " | " +
                (c.groundedCount > 0 ? c.minDockDepthUsed.ToString("F1", Inv).PadLeft(11) : "          -") + " | " + (c.visibleFromShore ? "evet   " : "hayır  ") + " | " + c.why);
        }
        sb.AppendLine("Seçim: G = " + G + (strict ? "" : " (KURAL DIŞI: en yakın uygulanabilir plan)") + ", V (görünür kotası) = " + V + ", görünür seçilen = " + plan.visibleGroups +
                      ", Σ kapasite = " + sumCap + ", Σ kişi = " + placed + " / " + FloodSliceLayout.RescuePeople + " → " + (plan.ok ? "PLAN OK" : "PLAN TUTMADI: " + plan.failReason));
        sb.AppendLine("Grup tablosu (kurtarma sırası = demire uzaklık artan):");
        sb.AppendLine("  sıra | key | yer    | k | demire m (yön) | yanaşma noktası (x, y, z) / yaw | merkez (x, y, z) | yanaşma-merkez m | görünür | yapı açıklığı m (kişi başı) | varyantlar");
        for (int i = 0; i < plan.groups.Count; i++)
        {
            var pg = plan.groups[i]; var c = pg.source;
            sb.AppendLine("  " + (i + 1).ToString(Inv).PadLeft(4) + " | " + c.key.ToString(Inv).PadLeft(3) + " | " + c.spotLabel.PadRight(6) + " | " + pg.spots.Count + " | " +
                (c.dockDistance.ToString("F0", Inv) + " " + Compass(mooring, c.dock)).PadLeft(14) + " | " + V3(c.dock) + " / " + c.dockYawDeg.ToString("F0", Inv) + "° | " + V3(c.center) + " | " +
                HDist(c.dock, c.center).ToString("F1", Inv) + " | " + (c.visibleFromShore ? "evet" : "hayır") + " | " + string.Join("/", pg.spots.Select(s => s.clearance.ToString("F2", Inv))) + " | " + string.Join(", ", pg.variants));
        }
        int clearDropped = plan.candidates.Sum(c => c.clearanceDropped);
        sb.AppendLine("Yapı açıklığı (kök ekseni çevresinde " + ClearanceBandLow.ToString("F2", Inv) + ".." + ClearanceBandHigh.ToString("F2", Inv) + " m bandında en yakın statik collider ≥ " + StructureClearanceMin.ToString("F2", Inv) +
                      " m): adaylarda düşen nokta " + clearDropped + " (" + string.Join(", ", plan.candidates.Where(c => c.clearanceDropped > 0).Select(c => "key " + c.key + " ×" + c.clearanceDropped)) + ")" +
                      (plan.groups.Count > 0 ? ", yerleşen en küçük " + plan.groups.SelectMany(g => g.spots).Min(s => s.clearance).ToString("F2", Inv) + " m" : "") +
                      (plan.decor.Count > 0 ? ", dekor en küçük " + plan.decor.Min(s => s.clearance).ToString("F2", Inv) + " m" : ""));
        sb.AppendLine("Dekor (Pad): arkadaşın Pad noktası " + padPeople + ", koşulları geçen " + decorCand.Count + ", aralıkla elenen " + spacingDrop + ", seçilen " + plan.decor.Count +
                      (decorDrop.Count > 0 ? " | elenenler: " + string.Join(", ", decorDrop.OrderBy(d => d.Key, System.StringComparer.Ordinal).Select(d => d.Key + " ×" + d.Value)) : ""));
        for (int i = 0; i < plan.decor.Count; i++)
            sb.AppendLine("  dekor " + (i + 1) + ": " + V3(plan.decor[i].position) + " yaw " + plan.decor[i].yawDeg.ToString("F0", Inv) + "° masaya " + HDist(plan.decor[i].position, desk).ToString("F1", Inv) + " m, yapı açıklığı " + plan.decor[i].clearance.ToString("F2", Inv) + " m — " + plan.decorVariants[i]);
        foreach (string w in warnings) sb.AppendLine(w);
        if (!plan.ok)
        {
            sb.AppendLine("SÖZLEŞME ÖNERİSİ: yerleşim planı tutmadı (" + plan.failReason + "). Uygun aday " + eligible.Count + ", görünür " + eligibleVisible.Count +
                          ", Σ kapasite " + eligible.Sum(c => c.Capacity) + ". DockDistanceMax'e göre (uygun aday / görünür / Σ kapasite):");
            foreach (float dm in new[] { 300f, 400f, 500f, 600f })
            {
                var e = plan.candidates.Where(c => Eligible(c, dm)).ToList();
                sb.AppendLine("  DockDistanceMax " + dm.ToString("F0", Inv) + ": uygun " + e.Count + ", görünür " + e.Count(c => c.visibleFromShore) + ", Σ kapasite " + e.Sum(c => c.Capacity));
            }
        }
        plan.report = sb.ToString();
        return plan;
    }

    // ------------------------------------------------------------------ rapor yardımcıları

    /// a'dan b'ye pusula yönü (K = +z, D = +x).
    public static string Compass(Vector3 a, Vector3 b)
    {
        float dx = b.x - a.x, dz = b.z - a.z;
        if (dx * dx + dz * dz < 1e-6f) return "-";
        float ang = Mathf.Atan2(dx, dz) * Mathf.Rad2Deg;
        int idx = Mathf.RoundToInt(Mathf.Repeat(ang, 360f) / 45f) % 8;
        return new[] { "K", "KD", "D", "GD", "G", "GB", "B", "KB" }[idx];
    }

    private static string V3(Vector3 v) { return "(" + v.x.ToString("F1", Inv) + ", " + v.y.ToString("F1", Inv) + ", " + v.z.ToString("F1", Inv) + ")"; }
}
