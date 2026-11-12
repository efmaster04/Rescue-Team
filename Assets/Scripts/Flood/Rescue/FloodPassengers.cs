using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace RescueFlood
{
    /// Kurtarılacak kişileri yerinden bot yuvasına, yuvadan indirme noktasına yaylı aktarımla taşır.
    /// Karakterden bağımsızdır: yalnız kişi kökünü yazar; poz değişimini sözleşmeye bildirir.
    [DefaultExecutionOrder(40)]
    public sealed class FloodPassengers : MonoBehaviour
    {
        public float boardInterval = 0.6f, unloadInterval = 0.5f;
        public float arcBase = 1.0f, arcPerMeter = 0.08f, arcMax = 2.5f, arcHeight = 0.8f, arcClimbMargin = 0.6f;
        public Transform deliveredParent;
        [NonSerialized] public int slotMaskOverride = -1;
        public const string DeliveredRootName = "Flood_Kurtarilanlar";

        // Unity'nin yok edilmiş nesne eşitliği kimlik sözlüğünde kullanılmaz.
        private sealed class PersonIdentity : IEqualityComparer<IFloodRescuable>
        {
            public bool Equals(IFloodRescuable x, IFloodRescuable y) { return ReferenceEquals(x, y); }
            public int GetHashCode(IFloodRescuable obj) { return RuntimeHelpers.GetHashCode(obj); }
        }

        private sealed class Transfer
        {
            public IFloodRescuable person;
            public bool board, flying;
            public int slot;
            public Transform drop;
            public Vector3 lastTarget, start;
            public Quaternion lastRot, startRot;
            public float t0, T, H;
        }

        private IFloodRescuable[] slotOwner = new IFloodRescuable[0];
        private readonly List<IFloodRescuable> aboard = new List<IFloodRescuable>();
        private readonly Dictionary<IFloodRescuable, int> aboardSlot = new Dictionary<IFloodRescuable, int>(new PersonIdentity());
        private readonly Dictionary<IFloodRescuable, float> aboardMass = new Dictionary<IFloodRescuable, float>(new PersonIdentity());
        private readonly List<Transfer> transfers = new List<Transfer>();
        private IFloodPassengerHost host;
        private float nextStart;

        // Kişinin bota alınmadan önceki yeri: sıfırlamada (bileşen kapanıp açılınca / başka konağa bağlanınca) yarım kalanlar buraya döner.
        private sealed class Home { public Transform parent; public bool hadParent; public Vector3 position; public Quaternion rotation; }
        private readonly Dictionary<IFloodRescuable, Home> homes = new Dictionary<IFloodRescuable, Home>(new PersonIdentity());
        private readonly List<IFloodRescuable> restoreQueue = new List<IFloodRescuable>();
        private bool disabledWithObject;

        /// Sıfırlamadan sonra yerine döndürülmeyi bekleyen kişi (GameObject kapanıp açıldıysa ilk LateUpdate'te işlenir).
        public int PendingRestores { get { return restoreQueue.Count; } }

        public int Count { get { return aboard.Count; } }
        public int InFlight
        {
            get { int n = 0; foreach (var t in transfers) if (t.flying) n++; return n; }
        }
        public int FreeSlots
        {
            get
            {
                EnsureSlots();
                int n = 0;
                for (int i = 0; i < slotOwner.Length; i++)
                    if (SlotOpen(i) && ReferenceEquals(slotOwner[i], null) && Slot(i) != null) n++;
                return n;
            }
        }
        public bool Busy { get { return transfers.Count > 0; } }
        public IReadOnlyList<IFloodRescuable> Aboard { get { return aboard; } }
        public IFloodPassengerHost Host { get { return host; } }
        public event Action<IFloodRescuable> Boarded;
        public event Action<IFloodRescuable> Unloaded;
        public event Action<IFloodRescuable> LeftSpot;

        private bool HostAlive { get { return host != null && (!(host is UnityEngine.Object o) || o != null) && host.Root != null; } }

        private bool Valid(IFloodRescuable p)
        {
            return !ReferenceEquals(p, null) && (!(p is UnityEngine.Object o) || o != null) && p.Root != null;
        }

        private void OnEnable()
        {
            // GameObject kapanıp açıldıysa kişiler konağın çocuğu olabilir: ebeveyn değişimi etkinleşme sırasında yapılamaz, ilk LateUpdate'e kalır.
            ResetState(disabledWithObject);
            disabledWithObject = false;
            Bind(HostAlive ? host : GetComponent<IFloodPassengerHost>());
        }

        private void OnDisable() { disabledWithObject = !gameObject.activeInHierarchy; }

        public void Bind(IFloodPassengerHost value)
        {
            if (!ReferenceEquals(host, value))
            {
                ResetState();
                host = value;
            }
            EnsureSlots();
        }

        // Kayıtları siler ve yarım kalan kişileri TUTARLI duruma döndürür: botta oturanlar ve uçuştakiler (biniş ya da iniş) alındıkları
        // yere, Waiting pozuna geri konur (yönetici yalnız Waiting kişileri yükler; aksi halde grup tamamlanamazdı). İndirilmiş (Delivered)
        // kişilere dokunulmaz. defer: ebeveyn değişimi şimdi yapılamıyorsa (GameObject etkinleşiyor) ilk LateUpdate'e bırakılır.
        private void ResetState(bool defer = false)
        {
            // Sürücünün ya da başka bir sistemin yüküne dokunmadan yalnız kendi eklediğimiz yükü çıkar.
            foreach (var p in aboard)
            {
                if (HostAlive && aboardMass.TryGetValue(p, out float mass)) host.Payload -= mass;
                if (Valid(p) && !restoreQueue.Contains(p)) restoreQueue.Add(p);
            }
            foreach (var t in transfers)
                if (t.flying && Valid(t.person) && !restoreQueue.Contains(t.person)) restoreQueue.Add(t.person);
            aboard.Clear(); aboardSlot.Clear(); aboardMass.Clear(); transfers.Clear();
            slotOwner = new IFloodRescuable[0];
            nextStart = 0f;
            if (!defer) FlushRestores();
        }

        private void FlushRestores()
        {
            if (restoreQueue.Count == 0) return;
            foreach (var p in restoreQueue)
            {
                if (!Valid(p)) continue;
                if (homes.TryGetValue(p, out Home h))
                {
                    p.Root.SetParent(h.hadParent && h.parent != null ? h.parent : null, true);
                    p.Root.SetPositionAndRotation(h.position, h.rotation);
                }
                else p.Root.SetParent(null, true);
                p.SetRescuePose(RescuePose.Waiting, -1);
            }
            restoreQueue.Clear();
            homes.Clear();
        }

        private void EnsureSlots()
        {
            int n = HostAlive ? Mathf.Max(0, host.PassengerSlotCount) : 0;
            if (slotOwner.Length == n) return;
            var owners = new IFloodRescuable[n];
            Array.Copy(slotOwner, owners, Mathf.Min(n, slotOwner.Length));
            slotOwner = owners;
        }

        private bool SlotOpen(int i)
        {
            return FloodBoatSpec.SlotEnabledIn(slotMaskOverride >= 0 ? slotMaskOverride : FloodBoatSpec.SlotEnabledMask, i);
        }

        private Transform Slot(int i)
        {
            return HostAlive && i >= 0 && i < host.PassengerSlotCount ? host.PassengerSlot(i) : null;
        }

        private int PickSlot()
        {
            EnsureSlots();
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < slotOwner.Length; i++)
                {
                    bool bench = i < FloodBoatSpec.SlotOnBench.Length && FloodBoatSpec.SlotOnBench[i];
                    if (bench != (pass == 0) || !SlotOpen(i) || !ReferenceEquals(slotOwner[i], null) || Slot(i) == null) continue;
                    return i;
                }
            return -1;
        }

        public int BeginBoard(IList<IFloodRescuable> persons)
        {
            if (persons == null) return 0;
            int accepted = 0;
            if (!Busy) nextStart = Mathf.Max(nextStart, Time.time);
            foreach (var p in persons)
            {
                if (!Valid(p) || aboardSlot.ContainsKey(p) || InTransfer(p)) continue;
                int s = PickSlot();
                if (s < 0) break;
                slotOwner[s] = p;
                transfers.Add(new Transfer { person = p, board = true, slot = s });
                accepted++;
            }
            return accepted;
        }

        public int BeginUnload(IList<Transform> dropPoints)
        {
            if (dropPoints == null) return 0;
            int accepted = 0, point = 0;
            if (!Busy) nextStart = Mathf.Max(nextStart, Time.time);
            foreach (var p in aboard)
            {
                if (!Valid(p) || InTransfer(p)) continue;
                while (point < dropPoints.Count && dropPoints[point] == null) point++;
                if (point >= dropPoints.Count) break;
                transfers.Add(new Transfer { person = p, board = false, slot = aboardSlot[p], drop = dropPoints[point++] });
                accepted++;
            }
            return accepted;
        }

        public void CancelPending()
        {
            for (int i = transfers.Count - 1; i >= 0; i--)
            {
                var t = transfers[i];
                if (t.flying) continue;
                if (t.board) FreeSlot(t.person, t.slot);
                transfers.RemoveAt(i);
            }
        }

        public int SlotOf(IFloodRescuable p)
        {
            return Valid(p) && aboardSlot.TryGetValue(p, out int s) ? s : -1;
        }

        public bool InTransfer(IFloodRescuable p)
        {
            foreach (var t in transfers) if (ReferenceEquals(t.person, p)) return true;
            return false;
        }

        private void FreeSlot(IFloodRescuable p, int s)
        {
            if (s >= 0 && s < slotOwner.Length && ReferenceEquals(slotOwner[s], p)) slotOwner[s] = null;
        }

        private void RemoveAboard(IFloodRescuable p)
        {
            if (aboardSlot.TryGetValue(p, out int s)) FreeSlot(p, s);
            if (aboardMass.TryGetValue(p, out float mass) && HostAlive) host.Payload -= mass;
            aboardSlot.Remove(p); aboardMass.Remove(p);
            for (int i = aboard.Count - 1; i >= 0; i--)
                if (ReferenceEquals(aboard[i], p)) aboard.RemoveAt(i);
        }

        private void LateUpdate()
        {
            FlushRestores();
            EnsureSlots();
            // Yok edilen kökler hem kuyruğu hem yükü serbest bırakır.
            for (int i = aboard.Count - 1; i >= 0; i--)
                if (!Valid(aboard[i])) RemoveAboard(aboard[i]);
            for (int i = transfers.Count - 1; i >= 0; i--)
                if (!Valid(transfers[i].person))
                {
                    FreeSlot(transfers[i].person, transfers[i].slot);
                    transfers.RemoveAt(i);
                }

            float now = Time.time;
            if (now >= nextStart)
                for (int i = 0; i < transfers.Count; i++)
                {
                    var t = transfers[i];
                    if (t.flying) continue;
                    // Başarısız aktarım aralık harcamaz (P3): yuvası bırakılır, sıradaki bir sonraki karede dener.
                    if (StartFlight(t, now)) nextStart = now + (t.board ? boardInterval : unloadInterval);
                    else
                    {
                        if (t.board) FreeSlot(t.person, t.slot);
                        transfers.Remove(t);
                    }
                    break;
                }

            for (int i = transfers.Count - 1; i >= 0; i--)
            {
                if (i >= transfers.Count) continue;
                var t = transfers[i];
                if (!t.flying || !Valid(t.person)) continue;
                UpdateTarget(t);
                float u = Mathf.Clamp01((now - t.t0) / t.T);
                float e = u * u * (3f - 2f * u);
                t.person.Root.SetPositionAndRotation(Vector3.Lerp(t.start, t.lastTarget, e) +
                    Vector3.up * (t.H * 4f * u * (1f - u)), Quaternion.Slerp(t.startRot, t.lastRot, e));
                if (u < 1f) continue;
                transfers.Remove(t);
                if (t.board) FinishBoard(t); else FinishUnload(t);
            }
        }

        private bool UpdateTarget(Transfer t)
        {
            Transform target = t.board ? Slot(t.slot) : t.drop;
            if (target == null) return false;
            t.lastTarget = target.position; t.lastRot = target.rotation;
            return true;
        }

        private bool StartFlight(Transfer t, float now)
        {
            if (!Valid(t.person) || !UpdateTarget(t)) return false;
            t.person.SetRescuePose(RescuePose.Transfer, -1);
            if (!Valid(t.person)) return false;
            var root = t.person.Root;
            if (t.board) homes[t.person] = new Home { parent = root.parent, hadParent = root.parent != null, position = root.position, rotation = root.rotation };
            root.SetParent(null, true);
            t.start = root.position; t.startRot = root.rotation;
            Vector3 delta = t.lastTarget - t.start; delta.y = 0f;
            t.T = Mathf.Max(0.0001f, Mathf.Clamp(arcBase + arcPerMeter * delta.magnitude, arcBase, arcMax));
            t.H = Mathf.Max(arcHeight, arcClimbMargin + Mathf.Max(0f, t.lastTarget.y - t.start.y));
            t.t0 = now; t.flying = true;
            if (t.board) LeftSpot?.Invoke(t.person);
            return true;
        }

        private void FinishBoard(Transfer t)
        {
            var seat = Slot(t.slot);
            if (seat == null) { FreeSlot(t.person, t.slot); return; }
            var p = t.person;
            p.Root.SetParent(seat, false);
            p.Root.localPosition = Vector3.zero; p.Root.localRotation = Quaternion.identity;
            p.SetRescuePose(RescuePose.Seated, t.slot);
            float mass = p.Mass;
            if (HostAlive) host.Payload += mass;
            aboardMass[p] = mass; aboardSlot[p] = t.slot; aboard.Add(p);
            Boarded?.Invoke(p);
        }

        private void FinishUnload(Transfer t)
        {
            if (deliveredParent == null)
            {
                var found = GameObject.Find(DeliveredRootName);
                deliveredParent = (found != null ? found : new GameObject(DeliveredRootName)).transform;
            }
            var p = t.person;
            p.Root.SetParent(deliveredParent, true);
            p.Root.SetPositionAndRotation(t.lastTarget, t.lastRot);
            p.SetRescuePose(RescuePose.Delivered, -1);
            homes.Remove(p);
            RemoveAboard(p);
            Unloaded?.Invoke(p);
        }
    }
}
