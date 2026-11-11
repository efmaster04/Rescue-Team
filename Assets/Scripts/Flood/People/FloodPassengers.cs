using System;
using System.Collections.Generic;
using SelVadisi;
using UnityEngine;

// Sel ilk dilimi P3: Sel Vadisi kişilerini çatıdan bot yuvasına, yuvadan indirme noktasına aktarır.
// Yalnız kişi KÖKÜNE yazar; kemikleri PeopleAnimator kendi Animate'iyle yazar (RestartPerson / PoseNow).
// Botta kişi kökü yuvanın çocuğudur (yerel sıfır): oturma pozu kök uzayında olduğundan bot hareketi poza karışmaz.
// Sıra 40: bot (fizik / Update) konumunu yazdıktan sonra, PeopleAnimator (50) pozu yazmadan önce.
namespace RescueFlood
{
    [DefaultExecutionOrder(40)]
    public sealed class FloodPassengers : MonoBehaviour
    {
        public PeopleAnimator animator;
        public float boardInterval = 0.6f, unloadInterval = 0.5f;
        public float arcBase = 1.0f, arcPerMeter = 0.08f, arcMax = 2.5f, arcHeight = 0.8f, arcClimbMargin = 0.6f;
        public float adultMass = 70f, childMass = 35f;
        public Transform deliveredParent;
        /// Oturak yuvasındaki oturma stili (SitPose varyantı). Brief 2 (eller uylukta) diyordu; ölçümde yan yana iki yetişkinin iç dirsekleri
        /// birbirinin içinden geçti (0.06-0.09 m), yuva tablosuyla düzelmedi. 4 (eller göğüste) ve 1 (dirsekler dizde) sığıyor.
        public int benchSitStyle = 4;

        public const string DeliveredRootName = "Flood_Kurtarilanlar";

        private sealed class Transfer
        {
            public int person;
            public bool board;
            public int slot;                 // board: hedef yuva; unload: bırakılan yuva
            public Transform drop;           // unload hedefi
            public Vector3 lastTarget;       // hedef yok olursa son bilinen konum
            public Quaternion lastTargetRot = Quaternion.identity;
            public bool flying;
            public float t0, T, H;
            public Vector3 start;
            public Quaternion startRot = Quaternion.identity;
        }

        private IFloodPassengerHost host;
        private int[] slotOwner;                                   // yuva -> kişi (ayrılmış ya da oturuyor), -1 boş
        private readonly List<int> aboard = new List<int>();
        private readonly Dictionary<int, int> aboardSlot = new Dictionary<int, int>();
        private readonly Dictionary<int, float> aboardMass = new Dictionary<int, float>();
        private readonly List<Transfer> transfers = new List<Transfer>();   // sıra: bekleyenler ve uçanlar
        private readonly HashSet<int> delivered = new HashSet<int>();
        private float nextStart;

        public int Count { get { return aboard.Count; } }
        public int InFlight { get { int n = 0; for (int i = 0; i < transfers.Count; i++) if (transfers[i].flying) n++; return n; } }
        public int FreeSlots
        {
            get
            {
                EnsureSlots();
                if (slotOwner == null) return 0;
                int n = 0;
                for (int i = 0; i < slotOwner.Length; i++) if (slotOwner[i] < 0) n++;
                return n;
            }
        }
        public bool Busy { get { return transfers.Count > 0; } }
        public IReadOnlyList<int> AboardIndices { get { return aboard; } }
        public event Action<int> Boarded;
        public event Action<int> Unloaded;
        public event Action<int> LeftRoof;
        public IFloodPassengerHost Host { get { return host; } }

        private void Awake() { AutoBind(); }

        private void OnEnable()
        {
            // domain/sahne reload kapalı: çalışma durumu her etkinleşmede sıfırdan
            aboard.Clear(); aboardSlot.Clear(); aboardMass.Clear(); transfers.Clear(); delivered.Clear();
            slotOwner = null; nextStart = 0f;
            AutoBind();
        }

