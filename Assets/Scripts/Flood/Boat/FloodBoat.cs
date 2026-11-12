using System.Collections.Generic;
using UnityEngine;

namespace RescueFlood
{
    /// Kurtarma botu: 8 sondalı kaldırma + akıntıya göre sürükleme + dıştan takma motor + demir.
    /// Haritadan bağımsızdır (yalnız IFloodWater görür). Statik alan yoktur; kayıt/yeniden açma ve
    /// reload'suz Play yalnız serileşen alanlardan ilklenir (EnsureInitialized idempotent).
    [RequireComponent(typeof(Rigidbody))]
    [DefaultExecutionOrder(-10)]
    public sealed class FloodBoat : MonoBehaviour, IFloodBoat
    {
        // ---- ayar ----
        public float hullMass = 400f, thrustForward = 2600f, reverseFactor = 0.18f, motorSteerDeg = 30f, idleYawAssist = 1150f;
        [Tooltip("Geri viteste DURURKEN / ileri giderken (fren) itiş çarpanı; geri hız reverseKickFadeSpeed'e çıkarken reverseFactor'a iner (azami geri hız değişmez).")]
        public float reverseKickFactor = 0.5f;
        public float reverseKickFadeSpeed = 2.5f;
        [Tooltip("İleri gazda dümene eklenen dönme momenti (N·m, gazla orantılı). Rölantide idleYawAssist geçerlidir.")]
        public float powerYawAssist = 1420f;
        [Tooltip("Geri viteste gövdenin zemine sürtünmesi (karaya/sığlığa oturan bot geri çıkabilsin). Öbür durumlarda fizik varsayılanı.")]
        public float reverseHullFriction = 0.05f;
        public float dragLongLin = 60f, dragLongQuad = 32f, dragLatLin = 600f, dragLatQuad = 500f;
        public float yawDamping = 2000f, heaveDampingRatio = 0.5f, maxSubmersion = 0.85f;
        public float mooringStiffness = 600f, mooringDamping = 500f, mooringYawStiffness = 800f, mooringYawDamping = 400f, mooringMaxForce = 1500f;
        public float holdStiffness = 9000f, holdDamping = 4500f, holdYawStiffness = 14000f, holdYawDamping = 5000f, holdMaxForce = 9000f;
        public Vector3 centerOfMassLocal = new Vector3(0f, 0.20f, -0.35f), lateralDragPointLocal = new Vector3(0f, 0.10f, -0.60f);
        public bool UseFixedUpdate = true;   // test false yapar ve Step + PhysicsScene.Simulate çağırır

        // ---- serileşen durum (fabrika yazar) ----
        [SerializeField] Transform driverSeat, propPoint, propeller, motorPivot, steeringWheel;
        [SerializeField] Transform[] slots = new Transform[FloodBoatSpec.PassengerSlots];
        [SerializeField] Transform[] motorExtras = new Transform[0];   // KB10'un altında olmayan motor parçaları (birlikte döner)
        [SerializeField] BoatMode mode = BoatMode.Moored;
        [SerializeField] Vector3 mooringPoint;
        [SerializeField] float mooringYawDeg;
        [SerializeField] float payload;

        // ---- serileşmeyen çalışma durumu ----
        const float Gravity = 9.81f;
        const float WetDepth = 0.08f;          // sonda bu kadar batınca "tam ıslak" sayılır (SubmergedFraction)
        const float PropFullDepth = 0.15f;     // pervane bu derinlikte tam itki
        const int ProbeCount = 8;

        Rigidbody rb;
        IFloodWater water;
        float throttle, steer;
        bool firm;
        Vector3 holdPoint;                     // HoldHere'in sıkı tutma noktası; demir noktası (mooringPoint) ondan ayrıdır
        float holdYawDeg;
        int drivenEnters;
        float submergedFraction, propSubmersion, lastTime;
        Vector3 lastThrustForce;
        Collider[] hullColliders;
        PhysicsMaterial slickMaterial;         // yalnız çalışma zamanı (kaydedilmez); geri viteste gövdeye takılır
        bool slickOn;

        bool basesCaptured;
        readonly List<Transform> motorNodes = new List<Transform>();
        readonly List<Vector3> motorBasePos = new List<Vector3>();
        readonly List<Quaternion> motorBaseRot = new List<Quaternion>();
        Vector3 motorPivotRoot;
        Quaternion propBaseLocal = Quaternion.identity, steerBaseLocal = Quaternion.identity;
        Vector3 propAxisLocal = Vector3.forward, steerAxisLocal = Vector3.forward;
        bool propInMotorNodes;
        float propSpinDeg;

