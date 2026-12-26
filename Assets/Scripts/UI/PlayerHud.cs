using System.Collections.Generic;
using RescueHazards;
using UnityEngine;
using UnityEngine.UI;

// Bir oyuncunun ekranı (görev yöneticisi istemez): can, eldeki tüpün doluluğu, etkileşim ipucu, nişangâh, hasar kızarması,
// düşme sayacı ve kısa uyarılar. Görünüm MissionHud ile aynıdır; kargo görevinin para/ambulans/hırsız kısımları burada yoktur.
//  - Oyuncu dışarıdan verilir (player alanı ya da Bind); HUD oyuncu aramaz. Ağda yalnız yerel oyuncu için bir tane kurulur.
//  - Görev sistemi sağ üste satır yazar: SetLine("sure", "Süre: 3:20"), SetLine("sakin", "Kurtarılan: 1/4"), RemoveLine("sure").
// Arayüz yalnız okur; oyun durumunu değiştirmez.
[DefaultExecutionOrder(100)] // oyuncu ve alet bu karedeki durumunu yazdıktan sonra
public class PlayerHud : MonoBehaviour
{
    public ThirdPersonPlayer player;
    [Tooltip("Kısa uyarıların ekranda kalma süresi (sn).")]
    public float noticeSeconds = 2.5f;
    [Tooltip("Hasar kızarmasının sönme süresi (sn).")]
    public float damageFadeSeconds = 0.7f;
    [Tooltip("Bu can oranının altında kenarlar sürekli hafif kırmızı kalır.")]
    public float lowHealth = 0.35f;

    public const string EmptyToolText = "Tüp boş";
    public const string DownPrefix = "Kalkmaya ";
    public const string DownText = "Yerdesin";
    private const float EmptyNoticeSeconds = 1.2f;
    private static readonly Color HealthyColor = new Color(0.12f, 0.6f, 0.25f), HurtColor = new Color(0.95f, 0.3f, 0.25f), WarningColor = new Color(1f, 0.55f, 0.45f);
    private static readonly Color ToolColor = new Color(0.25f, 0.6f, 0.9f);

    public Canvas ScreenCanvas { get; private set; }
    public Text HealthLabel { get; private set; }
    public Image HealthFill { get; private set; }
    public GameObject ToolPanel { get; private set; }
    public Text ToolLabel { get; private set; }
    public Image ToolFill { get; private set; }
    public Text HintText { get; private set; }
    public Text NoticeText { get; private set; }
    public Text DownLabel { get; private set; }
    public Image DamageEdge { get; private set; }
    public CenterReticle Reticle { get; private set; }
    public GameObject ResultPanel { get; private set; }
    public Text ResultTitle { get; private set; }
    public Text ResultDetail { get; private set; }
    // Kızarmanın şu anki gücü (0..1)
    public float DamageAmount { get; private set; }

    private readonly List<string> lineKeys = new List<string>();
    private readonly Dictionary<string, Text> lines = new Dictionary<string, Text>();
    private readonly List<HealthBarIndicator> otherBars = new List<HealthBarIndicator>();
    private PlayerHealth health;
    private PlayerInteraction interaction;
    private PlayerCombat combat;
    private ThirdPersonPlayer bound;
    private Font font;
    private Texture2D edgeTexture;
    private Sprite edgeSprite;
    private string notice = "";
    private float noticeUntil = -1f, damagePulse;

    private void Awake()
    {
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        BuildCanvas();
    }

    private void OnEnable()
    {
        GameNotice.Raised += OnNotice;
        Bind(player);
    }

    private void OnDisable()
    {
        GameNotice.Raised -= OnNotice;
        Unbind();
    }

    private void OnDestroy()
    {
        if (edgeSprite != null) Destroy(edgeSprite);
        if (edgeTexture != null) Destroy(edgeTexture);
    }

