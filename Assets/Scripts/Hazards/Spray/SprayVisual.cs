using UnityEngine;

namespace RescueHazards
{
    // Tüpün beyaz köpük püskürmesi. Karar vermez: Extinguisher'dan yalnız "püskürtüyor mu, nereye" bilgisini okur.
    [DefaultExecutionOrder(320)] // CarryHandIK (310) tüpü ele yerleştirdikten sonra
    public class SprayVisual : MonoBehaviour
    {
        private const float Speed = 7f;
        private const float Rate = 60f;

        // Sahneye gömülür ki shader build'e girsin (FireSimRunner ile aynı gerekçe). Boşsa koddan üretilir.
        [SerializeField] private Material foamMaterial;

        private Extinguisher tool;
        private ParticleSystem foam;

        public int ParticleCount => foam != null ? foam.particleCount : 0;

        private void Reset() => foamMaterial = FireVisualAssets.CreateSmokeMaterial();

        private void LateUpdate() => Refresh();

        public void Refresh()
        {
            if (tool == null) tool = GetComponent<Extinguisher>();
            bool on = tool != null && tool.IsSpraying;
            if (foam == null)
            {
                if (!on) return;
                Build();
            }
            var emission = foam.emission;
            emission.rateOverTime = on ? Rate : 0f;
            if (!on) return;

            Vector3 from = tool.NozzlePosition, to = tool.AimPoint - from;
            Vector3 direction = to.sqrMagnitude > 0.01f ? to.normalized : tool.SprayDirection;
            foam.transform.SetPositionAndRotation(from, Quaternion.LookRotation(direction));
            // Köpük duvarda biter, öbür yüzüne geçmez
            float life = Mathf.Max(0.05f, Mathf.Min(to.magnitude, tool.settings.range) / Speed);
            var main = foam.main;
            main.startLifetime = new ParticleSystem.MinMaxCurve(life * 0.85f, life);
        }

        // Önizleme ve testler için: Play olmadan parçacıkları ilerletir
        public void Simulate(float seconds, bool restart)
        {
            if (foam != null) foam.Simulate(seconds, false, restart, true);
        }

        private void Build()
        {
            if (foamMaterial == null) foamMaterial = FireVisualAssets.CreateSmokeMaterial();
            var go = new GameObject("Foam");
            if (!Application.isPlaying) go.hideFlags = HideFlags.DontSave;
            go.transform.SetParent(transform, false);
            go.SetActive(false); // ayarlar bitmeden oynamasın
            foam = go.AddComponent<ParticleSystem>();
            foam.useAutoRandomSeed = false;
            foam.randomSeed = 7;

            var main = foam.main;
            main.playOnAwake = false;
            main.loop = true;
            main.maxParticles = 80;
            main.startSpeed = new ParticleSystem.MinMaxCurve(Speed * 0.85f, Speed);
            main.startSize = new ParticleSystem.MinMaxCurve(0.35f, 0.65f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.88f, 0.93f, 0.96f), Color.white);
            main.simulationSpace = ParticleSystemSimulationSpace.World; // oyuncu dönünce köpük havada kalır
            main.scalingMode = ParticleSystemScalingMode.Local;
            main.startRotation3D = true;
            main.startRotationX = 0f;
            main.startRotationY = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startRotationZ = 0f;

            var shape = foam.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = GetComponent<Extinguisher>().settings.halfAngle * 0.7f; // topların kendi yarıçapı koninin kalanını doldurur
            shape.radius = 0.02f;

            // Uçta ince, yolda şişer, sonda küçülüp kaybolur
            var size = foam.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, 0.12f), new Keyframe(0.75f, 1f, 0f, 0f), new Keyframe(1f, 0f)));

            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Mesh;
            r.mesh = FireVisualAssets.SmokeMesh;
            r.alignment = ParticleSystemRenderSpace.World;
            r.enableGPUInstancing = false;
            r.sharedMaterial = foamMaterial;
            r.enabled = foamMaterial != null;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;

            go.SetActive(true);
            if (Application.isPlaying) foam.Play(false);
        }
    }
}
