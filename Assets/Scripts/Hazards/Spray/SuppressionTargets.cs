using System.Collections.Generic;
using UnityEngine;

namespace RescueHazards
{
    // Sahnedeki söndürülebilir hedefler. Alevin collider'ı olmadığı için fizik sorgusuyla bulunamaz, kendisi kaydolur.
    public static class SuppressionTargets
    {
        private static readonly List<ISuppressible> all = new List<ISuppressible>();

        public static IReadOnlyList<ISuppressible> All => all;

        public static void Add(ISuppressible target)
        {
            if (!all.Contains(target)) all.Add(target);
        }

        public static void Remove(ISuppressible target) => all.Remove(target);

        // Domain reload kapalı: önceki Play'in kayıtları kalmasın
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => all.Clear();
    }
}
