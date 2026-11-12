using System.Collections.Generic;
using SelVadisi;
using UnityEngine;

namespace RescueFlood
{
    /// Kurtarma yöneticisi: sıralı hedef gruplar (demire yakından uzağa), E ile bota alma / Pad'de indirme, sayaç, mavi hedef işareti,
    /// bot güvenliği (alabora / sınır / sıkışma → demire çek) ve demir yakınında girdisiz bekleyen botu kendiliğinden demirleme.
    /// Statik alan yok (FloodLink hariç); referanslar ve ayarlar serileşir, çalışma durumu OnEnable'da sıfırlanır.
    [DefaultExecutionOrder(-50)]
    public sealed class FloodRescueDirector : MonoBehaviour, IFloodRescueProgress
    {
        public FloodBoat boat;
        public FloodBoatSeat seat;
        public FloodPassengers passengers;
        public FloodVillagerRoster roster;        // null olabilir (yerleşim başarısız)
        public Vector3 mooringPoint;
        public float mooringYawDeg;
        public Transform[] dropPoints;            // 24 nokta (kurucu atar)
        public Material targetMarkerMaterial;
        public float loadRange = 13f, dockMaxSpeed = 1.2f, unloadRange = 6f;
        public float capsizeUpDot = 0.3f, capsizeSeconds = 3f, stuckSeconds = 4f, boundsMargin = 30f;
        [Tooltip("Oyuncu koltukta, gaz/dümen ~0 ve bot demire bu kadar yakınken (m) autoMoorDelay sn sonra bot kendiliğinden demirlenir; girdi gelince yeniden sürülür.")]
        public float autoMoorRange = 6f;
        public float autoMoorDelay = 1.5f, autoMoorInputEps = 0.05f;
        public float markerHeight = 3.0f;

        public const string HintBoard = "E: Bota bin";
        public const string HintExit = "E: Bottan in";
        public const string HintLoadPrefix = "E: Bota al (";                  // + n + " kişi)"
        public const string HintUnloadPrefix = "E: Kurtarılanları indir (";   // + n + " kişi)"
        public const string HintLoading = "Bota biniyorlar…";
        public const string HintUnloading = "Kurtarılanlar iniyor…";
        public const string NoticeStart = "Kıyıdaki kurtarma botuyla mavi işaretli yerdeki mahsur kalanları kurtar.";
        public const string NoticeGroupDone = "Grup kurtarma alanında. Sıradaki: mavi işaret. Masada rapor da verebilirsin.";
        public const string NoticeAllDone = "Herkes kurtarıldı! Koordinasyon masasına dön.";
        public const string NoticeRecovered = "Bot kurtarma alanına çekildi.";
        public const string MarkerName = "Flood_HedefIsareti";

        private enum Op { None, Load, Unload }

        // ---- çalışma durumu (serileşmez; OnEnable sıfırlar) ----
        private readonly HashSet<int> touched = new HashSet<int>();
        private readonly List<IFloodRescuable> targetMembers = new List<IFloodRescuable>();
        private readonly List<IFloodRescuable> pick = new List<IFloodRescuable>();
        private readonly List<Transform> dropPick = new List<Transform>();
        private readonly List<int> dropPickIndex = new List<int>();
        private bool[] dropUsed = new bool[0];
        private int delivered, targetIndex = -1, recoveries;
        private Op op;
        private float capsizeTimer, stuckTimer, idleTimer;
        private bool autoMoored, probing, subscribed;
        private GameObject marker;
        private Transform markerBall;

        // ---- IFloodRescueProgress ----
        public int TargetCount { get { return roster != null && roster.isActiveAndEnabled ? roster.Rescuables.Count : 0; } }
        public int Delivered { get { return delivered; } }
        /// Botta oturan + bota aktarımda olan (indirme uçuşundaki kişi inene kadar zaten "oturan" sayılır; iki kez sayılmaz).
        public int Aboard { get { return passengers == null ? 0 : passengers.Count + (op == Op.Unload ? 0 : passengers.InFlight); } }
        public bool AllDelivered { get { int n = TargetCount; return n > 0 && delivered >= n; } }
        public string TargetLabel
        {
            get
            {
                var g = TargetGroup;
                if (g == null) return "";
                int left = 0;
                foreach (var m in g.members) if (m != null && m.Pose != RescuePose.Delivered) left++;
                return g.spotLabel + " · " + left + " kişi";
            }
        }
        public int TargetGroupKey { get { var g = TargetGroup; return g != null ? g.key : int.MinValue; } }
        public bool TargetTouched { get { var g = TargetGroup; return g != null && touched.Contains(g.key); } }
        public int GroupsDelivered
        {
            get
            {
                if (roster == null || roster.groups == null) return 0;
                int n = 0;
                foreach (var g in roster.groups) if (GroupDelivered(g)) n++;
                return n;
            }
        }
        public bool IsGroupTouched(int groupKey) { return touched.Contains(groupKey); }

