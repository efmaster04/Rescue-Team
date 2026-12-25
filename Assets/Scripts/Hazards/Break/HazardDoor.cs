using UnityEngine;

namespace RescueHazards
{
    // Açılıp kapanan kapı. Durum tek bilgidir (IsOpen) ve yalnız SetOpen ile değişir: ileride ağda host SetOpen'ı çağırır,
    // istemcilere kimlik (DoorId) ve durum gider. Yaprağın dönüşü durumu izler, karar vermez.
    // Bu nesne menteşedir ve kapalı konumda durur; dönen parça leaf'tir (collider'ı da onunla döner).
    [DefaultExecutionOrder(-10)] // yangın adımından önce: kapı durumu simülasyona ilk adımda ulaşmış olur
    public sealed class HazardDoor : MonoBehaviour, IWorldInteractable
    {
        [Tooltip("markers.json'daki kapı adı, ör. Door_F2_B_Salon")]
        [SerializeField] private string doorId = "";
        [SerializeField] private Transform leaf;
        [Tooltip("Açıkken yaprağın yerel Y açısı (derece); kapalıyken 0.")]
        [SerializeField] private float openAngle = 95f;
        [SerializeField, Min(0.01f)] private float swingSeconds = 0.4f;
        [Tooltip("Sahne başlarken açık mı")]
        [SerializeField] private bool isOpen;
        [SerializeField] private FireSimRunner fire;

        private float swing;        // görünen açıklık: 0 kapalı … 1 açık
        private FireSim syncedSim;  // durumun yazıldığı son simülasyon

        public string DoorId => doorId;
        public bool IsOpen => isOpen;
        public Transform Leaf => leaf;
        public bool IsMoving => swing != Target;

        public string Hint => isOpen ? "Kapıyı kapat" : "Kapıyı aç";
        public float HoldSeconds => 0f;
        private float Target => isOpen ? 1f : 0f;

        // Sahne kurucusu çağırır
        public void Configure(string id, Transform leafTransform, float openLocalAngle, bool startOpen, FireSimRunner runner)
        {
            doorId = id;
            leaf = leafTransform;
            openAngle = openLocalAngle;
            isOpen = startOpen;
            fire = runner;
            Snap();
        }

        public bool CanUse(ThirdPersonPlayer player) => player != null && !player.IsDown;

        public void Use(ThirdPersonPlayer player)
        {
            if (CanUse(player)) SetOpen(!isOpen);
        }

        // Kapı durumunu değiştiren tek yer
        public void SetOpen(bool open)
        {
            if (isOpen == open) return;
            isOpen = open;
            syncedSim = null;
            SyncFire();
        }

        // Yaprağı beklemeden durumun konumuna getirir
        public void Snap()
        {
            swing = Target;
            ApplySwing();
        }

        private void Awake() => Snap();

        private void Update()
        {
            SyncFire();
            if (!IsMoving) return;
            swing = Mathf.MoveTowards(swing, Target, Time.deltaTime / swingSeconds);
            ApplySwing();
        }

        // Simülasyon kapıdan sonra kurulabilir ya da yeniden kurulabilir; her yeni simülasyona durum bir kez yazılır.
        // Yangın grafında olmayan kapıda (giriş, balkon, yangın çıkışı) SetDoorOpen etkisizdir.
        private void SyncFire()
        {
            if (fire == null || fire.Sim == null || fire.Sim == syncedSim) return;
            syncedSim = fire.Sim;
            fire.SetDoorOpen(doorId, isOpen);
        }

        private void ApplySwing()
        {
            if (leaf != null) leaf.localRotation = Quaternion.Euler(0f, openAngle * Mathf.SmoothStep(0f, 1f, swing), 0f);
        }
    }
}
