using System;

namespace RescueHazards
{
    // Püskürtme ayarları (tüp; ileride su hortumu da aynı koniyi kullanır). Sayılar başlangıç ayarıdır.
    [Serializable]
    public class SpraySettings
    {
        public const float StepSeconds = 0.05f; // karar adımı: sonuç kare hızına bağlı olmasın

        public float range = 4f;            // m
        public float halfAngle = 15f;       // °
        public float targetRadius = 0.35f;  // alev nokta değildir: koni hedefin bu yarıçapına değerse isabettir (m)
        public float capacitySeconds = 12f; // dolu tüpün kesintisiz püskürtme süresi
        public float dosePerSecond = 1.6f;  // tam yanan bir oda ~3 sn'de söner (FireSettings.heatPerDose ile birlikte)
        public float edgeWeight = 0.5f;     // koni kenarındaki hedefin payı (ortadaki 1)
    }
}
