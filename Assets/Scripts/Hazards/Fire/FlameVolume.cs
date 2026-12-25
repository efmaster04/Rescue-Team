using UnityEngine;

namespace RescueHazards
{
    // Binadaki bütün alevlerin temas hasarı. Alev yerde yandığı için baş noktası, alevin üstündeki dikey silindirde aranır:
    // ayakta da eğik de içine giren yanar. Hasar alev şiddetiyle orantılıdır, sönük oda hasar vermez.
    // HazardRegistrar SmokeVolume gibi kendiliğinden bulur.
    public class FlameVolume : MonoBehaviour, IHazardVolume
    {
        private FireSimRunner runner;

        public void Bind(FireSimRunner owner) => runner = owner;

        public bool Sample(Vector3 head, out EnvDamage kind, out float damagePerSecond)
        {
            kind = EnvDamage.Fire;
            damagePerSecond = 0f;
            if (runner == null || runner.Sim == null) return false;
            var sim = runner.Sim;
            var settings = sim.Settings;
            Vector3 p = runner.Root.InverseTransformPoint(head);
            float strongest = 0f; // iki alevin arasında hasar katlanmaz
            for (int i = 0; i < sim.Count; i++)
            {
                Vector3 d = p - sim.Graph.Nodes[i].Position;
                if (d.y < 0f || d.y > settings.flameHeight) continue;
                if (d.x * d.x + d.z * d.z > settings.flameRadius * settings.flameRadius) continue;
                strongest = Mathf.Max(strongest, sim.Burn(i));
            }
            damagePerSecond = settings.flameDamagePerSecond * strongest;
            return strongest > 0f;
        }
    }
}
