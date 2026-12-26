using System.Collections.Generic;
using UnityEngine;

namespace RescueHazards
{
    // Yangın söndürücü tüp: yerden alınır, tek elde taşınır (hafif sınıf), Use ile püskürtür.
    // Girdi okumaz. Söndürme ve doluluk yalnız Use içinde değişir; ileride ağda Use'u host çağırır.
    // Kök: modelin taban ortası, +Z ileri. Model çocuk nesnedir ve FBX'in kendi eksen dönüşünü korur.
    [DefaultExecutionOrder(60)] // taşıyıcı hareket ettikten sonra elde konumlanır (LootItem ile aynı)
    [RequireComponent(typeof(BoxCollider), typeof(SprayVisual))]
    public class Extinguisher : MonoBehaviour, IHeldTool, ICarriedProp, IWorldInteractable
    {
        // fire_extinguisher_meta.json sınırları ve Grip_R, Unity ekseninde
        private static readonly Vector3 BoundsCenter = new Vector3(-0.022f, 0.25f, -0.04f);
        private static readonly Vector3 BoundsSize = new Vector3(0.205f, 0.5f, 0.24f);
        private static readonly Vector3 GripLocal = new Vector3(0f, 0.43f, -0.087f);
        private const float PalmInset = 0.02f;      // CarryHandIK.lightGripInset: avuç, kutunun tepesinden bu kadar aşağıda
        private const float StopAfterSeconds = 0.2f; // Use çağrısı kesilirse püskürtme görseli kapanır

        public SpraySettings settings = new SpraySettings();
        [Tooltip("Elde sağ tıkla fırlatılabilsin mi")]
        public bool allowThrow;
        [Tooltip("Oyuncu kökünden tüpe yatay uzaklık (m)")]
        public float interactRange = 1.3f;
        [Tooltip("Köpüğün çıktığı yer (kök uzayında)")]
        public Vector3 nozzleLocal = new Vector3(-0.03f, 0.4f, 0.1f);

        private readonly List<SprayHit> hits = new List<SprayHit>();
        private static readonly RaycastHit[] reachHits = new RaycastHit[16];
        private SprayTank tank;
        private BoxCollider box;
        private Rigidbody flightBody;
        private float lastUse, flightStart, slowSince;
        private Vector3 homePosition;
        private Quaternion homeRotation;

        public ThirdPersonPlayer Holder { get; private set; }
        public float Fill01 => Tank.Fill01;
        public bool IsEmpty => Tank.IsEmpty;
        public bool IsFlying => flightBody != null;

        // Görselin okuduğu durum
        public bool IsSpraying { get; private set; }
        public Vector3 SprayDirection { get; private set; } = Vector3.forward;
        public float SprayReach { get; private set; }     // eksen boyunca ilk duvara kadar (m)
        public Vector3 AimPoint { get; private set; }
        // Püskürtmede en çok doz alan yanan hedef; HasHit yalnız IsSpraying iken anlamlıdır
        public bool HasHit { get; private set; }
        public Vector3 HitPoint { get; private set; }

        // Boş tüple deneme (HUD "Tüp boş" yazısı için). Tuş basılı kaldıkça true; her yeni basış sayacı bir artırır.
        // Yalnız Use, bırakma ve Refill değiştirir.
        public bool EmptyAttempt { get; private set; }
        public int EmptyAttempts { get; private set; }
        public Vector3 NozzlePosition => transform.TransformPoint(nozzleLocal);

        private SprayTank Tank => tank ??= new SprayTank(settings);
        private BoxCollider Box => box != null ? box : box = GetComponent<BoxCollider>();

