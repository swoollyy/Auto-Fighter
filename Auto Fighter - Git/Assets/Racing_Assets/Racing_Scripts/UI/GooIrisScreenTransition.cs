using System;
using System.Collections;
using FMOD.Studio;
using FMODUnity;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Global goo iris screen transition (close edges→center, open reverse).
/// Topmost Overlay canvas, DontDestroyOnLoad. No portal star — flow transitions only.
/// Dialogue goo (UI/GooSlimePanel) is untouched.
/// </summary>
[DisallowMultipleComponent]
public sealed class GooIrisScreenTransition : MonoBehaviour
{
    public static GooIrisScreenTransition Instance { get; private set; }

    /// <summary>Set before LoadScene; opened after the new scene boots to skill tree.</summary>
    public static bool PendingOpenAfterSceneLoad { get; set; }

    /// <summary>
    /// Fired when a post-LoadScene pending iris open finishes (PendingOpen cleared).
    /// GameManager uses this to start the same garage GenerateTrackCo as first boot —
    /// independent of which coroutine owned the open (GM or failsafe).
    /// </summary>
    public static event Action PendingSceneOpenCompleted;

    private static void ClearPendingOpenAfterSceneLoad(string reason)
    {
        if (!PendingOpenAfterSceneLoad)
            return;

        PendingOpenAfterSceneLoad = false;
        Debug.Log($"[DebugBuilder] Iris PendingOpen cleared ({reason}) — firing PendingSceneOpenCompleted");
        try
        {
            PendingSceneOpenCompleted?.Invoke();
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
    }
        
    /// <summary>Default iris canvas while covering the screen.</summary>
    public const int DefaultSort = 32000;
    /// <summary>Dialogue overlay when the iris is hidden (above skill tree, below a covering iris).</summary>
    public const int DialogueSort = 32150;
    /// <summary>Dialogue overlay while goo is sealed or opening so the box cannot composite over slime.</summary>
    public const int SortUnderIris = 31000;
    /// <summary>Iris sort while revealing onto dialogue (belt-and-suspenders with <see cref="SortUnderIris"/>).</summary>
    public const int SortOverDialogue = 32500;

    /// <summary>
    /// True while garage/init goo should hide the dialogue box: pending scene-load reveal,
    /// or the iris is currently drawing over the screen.
    /// </summary>
    public static bool ShouldCoverDialogue()
    {
        if (PendingOpenAfterSceneLoad)
            return true;
        var iris = Instance;
        return iris != null && iris.IsVisuallyActive;
    }
            
    private const int CanvasSortOrder = DefaultSort;
    private static readonly int HoleId = Shader.PropertyToID("_HoleRadius");
    private static readonly int HoleCenterId = Shader.PropertyToID("_HoleCenter");
    private static readonly int AspectId = Shader.PropertyToID("_Aspect");
    private static readonly int AnimTimeId = Shader.PropertyToID("_AnimTime");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int RimColorId = Shader.PropertyToID("_RimColor");

    [Header("Timing (matched to portal iris)")]
    [SerializeField, Min(0.05f)] private float closeSeconds = 0.95f;
    [SerializeField, Min(0.05f)] private float openSeconds = 0.5f;
    [Tooltip("End hole for open. Keep near closeStartHole (~1.02) — higher values are overscan overbite that looks clear already but still delays Day/TV intro.")]
    [SerializeField, Range(0.85f, 1.35f)] private float openHole = 1.02f;
    [Tooltip("Starting hole size (1 ≈ screen corners). Same portal rule: edges already dark — no long nothing-happening beat.")]
    [SerializeField, Range(0.85f, 1.35f)] private float closeStartHole = 1.02f;
    [Tooltip("Hole radius used for first-run controls overlay (~0.5 ≈ half screen covered by goo).")]
    [SerializeField, Range(0.15f, 0.9f)] private float controlsHoldHole = 0.52f;
    [SerializeField, Min(0.05f)] private float controlsCreepSeconds = 0.65f;

    [Header("Goo Look (UI/GooIrisClose — same defaults as portal)")]
    [SerializeField, Range(0.001f, 0.08f)] private float edgeSoftness = 0.012f;
    [SerializeField, Range(0f, 0.55f)] private float warpAmount = 0.28f;
    [SerializeField, Range(0.02f, 1.2f)] private float warpDepth = 0.55f;
    [SerializeField, Range(0.5f, 24f)] private float noiseScale = 5.5f;
    [SerializeField, Range(0f, 6f)] private float noiseSpeed = 2.1f;
    [SerializeField, Range(1f, 32f)] private float detailScale = 14f;
    [SerializeField, Range(0f, 0.35f)] private float detailAmount = 0.12f;
    [SerializeField, Range(0f, 8f)] private float detailSpeed = 3.1f;

    [Header("Overscan")]
    [SerializeField] private float overscanPixels = 160f;
    [SerializeField] private float overscanScale = 1.12f;

    [Header("Void Chase")]
    [Tooltip("While you can still drive, the iris only closes this fraction of the way. 0.7 leaves the middle of the track visible. A kill still seals the screen.")]
    [SerializeField, Range(0.35f, 0.9f)] private float voidChaseCloseCap = 0.70f;
    [Tooltip("Smallest hole while the wall is chasing, if it is more open than the close cap. 1 = open, 0 = sealed.")]
    [SerializeField, Range(0.12f, 0.7f)] private float voidChaseMinHole = 0.30f;
    [Tooltip("Screen goo opacity when the wall is just creeping in.")]
    [SerializeField, Range(0f, 1f)] private float voidChaseOpacityFar = 0.35f;
    [Tooltip("Screen goo opacity when the wall has engulfed the car. Hits 1 at/before swallow.")]
    [SerializeField, Range(0f, 1f)] private float voidChaseOpacityNear = 1f;
    [Tooltip("Closeness (0–1) where chase goo reaches full opacity. Lower = solid sooner.")]
    [SerializeField, Range(0.35f, 0.99f)] private float voidChaseFullOpacityAt = 0.7f;
    [Tooltip("How long the opacity stays near the far value before climbing. Higher = stays see-through until you are really close.")]
    [SerializeField, Range(1f, 5f)] private float voidChaseOpacityCurve = 2.6f;
    [Tooltip("Seconds the goo takes to ease in when the chase drive starts (e.g. after the RUN intro static).")]
    [SerializeField, Min(0.05f)] private float voidChaseEntrySeconds = 1.6f;
    [Tooltip("How early the goo reaches into the screen as the wall approaches. 1 = linear (hole hides past the corners until close). Higher = visible from the first meters of approach, so it fades out only when the wall is at full distance.")]
    [SerializeField, Range(1f, 4f)] private float voidChaseReach = 2.4f;
    [Tooltip("Chase closeness before the goo loop may start. ~0.62 is about 5m behind the car at the default 14m follow distance. Lower values fire on off-center turns.")]
    [SerializeField, Range(0.4f, 0.9f)] private float voidChaseAudioStart = 0.41f;
    [Tooltip("Closeness the chase loop must fall under before it stops. Kept below the start so a weave on the edge does not retrigger it.")]
    [SerializeField, Range(0.25f, 0.85f)] private float voidChaseAudioRelease = 0.48f;

    [Header("Close Rumble (light — portal-style)")]
    [SerializeField] private bool closeRumble = true;
    [SerializeField, Min(0f)] private float rumblePosPeak = 10f;
    [SerializeField, Min(0f)] private float rumbleRotPeak = 1.1f;
    [SerializeField, Min(0.5f)] private float rumbleSpeed = 22f;

    private Canvas _canvas;
    private RectTransform _root;
    private Image _image;
    private Material _mat;
    private Sprite _whiteSprite;
    private Coroutine _activeCr;
    private float _animClock;
    private float _currentHole = 1.15f;
    private bool _sealed;
    private bool _busy;
    private bool _holdAnim;
    private float _rumbleSeed;
    private Vector2 _rootBasePos;
    private Quaternion _rootBaseRot;
    private EventInstance _persistInstance;
    private Coroutine _persistFadeCr;
    
    public bool IsBusy => _busy;
    public bool IsSealed => _sealed;
    public float CurrentHole => _currentHole;
    public float ControlsHoldHole => controlsHoldHole;
    /// <summary>True when the iris canvas/image are enabled (covering or mid-transition).</summary>
    public bool IsVisuallyActive => IsVisible();
    /// <summary>True while void-death opaque black plate is up (blocks goo open if not cleared).</summary>
    public bool IsSolidCoverActive => _solidCoverActive;

    private bool _voidCreepDriving;
    private float _voidEntryBlend;
    private bool _voidGooLocked;
    private bool _voidChaseAudioOn;
    private Image _solidCover;
    private Canvas _solidCanvas;
    private bool _solidCoverActive;

    /// <summary>
    /// Drive the iris hole from void-wall closeness (0 = clear, 1 = closest).
    /// While driving, the iris stops at <see cref="voidChaseCloseCap"/> and is fully
    /// opaque from <see cref="voidChaseFullOpacityAt"/> on. A kill seals the screen.
    /// </summary>
    public void SetVoidGooProximity01(float proximity01, bool allowFullClose = false)
    {
        if (_busy || _solidCoverActive || _voidGooLocked)
            return;

        proximity01 = Mathf.Clamp01(proximity01);
        float dt = Time.unscaledDeltaTime;
        if (dt <= 0f)
            dt = Time.deltaTime;
        if (dt <= 0f)
            dt = 1f / 60f;

        float edge = Mathf.Clamp(closeStartHole, 0.85f, 1.35f);

        if (proximity01 <= 0.004f)
        {
            if (!_voidCreepDriving)
                return;

            _voidChaseAudioOn = false;
            if (_persistInstance.isValid() && _persistFadeCr == null)
                FadeOutGooPersist(0.45f);
            SetHoleCenter(new Vector2(0.5f, 0.5f));
            SetVoidChaseOpacity(0f, allowFullClose: false);
            SetHole(Mathf.MoveTowards(_currentHole, edge, 1.7f * dt));
            if (_currentHole >= edge - 0.02f)
            {
                _voidCreepDriving = false;
                _holdAnim = false;
                _sealed = false;
                RestoreDefaultSortOrder();
                if (!IsVisible())
                    return;
                SetVisible(false);
                StopGooPersist();
            }
            return;
        }

        EnsureMaterialAndSprite();
        if (_mat == null)
            return;

        if (!_voidCreepDriving)
        {
            _voidCreepDriving = true;
            _voidEntryBlend = 0f;
            _sealed = false;
            PrepareForTransition();
            SetSortUnderGameHud();
            SetVisible(true);
            // Chase must not replay the goo-close intro every time a hairpin
            // flickers proximity off and back on. The loop starts only once the wall is close.
            _holdAnim = true;
        }
        else
        {
            SetSortUnderGameHud();
        }

        SetHoleCenter(new Vector2(0.5f, 0.5f));

        // Driving stops at voidChaseCloseCap (70% closed) so the track stays in frame.
        // A void kill is what seals the hole.
        float driveHole = Mathf.Lerp(edge, 0f, Mathf.Clamp(voidChaseCloseCap, 0.35f, 0.9f));
        driveHole = Mathf.Max(driveHole, Mathf.Clamp(voidChaseMinHole, 0.12f, edge - 0.04f));
        float closedHole = allowFullClose ? -0.04f : driveHole;
        if (allowFullClose)
            _voidEntryBlend = 1f;
        else
            _voidEntryBlend = Mathf.MoveTowards(_voidEntryBlend, 1f, dt / Mathf.Max(0.05f, voidChaseEntrySeconds));
        float entry = Mathf.SmoothStep(0f, 1f, _voidEntryBlend);

        // Reach the drive cap at 70% closeness and hold it. Closer than that
        // does not cover more of the track until the wall actually kills you.
        float cap01 = Mathf.Clamp(voidChaseCloseCap, 0.35f, 0.9f);
        float driveProximity = allowFullClose ? proximity01 : Mathf.Clamp01(proximity01 / cap01);
        float reach = 1f - Mathf.Pow(1f - driveProximity, Mathf.Max(1f, voidChaseReach));
        float targetHole = Mathf.Lerp(edge, closedHole, reach * entry);
        float holeRate = targetHole > _currentHole ? 1.7f : 2.6f;
        SetHole(Mathf.MoveTowards(_currentHole, targetHole, holeRate * dt));
        SetVoidChaseOpacity(proximity01, allowFullClose, entry);
        _sealed = allowFullClose && _currentHole <= 0.02f;
        UpdateVoidChaseAudio(proximity01, allowFullClose);
    }

    /// <summary>
    /// Screen goo can creep in from a small catch-up. The loop cannot.
    /// Off-center turns close a few meters and used to start this at full volume.
    /// </summary>
    private void UpdateVoidChaseAudio(float proximity01, bool allowFullClose)
    {
        if (allowFullClose)
        {
            _voidChaseAudioOn = true;
            StartGooPersist();
            if (_persistInstance.isValid())
                _persistInstance.setVolume(1f);
            return;
        }

        float start = Mathf.Clamp(voidChaseAudioStart, 0.4f, 0.9f);
        float release = Mathf.Min(voidChaseAudioRelease, start - 0.08f);
        release = Mathf.Clamp(release, 0.2f, start - 0.08f);
        bool want = _voidChaseAudioOn ? proximity01 >= release : proximity01 >= start;
        _voidChaseAudioOn = want;
        if (!want)
        {
            if (_persistInstance.isValid() && _persistFadeCr == null)
                FadeOutGooPersist(0.45f);
            return;
        }

        StartGooPersist();
        if (!_persistInstance.isValid())
            return;

        float loud = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(release, 1f, proximity01));
        _persistInstance.setVolume(loud);
    }

