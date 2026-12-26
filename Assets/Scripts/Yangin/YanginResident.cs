using RescueHazards;
using UnityEngine;

// Yangındaki baygın sakin. Yatma, sırta binme ve düşme Patient'tadır; burada yalnız can ve duruş vardır.
// Karar vermez: YanginMission sabit adımla sürer.
[RequireComponent(typeof(Patient))]
public sealed class YanginResident : MonoBehaviour
{
    [Tooltip("Baygın nefes: yerdeki inleme klibi bu hızda oynar.")]
    [Range(0f, 1f)] public float lyingAnimationSpeed = 0.3f;

    public Patient Patient { get; private set; }
    public ResidentVitals Vitals { get; private set; }
    // Sırtında taşıyan oyuncu (yoksa null). Herhangi bir oyuncu olabilir.
    public ThirdPersonPlayer Carrier { get { return Patient.State == PatientState.OnBack ? GetComponentInParent<ThirdPersonPlayer>() : null; } }
    public bool OnGround { get { return Patient.CanBePickedUp; } }

    private readonly float[] rates = new float[HazardVolumes.KindCount];
    private ResidentRules rules;

    private void Awake() { Patient = GetComponent<Patient>(); }
    private void OnEnable() { Patient.StateChanged += OnStateChanged; }
    private void OnDisable() { Patient.StateChanged -= OnStateChanged; }

    public void Begin(ResidentRules residentRules)
    {
        rules = residentRules;
        Vitals = new ResidentVitals(rules);
        Patient.piggybackAnywhere = true;
        OnStateChanged(Patient);
    }

    // Yerdeyken dumanın ve alevin arandığı noktalar
    public Vector3 LyingSmokePoint { get { return Patient.Position + Vector3.up * (rules.lyingSmokeHeight - Patient.hipsToBack); } }
    public Vector3 LyingFirePoint { get { return Patient.Position + Vector3.up * (rules.lyingFireHeight - Patient.hipsToBack); } }

    // Sırttayken taşıyan oyuncuyla aynı noktadan ölçülür: oyuncuya zarar veren yer sakine de verir
    public void StepVitals(float dt)
    {
        var carrier = Carrier;
        bool carried = carrier != null;
        Vector3 smokeAt = LyingSmokePoint, fireAt = LyingFirePoint;
        if (carried && carrier.TryGetComponent(out PlayerHazardSensor sensor)) smokeAt = fireAt = sensor.HeadPoint;
        HazardVolumes.Sample(smokeAt, rates);
        float smoke = rates[(int)EnvDamage.Smoke];
        HazardVolumes.Sample(fireAt, rates);
        Vitals.Step(smoke, rates[(int)EnvDamage.Fire], carried, dt);
    }

    // Sonucu belli olan sakin bir daha sırta alınmaz. Sırttaysa yere düşer.
    public void Retire()
    {
        Patient.piggybackAnywhere = false;
        var carrier = Carrier;
        if (carrier == null) return;
        carrier.ReleasePiggyback();
        Patient.Fall(Vector3.zero);
    }

    // Teslim: alandaki kendi minderine kayar
    public void LayOnSlot(Transform slot) { Patient.LieOn(slot, PatientState.Rescued, 0.4f); }

    private void OnStateChanged(Patient p)
    {
        if (p.animator != null) p.animator.speed = p.State == PatientState.OnBack ? 1f : lyingAnimationSpeed;
    }
}