        // ---- IFloodPassengerHost / IFloodBoat ----
        public Transform Root { get { return transform; } }
        public Rigidbody Body { get { if (rb == null) rb = GetComponent<Rigidbody>(); return rb; } }
        public BoatMode Mode { get { return mode; } }
        public bool MooringFirm { get { return mode == BoatMode.Moored && firm; } }
        public float Throttle { get { return throttle; } }
        public float Steer { get { return steer; } }
        public float PropSubmersion { get { return propSubmersion; } }
        public Vector3 MooringPoint { get { return mooringPoint; } }
        public float MooringYawDeg { get { return mooringYawDeg; } }
        public Transform DriverSeat { get { return driverSeat; } }
        public int PassengerSlotCount { get { return slots != null ? slots.Length : 0; } }
        public Transform PassengerSlot(int i) { return slots != null && i >= 0 && i < slots.Length ? slots[i] : null; }
        public Bounds HullLocalBounds { get { return new Bounds(FloodBoatSpec.HullCenter, FloodBoatSpec.HullSize); } }
        public IFloodWater Water { get { if (water == null) water = new ValleyFloodWater(); return water; } }
        public float SubmergedFraction { get { return submergedFraction; } }
        public Vector3 LastThrustForce { get { return lastThrustForce; } }
        /// HoldHere ile yazılan sıkı tutma noktası ve başlığı (MooringFirm iken yay buna çeker; MooringPoint değişmez).
        public Vector3 HoldPoint { get { return holdPoint; } }
        public float HoldYawDeg { get { return holdYawDeg; } }
        /// Driven dışındaki bir moddan Driven'a geçiş sayısı (ölçüm sayacı; serileşmez).
        public int DrivenEnters { get { return drivenEnters; } }

        public float Payload
        {
            get { return payload; }
            set
            {
                payload = Mathf.Max(0f, value);
                if (Body != null) rb.mass = hullMass + payload;
            }
        }

        public float HorizontalSpeed
        {
            get { Vector3 v = Body.linearVelocity; return Mathf.Sqrt(v.x * v.x + v.z * v.z); }
        }

        public float ForwardSpeed
        {
            get { Vector3 v = Body.linearVelocity; v.y = 0f; return Vector3.Dot(v, FlatForward(Body.rotation)); }
        }

        /// Sondaların bot-yerel konumu (y = 0: gövde tabanı).
        public static Vector3 ProbeLocal(int i)
        {
            float x = (i & 1) == 0 ? -0.75f : 0.75f;
            int row = i >> 1;
            float z = row == 0 ? -1.90f : row == 1 ? -0.65f : row == 2 ? 0.65f : 1.90f;
            return new Vector3(x, 0f, z);
        }

        public void SetWater(IFloodWater w) { water = w ?? new ValleyFloodWater(); }

        /// Fabrika bağları (serileşen alanlar). Görsel taban dönüşleri yeniden yakalanır.
        public void Bind(Transform seat, Transform prop, Transform[] passengerSlots, Transform propellerNode, Transform motorPivotNode,
            Transform[] motorExtraNodes, Transform steeringNode)
        {
            driverSeat = seat;
            propPoint = prop;
            slots = passengerSlots ?? new Transform[FloodBoatSpec.PassengerSlots];
            propeller = propellerNode;
            motorPivot = motorPivotNode;
            motorExtras = motorExtraNodes ?? new Transform[0];
            steeringWheel = steeringNode;
            basesCaptured = false;
            EnsureInitialized();
        }

        public void EnsureInitialized()
        {
            if (rb == null) rb = GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.mass = hullMass + payload;
                rb.useGravity = true;
                rb.interpolation = RigidbodyInterpolation.Interpolate;
                rb.collisionDetectionMode = rb.isKinematic ? CollisionDetectionMode.ContinuousSpeculative : CollisionDetectionMode.ContinuousDynamic;
                rb.centerOfMass = centerOfMassLocal;
                rb.linearDamping = 0f;
                rb.angularDamping = 0.8f;
                rb.maxAngularVelocity = 7f;
            }
            if (!basesCaptured && (propeller != null || motorPivot != null || steeringWheel != null)) CaptureVisualBases();
        }

        void Awake() { EnsureInitialized(); if (water == null) water = new ValleyFloodWater(); }
        void OnEnable() { EnsureInitialized(); if (water == null) water = new ValleyFloodWater(); }
        void OnDisable() { SetSlick(false); }

        void OnDestroy()
        {
            SetSlick(false);
            if (slickMaterial == null) return;
            if (Application.isPlaying) Destroy(slickMaterial); else DestroyImmediate(slickMaterial);
            slickMaterial = null;
        }