    /// <summary>Stop driving from the void wall; leave the current iris visual for a scripted close/open.</summary>
    public void ReleaseVoidGooDrive()
    {
        _voidCreepDriving = false;
    }

    private void SetVoidChaseOpacity(float proximity01, bool allowFullClose, float entry = 1f)
    {
        if (_mat == null)
            return;

        float a;
        float fullAt = Mathf.Clamp(voidChaseFullOpacityAt, 0.2f, 0.99f);
        bool fullOpacity = allowFullClose || proximity01 >= fullAt;
        if (fullOpacity)
        {
            a = 1f;
        }
        else
        {
            float t = Mathf.InverseLerp(0f, fullAt, proximity01);
            t = Mathf.Pow(t, Mathf.Max(1f, voidChaseOpacityCurve));
            a = Mathf.Lerp(voidChaseOpacityFar, voidChaseOpacityNear, t);
        }
        // Entry eases the goo in from far away. At and after the full-opacity
        // closeness it must stay solid, including on the frame the chase starts.
        if (!fullOpacity)
            a *= Mathf.Clamp01(entry);
        _mat.SetColor(ColorId, new Color(0f, 0f, 0f, a));
        if (_image != null)
            _image.color = new Color(1f, 1f, 1f, a);
    }

    /// <summary>
    /// Instantly drop void-chase goo (win / portal). Does not interrupt an unrelated scripted close.
    /// </summary>
    public void AbortVoidGooDrive()
    {
        _voidCreepDriving = false;
        _voidGooLocked = false;
        _voidChaseAudioOn = false;
        if (_busy || _solidCoverActive)
            return;

        _holdAnim = false;
        _sealed = false;
        StopGooPersist();
        HideSolidCover();
        RestoreDefaultSortOrder();
        SetHole(Mathf.Clamp(openHole, 0.85f, 1.35f));
        SetVisible(false);
    }

