using System;
using UnityEngine;

// Balkon ve arkasındaki salon: balkonun hacmi ve salonun taban noktası (dünya)
[Serializable]
public struct BalconyAir
{
    public Bounds area;
    public Vector3 roomFloor;
}

// Yangın görevi: baygın sakinler sırtta teslim alanına taşınır. Hepsi teslim edilince ya da kaybedilince görev biter.
// Kural RescueLedger ve ResidentVitals'tadır (saf C#); bu bileşen sahneyi okur, defteri sabit adımla yürütür.
// Arayüzü bilmez (YanginMissionHud okur), oyuncuyu tekil varsaymaz.
[DefaultExecutionOrder(50)] // oyuncular bu karede hareket ettikten sonra
public sealed class YanginMission : MonoBehaviour, IRestartableMission
{
    public const float StepSeconds = 0.1f;
    private const float MaxCatchUpSeconds = 1f;

    public ResidentRules rules = new ResidentRules();
    public YanginResident[] residents = new YanginResident[0];
    [Tooltip("Binadaki balkonlar; kurucu doldurur.")]
    public BalconyAir[] balconies = new BalconyAir[0];
    [Tooltip("Teslim alanı: içinde yere bırakılan sakin kurtarılmış sayılır (yerel kutu, taban ortası bu nesne).")]
    public Transform deliveryArea;
    public Vector3 deliverySize = new Vector3(6f, 2.5f, 4.3f);
    [Tooltip("Alanın kenarındaki pay (m): oyuncu çerçevenin içinde durup bırakınca sakin ~1 m arkasına yatar, o da sayılır.")]
    public float deliveryMargin = 1.1f;
    [Tooltip("Alandaki minderler; ileri yönü baş yönüdür. Teslim sırasıyla dolar.")]
    public Transform[] deliverySlots = new Transform[0];

    public RescueLedger Ledger { get; private set; }
    public event Action<YanginResident, ResidentStatus> StatusChanged;
    public event Action<YanginMission> Finished;

    public bool IsFinished { get { return Ledger != null && Ledger.IsFinished; } }
    public bool Succeeded { get { return Ledger != null && Ledger.Succeeded; } }
    public float Elapsed { get { return Ledger != null ? Ledger.Elapsed : 0f; } }

    private float accumulator;

    private void Awake() { Ledger = new RescueLedger(residents.Length, rules.successFraction); }

    private void OnEnable() { FieldMission.Register(this); }
    private void OnDisable() { FieldMission.Unregister(this); }
    private void Start() { foreach (var r in residents) r.Begin(rules, balconies); }

    private void Update()
    {
        if (IsFinished) return;
        accumulator = Mathf.Min(accumulator + Time.deltaTime, MaxCatchUpSeconds);
        while (accumulator >= StepSeconds && !IsFinished)
        {
            accumulator -= StepSeconds;
            Step(StepSeconds);
        }
    }

    private void Step(float dt)
    {
        Ledger.Step(dt);
        for (int i = 0; i < residents.Length; i++)
        {
            var r = residents[i];
            if (Ledger.Status(i) == ResidentStatus.Rescued || Ledger.Status(i) == ResidentStatus.Lost) continue;
            r.StepVitals(dt);
            if (r.Vitals.IsDead) SetStatus(i, ResidentStatus.Lost);
            else if (r.OnGround && InDeliveryArea(r.Patient.Position)) SetStatus(i, ResidentStatus.Rescued);
            else SetStatus(i, r.Carrier != null ? ResidentStatus.Carried : ResidentStatus.Inside);
        }
        if (IsFinished) Finished?.Invoke(this);
    }

    // Sakinin durumunu değiştiren tek yer
    private void SetStatus(int i, ResidentStatus status)
    {
        if (!Ledger.SetStatus(i, status)) return;
        var r = residents[i];
        if (status == ResidentStatus.Rescued)
        {
            r.Retire();
            int slot = Ledger.Rescued - 1;
            if (slot < deliverySlots.Length) r.LayOnSlot(deliverySlots[slot]);
        }
        else if (status == ResidentStatus.Lost) r.Retire();
        StatusChanged?.Invoke(r, status);
    }

    public bool InDeliveryArea(Vector3 point)
    {
        if (deliveryArea == null) return false;
        Vector3 p = deliveryArea.InverseTransformPoint(point);
        return Mathf.Abs(p.x) <= deliverySize.x * 0.5f + deliveryMargin && Mathf.Abs(p.z) <= deliverySize.z * 0.5f + deliveryMargin && p.y >= -0.3f && p.y <= deliverySize.y;
    }

    // R (PlayerInputReader): yalnız görev bitince
    public void RequestRestart() { if (IsFinished) MissionDirector.RestartScene(); }

    private void OnDrawGizmosSelected()
    {
        if (deliveryArea == null) return;
        Gizmos.matrix = deliveryArea.localToWorldMatrix;
        Gizmos.color = new Color(0.2f, 0.9f, 0.4f, 0.8f);
        Gizmos.DrawWireCube(Vector3.up * deliverySize.y * 0.5f, deliverySize);
    }
}
