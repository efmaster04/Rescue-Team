using UnityEngine;

namespace RescueHazards
{
    // Bir odanın (ya da cephe penceresinin) alevi, dumanı ve titrek ışığı. Simülasyonu bilmez, Apply ile değer alır.
    // Konumu alevin tabanıdır. Collider yoktur: OrbitCamera collider'lı nesneyi engel sayar.
    public class FireNodeView : MonoBehaviour, IFireNodeView
    {
        // Koridorda dört beş odanın ışığı üst üste biner: tek ışık, toplamı duvarı beyaza patlatmayacak kadardır
        private const float LightRange = 6f, FacadeLightRange = 3.5f;
        private const float LightIntensity = 2.6f;
        private const float SnuffSeconds = 0.25f; // sönen alevin dilleri en geç bu sürede kaybolur
        private const float BallsPerSquareMeter = 3.4f;
        private const float LayerLifetime = 5f;

        [SerializeField] private string nodeId = "";
        [SerializeField] private Vector3 roomSize = new Vector3(4f, 2.9f, 4f);
        [SerializeField] private Vector3 roomOffset;
        [SerializeField] private bool facade;
        [Tooltip("Koşucu olmadan (yalnız dekor) kullanılırsa açılışta uygulanır")]
        [Range(0f, 1f)] public float initialBurn;
        [Range(0f, 1f)] public float initialSmoke;

        private Material flameMaterial, smokeMaterial;
        private ParticleSystem flames, embers, plume, smokeLayer;
        private Light glow;
        private bool applied;
        private float burn, shownBurn, flickerSeed;

        public string NodeId => nodeId;
        public int ParticleCount => flames == null ? 0
            : flames.particleCount + embers.particleCount + plume.particleCount + smokeLayer.particleCount;
        public bool LightOn => glow != null && glow.enabled;

        // size: oda içi (genişlik, yükseklik, derinlik); offset: alevden odanın taban ortasına
        public void ConfigureRoom(string id, Vector3 size, Vector3 offset, Material flame = null, Material smoke = null)
        {
            Configure(id, false, flame, smoke);
            roomSize = size;
            roomOffset = offset;
        }

        // Pencereden dışarı çıkan alev; nesnenin +Z yönü duvardan dışarı bakar
        public void ConfigureFacade(string id, Material flame = null, Material smoke = null) => Configure(id, true, flame, smoke);

        private void Configure(string id, bool isFacade, Material flame, Material smoke)
        {
            nodeId = id;
            facade = isFacade;
            flameMaterial = flame;
            smokeMaterial = smoke;
        }

        private void Start()
        {
            if (!applied) Apply(initialBurn, initialSmoke);
        }

        public void Apply(float burn01, float smoke01)
        {
            applied = true;
            float smoke = Mathf.Clamp01(smoke01);
            bool snuffed = burn > 0f && burn01 <= 0f;
            burn = Mathf.Clamp01(burn01);
            if (flames == null)
            {
                if (burn <= 0f && smoke <= 0f) return; // hiç yanmayan oda bedava kalır
                Build();
            }

            // Alev: şiddet arttıkça geniş, boylu ve sık
            float width = facade ? Mathf.Lerp(0.35f, 0.8f, burn) : Mathf.Lerp(0.35f, Mathf.Min(1.5f, Mathf.Min(roomSize.x, roomSize.z) * 0.38f), burn);
            var shape = flames.shape;
            shape.scale = facade ? new Vector3(width, 0.45f, 0.05f) : new Vector3(width, width, 0.05f);
            var main = flames.main;
            float tall = Mathf.Lerp(0.6f, facade ? 2.3f : 2f, burn);
            main.startSize = new ParticleSystem.MinMaxCurve(tall * 0.5f, tall);
            SetRate(flames, burn <= 0f ? 0f : Mathf.Lerp(9f, facade ? 32f : 48f, burn));

            if (snuffed)
            {
                Snuff(flames);
                Snuff(embers);
            }

            var emberShape = embers.shape;
            emberShape.scale = shape.scale;
            SetRate(embers, burn * 6f);
            SetRate(plume, burn * (facade ? 3.4f : 2.6f));

            // Oda dumanı: tavandan aşağı kalınlaşan top katmanı. Alt kenar oynanıştaki SmokeEdge ile aynı sayılardır.
            if (!facade)
            {
                float edge = Mathf.Lerp(2.55f, 0.95f, smoke);
                float ball = Mathf.Lerp(0.55f, 1.05f, smoke);
                float half = ball * 0.5f;
                float top = roomSize.y - half * 0.8f;
                float bottom = Mathf.Min(edge + half, top);
                var layerMain = smokeLayer.main;
                layerMain.startSize = new ParticleSystem.MinMaxCurve(ball * 0.7f, ball);
                var layerShape = smokeLayer.shape;
                layerShape.position = roomOffset + Vector3.up * ((top + bottom) * 0.5f);
                layerShape.scale = new Vector3(Mathf.Max(0.2f, roomSize.x - ball), Mathf.Max(0.02f, top - bottom), Mathf.Max(0.2f, roomSize.z - ball));
                float count = roomSize.x * roomSize.z * BallsPerSquareMeter * smoke;
                SetRate(smokeLayer, smoke < 0.02f ? 0f : count / LayerLifetime);
            }
            if (!Application.isPlaying) shownBurn = burn;
            UpdateLight(Application.isPlaying ? Time.time : 0f);
        }