        private void AutoBind()
        {
            if (host == null) host = GetComponent<IFloodPassengerHost>();
            if (animator == null) animator = FindAnyObjectByType<PeopleAnimator>();
        }

        public void Bind(IFloodPassengerHost newHost)
        {
            if (!ReferenceEquals(newHost, host)) { host = newHost; slotOwner = null; }
            if (host == null) host = GetComponent<IFloodPassengerHost>();
            if (animator == null) animator = FindAnyObjectByType<PeopleAnimator>();
        }

        public static bool HasBaby(Person p)
        {
            if (p == null || p.props == null) return false;
            for (int i = 0; i < p.props.Length; i++)
                if (p.props[i] != null && p.props[i].kind == PropKind.Baby) return true;
            return false;
        }

        private void EnsureSlots()
        {
            if (host == null) return;
            int n = host.PassengerSlotCount;
            if (slotOwner != null && slotOwner.Length == n) return;
            slotOwner = new int[n];
            for (int i = 0; i < n; i++) slotOwner[i] = -1;
        }

        private Person PersonAt(int i)
        {
            if (animator == null || i < 0 || i >= animator.people.Count) return null;
            var p = animator.people[i];
            return p != null && p.root != null ? p : null;
        }

        private bool InTransfer(int person)
        {
            for (int i = 0; i < transfers.Count; i++) if (transfers[i].person == person) return true;
            return false;
        }

        private bool Flying(int person)
        {
            for (int i = 0; i < transfers.Count; i++) if (transfers[i].person == person && transfers[i].flying) return true;
            return false;
        }

        private static bool OnBench(int slot) { return slot >= 0 && slot < FloodBoatSpec.SlotOnBench.Length && FloodBoatSpec.SlotOnBench[slot]; }
        private static float SeatHeight(int slot) { return slot >= 0 && slot < FloodBoatSpec.SlotLocal.Length ? FloodBoatSpec.SlotSeatHeight(slot) : 0f; }

        /// Aile üyelerini taşımaya hazırlar: el ele / sarılma bağları çözülür (partner botla giderse kol peşinden uzamasın),
        /// çatıda kalanlar tek başına durabilen davranışlara geçer.
        public void SanitizeGroup(IList<int> members)
        {
            if (members == null || animator == null) return;
            for (int k = 0; k < members.Count; k++)
            {
                var p = PersonAt(members[k]);
                if (p == null) continue;
                p.partner = -1; p.adultInPair = false;
            }
            for (int k = 0; k < members.Count; k++)
            {
                int i = members[k];
                var p = PersonAt(i);
                if (p == null) continue;
                if (aboardSlot.ContainsKey(i) || Flying(i) || delivered.Contains(i)) continue;
                if (HasBaby(p))
                {
                    p.pool = new[] { Beh.HoldBaby, Beh.WaveOne }; p.poolWeight = new[] { 40f, 25f };
                    animator.RestartPerson(i, Beh.HoldBaby);
                }
                else
                {
                    p.pool = new[] { Beh.Stand, Beh.WaveBoth, Beh.WaveOne }; p.poolWeight = new[] { 1f, 1f, 1f };
                    animator.RestartPerson(i, Beh.Stand);
                }
            }
        }

        /// Kişileri sıraya alır (yuva hemen ayrılır). Dönen: kabul edilen kişi sayısı.
        /// Yuva tercihi: çocuk önce zemin yuvasına (oturakta ayağı yere değmez), diğerleri önce oturağa.
        public int BeginBoard(IList<int> persons)
        {
            if (persons == null || animator == null || host == null) return 0;
            EnsureSlots();
            int accepted = 0;
            for (int k = 0; k < persons.Count; k++)
            {
                int i = persons[k];
                var p = PersonAt(i);
                if (p == null || aboardSlot.ContainsKey(i) || InTransfer(i)) continue;
                int slot = PickSlot(p.role != Role.Child);
                if (slot < 0) break;
                slotOwner[slot] = i;
                if (transfers.Count == 0 && Time.time > nextStart) nextStart = Time.time;
                transfers.Add(new Transfer { person = i, board = true, slot = slot });
                accepted++;
            }
            return accepted;
        }

