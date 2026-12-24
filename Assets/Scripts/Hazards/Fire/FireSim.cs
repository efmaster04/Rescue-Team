using System;

namespace RescueHazards
{
    // Cold: hiç yanmadı · Burning: yanıyor · Smoldering: söndürüldü, yeniden alevlenebilir · Burnt: yakıtı bitti
    public enum FireState { Cold, Burning, Smoldering, Burnt }

    // Yangının karar veren hesabı. Saf C#, sabit adım, tohumlu: aynı girdiler aynı sonucu verir.
    // İleride ağda yalnız host çalıştırır.
    public sealed class FireSim
    {
        private struct Node
        {
            public float Heat, Fuel, Wet, Smoke, IgniteAt;
            public FireState State;
        }

        public readonly FireGraph Graph;
        public readonly FireSettings Settings;

        private readonly Node[] nodes;
        private readonly float[] heatDelta, smokeDelta;
        private readonly bool[] edgeOpen;
        private uint rng;

        public int Count => nodes.Length;
        public int StepCount { get; private set; }
        public float Time => StepCount * FireSettings.StepSeconds;

        public FireSim(FireGraph graph, FireSettings settings, int seed, bool doorsOpen = false)
        {
            Graph = graph;
            Settings = settings;
            // Küçük tohumlar da birbirinden uzaklaşsın; xorshift sıfırda takılır
            rng = unchecked((uint)seed * 2654435769u) ^ 0x9E3779B9u;
            if (rng == 0) rng = 1;
            nodes = new Node[graph.Nodes.Count];
            heatDelta = new float[nodes.Length];
            smokeDelta = new float[nodes.Length];
            edgeOpen = new bool[graph.Edges.Count];
            for (int i = 0; i < nodes.Length; i++)
            {
                nodes[i].Fuel = settings.FuelFor(graph.Nodes[i].Room);
                nodes[i].IgniteAt = settings.igniteHeat + (NextFloat() * 2f - 1f) * settings.igniteJitter;
            }
            for (int e = 0; e < edgeOpen.Length; e++) edgeOpen[e] = graph.Edges[e].Kind != FireEdgeKind.Door || doorsOpen;
        }

        public float Heat(int i) => nodes[i].Heat;
        public float Fuel(int i) => nodes[i].Fuel;
        public float Wet(int i) => nodes[i].Wet;
        public float Smoke(int i) => nodes[i].Smoke;
        public FireState State(int i) => nodes[i].State;

        // Görsel alev şiddeti: yeni tutuşan oda küçük, tam ısınan oda büyük yanar; yakıt biterken söner
        public float Burn(int i)
        {
            if (nodes[i].State != FireState.Burning) return 0f;
            float t = Clamp01((nodes[i].Heat - Settings.extinguishHeat) / (100f - Settings.extinguishHeat));
            return (0.3f + 0.7f * t) * Clamp01(nodes[i].Fuel / 15f);
        }

        public void Ignite(int i)
        {
            if (nodes[i].Fuel <= 0f) return;
            nodes[i].State = FireState.Burning;
            nodes[i].Wet = 0f;
            nodes[i].Heat = Math.Max(nodes[i].Heat, Settings.igniteHeat + Settings.igniteJitter);
        }

        public void Suppress(int i, float dose)
        {
            if (!(dose > 0f) || float.IsInfinity(dose)) return; // NaN da burada elenir
            nodes[i].Heat = Math.Max(0f, nodes[i].Heat - dose * Settings.heatPerDose);
            nodes[i].Wet = Clamp01(nodes[i].Wet + dose * Settings.wetPerDose);
        }

        // Kapı adı markers.json'daki addır (ör. "Door_F2_B_Salon"). Yangını ilgilendirmeyen kapıda false döner.
        public bool SetDoorOpen(string doorId, bool open)
        {
            bool found = false;
            for (int e = 0; e < edgeOpen.Length; e++)
            {
                if (Graph.Edges[e].Kind != FireEdgeKind.Door || Graph.Edges[e].DoorId != doorId) continue;
                edgeOpen[e] = open;
                found = true;
            }
            return found;
        }

