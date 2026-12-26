using System.Collections.Generic;
using UnityEngine;

namespace RescueHazards
{
    // Alev ve dumanın mesh ve materyalleri. Hepsi koddan üretilir; renk, mesh'in köşe rengi × parçacık rengidir.
    public static class FireVisualAssets
    {
        private static Mesh flameMesh, smokeMesh;

        // Domain reload kapalı: önceki Play'den kalan mesh yok edilmişse Unity null'ı sayesinde yeniden üretilir
        public static Mesh FlameMesh => flameMesh != null ? flameMesh : flameMesh = BuildFlame();
        public static Mesh SmokeMesh => smokeMesh != null ? smokeMesh : smokeMesh = BuildSmoke();

        private const string ShaderName = "RescueTeam/FireParticle";

        // Alev hafifçe 1'in üstünde: Bloom parlatır ama sarı taban beyaza patlamaz
        public static Material CreateFlameMaterial() => Create("M_Fire_Flame", new Color(1.15f, 1.02f, 0.95f), true, 0.5f, 1.5f, 0.3f);

        public static Material CreateSmokeMaterial() => Create("M_Fire_Smoke", Color.white, false, 0.8f, 2.2f, 0f);

        // Köpük oyuncunun elinden çıkar: yalnız göze çok yakın kısmı açılır, oyuncunun önünde delik açılmaz
        public static Material CreateFoamMaterial() => Create("M_Fire_Foam", Color.white, false, 0.45f, 1.3f, 1f);

        // Sahneye eskiden gömülmüş materyal başka shader taşıyabilir; o zaman yenisi üretilir
        public static bool IsCurrent(Material m) => m != null && m.shader != null && m.shader.name == ShaderName;

        // near/far: kameradan bu aralıkta saydamlaşır (m); focusFloor: oyuncuyu kapatan pikselde kalan görünürlük
        private static Material Create(string name, Color tint, bool unlit, float near, float far, float focusFloor)
        {
            Shader shader = Shader.Find(ShaderName);
            // Yedek: her build'de bulunan ve köşe rengini kullanan yerleşik shader; pembe kalmaz
            if (shader == null) shader = Shader.Find("Sprites/Default");
            if (shader == null) return null;
            var m = new Material(shader) { name = name };
            if (shader.name != ShaderName) return m;
            m.SetColor("_BaseColor", tint);
            m.SetFloat("_Unlit", unlit ? 1f : 0f);
            m.SetFloat("_FadeNear", near);
            m.SetFloat("_FadeFar", far);
            m.SetFloat("_FocusFloor", focusFloor);
            return m;
        }

        // Tombul alev dili: 6 kenarlı damla, tabanı sarı, ucu kızıl. Taban y=0, boy 1.
        private static Mesh BuildFlame()
        {
            const int sides = 6;
            float[] heights = { 0f, 0.18f, 0.42f, 0.7f, 1f };
            float[] radii = { 0.12f, 0.24f, 0.2f, 0.1f, 0f };
            float[] lean = { 0f, -0.03f, -0.02f, 0.07f, 0.26f }; // uç yana kıvrılır
            Color[] colors =
            {
                new Color(1f, 0.78f, 0.28f), new Color(1f, 0.6f, 0.1f), new Color(1f, 0.32f, 0.04f),
                new Color(1f, 0.15f, 0.02f), new Color(0.85f, 0.06f, 0.01f)
            };
            var b = new FacetBuilder();
            for (int r = 0; r < heights.Length - 1; r++)
                for (int s = 0; s < sides; s++)
                {
                    Vector3 a0 = Ring(r, s), a1 = Ring(r, s + 1), b0 = Ring(r + 1, s), b1 = Ring(r + 1, s + 1);
                    float shade = 0.88f + 0.12f * (s % 2); // komşu yüzler ayrılsın, köşeli görünsün
                    Color low = colors[r] * shade, high = colors[r + 1] * shade;
                    b.Triangle(a0, b0, a1, low, high, low);
                    if (radii[r + 1] > 0f) b.Triangle(a1, b0, b1, low, high, high);
                }
            for (int s = 1; s < sides - 1; s++) b.Triangle(Ring(0, 0), Ring(0, s), Ring(0, s + 1), colors[0], colors[0], colors[0]);
            return b.Build("Fire_FlameTongue");

            Vector3 Ring(int r, int s)
            {
                float a = (s % sides) * Mathf.PI * 2f / sides;
                return new Vector3(Mathf.Cos(a) * radii[r] + lean[r], heights[r], Mathf.Sin(a) * radii[r]);
            }
        }