        // ---- ek ----
        public bool HasTarget { get { return TargetGroup != null; } }
        public int TargetIndex { get { return TargetGroup != null ? targetIndex : -1; } }
        public Vector3 TargetCenter { get { var g = TargetGroup; return g != null ? g.center : Vector3.zero; } }
        public Vector3 DockPoint { get { var g = TargetGroup; return g != null ? g.dockPoint : Vector3.zero; } }
        public float DockYawDeg { get { var g = TargetGroup; return g != null ? g.dockYawDeg : 0f; } }
        public IReadOnlyList<IFloodRescuable> TargetMembers { get { return targetMembers; } }
        public int RemainingAtSpot
        {
            get
            {
                var g = TargetGroup;
                if (g == null) return 0;
                int n = 0;
                foreach (var m in g.members) if (m != null && m.Pose == RescuePose.Waiting) n++;
                return n;
            }
        }
        public int Recoveries { get { return recoveries; } }
        public Vector3 MarkerPosition { get { var g = TargetGroup; return g != null ? g.top + Vector3.up * markerHeight : Vector3.zero; } }
        /// Bindirme/indirme aktarımı sürüyor (hakem bu sırada eylem sunmaz).
        public bool Busy { get { return op != Op.None || (passengers != null && passengers.Busy); } }
        public bool Unloading { get { return op == Op.Unload; } }
        /// Bot, girdisiz beklediği için yönetici tarafından demire bağlandı (girdi gelince çözülür).
        public bool AutoMoored { get { return autoMoored; } }

        private FloodRescueGroup TargetGroup
        {
            get
            {
                if (roster == null || roster.groups == null || targetIndex < 0 || targetIndex >= roster.groups.Count) return null;
                return roster.groups[targetIndex];
            }
        }

        private static bool GroupDelivered(FloodRescueGroup g)
        {
            if (g == null || g.members == null) return false;
            int n = 0;
            foreach (var m in g.members)
            {
                if (m == null) continue;
                if (m.Pose != RescuePose.Delivered) return false;
                n++;
            }
            return n > 0;
        }

        private static float HDist(Vector3 a, Vector3 b) { float dx = a.x - b.x, dz = a.z - b.z; return Mathf.Sqrt(dx * dx + dz * dz); }

        private void OnEnable()
        {
            FloodLink.Progress = this;
            touched.Clear(); targetMembers.Clear(); pick.Clear(); dropPick.Clear(); dropPickIndex.Clear();
            dropUsed = new bool[dropPoints != null ? dropPoints.Length : 0];
            delivered = 0; targetIndex = -1; recoveries = 0;
            op = Op.None;
            capsizeTimer = stuckTimer = idleTimer = 0f;
            autoMoored = probing = false;
            Subscribe(true);
        }

        private void OnDisable()
        {
            Subscribe(false);
            if (ReferenceEquals(FloodLink.Progress, this)) FloodLink.Progress = null;
        }

        private void Subscribe(bool on)
        {
            if (passengers == null || subscribed == on) return;
            if (on) { passengers.LeftSpot += OnLeftSpot; passengers.Unloaded += OnUnloaded; }
            else { passengers.LeftSpot -= OnLeftSpot; passengers.Unloaded -= OnUnloaded; }
            subscribed = on;
        }

        private void Start()
        {
            SelectNextTarget();
            if (HasTarget) GameNotice.Show(NoticeStart);
        }

        // ---- hedef ----

        /// Teslim edilmemiş ilk grup (liste dockDistance artan; eşitlikte küçük key — kurucu bu sırayla yazar).
        public void SelectNextTarget()
        {
            targetIndex = -1;
            targetMembers.Clear();
            if (roster != null && roster.groups != null)
                for (int i = 0; i < roster.groups.Count; i++)
                {
                    var g = roster.groups[i];
                    if (g == null || g.members == null || g.members.Count == 0 || GroupDelivered(g)) continue;
                    targetIndex = i;
                    foreach (var m in g.members) if (m != null) targetMembers.Add(m);
                    break;
                }
            UpdateMarker();
        }

        private void UpdateMarker()
        {
            if (!HasTarget)
            {
                if (marker != null) marker.SetActive(false);
                return;
            }
            if (marker == null) BuildMarker();
            marker.transform.position = MarkerPosition;
            marker.SetActive(true);
        }

