using UnityEngine;

namespace RescueHazards
{
    // Tüpün beyaz köpük püskürmesi. Karar vermez: Extinguisher'dan yalnız "püskürtüyor mu, nereye" bilgisini okur.
    [DefaultExecutionOrder(320)] // CarryHandIK (310) tüpü ele yerleştirdikten sonra
    public class SprayVisual : MonoBehaviour
    {
        private const float Speed = 9f;
        private const float Rate = 130f;
        private const float SplashRate = 45f;

        // Boşsa ya da eski shader'ı taşıyorsa koddan üretilir (FireSimRunner ile aynı)
        [SerializeField] private Material foamMaterial;

        private Extinguisher tool;
        private ParticleSystem foam, splash;

        public int ParticleCount => foam != null ? foam.particleCount + splash.particleCount : 0;

        private void Reset() => foamMaterial = FireVisualAssets.CreateFoamMaterial();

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
            // Çarpma: alev köpük alıyorsa alevin, almıyorsa duvarın üstünde kabaran öbek. Boşluğa sıkınca yoktur.
            bool lands = on && (tool.HasHit || tool.SprayReach < tool.settings.range - 0.05f);
            var splashEmission = splash.emission;
            splashEmission.rateOverTime = lands ? SplashRate : 0f;
            if (!on) return;
            if (lands)
            {
                // Alevin içinde değil, püskürten tarafındaki yüzünde: yoksa öbek alev dillerinin arkasında kaybolur
                Vector3 at = tool.HasHit ? tool.HitPoint : tool.AimPoint;
                splash.transform.SetPositionAndRotation(Vector3.MoveTowards(at, tool.NozzlePosition, tool.HasHit ? 0.75f : 0.1f), Quaternion.identity);
            }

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
            if (foam == null) return;
            foam.Simulate(seconds, false, restart, true);
            splash.Simulate(seconds, false, restart, true);
        }

        private void Build()
        {
            if (!FireVisualAssets.IsCurrent(foamMaterial)) foamMaterial = FireVisualAssets.CreateFoamMaterial();
            FireViewFade.Hook();

            // Uçta ince, hedefe doğru şişen huni; hedefe varana kadar küçülmez
            foam = Create("Foam", 7, 80, 0.3f, 0.58f, new AnimationCurve(new Keyframe(0f, 0.14f), new Keyframe(0.8f, 1f, 0f, 0f), new Keyframe(1f, 0.8f)));
            var main = foam.main;
            main.startSpeed = new ParticleSystem.MinMaxCurve(Speed * 0.85f, Speed);
            var shape = foam.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = GetComponent<Extinguisher>().settings.halfAngle * 0.7f; // topların kendi yarıçapı koninin kalanını doldurur
            shape.radius = 0.02f;

            splash = Create("Splash", 8, 48, 0.4f, 0.75f, new AnimationCurve(new Keyframe(0f, 0.3f), new Keyframe(0.35f, 1f, 0f, 0f), new Keyframe(1f, 0f)));
            var splashMain = splash.main;
            splashMain.startLifetime = new ParticleSystem.MinMaxCurve(0.45f, 0.75f);
            splashMain.startSpeed = new ParticleSystem.MinMaxCurve(0.5f, 1.1f);
            splashMain.gravityModifier = -0.05f; // hafifçe yükselir
            var splashShape = splash.shape;
            splashShape.shapeType = ParticleSystemShapeType.Sphere;
            splashShape.radius = 0.45f;

            foreach (var ps in new[] { foam, splash })
            {
                ps.gameObject.SetActive(true);
                if (Application.isPlaying) ps.Play(false);
            }
        }

        private ParticleSystem Create(string childName, uint seed, int max, float sizeMin, float sizeMax, AnimationCurve sizeCurve)
        {
            var go = new GameObject(childName);
            if (!Application.isPlaying) go.hideFlags = HideFlags.DontSave;
            go.transform.SetParent(transform, false);
            go.SetActive(false); // ayarlar bitmeden oynamasın
            var ps = go.AddComponent<ParticleSystem>();
            ps.useAutoRandomSeed = false;
            ps.randomSeed = seed;

            var main = ps.main;
            main.playOnAwake = false;
            main.loop = true;
            main.maxParticles = max;
            main.startSize = new ParticleSystem.MinMaxCurve(sizeMin, sizeMax);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.88f, 0.93f, 0.96f), Color.white);
            main.simulationSpace = ParticleSystemSimulationSpace.World; // oyuncu dönünce köpük havada kalır
            main.scalingMode = ParticleSystemScalingMode.Local;
            main.startRotation3D = true;
            main.startRotationX = 0f;
            main.startRotationY = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startRotationZ = 0f;

            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, sizeCurve);
            var emission = ps.emission;
            emission.rateOverTime = 0f;

            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Mesh;
            r.mesh = FireVisualAssets.SmokeMesh;
            r.alignment = ParticleSystemRenderSpace.World;
            r.enableGPUInstancing = false;
            r.sharedMaterial = foamMaterial;
            r.enabled = foamMaterial != null;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return ps;
        }
    }
}
