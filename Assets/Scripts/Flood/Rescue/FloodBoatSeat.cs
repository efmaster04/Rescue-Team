using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace RescueFlood
{
    /// Kurtarma botunun sürücü koltuğu: kuru kıyıdan biniş, sürüş (W/S gaz, A/D dümen, fare, V) ve demir yakınında iniş.
    /// Minibüs deseni (ServiceVanDriver): oturunca oyuncunun hareket/etkileşim bileşenleri ve collider'ları kapanır, kök koltuğa bağlanır.
    /// E tuşunu bu sınıf OKUMAZ: hakem (FloodInteraction, N3b) CanBoard/TryBoard/CanExit/TryExit çağırır.
    /// Statik alan yok; ayar ve referanslar serileşir, çalışma durumu OnEnable'da sıfırlanır (domain/sahne reload kapalı).
    [DefaultExecutionOrder(-30)]
    public sealed class FloodBoatSeat : MonoBehaviour
    {
        public FloodBoat boat;
        public ThirdPersonPlayer player;
        public OrbitCamera orbitCamera;
        public Transform boardingSpot;
        public float boardRange = 2.5f, boardFacingDeg = 75f, exitMaxSpeed = 0.5f, exitNearMooring = 5f, lockoutSeconds = 0.4f, driverMass = 80f;
        public float driveCameraDistance = 7f, driveCameraPivotHeight = 1.6f;
        [Tooltip("HasInput eşiği: |gaz| ya da |dümen| bundan büyükse sürücü girdi veriyor sayılır.")]
        public float inputEps = 0.05f;

        public const string NoticeBoarded = "Bota bindin: W/S gaz-geri, A/D dümen, V görünüm. Kıyıda dururken E ile in.";
        public const string NoticeMoving = "Bot durmadan inilmez";
        public const string NoticeNoExit = "Burada inilemez — kurtarma alanındaki bağlama yerine dön";
        private const string ParamSeated = "Seated";

        public bool PlayerAboard { get; private set; }
        public int Boardings { get; private set; }
        public int Exits { get; private set; }
        public Vector3 LastExitPoint { get; private set; }

        private enum ExitBlock { None, Moving, Far, Occupied }

        // ---- çalışma durumu (serileşmez; OnEnable sıfırlar) ----
        private readonly List<Behaviour> disabledBehaviours = new List<Behaviour>();
        private readonly List<Collider> disabledColliders = new List<Collider>();
        private readonly Collider[] overlap = new Collider[16];
        private readonly RaycastHit[] groundHits = new RaycastHit[16];
        private Transform savedParent;
        private Animator seatedAnimator;
        private PlayerInteraction interaction;
        private float lockedAt = -100f, lastHeading;
        private float savedDistance, savedPivot;
        private Transform savedIgnoreRoot;
        private bool cameraSaved;
        private bool testInput;
        private float testThrottle, testSteer;
        private InputAction moveAction, lookAction, viewAction;

        private void OnEnable()
        {
            PlayerAboard = false;
            Boardings = 0;
            Exits = 0;
            LastExitPoint = Vector3.zero;
            disabledBehaviours.Clear();
            disabledColliders.Clear();
            savedParent = null;
            seatedAnimator = null;
            interaction = null;
            lockedAt = -100f;
            cameraSaved = false;
            testInput = false;
            testThrottle = testSteer = 0f;
            if (boat == null) boat = GetComponent<FloodBoat>();
        }

        private void OnDisable() { DisableInput(); }

        private void OnDestroy()
        {
            if (moveAction != null) { moveAction.Dispose(); lookAction.Dispose(); viewAction.Dispose(); }
            moveAction = lookAction = viewAction = null;
        }

        // ---- girdi (koltuğun kendi eylemleri; yalnız bottayken açık) ----
        private void EnsureInput()
        {
            if (moveAction != null) return;
            moveAction = new InputAction("BoatMove", InputActionType.Value);
            moveAction.AddCompositeBinding("2DVector")
                .With("Up", "<Keyboard>/w").With("Down", "<Keyboard>/s")
                .With("Left", "<Keyboard>/a").With("Right", "<Keyboard>/d");
            lookAction = new InputAction("BoatLook", InputActionType.Value, "<Mouse>/delta");
            viewAction = new InputAction("BoatView", InputActionType.Button, "<Keyboard>/v");
        }

        private void EnableInput() { EnsureInput(); moveAction.Enable(); lookAction.Enable(); viewAction.Enable(); }

        private void DisableInput()
        {
            if (moveAction == null) return;
            moveAction.Disable(); lookAction.Disable(); viewAction.Disable();
        }

        /// Test kancası: açıkken klavye/fare yerine verilen gaz ve dümen kullanılır (kamera girdisi okunmaz).
        public void SetTestInput(bool on, float throttle = 0f, float steer = 0f)
        {
            testInput = on;
            testThrottle = on ? Mathf.Clamp(throttle, -1f, 1f) : 0f;
            testSteer = on ? Mathf.Clamp(steer, -1f, 1f) : 0f;
        }

        // ---- biniş ----
        public bool CanBoard()
        {
            if (PlayerAboard || boat == null || player == null) return false;
            if (!isActiveAndEnabled || !player.isActiveAndEnabled) return false;
            if (boat.Mode != BoatMode.Moored) return false;
            if (Time.time - lockedAt < lockoutSeconds) return false;
            if (!player.HasControl || player.IsDown || player.Piggyback != null || player.Rope != null ||
                player.HeldStretcher != null || player.HeldCoil != null) return false;
            if (interaction == null) interaction = player.GetComponent<PlayerInteraction>();
            if (interaction != null && !string.IsNullOrEmpty(interaction.CurrentHint)) return false;

            Vector3 pos = player.transform.position;
            float dist = HullDistance(pos, out Vector3 nearest);
            if (dist > boardRange) return false;
            if (dist > 0.05f)
            {
                Vector3 to = nearest - pos; to.y = 0f;
                Vector3 fwd = player.transform.forward; fwd.y = 0f;
                if (fwd.sqrMagnitude > 1e-6f && Vector3.Angle(fwd, to) > boardFacingDeg) return false;
            }
            return true;
        }

        /// Dünya noktasından gövde kutusuna (bot kökü yereli, HullLocalBounds) yatay uzaklık; nearest = kutunun en yakın noktası (dünya).
        public float HullDistance(Vector3 worldPoint, out Vector3 nearest)
        {
            Transform root = boat.transform;
            Bounds b = boat.HullLocalBounds;
            Vector3 local = root.InverseTransformPoint(worldPoint);
            Vector3 min = b.min, max = b.max;
            Vector3 clamped = new Vector3(Mathf.Clamp(local.x, min.x, max.x), local.y, Mathf.Clamp(local.z, min.z, max.z));
            nearest = root.TransformPoint(clamped);
            float dx = nearest.x - worldPoint.x, dz = nearest.z - worldPoint.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        public bool TryBoard()
        {
            if (!CanBoard()) return false;
            Transform root = player.transform;
            savedParent = root.parent;
            disabledBehaviours.Clear();
            disabledColliders.Clear();
            foreach (var b in root.GetComponents<Behaviour>())
            {
                if (b is Animator || b is FirstPersonBody || b is PlayerHealth) continue;
                if (!b.enabled) continue;
                b.enabled = false;
                disabledBehaviours.Add(b);
            }
            foreach (var c in root.GetComponentsInChildren<Collider>())
            {
                if (!c.enabled) continue;
                c.enabled = false;
                disabledColliders.Add(c);
            }

            Transform seat = boat.DriverSeat != null ? boat.DriverSeat : boat.transform;
            root.SetParent(seat, true);
            root.localPosition = Vector3.zero;
            root.localRotation = Quaternion.identity;
            seatedAnimator = player.animator != null ? player.animator : root.GetComponent<Animator>();
            SetSeated(seatedAnimator, 1);

            boat.Payload += driverMass;
            boat.SetDriven();

            lastHeading = Heading();
            if (orbitCamera != null)
            {
                savedDistance = orbitCamera.distance;
                savedPivot = orbitCamera.pivotHeight;
                savedIgnoreRoot = orbitCamera.obstructionIgnoreRoot;
                cameraSaved = true;
                orbitCamera.distance = driveCameraDistance;
                orbitCamera.pivotHeight = driveCameraPivotHeight;
                orbitCamera.obstructionIgnoreRoot = boat.transform;
                orbitCamera.Yaw = lastHeading;
            }
            EnableInput();
            PlayerAboard = true;
            lockedAt = Time.time;
            Boardings++;
            Physics.SyncTransforms();
            GameNotice.Show(NoticeBoarded);
            return true;
        }

        // ---- sürüş ----

        /// Oyuncu koltukta ve gaz ya da dümen girdisi eşik (inputEps) üstünde. Bot modundan bağımsız, o anki girdiden okunur
        /// (koltuğun Update'inden önce çalışan yönetici de aynı karenin girdisini görür).
        public bool HasInput
        {
            get
            {
                if (!PlayerAboard) return false;
                ReadDrive(out float throttle, out float steer);
                return Mathf.Abs(throttle) > inputEps || Mathf.Abs(steer) > inputEps;
            }
        }

        private void ReadDrive(out float throttle, out float steer)
        {
            throttle = 0f; steer = 0f;
            if (testInput) { throttle = testThrottle; steer = testSteer; }
            else if (moveAction != null && moveAction.enabled)
            {
                Vector2 m = moveAction.ReadValue<Vector2>();
                throttle = m.y; steer = m.x;
            }
        }

        private void Update()
        {
            if (!PlayerAboard || boat == null) return;
            ReadDrive(out float throttle, out float steer);
            Vector2 look = Vector2.zero;
            bool view = false;
            if (!testInput && moveAction != null)
            {
                look = lookAction.ReadValue<Vector2>();
                view = viewAction.WasPressedThisFrame();
            }
            if (boat.Mode == BoatMode.Driven) boat.SetControls(throttle, steer);
            if (orbitCamera != null)
            {
                if (!testInput)
                {
                    orbitCamera.Rotate(look);
                    if (view) orbitCamera.ToggleMode();
                }
                // kamera botla birlikte döner (fare yine yörüngeyi oynatır)
                float yaw = Heading();
                orbitCamera.Yaw += Mathf.DeltaAngle(lastHeading, yaw);
                lastHeading = yaw;
            }
        }

        private float Heading()
        {
            Vector3 f = boat.transform.forward; f.y = 0f;
            return f.sqrMagnitude > 1e-6f ? Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg : 0f;
        }

        // ---- iniş ----
        public bool CanExit(out Vector3 point)
        {
            point = Vector3.zero;
            if (boardingSpot == null) return false;
            GroundedExitPoint(out point);
            if (!PlayerAboard || boat == null) return false;
            if (Time.time - lockedAt < lockoutSeconds) return false;
            return ExitState(point) == ExitBlock.None;
        }

        /// İniş hedefi: biniş noktasının yatay konumu, y'si aşağı doğru Raycast ile statik zemine oturtulur (tetikleyiciler, Rigidbody'li
        /// gövdeler ve oyuncu hariç). Zemin bulunamazsa biniş noktasının kendi (analitik) y'si kullanılır ve false döner.
        public bool GroundedExitPoint(out Vector3 point)
        {
            point = boardingSpot != null ? boardingSpot.position : Vector3.zero;
            if (boardingSpot == null) return false;
            int n = Physics.RaycastNonAlloc(point + Vector3.up * 1.5f, Vector3.down, groundHits, 4f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                var c = groundHits[i].collider;
                if (c == null || c.attachedRigidbody != null) continue;
                if (player != null && c.transform.IsChildOf(player.transform)) continue;
                if (groundHits[i].distance < best) { best = groundHits[i].distance; point.y = groundHits[i].point.y; }
            }
            return best < float.PositiveInfinity;
        }

        /// İniş koşulundaki hız (m/s): botun yatay hızının SUYA GÖRE büyüklüğü (hız − o noktadaki akıntı) ile yere göre büyüklüğünden
        /// küçüğü. Akıntıyla sürüklenen bot da, demir yayıyla ya da kıyıya dayanıp yere göre duran bot da "duruyor" sayılır.
        public float ExitSpeed
        {
            get
            {
                if (boat == null || boat.Body == null) return 0f;
                Vector3 v = boat.Body.linearVelocity;
                Vector3 p = boat.transform.position;
                Vector2 flow = boat.Water != null ? boat.Water.Flow(p.x, p.z) : Vector2.zero;
                float rel = new Vector2(v.x - flow.x, v.z - flow.y).magnitude;
                return Mathf.Min(rel, new Vector2(v.x, v.z).magnitude);
            }
        }

        private ExitBlock ExitState(Vector3 p)
        {
            if (ExitSpeed > exitMaxSpeed) return ExitBlock.Moving;
            Vector3 d = boat.transform.position - boat.MooringPoint; d.y = 0f;
            if (d.magnitude > exitNearMooring) return ExitBlock.Far;
            int n = Physics.OverlapCapsuleNonAlloc(p + Vector3.up * 0.35f, p + Vector3.up * 1.4f, 0.3f, overlap, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = overlap[i];
                if (c == null || c.transform.IsChildOf(player.transform)) continue;
                return ExitBlock.Occupied;
            }
            return ExitBlock.None;
        }

        /// Reddedince NoticeMoving (hız) ya da NoticeNoExit (demirden uzak / iniş noktası dolu) gösterir. Biniş kilidi sürerken sessizce false.
        public bool TryExit()
        {
            if (!PlayerAboard || boat == null || player == null) return false;
            if (Time.time - lockedAt < lockoutSeconds) return false;
            if (boardingSpot == null) { GameNotice.Show(NoticeNoExit); return false; }
            bool grounded = GroundedExitPoint(out Vector3 point);
            ExitBlock block = ExitState(point);
            if (block == ExitBlock.Moving) { GameNotice.Show(NoticeMoving); return false; }
            if (block != ExitBlock.None) { GameNotice.Show(NoticeNoExit); return false; }
            if (!grounded) Debug.LogWarning("UYARI FloodBoatSeat: iniş noktasının altında statik zemin bulunamadı, biniş noktasının y'si kullanıldı (" + point.y.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + ")");

            Transform root = player.transform;
            Vector3 face = boat.transform.position - point; face.y = 0f;
            Quaternion facing = face.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(face.normalized, Vector3.up) : boardingSpot.rotation;

            root.SetParent(savedParent, true);
            SetSeated(seatedAnimator, 0);
            foreach (var c in disabledColliders) if (c != null) c.enabled = true;
            foreach (var b in disabledBehaviours) if (b != null) b.enabled = true;
            disabledColliders.Clear();
            disabledBehaviours.Clear();
            player.Teleport(point, facing);

            boat.Payload -= driverMass;
            boat.MoorAt(boat.MooringPoint, boat.MooringYawDeg);

            if (orbitCamera != null && cameraSaved)
            {
                orbitCamera.distance = savedDistance;
                orbitCamera.pivotHeight = savedPivot;
                orbitCamera.obstructionIgnoreRoot = savedIgnoreRoot;
            }
            cameraSaved = false;
            DisableInput();
            testInput = false; testThrottle = testSteer = 0f;
            PlayerAboard = false;
            savedParent = null;
            seatedAnimator = null;
            lockedAt = Time.time;
            Exits++;
            LastExitPoint = point;
            return true;
        }

        private static void SetSeated(Animator a, int value)
        {
            if (a == null || a.runtimeAnimatorController == null) return;
            foreach (var p in a.parameters)
                if (p.name == ParamSeated && p.type == AnimatorControllerParameterType.Int) { a.SetInteger(ParamSeated, value); return; }
        }
    }
}
