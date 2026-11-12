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
        [Tooltip("\"Bota al\" menzili: botun hedef grubun YANAŞMA NOKTASINA (mavi şamandıra) yatay uzaklığı (m). Grup merkezine değil: evin öbür yanından alınmaz.")]
        public float loadRange = 7f;
        public float dockMaxSpeed = 1.2f, unloadRange = 6f;
        public float capsizeUpDot = 0.3f, capsizeSeconds = 3f, stuckSeconds = 4f, boundsMargin = 30f;
        [Tooltip("Sıkışma kurtarması: gövde sığlığa/karaya değerken |gaz| > 0.5 iken bot bu kadar sn boyunca noProgressRadius'tan çıkmaz ve noProgressYawDeg'den fazla dönmezse son iyi su konumuna (yoksa demire) alınır.")]
        public float noProgressSeconds = 6f;
        public float noProgressRadius = 1.0f, noProgressYawDeg = 25f;
        [Tooltip("Son iyi su konumu: bot en az safeSpeed ile giderken gövde altı (orta / pruva / kıç) en az safeDepth derinlikteyse kaydedilir.")]
        public float safeDepth = 1.2f;
        public float safeSpeed = 1.5f;
        [Tooltip("Yanaşma ipucu (\"Mavi şamandıraya yanaş\") bu uzaklıktan itibaren gösterilir (m).")]
        public float dockGuideRange = 40f;
        [Tooltip("Oyuncu koltukta, gaz/dümen ~0 ve bot demire bu kadar yakınken (m) autoMoorDelay sn sonra bot kendiliğinden demirlenir; girdi gelince yeniden sürülür.")]
        public float autoMoorRange = 6f;
        public float autoMoorDelay = 1.5f;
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
        public const string NoticeUnstuck = "Bot sıkıştı: açık suya çekildi.";
        public const string HintDockPrefix = "Mavi şamandıraya yanaş (";         // + n + " m)"
        public const string HintDockSlow = "Yavaşla: bota almak için botu durdur";
        public const string MarkerName = "Flood_HedefIsareti";
        public const string DockMarkerName = "Yanasma";                         // mavi işaretin çocuğu: yanaşma noktasındaki şamandıra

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
        private bool autoMoored, subscribed;
        private GameObject marker;
        private Transform markerBall, dockMarker, dockBall;
        private Vector3 progressAnchor, lastSafePos;
        private float progressYaw, progressTimer, lastSafeYaw;
        private bool hasSafe;
        private int unstucks;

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
        /// Recoveries içinden "ilerleme yok / pervane havada" sıkışmasıyla son iyi su konumuna alınma sayısı.
        public int Unstucks { get { return unstucks; } }
        public bool HasSafePosition { get { return hasSafe; } }
        public Vector3 SafePosition { get { return lastSafePos; } }
        /// Yanaşma şamandırasının konumu (yanaşma noktası, su yüzeyinin 1.1 m üstü).
        public Vector3 DockMarkerPosition { get { var g = TargetGroup; return g != null ? g.dockPoint + Vector3.up * 1.1f : Vector3.zero; } }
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
            capsizeTimer = stuckTimer = idleTimer = progressTimer = 0f;
            autoMoored = false; hasSafe = false; unstucks = 0;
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
            if (dockMarker != null) dockMarker.position = DockMarkerPosition;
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
            // Yanaşma şamandırası: "bota al" menzilinin ölçüldüğü nokta (su üstünde küçük küre + suya inen direk); işaretin çocuğu.
            var dock = new GameObject(DockMarkerName);
            dock.transform.SetParent(marker.transform, false);
            dockMarker = dock.transform;
            var dockPole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            StripCollider(dockPole);
            dockPole.name = "Direk";
            dockPole.transform.SetParent(dockMarker, false);
            dockPole.transform.localScale = new Vector3(0.05f, 0.6f, 0.05f);
            dockPole.transform.localPosition = new Vector3(0f, -0.6f, 0f);
            var dockSphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            StripCollider(dockSphere);
            dockSphere.name = "Kure";
            dockSphere.transform.SetParent(dockMarker, false);
            dockSphere.transform.localScale = Vector3.one * 0.45f;
            dockBall = dockSphere.transform;
            if (targetMarkerMaterial != null)
            {
                pole.GetComponent<MeshRenderer>().sharedMaterial = targetMarkerMaterial;
                ball.GetComponent<MeshRenderer>().sharedMaterial = targetMarkerMaterial;
                dockPole.GetComponent<MeshRenderer>().sharedMaterial = targetMarkerMaterial;
                dockSphere.GetComponent<MeshRenderer>().sharedMaterial = targetMarkerMaterial;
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
            if (HDist(boat.transform.position, g.dockPoint) > loadRange) return false;   // ölçüt yanaşma noktası (grup merkezi değil)
            if (boat.HorizontalSpeed > dockMaxSpeed) return false;
            int free = passengers.FreeSlots;
            if (free <= 0) return false;
            count = Mathf.Min(remaining, free);
            return true;
        }

        /// Bilgi ipucu (eylem değil): oyuncu botta, hedef grupta bekleyen ve botta boş yer var, "bota al" henüz açık değil.
        /// Menzil dışında "Mavi şamandıraya yanaş (n m)", menzilde ama hızlıysa "Yavaşla…"; aksi halde "".
        public string DockGuideHint()
        {
            if (boat == null || seat == null || passengers == null || !seat.PlayerAboard || op != Op.None || passengers.Busy) return "";
            var g = TargetGroup;
            if (g == null || RemainingAtSpot <= 0 || passengers.FreeSlots <= 0) return "";
            float d = HDist(boat.transform.position, g.dockPoint);
            if (d > dockGuideRange) return "";
            if (d > loadRange) return HintDockPrefix + Mathf.CeilToInt(d - loadRange) + " m)";
            return boat.HorizontalSpeed > dockMaxSpeed ? HintDockSlow : "";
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

        // Aktarım bitti: sıkı tutma bırakılır (HoldHere gerçek demire dokunmaz). Oyuncu bottaysa sürüş, değilse demire yumuşak bağlama.
        private void FinishOp()
        {
            op = Op.None;
            if (boat == null) return;
            if (seat != null && seat.PlayerAboard) boat.SetDriven();
            else boat.MoorAt(boat.MooringPoint, boat.MooringYawDeg);
            idleTimer = 0f; autoMoored = false;
        }

        // ---- döngü ----

        private void Update()
        {
            if (markerBall != null && marker != null && marker.activeSelf)
            {
                markerBall.localScale = Vector3.one * 0.6f * (1f + 0.22f * Mathf.Sin(Time.time * 5f));
                if (dockBall != null) dockBall.localScale = Vector3.one * 0.45f * (1f + 0.22f * Mathf.Sin(Time.time * 5f + 1.6f));
            }
            if (boat == null) return;
            if (!subscribed) Subscribe(true);
            if (op != Op.None && (passengers == null || !passengers.Busy)) FinishOp();

            bool aboard = seat != null && seat.PlayerAboard;
            bool free = boat.Mode != BoatMode.Moored || (autoMoored && aboard);   // Driven / Adrift (kendiliğinden demirli bot da sürüşte sayılır)
            if (op == Op.None && free) Guard();
            else { capsizeTimer = 0f; stuckTimer = 0f; progressTimer = 0f; }
            AutoMoor(aboard);
        }

        private void Guard()
        {
            Vector3 p = boat.transform.position;
            capsizeTimer = Vector3.Dot(boat.transform.up, Vector3.up) < capsizeUpDot ? capsizeTimer + Time.deltaTime : 0f;
            stuckTimer = Mathf.Abs(boat.Throttle) > 0.5f && boat.PropSubmersion <= 0f && boat.HorizontalSpeed < 0.3f ? stuckTimer + Time.deltaTime : 0f;
            bool outside = p.x < Valley.MinX + boundsMargin || p.x > Valley.MaxX - boundsMargin || p.z < Valley.MinZ + boundsMargin || p.z > Valley.MaxZ - boundsMargin;

            // İlerleme ölçütlü sıkışma: gaz var ama bot yerinden oynamıyor ve dönmüyor (pervane suda olsa da). Yalnız gövde sığlığa / karaya
            // değiyorken sayılır: derin suda bir yapıya yaslanıp gaz veren (yanaşan) oyuncu yerinden alınmaz.
            float yaw = boat.transform.eulerAngles.y;
            bool pushing = boat.Mode == BoatMode.Driven && Mathf.Abs(boat.Throttle) > 0.5f && seat != null && seat.HullInShallows;
            if (!pushing || progressTimer <= 0f || HDist(p, progressAnchor) > noProgressRadius || Mathf.Abs(Mathf.DeltaAngle(yaw, progressYaw)) > noProgressYawDeg)
            {
                progressAnchor = p; progressYaw = yaw;
                progressTimer = pushing ? Time.deltaTime : 0f;
            }
            else progressTimer += Time.deltaTime;

            // Son iyi su konumu: hızla giderken, dik ve gövde altı derin.
            if (boat.Mode == BoatMode.Driven && boat.HorizontalSpeed >= safeSpeed && Vector3.Dot(boat.transform.up, Vector3.up) > 0.9f &&
                (!hasSafe || HDist(p, lastSafePos) > 1f) && boat.Water != null)
            {
                Vector3 f = boat.transform.forward; f.y = 0f; f.Normalize();
                if (boat.Water.Depth(p.x, p.z) >= safeDepth && boat.Water.Depth(p.x + f.x * 2.3f, p.z + f.z * 2.3f) >= safeDepth &&
                    boat.Water.Depth(p.x - f.x * 2.3f, p.z - f.z * 2.3f) >= safeDepth)
                {
                    lastSafePos = p; lastSafeYaw = yaw; hasSafe = true;
                }
            }

            if (outside || capsizeTimer >= capsizeSeconds) RecoverBoat();
            else if (stuckTimer >= stuckSeconds || progressTimer >= noProgressSeconds) UnstickBoat();
        }

        /// Sıkışan botu son iyi su konumuna (dik, hızsız) alır; kayıt yoksa ya da bot zaten oradaysa demire çeker.
        public void UnstickBoat()
        {
            if (boat == null) return;
            if (!hasSafe || HDist(boat.transform.position, lastSafePos) < 2f) { RecoverBoat(); return; }
            boat.PlaceOnWater(lastSafePos, lastSafeYaw);
            capsizeTimer = stuckTimer = idleTimer = progressTimer = 0f;
            autoMoored = false;
            hasSafe = false;   // aynı noktaya ikinci kez alınmaz: yeniden sıkışırsa demire çekilir
            recoveries++; unstucks++;
            GameNotice.Show(NoticeUnstuck);
        }

        /// Botu demire çeker (dik, hızsız). Oyuncu bottaysa bağlı kalır ve sürüş sürer; yolcular yuvada kalır.
        public void RecoverBoat()
        {
            if (boat == null) return;
            boat.PlaceOnWater(mooringPoint, mooringYawDeg);
            boat.MoorAt(mooringPoint, mooringYawDeg);
            if (seat != null && seat.PlayerAboard) boat.SetDriven();
            capsizeTimer = stuckTimer = idleTimer = progressTimer = 0f;
            autoMoored = false;
            recoveries++;
            GameNotice.Show(NoticeRecovered);
        }

        // Demir yakınında girdisiz bekleyen bot Driven modunda akıntıyla süzülür ve iniş (demire ≤ 5 m) kapanırdı: kısa gecikmeyle
        // kendiliğinden demire bağlanır. Girdi koltuktan okunur (seat.HasInput, bot modundan bağımsız): girdi gelince aynı karede,
        // koltuk (−30) gaz/dümeni yazmadan önce Driven'a dönülür; girdi yokken bot demirde kalır (kare içinde mod değişmez).
        private void AutoMoor(bool aboard)
        {
            if (!aboard || op != Op.None || (passengers != null && passengers.Busy))
            {
                idleTimer = 0f; autoMoored = false;
                return;
            }
            bool input = seat.HasInput;
            if (autoMoored)
            {
                // başka bir komut modu değiştirdiyse (sürüş, sıkı tutma, sürüklenme) bağ çözülmüş sayılır
                if (boat.Mode != BoatMode.Moored || boat.MooringFirm) { autoMoored = false; idleTimer = 0f; return; }
                if (input) { boat.SetDriven(); autoMoored = false; idleTimer = 0f; }
                return;
            }
            bool idle = boat.Mode == BoatMode.Driven && !input && HDist(boat.transform.position, mooringPoint) <= autoMoorRange;
            idleTimer = idle ? idleTimer + Time.deltaTime : 0f;
            if (idle && idleTimer >= autoMoorDelay)
            {
                boat.MoorAt(mooringPoint, mooringYawDeg);
                autoMoored = true;
                idleTimer = 0f;
            }
        }
    }
}
