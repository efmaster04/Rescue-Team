using System.Collections.Generic;
using UnityEngine;

namespace RescueHazards
{
    // Sahnedeki rüzgâr ve akıntı alanları. Kayıt sırası sonucu değiştirmez: hızlar toplanır.
    public static class ForceFields
    {
        private static readonly List<IForceField> all = new List<IForceField>();
        public static IReadOnlyList<IForceField> All => all;

        public static void Add(IForceField field) { if (field != null && !all.Contains(field)) all.Add(field); }
        public static void Remove(IForceField field) => all.Remove(field);

        // Noktadaki toplam ortam hızı (m/sn). Bozuk (NaN, sonsuz) hız veren alan yok sayılır, öbürleri etkisini korur.
        public static Vector3 Sample(Vector3 position, float time)
        {
            all.RemoveAll(HazardRegistry.IsDestroyed);
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < all.Count; i++)
            {
                if (!HazardRegistry.Alive(all[i])) continue;
                Vector3 velocity = all[i].VelocityAt(position, time);
                if (HazardRegistry.IsFinite(velocity)) sum += velocity;
            }
            return HazardRegistry.IsFinite(sum) ? sum : Vector3.zero;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => all.Clear();
    }

    // Sahnedeki duman ve alev hacimleri. PlayerHazardSensor okur.
    public static class HazardVolumes
    {
        private static readonly List<IHazardVolume> all = new List<IHazardVolume>();
        public static IReadOnlyList<IHazardVolume> All => all;

        public static void Add(IHazardVolume volume) { if (volume != null && !all.Contains(volume)) all.Add(volume); }
        public static void Remove(IHazardVolume volume) => all.Remove(volume);

        // Kaydını silmeden yok edilen hacimleri listeden atar; örneklemeden önce çağrılır
        public static void Prune() => all.RemoveAll(HazardRegistry.IsDestroyed);

        public static readonly int KindCount = System.Enum.GetValues(typeof(EnvDamage)).Length;

        // Noktadaki hasar hızları (can/sn), tür başına bir değer. Aynı türden üst üste binen hacimler katlanmaz, en yükseği sayılır.
        public static void Sample(Vector3 point, float[] ratePerKind)
        {
            System.Array.Clear(ratePerKind, 0, ratePerKind.Length);
            Prune();
            for (int i = 0; i < all.Count; i++)
                if (HazardRegistry.Alive(all[i]) && all[i].Sample(point, out EnvDamage kind, out float rate))
                    ratePerKind[(int)kind] = Mathf.Max(ratePerKind[(int)kind], rate);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => all.Clear();
    }

    public static class HazardRegistry
    {
        // Yok edilmiş ya da kapalı bileşen etkisizdir; bileşen olmayan (saf C#) kayıt hep etkindir.
        public static bool Alive(object entry)
        {
            if (entry is Behaviour b) return b != null && b.isActiveAndEnabled;
            if (entry is Object o) return o != null;
            return entry != null;
        }

        // Arayüz üzerinden bakınca null görünmeyen, ama Unity'nin yok ettiği nesne
        public static bool IsDestroyed(object entry) => entry is Object o && o == null;

        public static bool IsFinite(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    }
}
