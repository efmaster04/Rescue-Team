using System.Collections.Generic;
using UnityEngine;

namespace RescueFlood
{
    /// Kurulumda hesaplanan, serileşen grup verisi (kurucu yazar; çalışma zamanında değişmez).
    [System.Serializable]
    public sealed class FloodRescueGroup
    {
        public int key;                       // = üyelerin GroupKey'i (arkadaşın Person.group değeri)
        public string spotLabel;              // "Çatı" | "Balkon"
        public Vector3 center;                // üye köklerinin ortalaması + up·1.1 (görevle aynı)
        public Vector3 top;                   // en yüksek kök
        public Vector3 dockPoint;             // yanaşma noktası (su yüzeyi y)
        public float dockYawDeg;              // teğet başlık
        public float dockDistance;            // |dockPoint - demir|_xz (m); hedef sırası bu değere göre
        public bool visibleFromShore;
        public List<FloodVillager> members = new List<FloodVillager>();
    }

    /// Köylü kaynağı: "Flood_Koyluler" kökünde. OnEnable: önbellek + FloodLink.People = this; OnDisable: kendisiyse null.
    /// Statik alan yok; gruplar ve dekor serileşir (kurucu yazar), önbellek her OnEnable'da yeniden kurulur.
    [DefaultExecutionOrder(-70)]
    public sealed class FloodVillagerRoster : MonoBehaviour, IFloodRescuableSource
    {
        public List<FloodRescueGroup> groups = new List<FloodRescueGroup>();   // dockDistance artan
        public List<FloodVillager> decor = new List<FloodVillager>();

        [System.NonSerialized] private List<IFloodRescuable> cache;

        /// groups[*].members düz sırayla (null üyeler atlanır).
        public IReadOnlyList<IFloodRescuable> Rescuables
        {
            get
            {
                if (cache == null) Rebuild();
                return cache;
            }
        }

        public int GroupIndexOf(int key)
        {
            if (groups == null) return -1;
            for (int i = 0; i < groups.Count; i++)
                if (groups[i] != null && groups[i].key == key) return i;
            return -1;
        }

        private void Rebuild()
        {
            cache = new List<IFloodRescuable>();
            if (groups == null) return;
            foreach (var g in groups)
            {
                if (g == null || g.members == null) continue;
                foreach (var m in g.members)
                    if (m != null) cache.Add(m);
            }
        }

        private void OnEnable()
        {
            Rebuild();
            FloodLink.People = this;
        }

        private void OnDisable()
        {
            if (ReferenceEquals(FloodLink.People, this)) FloodLink.People = null;
        }
    }
}
