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

    // Yalnız görsel cephe alevi (oynanamayan 3. kat pencereleri)
    public sealed class FacadeFlame
    {
        public string Id;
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
            var markers = (Dictionary<string, object>)FireJson.ParseObject(json)["markers"];

            foreach (var pair in markers)
            {
                var m = (Dictionary<string, object>)pair.Value;
                if (pair.Key.StartsWith("FireNode_", StringComparison.Ordinal))
                    graph.AddNode(pair.Key, (string)m["room"], Convert.ToInt32(m["floor"]), BlenderToUnity(Vec3(m["position"])));
                else if (pair.Key.StartsWith("FireStart", StringComparison.Ordinal))
                    graph.StartNodeId = (string)m["node"];
                else if (pair.Key.StartsWith("VisualFlame_", StringComparison.Ordinal))
                {
                    float yaw = Convert.ToSingle(m["yaw_deg"]) * Mathf.Deg2Rad;
                    // yaw 0 = sokak (Blender -Y); dışarı yön Unity eksenine çevrilir
                    Vector3 outward = BlenderToUnity(new Vector3(Mathf.Sin(yaw), -Mathf.Cos(yaw), 0f));
                    graph.FacadeFlames.Add(new FacadeFlame
                    {
                        Id = pair.Key,
                        Position = BlenderToUnity(Vec3(m["position"])),
                        Rotation = Quaternion.LookRotation(outward, Vector3.up)
                    });
                }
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
            return graph;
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