        public void Step()
        {
            const float dt = FireSettings.StepSeconds;
            Array.Clear(heatDelta, 0, heatDelta.Length);
            Array.Clear(smokeDelta, 0, smokeDelta.Length);
            // Akışlar önce toplanır, sonra uygulanır: sonuç kenar sırasına bağlı olmaz
            for (int e = 0; e < edgeOpen.Length; e++) Flow(Graph.Edges[e], edgeOpen[e], dt);
            for (int i = 0; i < nodes.Length; i++) UpdateNode(ref nodes[i], heatDelta[i], smokeDelta[i], dt);
            StepCount++;
        }

        private void Flow(FireGraphEdge edge, bool open, float dt)
        {
            var s = Settings;
            ref Node a = ref nodes[edge.A];
            ref Node b = ref nodes[edge.B];
            float heatAB, heatBA, smokeAB, smokeBA;
            switch (edge.Kind)
            {
                case FireEdgeKind.Stairwell:
                    heatAB = s.heatStairUp; heatBA = s.heatStairDown;
                    smokeAB = s.smokeStairUp; smokeBA = s.smokeStairDown;
                    break;
                case FireEdgeKind.Ceiling:
                    heatAB = s.heatCeilingUp; heatBA = s.heatCeilingDown;
                    smokeAB = smokeBA = 0f; // döşeme dumanı geçirmez
                    break;
                default:
                    heatAB = heatBA = open ? s.heatOpen : s.heatClosedDoor;
                    smokeAB = smokeBA = open ? s.smokeOpen : s.smokeClosedDoor;
                    break;
            }

            // Isı kaynağı alevdir: yalnız yanan düğüm verir ve verirken soğumaz. Yanmayan düğümler arasında akış olsaydı
            // çok komşulu koridor aldığı ısıyı dağıtır, hiç tutuşmazdı. Islak alıcı daha yavaş ısınır.
            float diff = a.Heat - b.Heat;
            if (diff > 0f && a.State == FireState.Burning) heatDelta[edge.B] += s.heatRate * heatAB * diff * dt * (1f - b.Wet);
            else if (diff < 0f && b.State == FireState.Burning) heatDelta[edge.A] -= s.heatRate * heatBA * diff * dt * (1f - a.Wet);

            float smokeDiff = a.Smoke - b.Smoke;
            float smoke = s.smokeRate * (smokeDiff > 0f ? smokeAB : smokeBA) * smokeDiff * dt;
            smokeDelta[edge.A] -= smoke;
            smokeDelta[edge.B] += smoke;
        }

        private void UpdateNode(ref Node n, float heatIn, float smokeIn, float dt)
        {
            var s = Settings;
            n.Wet = Math.Max(0f, n.Wet - s.dryPerSecond * dt);
            n.Heat += heatIn;

            switch (n.State)
            {
                case FireState.Burning:
                    // Söndürme eşiği ısınmadan önce bakılır: bu adımda gelen doz boşa gitmez
                    if (n.Heat < s.extinguishHeat)
                    {
                        n.State = FireState.Smoldering;
                        n.Wet = Math.Max(n.Wet, s.wetOnExtinguish);
                        break;
                    }
                    n.Heat += s.burnHeatPerSecond * (1f - n.Wet) * dt;
                    n.Fuel -= s.fuelPerSecond * dt;
                    smokeIn += s.smokePerSecond * dt;
                    if (n.Fuel <= 0f) { n.Fuel = 0f; n.State = FireState.Burnt; }
                    break;
                case FireState.Burnt:
                    n.Heat -= s.burntCoolPerSecond * dt;
                    break;
                default:
                    n.Heat -= n.Heat * s.ambientCooling * dt;
                    float threshold = n.State == FireState.Smoldering ? s.reigniteHeat : n.IgniteAt;
                    if (n.Heat >= threshold && n.Wet < s.wetBlocksIgnition && n.Fuel > 0f) n.State = FireState.Burning;
                    break;
            }

            n.Heat = Math.Min(100f, Math.Max(0f, n.Heat));
            n.Smoke = Clamp01(n.Smoke + smokeIn - n.Smoke * s.smokeClearing * dt);
        }

        private float NextFloat()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return (rng & 0xFFFFFF) / 16777216f;
        }

        private static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