        private int PickSlot(bool preferBench)
        {
            for (int pass = 0; pass < 2; pass++)
                for (int s = 0; s < slotOwner.Length; s++)
                {
                    if (slotOwner[s] >= 0 || host.PassengerSlot(s) == null) continue;
                    if (pass == 0 && OnBench(s) != preferBench) continue;
                    return s;
                }
            return -1;
        }

        /// Bottaki kişileri sırayla verilen noktalara indirir (nokta sayısı kadar). Dönen: sıraya alınan kişi sayısı.
        public int BeginUnload(IList<Transform> dropPoints)
        {
            if (dropPoints == null || animator == null || host == null) return 0;
            int accepted = 0, d = 0;
            for (int k = 0; k < aboard.Count && d < dropPoints.Count; k++)
            {
                int i = aboard[k];
                if (InTransfer(i)) continue;
                while (d < dropPoints.Count && dropPoints[d] == null) d++;
                if (d >= dropPoints.Count) break;
                var drop = dropPoints[d++];
                if (transfers.Count == 0 && Time.time > nextStart) nextStart = Time.time;
                transfers.Add(new Transfer { person = i, board = false, slot = aboardSlot[i], drop = drop, lastTarget = drop.position, lastTargetRot = drop.rotation });
                accepted++;
            }
            return accepted;
        }

        /// Başlamamış aktarımlar düşer (ayrılan yuvalar boşalır); uçuştakiler tamamlanır.
        public void CancelPending()
        {
            for (int k = transfers.Count - 1; k >= 0; k--)
            {
                var tr = transfers[k];
                if (tr.flying) continue;
                if (tr.board && slotOwner != null && tr.slot >= 0 && tr.slot < slotOwner.Length && slotOwner[tr.slot] == tr.person) slotOwner[tr.slot] = -1;
                transfers.RemoveAt(k);
            }
        }

        private void LateUpdate()
        {
            if (transfers.Count == 0 || animator == null || host == null) return;
            float now = Time.time;

            // sıradaki bekleyen (aralıkla, kişi başına bir tane)
            if (now >= nextStart)
            {
                for (int k = 0; k < transfers.Count; k++)
                {
                    var tr = transfers[k];
                    if (tr.flying) continue;
                    if (!StartFlight(tr, now)) { ReleaseFailed(tr); transfers.RemoveAt(k); }
                    else nextStart = now + (tr.board ? boardInterval : unloadInterval);
                    break;
                }
            }

            for (int k = 0; k < transfers.Count; k++)
            {
                var tr = transfers[k];
                if (!tr.flying) continue;
                var p = PersonAt(tr.person);
                if (p == null) { ReleaseFailed(tr); transfers.RemoveAt(k--); continue; }
                Target(tr, out Vector3 tp, out Quaternion tq);
                float u = tr.T > 1e-4f ? Mathf.Clamp01((now - tr.t0) / tr.T) : 1f;
                if (u >= 1f)
                {
                    transfers.RemoveAt(k--);
                    if (tr.board) FinishBoard(tr, p); else FinishUnload(tr, p, tp, tq);
                    continue;
                }
                float e = u * u * (3f - 2f * u);
                Vector3 pos = Vector3.Lerp(tr.start, tp, e) + Vector3.up * (tr.H * 4f * u * (1f - u));
                p.root.SetPositionAndRotation(pos, Quaternion.Slerp(tr.startRot, tq, e));
            }
        }

        private void Target(Transfer tr, out Vector3 pos, out Quaternion rot)
        {
            Transform t = tr.board ? host.PassengerSlot(tr.slot) : tr.drop;
            if (t != null) { tr.lastTarget = t.position; tr.lastTargetRot = t.rotation; }
            pos = tr.lastTarget; rot = tr.lastTargetRot;
        }