    /// <summary>Ignore live wall closeness so a scripted close can finish (consume → results).</summary>
    public void LockVoidGooDrive()
    {
        _voidCreepDriving = false;
        _voidGooLocked = true;
    }

    public void UnlockVoidGooDrive()
    {
        _voidGooLocked = false;
    }

    /// <summary>True when the iris is visibly sealed over the whole screen (no hole).</summary>
    public bool IsFullyCovering =>
        IsVisible() && _currentHole <= 0.02f;

    /// <summary>
    /// Hide the goo iris and drop an opaque black plate under the results UI.
    /// Used at void consume so a shader hole cannot leave a screen-edge sliver.
    /// </summary>
    public void ShowSolidCoverUnderUi()
    {
        StopActiveTracked();
        _busy = false;
        _voidCreepDriving = false;
        _holdAnim = false;
        _sealed = false;
        StopGooPersist();

        EnsureSolidCover();
        if (_image != null)
            _image.enabled = false;
        RestoreDefaultSortOrder();
        _solidCoverActive = true;
        if (_solidCover != null)
        {
            _solidCover.color = Color.black;
            _solidCover.enabled = true;
        }
        if (_solidCanvas != null)
        {
            _solidCanvas.enabled = true;
            _solidCanvas.sortingOrder = GetSortUnderGameUi();
        }
        if (_canvas != null)
            _canvas.enabled = true;
    }

    public void HideSolidCover()
    {
        _solidCoverActive = false;
        if (_solidCover != null)
            _solidCover.enabled = false;
        if (_solidCanvas != null)
            _solidCanvas.enabled = false;
    }

    private void EnsureSolidCover()
    {
        if (_solidCover != null && _solidCanvas != null)
        {
            _solidCanvas.sortingOrder = GetSortUnderGameUi();
            return;
        }

        Transform host = transform.Find("SolidCoverHost");
        GameObject hostGo = host != null ? host.gameObject : null;
        if (hostGo == null)
        {
            hostGo = new GameObject("SolidCoverHost", typeof(RectTransform));
            hostGo.transform.SetParent(transform, false);
        }

        var hostRt = hostGo.GetComponent<RectTransform>();
        hostRt.anchorMin = Vector2.zero;
        hostRt.anchorMax = Vector2.one;
        hostRt.offsetMin = Vector2.zero;
        hostRt.offsetMax = Vector2.zero;
        hostRt.localScale = Vector3.one;
        hostRt.localRotation = Quaternion.identity;

        _solidCanvas = hostGo.GetComponent<Canvas>();
        if (_solidCanvas == null)
            _solidCanvas = hostGo.AddComponent<Canvas>();
        _solidCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _solidCanvas.overrideSorting = true;
        _solidCanvas.pixelPerfect = false;
        _solidCanvas.sortingOrder = GetSortUnderGameUi();

        if (hostGo.GetComponent<GraphicRaycaster>() == null)
            hostGo.AddComponent<GraphicRaycaster>().enabled = false;

        Transform imgT = hostGo.transform.Find("SolidCover");
        GameObject imgGo;
        if (imgT != null)
        {
            imgGo = imgT.gameObject;
            _solidCover = imgGo.GetComponent<Image>();
            if (_solidCover == null)
                _solidCover = imgGo.AddComponent<Image>();
        }
        else
        {
            imgGo = new GameObject("SolidCover", typeof(RectTransform), typeof(Image));
            imgGo.transform.SetParent(hostGo.transform, false);
            _solidCover = imgGo.GetComponent<Image>();
        }

        var rt = imgGo.GetComponent<RectTransform>();
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        rt.localScale = Vector3.one;
        rt.localRotation = Quaternion.identity;
        _solidCover.raycastTarget = false;
        _solidCover.maskable = false;
        _solidCover.preserveAspect = false;
        _solidCover.material = null;
        _solidCover.sprite = null;
        _solidCover.color = Color.black;
        _solidCover.type = Image.Type.Simple;
        _solidCover.enabled = false;
        _solidCanvas.enabled = false;
    }

    private static int GetSortUnderGameUi()
    {
        var ui = FindObjectOfType<UIManager_Racing>(true);
        Canvas game = ui != null && ui.GameCanvas != null
            ? ui.GameCanvas.GetComponent<Canvas>()
            : null;
        int gameSort = game != null ? game.sortingOrder : 0;
        return gameSort - 20;
    }