        // Önizleme ve testler için: Play olmadan parçacıkları ilerletir
        public void Simulate(float seconds, bool restart)
        {
            if (flames == null) return;
            foreach (var ps in new[] { flames, embers, plume, smokeLayer }) ps.Simulate(seconds, false, restart, true);
        }

        private void Update()
        {
            if (glow == null) return;
            shownBurn = Mathf.MoveTowards(shownBurn, burn, Time.deltaTime * (burn <= 0f ? 4f : 1.5f));
            UpdateLight(Time.time);
        }

        private void UpdateLight(float time)
        {
            glow.enabled = shownBurn > 0.001f;
            if (!glow.enabled) return;
            float flicker = 0.78f + 0.44f * Mathf.PerlinNoise(time * 6f, flickerSeed);
            glow.intensity = LightIntensity * shownBurn * flicker;
            float range = facade ? FacadeLightRange : LightRange;
            glow.range = Mathf.Lerp(range * 0.5f, range, shownBurn);
        }

        private static readonly ParticleSystem.Particle[] snuffBuffer = new ParticleSystem.Particle[64];

        // Yaşayan parçacıkların kalan ömrü kısalır; boy eğrisi sonda sıfıra indiği için küçülerek biterler
        private static void Snuff(ParticleSystem ps)
        {
            int n = ps.GetParticles(snuffBuffer);
            for (int i = 0; i < n; i++) snuffBuffer[i].remainingLifetime = Mathf.Min(snuffBuffer[i].remainingLifetime, SnuffSeconds);
            ps.SetParticles(snuffBuffer, n);
        }

        private static void SetRate(ParticleSystem ps, float rate)
        {
            var emission = ps.emission;
            emission.rateOverTime = rate;
        }

        private void Build()
        {
            if (flameMaterial == null) flameMaterial = FireVisualAssets.CreateFlameMaterial();
            if (smokeMaterial == null) smokeMaterial = FireVisualAssets.CreateSmokeMaterial();
            FireViewFade.Hook();
            uint seed = 17;
            foreach (char c in nodeId) seed = seed * 31 + c;
            flickerSeed = seed % 97 + 0.5f;
            Vector3 outward = facade ? Vector3.forward : Vector3.zero;

            // Dik duran alev dilleri: doğar, uzar, sivrilip kaybolur
            flames = Create("Flames", FireVisualAssets.FlameMesh, flameMaterial, seed, 64, 0.55f, 0.95f,
                Curve(0.25f, 0.35f, 1f, 0f));
            Disc(flames);
            Drift(flames, outward * 0.35f + Vector3.up * 0.55f, 0.12f);

            embers = Create("Embers", FireVisualAssets.SmokeMesh, flameMaterial, seed + 1, 24, 0.9f, 1.6f, Curve(1f, 0.3f, 1f, 0f));
            Disc(embers);
            Drift(embers, outward * 0.4f + Vector3.up * 1.4f, 0.45f);
            var emberMain = embers.main;
            emberMain.startSize = new ParticleSystem.MinMaxCurve(0.04f, 0.09f);
            emberMain.startColor = new Color(1f, 0.5f, 0.08f);

            // Alevin tepesinden yükselen koyu toplar; oda içinde tavana değmeden biter
            float life = facade ? 5f : 1.7f;
            plume = Create("Plume", FireVisualAssets.SmokeMesh, smokeMaterial, seed + 2, 40, life * 0.8f, life, Curve(0.3f, 0.45f, 1f, 0f));
            var plumeMain = plume.main;
            plumeMain.startSize = facade ? new ParticleSystem.MinMaxCurve(1.1f, 2f) : new ParticleSystem.MinMaxCurve(0.45f, 0.8f);
            var plumeShape = plume.shape;
            plumeShape.shapeType = ParticleSystemShapeType.Box;
            plumeShape.position = Vector3.up * (facade ? 1.6f : 1.25f) + outward * 0.35f;
            plumeShape.scale = facade ? new Vector3(0.7f, 0.2f, 0.3f) : new Vector3(0.8f, 0.2f, 0.8f);
            Drift(plume, outward * 0.12f + Vector3.up * (facade ? 1.3f : 0.55f), 0.18f);
            Tint(plume, new Color(0.24f, 0.22f, 0.22f), facade ? new Color(0.66f, 0.64f, 0.63f) : new Color(0.38f, 0.36f, 0.36f));

            smokeLayer = Create("SmokeLayer", FireVisualAssets.SmokeMesh, smokeMaterial, seed + 3, 200, LayerLifetime * 0.8f, LayerLifetime * 1.2f,
                Curve(0f, 0.2f, 1f, 0f));
            var layerShape = smokeLayer.shape;
            layerShape.shapeType = ParticleSystemShapeType.Box;
            Drift(smokeLayer, Vector3.zero, 0.08f);
            Tint(smokeLayer, new Color(0.34f, 0.32f, 0.32f), new Color(0.46f, 0.44f, 0.43f));

            var lightGo = Child("Glow");
            lightGo.transform.localPosition = Vector3.up * 1.1f + outward * 0.7f;
            glow = lightGo.AddComponent<Light>();
            glow.type = LightType.Point;
            glow.color = new Color(1f, 0.72f, 0.45f);
            glow.shadows = LightShadows.None;

            foreach (var ps in new[] { flames, embers, plume, smokeLayer })
            {
                ps.gameObject.SetActive(true);
                if (Application.isPlaying) ps.Play(false);
            }
        }