    // Ekranın sahibi olan oyuncu (yerel oyuncu sonradan doğarsa buradan bağlanır)
    public void Bind(ThirdPersonPlayer owner)
    {
        Unbind();
        player = owner;
        if (owner == null) return;
        bound = owner;
        health = owner.GetComponent<PlayerHealth>();
        interaction = owner.GetComponent<PlayerInteraction>();
        combat = owner.GetComponent<PlayerCombat>();
        damagePulse = 0f;
        if (health == null) return;
        health.Damaged += OnDamaged;
        health.EnvironmentDamaged += OnEnvironmentDamaged;
    }

    private void Unbind()
    {
        if (health != null)
        {
            health.Damaged -= OnDamaged;
            health.EnvironmentDamaged -= OnEnvironmentDamaged;
        }
        bound = null;
        health = null;
        interaction = null;
        combat = null;
    }

    // Görev satırı: aynı anahtar metni günceller, yeni anahtar sağ üstte alta eklenir
    public void SetLine(string key, string text) { SetLine(key, text, Color.white); }
    public void SetLine(string key, string text, Color color)
    {
        if (!lines.TryGetValue(key, out var line))
        {
            line = MakeText("Line_" + key, ScreenCanvas.transform, new Vector2(1f, 1f), Vector2.zero, new Vector2(700f, 48f), 36, TextAnchor.UpperRight);
            lines.Add(key, line);
            lineKeys.Add(key);
            PlaceLines();
        }
        line.text = text;
        line.color = color;
    }

    public void RemoveLine(string key)
    {
        if (!lines.TryGetValue(key, out var line)) return;
        Destroy(line.gameObject);
        lines.Remove(key);
        lineKeys.Remove(key);
        PlaceLines();
    }

    // Görev sonucu: ekran kararır, ortada başlık ve ayrıntı kalır. Görev bitince bir kez çağrılır.
    public void ShowResult(string title, string detail, bool success)
    {
        ResultTitle.text = title;
        ResultTitle.color = success ? new Color(0.6f, 1f, 0.6f) : new Color(1f, 0.6f, 0.55f);
        ResultDetail.text = detail;
        ResultPanel.SetActive(true);
    }

    public void HideResult() { ResultPanel.SetActive(false); }

    private void PlaceLines()
    {
        for (int i = 0; i < lineKeys.Count; i++) lines[lineKeys[i]].rectTransform.anchoredPosition = new Vector2(-40f, -30f - 50f * i);
    }

    private void OnNotice(string message) { ShowNotice(message, noticeSeconds); }
    public void ShowNotice(string message, float seconds) { ShowNotice(message, seconds, WarningColor); }
    public void ShowNotice(string message, float seconds, Color color)
    {
        NoticeText.color = color;
        notice = message;
        noticeUntil = Time.time + seconds;
    }

    private void OnDamaged(PlayerHealth h, float amount) { damagePulse = 1f; }
    // Sürekli hasar saniyede ~10 kez gelir: tek kesinti hafif, süren hasar kenarı doldurur
    private void OnEnvironmentDamaged(PlayerHealth h, EnvDamage kind, float amount) { damagePulse = Mathf.Min(1f, Mathf.Max(damagePulse, 0.5f) + 0.2f); }