        // Duman topu: bir kez bölünmüş ikosahedron (80 üçgen), çap 1, köşeler hafif oynatılmış
        private static Mesh BuildSmoke()
        {
            float t = (1f + Mathf.Sqrt(5f)) * 0.5f;
            Vector3[] v =
            {
                new Vector3(-1, t, 0), new Vector3(1, t, 0), new Vector3(-1, -t, 0), new Vector3(1, -t, 0),
                new Vector3(0, -1, t), new Vector3(0, 1, t), new Vector3(0, -1, -t), new Vector3(0, 1, -t),
                new Vector3(t, 0, -1), new Vector3(t, 0, 1), new Vector3(-t, 0, -1), new Vector3(-t, 0, 1)
            };
            int[] f =
            {
                0,11,5, 0,5,1, 0,1,7, 0,7,10, 0,10,11, 1,5,9, 5,11,4, 11,10,2, 10,7,6, 7,1,8,
                3,9,4, 3,4,2, 3,2,6, 3,6,8, 3,8,9, 4,9,5, 2,4,11, 6,2,10, 8,6,7, 9,8,1
            };
            var b = new FacetBuilder();
            for (int i = 0; i < f.Length; i += 3)
            {
                Vector3 p = v[f[i]], q = v[f[i + 1]], r = v[f[i + 2]];
                Vector3 pq = p + q, qr = q + r, rp = r + p;
                Face(p, pq, rp); Face(pq, q, qr); Face(rp, qr, r); Face(pq, qr, rp);
            }
            return b.Build("Fire_SmokeBall");

            void Face(Vector3 p, Vector3 q, Vector3 r)
            {
                p = Bump(p); q = Bump(q); r = Bump(r);
                // Üstten aydınlık pişirilir: ışıksız koridorda da toplar düz leke olmaz
                float up = (p + q + r).normalized.y;
                Color c = Color.white * (0.78f + 0.22f * up);
                b.Triangle(p, q, r, c, c, c);
            }

            Vector3 Bump(Vector3 p)
            {
                p.Normalize();
                return p * (0.5f + 0.03f * Mathf.Sin(p.x * 7f + p.y * 11f + p.z * 5f));
            }
        }

        // Her üçgenin kendi köşeleri olur: düz (facet) gölgeleme
        private sealed class FacetBuilder
        {
            private readonly List<Vector3> vertices = new List<Vector3>();
            // Color32 şart: ParticleSystem mesh köşe rengini 4 bayt okur. Color (4 float) verilirse float'ın
            // ham baytları renk sanılır: alev mavi-pembe, duman alacalı çıkar.
            private readonly List<Color32> colors = new List<Color32>();
            private readonly List<int> triangles = new List<int>();

            public void Triangle(Vector3 a, Vector3 b, Vector3 c, Color ca, Color cb, Color cc)
            {
                int n = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c);
                ca.a = cb.a = cc.a = 1f;
                colors.Add(ca); colors.Add(cb); colors.Add(cc);
                triangles.Add(n); triangles.Add(n + 1); triangles.Add(n + 2);
            }

            public Mesh Build(string name)
            {
                var m = new Mesh { name = name };
                m.SetVertices(vertices);
                m.SetColors(colors);
                m.SetUVs(0, new Vector2[vertices.Count]);
                m.SetTriangles(triangles, 0);
                m.RecalculateNormals();
                m.RecalculateBounds();
                return m;
            }
        }
    }
}