        private GameObject Child(string childName)
        {
            var go = new GameObject(childName);
            // Editörde kurulursa sahneye yazılmaz; oyunda yeniden üretilir
            if (!Application.isPlaying) go.hideFlags = HideFlags.DontSave;
            go.transform.SetParent(transform, false);
            return go;
        }

        private ParticleSystem Create(string childName, Mesh mesh, Material material, uint seed, int max, float lifeMin, float lifeMax, AnimationCurve size)
        {
            var go = Child(childName);
            go.SetActive(false); // ayarlar bitmeden oynamasın
            var ps = go.AddComponent<ParticleSystem>();
            ps.useAutoRandomSeed = false;
            ps.randomSeed = seed;
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = true;
            main.maxParticles = max;
            main.startLifetime = new ParticleSystem.MinMaxCurve(lifeMin, lifeMax);
            main.startSpeed = 0f;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.scalingMode = ParticleSystemScalingMode.Local; // üst nesnelerin ölçeği alevi bozmasın
            main.startRotation3D = true;
            main.startRotationX = 0f;
            main.startRotationY = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startRotationZ = 0f;
            var sizeOverLife = ps.sizeOverLifetime;
            sizeOverLife.enabled = true;
            sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, size);
            SetRate(ps, 0f);

            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Mesh;
            r.mesh = mesh;
            r.alignment = ParticleSystemRenderSpace.Local;
            r.enableGPUInstancing = false; // köşe rengi × parçacık rengi yalnız klasik yolda garanti
            r.sharedMaterial = material;
            r.enabled = material != null;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return ps;
        }

        // Yatay daire: ortası sık, kenarı seyrek
        private static void Disc(ParticleSystem ps)
        {
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.radius = 1f;
            shape.radiusThickness = 1f;
            shape.rotation = new Vector3(-90f, 0f, 0f);
        }

        private static void Drift(ParticleSystem ps, Vector3 velocity, float spread)
        {
            var v = ps.velocityOverLifetime;
            v.enabled = true;
            v.space = ParticleSystemSimulationSpace.Local;
            v.x = new ParticleSystem.MinMaxCurve(velocity.x - spread, velocity.x + spread);
            v.y = new ParticleSystem.MinMaxCurve(velocity.y * 0.8f, velocity.y * 1.2f);
            v.z = new ParticleSystem.MinMaxCurve(velocity.z - spread, velocity.z + spread);
        }

        private static void Tint(ParticleSystem ps, Color from, Color to)
        {
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(from, 0f), new GradientColorKey(to, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            var color = ps.colorOverLifetime;
            color.enabled = true;
            color.color = gradient;
            var main = ps.main;
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.8f, 0.8f, 0.8f), Color.white);
        }

        // Boy eğrisi: başlangıç → tepe anında 1 → sonda bitiş
        private static AnimationCurve Curve(float start, float peakAt, float peak, float end) =>
            new AnimationCurve(new Keyframe(0f, start), new Keyframe(peakAt, peak, 0f, 0f), new Keyframe(1f, end));
    }
}
