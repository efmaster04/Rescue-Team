using System;
using System.Collections.Generic;
using UnityEngine;

namespace RescueHazards
{
    public struct SprayHit
    {
        public ISuppressible Target;
        public float Dose;
    }

    // Püskürtme konisinin kararı: hangi hedef ne kadar doz alır. Sahneyi, girdiyi ve zamanı bilmez; duvar sorusunu çağırana sorar.
    public static class SprayCone
    {
        // direction birim olmalı. blocked(a, b): a→b arasını duvar kesiyor mu. hits temizlenip doldurulur.
        // Doz isabet alan hedeflere paylaştırılır: payların toplamı her zaman dose'dur, iki hedefe sıkmak iki kat söndürmez.
        public static void Distribute(SpraySettings settings, Vector3 origin, Vector3 direction, float dose,
            IReadOnlyList<ISuppressible> targets, Func<Vector3, Vector3, bool> blocked, List<SprayHit> hits)
        {
            hits.Clear();
            if (!(dose > 0f)) return;
            float total = 0f;
            for (int i = 0; i < targets.Count; i++)
            {
                var target = targets[i];
                if (target == null || (target is UnityEngine.Object o && o == null)) continue; // yok edilmiş hedef
                Vector3 center = target.Center;
                float weight = Weight(settings, origin, direction, center);
                if (weight <= 0f || blocked(origin, center)) continue;
                hits.Add(new SprayHit { Target = target, Dose = weight });
                total += weight;
            }
            for (int i = 0; i < hits.Count; i++)
            {
                var h = hits[i];
                h.Dose = dose * h.Dose / total;
                hits[i] = h;
            }
        }

        // 0: koni dışında; eksende 1, kenarda edgeWeight
        public static float Weight(SpraySettings settings, Vector3 origin, Vector3 direction, Vector3 center)
        {
            Vector3 to = center - origin;
            float along = Vector3.Dot(to, direction);
            if (along < 0f || to.magnitude > settings.range) return 0f;
            float allowed = along * Mathf.Tan(settings.halfAngle * Mathf.Deg2Rad) + settings.targetRadius;
            float off = (to - direction * along).magnitude;
            return off > allowed ? 0f : Mathf.Lerp(1f, settings.edgeWeight, off / allowed);
        }
    }

    // Tüpün doluluğu. Geçen süreyi sabit adımlara böler; artan süre sonraki çağrıya kalır (kısa basışlar bedava olmaz).
    public sealed class SprayTank
    {
        private readonly SpraySettings settings;
        private float accumulator;

        public int StepsLeft { get; private set; }
        public int StepsFull => Mathf.Max(1, Mathf.RoundToInt(settings.capacitySeconds / SpraySettings.StepSeconds));
        public float Fill01 => (float)StepsLeft / StepsFull;
        public bool IsEmpty => StepsLeft <= 0;

        public SprayTank(SpraySettings settings)
        {
            this.settings = settings;
            Refill();
        }

        public void Refill()
        {
            StepsLeft = StepsFull;
            accumulator = 0f;
        }

        // Bu çağrıda püskürtülecek sabit adım sayısı; tüpten düşülür
        public int Advance(float dt)
        {
            if (IsEmpty || !(dt > 0f)) return 0;
            accumulator += Mathf.Min(dt, 0.5f); // takılan karede tüp bir anda boşalmasın
            int steps = Mathf.Min(StepsLeft, Mathf.FloorToInt(accumulator / SpraySettings.StepSeconds + 1e-4f));
            accumulator = Mathf.Max(0f, accumulator - steps * SpraySettings.StepSeconds);
            StepsLeft -= steps;
            return steps;
        }
    }
}
