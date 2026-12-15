using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public class UIManager_Racing : MonoBehaviour
{
    public enum UISection
    {
        SkillTree = 0,
        Loading = 1,
        InGameDefault = 2,
        CrashMash = 3,
        RunEnd = 4
    }

    [Header("Canvases")]
    [Tooltip("Dialogue canvas (shown during init_dialogue and other sequences).")]
    [SerializeField] private GameObject dialogueCanvas;
    [Tooltip("Game canvas (in-game HUD + skill tree). Disabled during init_dialogue, enabled when dialogue ends.")]
    [SerializeField] private GameObject gameCanvas;

    [Header("Fuel UI")]
    [SerializeField] private Image fuelFillImage;  // Image set to Filled (Horizontal)
    [SerializeField] private TMP_Text fuelText;    // Shows "85 / 100" or "85%"
    [SerializeField] private bool showFuelAsPercent = false;

    [Header("Car HP UI")]
    [SerializeField] private Image hpFillImage;    // Image set to Filled (Horizontal)
    [SerializeField] private TMP_Text hpText;      // Shows "75 / 100" or "75%"
    [SerializeField] private bool showHPAsPercent = false;

    [Header("Speedometer")]
    [Tooltip("Optional. World-space rigidbody speed (magnitude). Assign a TextMeshPro under the in-run HUD.")]
    [SerializeField] private TMP_Text speedometerText;
    [Tooltip("If true, display km/h (Unity m/s × 3.6). If false, display m/s with one decimal.")]
    [SerializeField] private bool speedometerUseKmh = true;

    private const KeyCode PAD_X = KeyCode.JoystickButton1; // PS5 Cross (X)

    [Header("In-Run UI")]
    [SerializeField] private TMP_Text runCoinsLiveText;      // e.g. "Coins: 0"
    [SerializeField] private TMP_Text runSprocketsLiveText;  // "Sprockets: 0"

    [Header("Coin HUD Feedback")]
    [Tooltip("Optional. Auto-created under the live coin counter if left empty.")]
    [SerializeField] private TMP_Text runCoinsGainPopupText;
    [SerializeField, Min(0.05f)] private float coinTickerMinDuration = 0.18f;
    [SerializeField, Min(0.05f)] private float coinTickerMaxDuration = 0.7f;
    [SerializeField, Min(0.01f)] private float coinTickerSecondsPerCoin = 0.05f;
    [SerializeField] private Vector2 coinGainPopupOffset = new Vector2(0f, -22f);
    [SerializeField] private Color coinGainPopupColor = new Color(1f, 0.9f, 0.35f, 1f);
    [SerializeField, Min(0f)] private float coinGainPopupHold = 0.2f;
    [SerializeField, Min(0.05f)] private float coinGainPopupFade = 0.45f;
    [SerializeField, Min(0.05f)] private float coinGainPopupPopDuration = 0.12f;
    [SerializeField, Min(1f)] private float coinCounterPopScale = 1.18f;
    [SerializeField, Min(0.02f)] private float coinCounterPopUp = 0.08f;
    [SerializeField, Min(0.02f)] private float coinCounterPopDown = 0.16f;

    [Header("Run Complete Reveal")]
    [SerializeField, Min(0f)] private float runEndLineStagger = 0.18f;
    [SerializeField, Min(1f)] private float runEndLinePopScale = 1.22f;
    [SerializeField, Min(0.02f)] private float runEndLinePopUp = 0.1f;
    [SerializeField, Min(0.02f)] private float runEndLinePopDown = 0.14f;

    [Header("Run Complete UI")]
    [SerializeField] private GameObject runCompleteRoot;
    [SerializeField] private TMP_Text runCompleteTitle;
    [SerializeField] private TMP_Text runDistanceText;
    [SerializeField] private TMP_Text runCoinsText;
    [SerializeField] private TMP_Text runRestartHintText;

    // Breakdown texts
    [SerializeField] private TMP_Text runDistanceCoinsText;
    [SerializeField] private TMP_Text runPickupCoinsText;
    [SerializeField] private TMP_Text runObstacleCoinsText;

    // Sprocket breakdown
    [SerializeField] private TMP_Text runSprocketsGainedText;    // "Sprockets Earned: +15"
    [SerializeField] private TMP_Text runTotalSprocketsText;     // "Total Sprockets: 234"

    // Total currency displays
    [SerializeField] private TMP_Text runTotalCurrencyText;      // "Total Coins: 250"
    [SerializeField] private TMP_Text totalCurrencyText;
    [SerializeField] private TMP_Text totalSprocketsText;

    [Header("Crash Recovery Mash UI")]
    [SerializeField] private GameObject crashRecoveryRoot;      // Parent object to show/hide
    [SerializeField] private Button crashRecoveryButton;        // The button player mashes
    [SerializeField] private Image crashRecoveryFill;           // Progress bar fill
    [SerializeField] private TMP_Text crashRecoveryText;        // "MASH! (x left)"

    [Header("Loading Overlay")]
    [SerializeField] private GameObject loadingOverlayRoot;
    [SerializeField] private TMP_Text loadingLabel;
    [Tooltip("Optional fill image (Image Type = Filled) for loading progress.")]
    [SerializeField] private Image loadingProgressFill;
    [Tooltip("Optional % text for loading progress.")]
    [SerializeField] private TMP_Text loadingPercentText;

    [Header("Mash Gauge (Progress Bar)")]
    [SerializeField] private Image mashGaugeFill;
    [Tooltip("STATIC max target marker (98%). This must NOT be a 'recent best' marker.")]
    [SerializeField] private Image mashGaugePeakMarker;
    [SerializeField] private TMP_Text mashGaugePercentText;
    [SerializeField] private GameObject mashGaugeMaxedIndicator;
    [SerializeField] private Gradient mashGaugeGradient;

    [Header("Gauge Threshold Markers")]
    [Tooltip("Visual marker for 'good' threshold (e.g., 70%).")]
    [SerializeField] private RectTransform gaugeGoodThresholdMarker;

    [Tooltip("Visual marker for 'max' threshold (e.g., 98%).")]
    [SerializeField] private RectTransform gaugeMaxThresholdMarker;

    [Tooltip("STATIC container for the gauge (background/mask). DO NOT assign the Filled image.")]
    [SerializeField] private RectTransform mashGaugeContainer;

    [Tooltip("Optional: Text label for good threshold.")]
    [SerializeField] private TMP_Text gaugeGoodLabel;

    [Tooltip("Optional: Text label for max threshold.")]
    [SerializeField] private TMP_Text gaugeMaxLabel;

    [Header("Crash Recovery - Smash Button")]
    [SerializeField] private Button smashButton;
    [SerializeField] private TMP_Text smashButtonLabel;

    [Header("Controller UI")]
    [SerializeField] private bool usePlayStationSymbols = true;

    /// <summary>Fallback face-button names when the connected pad layout is generic.</summary>
    public bool UsePlayStationSymbols => usePlayStationSymbols;

    [Header("Drift-held boost bar (optional)")]
    [Tooltip("Leave empty to auto-find under Game Canvas (includes inactive children). UIManager drives this so it works even if the bar object never received Awake/LateUpdate.")]
    [SerializeField] private DriftBoostHoldBarUI driftBoostHoldBar;

    [Header("Section Roots (optional but recommended)")]
    [Tooltip("Root object for the Skill Tree/Home panel group.")]
    [SerializeField] private GameObject skillTreeSectionRoot;
    [Tooltip("Root object for default in-game HUD (health/fuel/distance/coins panel).")]
    [SerializeField] private GameObject inGameDefaultSectionRoot;
    [Tooltip("If true, loading overlay is forced off in every non-loading section.")]
    [SerializeField] private bool hideLoadingOutsideLoadingSection = true;

    private CarController car;
    private UISection _currentSection = UISection.SkillTree;
    private CanvasGroup _gameplayCanvasGroup;
    /// <summary>
    /// When true, <see cref="SetSection"/> ignores any section other than <see cref="_lockedSection"/>.
    /// Used so later-run Play can't kill the skill tree mid goo-iris close.
    /// </summary>
    private bool _sectionLocked;
    private UISection _lockedSection;

    private float _displayedRunCoins;
    private int _runCoinsTarget;
    private Tween _coinTickerTween;
    private Sequence _coinGainPopupTween;
    private Tween _coinCounterPopTween;
    private int _coinGainPopupAmount;
    private Coroutine _runCompleteRevealRoutine;
    private readonly List<RectTransform> _runCompleteLineRects = new List<RectTransform>(8);
    private RacingCooldownStackUI _cooldownStack;

    /// <summary>
    /// Called by GameManager_Racing once the car is spawned.
    /// </summary>
    public void BindCar(CarController carController)
    {
        car = carController;
        FuelWarningBanner.Ensure().SetTrackedCar(carController);
        if (driftBoostHoldBar == null && gameCanvas != null)
            driftBoostHoldBar = gameCanvas.GetComponentInChildren<DriftBoostHoldBarUI>(true);

        HideRunComplete();

        // Place static threshold markers as soon as the car binds
        UpdateThresholdMarkerPositions();
    }

    public void Awake()
    {
        InitializeMashGaugeGradient();
    }

    private void OnDisable()
    {
        KillCoinHudTweens();
        StopRunCompleteReveal(restoreVisible: true);
    }

    private void Start()
    {
        // Only hide the game canvas when intro/dialogue is actually covering the screen.
        // After a run restart (scene reload) or when narrative is skipped, no dialogue plays —
        // leaving the canvas off would blank the skill tree forever.
        // Garage return: keep the skill tree up under sealed goo + dialogue.
        bool pendingIrisOpen = GooIrisScreenTransition.PendingOpenAfterSceneLoad;
        bool dialogueCoveringScreen =
            !pendingIrisOpen &&
            DialogueManager.Instance != null && DialogueManager.Instance.IsPlaying;
        SetGameCanvasVisible(!dialogueCoveringScreen);

        HideRunComplete();
        HideRunCoins();
        HideCrashRecoveryUI();
        HideTotalSprockets();

        // Bind crash recovery button
        if (crashRecoveryButton != null)
        {
            crashRecoveryButton.onClick.RemoveAllListeners();
            crashRecoveryButton.onClick.AddListener(OnCrashRecoveryButtonClicked);
        }

        if (smashButton != null)
        {
            smashButton.onClick.RemoveAllListeners();
            smashButton.onClick.AddListener(OnCrashRecoveryButtonClicked);
            smashButton.interactable = true;
            if (smashButton.targetGraphic != null)
                smashButton.targetGraphic.raycastTarget = true;
        }
        if (smashButtonLabel != null)
            smashButtonLabel.raycastTarget = false;

        SetSection(UISection.SkillTree);
    }

    private void Update()
    {
        if (car == null)
        {
            driftBoostHoldBar?.RefreshFromHud(null);
            return;
        }

        FuelWarningBanner.Ensure().SetTrackedCar(car);

        // Fuel bar
        if (fuelFillImage != null)
            fuelFillImage.fillAmount = car.FuelPercent;

        // Fuel text
        if (fuelText != null)
        {
            if (showFuelAsPercent)
                fuelText.text = $"Fuel - {FormatPercent01(car.FuelPercent)}%";
            else
                fuelText.text = $"Fuel - {FormatResourceValue(car.CurrentFuel)} / {FormatResourceValue(car.MaxFuel)}";
        }

        bool hideHp = car.FuelFocusSoftCrash;
        if (hpFillImage != null && hpFillImage.gameObject.activeSelf == hideHp)
            hpFillImage.gameObject.SetActive(!hideHp);

        if (!hideHp)
        {
            if (hpFillImage != null)
                hpFillImage.fillAmount = car.HPPercent;

            if (hpText != null)
            {
                if (showHPAsPercent)
                    hpText.text = $"Health - {FormatPercent01(car.HPPercent)}%";
                else
                    hpText.text = $"Health - {FormatResourceValue(car.CurrentHP)} / {FormatResourceValue(car.MaxHP)}";
            }
        }

        if (speedometerText != null)
        {
            float v = car.CurrentSpeed;
            if (speedometerUseKmh)
            {
                int kmh = RacingUiNumberFormat.ToDisplayInt(v * 3.6f);
                speedometerText.text = $"{kmh} km/h";
            }
            else
            {
                int ms = RacingUiNumberFormat.ToDisplayInt(v);
                speedometerText.text = $"{ms} m/s";
            }
        }

        UpdateCrashRecoveryUI();

        if (car != null && car.IsFlipMashUiVisible)
        {
            if (smashButton != null)
            {
                smashButton.gameObject.SetActive(true);
                smashButton.interactable = true;
            }

            if (smashButtonLabel != null)
            {
                string symbol = usePlayStationSymbols
                    ? car.MashSymbolPS
                    : car.MashSymbolXbox;

                smashButtonLabel.text = $"SMASH {GetMashDisplaySymbol()}";
            }

            // Do NOT poll gamepad/keyboard here — CarController.Update already does and calls RegisterFlipMashClick().
            // Only the smash Button's onClick (below) should fire for the on-screen button tap; otherwise we get 2–3 clicks per press.
        }
        else
        {
            if (smashButton != null)
            {
                smashButton.interactable = false;
                smashButton.gameObject.SetActive(false);
            }
        }

        // During mash, use CrashMash section for mash UI; in-game HUD root stays visible too (see ApplySectionVisibility).
        if (_currentSection != UISection.Loading && _currentSection != UISection.RunEnd && _currentSection != UISection.SkillTree)
        {
            SetSection(car.IsFlipMashUiVisible ? UISection.CrashMash : UISection.InGameDefault);
        }

        bool inRunHud = _currentSection == UISection.InGameDefault || _currentSection == UISection.CrashMash;
        driftBoostHoldBar?.RefreshFromHud(inRunHud ? car : null);
        EnsureCooldownStack();
        if (_cooldownStack != null)
            _cooldownStack.Refresh(inRunHud ? car : null, hpFillImage != null ? hpFillImage.rectTransform : null, hpText);
    }


    void EnsureCooldownStack()
    {
        if (_cooldownStack != null || hpFillImage == null)
            return;

        Transform parent = hpFillImage.transform.parent;
        if (parent == null)
            return;

        var go = new GameObject("CooldownStack", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        _cooldownStack = go.AddComponent<RacingCooldownStackUI>();
    }

    /// <param name="coinsEarnedThisRun">Distance + pickup + obstacle coins for this run only.</param>
    /// <param name="walletCoinsAfterRun">Saved coin total after the run (matches skill tree).</param>
    /// <param name="sprocketsThisRun">Sprockets earned during this run only (not lifetime save total).</param>
    public void ShowRunComplete(
        int distanceMeters,
        int distanceCoins,
        int pickupCoins,
        int obstacleCoins,
        int coinsEarnedThisRun,
        int walletCoinsAfterRun,
        int sprocketsThisRun = 0,
        string titleOverride = null,
        string restartHintOverride = null)
    {
        int totalThisRun = distanceCoins + pickupCoins + obstacleCoins;

        if (runDistanceText)
            runDistanceText.text = $"Distance: {distanceMeters} m";

        if (runDistanceCoinsText)
            runDistanceCoinsText.text = $"Distance Coins: {distanceCoins}";

        if (runPickupCoinsText)
            runPickupCoinsText.text = $"Pickup Coins: {pickupCoins}";

        if (runObstacleCoinsText)
            runObstacleCoinsText.text = $"Obstacle Coins: {obstacleCoins}";

        if (runCoinsText)
            runCoinsText.text = $"Coins This Run: {totalThisRun}";

        if (runTotalCurrencyText)
        {
            runTotalCurrencyText.gameObject.SetActive(true);
            runTotalCurrencyText.text = $"Wallet Total: {walletCoinsAfterRun}";
        }

        if (runSprocketsGainedText)
            runSprocketsGainedText.gameObject.SetActive(false);

        if (runTotalSprocketsText)
        {
            runTotalSprocketsText.gameObject.SetActive(true);
            runTotalSprocketsText.text = $"Sprockets This Run: {sprocketsThisRun}";
        }

        if (runCompleteTitle)
        {
            runCompleteTitle.text = !string.IsNullOrEmpty(titleOverride)
                ? titleOverride
                : "Run Over";
        }

        if (runRestartHintText)
        {
            runRestartHintText.text = !string.IsNullOrEmpty(restartHintOverride)
                ? restartHintOverride
                : "LMB / X: Skill Tree    RMB / V / Triangle: Play Again";
        }

        BeginRunCompleteReveal();

        if (runCompleteRoot)
            runCompleteRoot.SetActive(true);

        // Hide the in-run HUD on the summary screen
        HideRunCoins();
        HideRunSprockets();
        SetSection(UISection.RunEnd);
    }

    private static string FormatPercent01(float fraction01)
    {
        float pct = Mathf.Clamp(fraction01 * 100f, 0f, 100f);
        return RacingUiNumberFormat.ToDisplayString(pct);
    }

    private static string FormatResourceValue(float value)
    {
        return RacingUiNumberFormat.ToDisplayString(Mathf.Max(0f, value));
    }

    public void UpdateRunCoins(int coinsThisRun, bool animate = true)
    {
        coinsThisRun = Mathf.Max(0, coinsThisRun);
        int previousTarget = _runCoinsTarget;
        _runCoinsTarget = coinsThisRun;

        bool canAnimate = animate
            && runCoinsLiveText != null
            && runCoinsLiveText.gameObject.activeInHierarchy;

        if (canAnimate && coinsThisRun > previousTarget)
        {
            ShowCoinGainPopup(coinsThisRun - previousTarget);
            PunchCoinCounter();
        }
    
        if (!canAnimate || Mathf.Approximately(_displayedRunCoins, coinsThisRun))
        {
            SnapRunCoinsDisplay(coinsThisRun);
            return;
        }

        _coinTickerTween?.Kill();
        float delta = Mathf.Abs(coinsThisRun - _displayedRunCoins);
        float duration = Mathf.Clamp(delta * coinTickerSecondsPerCoin, coinTickerMinDuration, coinTickerMaxDuration);
        _coinTickerTween = DOTween.To(
                () => _displayedRunCoins,
                value => ApplyDisplayedRunCoins(value),
                coinsThisRun,
                duration)
            .SetEase(Ease.OutQuad)
            .SetUpdate(true)
            .SetTarget(this);
    }

    public void ShowRunCoins()
    {
        if (runCoinsLiveText)
            runCoinsLiveText.gameObject.SetActive(true);

        EnsureCoinGainPopup();
        ShowRunSprockets();

        HideTotalCoins();
        HideTotalSprockets();
    }

    public void HideRunCoins()
    {
        KillCoinHudTweens();
        HideCoinGainPopup();

        if (runCoinsLiveText)
            runCoinsLiveText.gameObject.SetActive(false);

        HideRunSprockets();
    }

    public void HideTotalCoins()
    {
        if (totalCurrencyText)
            totalCurrencyText.gameObject.SetActive(false);

        HideTotalSprockets();
    }

    public void HideTotalSprockets()
    {
        if (totalSprocketsText)
            totalSprocketsText.gameObject.SetActive(false);
    }

    public void HideRunComplete()
    {
        StopRunCompleteReveal(restoreVisible: true);

        if (runCompleteRoot)
            runCompleteRoot.SetActive(false);

        if (runSprocketsGainedText)
            runSprocketsGainedText.gameObject.SetActive(false);
    }

    // ============================================
    // CRASH RECOVERY MASH UI
    // ============================================

    private bool _crashRecoveryUIActive;

    private void UpdateCrashRecoveryUI()
    {
        if (car == null) return;

        bool shouldShow = car.IsFlipMashUiVisible;

        // Show/hide the UI
        if (shouldShow != _crashRecoveryUIActive)
        {
            _crashRecoveryUIActive = shouldShow;

            if (crashRecoveryRoot != null)
                crashRecoveryRoot.SetActive(shouldShow);

            if (shouldShow)
            {
                // Force layout ready THIS frame, then place markers immediately (no "first click")
                Canvas.ForceUpdateCanvases();
                UpdateThresholdMarkerPositions();
            }
        }

        if (crashRecoveryButton != null)
            crashRecoveryButton.interactable = shouldShow;

        // Update progress if active
        if (shouldShow)
        {
            if (crashRecoveryFill != null)
                crashRecoveryFill.fillAmount = car.FlipMashProgress;

            if (crashRecoveryText != null)
                crashRecoveryText.text = $"MASH! ({car.FlipMashClicksRemaining} left)";

            UpdateMashGaugeVisuals();
        }
    }

    /// <summary>
    /// Places GOOD (70%) and MAX (98%) markers and also locks the "peak marker"
    /// to MAX (98%) as a static target marker.
    /// These markers NEVER move during gameplay.
    /// </summary>
    private void UpdateThresholdMarkerPositions()
    {
        if (car == null) return;

        // mashGaugeContainer MUST be the full/static bar area (background/mask rect),
        // not the Filled Image rect.
        RectTransform containerRT = mashGaugeContainer;

        // Safe fallback: parent of the fill is usually the stable container.
        if (containerRT == null && mashGaugeFill != null)
            containerRT = mashGaugeFill.rectTransform.parent as RectTransform;

        if (containerRT == null) return;

        float good = Mathf.Clamp01(car.GaugeGoodThreshold);
        float max = Mathf.Clamp01(car.GaugeMaxThreshold);

        SetupAndPlaceMarker(containerRT, gaugeGoodThresholdMarker, good);
        SetupAndPlaceMarker(containerRT, gaugeMaxThresholdMarker, max);

        // IMPORTANT: peak marker is a STATIC "max target" marker (same as max threshold)
        if (mashGaugePeakMarker != null)
            SetupAndPlaceMarker(containerRT, mashGaugePeakMarker.rectTransform, max);

        if (gaugeGoodLabel != null) gaugeGoodLabel.text = $"{Mathf.RoundToInt(good * 100)}%";
        if (gaugeMaxLabel != null) gaugeMaxLabel.text = $"{Mathf.RoundToInt(max * 100)}%";
    }

    /// <summary>
    /// Anchor-based placement: Y is locked by anchors so it cannot "follow" the fill.
    /// </summary>
    private static void SetupAndPlaceMarker(RectTransform containerRT, RectTransform marker, float normalizedY)
    {
        if (containerRT == null || marker == null) return;

        if (!marker.gameObject.activeSelf)
            marker.gameObject.SetActive(true);

        // Markers MUST live under the static container (never under the fill)
        if (marker.parent != containerRT)
            marker.SetParent(containerRT, worldPositionStays: false);

        // Stretch across width, lock Y by anchors (this is the key)
        marker.anchorMin = new Vector2(0f, normalizedY);
        marker.anchorMax = new Vector2(1f, normalizedY);
        marker.pivot = new Vector2(0.5f, 0.5f);

        // No offset. The anchor IS the position.
        marker.anchoredPosition = Vector2.zero;

        // Width matches parent (sizeDelta.x ignored because we stretch)
        Vector2 sd = marker.sizeDelta;
        sd.x = 0f;
        marker.sizeDelta = sd;
    }

    private void UpdateMashGaugeVisuals()
    {
        if (car == null) return;

        float gaugeValue = car.MashGaugeValue;
        float peakValue = car.MashGaugePeakValue;
        bool hasMaxedThisSession = car.MashGaugeMaxed;  // For indicator glow/bonus tracking only

        float goodThreshold = car.GaugeGoodThreshold;
        float maxThreshold = car.GaugeMaxThreshold;

        // Check if CURRENTLY at max (not just "ever reached max")
        bool isCurrentlyAtMax = gaugeValue >= maxThreshold;

        // Update fill
        if (mashGaugeFill != null)
        {
            mashGaugeFill.fillAmount = gaugeValue;

            // Color based on CURRENT tier (not session flag)
            if (isCurrentlyAtMax)
            {
                // Currently at max tier - cyan/gold
                mashGaugeFill.color = Color.cyan;
            }
            else if (gaugeValue >= goodThreshold)
            {
                // Good tier - use gradient in upper range
                mashGaugeFill.color = mashGaugeGradient != null
                    ? mashGaugeGradient.Evaluate(0.7f + (gaugeValue - goodThreshold) / (maxThreshold - goodThreshold) * 0.3f)
                    : Color.green;
            }
            else if (mashGaugeGradient != null)
            {
                // Below good - use gradient normally
                mashGaugeFill.color = mashGaugeGradient.Evaluate(gaugeValue / goodThreshold * 0.7f);
            }
        }

        // PEAK MARKER (unchanged)
        if (mashGaugePeakMarker != null && !mashGaugePeakMarker.gameObject.activeSelf)
            mashGaugePeakMarker.gameObject.SetActive(true);

        // Update percent text with tier indicator - USE CURRENT VALUE, NOT SESSION FLAG
        if (mashGaugePercentText != null)
        {
            int percent = Mathf.RoundToInt(gaugeValue * 100);

            if (isCurrentlyAtMax)  // Changed from: if (isMaxed || gaugeValue >= maxThreshold)
                mashGaugePercentText.text = $"{percent}% MAX!";
            else if (gaugeValue >= goodThreshold)
                mashGaugePercentText.text = $"{percent}% GOOD";
            else
                mashGaugePercentText.text = $"{percent}%";
        }

        // Maxed indicator - can still use session flag for persistent glow effect
        // OR change to current value if you want it to turn off when gauge drops
        if (mashGaugeMaxedIndicator != null)
        {
            // Option 1: Stays on once maxed (shows "you hit max at some point!")
            // mashGaugeMaxedIndicator.SetActive(hasMaxedThisSession);

            // Option 2: Only on when currently at max (turns off when gauge drops)
            mashGaugeMaxedIndicator.SetActive(isCurrentlyAtMax);
        }
    }

    public void UpdateRunSprockets(int sprocketsThisRun)
    {
        if (runSprocketsLiveText == null) return;

        runSprocketsLiveText.text = $"Sprockets: {sprocketsThisRun}";
        var mgr = RacingSkillTreeManager.Instance;
        bool keepVisible = mgr != null && (mgr.HasEverEarnedSprockets || mgr.Sprockets > 0 || sprocketsThisRun > 0);
        runSprocketsLiveText.gameObject.SetActive(keepVisible);
    }

    public void ShowRunSprockets()
    {
        if (runSprocketsLiveText)
        {
            var mgr = RacingSkillTreeManager.Instance;
            bool show = mgr != null && (mgr.HasEverEarnedSprockets || mgr.Sprockets > 0);
            runSprocketsLiveText.gameObject.SetActive(show);
        }
    }

    public void HideRunSprockets()
    {
        if (runSprocketsLiveText)
            runSprocketsLiveText.gameObject.SetActive(false);
    }

    private void InitializeMashGaugeGradient()
    {
        if (mashGaugeGradient == null || mashGaugeGradient.colorKeys.Length == 0)
        {
            mashGaugeGradient = new Gradient();
            mashGaugeGradient.SetKeys(
                new GradientColorKey[] {
                    new GradientColorKey(Color.red, 0f),
                    new GradientColorKey(Color.yellow, 0.5f),
                    new GradientColorKey(Color.green, 0.85f),
                    new GradientColorKey(Color.cyan, 1f)
                },
                new GradientAlphaKey[] {
                    new GradientAlphaKey(1f, 0f),
                    new GradientAlphaKey(1f, 1f)
                }
            );
        }
    }

    /// <summary>Pin the active section so Play→iris can't swap away from the skill tree early.</summary>
    public void LockSection(UISection section)
    {
        _sectionLocked = true;
        _lockedSection = section;
        // Bypass lock check for the initial pin.
        _sectionLocked = false;
        SetSection(section);
        _sectionLocked = true;
        _lockedSection = section;
    }

    public void UnlockSection()
    {
        _sectionLocked = false;
    }

    public bool IsSectionLocked => _sectionLocked;

    public void ShowLoading(string message = "Loading...", float progress01 = 0f)
    {
        // Keep the whole game canvas on — loading lives under it.
        if (gameCanvas != null && !gameCanvas.activeSelf)
            gameCanvas.SetActive(true);

        // Section lock would block Loading — clear it so the post-iris reveal can proceed.
        _sectionLocked = false;
        SetSection(UISection.Loading);
        if (loadingOverlayRoot != null)
        {
            // Loading_PANEL is authored as the first Canvas child (under SkillTree / In-Game / RunOver).
            // Later runs can leave those siblings active for a frame — draw loading on top.
            loadingOverlayRoot.transform.SetAsLastSibling();
            if (!loadingOverlayRoot.activeSelf)
                loadingOverlayRoot.SetActive(true);
        }
        SetLoadingState(message, progress01);
    }

    public void HideLoading()
    {
        if (loadingOverlayRoot) loadingOverlayRoot.SetActive(false);
    }

    public void SetLoadingState(string message, float progress01)
    {
        SetLoadingMessage("Loading...");
        SetLoadingProgress(progress01);
    }

    public void SetLoadingMessage(string message)
    {
        if (loadingLabel) loadingLabel.text = message;
    }

    public void SetLoadingProgress(float progress01)
    {
        float p = Mathf.Clamp01(progress01);
        if (loadingProgressFill != null)
            loadingProgressFill.fillAmount = p;
        if (loadingPercentText != null)
            loadingPercentText.text = $"{Mathf.RoundToInt(p * 100f)}%";
    }

    public void OnCrashRecoveryButtonClicked()
    {
        if (car == null || !car.IsFlipMashUiVisible) return;
        car.RegisterFlipMashClick();
    }

    public void HideCrashRecoveryUI()
    {
        _crashRecoveryUIActive = false;
        if (crashRecoveryRoot != null)
            crashRecoveryRoot.SetActive(false);
    }

    public void SetSection(UISection section)
    {
        if (_sectionLocked && section != _lockedSection)
            return;

        _currentSection = section;
        ApplySectionVisibility(section);
    }

    public UISection CurrentSection => _currentSection;

    /// <summary>Show or hide the game canvas (in-game HUD + skill tree). Called by DialogueManager when dialogue starts/ends.</summary>
    public void SetGameCanvasVisible(bool visible)
    {
        if (gameCanvas != null)
            gameCanvas.SetActive(visible);

        if (!visible)
            return;

        // CRITICAL: never remap Loading → SkillTree. That used to wipe the loading panel
        // whenever dialogue/canvas restore ran during LoadingRun.
        if (_currentSection == UISection.Loading)
        {
            if (loadingOverlayRoot != null && !loadingOverlayRoot.activeSelf)
                loadingOverlayRoot.SetActive(true);
            return;
        }
    }

    /// <summary>
    /// When true, disables interaction on the whole game canvas (buttons, Submit, drags on UI) while leaving the mouse cursor free.
    /// Used during dialogue when <see cref="DialogueSequenceSO.keepGameCanvasVisibleWhilePlaying"/> is on.
    /// </summary>
    public void SetGameplayCanvasInputLocked(bool locked)
    {
        if (gameCanvas == null) return;

        if (_gameplayCanvasGroup == null)
        {
            _gameplayCanvasGroup = gameCanvas.GetComponent<CanvasGroup>();
            if (_gameplayCanvasGroup == null)
                _gameplayCanvasGroup = gameCanvas.AddComponent<CanvasGroup>();
        }

        _gameplayCanvasGroup.interactable = !locked;
        _gameplayCanvasGroup.blocksRaycasts = true;

        if (locked)
            EventSystem.current?.SetSelectedGameObject(null);
    }

    /// <summary>Show or hide the dialogue canvas.</summary>
    public void SetDialogueCanvasVisible(bool visible)
    {
        if (dialogueCanvas != null)
            dialogueCanvas.SetActive(visible);
    }

    /// <summary>Game canvas reference (for DialogueManager or others that need to enable it when dialogue ends).</summary>
    public GameObject GameCanvas => gameCanvas;

    /// <summary>Dialogue canvas reference.</summary>
    public GameObject DialogueCanvas => dialogueCanvas;

    private string GetMashDisplaySymbol()
    {
        if (car == null) return "";

        // Pick the intended display set (PS symbols vs Xbox letters)
        string intended = usePlayStationSymbols ? car.MashSymbolPS : car.MashSymbolXbox;

        // If we're not using PS symbols, just return the letter mapping.
        if (!usePlayStationSymbols) return intended;

        // PS symbols are Unicode. If the TMP font asset doesn't contain the glyph,
        // TextMeshPro will show the "square" tofu fallback.
        // So: detect missing glyph and fall back to safe text.
        if (smashButtonLabel == null || smashButtonLabel.font == null) return intended;

        // intended is 1 char for PS ("✕", "◯", "□", "△")
        char c = intended.Length > 0 ? intended[0] : '?';

        if (smashButtonLabel.font.HasCharacter(c))
            return intended;

        // Fallbacks that virtually all fonts have:
        // Cross: X, Circle: O, Square: [ ], Triangle: ^
        switch (car.RequiredMashButton)
        {
            case CarController.FaceButton.Cross: return "X";
            case CarController.FaceButton.Circle: return "O";
            case CarController.FaceButton.Square: return "[]";
            case CarController.FaceButton.Triangle: return "^";
            default: return "X";
        }
    }

    private void ApplySectionVisibility(UISection section)
    {
        bool isSkillTree = section == UISection.SkillTree;
        bool isLoading = section == UISection.Loading;
        bool isInGame = section == UISection.InGameDefault;
        bool isCrashMash = section == UISection.CrashMash;
        bool isRunEnd = section == UISection.RunEnd;

        // Must follow UI section, not RacingSkillUI.OnEnable/OnDisable: that component often lives on an always-active
        // object while only skillTreeSectionRoot toggles, leaving the Racing action map disabled in-game.
        RacingInputReader.Instance?.SetSkillTreeMapEnabled(isSkillTree);
        // Driving / loading only — never latch-hide on RunEnd (Continue needs the pointer).
        if (isInGame || isLoading || isCrashMash)
            AutoFighter.Core.CoreVirtualCursor.ForceHideForGameplay();
        else if (isSkillTree || isRunEnd)
            AutoFighter.Core.CoreVirtualCursor.ClearGameplayForceHide();

        if (skillTreeSectionRoot != null)
        {
            // While locked on SkillTree for iris close, never allow the root to be turned off.
            bool forceSkillTreeOn = _sectionLocked && _lockedSection == UISection.SkillTree;
            skillTreeSectionRoot.SetActive(isSkillTree || forceSkillTreeOn);
        }

        // Keep health / fuel / distance (and other in-run HUD under this root) visible during crash mash as well.
        if (inGameDefaultSectionRoot != null)
            inGameDefaultSectionRoot.SetActive(isInGame || isCrashMash);

        if (runCompleteRoot != null && !isRunEnd)
        {
            StopRunCompleteReveal(restoreVisible: true);
            runCompleteRoot.SetActive(false);
        }

        if (crashRecoveryRoot != null)
            crashRecoveryRoot.SetActive(isCrashMash);

        if (hideLoadingOutsideLoadingSection || isLoading)
        {
            if (loadingOverlayRoot != null)
                loadingOverlayRoot.SetActive(isLoading);
        }
    }

    private void SnapRunCoinsDisplay(int coins)
    {
        _coinTickerTween?.Kill();
        _coinTickerTween = null;
        _runCoinsTarget = coins;
        ApplyDisplayedRunCoins(coins);
    }

    private void ApplyDisplayedRunCoins(float value)
    {
        _displayedRunCoins = value;
        if (runCoinsLiveText)
            runCoinsLiveText.text = $"Coins: {Mathf.RoundToInt(value)}";
    }

    private void KillCoinHudTweens()
    {
        _coinTickerTween?.Kill();
        _coinTickerTween = null;
        _coinGainPopupTween?.Kill();
        _coinGainPopupTween = null;
        _coinCounterPopTween?.Kill();
        _coinCounterPopTween = null;
        if (runCoinsLiveText != null)
            runCoinsLiveText.rectTransform.localScale = Vector3.one;
    }

    private void EnsureCoinGainPopup()
    {
        if (runCoinsGainPopupText != null || runCoinsLiveText == null)
            return;

        var source = runCoinsLiveText as TextMeshProUGUI;
        var parent = runCoinsLiveText.rectTransform.parent;
        var go = new GameObject("Currency_GainPopup", typeof(RectTransform), typeof(CanvasRenderer));
        var rt = go.GetComponent<RectTransform>();
        rt.SetParent(parent != null ? parent : runCoinsLiveText.rectTransform, false);
        go.layer = runCoinsLiveText.gameObject.layer;

        var tmp = go.AddComponent<TextMeshProUGUI>();
        if (source != null)
        {
            tmp.font = source.font;
            tmp.fontSharedMaterial = source.fontSharedMaterial;
            tmp.fontSize = source.fontSize * 0.85f;
        }
        else
        {
            tmp.fontSize = 16f;
        }

        tmp.alignment = TextAlignmentOptions.TopRight;

        tmp.color = coinGainPopupColor;
        tmp.raycastTarget = false;
        tmp.enableWordWrapping = false;
        tmp.overflowMode = TextOverflowModes.Overflow;
        tmp.text = string.Empty;
        tmp.alpha = 0f;
        runCoinsGainPopupText = tmp;
        RefreshCoinGainPopupPlacement();
        go.SetActive(false);
    }

    private void RefreshCoinGainPopupPlacement()
    {
        if (runCoinsGainPopupText == null || runCoinsLiveText == null)
            return;

        var rt = runCoinsGainPopupText.rectTransform;
        var coinRt = runCoinsLiveText.rectTransform;
        rt.anchorMin = coinRt.anchorMin;
        rt.anchorMax = coinRt.anchorMax;
        rt.pivot = new Vector2(1f, 1f);
        rt.sizeDelta = new Vector2(80f, 28f);

        runCoinsLiveText.ForceMeshUpdate();
        float textRightLocal = runCoinsLiveText.textBounds.max.x;
        if (float.IsNaN(textRightLocal) || float.IsInfinity(textRightLocal))
            textRightLocal = 0f;

        rt.anchoredPosition = coinRt.anchoredPosition
            + new Vector2(textRightLocal, 0f)
            + coinGainPopupOffset;
        rt.SetSiblingIndex(coinRt.GetSiblingIndex() + 1);
    }

    private void ShowCoinGainPopup(int amount)
    {
        if (amount <= 0 || runCoinsLiveText == null || !runCoinsLiveText.gameObject.activeInHierarchy)
            return;

        EnsureCoinGainPopup();
        if (runCoinsGainPopupText == null)
            return;

        _coinGainPopupAmount += amount;
        runCoinsGainPopupText.alignment = TextAlignmentOptions.TopRight;
        runCoinsGainPopupText.gameObject.SetActive(true);
        runCoinsGainPopupText.text = $"+{_coinGainPopupAmount}";
        runCoinsGainPopupText.color = coinGainPopupColor;
        runCoinsGainPopupText.alpha = 1f;
        runCoinsGainPopupText.rectTransform.localScale = Vector3.one * 0.7f;
        RefreshCoinGainPopupPlacement();

        var popupGraphic = runCoinsGainPopupText as Graphic;

        _coinGainPopupTween?.Kill();
        _coinGainPopupTween = DOTween.Sequence().SetUpdate(true).SetTarget(runCoinsGainPopupText);
        _coinGainPopupTween.Append(
            runCoinsGainPopupText.rectTransform
                .DOScale(1f, coinGainPopupPopDuration)
                .SetEase(Ease.OutBack));
        _coinGainPopupTween.AppendInterval(coinGainPopupHold);
        if (popupGraphic != null)
        {
            _coinGainPopupTween.Append(
                popupGraphic
                    .DOFade(0f, coinGainPopupFade)
                    .SetEase(Ease.InQuad));
        }
        else
        {
            _coinGainPopupTween.Append(
                DOTween.ToAlpha(
                        () => runCoinsGainPopupText.color,
                        c => runCoinsGainPopupText.color = c,
                        0f,
                        coinGainPopupFade)
                    .SetEase(Ease.InQuad));
        }
        _coinGainPopupTween.OnComplete(() =>
        {
            _coinGainPopupAmount = 0;
            _coinGainPopupTween = null;
            if (runCoinsGainPopupText != null)
            {
                runCoinsGainPopupText.text = string.Empty;
                runCoinsGainPopupText.gameObject.SetActive(false);
            }
        });
    }

    private void HideCoinGainPopup()
    {
        _coinGainPopupTween?.Kill();
        _coinGainPopupTween = null;
        _coinGainPopupAmount = 0;
        if (runCoinsGainPopupText == null)
            return;

        runCoinsGainPopupText.alpha = 0f;
        runCoinsGainPopupText.text = string.Empty;
        runCoinsGainPopupText.rectTransform.localScale = Vector3.one;
        runCoinsGainPopupText.gameObject.SetActive(false);
    }

    private void PunchCoinCounter()
    {
        if (runCoinsLiveText == null)
            return;

        var rt = runCoinsLiveText.rectTransform;
        _coinCounterPopTween?.Kill();
        rt.localScale = Vector3.one;
        float peak = Mathf.Max(1.01f, coinCounterPopScale);
        _coinCounterPopTween = DOTween.Sequence()
            .SetUpdate(true)
            .SetTarget(rt)
            .Append(rt.DOScale(Vector3.one * peak, coinCounterPopUp).SetEase(Ease.OutQuad))
            .Append(rt.DOScale(Vector3.one, coinCounterPopDown).SetEase(Ease.InOutQuad));
    }

    private void BeginRunCompleteReveal()
    {
        StopRunCompleteReveal(restoreVisible: false);

        var lines = CollectRunCompleteRevealTexts();
        if (lines.Count == 0)
            return;

        _runCompleteLineRects.Clear();
        for (int i = 0; i < lines.Count; i++)
        {
            var rt = lines[i].rectTransform;
            DOTween.Kill(rt);
            rt.localScale = Vector3.zero;
            var cg = lines[i].GetComponent<CanvasGroup>();
            if (cg != null)
            {
                DOTween.Kill(cg);
                cg.alpha = 1f;
            }
            _runCompleteLineRects.Add(rt);
        }

        _runCompleteRevealRoutine = StartCoroutine(CoRevealRunCompleteLines());
    }

    private IEnumerator CoRevealRunCompleteLines()
    {
        float peak = Mathf.Max(1.01f, runEndLinePopScale);
        for (int i = 0; i < _runCompleteLineRects.Count; i++)
        {
            var rt = _runCompleteLineRects[i];
            if (rt == null)
                continue;

            DOTween.Sequence()
                .SetUpdate(true)
                .SetTarget(rt)
                .Append(rt.DOScale(Vector3.one * peak, runEndLinePopUp).SetEase(Ease.OutBack))
                .Append(rt.DOScale(Vector3.one, runEndLinePopDown).SetEase(Ease.InOutQuad));

            if (runEndLineStagger > 0f && i < _runCompleteLineRects.Count - 1)
                yield return new WaitForSecondsRealtime(runEndLineStagger);
        }

        _runCompleteRevealRoutine = null;
    }

    private void StopRunCompleteReveal(bool restoreVisible)
    {
        if (_runCompleteRevealRoutine != null)
        {
            StopCoroutine(_runCompleteRevealRoutine);
            _runCompleteRevealRoutine = null;
        }

        for (int i = 0; i < _runCompleteLineRects.Count; i++)
        {
            var rt = _runCompleteLineRects[i];
            if (rt == null)
                continue;

            DOTween.Kill(rt);
            if (restoreVisible)
                rt.localScale = Vector3.one;
        }

        if (restoreVisible)
            _runCompleteLineRects.Clear();
    }

    private List<TMP_Text> CollectRunCompleteRevealTexts()
    {
        var lines = new List<TMP_Text>(8);
        AddRunCompleteRevealText(lines, runCompleteTitle);
        AddRunCompleteRevealText(lines, runDistanceText);
        AddRunCompleteRevealText(lines, runDistanceCoinsText);
        AddRunCompleteRevealText(lines, runPickupCoinsText);
        AddRunCompleteRevealText(lines, runObstacleCoinsText);
        AddRunCompleteRevealText(lines, runCoinsText);
        AddRunCompleteRevealText(lines, runTotalCurrencyText);
        AddRunCompleteRevealText(lines, runSprocketsGainedText);
        AddRunCompleteRevealText(lines, runTotalSprocketsText);
        AddRunCompleteRevealText(lines, runRestartHintText);
        return lines;
    }

    private static void AddRunCompleteRevealText(List<TMP_Text> lines, TMP_Text text)
    {
        if (text == null || !text.gameObject.activeSelf)
            return;
        if (lines.Contains(text))
            return;
        lines.Add(text);
    }


}