        /// Geri viteste gövde collider'larına düşük sürtünmeli malzeme takar, bırakınca özgün (boş) malzemeye döner.
        /// Malzeme serileşmez (sahneye yazılmaz); yalnız Step içinden, Driven modda açılır.
        void SetSlick(bool on)
        {
            if (on == slickOn) return;
            if (hullColliders == null) hullColliders = GetComponents<Collider>();
            if (on && slickMaterial == null)
                slickMaterial = new PhysicsMaterial("FloodBoat_GeriKayma")
                {
                    hideFlags = HideFlags.HideAndDontSave, bounciness = 0f,
                    frictionCombine = PhysicsMaterialCombine.Minimum, bounceCombine = PhysicsMaterialCombine.Minimum,
                };
            if (on) { slickMaterial.dynamicFriction = reverseHullFriction; slickMaterial.staticFriction = reverseHullFriction; }
            foreach (var c in hullColliders) if (c != null) c.sharedMaterial = on ? slickMaterial : null;
            slickOn = on;
        }

        void FixedUpdate()
        {
            if (UseFixedUpdate) Step(Time.fixedDeltaTime, Time.timeSinceLevelLoad);
        }

        void Update()
        {
            if (basesCaptured) ApplyVisuals(Time.deltaTime);
        }

        // ---- komutlar ----
        public void SetControls(float t, float s)
        {
            if (mode != BoatMode.Driven) { throttle = 0f; steer = 0f; return; }
            throttle = float.IsNaN(t) ? 0f : Mathf.Clamp(t, -1f, 1f);
            steer = float.IsNaN(s) ? 0f : Mathf.Clamp(s, -1f, 1f);
        }

        public void SetDriven()
        {
            if (mode != BoatMode.Driven) drivenEnters++;
            mode = BoatMode.Driven; firm = false;
        }

        public void SetAdrift() { mode = BoatMode.Adrift; firm = false; throttle = 0f; steer = 0f; }

        /// Demir noktasını şu anki konuma taşır (yumuşak demir).
        public void MoorHere()
        {
            mooringPoint = CurrentPosition(out Quaternion r);
            mooringYawDeg = Heading(r);
            mode = BoatMode.Moored; firm = false; throttle = 0f; steer = 0f;
        }

        /// Şu anki konumda sıkı tutar; gerçek demir (MooringPoint/MooringYawDeg) DEĞİŞMEZ, ayrı tutma noktası kullanılır.
        public void HoldHere()
        {
            holdPoint = CurrentPosition(out Quaternion r);
            holdYawDeg = Heading(r);
            mode = BoatMode.Moored; firm = true; throttle = 0f; steer = 0f;
        }

        Vector3 CurrentPosition(out Quaternion rot)
        {
            Vector3 p = Body != null ? rb.position : transform.position;
            rot = rb != null ? rb.rotation : transform.rotation;
            return p;
        }

        public void MoorAt(Vector3 worldPoint, float yawDeg)
        {
            mooringPoint = worldPoint;
            mooringYawDeg = yawDeg;
            mode = BoatMode.Moored; firm = false; throttle = 0f; steer = 0f;
        }

