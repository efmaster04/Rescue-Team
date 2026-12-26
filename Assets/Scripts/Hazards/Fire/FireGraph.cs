using System;
using System.Collections.Generic;
using UnityEngine;

namespace RescueHazards
{
    public enum FireEdgeKind { Opening, Door, Stairwell, Ceiling }

    public sealed class FireGraphNode
    {
        public string Id;
        public string Room = "";
        public int Floor;
        public Vector3 Position;   // bina kökü uzayı (Unity eksenleri): alevin tabanı
        public Vector3 RoomCenter; // odanın taban ortası; duman hacmi buradan kurulur
        public Vector3 RoomSize;   // genişlik (x), yükseklik (y), derinlik (z)
    }

    public sealed class FireGraphEdge
    {
        public int A, B;           // dikey kenarlarda A alttaki, B üstteki düğüm
        public FireEdgeKind Kind;
        public string DoorId;      // yalnız kapı kenarında dolu
    }

    // Yalnız görsel cephe alevi: bir pencerenin ya da balkon kapısının dış yüzü ve arkasındaki oda
    public sealed class FacadeFlame
    {
        public string Id;
        public int Node;            // penceresi olduğu düğüm
        public Vector3 Position;
        public Quaternion Rotation; // ileri yön (+Z) duvardan dışarı bakar
    }

    // Oda = düğüm, geçiş = kenar. markers.json'dan ya da testlerde elle kurulur.
    public sealed class FireGraph
    {
        public readonly List<FireGraphNode> Nodes = new List<FireGraphNode>();
        public readonly List<FireGraphEdge> Edges = new List<FireGraphEdge>();
        public readonly List<FacadeFlame> FacadeFlames = new List<FacadeFlame>();
        public string StartNodeId;

        private readonly Dictionary<string, int> index = new Dictionary<string, int>();

        // Blender (Z yukarı) → Unity: Bolum1Coordinates.ToUnity ile aynı dönüşüm
        public static Vector3 BlenderToUnity(Vector3 b) => new Vector3(-b.x, b.z, -b.y);

        public int IndexOf(string id) => id != null && index.TryGetValue(id, out int i) ? i : -1;

        public int AddNode(string id, string room = "", int floor = 0, Vector3 position = default)
        {
            var node = new FireGraphNode { Id = id, Room = room, Floor = floor, Position = position };
            ApplyRoomShape(node);
            index.Add(id, Nodes.Count);
            Nodes.Add(node);
            return Nodes.Count - 1;
        }

        // Aynı kenar iki düğümde de yazılıdır; ikincisi atlanır
        public void AddEdge(int a, int b, FireEdgeKind kind, string doorId = null)
        {
            bool vertical = kind == FireEdgeKind.Stairwell || kind == FireEdgeKind.Ceiling;
            if (vertical && Nodes[a].Floor > Nodes[b].Floor) (a, b) = (b, a);
            foreach (var e in Edges)
                if (e.Kind == kind && e.DoorId == doorId && ((e.A == a && e.B == b) || (e.A == b && e.B == a))) return;
            Edges.Add(new FireGraphEdge { A = a, B = b, Kind = kind, DoorId = doorId });
        }

        public bool IsConnected()
        {
            if (Nodes.Count == 0) return false;
            var seen = new bool[Nodes.Count];
            var queue = new Queue<int>();
            queue.Enqueue(0);
            seen[0] = true;
            int count = 1;
            while (queue.Count > 0)
            {
                int n = queue.Dequeue();
                foreach (var e in Edges)
                {
                    int other = e.A == n ? e.B : e.B == n ? e.A : -1;
                    if (other < 0 || seen[other]) continue;
                    seen[other] = true;
                    count++;
                    queue.Enqueue(other);
                }
            }
            return count == Nodes.Count;
        }

        public static FireGraph FromMarkers(string json)
        {
            var graph = new FireGraph();
            var root = FireJson.ParseObject(json);
            var markers = (Dictionary<string, object>)root["markers"];

            foreach (var pair in markers)
            {
                var m = (Dictionary<string, object>)pair.Value;
                if (pair.Key.StartsWith("FireNode_", StringComparison.Ordinal))
                    graph.AddNode(pair.Key, (string)m["room"], Convert.ToInt32(m["floor"]), BlenderToUnity(Vec3(m["position"])));
                else if (pair.Key.StartsWith("FireStart", StringComparison.Ordinal))
                    graph.StartNodeId = (string)m["node"];
            }

            for (int i = 0; i < graph.Nodes.Count; i++)
            {
                var m = (Dictionary<string, object>)markers[graph.Nodes[i].Id];
                foreach (var o in (List<object>)m["neighbours"])
                {
                    var n = (Dictionary<string, object>)o;
                    int other = graph.IndexOf((string)n["node"]);
                    if (other < 0) throw new FormatException(graph.Nodes[i].Id + ": bilinmeyen komşu " + n["node"]);
                    string via = (string)n["via"];
                    FireEdgeKind kind;
                    if (via == "door") kind = FireEdgeKind.Door;
                    else if (via == "opening") kind = FireEdgeKind.Opening;
                    else if (via == "stairwell") kind = FireEdgeKind.Stairwell;
                    else throw new FormatException(graph.Nodes[i].Id + ": bilinmeyen geçiş " + via);
                    graph.AddEdge(i, other, kind, kind == FireEdgeKind.Door ? (string)n["door"] : null);
                }
            }

            graph.AddCeilingEdges();
            graph.AddFacadeFlames(root);
            return graph;
        }

