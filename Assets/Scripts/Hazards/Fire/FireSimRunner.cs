using System.Collections.Generic;
using UnityEngine;

namespace RescueHazards
{
    // Sahnedeki yangın: grafı markers.json'dan kurar, simülasyonu sabit adımla yürütür, görünümlere değer verir.
    // Kök altında FireNode_<id> çocukları varsa alev orada yanar; yoksa çocuklar markers.json konumunda oluşturulur.
    public class FireSimRunner : MonoBehaviour
    {
        [Tooltip("YanginApartman/markers.json")]
        public TextAsset markers;
        [Tooltip("Bina kökü (Blender orijini). Boşsa bu nesne.")]
        public Transform nodeRoot;
        public FireSettings settings = new FireSettings();
        public int seed = 1;
        [Tooltip("Boşsa markers.json'daki FireStart düğümü")]
        public string startNodeId = "";
        public bool igniteOnStart = true;
        public bool doorsOpenAtStart;

        // Boşsa ya da eski shader'ı taşıyorsa koddan üretilir (shader Resources altında, build'e kendisi girer)
        [SerializeField] private Material flameMaterial;
        [SerializeField] private Material smokeMaterial;

        private readonly List<ISuppressible> targets = new List<ISuppressible>();
        private readonly List<IFireNodeView> views = new List<IFireNodeView>();
        private readonly List<IFireNodeView> facadeViews = new List<IFireNodeView>();
        private readonly List<int> facadeNodes = new List<int>(); // facadeViews ile aynı sıra: penceresi olduğu düğüm
        private float accumulator;

        public FireSim Sim { get; private set; }
        public Transform Root => nodeRoot != null ? nodeRoot : transform;
        public IReadOnlyList<ISuppressible> Targets => targets; // düğüm sırasıyla
        public IReadOnlyList<IFireNodeView> Views => views;     // düğüm sırasıyla
        public SmokeVolume Smoke { get; private set; }
        public FlameVolume Flames { get; private set; }

        // Editörde bileşen eklenince çalışır; sahne kurucusunun AddComponent'i de bunu tetikler
        private void Reset() => EnsureMaterials();

        private void Start()
        {
            if (Sim == null) Initialize();
        }

        private void Update()
        {
            if (Sim == null) return;
            accumulator += Mathf.Min(Time.deltaTime, 1f);
            if (accumulator < FireSettings.StepSeconds) return;
            while (accumulator >= FireSettings.StepSeconds)
            {
                accumulator -= FireSettings.StepSeconds;
                Sim.Step();
            }
            ApplyViews();
        }

        public void Initialize()
        {
            if (markers == null)
            {
                Debug.LogError("FireSimRunner: markers.json atanmadı, yangın kurulmadı.", this);
                return;
            }
            EnsureMaterials();
            var graph = FireGraph.FromMarkers(markers.text);
            targets.Clear();
            views.Clear();
            facadeViews.Clear();
            facadeNodes.Clear();
            accumulator = 0f;

            for (int i = 0; i < graph.Nodes.Count; i++)
            {
                var node = graph.Nodes[i];
                Transform anchor = FindOrCreate(node.Id, node.Position, Quaternion.identity);
                // Sahnede taşınmış düğümün odası da birlikte taşınır
                Vector3 moved = Root.InverseTransformPoint(anchor.position) - node.Position;
                node.Position += moved;
                node.RoomCenter += moved;

                var view = anchor.GetComponentInChildren<IFireNodeView>(true);
                if (view == null)
                {
                    var created = CreateView(anchor, Root.rotation);
                    created.ConfigureRoom(node.Id, node.RoomSize, node.RoomCenter - node.Position, flameMaterial, smokeMaterial);
                    view = created;
                }
                views.Add(view);

                var target = anchor.GetComponent<FireNodeTarget>();
                if (target == null) target = anchor.gameObject.AddComponent<FireNodeTarget>();
                target.Bind(this, i);
                targets.Add(target);
            }

            foreach (var flame in graph.FacadeFlames)
            {
                Transform anchor = FindOrCreate(flame.Id, flame.Position, flame.Rotation);
                var view = anchor.GetComponentInChildren<IFireNodeView>(true);
                if (view == null)
                {
                    var created = CreateView(anchor, Root.rotation * flame.Rotation);
                    created.ConfigureFacade(flame.Id, flameMaterial, smokeMaterial);
                    view = created;
                }
                facadeViews.Add(view);
                facadeNodes.Add(flame.Node);
            }

            Smoke = GetComponent<SmokeVolume>();
            if (Smoke == null) Smoke = gameObject.AddComponent<SmokeVolume>();
            Smoke.Bind(this);
            Flames = GetComponent<FlameVolume>();
            if (Flames == null) Flames = gameObject.AddComponent<FlameVolume>();
            Flames.Bind(this);

            Sim = new FireSim(graph, settings, seed, doorsOpenAtStart);
            if (igniteOnStart) Ignite(string.IsNullOrEmpty(startNodeId) ? graph.StartNodeId : startNodeId);
            ApplyViews();
        }

        public bool Ignite(string nodeId)
        {
            int i = Sim != null ? Sim.Graph.IndexOf(nodeId) : -1;
            if (i < 0)
            {
                Debug.LogError("FireSimRunner: tutuşturulacak düğüm bulunamadı: " + nodeId, this);
                return false;
            }
            Sim.Ignite(i);
            return true;
        }

        // Kapı nesnesi açılıp kapanınca çağırır; ad markers.json "doors" adıdır
        public bool SetDoorOpen(string doorId, bool open) => Sim != null && Sim.SetDoorOpen(doorId, open);

        private void ApplyViews()
        {
            for (int i = 0; i < views.Count; i++) views[i].Apply(Sim.Burn(i), Sim.Smoke(i));
            // Cephe alevi arkasındaki odanın durumudur; yanan oda yoksa cephede alev yoktur
            for (int i = 0; i < facadeViews.Count; i++) facadeViews[i].Apply(Sim.Burn(facadeNodes[i]), Sim.Smoke(facadeNodes[i]));
        }

        private void EnsureMaterials()
        {
            if (!FireVisualAssets.IsCurrent(flameMaterial)) flameMaterial = FireVisualAssets.CreateFlameMaterial();
            if (!FireVisualAssets.IsCurrent(smokeMaterial)) smokeMaterial = FireVisualAssets.CreateSmokeMaterial();
        }

        private Transform FindOrCreate(string id, Vector3 localPosition, Quaternion localRotation)
        {
            foreach (var t in Root.GetComponentsInChildren<Transform>(true))
                if (t.name == id) return t;
            var go = new GameObject(id);
            go.transform.SetParent(Root, false);
            go.transform.localPosition = localPosition;
            go.transform.localRotation = localRotation;
            return go.transform;
        }

        private static FireNodeView CreateView(Transform anchor, Quaternion worldRotation)
        {
            var go = new GameObject("FireView");
            // FBX boşu eksen dönüşü ve ölçek taşıyabilir; alev dünyada hep dik ve 1:1 durur
            go.transform.SetPositionAndRotation(anchor.position, worldRotation);
            go.transform.SetParent(anchor, true);
            return go.AddComponent<FireNodeView>();
        }
    }
}
