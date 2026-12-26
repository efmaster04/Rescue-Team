using System;
using UnityEngine;

public enum ResidentStatus { Inside, Carried, Rescued, Lost }
// Sakinin dumanı nasıl aldığı: odada yerde, balkonda yerde ya da sırtta
public enum ResidentExposure { Lying, LyingOpenAir, Carried }

[Serializable]
public class ResidentRules
{
    [Min(1f)] public float maxHealth = 100f;
    [Tooltip("Yerde yatan sakin dumandan, oyuncunun aldığı hasarın bu oranını alır (yavaş ama sürekli).")]
    [Range(0f, 1f)] public float lyingSmokeFactor = 0.15f;
    [Tooltip("Balkonda (açık hava) yatan sakin, arkasındaki salonun dumanından odadaki sakinin bu oranı kadar etkilenir.")]
    [Range(0f, 1f)] public float openAirSmokeFactor = 0.5f;
    [Tooltip("Alev hasarının oranı (yerde ve sırtta).")]
    [Range(0f, 1f)] public float fireFactor = 1f;
    [Tooltip("Yatan sakin için dumanın arandığı yükseklik (m, yerden). Baygın kişi eğilip kaçamaz: tabaka buraya inince, oyuncu ayakta henüz etkilenmezken bile zarar görür. Kapalı kapıdan sızan ince duman da böylece sayılır.")]
    public float lyingSmokeHeight = 2.1f;
    [Tooltip("Yatan sakin için alevin arandığı yükseklik (m, yerden).")]
    public float lyingFireHeight = 0.3f;
    [Tooltip("Başarı için kurtarılması gereken en az oran.")]
    [Range(0f, 1f)] public float successFraction = 0.5f;
}

// Bir sakinin canı. Saf hesap: hasar hızlarını dışarıdan alır, yalnız Step ile değişir.
public sealed class ResidentVitals
{
    private readonly ResidentRules rules;

    public float Current { get; private set; }
    public float Fraction { get { return Mathf.Clamp01(Current / rules.maxHealth); } }
    public bool IsDead { get { return Current <= 0f; } }

    public ResidentVitals(ResidentRules rules)
    {
        this.rules = rules;
        Current = rules.maxHealth;
    }

    // smokeRate, fireRate: o noktadaki hasar hızı (can/sn). Taşınan sakin dumanı oyuncu gibi tam alır.
    public void Step(float smokeRate, float fireRate, ResidentExposure exposure, float dt)
    {
        float rate = smokeRate * SmokeShare(exposure) + fireRate * rules.fireFactor;
        if (rate > 0f) Current = Mathf.Max(0f, Current - rate * dt);
    }

    private float SmokeShare(ResidentExposure exposure)
    {
        if (exposure == ResidentExposure.Carried) return 1f;
        return exposure == ResidentExposure.LyingOpenAir ? rules.lyingSmokeFactor * rules.openAirSmokeFactor : rules.lyingSmokeFactor;
    }
}

// Görevin defteri: hangi sakin ne durumda, süre ve sonuç. Saf C#; durum yalnız SetStatus ve Step ile değişir.
// Ağda bunu host tutar, istemcilere durum dizisi ve süre gider.
public sealed class RescueLedger
{
    private readonly ResidentStatus[] statuses;

    public int Total { get { return statuses.Length; } }
    public int Needed { get; }
    public float Elapsed { get; private set; }
    public int Rescued { get { return Count(ResidentStatus.Rescued); } }
    public int Lost { get { return Count(ResidentStatus.Lost); } }
    // Teslim edilmeyi bekleyenler (sırttaki dahil)
    public int Waiting { get { return Total - Rescued - Lost; } }
    public bool IsFinished { get { return Waiting == 0; } }
    public bool Succeeded { get { return IsFinished && Rescued >= Needed; } }

    public RescueLedger(int residents, float successFraction)
    {
        statuses = new ResidentStatus[residents];
        Needed = Mathf.CeilToInt(residents * successFraction - 1e-4f);
    }

    public ResidentStatus Status(int i) { return statuses[i]; }

    // Kurtarılan ve kaybedilen sakinin durumu bir daha değişmez.
    public bool SetStatus(int i, ResidentStatus status)
    {
        if (statuses[i] == status || statuses[i] == ResidentStatus.Rescued || statuses[i] == ResidentStatus.Lost) return false;
        statuses[i] = status;
        return true;
    }

    public void Step(float dt) { if (!IsFinished) Elapsed += dt; }

    private int Count(ResidentStatus status)
    {
        int n = 0;
        foreach (var s in statuses) if (s == status) n++;
        return n;
    }
}