        private bool StartFlight(Transfer tr, float now)
        {
            int i = tr.person;
            var p = PersonAt(i);
            if (p == null) return false;
            if (tr.board && host.PassengerSlot(tr.slot) == null) return false;
            if (tr.board)
            {
                p.lane = null; p.hasSeat = false; p.sitStyle = 6;
                p.pool = new[] { Beh.Sit }; p.poolWeight = new[] { 1f };
                if (p.props != null)
                    for (int k = 0; k < p.props.Length; k++)
                        if (p.props[k] != null && p.props[k].kind == PropKind.Baby) p.props[k].always = true;
                delivered.Remove(i);
                animator.RestartPerson(i, Beh.Sit);
            }
            p.root.SetParent(null, true);
            tr.start = p.root.position; tr.startRot = p.root.rotation;
            tr.lastTarget = tr.start; tr.lastTargetRot = tr.startRot;
            Target(tr, out Vector3 tp, out Quaternion _);
            float horiz = new Vector2(tp.x - tr.start.x, tp.z - tr.start.z).magnitude;
            tr.T = Mathf.Clamp(arcBase + arcPerMeter * horiz, arcBase, arcMax);
            tr.H = Mathf.Max(arcHeight, arcClimbMargin + Mathf.Max(0f, tp.y - tr.start.y));
            tr.t0 = now; tr.flying = true;
            if (tr.board) { var h = LeftRoof; if (h != null) h(i); }
            return true;
        }

        private void ReleaseFailed(Transfer tr)
        {
            if (tr.board && slotOwner != null && tr.slot >= 0 && tr.slot < slotOwner.Length && slotOwner[tr.slot] == tr.person) slotOwner[tr.slot] = -1;
        }

        private void FinishBoard(Transfer tr, Person p)
        {
            int i = tr.person, s = tr.slot;
            Transform slot = host.PassengerSlot(s);
            if (slot == null) { ReleaseFailed(tr); return; }
            p.root.SetParent(slot, false);
            p.root.localPosition = Vector3.zero;
            p.root.localRotation = Quaternion.identity;
            bool bench = OnBench(s);
            p.hasSeat = bench; p.seatH = SeatHeight(s); p.sitStyle = bench ? benchSitStyle : 6;
            animator.RestartPerson(i, Beh.Sit);
            float mass = p.role == Role.Child ? childMass : adultMass;
            aboard.Add(i); aboardSlot[i] = s; aboardMass[i] = mass;
            host.Payload += mass;
            var h = Boarded; if (h != null) h(i);
        }

        private void FinishUnload(Transfer tr, Person p, Vector3 pos, Quaternion rot)
        {
            int i = tr.person;
            if (deliveredParent == null)
            {
                var found = GameObject.Find(DeliveredRootName);
                deliveredParent = found != null ? found.transform : new GameObject(DeliveredRootName).transform;
            }
            p.root.SetParent(deliveredParent, true);
            p.root.SetPositionAndRotation(pos, rot);
            p.hasSeat = false; p.sitStyle = 6;
            if (HasBaby(p)) { p.pool = new[] { Beh.HoldBaby, Beh.Sit }; p.poolWeight = new[] { 2f, 1f }; }
            else { p.pool = new[] { Beh.Sit, Beh.Shiver, Beh.Stand }; p.poolWeight = new[] { 2f, 1f, 1f }; }
            animator.RestartPerson(i, p.pool[0]);
            aboard.Remove(i); aboardSlot.Remove(i);
            if (slotOwner != null && tr.slot >= 0 && tr.slot < slotOwner.Length && slotOwner[tr.slot] == i) slotOwner[tr.slot] = -1;
            float mass;
            if (!aboardMass.TryGetValue(i, out mass)) mass = p.role == Role.Child ? childMass : adultMass;
            aboardMass.Remove(i);
            host.Payload -= mass;
            delivered.Add(i);
            var h = Unloaded; if (h != null) h(i);
        }
    }
}