    /// <summary>
    /// Chase goo sits under coins / HP / fuel. Scripted close/open still uses
    /// <see cref="DefaultSort"/> so garage, death, and portal can cover HUD.
    /// </summary>
    public void SetSortUnderGameHud()
    {
        SetSortOrder(GetSortUnderGameUi());
    }

    /// <summary>
    /// Prepare for a close over the live skill tree / results. If the iris was left
    /// sealed-but-hidden (or stuck sealed with no animation), reset so <see cref="CoClose"/>
    /// always plays a full edge→center goo close. Preserves an in-progress visible close
    /// (e.g. first-run controls held at ~50%).
    /// Never clears the screen: a black plate stays under the open hole so the 3D world
    /// cannot flash between results continue and the sealed close.
    /// </summary>
    public void EnsureReadyToCloseOverScreen()
    {
        StopActiveTracked();
        _busy = false;
        RestoreDefaultSortOrder();

        // Already closing / holding over content — continue from current hole.
        if (IsVisible() && !_sealed && _currentHole < closeStartHole - 0.02f)
        {
            _holdAnim = true;
            return;
        }

        // Force a fresh close from the edges on the next CoClose.
        _sealed = false;
        _holdAnim = false;
        _currentHole = Mathf.Clamp(closeStartHole, 0.85f, 1.35f);
        // Keep continuous black: void-results leave a solid plate under the UI. Do not
        // SetVisible(false) / drop that plate before goo is drawing — that flashed the world.
        if (!IsSolidCoverActive)
            ShowSolidCoverUnderUi();
        if (_mat != null)
            SetHole(_currentHole);
        SetVisible(true);
        ResetRumble();
    }

    public static GooIrisScreenTransition EnsureExists()
    {
        if (Instance != null)
        {
            DontDestroyOnLoad(Instance.gameObject);
            return Instance;
        }

        var existing = FindObjectOfType<GooIrisScreenTransition>(true);
        if (existing != null)
        {
            Instance = existing;
            DontDestroyOnLoad(existing.gameObject);
            return existing;
        }

        var go = new GameObject("GooIrisScreenTransition");
        var t = go.AddComponent<GooIrisScreenTransition>();
        if (t._canvas == null)
            t.BuildHierarchy();
        DontDestroyOnLoad(go);
        Instance = t;
        return t;
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        DontDestroyOnLoad(gameObject);
        if (_canvas == null)
            BuildHierarchy();

        // Critical: after Cross → LoadScene the DDOL iris is already sealed black.
        // A late Awake (or scene duplicate path) must NOT hide/clear that sealed state
        // in a way that desyncs flags — and must not wipe a pending open.
        if (PendingOpenAfterSceneLoad || _sealed)
        {
            SnapSealed(restoreDefaultSort: !PendingOpenAfterSceneLoad);
            if (PendingOpenAfterSceneLoad)
                SetSortOrder(SortOverDialogue);
            return;
        }

        SetVisible(false);
    }

    private void OnEnable()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        if (Instance == this)
            Instance = null;
        StopGooPersist();
        if (_mat != null)
            Destroy(_mat);
        if (_whiteSprite != null && _whiteSprite.texture != null)
            Destroy(_whiteSprite.texture);
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        // Close/open IEnumerators hosted on a destroyed GameManager can latch this.
        _busy = false;

        if (!PendingOpenAfterSceneLoad && !IsBlockingScreen())
            return;