    private void LateUpdate()
    {
        if (player != bound) Bind(player);
        bool have = bound != null;
        bool down = have && bound.IsDown;

        float fraction = health != null ? health.Fraction : 1f;
        MissionHud.SetFill(HealthFill, fraction);
        HealthFill.color = Color.Lerp(HurtColor, HealthyColor, fraction);
        HealthLabel.text = "Can " + (health != null ? Mathf.CeilToInt(health.Current).ToString() : "-");

        var tool = have ? bound.HeldTool : null;
        var tank = tool as Extinguisher;
        if (ToolPanel.activeSelf != (tank != null)) ToolPanel.SetActive(tank != null);
        if (tank != null)
        {
            MissionHud.SetFill(ToolFill, tank.Fill01);
            ToolLabel.text = tank.IsEmpty ? EmptyToolText : "Tüp %" + Mathf.CeilToInt(tank.Fill01 * 100f);
            ToolLabel.color = tank.IsEmpty ? WarningColor : Color.white;
            // Tetik basılı ama tüp boş: alet sessiz kalır, nedenini ekran söyler
            if (tank.IsEmpty && combat != null && combat.UsingTool) ShowNotice(EmptyToolText, EmptyNoticeSeconds);
        }

        // Elde alet varken büyük artı (nereye püskürteceği), yoksa her sahnedeki orta nokta
        Reticle.Refresh(tool != null || combat != null && combat.Aiming, !have || down);
        bool result = ResultPanel.activeSelf; // sonuç ekranında ipucu ve sayaç yazıyı bölmesin
        HintText.text = interaction != null && !down && !result ? interaction.CurrentHint : "";
        HintText.color = interaction != null && interaction.HintIsWarning ? MissionHud.WarningHintColor : Color.white;
        NoticeText.text = Time.time < noticeUntil ? notice : "";

        float remaining = health != null ? health.RespawnRemaining : -1f;
        DownLabel.text = !down || result ? "" : remaining >= 0f ? DownPrefix + Mathf.CeilToInt(remaining) + " sn" : DownText;

        damagePulse = Mathf.MoveTowards(damagePulse, 0f, Time.deltaTime / Mathf.Max(0.05f, damageFadeSeconds));
        float steady = health == null ? 0f : down ? 0.6f : 0.5f * Mathf.InverseLerp(lowHealth, 0f, fraction);
        DamageAmount = Mathf.Max(damagePulse, steady);
        DamageEdge.color = new Color(0.85f, 0.04f, 0.02f, 0.9f * DamageAmount);
        DamageEdge.enabled = DamageAmount > 0.001f;

        UpdateOtherBars();
    }

    // Öbür oyuncuların canı başlarının üstünde
    private void UpdateOtherBars()
    {
        for (int i = otherBars.Count - 1; i >= 0; i--)
        {
            if (otherBars[i] != null && otherBars[i].health != null && otherBars[i].health != health) continue;
            if (otherBars[i] != null) Destroy(otherBars[i].gameObject);
            otherBars.RemoveAt(i);
        }
        foreach (var other in PlayerHealth.All)
        {
            if (other == null || other == health) continue;
            bool have = false;
            foreach (var bar in otherBars) have |= bar.health == other;
            if (!have) otherBars.Add(HealthBarIndicator.Create(other, transform));
        }
    }

    // ---- Kurulum ----

