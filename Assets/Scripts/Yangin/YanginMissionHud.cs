using System.Collections.Generic;
using UnityEngine;

// Yangın görevinin ekranı: başlangıç hedefi, sağ üst satırlar, sakin can çubukları ve sonuç. Yalnız okur.
// Her yerel ekran için bir tane kurulur; ekran PlayerHud'dır.
public sealed class YanginMissionHud : MonoBehaviour
{
    public YanginMission mission;
    public PlayerHud hud;
    [Tooltip("Başlangıçtaki hedef yazısının süresi (sn).")]
    public float goalSeconds = 8f;

    public const string GoalText = "Baygın sakinleri sırtında dışarı taşı, yeşil haçlı alana bırak";
    public const string LostText = "Bir sakin kurtarılamadı";
    public const string RescuedText = "Sakin kurtarıldı";
    public const string SuccessTitle = "Görev başarılı", FailTitle = "Görev başarısız";
    private static readonly Color LostColor = new Color(1f, 0.55f, 0.45f);

    private readonly List<ResidentHealthBar> bars = new List<ResidentHealthBar>();
    public IReadOnlyList<ResidentHealthBar> Bars { get { return bars; } }

    private void OnEnable()
    {
        mission.StatusChanged += OnStatusChanged;
        mission.Finished += OnFinished;
    }

    private void OnDisable()
    {
        mission.StatusChanged -= OnStatusChanged;
        mission.Finished -= OnFinished;
    }

    private void Start()
    {
        hud.ShowNotice(GoalText, goalSeconds, Color.white);
        foreach (var r in mission.residents) bars.Add(ResidentHealthBar.Create(r, transform));
    }

    private void LateUpdate()
    {
        var ledger = mission.Ledger;
        hud.SetLine("rescued", "Kurtarılan " + ledger.Rescued + "/" + ledger.Total);
        hud.SetLine("inside", "İçeride " + ledger.Waiting);
        hud.SetLine("time", "Süre " + Clock(ledger.Elapsed));
        if (ledger.Lost > 0) hud.SetLine("lost", "Kaybedilen " + ledger.Lost, LostColor);

        // Birinci şahısta sırttaki sakinin çubuğu görünmez, canı satırda da yazar
        var rider = hud.player != null ? hud.player.Piggyback : null;
        YanginResident carried = null;
        foreach (var r in mission.residents) if (rider != null && r.Patient == rider) carried = r;
        if (carried == null) hud.RemoveLine("carried");
        else hud.SetLine("carried", "Sırtındaki can " + Mathf.CeilToInt(carried.Vitals.Current), Color.Lerp(LostColor, Color.white, carried.Vitals.Fraction * 2f));
    }

    private void OnStatusChanged(YanginResident resident, ResidentStatus status)
    {
        if (status == ResidentStatus.Lost) hud.ShowNotice(LostText, 3f);
        else if (status == ResidentStatus.Rescued) hud.ShowNotice(RescuedText, 2f, new Color(0.6f, 1f, 0.6f));
    }

    private void OnFinished(YanginMission m)
    {
        hud.ShowNotice("", 0f);
        hud.ShowResult(m.Succeeded ? SuccessTitle : FailTitle,
            "Kurtarılan " + m.Ledger.Rescued + "/" + m.Ledger.Total + "\nSüre " + Clock(m.Elapsed) + "\n" + MissionHud.RestartText, m.Succeeded);
    }

    public static string Clock(float seconds)
    {
        int s = Mathf.FloorToInt(seconds);
        return s / 60 + ":" + (s % 60).ToString("00");
    }
}