        if (_sceneOpenCr != null)
            StopCoroutine(_sceneOpenCr);
        _sceneOpenCr = StartCoroutine(CoOpenAfterSceneLoadFailsafe());
    }

    private Coroutine _sceneOpenCr;

    private IEnumerator CoOpenAfterSceneLoadFailsafe()
    {
        // GameManager.CoOpenIrisAfterSceneLoadIfPending owns the goo open so the slime
        // reveal is one clean animation. Only open here if GM never did (stuck black).
        float giveUpAt = Time.unscaledTime + 1.25f;
        while (Time.unscaledTime < giveUpAt)
        {
            if (!PendingOpenAfterSceneLoad && !IsBlockingScreen() && !IsSealed && !IsSolidCoverActive)
            {
                _sceneOpenCr = null;
                yield break;
            }
            yield return null;
        }

        if (!PendingOpenAfterSceneLoad && !IsBlockingScreen() && !IsSealed && !IsSolidCoverActive)
        {
            _sceneOpenCr = null;
            yield break;
        }

        Debug.LogWarning("[DebugBuilder] Iris failsafe open — GM did not clear pending in time");
        UnlockVoidGooDrive();
        HideSolidCover();
        yield return CoOpenRevealingDialogue();
        _sceneOpenCr = null;
    }

    /// <summary>
    /// Seal the iris above the dialogue canvas so garage lines paint under goo.
    /// Used by every results→skill-tree return (Trial 1, Taskmaster, Max Fuel, Init).
    /// Clears void-death solid black + lock so CoOpen can actually animate.
    /// </summary>
    public void CoverDialogueForReveal()
    {
        // Void consume leaves solidCover + voidGooLocked; without this, CoOpen early-outs
        // as "already clear" while the screen stays pure black.
        UnlockVoidGooDrive();
        HideSolidCover();
        SnapSealed(restoreDefaultSort: false);
        SetSortOrder(SortOverDialogue);
        DialogueUI.RefreshHostSortForIris();
    }

    Coroutine _expelCr;

    /// <summary>
    /// Violent shake, then a hard cut to black. The goo iris stays sealed and opens on the main menu.
    /// The current save is deleted before the load.
    /// </summary>
    public void BeginExpulsionToMainMenu(RectTransform shakeRoot, string menuSceneName = "MainMenu_Racer")
    {
        if (_expelCr != null)
            return;
        _expelCr = StartCoroutine(CoExpelToMainMenu(shakeRoot, menuSceneName));
    }

    IEnumerator CoExpelToMainMenu(RectTransform shakeRoot, string menuSceneName)
    {
        Vector2 rest = shakeRoot != null ? shakeRoot.anchoredPosition : Vector2.zero;
        CameraFollow camera = Camera.main != null ? Camera.main.GetComponent<CameraFollow>() : null;
        camera?.BeginPersistentShake(2.4f, 34, 170f);

        const float duration = 0.72f;
        float t = 0f;
        while (t < duration)
        {
            t += Time.unscaledDeltaTime;
            float amp = Mathf.Lerp(28f, 96f, Mathf.Clamp01(t / duration));
            if (shakeRoot != null)
                shakeRoot.anchoredPosition = rest + UnityEngine.Random.insideUnitCircle * amp;
            yield return null;
        }

        camera?.EndPersistentShake();

        // Cut. Do not animate the iris closed.
        SnapSealed(restoreDefaultSort: false);
        SetSortOrder(SortOverDialogue);
        PendingOpenAfterSceneLoad = true;

        NarrativeDirector.WipeProfileAfterExpulsion();
        TimeScaleHub.ForceClearAll();
        TimeScaleHub.ForceClearAllPauses();
        Time.timeScale = 1f;

        _expelCr = null;
        if (!string.IsNullOrEmpty(menuSceneName))
            SceneManager.LoadScene(menuSceneName);
    }

    /// <summary>Open the hole onto whatever is under the sealed goo (skill tree + dialogue), then restore default sort.</summary>
    public IEnumerator CoOpenRevealingDialogue()
    {
        // Always start from a visible sealed slime so the open reads as a goo iris, not a hard cut.
        UnlockVoidGooDrive();
        HideSolidCover();
        SnapSealed(restoreDefaultSort: false);
        SetSortOrder(SortOverDialogue);
        DialogueUI.RefreshHostSortForIris();
        yield return null;
        yield return CoOpen(restoreDefaultSort: false);
        // Never SnapOpenHidden here — that was the abrupt cut when an open was interrupted.
        if (IsSealed || IsVisuallyActive || IsSolidCoverActive)
        {
            _sealed = false;
            _busy = false;
            HideSolidCover();
            SetVisible(false);
            ClearPendingOpenAfterSceneLoad("CoOpenRevealingDialogue soft clear");
        }
        RestoreDefaultSortOrder();
        DialogueUI.RefreshHostSortForIris();
    }

    /// <summary>True when the iris is covering the screen (sealed black or mid-transition visible).</summary>
    public bool IsBlockingScreen()
    {
        return (_sealed || _busy) && IsVisible();
    }

    private void Update()
    {
        if (!_holdAnim || _busy || !IsVisible())
            return;
        float dt = Time.unscaledDeltaTime;
        if (dt <= 0f) dt = 1f / 60f;
        TickAnim(dt);
    }

    /// <summary>
    /// Drop or raise canvas relative to other overlay UI.
    /// Controls overlay sits below the default order so goo covers the text as the iris closes.
    /// </summary>
    public void SetSortOrder(int order)
    {
        if (_canvas == null)
            return;
        _canvas.overrideSorting = true;
        _canvas.sortingOrder = order;
    }

    public void RestoreDefaultSortOrder()
    {
        SetSortOrder(CanvasSortOrder);
    }

    private void BuildHierarchy()
    {
        _canvas = gameObject.GetComponent<Canvas>();
        if (_canvas == null)
            _canvas = gameObject.AddComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = CanvasSortOrder;
        _canvas.overrideSorting = true;
        _canvas.pixelPerfect = false;
        _canvas.additionalShaderChannels =
            AdditionalCanvasShaderChannels.TexCoord1 |
            AdditionalCanvasShaderChannels.Normal |
            AdditionalCanvasShaderChannels.Tangent;

        var scaler = GetComponent<CanvasScaler>();
        if (scaler == null)
            scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;

        if (GetComponent<GraphicRaycaster>() == null)
            gameObject.AddComponent<GraphicRaycaster>().enabled = false;

        Transform existing = transform.Find("Iris");
        GameObject irisGo;
        if (existing != null)
        {
            irisGo = existing.gameObject;
            _root = existing as RectTransform;
            _image = irisGo.GetComponent<Image>();
        }
        else
        {
            irisGo = new GameObject("Iris", typeof(RectTransform));
            irisGo.transform.SetParent(transform, false);
            _root = irisGo.GetComponent<RectTransform>();
            StretchOverscan(_root);
            _image = irisGo.AddComponent<Image>();
            _image.raycastTarget = false;
            _image.preserveAspect = false;
            _image.maskable = false;
        }

        EnsureMaterialAndSprite();
        _image.sprite = _whiteSprite;
        _image.material = _mat;
        _image.color = Color.white;
        _image.type = Image.Type.Simple;
        _image.maskable = false;
        ApplyPortalMatchedGooSettings();
        SetHole(openHole);
        CacheRootRestPose();
        EnsureSolidCover();
    }

    private void EnsureMaterialAndSprite()
    {
        if (_mat == null)
        {
            // Builds strip Shader.Find-only shaders. Prefer Resources material (forces include),
            // then Always Included / Shader.Find fallback.
            Material template = Resources.Load<Material>("GooIrisClose");
            if (template != null && template.shader != null)
            {
                _mat = new Material(template);
            }
            else
            {
                Shader shader = Shader.Find("UI/GooIrisClose");
                if (shader == null)
                {
                    Debug.LogError(
                        "[GooIrisScreenTransition] Missing shader UI/GooIrisClose in this build. " +
                        "Ensure Assets/Resources/GooIrisClose.mat exists and the shader is in Always Included Shaders.");
                    return;
                }
                _mat = new Material(shader);
            }
            _mat.name = "GooIrisScreenTransition_Runtime";
            // Same runtime material path as FinishHyperTunnelVfx portal iris.
            _mat.hideFlags = HideFlags.HideAndDontSave;
        }

        if (_whiteSprite == null)
        {
            // Larger bilinear white rect — cleaner sampling than a 4x4 point sprite.
            var tex = new Texture2D(64, 64, TextureFormat.RGBA32, false, true);
            tex.name = "GooIrisWhite";
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.anisoLevel = 0;
            var fill = new Color[64 * 64];
            for (int i = 0; i < fill.Length; i++)
                fill[i] = Color.white;
            tex.SetPixels(fill);
            tex.Apply(false, false);
            _whiteSprite = Sprite.Create(tex, new Rect(0, 0, 64, 64), new Vector2(0.5f, 0.5f), 100f);
            _whiteSprite.name = "GooIrisWhiteSprite";
        }

        if (_image != null)
        {
            _image.sprite = _whiteSprite;
            _image.material = _mat;
            _image.color = Color.white;
        }
    }

    /// <summary>
    /// Force the same glorp / edge settings the portal iris uses (shader defaults, applied explicitly).
    /// </summary>
    private void ApplyPortalMatchedGooSettings()
    {
        if (_mat == null) return;
        _mat.SetColor(ColorId, Color.black);
        _mat.SetColor(RimColorId, Color.black);
        _mat.SetFloat("_RimWidth", 0f);
        _mat.SetFloat("_RimStrength", 0f);
        _mat.SetFloat("_EdgeSoftness", edgeSoftness);
        _mat.SetFloat("_WarpAmount", warpAmount);
        _mat.SetFloat("_WarpDepth", warpDepth);
        _mat.SetFloat("_NoiseScale", noiseScale);
        _mat.SetFloat("_NoiseSpeed", noiseSpeed);
        _mat.SetFloat("_DetailScale", detailScale);
        _mat.SetFloat("_DetailAmount", detailAmount);
        _mat.SetFloat("_DetailSpeed", detailSpeed);
        float aspect = Screen.height > 0 ? (float)Screen.width / Screen.height : 1.777f;
        _mat.SetFloat(AspectId, aspect);
        _mat.SetFloat(AnimTimeId, _animClock);
    }

    private void ApplyBlackColors() => ApplyPortalMatchedGooSettings();

    private void CacheRootRestPose()
    {
        if (_root == null) return;
        _rootBasePos = _root.anchoredPosition;
        _rootBaseRot = _root.localRotation;
    }

    private void ResetRumble()
    {
        if (_root == null) return;
        _root.anchoredPosition = _rootBasePos;
        _root.localRotation = _rootBaseRot;
    }

    private void ApplyCloseRumble(float progress01)
    {
        if (!closeRumble || _root == null)
            return;

        // Fade rumble out as the hole seals so a shifted/rotated quad cannot
        // uncover a strip of the game at the screen edge.
        float holeFade = Mathf.InverseLerp(0.02f, 0.18f, _currentHole);
        if (holeFade <= 0.001f)
        {
            ResetRumble();
            return;
        }

        float ramp = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(progress01)) * holeFade;
        float posStr = rumblePosPeak * ramp;
        float rotStr = rumbleRotPeak * ramp;
        float t = Time.unscaledTime * rumbleSpeed;
        float seed = _rumbleSeed;
        float x = (Mathf.PerlinNoise(seed, t) * 2f - 1f) * posStr;
        float y = (Mathf.PerlinNoise(seed + 19.7f, t) * 2f - 1f) * posStr;
        float fast = Time.unscaledTime * rumbleSpeed * 2.4f;
        x += Mathf.Sin(fast + seed) * posStr * 0.35f;
        y += Mathf.Cos(fast * 1.13f + seed) * posStr * 0.35f;
        float rot = (Mathf.PerlinNoise(seed + 41f, t * 0.85f) * 2f - 1f) * rotStr;
        _root.anchoredPosition = _rootBasePos + new Vector2(x, y);
        _root.localRotation = _rootBaseRot * Quaternion.Euler(0f, 0f, rot);
    }

    private void PrepareForTransition()
    {
        EnsureMaterialAndSprite();
        StretchOverscan(_root);
        CacheRootRestPose();
        ResetRumble();
        ApplyPortalMatchedGooSettings();
        if (_image != null)
        {
            _image.material = _mat;
            _image.sprite = _whiteSprite;
            _image.color = Color.white;
            _image.SetAllDirty();
        }
        _rumbleSeed = UnityEngine.Random.value * 1000f;
        SetHoleCenter(new Vector2(0.5f, 0.5f));
    }

    private void StretchOverscan(RectTransform rt)
    {
        if (rt == null)
            return;

        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        float pad = Mathf.Max(220f, overscanPixels);
        rt.offsetMin = new Vector2(-pad, -pad);
        rt.offsetMax = new Vector2(pad, pad);
        rt.localScale = Vector3.one * Mathf.Max(1.18f, overscanScale);
        rt.localRotation = Quaternion.identity;
    }

    private void SetVisible(bool on)
    {
        if (_image != null)
            _image.enabled = on;
        if (_canvas != null)
            _canvas.enabled = on || _solidCoverActive;
    }

    private bool IsVisible()
    {
        return _canvas != null && _canvas.enabled && _image != null && _image.enabled;
    }

    private void SetHole(float hole)
    {
        _currentHole = hole;
        if (_mat == null) return;
        float aspect = Screen.height > 0 ? (float)Screen.width / Screen.height : 1.777f;
        _mat.SetFloat(AspectId, aspect);
        _mat.SetFloat(HoleId, hole);
        if (_image != null)
        {
            _image.material = _mat;
            _image.SetAllDirty();
        }
    }

    private void SetHoleCenter(Vector2 uv01)
    {
        if (_mat == null)
            return;
        _mat.SetVector(HoleCenterId, new Vector4(uv01.x, uv01.y, 0f, 0f));
        if (_image != null)
            _image.SetAllDirty();
    }

    private Vector2 ViewportToIrisUV(Vector2 viewport01)
    {
        if (_root == null || _canvas == null)
            return viewport01;

        var screen = new Vector2(viewport01.x * Screen.width, viewport01.y * Screen.height);
        Camera eventCam = _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_root, screen, eventCam, out Vector2 local))
            return viewport01;

        Rect r = _root.rect;
        float w = Mathf.Max(1e-4f, r.width);
        float h = Mathf.Max(1e-4f, r.height);
        return new Vector2((local.x - r.xMin) / w, (local.y - r.yMin) / h);
    }

    private void TickAnim(float dt)
    {
        _animClock += dt * 1.35f;
        if (_mat != null)
            _mat.SetFloat(AnimTimeId, _animClock);
        if (_image != null)
            _image.SetAllDirty();
    }

    private void StopActiveTracked()
    {
        if (_activeCr != null)
        {
            StopCoroutine(_activeCr);
            _activeCr = null;
        }
    }

    public IEnumerator CoClose(float duration = -1f, bool restoreDefaultSort = true)
    {
        EnsureMaterialAndSprite();
        if (_mat == null) yield break;

        // Sealed + visible black — nothing to do.
        // Sealed + hidden (HideVisualKeepSealed leftover) must NOT early-out; caller should
        // have used EnsureReadyToCloseOverScreen, but recover here too.
        if (_sealed && !_busy && IsVisible())
            yield break;

        if (_sealed && !_busy && !IsVisible())
        {
            _sealed = false;
            _currentHole = Mathf.Clamp(closeStartHole, 0.85f, 1.35f);
        }

        // Wait for an in-flight open to finish before closing again.
        while (_busy)
            yield return null;

        if (_sealed && IsVisible())
            yield break;

        _busy = true;
        _holdAnim = false;
        float dur = duration > 0f ? duration : closeSeconds;
        dur = Mathf.Max(0.05f, dur);

        // Skip when caller already raised sort above dialogue / overlays for this close.
        if (restoreDefaultSort)
            RestoreDefaultSortOrder();
        bool wasVisible = IsVisible();
        float edge = Mathf.Clamp(closeStartHole, 0.85f, 1.35f);
        float start = (wasVisible && _currentHole < edge - 0.01f)
            ? _currentHole
            : edge;

        PrepareForTransition();
        SetVisible(true);
        SetHole(start);
        _sealed = false;
        PlayGooStart();

        // Only skip the close anim when the hole is already gone.
        if (start <= 0.02f)
        {
            SetHole(-0.04f);
            ResetRumble();
            _sealed = true;
            _busy = false;
            yield break;
        }

        // Caller-supplied duration is the full close they asked to wait on.
        // Default close may shorten when already partway in.
        if (duration <= 0f)
        {
            float span = Mathf.Max(0.05f, edge + 0.04f);
            float remaining = Mathf.Clamp01((start + 0.04f) / span);
            dur *= Mathf.Lerp(0.45f, 1f, remaining);
            dur = Mathf.Max(0.32f, dur);
        }
        else
        {
            dur = Mathf.Max(dur, closeSeconds);
        }

        float t0 = Time.unscaledTime;
        float t1 = t0 + dur;
        while (Time.unscaledTime < t1)
        {
            float linear = Mathf.Clamp01(Mathf.InverseLerp(t0, t1, Time.unscaledTime));
            float u = Mathf.SmoothStep(0f, 1f, linear);
            SetHole(Mathf.Lerp(start, -0.04f, u));
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0f) dt = 1f / 60f;
            TickAnim(dt);
            ApplyCloseRumble(u);
            yield return null;
        }

        SetHole(-0.04f);
        ResetRumble();
        HideSolidCover();
        _sealed = true;
        _busy = false;
    }

    /// <summary>
    /// Creep goo inward from the edges and hold at <paramref name="targetHole"/> (living goo).
    /// Used by the first-run controls overlay (~0.5 = half covered).
    /// </summary>
    public IEnumerator CoCloseToHoleAndHold(float targetHole = -1f, float duration = -1f)
    {
        EnsureMaterialAndSprite();
        if (_mat == null) yield break;

        while (_busy)
            yield return null;

        float end = targetHole > 0f ? targetHole : controlsHoldHole;
        end = Mathf.Clamp(end, 0.05f, 1.2f);
        float dur = duration > 0f ? duration : controlsCreepSeconds;
        dur = Mathf.Max(0.05f, dur);

        _busy = true;
        _holdAnim = false;
        _sealed = false;

        bool wasVisible = IsVisible();
        float edge = Mathf.Clamp(closeStartHole, 0.85f, 1.35f);
        float start = (wasVisible && _currentHole > 0.05f) ? _currentHole : edge;

        PrepareForTransition();
        SetVisible(true);
        SetHole(start);
        PlayGooStart();

        float t0 = Time.unscaledTime;
        float t1 = t0 + dur;
        while (Time.unscaledTime < t1)
        {
            float linear = Mathf.Clamp01(Mathf.InverseLerp(t0, t1, Time.unscaledTime));
            float u = Mathf.SmoothStep(0f, 1f, linear);
            SetHole(Mathf.Lerp(start, end, u));
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0f) dt = 1f / 60f;
            TickAnim(dt);
            ApplyCloseRumble(u * 0.45f);
            yield return null;
        }

        SetHole(end);
        ResetRumble();
        _busy = false;
        _holdAnim = true;
    }

    public Coroutine BeginCloseToHoleAndHold(float targetHole = -1f, float duration = -1f)
    {
        if (_activeCr != null)
            StopCoroutine(_activeCr);
        _activeCr = StartCoroutine(CoCloseToHoleTracked(targetHole, duration));
        return _activeCr;
    }

    private IEnumerator CoCloseToHoleTracked(float targetHole, float duration)
    {
        yield return CoCloseToHoleAndHold(targetHole, duration);
        _activeCr = null;
    }

    public IEnumerator CoOpen(float duration = -1f, bool restoreDefaultSort = true)
    {
        EnsureMaterialAndSprite();
        if (_mat == null)
        {
            // Never leave the player on permanent black if the shader failed.
            SnapOpenHidden();
            yield break;
        }

        // Void-death solid plate: treat as sealed so we always play the goo open instead of
        // early-outing while the screen stays black.
        if (_solidCoverActive || PendingOpenAfterSceneLoad)
        {
            UnlockVoidGooDrive();
            HideSolidCover();
            if (!IsVisible() || !_sealed)
            {
                PrepareForTransition();
                SetHole(-0.04f);
                _sealed = true;
                SetVisible(true);
            }
        }

        // Already open/hidden — nothing to do (unless a pending scene open still needs reveal).
        if (!_sealed && !IsVisible() && !PendingOpenAfterSceneLoad)
        {
            ClearPendingOpenAfterSceneLoad("CoOpen already clear");
            StopGooPersist();
            yield break;
        }

        // Wait briefly for an in-flight transition; never hang forever across LoadScene.
        float busyWaitUntil = Time.unscaledTime + 0.75f;
        while (_busy && Time.unscaledTime < busyWaitUntil)
            yield return null;
        _busy = false;

        if (!_sealed && !IsVisible() && !PendingOpenAfterSceneLoad)
        {
            ClearPendingOpenAfterSceneLoad("CoOpen already clear after busy wait");
            StopGooPersist();
            yield break;
        }

        _busy = true;
        _holdAnim = false;
        float dur = duration > 0f ? duration : openSeconds;
        dur = Mathf.Max(0.05f, dur);

        PrepareForTransition();
        // Garage/init: keep goo above the box for the whole hole animation.
        // Restoring DefaultSort here while dialogue is at DialogueSort draws the box on top of slime.
        if (ShouldCoverDialogue() || !restoreDefaultSort)
            SetSortOrder(SortOverDialogue);
        else
            RestoreDefaultSortOrder();
        UnlockVoidGooDrive();
        HideSolidCover();
        SetVisible(true);
        SetHole(0f);
        _sealed = true;
        PlayGooFinish();
        FadeOutGooPersist(dur);
        DialogueUI.RefreshHostSortForIris();

        // End at visual clear (≈ closeStartHole). Do NOT lerp past into overscan
        // overbite — that reads as "already open" while still blocking Day/TV intro.
        float end = Mathf.Clamp(openHole, 0.85f, 1.35f);
        float t0 = Time.unscaledTime;
        float t1 = t0 + dur;
        while (Time.unscaledTime < t1)
        {
            float linear = Mathf.Clamp01(Mathf.InverseLerp(t0, t1, Time.unscaledTime));
            float u = Mathf.SmoothStep(0f, 1f, linear);
            float hole = Mathf.Lerp(0f, end, u);
            SetHole(hole);
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0f) dt = 1f / 60f;
            TickAnim(dt);
            ApplyCloseRumble(1f - u);

            // Screen is clear — cut the leftover ease so intro can start now.
            if (hole >= end - 0.001f)
                break;

            yield return null;
        }

        ResetRumble();
        _sealed = false;
        _holdAnim = false;
        SetVisible(false);
        ClearPendingOpenAfterSceneLoad("CoOpen animation finished");
        _busy = false;
        DialogueUI.RefreshHostSortForIris();
    }

    /// <summary>Close to black and stay sealed until <see cref="CoOpen"/>.</summary>
    public IEnumerator CoCloseAndHold(float duration = -1f, bool restoreDefaultSort = true)
    {
        yield return CoClose(duration, restoreDefaultSort);
        _sealed = true;
        SetVisible(true);
        SetHole(-0.04f);
        ResetRumble();
    }

    /// <summary>Run a full goo close and do not continue until the iris is sealed over the screen.</summary>
    public IEnumerator CoCloseFully(float duration = -1f, bool restoreDefaultSort = true)
    {
        float dur = duration > 0f ? duration : closeSeconds;
        _sealed = false;
        yield return CoCloseAndHold(dur, restoreDefaultSort);
        SetHole(-0.04f);
        SetVisible(true);
        _sealed = true;
        _busy = true;
        ResetRumble();

        // One extra beat so the last of the hole is actually gone before callers continue.
        float holdUntil = Time.unscaledTime + 0.12f;
        while (Time.unscaledTime < holdUntil)
        {
            SetHole(-0.04f);
            SetVisible(true);
            _sealed = true;
            yield return null;
        }
        _busy = false;
    }

    /// <summary>Close → mid action → open.</summary>
    public IEnumerator CoTransition(Action midBlack, float closeDur = -1f, float openDur = -1f)
    {
        yield return CoCloseAndHold(closeDur);
        try
        {
            midBlack?.Invoke();
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
        yield return null;
        yield return CoOpen(openDur);
    }

    public void SnapSealed(bool restoreDefaultSort = true)
    {
        StopActiveTracked();
        UnlockVoidGooDrive();
        PrepareForTransition();
        SetHole(-0.04f);
        _sealed = true;
        _busy = false;
        _holdAnim = false;
        if (restoreDefaultSort)
            RestoreDefaultSortOrder();
        SetVisible(true);
        ResetRumble();
        HideSolidCover();
        StartGooPersist();
    }

    /// <summary>
    /// Stay logically sealed (no re-close) but hide the iris so underlying UI
    /// (e.g. loading overlay) can show after a full engulf.
    /// </summary>
    public void HideVisualKeepSealed()
    {
        if (!_sealed)
            SnapSealed();
        _holdAnim = false;
        ResetRumble();
        SetVisible(false);
        // Loading UI replaces the iris visual, but the screen is still fully "goo covered".
        StartGooPersist();
    }

    public void SnapOpenHidden()
    {
        StopActiveTracked();
        SetHole(openHole);
        _sealed = false;
        _busy = false;
        _holdAnim = false;
        RestoreDefaultSortOrder();
        ResetRumble();
        StopGooPersist();
        HideSolidCover();
        _voidCreepDriving = false;
        UnlockVoidGooDrive();
        SetVisible(false);
        ClearPendingOpenAfterSceneLoad("SnapOpenHidden");
    }

    /// <summary>Fire-and-forget close+hold on this component.</summary>
    public Coroutine BeginCloseAndHold(float duration = -1f)
    {
        if (_activeCr != null)
            StopCoroutine(_activeCr);
        _activeCr = StartCoroutine(CoCloseAndHoldTracked(duration));
        return _activeCr;
    }

    private IEnumerator CoCloseAndHoldTracked(float duration)
    {
        yield return CoCloseAndHold(duration);
        _activeCr = null;
    }

    public Coroutine BeginOpen(float duration = -1f)
    {
        if (_activeCr != null)
            StopCoroutine(_activeCr);
        _activeCr = StartCoroutine(CoOpenTracked(duration));
        return _activeCr;
    }

    private IEnumerator CoOpenTracked(float duration)
    {
        yield return CoOpen(duration);
        _activeCr = null;
    }

    private static EventReference GooEvent(Func<RacingUISoundManager, EventReference> pick)
    {
        var sfx = RacingUISoundManager.Get();
        return sfx != null ? pick(sfx) : default;
    }

    private void PlayGooStart()
    {
        RacingUISoundManager.Get()?.PlayGooStart();
        StartGooPersist();
    }

    private static void PlayGooFinish()
    {
        RacingUISoundManager.Get()?.PlayGooFinish();
    }

    private void StartGooPersist()
    {
        EventReference evt = GooEvent(s => s.GooPersistEvent);
        if (evt.IsNull) return;

        if (_persistFadeCr != null)
        {
            StopCoroutine(_persistFadeCr);
            _persistFadeCr = null;
        }

        if (_persistInstance.isValid())
        {
            _persistInstance.getPlaybackState(out PLAYBACK_STATE state);
            if (state != PLAYBACK_STATE.STOPPED)
            {
                _persistInstance.setVolume(1f);
                return;
            }
            _persistInstance.release();
            _persistInstance.clearHandle();
        }

        try
        {
            _persistInstance = RuntimeManager.CreateInstance(evt);
            _persistInstance.setVolume(1f);
            _persistInstance.start();
        }
        catch (EventNotFoundException)
        {
        }
    }

    private void FadeOutGooPersist(float duration)
    {
        if (!_persistInstance.isValid()) return;
        if (_persistFadeCr != null)
            StopCoroutine(_persistFadeCr);
        _persistFadeCr = StartCoroutine(CoFadeOutGooPersist(duration));
    }

    private IEnumerator CoFadeOutGooPersist(float duration)
    {
        float dur = Mathf.Max(0.05f, duration);
        float t = 0f;
        while (t < dur && _persistInstance.isValid())
        {
            t += Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / dur));
            _persistInstance.setVolume(1f - u);
            yield return null;
        }

        if (_persistInstance.isValid())
        {
            _persistInstance.stop(FMOD.Studio.STOP_MODE.ALLOWFADEOUT);
            _persistInstance.release();
            _persistInstance.clearHandle();
        }
        _persistFadeCr = null;
    }

    private void StopGooPersist()
    {
        if (_persistFadeCr != null)
        {
            StopCoroutine(_persistFadeCr);
            _persistFadeCr = null;
        }

        if (!_persistInstance.isValid()) return;
        _persistInstance.stop(FMOD.Studio.STOP_MODE.ALLOWFADEOUT);
        _persistInstance.release();
        _persistInstance.clearHandle();
    }
}
