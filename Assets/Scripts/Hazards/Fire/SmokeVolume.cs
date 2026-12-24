using UnityEngine;

namespace RescueHazards
{
    // Binanın bütün odalarındaki duman. Baş, odanın duman alt kenarının üstündeyse hasar döner; eğilen oyuncu altından geçer.
    public class SmokeVolume : MonoBehaviour, IHazardVolume
    {
        private const float StoreyHeight = 3.2f; // iki kat arasında boşluk kalmasın diye oda yüksekliği değil kat adımı

        private FireSimRunner runner;

        public void Bind(FireSimRunner owner) => runner = owner;

        public bool Sample(Vector3 head, out EnvDamage kind, out float damagePerSecond)
        {
            kind = EnvDamage.Smoke;
            damagePerSecond = 0f;
            if (runner == null || runner.Sim == null) return false;
            var sim = runner.Sim;
            var settings = sim.Settings;
            Vector3 p = runner.Root.InverseTransformPoint(head);
            for (int i = 0; i < sim.Count; i++)
            {
                float smoke = sim.Smoke(i);
                if (smoke < settings.smokeMinimum) continue;
                var node = sim.Graph.Nodes[i];
                Vector3 d = p - node.RoomCenter;
                if (Mathf.Abs(d.x) > node.RoomSize.x * 0.5f || Mathf.Abs(d.z) > node.RoomSize.z * 0.5f) continue;
                if (d.y < settings.SmokeEdge(smoke) || d.y > StoreyHeight) continue;
                damagePerSecond = settings.smokeDamagePerSecond;
                return true;
            }
            return false;
        }
    }
}
