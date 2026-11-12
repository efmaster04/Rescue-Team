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
        [Tooltip("İniş zemininde izin verilen en çok su derinliği (m). Görevin derin su eşiğinin (0.75) altında olmalı.")]
        public float exitWadeDepth = 0.45f;
        [Tooltip("Yedek iniş noktası gövde kutusuna en az bu kadar uzak olmalı (m; oyuncu kapsülü gövdenin içine konmaz).")]
        public float exitHullClearance = 0.4f;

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
        private bool testInput, releasePending, quitting;
        private float testThrottle, testSteer;
        private InputAction moveAction, steerAction, lookAction, viewAction;   // moveAction = gaz ekseni (W/S), steerAction = dümen ekseni (A/D)
        private readonly List<Vector3> exitCandidates = new List<Vector3>(48);
        private readonly List<float> exitBias = new List<float>(48);

        private void OnEnable()
        {
            // Bot GameObject'i oyuncu koltuktayken kapatılıp açıldı: ebeveyn değişimi etkinleşme sırasında yapılamaz, zorunlu iniş ilk
            // Update'e kalır (durum o zamana dek korunur). Aksi halde oyuncu koltuğa bağlı ve bileşenleri kapalı kalırdı.
            if (releasePending && PlayerAboard && StillSeated()) return;
            releasePending = false;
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

        // Oyuncu koltuktayken kapanma: yalnız bileşen kapandıysa oyuncu hemen (iniş koşulları aranmadan) indirilir; GameObject kapanıyorsa
        // ebeveyn değiştirilemez, zorunlu iniş yeniden açılıştaki ilk Update'e bırakılır.
        private void OnDisable()
        {
            DisableInput();
            if (!PlayerAboard || quitting || !gameObject.scene.isLoaded || !StillSeated()) return;   // sahne / oyun kapanıyorsa dokunma
#if UNITY_EDITOR
            if (!UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode) return;                // Play modundan çıkılıyor
#endif
            if (gameObject.activeInHierarchy && boat != null && boat.gameObject.activeInHierarchy) ForceExit();
            else releasePending = true;
        }

        private void OnApplicationQuit() { quitting = true; }

        private bool StillSeated()
        {
            if (boat == null || player == null) return false;
            return player.transform.parent == (boat.DriverSeat != null ? boat.DriverSeat : boat.transform);
        }

        private void OnDestroy()
        {
            if (moveAction != null) { moveAction.Dispose(); steerAction.Dispose(); lookAction.Dispose(); viewAction.Dispose(); }
            moveAction = steerAction = lookAction = viewAction = null;
        }

        // ---- girdi (koltuğun kendi eylemleri; yalnız bottayken açık) ----
        // Gaz ve dümen AYRI eksenlerdir (iki 1DAxis): tek 2DVector bileşiği W+A/D birlikteyken (0.71, 0.71)'e normalleşip
        // hem gazı hem dümeni kısıyordu.
        private void EnsureInput()
        {
            if (moveAction != null) return;
            moveAction = new InputAction("BoatThrottle", InputActionType.Value);
            moveAction.AddCompositeBinding("1DAxis").With("Negative", "<Keyboard>/s").With("Positive", "<Keyboard>/w");
            steerAction = new InputAction("BoatSteer", InputActionType.Value);
            steerAction.AddCompositeBinding("1DAxis").With("Negative", "<Keyboard>/a").With("Positive", "<Keyboard>/d");
            lookAction = new InputAction("BoatLook", InputActionType.Value, "<Mouse>/delta");
            viewAction = new InputAction("BoatView", InputActionType.Button, "<Keyboard>/v");
        }

        private void EnableInput() { EnsureInput(); moveAction.Enable(); steerAction.Enable(); lookAction.Enable(); viewAction.Enable(); }

        private void DisableInput()
        {
            if (moveAction == null) return;
            moveAction.Disable(); steerAction.Disable(); lookAction.Disable(); viewAction.Disable();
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
                throttle = Mathf.Clamp(moveAction.ReadValue<float>(), -1f, 1f);
                steer = Mathf.Clamp(steerAction.ReadValue<float>(), -1f, 1f);
            }
        }

        private void Update()
        {
            if (releasePending)
            {
                releasePending = false;
                ForceExit();
                return;
            }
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
            return FindExit(out point, out _) == ExitBlock.None;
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

        /// Bot demir noktasına exitNearMooring içinde mi (iniş sonrası demire bağlanır; değilse olduğu yerde tutulur).
        public bool NearMooring
        {
            get
            {
                if (boat == null) return false;
                Vector3 d = boat.transform.position - boat.MooringPoint; d.y = 0f;
                return d.magnitude <= exitNearMooring;
            }
        }

        /// Gövde ayak izinin (9 nokta) altındaki en küçük analitik su derinliği ≤ exitWadeDepth: bot sığlığa / karaya değiyor.
        public bool HullInShallows
        {
            get
            {
                if (boat == null || boat.Water == null) return false;
                Bounds b = boat.HullLocalBounds;
                Transform root = boat.transform;
                for (int ix = -1; ix <= 1; ix++)
                    for (int iz = -1; iz <= 1; iz++)
                    {
                        Vector3 w = root.TransformPoint(new Vector3(b.center.x + ix * b.extents.x, 0f, b.center.z + iz * b.extents.z));
                        if (boat.Water.Depth(w.x, w.z) <= exitWadeDepth) return true;
                    }
                return false;
            }
        }

        // İniş kapsülü boş mu: oyuncunun, botun kendi collider'larının ve botun altındakilerin (yolcular) dışında bir şeye değmiyor.
        private bool CapsuleFree(Vector3 p)
        {
            int n = Physics.OverlapCapsuleNonAlloc(p + Vector3.up * 0.35f, p + Vector3.up * 1.4f, 0.3f, overlap, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = overlap[i];
                if (c == null || c.transform.IsChildOf(player.transform) || c.transform.IsChildOf(boat.transform)) continue;
                return false;
            }
            return true;
        }

        // Yedek iniş noktası: kıyı zemini (analitik derinlik ≤ exitWadeDepth, altında analitik zemine ± 0.5 m statik collider, eğim uygun),
        // gövde kutusuna exitHullClearance'tan yakın değil, kapsül boş. Çatı / balkon gibi zeminden yüksek yüzeyler sayılmaz.
        private bool Standable(Vector3 candidate, out Vector3 ground)
        {
            ground = candidate;
            IFloodWater w = boat.Water;
            if (w == null) return false;
            float depth = w.Depth(candidate.x, candidate.z);
            if (depth > exitWadeDepth) return false;
            if (HullDistance(candidate, out _) < exitHullClearance) return false;
            float groundY = w.SurfaceY(candidate.x, candidate.z, Time.timeSinceLevelLoad) - depth;
            int n = Physics.RaycastNonAlloc(new Vector3(candidate.x, groundY + 2f, candidate.z), Vector3.down, groundHits, 3f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity; Vector3 normal = Vector3.up;
            for (int i = 0; i < n; i++)
            {
                var c = groundHits[i].collider;
                if (c == null || c.attachedRigidbody != null || c.transform.IsChildOf(player.transform)) continue;
                if (groundHits[i].distance < best) { best = groundHits[i].distance; ground.y = groundHits[i].point.y; normal = groundHits[i].normal; }
            }
            if (float.IsInfinity(best) || Mathf.Abs(ground.y - groundY) > 0.5f || normal.y < 0.6f) return false;
            return CapsuleFree(ground);
        }

        // Adaylar: (demir yakınında) biniş noktasının çevresi — kıyı içi ve kıyı boyunca; sonra gövdenin iskele / sancak / pruva / kıç
        // çevresinde üç halka (0.8, 1.6, 2.6 m). bias küçük olan önce (biniş noktası çevresi önceliklidir).
        private void BuildExitCandidates(bool near, Vector3 spot)
        {
            exitCandidates.Clear(); exitBias.Clear();
            Transform root = boat.transform;
            if (near)
            {
                Vector3 inland = spot - root.position; inland.y = 0f;
                inland = inland.sqrMagnitude > 1e-4f ? inland.normalized : -root.right;
                Vector3 along = new Vector3(inland.z, 0f, -inland.x);
                for (int a = 0; a <= 2; a++)
                    for (int s = -2; s <= 2; s++)
                    {
                        if (a == 0 && s == 0) continue;
                        exitCandidates.Add(spot + inland * (1.0f * a) + along * (1.1f * s));
                        exitBias.Add(-100f + a + Mathf.Abs(s));
                    }
            }
            Bounds b = boat.HullLocalBounds;
            Vector3 seatLocal = boat.DriverSeat != null ? root.InverseTransformPoint(boat.DriverSeat.position) : Vector3.zero;
            for (int ring = 0; ring < 3; ring++)
            {
                float r = ring == 0 ? 0.8f : ring == 1 ? 1.6f : 2.6f;
                float hx = b.extents.x + r, hz = b.extents.z + r;
                for (int k = -2; k <= 2; k++)
                {
                    float z = b.center.z + hz * k * 0.5f, x = b.center.x + hx * k * 0.5f;
                    AddHullCandidate(root, new Vector3(-hx, 0f, z), seatLocal);
                    AddHullCandidate(root, new Vector3(hx, 0f, z), seatLocal);
                    if (k > -2 && k < 2)
                    {
                        AddHullCandidate(root, new Vector3(x, 0f, hz), seatLocal);
                        AddHullCandidate(root, new Vector3(x, 0f, -hz), seatLocal);
                    }
                }
            }
        }

        private void AddHullCandidate(Transform root, Vector3 local, Vector3 seatLocal)
        {
            exitCandidates.Add(root.TransformPoint(local));
            float dx = local.x - seatLocal.x, dz = local.z - seatLocal.z;
            exitBias.Add(Mathf.Sqrt(dx * dx + dz * dz));
        }

        /// İniş kararı ve noktası. Sıra: (1) bot neredeyse durmuş olmalı; (2) demir yakınında ve biniş noktası boşsa orası;
        /// (3) değilse yedek kıyı noktası — demir yakınında her zaman aranır, demirden uzakta yalnız gövde sığlığa / karaya değiyorsa
        /// (derin suda, akıntıda iniş yok). Bot kendi gövdesiyle biniş noktasını kapatsa da, karaya otursa da oyuncu kilitlenmez.
        private ExitBlock FindExit(out Vector3 point, out bool grounded)
        {
            grounded = GroundedExitPoint(out point);
            if (ExitSpeed > exitMaxSpeed) return ExitBlock.Moving;
            bool near = NearMooring;
            if (near && HullDistance(point, out _) >= 0.35f && CapsuleFree(point)) return ExitBlock.None;
            if (!near && !HullInShallows) return ExitBlock.Far;
            BuildExitCandidates(near, point);
            float bestScore = float.PositiveInfinity; Vector3 best = point;
            for (int i = 0; i < exitCandidates.Count; i++)
            {
                if (exitBias[i] >= bestScore) continue;
                if (!Standable(exitCandidates[i], out Vector3 g)) continue;
                bestScore = exitBias[i]; best = g;
            }
            if (float.IsInfinity(bestScore)) return near ? ExitBlock.Occupied : ExitBlock.Far;
            point = best; grounded = true;
            return ExitBlock.None;
        }

        /// Reddedince NoticeMoving (hız) ya da NoticeNoExit (demirden uzak / iniş noktası dolu) gösterir. Biniş kilidi sürerken sessizce false.
        public bool TryExit()
        {
            if (!PlayerAboard || boat == null || player == null) return false;
            if (Time.time - lockedAt < lockoutSeconds) return false;
            if (boardingSpot == null) { GameNotice.Show(NoticeNoExit); return false; }
            ExitBlock block = FindExit(out Vector3 point, out bool grounded);
            bool nearMooring = NearMooring;
            if (block == ExitBlock.Moving) { GameNotice.Show(NoticeMoving); return false; }
            if (block != ExitBlock.None) { GameNotice.Show(NoticeNoExit); return false; }
            if (!grounded) Debug.LogWarning("UYARI FloodBoatSeat: iniş noktasının altında statik zemin bulunamadı, biniş noktasının y'si kullanıldı (" + point.y.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + ")");

            Release(point, nearMooring);
            return true;
        }

        // Oyuncuyu koltuktan indirir: ebeveyn, kapatılan bileşenler / collider'lar, kamera ve sürücü yükü geri yüklenir.
        private void Release(Vector3 point, bool moorAtMooring)
        {
            Transform root = player.transform;
            Vector3 face = boat.transform.position - point; face.y = 0f;
            Quaternion facing = face.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(face.normalized, Vector3.up) : boardingSpot != null ? boardingSpot.rotation : root.rotation;

            root.SetParent(savedParent, true);
            SetSeated(seatedAnimator, 0);
            foreach (var c in disabledColliders) if (c != null) c.enabled = true;
            foreach (var b in disabledBehaviours) if (b != null) b.enabled = true;
            disabledColliders.Clear();
            disabledBehaviours.Clear();
            player.Teleport(point, facing);

            boat.Payload -= driverMass;
            // demir yakınında demire bağlanır; uzakta (sığlıkta / kıyıda inildiyse) olduğu yerde tutulur — demire doğru sürüklenmez
            if (moorAtMooring) boat.MoorAt(boat.MooringPoint, boat.MooringYawDeg);
            else boat.HoldHere();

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
        }

        /// Zorunlu iniş (koltuk bileşeni / bot kapatılırken): hız, demire uzaklık ve biniş kilidi aranmaz. Nokta: bulunabiliyorsa olağan
        /// iniş noktası (biniş noktası ya da yedek kıyı noktası), yoksa biniş noktasının zemini; bot demire bağlanır.
        public bool ForceExit()
        {
            if (!PlayerAboard || boat == null || player == null) return false;
            if (player.transform.parent != (boat.DriverSeat != null ? boat.DriverSeat : boat.transform)) return false;
            Vector3 point; bool moorHere = false;
            if (boardingSpot != null)
            {
                bool near = NearMooring;
                GroundedExitPoint(out point);
                if (!(near && HullDistance(point, out _) >= 0.35f && CapsuleFree(point)))
                {
                    Vector3 spotGround = point;
                    BuildExitCandidates(near, point);
                    float bestScore = float.PositiveInfinity;
                    for (int i = 0; i < exitCandidates.Count; i++)
                    {
                        if (exitBias[i] >= bestScore || !Standable(exitCandidates[i], out Vector3 g)) continue;
                        bestScore = exitBias[i]; point = g;
                    }
                    if (float.IsInfinity(bestScore)) point = spotGround;
                    else moorHere = !near;
                }
            }
            else point = player.transform.position;
            Release(point, !moorHere);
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
