using SelVadisi;
using UnityEngine;

namespace RescueFlood
{
    /// Test havuzu: düz seviye, sabit akıntı, Valley ile aynı dalga biçimi (sabit genlik).
    public sealed class FlatFloodWater : IFloodWater
    {
        public float level, floorY = -20f, waveAmp;
        public Vector2 flow;

        public FlatFloodWater(float level, Vector2 flow, float waveAmp)
        {
            this.level = level;
            this.flow = flow;
            this.waveAmp = waveAmp;
        }

        public float SurfaceY(float x, float z, float t) { return level + Valley.WaveHeight(x, z, t, waveAmp); }

        public Vector2 Flow(float x, float z) { return flow; }

        public float Depth(float x, float z) { return level - floorY; }
    }
}
