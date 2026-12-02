using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Center-screen flash. Low fuel warns first. Empty switches the words before the impact hold.
/// </summary>
public class FuelWarningBanner : MonoBehaviour
{
    public static FuelWarningBanner Instance { get; private set; }

    [SerializeField, Range(0.05f, 0.8f)] private float lowFuelPercent = 0.25f;
    [SerializeField] private float blinksPerSecond = 3.2f;
    [SerializeField] private string lowFuelMessage = "RUNNING LOW ON FUEL";
    [SerializeField] private string emptyFuelMessage = "OUT OF FUEL";
    [SerializeField] private float emptyFuelFontSize = 132f;

    private TextMeshProUGUI _label;
    private Canvas _canvas;
    private CarController _trackedCar;
    private bool _forcedEmpty;
    private bool _fontApplied;
    private bool _emptyFlash;
    private bool _emptyFlashSawHold;
    private float _emptyFlashStart;

    public void SetTrackedCar(CarController car)
    {
        _trackedCar = car;
    }

    public static FuelWarningBanner Ensure()
    {
        if (Instance != null)
            return Instance;

        var existing = FindObjectOfType<FuelWarningBanner>(true);
        if (existing != null)
        {
            Instance = existing;
            existing.BuildIfNeeded();
            return existing;
        }

        var go = new GameObject("FuelWarningBanner");
        var banner = go.AddComponent<FuelWarningBanner>();
        banner.BuildIfNeeded();
        return banner;
    }

    /// <summary>Show the empty message on this frame, before the impact hold starts.</summary>
    public static void ShowOutOfFuelNow()
    {
        var banner = Ensure();
        banner._forcedEmpty = true;
        banner._emptyFlash = true;
        banner._emptyFlashSawHold = false;
        banner._emptyFlashStart = Time.unscaledTime;
        banner.Apply(banner.emptyFuelMessage, new Color(1f, 0.28f, 0.18f, 1f), visible: true);
        banner.PunchEmptyScale();
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        BuildIfNeeded();
    }

    private void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
    }

    private void Update()
    {
        var gm = GameManager_Racing.Instance;
        var car = _trackedCar != null ? _trackedCar : (gm != null ? gm.ActiveCar : null);
        bool live = car != null && (gm == null || gm.IsGameplayLive);

        PlaceBehindIris();

        if (!live)
        {
            _forcedEmpty = false;
            _emptyFlash = false;
            Apply(string.Empty, Color.clear, visible: false);
            return;
        }

        bool empty = _forcedEmpty || car.IsOutOfFuel || car.FuelPercent <= 0.0001f;
        if (!empty && car.FuelPercent > 0.0001f)
        {
            _forcedEmpty = false;
            _emptyFlash = false;
        }

        if (empty)
        {
            _forcedEmpty = true;
            TickEmptyFlash();
            if (_emptyFlash)
            {
                Apply(emptyFuelMessage, new Color(1f, 0.28f, 0.18f, 1f), visible: true);
                PunchEmptyScale();
                return;
            }

            Apply(string.Empty, Color.clear, visible: false);
            return;
        }

        if (car.FuelPercent <= lowFuelPercent)
        {
            Apply(lowFuelMessage, new Color(1f, 0.78f, 0.2f, FlashAlpha()), visible: true);
            return;
        }

        Apply(string.Empty, Color.clear, visible: false);
    }

    /// <summary>
    /// The empty line stays up through the impact hold, then goes away.
    /// </summary>
    private void TickEmptyFlash()
    {
        if (!_emptyFlash)
            return;

        if (CameraFollow.ImpactStaticLocked)
            _emptyFlashSawHold = true;

        bool holdOver = _emptyFlashSawHold && !CameraFollow.ImpactStaticLocked;
        bool neverStarted = !_emptyFlashSawHold && Time.unscaledTime - _emptyFlashStart > 0.45f;
        if (holdOver || neverStarted)
            _emptyFlash = false;
    }

    private void PunchEmptyScale()
    {
        if (_label == null)
            return;

        float age = Time.unscaledTime - _emptyFlashStart;
        float pop;
        if (age < 0.08f)
            pop = Mathf.Lerp(1.08f, 1.38f, age / 0.08f);
        else
            pop = Mathf.Lerp(1.38f, 1.18f, Mathf.Clamp01((age - 0.08f) / 0.16f));
        _label.rectTransform.localScale = Vector3.one * pop;
    }

    private float FlashAlpha()
    {
        float rate = Mathf.Max(0.5f, blinksPerSecond);
        float phase = Mathf.Repeat(Time.unscaledTime * rate, 1f);
        return phase < 0.55f ? 1f : 0.15f;
    }

    private void BuildIfNeeded()
    {
        if (_label != null)
            return;

        var canvas = gameObject.GetComponent<Canvas>();
        if (canvas == null)
        {
            canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.overrideSorting = true;

            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            gameObject.AddComponent<GraphicRaycaster>();
        }
        _canvas = canvas;
        PlaceBehindIris();

        var textGo = new GameObject("Label", typeof(RectTransform));
        textGo.transform.SetParent(transform, false);
        var rt = textGo.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(1400f, 180f);
        rt.anchoredPosition = Vector2.zero;

        _label = textGo.AddComponent<TextMeshProUGUI>();
        ApplyDialogueFont();
        _label.fontSize = 78f;
        _label.fontStyle = FontStyles.Bold;
        _label.alignment = TextAlignmentOptions.Center;
        _label.enableWordWrapping = false;
        _label.raycastTarget = false;
        _label.gameObject.SetActive(false);
    }

    private void PlaceBehindIris()
    {
        if (_canvas == null)
            _canvas = GetComponent<Canvas>();
        if (_canvas == null)
            return;

        int gameSort = 0;
        var ui = FindObjectOfType<UIManager_Racing>();
        if (ui != null && ui.GameCanvas != null)
        {
            var gameCanvas = ui.GameCanvas.GetComponent<Canvas>();
            if (gameCanvas != null)
                gameSort = gameCanvas.sortingOrder;
        }

        // The void iris draws at the game HUD sort minus 20. Stay under that
        // so the goo covers this warning when it closes.
        _canvas.overrideSorting = true;
        _canvas.sortingOrder = gameSort - 40;
    }

    private void ApplyDialogueFont()
    {
        if (_label == null || _fontApplied)
            return;

        var dialogue = FindObjectOfType<DialogueUI>(true);
        TMP_Text body = dialogue != null ? dialogue.DialogueBodyText : null;
        if (body == null || body.font == null)
            return;

        _label.font = body.font;
        if (body.fontSharedMaterial != null)
            _label.fontSharedMaterial = body.fontSharedMaterial;
        _fontApplied = true;
    }

    private void Apply(string message, Color color, bool visible)
    {
        BuildIfNeeded();
        ApplyDialogueFont();
        if (_label == null)
            return;
        _label.gameObject.SetActive(visible);
        if (!visible)
        {
            _label.rectTransform.localScale = Vector3.one;
            return;
        }
        _label.text = message;
        _label.color = color;
        bool emptyLine = message == emptyFuelMessage;
        _label.fontSize = emptyLine ? emptyFuelFontSize : 78f;
        _label.rectTransform.sizeDelta = emptyLine ? new Vector2(1700f, 340f) : new Vector2(1400f, 180f);
        if (!emptyLine)
            _label.rectTransform.localScale = Vector3.one;
    }
}
