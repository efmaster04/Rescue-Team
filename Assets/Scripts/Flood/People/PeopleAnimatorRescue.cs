using UnityEngine;

// Sel ilk dilimi P3: PeopleAnimator'a kurtarma (taşıma) için dar bir dış kapı.
// Assets/SelVadisi altındaki dosyalara dokunmadan, aynı derlemedeki partial sınıfın özel durumuna erişir.
namespace SelVadisi
{
    public partial class PeopleAnimator
    {
        /// Kökü verilen kişinin people listesindeki sırası; yoksa -1.
        public int IndexOfRoot(Transform root)
        {
            if (root == null) return -1;
            for (int i = 0; i < people.Count; i++)
                if (people[i] != null && people[i].root == root) return i;
            return -1;
        }

        /// Kökün şu anki dünya pozunda: yeni State + Init (ayak plantları yeniden), b hemen, karışım yok, ardından PoseNow.
        /// pool/hasSeat/seatH/sitStyle çağırandan önce ayarlanmış olmalı.
        public void RestartPerson(int index, Beh b)
        {
            if (index < 0 || index >= people.Count) return;
            if (st == null || st.Length != people.Count) InitAll();
            var p = people[index];
            if (p == null || p.root == null) return;
            float now = Time.time;
            var s = new State();
            st[index] = s;
            Init(p, s, index, now);
            s.cur = b;
            s.curStart = now;
            s.nextSwitch = now + 1e5f;
            s.blending = false;
            PoseNow(index);
        }

        /// dt = 0 ile Animate: pozu bu karede kemiklere yazar (görünürlükten bağımsız), zaman ilerletmez.
        public void PoseNow(int index)
        {
            if (index < 0 || index >= people.Count) return;
            if (st == null || st.Length != people.Count) InitAll();
            var p = people[index]; var s = st[index];
            if (p == null || p.root == null || s == null || !s.init) return;
            var camT = Camera.main != null ? Camera.main.transform : null;
            Vector3 cam = camT != null ? camT.position : p.root.position + p.root.forward * 30f;
            float d2 = (p.root.position - cam).sqrMagnitude;
            Animate(p, s, index, Time.time, 0f, cam, d2, true);
        }

        public Beh CurrentBehaviour(int index)
        {
            if (st == null || index < 0 || index >= st.Length || st[index] == null) return Beh.Stand;
            return st[index].cur;
        }

        public bool IsBlending(int index)
        {
            if (st == null || index < 0 || index >= st.Length || st[index] == null) return false;
            return st[index].blending;
        }
    }
}
