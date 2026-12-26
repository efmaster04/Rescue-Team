using UnityEngine;
using UnityEngine.UI;

// Sakinin üstünde duran, kameraya dönen can çubuğu (HealthBarIndicator'ın sakin karşılığı). Yalnız okur.
// Sonucu belli olan sakinde görünmez.
public sealed class ResidentHealthBar : MonoBehaviour
{
    private const float LyingHeight = 0.75f, CarriedHeight = 1.3f; // kalçadan yukarı (m)

    public YanginResident Resident { get; private set; }
    public Image Fill { get; private set; }
    public bool Visible { get { return canvas.activeSelf; } }
    private GameObject canvas;

    public static ResidentHealthBar Create(YanginResident resident, Transform parent)
    {
        var bar = new GameObject("ResidentBar_" + resident.name).AddComponent<ResidentHealthBar>();
        bar.transform.SetParent(parent, false);
        bar.Resident = resident;
        bar.Build();
        return bar;
    }

    private void Build()
    {
        canvas = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
        canvas.transform.SetParent(transform, false);
        canvas.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        var rect = canvas.GetComponent<RectTransform>();
        rect.sizeDelta = new Vector2(150f, 18f);
        rect.localScale = Vector3.one * 0.004f; // 0,6 m
        MakeImage("Back", rect, 0f).color = new Color(0f, 0f, 0f, 0.7f);
        Fill = MakeImage("Fill", rect, 2f);
    }

    private static Image MakeImage(string name, Transform parent, float inset)
    {
        var image = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        image.transform.SetParent(parent, false);
        image.rectTransform.anchorMin = Vector2.zero;
        image.rectTransform.anchorMax = Vector2.one;
        image.rectTransform.offsetMin = Vector2.one * inset;
        image.rectTransform.offsetMax = Vector2.one * -inset;
        return image;
    }

    private void LateUpdate()
    {
        bool show = Resident != null && Resident.Vitals != null && Resident.Patient.State != PatientState.Rescued && !Resident.Vitals.IsDead;
        if (canvas.activeSelf != show) canvas.SetActive(show);
        if (!show) return;
        transform.position = Resident.Patient.Position + Vector3.up * (Resident.OnGround ? LyingHeight : CarriedHeight);
        var view = Camera.main;
        if (view != null) transform.rotation = view.transform.rotation;
        float f = Resident.Vitals.Fraction;
        MissionHud.SetFill(Fill, f);
        Fill.color = Color.Lerp(new Color(0.95f, 0.3f, 0.25f), new Color(0.3f, 0.9f, 0.4f), f);
    }
}