        // Sahne kurucusu için: model = SM_FireExtinguisher'ın sahnedeki örneği (dönüşüne dokunulmamış)
        public static Extinguisher Create(GameObject model, Transform parent, Vector3 position, Quaternion rotation)
        {
            var root = new GameObject("Extinguisher");
            root.transform.SetParent(parent, false);
            root.transform.SetPositionAndRotation(position, rotation);
            Quaternion importRotation = model.transform.localRotation;
            model.transform.SetParent(root.transform, false);
            model.transform.SetLocalPositionAndRotation(Vector3.zero, importRotation);
            var tool = root.AddComponent<Extinguisher>();
            tool.FitCollider();
            return tool;
        }

        private void Reset() => FitCollider();

        private void Awake()
        {
            homePosition = transform.position;
            homeRotation = transform.rotation;
        }

        private void FitCollider()
        {
            Box.center = BoundsCenter;
            Box.size = BoundsSize;
        }

        public void Refill()
        {
            Tank.Refill();
            EmptyAttempt = false;
        }

        // ---- IHeldTool ----
        public bool AllowThrow => allowThrow;

        // Tüpün durumunu değiştiren tek yol. origin/direction: nişan ışını (oyuncu verir).
        public void Use(bool held, Vector3 origin, Vector3 direction, float dt)
        {
            // Püskürtürken boşalan tüpte de tuş basılı kaldıkça deneme sayılır: oyuncu neden durduğunu görür
            bool rejected = held && IsEmpty;
            if (rejected && !EmptyAttempt) EmptyAttempts++;
            EmptyAttempt = rejected;
            if (rejected) lastUse = Time.time;
            if (!held || IsEmpty || !(direction.sqrMagnitude > 1e-6f))
            {
                IsSpraying = false;
                return;
            }
            direction.Normalize();
            lastUse = Time.time;
            int steps = Tank.Advance(dt);
            IsSpraying = true;
            SprayDirection = direction;

            // Tüp ince duvarın öbür yüzüne taşmışsa oradan söndüremez: çıkış noktası taşıyanın gövdesinden görünmeli
            bool muzzleBlocked = Holder != null && GroundProbe.LineBlocked(Holder.transform.position + Vector3.up * 0.8f, origin);
            SprayReach = muzzleBlocked ? 0f : Reach(origin, direction);
            AimPoint = origin + direction * SprayReach;
            if (muzzleBlocked)
            {
                HasHit = false;
                return;
            }

            for (int i = 0; i < steps; i++)
            {
                SprayCone.Distribute(settings, origin, direction, settings.dosePerSecond * SpraySettings.StepSeconds,
                    SuppressionTargets.All, GroundProbe.LineBlocked, hits);
                float most = 0f;
                HasHit = false;
                foreach (var hit in hits)
                {
                    hit.Target.Suppress(hit.Dose);
                    if (hit.Dose <= most || (hit.Target is FireNodeTarget room && !room.IsBurning)) continue;
                    most = hit.Dose;
                    HasHit = true;
                    HitPoint = hit.Target.Center;
                }
            }
        }