        public void PlaceOnWater(Vector3 worldPoint, float yawDeg)
        {
            float t = Application.isPlaying && UseFixedUpdate ? Time.timeSinceLevelLoad : lastTime;
            float y = Water.SurfaceY(worldPoint.x, worldPoint.z, t) - FloodBoatSpec.DesignWaterlineY;
            Vector3 p = new Vector3(worldPoint.x, y, worldPoint.z);
            Quaternion r = Quaternion.Euler(0f, yawDeg, 0f);
            transform.SetPositionAndRotation(p, r);
            if (Body != null)
            {
                rb.position = p;
                rb.rotation = r;
                if (!rb.isKinematic)
                {
                    rb.linearVelocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
            }
            Physics.SyncTransforms();
        }

        // ---- fizik ----
        public void Step(float dt, float time)
        {
            if (rb == null) EnsureInitialized();
            if (rb == null) return;
            if (water == null) water = new ValleyFloodWater();
            lastTime = time;

            Vector3 pos = rb.position;
            Quaternion rot = rb.rotation;
            Vector3 up = rot * Vector3.up, fwd = rot * Vector3.forward;
            Vector3 fwdH = FlatForward(rot);
            Vector3 rightH = new Vector3(fwdH.z, 0f, -fwdH.x);
            bool dynamic = !rb.isKinematic;
            float mass = rb.mass;

            // 1) kaldırma: sonda başına yay + düşey sönüm
            float k = FloodBoatSpec.NominalMass * Gravity / ProbeCount / FloodBoatSpec.DesignWaterlineY;
            float c = 2f * heaveDampingRatio * Mathf.Sqrt(k * FloodBoatSpec.NominalMass / ProbeCount);
            float wet = 0f;
            for (int i = 0; i < ProbeCount; i++)
            {
                Vector3 wp = pos + rot * ProbeLocal(i);
                float d = Mathf.Clamp(water.SurfaceY(wp.x, wp.z, time) - wp.y, 0f, maxSubmersion);
                if (d <= 0f) continue;
                wet += Mathf.Clamp01(d / WetDepth);
                if (!dynamic) continue;
                float vy = rb.GetPointVelocity(wp).y;
                rb.AddForceAtPosition(new Vector3(0f, k * d - c * vy, 0f), wp, ForceMode.Force);
            }
            submergedFraction = wet / ProbeCount;

            // 2) sürükleme: suya (akıntıya) göre hız, boyuna/yanal ayrık
            Vector3 com = rb.worldCenterOfMass;
            float vL = 0f;                         // suya göre boyuna hız (+ ileri)
            if (dynamic)
            {
                Vector2 flow = water.Flow(com.x, com.z);
                Vector3 v = rb.linearVelocity;
                Vector3 vrel = new Vector3(v.x - flow.x, 0f, v.z - flow.y);
                vL = Vector3.Dot(vrel, fwdH);
                float vT = Vector3.Dot(vrel, rightH);
                float f = Mathf.Sqrt(mass / FloodBoatSpec.NominalMass) * submergedFraction;
                rb.AddForceAtPosition(fwdH * (-f * (dragLongLin * vL + dragLongQuad * vL * Mathf.Abs(vL))), com, ForceMode.Force);
                rb.AddForceAtPosition(rightH * (-f * (dragLatLin * vT + dragLatQuad * vT * Mathf.Abs(vT))), pos + rot * lateralDragPointLocal, ForceMode.Force);
                rb.AddTorque(Vector3.up * (-yawDamping * rb.angularVelocity.y), ForceMode.Force);
            }

            // 3) motor (yalnız Driven)
            Vector3 propLocal = propPoint != null ? propPoint.localPosition : FloodBoatSpec.PropLocal;
            Vector3 propW = pos + rot * propLocal;
            propSubmersion = water.SurfaceY(propW.x, propW.z, time) - propW.y;
            lastThrustForce = Vector3.zero;
            if (mode == BoatMode.Driven)
            {
                float bite = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(propSubmersion / PropFullDepth));
                // Geri vites: dururken ve frenlerken güçlü (reverseKickFactor); geri hız arttıkça reverseFactor'a iner (azami geri hız aynı kalır).
                float rev = Mathf.Lerp(reverseFactor, Mathf.Max(reverseFactor, reverseKickFactor), Mathf.Clamp01(1f + vL / Mathf.Max(0.1f, reverseKickFadeSpeed)));
                float T = thrustForward * throttle * (throttle < 0f ? rev : 1f) * bite;
                Vector3 dir = Quaternion.AngleAxis(-steer * motorSteerDeg, up) * fwd;
                lastThrustForce = dir * T;
                if (dynamic)
                {
                    if (T != 0f) rb.AddForceAtPosition(lastThrustForce, propW, ForceMode.Force);
                    // Dümen desteği: rölantide idleYawAssist (yerinde dönüş), ileri gazda powerYawAssist (dar dönüş); geri viteste yok.
                    float idle = steer * (idleYawAssist * (1f - Mathf.Abs(throttle)) + powerYawAssist * Mathf.Max(0f, throttle)) * bite;
                    if (idle != 0f) rb.AddTorque(up * idle, ForceMode.Force);
                }
            }
            else { throttle = 0f; steer = 0f; }
            SetSlick(dynamic && mode == BoatMode.Driven && throttle < -0.05f);

            // 4) demir (yalnız Moored): kuvveti sınırlı yay + sönüm, başlık yayı; sıkı tutmada hedef tutma noktasıdır
            if (mode == BoatMode.Moored && dynamic)
            {
                float ks = firm ? holdStiffness : mooringStiffness, cs = firm ? holdDamping : mooringDamping;
                float ky = firm ? holdYawStiffness : mooringYawStiffness, cy = firm ? holdYawDamping : mooringYawDamping;
                float fmax = firm ? holdMaxForce : mooringMaxForce;
                Vector3 target = firm ? holdPoint : mooringPoint;
                float targetYaw = firm ? holdYawDeg : mooringYawDeg;
                Vector3 v = rb.linearVelocity;
                Vector3 F = new Vector3(-ks * (pos.x - target.x) - cs * v.x, 0f, -ks * (pos.z - target.z) - cs * v.z);
                float mag = F.magnitude;
                if (mag > fmax) F *= fmax / mag;
                rb.AddForce(F, ForceMode.Force);
                float dyaw = Mathf.DeltaAngle(targetYaw, Heading(rot)) * Mathf.Deg2Rad;
                rb.AddTorque(Vector3.up * (-ky * dyaw - cy * rb.angularVelocity.y), ForceMode.Force);
            }
        }