    private void BuildCanvas()
    {
        var go = new GameObject("PlayerHud_Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        go.transform.SetParent(transform, false);
        ScreenCanvas = go.GetComponent<Canvas>();
        ScreenCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        ScreenCanvas.sortingOrder = 10;
        var scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        Transform root = go.transform;

        DamageEdge = MakeImage("DamageEdge", root, Color.clear);
        Stretch(DamageEdge.rectTransform, 0f);
        BuildEdgeSprite();
        DamageEdge.sprite = edgeSprite;

        HealthFill = MakeBar("HealthBar", root, new Vector2(40f, -30f), HealthyColor, out var healthLabel);
        HealthLabel = healthLabel;

        var panel = new GameObject("Tool", typeof(RectTransform));
        panel.transform.SetParent(root, false);
        Stretch(panel.GetComponent<RectTransform>(), 0f);
        ToolPanel = panel;
        ToolFill = MakeBar("ToolBar", panel.transform, new Vector2(40f, -80f), ToolColor, out var toolLabel);
        ToolLabel = toolLabel;
        panel.SetActive(false);

        HintText = MakeText("Hint", root, new Vector2(0.5f, 0f), new Vector2(0f, 120f), new Vector2(1200f, 60f), 34, TextAnchor.MiddleCenter);
        NoticeText = MakeText("Notice", root, new Vector2(0.5f, 0f), new Vector2(0f, 190f), new Vector2(1200f, 60f), 38, TextAnchor.MiddleCenter);
        NoticeText.color = WarningColor;
        DownLabel = MakeText("Down", root, new Vector2(0.5f, 0.5f), new Vector2(0f, 180f), new Vector2(1200f, 70f), 48, TextAnchor.MiddleCenter);
        DownLabel.color = new Color(1f, 0.8f, 0.5f);
        Reticle = CenterReticle.Create(root);

        var resultPanel = MakeImage("Result", root, new Color(0f, 0f, 0f, 0.6f));
        Stretch(resultPanel.rectTransform, 0f);
        ResultPanel = resultPanel.gameObject;
        ResultTitle = MakeText("Title", ResultPanel.transform, new Vector2(0.5f, 0.5f), new Vector2(0f, 110f), new Vector2(1600f, 110f), 84, TextAnchor.MiddleCenter);
        ResultDetail = MakeText("Detail", ResultPanel.transform, new Vector2(0.5f, 0.5f), new Vector2(0f, -70f), new Vector2(1600f, 240f), 44, TextAnchor.MiddleCenter);
        ResultPanel.SetActive(false);
    }

    // Kenarda opak, ortada saydam: ekran ortası (nişan) hiç kapanmaz
    private void BuildEdgeSprite()
    {
        const int size = 64;
        edgeTexture = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "DamageEdge", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = Mathf.Abs((x + 0.5f) / size * 2f - 1f), v = Mathf.Abs((y + 0.5f) / size * 2f - 1f);
                float edge = Mathf.Pow(Mathf.Pow(u, 4f) + Mathf.Pow(v, 4f), 0.25f);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(255f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.5f, 1.05f, edge))));
            }
        edgeTexture.SetPixels32(pixels);
        edgeTexture.Apply(false, true);
        edgeSprite = Sprite.Create(edgeTexture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));
        edgeSprite.hideFlags = HideFlags.DontSave;
    }

    private Text MakeText(string name, Transform parent, Vector2 anchor, Vector2 position, Vector2 size, int fontSize, TextAnchor align)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Text), typeof(Outline));
        go.transform.SetParent(parent, false);
        Place(go.GetComponent<RectTransform>(), anchor, position, size);
        var text = go.GetComponent<Text>();
        text.font = font;
        text.fontSize = fontSize;
        text.alignment = align;
        text.color = Color.white;
        text.raycastTarget = false;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.text = "";
        var outline = go.GetComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.85f);
        outline.effectDistance = new Vector2(2f, -2f);
        return text;
    }

    // Sol üstte koyu zemin üstünde soldan dolan çubuk; yazısı içindedir (açık duvarın önünde de okunur). Dönen Image dolgudur
    // (MissionHud.SetFill ile ayarlanır).
    private Image MakeBar(string name, Transform parent, Vector2 position, Color color, out Text label)
    {
        var back = MakeImage(name, parent, new Color(0f, 0f, 0f, 0.6f));
        Place(back.rectTransform, new Vector2(0f, 1f), position, new Vector2(340f, 42f));
        var fill = MakeImage("Fill", back.transform, color);
        Stretch(fill.rectTransform, 2f);
        label = MakeText("Label", back.transform, new Vector2(0f, 0.5f), new Vector2(14f, 0f), new Vector2(312f, 42f), 28, TextAnchor.MiddleLeft);
        return fill;
    }

    private static Image MakeImage(string name, Transform parent, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var image = go.GetComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private static void Place(RectTransform rect, Vector2 anchor, Vector2 position, Vector2 size)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
    }

    private static void Stretch(RectTransform rect, float inset)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.one * inset;
        rect.offsetMax = Vector2.one * -inset;
    }
}