        private float Reach(Vector3 origin, Vector3 direction)
        {
            float reach = settings.range;
            int n = Physics.RaycastNonAlloc(origin, direction, reachHits, reach, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
                if (reachHits[i].distance < reach && !GroundProbe.IsMovingGameObject(reachHits[i].collider)) reach = reachHits[i].distance;
            return reach;
        }

        // ---- IWorldInteractable: yerden alma, eldeyken aynı eylemle bırakma ----
        public string Hint => Holder == null ? "Yangın söndürücüyü al" : "Yangın söndürücüyü bırak";
        public float HoldSeconds => 0f;

        public bool CanUse(ThirdPersonPlayer player)
        {
            if (player == null || player.IsDown) return false;
            if (Holder != null) return Holder == player;
            if (IsFlying || player.HeldProp != null || player.HeldValuable != null || player.HeldCone != null || player.HeldCoil != null
                || player.HeldStretcher != null || player.Piggyback != null || player.Rope != null) return false;
            Vector3 center = Center, d = center - player.transform.position;
            float height = d.y;
            d.y = 0f;
            return d.magnitude <= interactRange && Mathf.Abs(height) <= 1.6f
                && RopeAnchor.FacingTarget(player.transform.position, player.transform.forward, center, 45f, 0.3f);
        }

        public void Use(ThirdPersonPlayer player)
        {
            if (!CanUse(player)) return;
            if (Holder == player)
            {
                player.HeldProp = null;
                DropFrom(player);
                return;
            }
            Holder = player;
            player.HeldProp = this;
            Box.enabled = false;
            FollowHolder();
        }

        // ---- IHeldProp (çağıran HeldProp'u önce boşaltır) ----
        public Vector3 Center => transform.TransformPoint(BoundsCenter);

        public void DropFrom(ThirdPersonPlayer by)
        {
            Release();
            Vector3 from = by != null ? by.transform.position : transform.position;
            Vector3 forward = by != null ? by.transform.forward : transform.forward;
            forward.y = 0f;
            forward = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;
            // Duvar dibinde bırakılırsa duvarın arkasına geçmesin
            Vector3 at = from + forward * 0.6f;
            if (GroundProbe.LineBlocked(from + Vector3.up * 0.5f, at + forward * 0.15f + Vector3.up * 0.5f)) at = from;
            if (GroundProbe.Find(at + Vector3.up, 5f, out RaycastHit ground)) at = ground.point;
            transform.SetPositionAndRotation(at, Quaternion.LookRotation(forward, Vector3.up));
            Box.enabled = true;
        }

        public void ThrowFrom(ThirdPersonPlayer by, Vector3 velocity)
        {
            Release();
            Box.enabled = true;
            flightBody = gameObject.AddComponent<Rigidbody>();
            flightBody.mass = 5f;
            flightBody.interpolation = RigidbodyInterpolation.Interpolate;
            flightBody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            flightBody.linearVelocity = velocity;
            flightBody.angularVelocity = transform.right * 5f;
            flightStart = Time.time;
            slowSince = -1f;
        }

        private void Release()
        {
            Holder = null;
            IsSpraying = false;
            EmptyAttempt = false;
        }

        private void FixedUpdate()
        {
            if (flightBody == null) return;
            bool fell = transform.position.y < homePosition.y - 30f;
            bool slow = flightBody.linearVelocity.magnitude < 0.2f && Time.time - flightStart > 0.4f;
            if (!slow) slowSince = -1f;
            else if (slowSince < 0f) slowSince = Time.time;
            bool rested = slowSince >= 0f && Time.time - slowSince > 0.4f;
            if (!fell && !rested && Time.time - flightStart < 8f) return;
            Destroy(flightBody);
            flightBody = null;
            if (fell) transform.SetPositionAndRotation(homePosition, homeRotation);
        }

        // ---- ICarriedProp: CarryHandIK sağ avuca asar ----
        public CarryClass CarryClass => CarryClass.Light;
        public Vector3 HeldSize => BoundsSize;

        // IK kutunun tepesini avuca verir; tüp tepesinden değil kulpundan (Grip_R) tutulur
        public void PlaceHeld(Vector3 center, Quaternion rotation)
        {
            Vector3 palm = center + rotation * Vector3.up * (BoundsSize.y * 0.5f - PalmInset);
            transform.SetPositionAndRotation(palm - rotation * GripLocal, rotation);
        }

        private void LateUpdate()
        {
            if (Time.time - lastUse > StopAfterSeconds) IsSpraying = EmptyAttempt = false;
            if (Holder != null && !CarryHandIK.Drives(Holder, this)) FollowHolder();
        }

        // IK süremezken (animator yok) yedek konum: sağ kalça yanı
        private void FollowHolder()
        {
            Transform h = Holder.transform;
            transform.SetPositionAndRotation(h.position + h.right * 0.32f + h.forward * 0.1f + Vector3.up * 0.12f, h.rotation);
        }
    }
}