        static Vector3 FlatForward(Quaternion rot)
        {
            Vector3 f = rot * Vector3.forward;
            f.y = 0f;
            float m = f.magnitude;
            if (m < 1e-4f)
            {
                // pruva dik: gövde yukarı ekseninin tersinden türet
                f = rot * Vector3.up; f.y = 0f; f = -f; m = f.magnitude;
                if (m < 1e-4f) return Vector3.forward;
            }
            return f / m;
        }

        static float Heading(Quaternion rot)
        {
            Vector3 f = FlatForward(rot);
            return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        }

        // ---- görsel ----
        void CaptureVisualBases()
        {
            motorNodes.Clear(); motorBasePos.Clear(); motorBaseRot.Clear();
            Quaternion invRoot = Quaternion.Inverse(transform.rotation);
            if (motorPivot != null) AddMotorNode(motorPivot, invRoot);
            if (motorExtras != null)
                for (int i = 0; i < motorExtras.Length; i++)
                    if (motorExtras[i] != null && !motorNodes.Contains(motorExtras[i])) AddMotorNode(motorExtras[i], invRoot);
            motorPivotRoot = motorNodes.Count > 0 ? motorBasePos[0] : Vector3.zero;

            propInMotorNodes = propeller != null && motorNodes.Contains(propeller);
            if (propeller != null)
            {
                propBaseLocal = propeller.localRotation;
                propAxisLocal = propeller.InverseTransformDirection(transform.forward).normalized;   // şaft = pruva ekseni
            }
            if (steeringWheel != null)
            {
                steerBaseLocal = steeringWheel.localRotation;
                // "kendi ekseni": düğümün, konsol direksiyon miline (yukarı-geri eğik) en yakın yerel ekseni; pruvaya bakacak yönde
                Vector3 column = transform.TransformDirection(new Vector3(0f, 0.5f, -0.866f));
                Vector3 best = Vector3.right; float bestDot = -1f;
                for (int a = 0; a < 3; a++)
                {
                    Vector3 axis = a == 0 ? Vector3.right : a == 1 ? Vector3.up : Vector3.forward;
                    float d = Mathf.Abs(Vector3.Dot(steeringWheel.TransformDirection(axis).normalized, column));
                    if (d > bestDot) { bestDot = d; best = axis; }
                }
                if (Vector3.Dot(steeringWheel.TransformDirection(best), transform.forward) < 0f) best = -best;
                steerAxisLocal = best;
            }
            propSpinDeg = 0f;
            basesCaptured = true;
        }

        void AddMotorNode(Transform n, Quaternion invRoot)
        {
            motorNodes.Add(n);
            motorBasePos.Add(transform.InverseTransformPoint(n.position));
            motorBaseRot.Add(invRoot * n.rotation);
        }

        void ApplyVisuals(float dt)
        {
            Quaternion q = Quaternion.AngleAxis(-steer * motorSteerDeg, Vector3.up);   // bot yukarı ekseni, kök çerçevesinde
            Quaternion rootRot = transform.rotation;
            for (int i = 0; i < motorNodes.Count; i++)
            {
                Transform n = motorNodes[i];
                if (n == null) continue;
                Vector3 p = motorPivotRoot + q * (motorBasePos[i] - motorPivotRoot);
                n.SetPositionAndRotation(transform.TransformPoint(p), rootRot * (q * motorBaseRot[i]));
            }
            if (propeller != null)
            {
                propSpinDeg = Mathf.Repeat(propSpinDeg + Mathf.Abs(throttle) * 25f * 360f * dt, 360f);
                if (!propInMotorNodes) propeller.localRotation = propBaseLocal;
                propeller.localRotation = propeller.localRotation * Quaternion.AngleAxis(propSpinDeg, propAxisLocal);
            }
            if (steeringWheel != null)
                steeringWheel.localRotation = steerBaseLocal * Quaternion.AngleAxis(-steer * 90f, steerAxisLocal);
        }
    }
}
