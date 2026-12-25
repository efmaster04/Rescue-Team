using System;
using UnityEngine;

namespace RescueHazards
{
    // Oyuncunun baş noktasını kayıtlı hacimlerde örnekler ve hasarı canına yazar. ThirdPersonPlayer ve PlayerHealth Ensure ile ekler.
    // Örnekleme sabit adımlıdır: toplam hasar kare hızına bağlı değildir.
    [DisallowMultipleComponent]
    public sealed class PlayerHazardSensor : MonoBehaviour
    {
        public const float StepSeconds = 0.1f;
        private const float MaxCatchUpSeconds = 1f;
        // Ağız hizası kapsül tepesinin bu kadar altıdır. Eğikken (tepe ~1.02 m) en yoğun dumanın alt kenarının (0.95 m) altında kalır.
        private const float HeadBelowTop = 0.12f;
        private static readonly int KindCount = Enum.GetValues(typeof(EnvDamage)).Length;

        private readonly float[] worst = new float[KindCount]; // tür başına en yüksek hasar (can/sn)
        private ThirdPersonPlayer player;
        private PlayerHealth health;
        private CharacterController body;
        private float accumulator;

        // Son adımda alınan hasar hızı (can/sn) ve en baskın tür; gösterge için
        public float DamagePerSecond { get; private set; }
        public EnvDamage DominantKind { get; private set; }

        // Kapsülden gelir, kemikten değil: animasyondan bağımsız olduğu için her makinede aynıdır.
        public Vector3 HeadPoint => body == null ? transform.position
            : transform.TransformPoint(body.center) + Vector3.up * (body.height * 0.5f - HeadBelowTop);

        // İki bileşen de Awake'inde çağırır; hangisi sonra eklenirse sensörü o kurar.
        public static void Ensure(GameObject owner)
        {
            if (owner.GetComponent<ThirdPersonPlayer>() != null && owner.GetComponent<PlayerHealth>() != null
                && owner.GetComponent<PlayerHazardSensor>() == null) owner.AddComponent<PlayerHazardSensor>();
        }

        private void Awake()
        {
            player = GetComponent<ThirdPersonPlayer>();
            health = GetComponent<PlayerHealth>();
            body = GetComponent<CharacterController>();
        }

        private void OnDisable()
        {
            accumulator = 0f;
            DamagePerSecond = 0f;
        }

        private void Update()
        {
            accumulator = Mathf.Min(accumulator + Time.deltaTime, MaxCatchUpSeconds);
            while (accumulator >= StepSeconds)
            {
                accumulator -= StepSeconds;
                Step();
            }
        }

        // Aynı türden üst üste binen hacimler katlanmaz (en yükseği sayılır), farklı türler ayrı ayrı uygulanır.
        private void Step()
        {
            DamagePerSecond = 0f;
            if (player == null || health == null || !player.enabled || player.IsDown) return;
            Array.Clear(worst, 0, worst.Length);
            Vector3 head = HeadPoint;
            HazardVolumes.Prune();
            var volumes = HazardVolumes.All;
            for (int i = 0; i < volumes.Count; i++)
                if (HazardRegistry.Alive(volumes[i]) && volumes[i].Sample(head, out EnvDamage kind, out float rate))
                    worst[(int)kind] = Mathf.Max(worst[(int)kind], rate);

            float strongest = 0f;
            for (int k = 0; k < worst.Length; k++)
            {
                if (worst[k] <= 0f) continue;
                DamagePerSecond += worst[k];
                if (worst[k] > strongest) { strongest = worst[k]; DominantKind = (EnvDamage)k; }
                health.TakeEnvironmentDamage((EnvDamage)k, worst[k] * StepSeconds);
            }
        }
    }
}