        // Dosyadaki VisualFlame_* noktaları oynanamayan 3. kattadır ve arkalarında oda yoktur; kullanılmaz.
        // Cephe alevi oynanan katların gerçek pencere collider'larından ve balkon kapılarından türetilir.
        private void AddFacadeFlames(Dictionary<string, object> root)
        {
            const float outside = 0.22f;       // duvar ortasından dış yüzün önüne
            const float balconyDoorTop = 1.7f; // alev kapının üstünden taşar, balkondaki sakinin içinden değil
            if (root.TryGetValue("colliders", out object colliders))
                foreach (var o in (List<object>)colliders)
                {
                    var c = (Dictionary<string, object>)o;
                    string name = (string)c["name"];
                    if (name.IndexOf("_window", StringComparison.Ordinal) < 0) continue;
                    Vector3 center = Vec3(c["center"]), size = Vec3(c["size"]);
                    Vector3 outward = size.y < size.x ? new Vector3(0f, Mathf.Sign(center.y - BuildingDepth * 0.5f), 0f) : new Vector3(Mathf.Sign(center.x), 0f, 0f);
                    AddFacadeFlame("Facade_" + name, Convert.ToInt32(c["floor"]), center + outward * outside + Vector3.back * (size.z * 0.5f - 0.1f), outward);
                }
            if (root.TryGetValue("doors", out object doors))
                foreach (var o in (List<object>)doors)
                {
                    var d = (Dictionary<string, object>)o;
                    string name = (string)d["name"];
                    if (!name.EndsWith("_Balcony", StringComparison.Ordinal)) continue;
                    // Kapının konumu menteşedir; açıklığın ortası kanat yönünde yarım metre ileridedir
                    float yaw = Convert.ToSingle(d["yaw_deg"]) * Mathf.Deg2Rad;
                    Vector3 hinge = Vec3(d["position"]);
                    Vector3 at = hinge + new Vector3(Mathf.Cos(yaw), Mathf.Sin(yaw), 0f) * 0.5f;
                    AddFacadeFlame("Facade_" + name, Mathf.RoundToInt(hinge.z / FloorStep), at + Vector3.down * outside + Vector3.forward * balconyDoorTop, Vector3.down);
                }
        }

        private const float BuildingDepth = 12.1f, FloorStep = 3.2f;

        // position ve outward Blender eksenindedir. Oda: aynı katta, açıklığın iç yanına en yakın olan.
        private void AddFacadeFlame(string id, int floor, Vector3 position, Vector3 outward)
        {
            Vector3 inside = BlenderToUnity(position - outward);
            int node = -1;
            float best = 1f; // odası 1 m'den uzaksa eşleme yanlıştır
            for (int i = 0; i < Nodes.Count; i++)
            {
                var n = Nodes[i];
                if (n.Floor != floor) continue;
                float dx = Mathf.Max(0f, Mathf.Abs(inside.x - n.RoomCenter.x) - n.RoomSize.x * 0.5f);
                float dz = Mathf.Max(0f, Mathf.Abs(inside.z - n.RoomCenter.z) - n.RoomSize.z * 0.5f);
                float distance = Mathf.Sqrt(dx * dx + dz * dz);
                if (distance >= best) continue;
                best = distance;
                node = i;
            }
            if (node < 0) return;
            FacadeFlames.Add(new FacadeFlame
            {
                Id = id, Node = node, Position = BlenderToUnity(position), Rotation = Quaternion.LookRotation(BlenderToUnity(outward), Vector3.up)
            });
        }

        // Tavan kenarı dosyada yok: üst üste duran aynı adlı odalardan türetilir (merdivenin kendi kenarı var)
        private void AddCeilingEdges()
        {
            for (int a = 0; a < Nodes.Count; a++)
                for (int b = 0; b < Nodes.Count; b++)
                    if (Nodes[b].Floor == Nodes[a].Floor + 1 && Nodes[a].Room == Nodes[b].Room
                        && !Nodes[a].Room.StartsWith("Stairs", StringComparison.Ordinal))
                        AddEdge(a, b, FireEdgeKind.Ceiling);
        }

        // Oda ölçüsü markers.json'da yok; ölçüler aynı dosyadaki duvar collider'larından okunup buraya yazıldı.
        private static void ApplyRoomShape(FireGraphNode n)
        {
            const float height = 2.95f;
            n.RoomCenter = n.Position;
            if (n.Room.StartsWith("Corridor", StringComparison.Ordinal))
            {
                n.RoomSize = new Vector3(6.2f, height, 2.45f);
                // Koridor yarıları bina ekseninde (x = 0) buluşur; düğümün kendisi biraz dışarıdadır
                n.RoomCenter.x = Mathf.Sign(n.Position.x) * 3.1f;
            }
            else if (n.Room.StartsWith("Stairs", StringComparison.Ordinal))
            {
                n.RoomSize = new Vector3(3.2f, height, 4.5f);
                n.RoomCenter.x = 0f;
                n.RoomCenter.z = -9.6f;
            }
            else if (n.Room.EndsWith("Hall", StringComparison.Ordinal)) n.RoomSize = new Vector3(3.2f, height, 4.6f);
            else n.RoomSize = new Vector3(4.5f, height, 4.4f);
        }

        private static Vector3 Vec3(object o)
        {
            var l = (List<object>)o;
            return new Vector3(Convert.ToSingle(l[0]), Convert.ToSingle(l[1]), Convert.ToSingle(l[2]));
        }
    }
}
