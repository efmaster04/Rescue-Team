using System;

namespace RescueHazards
{
    // Yangın simülasyonunun bütün ayarları. Isı 0…100, ıslaklık ve duman 0…1, süreler saniye.
    // Sayılar başlangıç ayarıdır; hedef süreler: açık kapı ~40 sn, kapalı kapı ~4-5 dk, merdivenle bir kat yukarı ~1 dk.
    [Serializable]
    public class FireSettings
    {
        public const float StepSeconds = 0.25f;

        // Tutuşma ve yanma
        public float igniteHeat = 55f;
        public float igniteJitter = 8f;       // düğüm başına tohumlu sapma (±)
        public float reigniteHeat = 70f;      // söndürülmüş düğümün yeniden alevlenme ısısı
        public float extinguishHeat = 40f;    // yanan düğüm bunun altına inince söner
        public float burnHeatPerSecond = 8f;
        public float burntCoolPerSecond = 3f;
        public float ambientCooling = 0.001f; // yanmayan düğüm saniyede ısısının bu oranını kaybeder
        public float fuelPerSecond = 0.25f;

        // Isı iletimi: yanan düğümden akış = heatRate * k * ısı farkı
        public float heatRate = 0.02f;
        public float heatOpen = 1f;
        public float heatClosedDoor = 0.17f;
        public float heatStairUp = 0.6f;
        public float heatStairDown = 0.35f;
        public float heatCeilingUp = 0.3f;
        public float heatCeilingDown = 0.04f;

        // Söndürme: 1 doz = tüpün 1 saniyelik tam isabeti (tam yanan oda ~6-8 doz)
        public float heatPerDose = 16f;
        public float wetPerDose = 0.12f;
        public float wetOnExtinguish = 0.5f;
        public float wetBlocksIgnition = 0.25f;
        public float dryPerSecond = 0.04f;

        // Duman
        public float smokePerSecond = 0.05f;
        public float smokeRate = 0.15f;
        public float smokeOpen = 1f;
        public float smokeClosedDoor = 0.05f;
        public float smokeStairUp = 0.8f;
        public float smokeStairDown = 0.05f;
        public float smokeClearing = 0.004f;  // kendiliğinden dağılma oranı (1/sn)

        // Duman katmanının alt kenarı (oda tabanından metre) ve hasarı
        public float smokeEdgeEmpty = 2.55f;
        public float smokeEdgeFull = 0.95f;
        public float smokeDamagePerSecond = 5f;
        public float smokeMinimum = 0.05f;    // bundan az duman hasar vermez

        // Alev teması: baş noktası alevin bu yarıçap ve yüksekliği içindeyse (m) yanar
        public float flameRadius = 1f;
        public float flameHeight = 1.6f;
        public float flameDamagePerSecond = 25f; // tam alevde

        // Oda yakıtları
        public float fuelRoom = 100f;
        public float fuelCorridor = 50f;
        public float fuelStairs = 45f;

        public float SmokeEdge(float smoke01) => smokeEdgeEmpty + (smokeEdgeFull - smokeEdgeEmpty) * smoke01;

        public float FuelFor(string room)
        {
            if (room.StartsWith("Stairs", StringComparison.Ordinal)) return fuelStairs;
            if (room.StartsWith("Corridor", StringComparison.Ordinal) || room.EndsWith("Hall", StringComparison.Ordinal)) return fuelCorridor;
            return fuelRoom;
        }
    }
}
