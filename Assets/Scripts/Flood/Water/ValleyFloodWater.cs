using SelVadisi;
using UnityEngine;

namespace RescueFlood
{
    /// Sel haritasının analitik suyu (Valley). Yüzey, DebrisDrift ve su shader'ı ile aynı formül ve saat.
    public sealed class ValleyFloodWater : IFloodWater
    {
        public float waveAmp = Valley.WaveAmp;

        public float SurfaceY(float x, float z, float t)
        {
            float amp = waveAmp * (0.6f + 0.3f * Valley.Flow(x, z).magnitude);
            return Valley.WaterLevel(z) + Valley.WaveHeight(x, z, t, amp);
        }

        public Vector2 Flow(float x, float z) { return Valley.Flow(x, z); }

        public float Depth(float x, float z) { return Valley.Depth(x, z); }
    }
}