        // Mavi işaret: collider'sız 0.6 m küre + ince direk (görevin turuncu bildirim işaretiyle aynı kalıp).
        private void BuildMarker()
        {
            marker = new GameObject(MarkerName);
            marker.transform.SetParent(transform, false);
            var pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            StripCollider(pole);
            pole.name = "Direk";
            pole.transform.SetParent(marker.transform, false);
            pole.transform.localScale = new Vector3(0.06f, 1.2f, 0.06f);
            pole.transform.localPosition = new Vector3(0f, -1.3f, 0f);
            var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            StripCollider(ball);
            ball.name = "Kure";
            ball.transform.SetParent(marker.transform, false);
            ball.transform.localScale = Vector3.one * 0.6f;
            markerBall = ball.transform;
            if (targetMarkerMaterial != null)
            {
                pole.GetComponent<MeshRenderer>().sharedMaterial = targetMarkerMaterial;
                ball.GetComponent<MeshRenderer>().sharedMaterial = targetMarkerMaterial;
            }
        }

        private static void StripCollider(GameObject go)
        {
            var c = go.GetComponent<Collider>();
            if (c == null) return;
            c.enabled = false;
            Destroy(c);
        }

        // ---- yükleme ----

        public bool CanLoad(out int count)
        {
            count = 0;
            if (boat == null || seat == null || passengers == null || !seat.PlayerAboard || op != Op.None || passengers.Busy) return false;
            var g = TargetGroup;
            if (g == null) return false;
            int remaining = RemainingAtSpot;
            if (remaining <= 0) return false;
            if (HDist(boat.transform.position, g.center) > loadRange) return false;
            if (boat.HorizontalSpeed > dockMaxSpeed) return false;
            int free = passengers.FreeSlots;
            if (free <= 0) return false;
            count = Mathf.Min(remaining, free);
            return true;
        }

        public bool TryLoad()
        {
            if (!CanLoad(out int count)) return false;
            var g = TargetGroup;
            // Bekleyen üyeler BoardOrder artan (eşitlikte üye sırası): kararlı ekleme sıralaması
            pick.Clear();
            foreach (var m in g.members)
            {
                if (m == null || m.Pose != RescuePose.Waiting) continue;
                int at = pick.Count;
                while (at > 0 && pick[at - 1].BoardOrder > m.BoardOrder) at--;
                pick.Insert(at, m);
            }
            if (pick.Count > count) pick.RemoveRange(count, pick.Count - count);
            boat.HoldHere();
            op = Op.Load;
            passengers.BeginBoard(pick);
            return true;
        }

        // ---- indirme ----

        public bool CanUnload(out int count)
        {
            count = 0;
            if (boat == null || seat == null || passengers == null || !seat.PlayerAboard || op != Op.None || passengers.Busy) return false;
            if (passengers.Count <= 0) return false;
            if (HDist(boat.transform.position, mooringPoint) > unloadRange) return false;
            if (boat.HorizontalSpeed > dockMaxSpeed) return false;
            count = passengers.Count;
            return true;
        }

        public bool TryUnload()
        {
            if (!CanUnload(out int count)) return false;
            // Daha önce kimsenin indirilmediği noktalar, dizideki sırayla
            dropPick.Clear(); dropPickIndex.Clear();
            if (dropPoints != null)
                for (int i = 0; i < dropPoints.Length && dropPick.Count < count; i++)
                {
                    if (dropPoints[i] == null || (i < dropUsed.Length && dropUsed[i])) continue;
                    dropPick.Add(dropPoints[i]);
                    dropPickIndex.Add(i);
                }
            if (dropPick.Count == 0) return false;
            boat.HoldHere();
            op = Op.Unload;
            passengers.BeginUnload(dropPick);
            return true;
        }

        private void OnLeftSpot(IFloodRescuable p)
        {
            if (p != null) touched.Add(p.GroupKey);
        }

        private void OnUnloaded(IFloodRescuable p)
        {
            delivered++;
            // Kişinin konduğu nokta = bu seferde verilen noktalardan köküne en yakını (kök noktaya tam oturtulur)
            if (p != null && p.Root != null)
            {
                int best = -1; float bd = float.PositiveInfinity;
                for (int k = 0; k < dropPick.Count; k++)
                {
                    if (dropPick[k] == null) continue;
                    float d = (dropPick[k].position - p.Root.position).sqrMagnitude;
                    if (d < bd) { bd = d; best = dropPickIndex[k]; }
                }
                if (best >= 0 && best < dropUsed.Length) dropUsed[best] = true;
            }
            if (p == null || roster == null) return;
            int gi = roster.GroupIndexOf(p.GroupKey);
            if (gi < 0 || !GroupDelivered(roster.groups[gi])) return;
            GameNotice.Show(GroupsDelivered >= roster.groups.Count ? NoticeAllDone : NoticeGroupDone);
            if (gi == targetIndex) SelectNextTarget();
        }

        // Aktarım bitti: HoldHere botun demir noktasını bulunduğu yere taşımıştı (koltuğun iniş kuralı boat.MooringPoint'e bakar);
        // gerçek demir geri yazılır, oyuncu bottaysa yeniden sürüş.
        private void FinishOp()
        {
            op = Op.None;
            if (boat == null) return;
            boat.MoorAt(mooringPoint, mooringYawDeg);
            if (seat != null && seat.PlayerAboard) boat.SetDriven();
            idleTimer = 0f; autoMoored = false;
        }

        // ---- döngü ----

        private void Update()
        {
            if (markerBall != null && marker != null && marker.activeSelf)
                markerBall.localScale = Vector3.one * 0.6f * (1f + 0.22f * Mathf.Sin(Time.time * 5f));
            if (boat == null) return;
            if (!subscribed) Subscribe(true);
            if (op != Op.None && (passengers == null || !passengers.Busy)) FinishOp();

            bool aboard = seat != null && seat.PlayerAboard;
            bool free = boat.Mode != BoatMode.Moored || (autoMoored && aboard);   // Driven / Adrift (kendiliğinden demirli bot da sürüşte sayılır)
            if (op == Op.None && free) Guard();
            else { capsizeTimer = 0f; stuckTimer = 0f; }
            AutoMoor(aboard);
        }

        private void Guard()
        {
            Vector3 p = boat.transform.position;
            capsizeTimer = Vector3.Dot(boat.transform.up, Vector3.up) < capsizeUpDot ? capsizeTimer + Time.deltaTime : 0f;
            stuckTimer = Mathf.Abs(boat.Throttle) > 0.5f && boat.PropSubmersion <= 0f && boat.HorizontalSpeed < 0.3f ? stuckTimer + Time.deltaTime : 0f;
            bool outside = p.x < Valley.MinX + boundsMargin || p.x > Valley.MaxX - boundsMargin || p.z < Valley.MinZ + boundsMargin || p.z > Valley.MaxZ - boundsMargin;
            if (outside || capsizeTimer >= capsizeSeconds || stuckTimer >= stuckSeconds) RecoverBoat();
        }

        /// Botu demire çeker (dik, hızsız). Oyuncu bottaysa bağlı kalır ve sürüş sürer; yolcular yuvada kalır.
        public void RecoverBoat()
        {
            if (boat == null) return;
            boat.PlaceOnWater(mooringPoint, mooringYawDeg);
            boat.MoorAt(mooringPoint, mooringYawDeg);
            if (seat != null && seat.PlayerAboard) boat.SetDriven();
            capsizeTimer = stuckTimer = idleTimer = 0f;
            autoMoored = probing = false;
            recoveries++;
            GameNotice.Show(NoticeRecovered);
        }

        // Demir yakınında girdisiz bekleyen bot Driven modunda akıntıyla süzülür ve iniş (demire ≤ 5 m) kapanırdı: kısa gecikmeyle
        // kendiliğinden demire bağlanır. Girdi sezimi: bağlıyken her kare koltuktan (−30) önce Driven'a alınır; koltuk gaz/dümeni yazar;
        // LateUpdate'te girdi yoksa yeniden demire bağlanır (fizik adımı hep LateUpdate'in bıraktığı modu görür).
        private void AutoMoor(bool aboard)
        {
            probing = false;
            if (!aboard || op != Op.None || (passengers != null && passengers.Busy))
            {
                idleTimer = 0f; autoMoored = false;
                return;
            }
            if (autoMoored)
            {
                if (boat.Mode != BoatMode.Moored) { autoMoored = false; idleTimer = 0f; return; }
                boat.SetDriven();
                probing = true;
                return;
            }
            bool idle = boat.Mode == BoatMode.Driven && Mathf.Abs(boat.Throttle) <= autoMoorInputEps && Mathf.Abs(boat.Steer) <= autoMoorInputEps &&
                        HDist(boat.transform.position, mooringPoint) <= autoMoorRange;
            idleTimer = idle ? idleTimer + Time.deltaTime : 0f;
            if (idle && idleTimer >= autoMoorDelay)
            {
                boat.MoorAt(mooringPoint, mooringYawDeg);
                autoMoored = true;
                idleTimer = 0f;
            }
        }

        private void LateUpdate()
        {
            if (!probing || boat == null) return;
            probing = false;
            if (boat.Mode != BoatMode.Driven) { autoMoored = false; return; }   // bu karede başka bir komut modu değiştirdi
            if (Mathf.Abs(boat.Throttle) > autoMoorInputEps || Mathf.Abs(boat.Steer) > autoMoorInputEps)
            {
                autoMoored = false; idleTimer = 0f;                             // girdi geldi: sürüş
                return;
            }
            boat.MoorAt(mooringPoint, mooringYawDeg);
        }
    }
}
