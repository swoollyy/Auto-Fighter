using System;
using System.Collections.Generic;
using FMOD.Studio;
using FMODUnity;
using UnityEngine;
using UnityEngine.SceneManagement;
    
/// <summary>
/// Spline-locked death wall that never outruns the player. Drive faster and it falls
/// back to <see cref="followOffset"/>; stay slow or crashed and it closes in.
/// Grass adds an extra chase multiplier so going off-road is punished.
/// Visual is the same SDF slime as the dialogue goo: one mass whose islands form and rejoin.
/// </summary>
public class RacingVoidWall : MonoBehaviour
{
    public static RacingVoidWall Instance { get; private set; }

    /// <summary>True when created by <see cref="EnsureExists"/> with no scene wall — prefer authored walls over these.</summary>
    private bool _runtimeCreated;
    /// <summary>True after Bind/ForceShowNow until win dismiss / scene clear — LateUpdate must not hide the wall.</summary>
    private bool _boundForRun;
    private float _nextHideLogAt;
    private float _nextChaseLogAt;
        
    [Header("Follow (along track)")]
    [Tooltip("Furthest the wall is allowed behind the player along the road. Shortcuts can exceed this; the wall will not teleport.")]
    [SerializeField, Min(5f)] private float followOffset = 14f;
    [Tooltip("Wall does not arm (or kill) until the player has traveled this far.")]
    [SerializeField, Min(0f)] private float armAfterMeters = 0f;
    [Tooltip("Die this far behind the visible front skin. Keep small so the trigger matches what you see.")]
    [SerializeField, Min(0f)] private float killPenetration = 0.6f;
    [Tooltip("Obstacles and scenery despawn this far behind the visible front so they stay visible until swallowed.")]
    [SerializeField, Min(0.5f)] private float objectCullPenetration = 3.8f;
    [Tooltip("World slack when deciding if a later stretch (the road after a hairpin) is as close as the old leg.")]
    [SerializeField, Min(4f)] private float hairpinProjectSlack = 14f;
    [Tooltip("Along-track jump that counts as 'the other road', not the next few meters of the same straight.")]
    [SerializeField, Min(4f)] private float shortcutMinAlongJump = 10f;

    [Header("Chase")]
    [Tooltip("At max follow offset, wall speed as a multiple of the player's speed. Strictly below 1 so a moving car stays ahead.")]
    [SerializeField, Range(0.2f, 0.999f)] private float chaseSpeedMulAtMaxOffset = 0.985f;
    [Tooltip("When the wall is almost on the car. Below 1 lets you outrun it back toward max offset.")]
    [SerializeField, Range(0.2f, 0.999f)] private float chaseSpeedMulWhenClose = 0.97f;
    [Tooltip("At max offset while crashed / recovering. Strictly below 1.")]
    [SerializeField, Range(0.2f, 0.999f)] private float crashChaseSpeedMulAtMaxOffset = .95f;
    [Tooltip("When close while crashed / recovering.")]
    [SerializeField, Range(0.2f, 0.999f)] private float crashChaseSpeedMulWhenClose = 0.85f;
    [Tooltip("Raises the absolute catch-up floor while on grass. The wall still stays under a moving car.")]
    [SerializeField, Min(1f)] private float grassChaseSpeedMul = 3.5f;
    [Tooltip("Raises the absolute catch-up floor while the car is still slowed from a drive-through hit.")]
    [SerializeField, Min(1f)] private float softCrashChaseSpeedMul = 2f;
    [Tooltip("Raises the absolute catch-up floor while the tank is empty. The wall still stays under a moving car.")]
    [SerializeField, Min(1f)] private float outOfFuelChaseSpeedMul = 2.5f;
    [Tooltip("Minimum close speed (m/s) at max offset while the car is slow or stopped.")]
    [SerializeField, Min(0.1f)] private float catchupAtMaxOffset = 11f;
    [Tooltip("Minimum close speed (m/s) when the wall is already near the car.")]
    [SerializeField, Min(0.1f)] private float catchupWhenClose = 7.5f;
    [Tooltip("Minimum close speed (m/s) at max offset while crashed / recovering.")]
    [SerializeField, Min(0.1f)] private float crashCatchupAtMaxOffset = 5f;
    [Tooltip("Minimum close speed (m/s) when close while crashed / recovering.")]
    [SerializeField, Min(0.1f)] private float crashCatchupWhenClose = 3f;
    [Tooltip("Along-track speed (m/s) used when a run ends and the wall rushes the car.")]
    [SerializeField, Min(5f)] private float runEndSurgeSpeed = 7f;
    [Tooltip("Always this much faster than the car during a run-end surge, so a moving wreck still gets caught.")]
    [SerializeField, Min(0f)] private float runEndSurgeLeadOverPlayer = 4f;
        
    [Header("Look / Hear")]
    [Tooltip("Fallback along-track gap (m) for screen goo / iris only when CameraFollow is missing. Live trigger is CameraFollow.VoidWallIrisArm01 (lead before chase-cam zoom).")]
    [SerializeField, Min(1f)] private float screenGooStartGap = 10f;
    [Tooltip("CameraFollow iris-arm (0–1) that starts screen goo. Uses voidWallIrisLeadMeters so goo begins before the cam zooms.")]
    [SerializeField, Range(0.005f, 0.2f)] private float screenGooCameraPullArm = 0.01f;
    [Tooltip("Along-track meters behind the car before the void loop may start. Independent of screen goo. A few meters of off-center catch-up stays silent.")]
    [SerializeField, Min(2f)] private float audioStartGap = 9.5f;
    [Tooltip("Extra meters the gap must open before the loop stops, so riding the edge of the start gap does not retrigger it every steer.")]
    [SerializeField, Min(0.25f)] private float audioReleasePadding = 1.25f;
    [Tooltip("Intensity and Proximity when the loop first becomes audible. 0 = silent at the start gap, then both rise to 1 as the wall reaches the car.")]
    [SerializeField, Range(0f, 1f)] private float audioProximityAtMaxOffset = 0f;
    [Tooltip("Along-track distance where goo is inaudible when looking at the void.")]
    [SerializeField, Min(5f)] private float hearRange = 75f;
    [Tooltip("FMOD Look when the camera is aimed sideways. 0 is down the track, 1 is straight at the wall. Loudness follows distance; this only drives Look.")]
    [SerializeField, Range(0f, 1f)] private float sidewaysLookVolume = 0.36f;
    [Tooltip("If on, the wall/particles hide when looking down the track. Off keeps the void visible from any facing.")]
    [SerializeField] private bool hideWhenFacingForward = false;
    [Tooltip("Wall/particles hide when the camera is within this many degrees of looking down the track. Sideways and looking back stay visible.")]
    [SerializeField, Range(5f, 80f)] private float visualHideWithinForwardDegrees = 30f;
    [Tooltip("Fade from hidden to fully visible over this many extra degrees past the hide cone.")]
    [SerializeField, Range(1f, 40f)] private float visualHideFadeDegrees = 12f;
    [SerializeField, Min(0.1f)] private float visualLookFadeSpeed = 5.5f;
    [Tooltip("Start fading the wall/tunnel when the camera is this close (meters). Prevents a hard near-plane cut.")]
    [SerializeField, Min(1f)] private float cameraFadeStart = 7.5f;
    [Tooltip("Fully faded out by this camera distance.")]
    [SerializeField, Min(0.2f)] private float cameraFadeEnd = 1.35f;
    [Tooltip("How quickly the camera-near fade eases. Higher is faster.")]
    [SerializeField, Min(0.2f)] private float cameraFadeSpeed = 2.6f;
    
    [Header("Visual")]
    [SerializeField] private Color wallColor = new Color(0.012f, 0.012f, 0.012f, 1f);
    [SerializeField, Min(4f)] private float wallHeight = 16f;
    [SerializeField, Min(1f)] private float wallWidthMultiplier = 9f;
    [Tooltip("How far the solid void extends backward from the slime front.")]
    [SerializeField, Min(0.5f)] private float wallThickness = 7.71f;
    [SerializeField, Min(80f)] private float minCameraFarClip = 250f;
    [Tooltip("How far in front of the wall the road/air fade to black (tunnel mouth).")]
    [SerializeField, Min(.1f)] private float tunnelFadeLength = 14f;
    [SerializeField, Range(0.2f, 5f)] private float tunnelFadeDensity = 3.4f;
    [SerializeField, Range(0.4f, 3.5f)] private float tunnelFadePower = 1.35f;
    [SerializeField] private Color tunnelFadeColor = new Color(0.035f, 0.035f, 0.04f, 1f);
    [SerializeField, Range(0.05f, 1f)] private float tunnelFadeOpacity = 1f;
    [Tooltip("Looping particle prefab parented to the goo display.")]
    [SerializeField] private GameObject voidParticlePrefab;

    [Header("Goo Look (matched to UI/GooSlimePanel)")]
    [SerializeField, Range(0.001f, 0.12f)] private float edgeSoftness = 0.0938f;
    [SerializeField, Range(0f, 0.55f)] private float warpAmount = 0.087f;
    [SerializeField, Range(0.02f, 1.2f)] private float warpDepth = 0.431f;
    [SerializeField, Range(0.5f, 24f)] private float noiseScale = 1.2f;
    [SerializeField, Range(0f, 6f)] private float noiseSpeed = 0f;
    [SerializeField, Range(1f, 32f)] private float detailScale = 9.1f;
    [SerializeField, Range(0f, 0.35f)] private float detailAmount = 0.186f;
    [SerializeField, Range(0f, 8f)] private float detailSpeed = 0f;
    [SerializeField, Range(0.02f, 0.8f)] private float cornerRadius = 0.29f;
    [SerializeField, Range(0f, 0.45f)] private float inset = 0.16f;
    [Tooltip("How large the see-through tunnel is around the car, as a multiple of the body radius. Bigger shows more track and scenery.")]
    [SerializeField, Range(0.8f, 8f)] private float carSeeThroughScale = 4.6f;
    [Tooltip("Optional extra shift from the car body center. Leave at 0 to sit on the mesh.")]
    [SerializeField] private Vector3 carSeeThroughOffset = Vector3.zero;
    [Tooltip("How quickly the car hole fades in and out. Higher is faster. ~2.5 is about 0.4s.")]
    [SerializeField, Min(0.2f)] private float carSeeThroughFadeSpeed = 2.4f;

    [Header("FMOD")]
    [Tooltip("Looping dread event. Leave empty to reuse event:/Goo Persist.")]
    [SerializeField] private EventReference voidPersistEvent;
    [Tooltip("FMOD parameter names. Create these on the event in Studio for layers/filters; code still drives volume if they are missing.")]
    [SerializeField] private string intensityParam = "Intensity";
    [SerializeField] private string proximityParam = "Proximity";
    [SerializeField] private string lookParam = "Look";

    private static readonly int AnimTimeId = Shader.PropertyToID("_AnimTime");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int RimColorId = Shader.PropertyToID("_RimColor");
    private static readonly int DensityId = Shader.PropertyToID("_Density");
    private static readonly int FadePowerId = Shader.PropertyToID("_FadePower");
    private static readonly int EdgeSoftId = Shader.PropertyToID("_EdgeSoft");
    private static readonly int MaxAlphaId = Shader.PropertyToID("_MaxAlpha");
    private static readonly int LookAlphaId = Shader.PropertyToID("_LookAlpha");
    private static readonly int VoidCarWorldId = Shader.PropertyToID("_VoidCarWorld");
    private static readonly int VoidCarFeatherId = Shader.PropertyToID("_VoidCarFeather");
    private static readonly int VoidCamFadeStartId = Shader.PropertyToID("_VoidCamFadeStart");
    private static readonly int VoidCamFadeEndId = Shader.PropertyToID("_VoidCamFadeEnd");

    private ProceduralTrackGenerator _generator;
    private TrackDistanceMeter _meter;
    private Transform _car;
    private Transform _look;
    private Transform _carVisual;
    private Renderer[] _carVisualRenderers;
    private CarController _carController;
    private Rigidbody _carRb;
    private float _stablePlayerAlong;
    private bool _stableAlongInited;
    private float _playerPlanarDist = float.PositiveInfinity;
    private float _smoothedGrassChaseMul = 1f;

    private readonly List<Vector3> _path = new List<Vector3>(256);
    private float[] _cumLengths;
    private float _totalLength;
    private float _maxForwardAlong;
    private float _voidAlong;
    private float _prevPlayerAlong;
    private float _playerAlongSpeed;
    private bool _alongSpeedInited;
    private bool _armed;
    private bool _killed;
    private bool _runEndSurging;
    private bool _dismissedForWin;

    private Transform _visualRoot;
    private Vector3 _smoothedVisualPos;
    private Quaternion _smoothedVisualRot = Quaternion.identity;
    private bool _visualPoseInited;
    private Transform _wallBody;
    private Transform _fadeBody;
    private Transform _voidParticlesRoot;
    private ParticleSystem _voidParticles;
    private ParticleSystemRenderer _voidParticleRenderer;
    private ParticleSystem.Particle[] _particleScratch;
    private Color _particleBaseColor = Color.white;
    private Material _slimeMat;
    private Material _fadeMat;
    private Renderer _wallRenderer;
    private Renderer _fadeRenderer;
    private VintageTVController _tv;
    private ForcefieldPostFXController[] _postFx;
    private Camera _gameCam;
    private float _originalFarClip = -1f;
    private float _animClock;
    private float _visualLook;
    private float _cameraFade = 1f;
    private Vector3 _smoothedCarWorld;
    private float _smoothedCarRad;
    private float _carHoleMix;
    private bool _carVpInited;

    private EventInstance _persist;
    private bool _persistStarted;

    /// <summary>Along-track distance of the kill plane, slightly behind the visible goo front.</summary>
    public float DeathAlongTrack => _voidAlong - killPenetration;

    /// <summary>Along-track despawn line for world objects, deeper in the goo than the front skin.</summary>
    public float ObjectCullAlongTrack =>
        _voidAlong - Mathf.Max(killPenetration, objectCullPenetration);

    public bool IsCullArmed => _armed;
    public bool HasConsumedPlayer => _killed;
    /// <summary>True after Bind/ForceShowNow for the current run.</summary>
    public bool IsBoundForRun => _boundForRun;
    /// <summary>True when the slime visual root is active in the hierarchy.</summary>
    public bool IsChaseVisualActive =>
        _visualRoot != null && _visualRoot.gameObject.activeInHierarchy
        && _wallRenderer != null && _wallRenderer.enabled && !_wallRenderer.forceRenderingOff;

    /// <summary>
    /// Player-facing side of the visible wall. <paramref name="forward"/> points toward the car.
    /// </summary>
    public bool TryGetCameraStopPlane(out Vector3 origin, out Vector3 forward)
    {
        origin = default;
        forward = Vector3.forward;
        if (!_armed || _visualRoot == null || !_visualRoot.gameObject.activeInHierarchy)
            return false;

        forward = _visualRoot.forward;
        if (forward.sqrMagnitude < 1e-6f)
            return false;

        forward.Normalize();
        origin = _visualRoot.position + forward * PlayerFacingSkinOffset();
        return true;
    }

    /// <summary>
    /// Distance from the visual root to the player-facing goo surface.
    /// The root sits inside the volume, so a plane on the root puts the camera in the wall.
    /// </summary>
    private float PlayerFacingSkinOffset()
    {
        float thickness = Mathf.Max(3f, wallThickness);
        const float boundsPad = 1.45f;
        return thickness * 0.5f * Mathf.Max(0f, boundsPad - 1f);
    }
    public bool IsRunEndSurging => _runEndSurging;
    public Transform PlayerTransform => _car;

    public bool TryGetPlayerAlong(out float along)
    {
        along = 0f;
        if (_meter != null)
        {
            along = _meter.DistanceAlongTrack;
            return true;
        }

        if (_car != null)
            return TryProjectAlongTrack(_car.position, out along);
        return false;
    }

    public static bool TryGetDeathAlong(out float deathAlong)
    {
        deathAlong = 0f;
        var wall = Instance;
        if (wall == null || !wall._armed)
            return false;

        deathAlong = wall.ObjectCullAlongTrack;
        return true;
    }

    /// <summary>Projects a world position onto the track and reports along-track meters.</summary>
    public bool TryProjectAlongTrack(Vector3 worldPos, out float along)
    {
        along = 0f;
        if (_path.Count < 2)
            RebuildPath();
        return TrackPathSampling.ProjectWorldPosition(_path, _cumLengths, _totalLength, worldPos, out along, out _);
    }

    public static RacingVoidWall EnsureExists()
    {
        // MUST live in the active gameplay scene. A DontDestroyOnLoad wall can ForceShowNow
        // (renderer=true) and still never draw — URP cameras often only composite the loaded
        // racing scene, which is why later runs logged OK but showed no chase wall.
        DestroyDdolOrphans();

        if (Instance != null
            && Instance.gameObject.scene.IsValid()
            && Instance.gameObject.scene == SceneManager.GetActiveScene())
        {
            if (!Instance.gameObject.activeSelf)
                Instance.gameObject.SetActive(true);
            Instance.enabled = true;
            return Instance;
        }

        if (Instance != null)
        {
            Destroy(Instance.gameObject);
            Instance = null;
        }

        var existing = FindObjectOfType<RacingVoidWall>(true);
        if (existing != null
            && existing.gameObject.scene.IsValid()
            && existing.gameObject.scene == SceneManager.GetActiveScene())
        {
            Instance = existing;
            if (!existing.gameObject.activeSelf)
                existing.gameObject.SetActive(true);
            existing.enabled = true;
            Debug.Log($"[DebugBuilder] RacingVoidWall EnsureExists using scene wall '{existing.name}'");
            return existing;
        }

        var go = new GameObject("RacingVoidWall");
        var created = go.AddComponent<RacingVoidWall>();
        created._runtimeCreated = true;
        Debug.Log(
            $"[DebugBuilder] RacingVoidWall EnsureExists created in-scene wall " +
            $"scene={SceneManager.GetActiveScene().name}");
        return created;
    }

    private static void DestroyDdolOrphans()
    {
        var all = FindObjectsOfType<RacingVoidWall>(true);
        for (int i = 0; i < all.Length; i++)
        {
            var w = all[i];
            if (w == null)
                continue;
            // DDOL scene name is "DontDestroyOnLoad"; also drop walls from unloaded scenes.
            if (!w.gameObject.scene.IsValid()
                || w.gameObject.scene.name == "DontDestroyOnLoad")
            {
                Debug.Log("[DebugBuilder] RacingVoidWall destroying DDOL/orphan wall (not renderable in gameplay scene)");
                if (Instance == w)
                    Instance = null;
                Destroy(w.gameObject);
            }
        }
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            // Prefer the wall that lives in the active scene.
            bool thisInActive = gameObject.scene.IsValid()
                && gameObject.scene == SceneManager.GetActiveScene();
            bool otherInActive = Instance.gameObject.scene.IsValid()
                && Instance.gameObject.scene == SceneManager.GetActiveScene();
            if (thisInActive && !otherInActive)
            {
                Destroy(Instance.gameObject);
                Instance = this;
                return;
            }

            Destroy(gameObject);
            return;
        }

        Instance = this;
    }

    private void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
        StopPersist(immediate: true);
        ClearVoidTvStatic();
        ClearCarSeeThrough();
        if (_slimeMat != null) Destroy(_slimeMat);
        if (_fadeMat != null) Destroy(_fadeMat);
        RestoreFarClip();
    }

    private void OnDisable()
    {
        StopPersist(immediate: false);
        SetVisualActive(false);
        ClearVoidTvStatic();
        ClearCarSeeThrough();
        RestoreFarClip();
    }

    public void Bind(ProceduralTrackGenerator generator, Transform car, Transform look, TrackDistanceMeter meter)
    {
        _generator = generator;
        _car = car;
        _look = look;
        _meter = meter;
        _carController = car != null
            ? car.GetComponent<CarController>() ?? car.GetComponentInParent<CarController>()
            : null;
        _carRb = car != null
            ? car.GetComponent<Rigidbody>() ?? car.GetComponentInParent<Rigidbody>()
            : null;
        // Drop stale camera from a previous scene load — ApplyLookFade/EnsureFarClip must use this run's cam.
        _gameCam = null;
        CacheCarVisual();
        RebuildPath();
        ResetForNewRun();
        if (!gameObject.activeSelf)
            gameObject.SetActive(true);
        enabled = true;
        if (armAfterMeters <= 0f)
            _armed = true;
        _boundForRun = true;
        // Always rebuild mesh/materials on Bind so later runs match first-boot freshness.
        RebuildVisualFromScratch();
        ForceShowNow();
        Vector3 carPos = _car != null ? _car.position : Vector3.zero;
        Debug.Log(
            $"[DebugBuilder] VoidWall.Bind pathPts={_path.Count} totalLen={_totalLength:0.0} " +
            $"carPos={carPos} car={(_car != null)} gen={(_generator != null ? _generator.name : "null")} " +
            $"armed={_armed} bound={_boundForRun} scene={gameObject.scene.name}");
    }

    /// <summary>
    /// Pose and enable the slime wall now. Used after Bind / Enter InRun so later runs cannot
    /// stay invisible waiting on LoadingRun visibility gates or a missed LateUpdate.
    /// </summary>
    public void ForceShowNow()
    {
        if (_generator == null || _car == null)
        {
            Debug.LogWarning("[DebugBuilder] VoidWall.ForceShowNow skipped — missing gen/car");
            return;
        }

        if (_path.Count < 2)
            RebuildPath();
        if (_path.Count < 2)
        {
            Debug.LogError(
                "[DebugBuilder] VoidWall.ForceShowNow FAILED — centerline path empty after RebuildPath");
            return;
        }

        EnsureVisual();
        if (_slimeMat == null)
        {
            Debug.LogError("[DebugBuilder] VoidWall.ForceShowNow FAILED — slime material null");
            return;
        }

        _boundForRun = true;
        _dismissedForWin = false;
        _killed = false;
        if (armAfterMeters <= 0f)
            _armed = true;
        _visualLook = 1f;
        _cameraFade = 1f;
        hideWhenFacingForward = false;

        float along = _voidAlong;
        if (_car != null && TryProjectAlongTrack(_car.position, out float playerAlong))
        {
            _maxForwardAlong = Mathf.Max(_maxForwardAlong, playerAlong);
            along = playerAlong - followOffset;
            _voidAlong = along;
        }

        if (!TrySample(along, out Vector3 pos, out Vector3 fwd))
        {
            Debug.LogError($"[DebugBuilder] VoidWall.ForceShowNow FAILED — TrySample({along:0.0}) false");
            return;
        }

        float width = _generator != null
            ? Mathf.Max(12f, _generator.RoadWidth * wallWidthMultiplier)
            : 14f;
        float height = Mathf.Min(20f, wallHeight);
        float thickness = Mathf.Max(3f, wallThickness);
        const float boundsPad = 1.45f;
        if (_wallBody != null)
        {
            _wallBody.localPosition = new Vector3(0f, 0f, -thickness * 0.5f);
            _wallBody.localScale = new Vector3(width * boundsPad, height * boundsPad, thickness * boundsPad);
        }

        if (_wallRenderer != null)
        {
            _wallRenderer.enabled = true;
            _wallRenderer.forceRenderingOff = false;
        }
        if (_fadeRenderer != null)
        {
            _fadeRenderer.enabled = true;
            _fadeRenderer.forceRenderingOff = false;
        }
        if (_slimeMat != null)
        {
            _slimeMat.SetFloat(LookAlphaId, 1f);
            _slimeMat.SetColor(ColorId, wallColor);
        }
        // Shader globals — stale/zero values from a prior DDOL instance can discard every pixel.
        Shader.SetGlobalFloat(VoidCamFadeStartId, Mathf.Max(cameraFadeEnd + 0.25f, cameraFadeStart));
        Shader.SetGlobalFloat(VoidCamFadeEndId, Mathf.Max(0.2f, cameraFadeEnd));
        Shader.SetGlobalVector(VoidCarWorldId, Vector4.zero);
        Shader.SetGlobalFloat(VoidCarFeatherId, 0f);

        Vector3 frontCenter = pos + Vector3.up * (height * 0.35f);
        _visualPoseInited = false;
        PlaceSmoothedVisual(frontCenter, Quaternion.LookRotation(fwd, Vector3.up));
        SetVisualActive(true);
        EnsureFarClip();

        Vector3 carPos = _car != null ? _car.position : Vector3.zero;
        Camera cam = _gameCam != null ? _gameCam : Camera.main;
        float camDist = cam != null ? Vector3.Distance(cam.transform.position, frontCenter) : -1f;
        Debug.Log(
            $"[DebugBuilder] VoidWall.ForceShowNow OK along={along:0.0} wall={frontCenter} " +
            $"car={carPos} camDist={camDist:0.0} renderer={(_wallRenderer != null && _wallRenderer.enabled)} " +
            $"mat={(_slimeMat != null ? _slimeMat.shader.name : "null")} " +
            $"scene={gameObject.scene.name} activeInHierarchy={gameObject.activeInHierarchy}");
    }

    public void ResetForNewRun()
    {
        _boundForRun = false;
        _armed = false;
        _killed = false;
        _dismissedForWin = false;
        _smoothedScreenProx = 0f;
        _screenGooFromCameraArmed = false;
        _screenGooArmedStartGap = 0f;
        _runEndSurging = false;
        _maxForwardAlong = 0f;
        _voidAlong = -followOffset;
        _prevPlayerAlong = 0f;
        _playerAlongSpeed = 0f;
        _alongSpeedInited = false;
        _stablePlayerAlong = 0f;
        _stableAlongInited = false;
        _playerPlanarDist = float.PositiveInfinity;
        _smoothedGrassChaseMul = 1f;
        _audioLatched = false;
        _crashAlongHold = false;
        _crashHoldAlong = 0f;
        _crashReleaseLeft = 0f;
        _preCrashAlongSpeed = 0f;
        _animClock = 0f;
        _visualLook = 1f;
        _cameraFade = 1f;
        _nextChaseLogAt = 0f;
        StopPersist(immediate: true);
        SetVisualActive(false);
        ClearVoidTvStatic();
        GooIrisScreenTransition.Instance?.UnlockVoidGooDrive();
        ClearCarSeeThrough();
        // _boundForRun is set true again by Bind/ForceShowNow after this reset.
    }

    public void BeginRunEndSurge()
    {
        if (_dismissedForWin)
            return;
        _runEndSurging = true;
        _armed = true;
        if (_killed)
            return;
        SetVisualActive(true);
    }

    /// <summary>
    /// Win / finish portal: stop chasing, hide the wall, and drop void goo so the portal iris can play.
    /// </summary>
    public void DismissForWin()
    {
        _boundForRun = false;
        _dismissedForWin = true;
        _armed = false;
        _runEndSurging = false;
        _killed = false;
        _smoothedScreenProx = 0f;
        _screenGooFromCameraArmed = false;
        _screenGooArmedStartGap = 0f;
        _audioLatched = false;
        StopPersist(immediate: true);
        SetVisualActive(false);
        ClearCarSeeThrough();
        RestoreFarClip();

        if (_tv == null)
            _tv = FindObjectOfType<VintageTVController>(true);
        _tv?.SetVoidProximity01(0f);
        PushVoidPostExposure(0f);

        var iris = GooIrisScreenTransition.Instance;
        iris?.AbortVoidGooDrive();
    }

    /// <summary>
    /// Scaled time, with a real-time fallback for a zero hitch frame.
    /// A hard pause (timeScale 0) stays at 0 so the chase and visuals freeze.
    /// </summary>
    private static float ScaledOrRealtime(float dt)
    {
        if (dt >= 1e-5f)
            return dt;
        if (Time.timeScale <= 1e-4f)
            return 0f;
        return Time.unscaledDeltaTime;
    }

    private void LateUpdate()
    {
        // Impact frames freeze the camera on a flag, but this frame's deltaTime was
        // already counted before the pause. Hold the wall on its last pose either way.
        if (CameraFollow.ImpactFramesHeld)
        {
            if (_voidParticles != null)
            {
                var main = _voidParticles.main;
                main.simulationSpeed = 0f;
            }
            return;
        }

        var gm = GameManager_Racing.Instance;
        if (gm == null || !ShouldStayVisible(gm))
        {
            // Bound for an active run: never drop the mesh because of a transient GM/state race.
            // That race is why ForceShowNow OK still left later runs with no visible chase wall.
            if (_boundForRun && !_dismissedForWin && _car != null && _generator != null
                && gm != null
                && (gm.ProgressState == GameManager_Racing.GameProgressState.InRun
                    || gm.ProgressState == GameManager_Racing.GameProgressState.LoadingRun
                    || gm.IsGameplayLive))
            {
                if (Time.unscaledTime >= _nextHideLogAt)
                {
                    Debug.LogWarning(
                        $"[DebugBuilder] VoidWall LateUpdate kept visible despite ShouldStayVisible=false " +
                        $"state={gm.ProgressState} live={gm.IsGameplayLive} bound={_boundForRun}");
                    _nextHideLogAt = Time.unscaledTime + 2f;
                }
            }
            else
            {
                if (_persistStarted)
                    StopPersist(immediate: false);
                SetVisualActive(false);
                ClearVoidTvStatic();
                RestoreFarClip();
                return;
            }
        }

        if (_path.Count < 2)
            RebuildPath();
        if (_car == null)
            return;
        if (_path.Count < 2)
        {
            // Bound in-run: keep last visual through a one-frame empty centerline (garage ClearTrack).
            if (!(_boundForRun && !_dismissedForWin))
                SetVisualActive(false);
            else if (Time.unscaledTime >= _nextHideLogAt)
            {
                Debug.LogWarning("[DebugBuilder] VoidWall LateUpdate path empty while bound — keeping visual");
                _nextHideLogAt = Time.unscaledTime + 1f;
            }
            return;
        }

        float dt = _runEndSurging ? Time.unscaledDeltaTime : ScaledOrRealtime(Time.deltaTime);
        float playerAlong = StabilizePlayerAlong(ResolvePlayerAlong(dt), dt);

        // Later runs can sit InRun with IsGameplayLive briefly/wrongly false (loading-gate
        // / runStarted race). ForceShowNow still OK'd the mesh while this early-out froze
        // _voidAlong — wall never followed. Chase whenever we are bound into an active InRun.
        bool chaseThisRun = !_killed
            && !gm.RunEnded
            && _boundForRun
            && (gm.IsGameplayLive
                || gm.ProgressState == GameManager_Racing.GameProgressState.InRun
                || gm.ProgressState == GameManager_Racing.GameProgressState.LoadingRun);

        if (!chaseThisRun)
        {
            CullWorldBehindDeath();
            TickScreenProximity(playerAlong);
            UpdateVisual(playerAlong);
            if (_killed)
                ApplyAudio(1f, 1f, 1f);
            else if (_persistStarted)
                StopPersist(immediate: false);
            ApplyVoidTvStatic();
            return;
        }

        // Loading gate freezes timeScale; still park/follow with unscaled dt so along advances.
        if (dt < 1e-5f
            && gm.ProgressState == GameManager_Racing.GameProgressState.InRun
            && !gm.RunEnded)
            dt = Time.unscaledDeltaTime;

        if (playerAlong > _maxForwardAlong)
            _maxForwardAlong = playerAlong;

        if (!_armed && _maxForwardAlong >= armAfterMeters)
            _armed = true;

        UpdatePlayerAlongSpeed(playerAlong, dt);

        float voidAlongBefore = _voidAlong;

        // RUN X / day card (and any line over it) locks driving. The wall stays parked
        // until that gate lifts — same moment GameManager unlocks the car.
        if (ShouldHoldChaseForRunStart())
        {
            _voidAlong = playerAlong - followOffset;
        }
        else if (_runEndSurging || _armed)
            AdvanceChase(playerAlong, dt);
        else
        {
            float desiredRear = playerAlong - followOffset;
            if (_voidAlong < desiredRear)
            {
                float catchUp = Mathf.Max(ResolvePlayerSpeed(), 8f) * dt;
                _voidAlong = Mathf.Min(desiredRear, _voidAlong + catchUp);
            }
        }

        if (Time.unscaledTime >= _nextChaseLogAt
            && gm.ProgressState == GameManager_Racing.GameProgressState.InRun)
        {
            Debug.Log(
                $"[DebugBuilder] VoidWall chase tick playerAlong={playerAlong:0.00} voidAlong={_voidAlong:0.00} " +
                $"dVoid={(_voidAlong - voidAlongBefore):0.00} dt={dt:0.000} live={gm.IsGameplayLive} " +
                $"hold={ShouldHoldChaseForRunStart()} armed={_armed} bound={_boundForRun}");
            _nextChaseLogAt = Time.unscaledTime + 0.5f;
        }

        CullWorldBehindDeath();

        TickScreenProximity(playerAlong);
        UpdateVisual(playerAlong);
        UpdateAudio(playerAlong);
        ApplyVoidTvStatic();

        if (!ShouldHoldChaseForRunStart()
            && (_armed || _runEndSurging)
            && playerAlong < _voidAlong - killPenetration
            && !IsCuttingTowardLaterRoad())
            TryKill();
    }

    /// <summary>
    /// True while <see cref="RunStartIntroUI"/> owns the screen, or while the car is still
    /// externally locked for that intro. Finish-portal / run-end locks do not count.
    /// </summary>
    private bool ShouldHoldChaseForRunStart()
    {
        if (_runEndSurging || _killed)
            return false;

        if (IsRunIntroPlaying()
            || RunStartIntroUI.IsCardShowing
            || RunStartIntroUI.IsHeldForDialogue)
            return true;

        var gm = GameManager_Racing.Instance;
        if (gm != null && gm.RunEnded)
            return false;

        if (_carController == null && _car != null)
            _carController = _car.GetComponent<CarController>()
                             ?? _car.GetComponentInParent<CarController>();
        return _carController != null && _carController.IsExternalInputLocked;
    }

    /// <summary>
    /// Stay up through death settle and results. Hide only after leaving this run
    /// (skill tree, menu). Bound walls stay up through LoadingRun → InRun.
    /// </summary>
    private static bool ShouldStayVisible(GameManager_Racing gm)
    {
        var wall = Instance;
        if (wall != null && wall._dismissedForWin)
            return false;

        if (wall != null && wall._boundForRun && wall._car != null && wall._generator != null)
        {
            var st = gm.ProgressState;
            if (st == GameManager_Racing.GameProgressState.InRun
                || st == GameManager_Racing.GameProgressState.LoadingRun
                || st == GameManager_Racing.GameProgressState.RunEnd
                || gm.IsGameplayLive)
                return true;
        }

        if (gm.IsGameplayLive)
            return true;

        var state = gm.ProgressState;
        if (state == GameManager_Racing.GameProgressState.InRun)
            return true;
        if (state == GameManager_Racing.GameProgressState.RunEnd)
            return true;
        if (state == GameManager_Racing.GameProgressState.Dialogue && gm.RunEnded)
            return true;
        return false;
    }

    private void CullWorldBehindDeath()
    {
        if (!_armed || _generator == null)
            return;

        _generator.CullBehindAlongTrack(ObjectCullAlongTrack);
    }

    private void UpdatePlayerAlongSpeed(float playerAlong, float dt)
    {
        if (!_alongSpeedInited)
        {
            _prevPlayerAlong = playerAlong;
            _playerAlongSpeed = 0f;
            _alongSpeedInited = true;
            return;
        }

        if (dt < 1e-5f)
            return;

        float raw = (playerAlong - _prevPlayerAlong) / dt;
        _prevPlayerAlong = playerAlong;
        // A hairpin snap would read as thousands of m/s and rocket the wall around the bend.
        float vehicle = ResolveVehiclePlanarSpeed();
        float cap = Mathf.Max(vehicle + 6f, 8f);
        float target = Mathf.Clamp(raw, 0f, cap);
        float t = 1f - Mathf.Exp(-dt * 10f);
        _playerAlongSpeed = Mathf.Lerp(_playerAlongSpeed, target, t);
    }

    private float ResolveVehiclePlanarSpeed()
    {
        Vector3 v = GetPlayerPlanarVelocity();
        return v.magnitude;
    }

    private Vector3 GetPlayerPlanarVelocity()
    {
        if (_carRb == null && _car != null)
            _carRb = _car.GetComponent<Rigidbody>() ?? _car.GetComponentInParent<Rigidbody>();
        if (_carRb != null)
        {
            Vector3 v = _carRb.velocity;
            v.y = 0f;
            return v;
        }

        if (_carController != null)
            return Vector3.forward * Mathf.Max(0f, _carController.CurrentSpeed);
        return Vector3.zero;
    }

    private bool _crashAlongHold;
    private float _crashHoldAlong;
    private float _crashReleaseLeft;
    private float _preCrashAlongSpeed;

    private float ResolvePlayerAlong(float dt)
    {
        _playerPlanarDist = float.PositiveInfinity;
        float raw = 0f;
        bool hasRaw = false;
        if (_car != null && TryResolveAlongPreferringLaterRoad(_car.position, out float along))
        {
            raw = along;
            hasRaw = true;
        }
        else if (_meter != null)
        {
            raw = _meter.DistanceAlongTrack;
            hasRaw = true;
        }

        if (dt <= 0f && Time.timeScale > 1e-4f)
            dt = Time.unscaledDeltaTime;

        if (IsCrashBodyUnstable())
        {
            if (!_crashAlongHold)
            {
                _crashAlongHold = true;
                _crashHoldAlong = _stableAlongInited ? _stablePlayerAlong : raw;
                _preCrashAlongSpeed = Mathf.Clamp(Mathf.Max(0f, _playerAlongSpeed), 0f, 80f);
                _crashReleaseLeft = 0.45f;
                // Drop this frame's sample. The launch has already thrown the body off the spline.
                return _crashHoldAlong;
            }

            _crashReleaseLeft = 0.45f;
            _crashHoldAlong = AdvanceHoldAlong(_crashHoldAlong, dt);
            return _crashHoldAlong;
        }

        if (_crashAlongHold || _crashReleaseLeft > 0f)
        {
            _crashAlongHold = false;
            _crashReleaseLeft -= dt;
            if (!hasRaw)
                return _crashHoldAlong;

            float ease = Mathf.Max(_preCrashAlongSpeed, 16f) * dt;
            _crashHoldAlong = Mathf.MoveTowards(_crashHoldAlong, raw, ease);
            if (_crashReleaseLeft <= 0f && Mathf.Abs(_crashHoldAlong - raw) <= 0.75f)
                return raw;
            return _crashHoldAlong;
        }

        return ClampAirborneAlong(raw, dt);
    }

    /// <summary>
    /// Airborne nearest-point can hop onto a later stretch, especially off the road.
    /// That used to open a huge along-track gap and the wall sprinted, then popped, closer.
    /// A jump that stays on the same road still fits inside one frame of real travel.
    /// </summary>
    private float ClampAirborneAlong(float raw, float dt)
    {
        if (!_stableAlongInited || !IsPlayerAirborne())
            return raw;

        float speedCap = Mathf.Max(ResolveVehiclePlanarSpeed(), 12f);
        float advanced = AdvanceHoldAlong(_stablePlayerAlong, dt, speedCap);
        float travel = speedCap * Mathf.Max(dt, 0.0001f);
        float maxStep = travel + 1.25f;
        if (raw > advanced + maxStep || raw < advanced - maxStep)
            return advanced;
        return raw;
    }

    /// <summary>
    /// Move the held along by velocity along the road at that point.
    /// Ignores nearest-point flips while the car is tumbling off the track.
    /// </summary>
    private float AdvanceHoldAlong(float along, float dt)
    {
        return AdvanceHoldAlong(along, dt, Mathf.Max(_preCrashAlongSpeed, 10f));
    }

    private float AdvanceHoldAlong(float along, float dt, float maxForward)
    {
        Vector3 fwd = Vector3.forward;
        if (TrySample(along, out _, out Vector3 trackFwd))
            fwd = Flatten(trackFwd);
        if (fwd.sqrMagnitude < 1e-6f)
            fwd = Vector3.forward;
        fwd.Normalize();

        float alongVel = Vector3.Dot(GetPlayerPlanarVelocity(), fwd);
        alongVel = Mathf.Clamp(alongVel, -6f, Mathf.Max(1f, maxForward));
        return along + alongVel * dt;
    }

    private float StabilizePlayerAlong(float raw, float dt)
    {
        if (!_stableAlongInited)
        {
            _stablePlayerAlong = raw;
            _stableAlongInited = true;
            return raw;
        }

        if (raw >= _stablePlayerAlong - 1.5f)
        {
            _stablePlayerAlong = Mathf.Max(_stablePlayerAlong, raw);
            return _stablePlayerAlong;
        }

        // Genuine reverse/slide can drop; a one-frame hairpin flip of tens of meters cannot.
        _stablePlayerAlong = Mathf.MoveTowards(_stablePlayerAlong, raw, 22f * Mathf.Max(0f, dt));
        return _stablePlayerAlong;
    }

    private float ResolveHairpinSlack()
    {
        float road = _generator != null ? _generator.RoadWidth : 8f;
        return Mathf.Max(hairpinProjectSlack, road * 1.35f);
    }

    /// <summary>
    /// Nearest-point projection flips between incoming and outgoing legs of a hairpin.
    /// If a later stretch is about as close and the car is heading that way, use that along.
    /// </summary>
    private bool TryResolveAlongPreferringLaterRoad(Vector3 worldPos, out float along)
    {
        along = 0f;
        if (!TryNearestPathSample(worldPos, 0f, out float nearestAlong, out float nearestDist))
            return false;

        along = nearestAlong;
        _playerPlanarDist = nearestDist;
        float jump = Mathf.Max(4f, shortcutMinAlongJump);
        float slack = ResolveHairpinSlack();
        if (!TryNearestPathSample(worldPos, nearestAlong + jump, out float fwdAlong, out float fwdDist))
            return true;
        if (fwdAlong <= nearestAlong + 1f)
            return true;
        if (fwdDist > nearestDist + 3.5f || fwdDist > slack)
            return true;

        Vector3 vel = GetPlayerPlanarVelocity();
        float velMag = vel.magnitude;
        if (velMag < 0.75f)
        {
            along = fwdAlong;
            return true;
        }

        Vector3 velN = vel / velMag;
        float alignNear = 0f;
        float alignFwd = 0f;
        if (TrySample(nearestAlong, out _, out Vector3 nearFwd))
            alignNear = Vector3.Dot(velN, Flatten(nearFwd));
        if (TrySample(fwdAlong, out _, out Vector3 laterFwd))
            alignFwd = Vector3.Dot(velN, Flatten(laterFwd));

        if (alignFwd >= alignNear - 0.12f)
            along = fwdAlong;
        return true;
    }

    private bool IsCuttingTowardLaterRoad()
    {
        if (_car == null)
            return false;

        float jump = Mathf.Max(4f, shortcutMinAlongJump);
        float slack = ResolveHairpinSlack();
        if (!TryNearestPathSample(_car.position, _voidAlong + jump, out _, out float fwdDist))
            return false;
        if (!TryNearestPathSample(_car.position, 0f, out _, out float nearDist))
            return false;
        return fwdDist <= nearDist + 3.5f && fwdDist <= slack;
    }

    private bool TryNearestPathSample(Vector3 worldPos, float minAlong, out float along, out float planarDist)
    {
        along = 0f;
        planarDist = float.PositiveInfinity;
        if (_path.Count < 2)
            RebuildPath();
        if (_path.Count < 2 || _cumLengths == null || _cumLengths.Length < _path.Count)
            return false;

        float bestSq = float.MaxValue;
        int bestIdx = -1;
        float bestT = 0f;
        Vector3 flatPos = worldPos;
        flatPos.y = 0f;

        for (int i = 0; i < _path.Count - 1; i++)
        {
            float segStart = _cumLengths[i];
            float segEnd = _cumLengths[i + 1];
            if (segEnd < minAlong)
                continue;

            Vector3 a = _path[i];
            Vector3 b = _path[i + 1];
            Vector3 ab = b - a;
            float abSqr = ab.sqrMagnitude;
            float segLen = segEnd - segStart;
            float tMin = segLen > 1e-4f ? Mathf.Clamp01((minAlong - segStart) / segLen) : 0f;
            float t = abSqr > 1e-6f ? Vector3.Dot(worldPos - a, ab) / abSqr : 0f;
            t = Mathf.Clamp(t, tMin, 1f);
            Vector3 proj = Vector3.Lerp(a, b, t);
            proj.y = 0f;
            float sq = (flatPos - proj).sqrMagnitude;
            if (sq < bestSq)
            {
                bestSq = sq;
                bestIdx = i;
                bestT = t;
            }
        }

        if (bestIdx < 0)
            return false;

        float pickedLen = _cumLengths[bestIdx + 1] - _cumLengths[bestIdx];
        along = _cumLengths[bestIdx] + bestT * pickedLen;
        planarDist = Mathf.Sqrt(bestSq);
        return true;
    }

    private float ResolvePlayerSpeed()
    {
        float speed = Mathf.Max(0f, _playerAlongSpeed);
        // Crash launch velocity includes the pop off the road. That is not along-track progress,
        // and using it makes the wall (and the goo iris) lurch.
        // Off-road airtime keeps the along on the road you left. Full 3D speed
        // includes the sideways launch and would walk the wall up that road.
        if (IsCrashBodyUnstable() || _crashReleaseLeft > 0f || IsAirborneOffRoad())
            return speed;
        if (_carController == null && _car != null)
            _carController = _car.GetComponent<CarController>() ?? _car.GetComponentInParent<CarController>();
        if (_carController != null)
            speed = Mathf.Max(speed, _carController.CurrentSpeed);
        return speed;
    }

    private float ResolveGrassChaseMul(float playerAlong)
    {
        if (grassChaseSpeedMul <= 1.001f)
            return 1f;
        // In the air you are not driving the surface under you, even if a ray still hits grass.
        if (IsPlayerAirborne())
            return 1f;
        // Apex cut: along-track already jumped ahead. Don't sprint the wall down the old leg.
        if (playerAlong - _voidAlong > followOffset * 0.55f)
            return 1f;
        if (IsCuttingTowardLaterRoad())
            return 1f;
        if (_carController == null && _car != null)
            _carController = _car.GetComponent<CarController>() ?? _car.GetComponentInParent<CarController>();
        if (_carController == null)
            return 1f;

        float grass01 = Mathf.Clamp01(_carController.GrassFraction);
        if (grass01 <= 0.001f)
            return 1f;
        return Mathf.Lerp(1f, grassChaseSpeedMul, grass01);
    }

    private void AdvanceChase(float playerAlong, float dt)
    {
        // A hard pause (help dialogue, pause menu) must not let the chase creep.
        if (dt < 1e-5f)
            return;
        float playerSpeed = ResolvePlayerSpeed();

        if (_runEndSurging)
        {
            float surge = Mathf.Max(runEndSurgeSpeed, playerSpeed + runEndSurgeLeadOverPlayer);
            _voidAlong += surge * dt;
            return;
        }

        float maxGap = Mathf.Max(0.01f, followOffset);
        float gap = Mathf.Max(0f, playerAlong - _voidAlong);
        float far01 = Mathf.Clamp01(gap / maxGap);
        bool crashed = IsPlayerInCrashPressure();

        float speedMul = crashed
            ? Mathf.Lerp(crashChaseSpeedMulWhenClose, crashChaseSpeedMulAtMaxOffset, far01)
            : Mathf.Lerp(chaseSpeedMulWhenClose, chaseSpeedMulAtMaxOffset, far01);
        // A moving car always keeps a lead. Penalties only raise the slow/stop catch-up floor.
        speedMul = Mathf.Min(0.99f, speedMul);
        float minCatchup = crashed
            ? Mathf.Lerp(crashCatchupWhenClose, crashCatchupAtMaxOffset, far01)
            : Mathf.Lerp(catchupWhenClose, catchupAtMaxOffset, far01);

        float grassTarget = ResolveGrassChaseMul(playerAlong);
        _smoothedGrassChaseMul = Mathf.MoveTowards(_smoothedGrassChaseMul, grassTarget, dt * 2.2f);
        minCatchup *= _smoothedGrassChaseMul;
        if (IsSoftCrashSpeedLoss())
            minCatchup *= softCrashChaseSpeedMul;
        if (IsPlayerOutOfFuel())
            minCatchup *= Mathf.Max(1f, outOfFuelChaseSpeedMul);

        float wallSpeed = playerSpeed * speedMul;
        if (playerSpeed < minCatchup)
            wallSpeed = minCatchup;
        _voidAlong += wallSpeed * dt;

        // Catch up along the spline if the player pulled ahead — never teleport across grass.
        // A grounded corner-cut jumps along-track; move around the bend faster so the wall
        // reaches the road they're going to. Airborne hops are not that cut.
        float desiredRear = playerAlong - maxGap;
        if (_voidAlong < desiredRear)
        {
            float extra = Mathf.Max(0f, gap - maxGap);
            float catchMul = (!IsPlayerAirborne() && extra > 0.5f)
                ? Mathf.Lerp(1.2f, 4f, Mathf.Clamp01(extra / 35f))
                : 1.15f;
            float catchUp = Mathf.Max(wallSpeed, minCatchup) * catchMul * dt;
            _voidAlong = Mathf.Min(desiredRear, _voidAlong + catchUp);
        }
    }

    private bool IsPlayerAirborne()
    {
        if (IsCrashBodyUnstable() || _crashReleaseLeft > 0f)
            return false;
        if (_carController == null && _car != null)
            _carController = _car.GetComponent<CarController>() ?? _car.GetComponentInParent<CarController>();
        if (_carController == null)
            return false;
        return _carController.IsAirborneForTricks || !_carController.IsGrounded;
    }

    private bool IsAirborneOffRoad()
    {
        if (!IsPlayerAirborne())
            return false;
        float halfRoad = (_generator != null ? _generator.RoadWidth : 8f) * 0.5f;
        return _playerPlanarDist > halfRoad + 1.75f;
    }

    private bool IsPlayerInCrashPressure()
    {
        if (_carController == null && _car != null)
            _carController = _car.GetComponent<CarController>() ?? _car.GetComponentInParent<CarController>();
        if (_carController == null)
            return false;
        return _carController.IsInCrash
            || _carController.IsReorienting
            || _carController.IsFlipMashActive
            || _carController.IsPostCrashRecovery;
    }

    private bool IsSoftCrashSpeedLoss()
    {
        if (_carController == null && _car != null)
            _carController = _car.GetComponent<CarController>() ?? _car.GetComponentInParent<CarController>();
        return _carController != null && _carController.IsSoftCrashSpeedLoss;
    }

    private bool IsPlayerOutOfFuel()
    {
        if (_carController == null && _car != null)
            _carController = _car.GetComponent<CarController>() ?? _car.GetComponentInParent<CarController>();
        return _carController != null && _carController.IsOutOfFuel;
    }

    /// <summary>Launch, tumble, and upright. Recovery driving is back on the road.</summary>
    private bool IsCrashBodyUnstable()
    {
        if (_carController == null && _car != null)
            _carController = _car.GetComponent<CarController>() ?? _car.GetComponentInParent<CarController>();
        if (_carController == null)
            return false;
        return _carController.IsInCrash
            || _carController.IsReorienting
            || _carController.IsFlipMashActive;
    }

    private CameraFollow _cameraFollow;
    private bool _screenGooFromCameraArmed;
    private float _screenGooArmedStartGap;

    private CameraFollow ResolveCameraFollow()
    {
        if (_cameraFollow == null)
            _cameraFollow = FindObjectOfType<CameraFollow>(true);
        return _cameraFollow;
    }

    private float GetCloseness01(float playerAlong)
    {
        float gap = playerAlong - _voidAlong;
        // 1 when the player is at/inside the kill plane so screen goo finishes as you die.
        float end = -Mathf.Max(0.01f, killPenetration);

        var follow = ResolveCameraFollow();
        if (follow == null)
        {
            // No chase cam: keep the old fixed-gap fallback.
            float fallbackStart = Mathf.Clamp(screenGooStartGap, 1f, Mathf.Max(1.01f, followOffset - 0.25f));
            return Mathf.InverseLerp(fallbackStart, end, gap);
        }

        // Iris arms from the early lead signal (before chase-cam compress), not the zoom itself.
        float camPull = follow.VoidWallIrisArm01;
        float arm = Mathf.Clamp(screenGooCameraPullArm, 0.005f, 0.2f);

        if (camPull >= arm)
        {
            if (!_screenGooFromCameraArmed)
            {
                _screenGooFromCameraArmed = true;
                _screenGooArmedStartGap = Mathf.Max(gap, end + 0.25f);
            }
        }
        else if (_screenGooFromCameraArmed && gap > Mathf.Max(1f, _screenGooArmedStartGap * 0.85f))
        {
            // Wall fell back far enough that the cam stopped compressing — release iris start.
            _screenGooFromCameraArmed = false;
            _screenGooArmedStartGap = 0f;
            return 0f;
        }

        if (!_screenGooFromCameraArmed)
            return 0f;

        float start = Mathf.Max(_screenGooArmedStartGap, end + 0.01f);
        return Mathf.InverseLerp(start, end, gap);
    }

    private void ApplyClosenessMotion(float closeness, bool crashed)
    {
        if (_voidParticles == null)
            return;

        float fxMul = crashed ? 1.2f : 1f;
        var main = _voidParticles.main;
        main.simulationSpeed = Mathf.Lerp(1f, 1.85f, closeness) * fxMul;
    }

    private void RebuildPath()
    {
        _totalLength = 0f;
        _cumLengths = null;
        TrackPathSampling.RebuildPathFromRoadCenterline(_generator, _path, ref _cumLengths, out _totalLength);
    }

    private void UpdateVisual(float playerAlong)
    {
        if (!TrySample(_voidAlong, out Vector3 pos, out Vector3 fwd))
        {
            // Garage ClearTrack can empty the centerline for a frame. Hiding here is why
            // later runs logged ForceShowNow OK then permanently lost the wall.
            if (_boundForRun && !_dismissedForWin)
            {
                RebuildPath();
                if (!TrySample(_voidAlong, out pos, out fwd))
                {
                    if (Time.unscaledTime >= _nextHideLogAt)
                    {
                        Debug.LogWarning(
                            $"[DebugBuilder] VoidWall UpdateVisual sample miss — keeping last pose " +
                            $"voidAlong={_voidAlong:0.0} pathPts={_path.Count} bound={_boundForRun}");
                        _nextHideLogAt = Time.unscaledTime + 1f;
                    }
                    return;
                }
            }
            else
            {
                SetVisualActive(false);
                return;
            }
        }

        EnsureVisual();
        SetVisualActive(true);
        EnsureFarClip();

        float width = 14f;
        if (_generator != null)
            width = Mathf.Max(12f, _generator.RoadWidth * wallWidthMultiplier);
        float height = Mathf.Min(20f, wallHeight);
        float thickness = Mathf.Max(3f, wallThickness);
        const float boundsPad = 1.45f;
        float closeness = Mathf.Clamp01(_smoothedScreenProx);
        bool crashed = IsPlayerInCrashPressure();

        if (_wallBody != null)
        {
            _wallBody.localPosition = new Vector3(0f, 0f, -thickness * 0.5f);
            _wallBody.localRotation = Quaternion.identity;
            _wallBody.localScale = new Vector3(width * boundsPad, height * boundsPad, thickness * boundsPad);
            MatchParticleWorldScale();
        }

        PushSlimeMaterial(width, height, thickness, boundsPad, closeness);
        PlaceTunnelFade(width, height, boundsPad, closeness);
        ApplyClosenessMotion(closeness, crashed);
        ClearCarSeeThrough();

        Vector3 frontCenter = pos + Vector3.up * (height * 0.35f);
        PlaceSmoothedVisual(frontCenter, Quaternion.LookRotation(fwd, Vector3.up));

        ApplyLookFade(playerAlong);
    }

    private void PushSlimeMaterial(float width, float height, float thickness, float boundsPad, float closeness)
    {
        if (_slimeMat == null)
            return;

        float fxMul = IsPlayerInCrashPressure() ? 1.2f : 1f;
        float motion = Mathf.Lerp(1f, 1.75f, closeness) * fxMul;

        _animClock += Time.deltaTime * motion;
        _slimeMat.SetFloat(AnimTimeId, _animClock);
        _slimeMat.SetVector("_CoreHalf", new Vector4(width * 0.5f, height * 0.5f, thickness * 0.5f, 0f));
        _slimeMat.SetVector("_MeshScale", new Vector4(width * boundsPad, height * boundsPad, thickness * boundsPad, 0f));
        _slimeMat.SetColor(ColorId, wallColor);
        _slimeMat.SetColor(RimColorId, new Color(0.045f, 0.045f, 0.05f, 1f));
        _slimeMat.SetFloat("_CornerRadius", cornerRadius);
        _slimeMat.SetFloat("_EdgeSoftness", Mathf.Max(0.006f, edgeSoftness));
        _slimeMat.SetFloat("_WarpAmount", warpAmount);
        _slimeMat.SetFloat("_WarpDepth", Mathf.Max(0.2f, warpDepth));
        _slimeMat.SetFloat("_NoiseScale", noiseScale * 0.55f);
        _slimeMat.SetFloat("_NoiseSpeed", noiseSpeed + Mathf.Lerp(0.15f, 1.35f, closeness) * fxMul);
        _slimeMat.SetFloat("_DetailScale", detailScale * 0.35f);
        _slimeMat.SetFloat("_DetailAmount", detailAmount);
        _slimeMat.SetFloat("_DetailSpeed", detailSpeed + Mathf.Lerp(0.1f, 0.9f, closeness) * fxMul);
        _slimeMat.SetFloat("_IslandAmount", 0.28f);
        _slimeMat.SetFloat("_IslandScale", 3.2f);
        _slimeMat.SetFloat("_IslandSpeed", 0.72f * motion);
        _slimeMat.SetFloat("_IslandBlend", 0.16f);
        _slimeMat.SetFloat("_RimWidth", 0.16f);
        _slimeMat.SetFloat("_RimStrength", 0.85f);
    }

    private void CacheCarVisual()
    {
        _carVisual = null;
        _carVisualRenderers = null;
        if (_car == null)
            return;

        // Prefab root is the physics/controller object. The nested "car" child is the mesh.
        for (int i = 0; i < _car.childCount; i++)
        {
            Transform child = _car.GetChild(i);
            if (string.Equals(child.name, "car", StringComparison.OrdinalIgnoreCase))
            {
                _carVisual = child;
                break;
            }
        }

        if (_carVisual == null)
        {
            var meshes = _car.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < meshes.Length; i++)
            {
                if (meshes[i] != null && meshes[i].enabled && meshes[i].transform != _car)
                {
                    _carVisual = meshes[i].transform;
                    break;
                }
            }
        }

        if (_carVisual == null)
            _carVisual = _car;

        var all = _carVisual.GetComponentsInChildren<Renderer>(true);
        int n = 0;
        for (int i = 0; i < all.Length; i++)
        {
            if (!IsCarBodyRenderer(all[i]))
                continue;
            n++;
        }

        _carVisualRenderers = n > 0 ? new Renderer[n] : new Renderer[0];
        int w = 0;
        for (int i = 0; i < all.Length; i++)
        {
            if (!IsCarBodyRenderer(all[i]))
                continue;
            _carVisualRenderers[w++] = all[i];
        }
    }

    private static bool IsCarBodyRenderer(Renderer r)
    {
        if (r == null || !(r is MeshRenderer || r is SkinnedMeshRenderer))
            return false;
        string n = r.gameObject.name;
        if (n.IndexOf("shadow", StringComparison.OrdinalIgnoreCase) >= 0)
            return false;
        if (n.IndexOf("forcefield", StringComparison.OrdinalIgnoreCase) >= 0)
            return false;
        return true;
    }

    private bool TryGetCarVisualBounds(out Bounds b)
    {
        b = default;
        if (_carVisual == null || _carVisualRenderers == null)
            CacheCarVisual();
        if (_carVisualRenderers == null || _carVisualRenderers.Length == 0)
            return false;

        bool any = false;
        for (int i = 0; i < _carVisualRenderers.Length; i++)
        {
            Renderer r = _carVisualRenderers[i];
            if (r == null || !r.enabled)
                continue;
            if (!any)
            {
                b = r.bounds;
                any = true;
            }
            else
            {
                b.Encapsulate(r.bounds);
            }
        }

        return any;
    }

    private void PushCarSeeThrough()
    {
        float dt = ScaledOrRealtime(Time.deltaTime);

        Camera cam = _gameCam != null ? _gameCam : Camera.main;
        bool wantHole = !_killed && _car != null && cam != null;
        Vector3 carPos = _smoothedCarWorld;
        float targetRad = _smoothedCarRad;

        if (wantHole)
        {
            float bodyRadius = 0.85f;
            Bounds b;
            if (TryGetCarVisualBounds(out b))
            {
                carPos = b.center;
                bodyRadius = Mathf.Max(0.35f, Mathf.Max(b.extents.x, Mathf.Max(b.extents.y, b.extents.z)));
            }
            else
            {
                carPos = _carVisual != null ? _carVisual.position : _car.position;
                carPos += _car.up * 0.4f;
            }

            carPos += carSeeThroughOffset;

            Vector3 view = cam.WorldToViewportPoint(carPos);
            if (view.z <= 0.05f)
            {
                wantHole = false;
            }
            else
            {
                Vector3 edge = carPos + cam.transform.right * (bodyRadius * Mathf.Max(0.8f, carSeeThroughScale));
                Vector3 edgeVp = cam.WorldToViewportPoint(edge);
                targetRad = Vector2.Distance(new Vector2(view.x, view.y), new Vector2(edgeVp.x, edgeVp.y));
                targetRad = Mathf.Clamp(targetRad, 0.12f, 0.82f);
            }
        }

        float mixTarget = wantHole ? 1f : 0f;
        _carHoleMix = Mathf.MoveTowards(_carHoleMix, mixTarget, Mathf.Max(0.2f, carSeeThroughFadeSpeed) * dt);

        if (wantHole)
        {
            if (!_carVpInited)
            {
                _smoothedCarWorld = carPos;
                _smoothedCarRad = targetRad;
                _carVpInited = true;
            }
            else
            {
                float k = 1f - Mathf.Exp(-18f * dt);
                _smoothedCarWorld = Vector3.Lerp(_smoothedCarWorld, carPos, k);
                _smoothedCarRad = Mathf.Lerp(_smoothedCarRad, targetRad, k);
            }
        }

        float shownRad = _smoothedCarRad * _carHoleMix;
        if (shownRad < 0.004f)
        {
            Shader.SetGlobalVector(VoidCarWorldId, Vector4.zero);
            Shader.SetGlobalFloat(VoidCarFeatherId, 0f);
            if (_carHoleMix <= 0.001f)
                _carVpInited = false;
            return;
        }

        Shader.SetGlobalVector(VoidCarWorldId, new Vector4(_smoothedCarWorld.x, _smoothedCarWorld.y, _smoothedCarWorld.z, shownRad));
        Shader.SetGlobalFloat(VoidCarFeatherId, Mathf.Max(0.02f, shownRad * 0.4f));
    }

    private void ClearCarSeeThrough()
    {
        _carVpInited = false;
        _smoothedCarRad = 0f;
        _carHoleMix = 0f;
        Shader.SetGlobalVector(VoidCarWorldId, Vector4.zero);
        Shader.SetGlobalFloat(VoidCarFeatherId, 0f);
    }

    private bool _audioLatched;

    private void UpdateAudio(float playerAlong)
    {
        if (_killed)
        {
            _audioLatched = true;
            ApplyAudio(1f, 1f, 1f);
            return;
        }

        if (!TrySample(playerAlong, out _, out Vector3 trackFwd))
        {
            MuteWallAudio();
            return;
        }

        Vector3 towardVoid = -Flatten(trackFwd);
        Vector3 lookFwd = Flatten(_look != null ? _look.forward : (_car != null ? _car.forward : Vector3.forward));
        float lookDot = Vector3.Dot(lookFwd, towardVoid);
        float lookAmount = LookAmountFromDot(lookDot);

        // Use the real along-track gap, not screen-goo proximity. Goo starts at 6m;
        // the loop should be allowed a bit earlier than that without matching the old 14m iris.
        float rawGap = Mathf.Max(0f, playerAlong - _voidAlong);
        float startGap = Mathf.Max(2f, audioStartGap);
        float releaseGap = startGap + Mathf.Max(0.25f, audioReleasePadding);
        bool closeEnough = _audioLatched ? rawGap <= releaseGap : rawGap <= startGap;
        _audioLatched = closeEnough;

        if (!closeEnough || (hearRange > 0.01f && rawGap >= hearRange))
        {
            _audioLatched = false;
            MuteWallAudio();
            return;
        }

        // 0 at the start gap, 1 when the wall reaches the car. Look still carries facing.
        float closenessIn = Mathf.Clamp01(Mathf.InverseLerp(startGap, 0f, rawGap));
        float distance = Mathf.Lerp(audioProximityAtMaxOffset, 1f, closenessIn);
        float fadeIn = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(closenessIn / 0.28f));
        float proximity = Mathf.Clamp01(distance * fadeIn);
        if (IsPlayerInCrashPressure())
            proximity = Mathf.Clamp01(proximity * 1.12f);

        ApplyAudio(proximity, proximity, lookAmount);
    }

    private void MuteWallAudio()
    {
        if (_persistStarted)
            StopPersist(immediate: false);
        else
            ApplyAudio(0f, 0f, 0f);
    }

    private float GetLookAngleFromTrackForward(float playerAlong)
    {
        if (!TrySample(playerAlong, out _, out Vector3 trackFwd))
            return 0f;

        Vector3 roadFwd = Flatten(trackFwd);
        Vector3 lookFwd = Flatten(_look != null ? _look.forward : (_car != null ? _car.forward : Vector3.forward));
        if (roadFwd.sqrMagnitude < 1e-6f || lookFwd.sqrMagnitude < 1e-6f)
            return 0f;
        return Vector3.Angle(lookFwd, roadFwd);
    }

    private float LookAmountFromDot(float lookDot)
    {
        if (lookDot >= 0f)
            return Mathf.Lerp(sidewaysLookVolume, 1f, lookDot);
        return Mathf.Lerp(0f, sidewaysLookVolume, Mathf.InverseLerp(-1f, 0f, lookDot));
    }

    private void ApplyLookFade(float playerAlong)
    {
        float target = 1f;
        if (!_killed && hideWhenFacingForward)
        {
            float hideUntil = visualHideWithinForwardDegrees;
            float fullAt = hideUntil + Mathf.Max(1f, visualHideFadeDegrees);
            target = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(hideUntil, fullAt, GetLookAngleFromTrackForward(playerAlong)));
        }

        float dt = ScaledOrRealtime(Time.deltaTime);
        if (!hideWhenFacingForward)
            _visualLook = 1f;
        else
            _visualLook = Mathf.MoveTowards(_visualLook, target, dt * visualLookFadeSpeed);

        float camFadeTarget = 1f;
        Camera cam = _gameCam != null ? _gameCam : Camera.main;
        if (cam != null && _visualRoot != null)
        {
            float dist = Vector3.Distance(cam.transform.position, _visualRoot.position);
            // Only near-plane soft fade — never fade the wall out at chase distance (~followOffset).
            float fadeEnd = Mathf.Max(0.2f, cameraFadeEnd);
            float fadeStart = Mathf.Min(
                Mathf.Max(fadeEnd + 0.25f, cameraFadeStart),
                Mathf.Max(fadeEnd + 0.5f, followOffset * 0.35f));
            // dist is meters, not a 0–1 t — SmoothStep(fadeEnd, fadeStart, dist) was wrong
            // (Unity clamps t to 0–1, so any dist≥1 snapped to fadeStart).
            camFadeTarget = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(fadeEnd, fadeStart, dist));
            // Floor so a bound chase wall cannot be fully look-faded while armed.
            if (_boundForRun && _armed && !_killed)
                camFadeTarget = Mathf.Max(camFadeTarget, 0.55f);
        }
        _cameraFade = Mathf.MoveTowards(_cameraFade, camFadeTarget, dt * Mathf.Max(0.2f, cameraFadeSpeed));

        float look = _visualLook * _cameraFade;
        Shader.SetGlobalFloat(VoidCamFadeStartId, Mathf.Max(cameraFadeEnd + 0.25f, cameraFadeStart));
        Shader.SetGlobalFloat(VoidCamFadeEndId, Mathf.Max(0.2f, cameraFadeEnd));

        if (_slimeMat != null)
            _slimeMat.SetFloat(LookAlphaId, look);
        if (_fadeMat != null)
            _fadeMat.SetFloat(LookAlphaId, look);

        bool show = look > 0.01f;
        if (_wallRenderer != null && _wallRenderer.enabled != show)
            _wallRenderer.enabled = show;
        if (_fadeRenderer != null && _fadeRenderer.enabled != show)
            _fadeRenderer.enabled = show;

        ApplyParticleLook(look);
    }

    private void ApplyParticleLook(float look)
    {
        if (_voidParticles == null)
            return;

        var main = _voidParticles.main;
        Color c = _particleBaseColor;
        c.a *= look;
        main.startColor = c;

        if (_voidParticleRenderer != null)
            _voidParticleRenderer.enabled = look > 0.02f;

        if (look <= 0.02f)
        {
            _voidParticles.Clear(true);
            return;
        }

        int max = Mathf.Max(64, main.maxParticles);
        if (_particleScratch == null || _particleScratch.Length < max)
            _particleScratch = new ParticleSystem.Particle[max];

        int n = _voidParticles.GetParticles(_particleScratch);
        byte baseA = (byte)Mathf.Clamp(Mathf.RoundToInt(_particleBaseColor.a * look * 255f), 0, 255);
        Camera cam = _gameCam;
        bool holeLive = (_smoothedCarRad * _carHoleMix) > 0.05f && cam != null;
        Vector3 carVp = holeLive ? cam.WorldToViewportPoint(_smoothedCarWorld) : Vector3.zero;
        Vector3 edgeVp = holeLive
            ? cam.WorldToViewportPoint(_smoothedCarWorld + cam.transform.right * _smoothedCarRad)
            : Vector3.zero;
        float holeR = holeLive
            ? Vector2.Distance(new Vector2(carVp.x, carVp.y), new Vector2(edgeVp.x, edgeVp.y))
            : 0f;
        bool carOnScreen = holeLive && carVp.z > 0.05f && holeR > 0.002f;

        for (int i = 0; i < n; i++)
        {
            float vis = 1f;
            if (carOnScreen)
            {
                Vector3 pvp = cam.WorldToViewportPoint(_particleScratch[i].position);
                if (pvp.z > 0f)
                {
                    float dist = Vector2.Distance(new Vector2(pvp.x, pvp.y), new Vector2(carVp.x, carVp.y));
                    vis = Mathf.SmoothStep(holeR, holeR * 1.4f, dist);
                }
            }

            Color32 pc = _particleScratch[i].startColor;
            pc.a = (byte)Mathf.Clamp(Mathf.RoundToInt(baseA * vis), 0, 255);
            _particleScratch[i].startColor = pc;
        }
        _voidParticles.SetParticles(_particleScratch, n);
    }

    private void TryKill()
    {
        if (_killed || _dismissedForWin)
            return;

        var gm = GameManager_Racing.Instance;
        if (gm == null || !gm.IsGameplayLive)
            return;

        _killed = true;
        ApplyAudio(1f, 1f, 1f);
        gm.KillPlayerFromVoid();
    }

    private void ApplyAudio(float intensity, float proximity, float lookAmount)
    {
        if (intensity <= 0.001f)
        {
            if (_persistStarted)
                SetPersistValues(0f, proximity, lookAmount);
            return;
        }

        EnsurePersist();
        SetPersistValues(intensity, proximity, lookAmount);

        if (_persist.isValid() && TrySample(_voidAlong, out Vector3 wallPos, out _))
            _persist.set3DAttributes(RuntimeUtils.To3DAttributes(wallPos));
    }

    private void EnsurePersist()
    {
        if (_persistStarted && _persist.isValid())
        {
            _persist.getPlaybackState(out PLAYBACK_STATE state);
            if (state != PLAYBACK_STATE.STOPPED)
                return;
            StopPersist(immediate: true);
        }

        EventReference evt = voidPersistEvent;
        if (evt.IsNull)
        {
            var sfx = RacingUISoundManager.Get();
            if (sfx != null)
                evt = !sfx.VoidPersistEvent.IsNull ? sfx.VoidPersistEvent : sfx.GooPersistEvent;
        }

        if (evt.IsNull)
            return;

        try
        {
            _persist = RuntimeManager.CreateInstance(evt);
            _persist.setVolume(0f);
            _persist.start();
            _persistStarted = true;
        }
        catch (EventNotFoundException)
        {
            _persistStarted = false;
        }
    }

    private void SetPersistValues(float intensity, float proximity, float lookAmount)
    {
        if (!_persist.isValid())
            return;

        _persist.setVolume(Mathf.Clamp01(intensity));
        _persist.setPitch(Mathf.Lerp(1f, 1.12f, Mathf.Clamp01(proximity)));
        if (!string.IsNullOrEmpty(intensityParam))
            _persist.setParameterByName(intensityParam, intensity);
        if (!string.IsNullOrEmpty(proximityParam))
            _persist.setParameterByName(proximityParam, proximity);
        if (!string.IsNullOrEmpty(lookParam))
            _persist.setParameterByName(lookParam, lookAmount);
    }

    private void StopPersist(bool immediate)
    {
        if (_persist.isValid())
        {
            _persist.stop(immediate ? FMOD.Studio.STOP_MODE.IMMEDIATE : FMOD.Studio.STOP_MODE.ALLOWFADEOUT);
            _persist.release();
            _persist.clearHandle();
        }

        _persistStarted = false;
    }

    private void RebuildVisualFromScratch()
    {
        if (_visualRoot != null)
        {
            Destroy(_visualRoot.gameObject);
            _visualRoot = null;
        }
        _wallBody = null;
        _fadeBody = null;
        _wallRenderer = null;
        _fadeRenderer = null;
        _voidParticlesRoot = null;
        _voidParticles = null;
        _voidParticleRenderer = null;
        if (_slimeMat != null) { Destroy(_slimeMat); _slimeMat = null; }
        if (_fadeMat != null) { Destroy(_fadeMat); _fadeMat = null; }
        BuildVisualHierarchy();
    }

    private void EnsureVisual()
    {
        if (_visualRoot != null && _slimeMat != null && _wallBody != null && _wallRenderer != null)
            return;
        BuildVisualHierarchy();
    }

    private void BuildVisualHierarchy()
    {
        if (_visualRoot == null)
        {
            var root = new GameObject("VoidWallVisual");
            root.transform.SetParent(transform, false);
            _visualRoot = root.transform;
        }

        if (_slimeMat == null)
            _slimeMat = CreateSlimeMaterial();
        if (_wallBody == null)
            _wallBody = CreateGooVolume();
        if (_fadeMat == null)
            _fadeMat = CreateFadeMaterial();
        if (_fadeBody == null)
            _fadeBody = CreateFadeVolume();
        AttachVoidParticles();
    }

    public void SetVoidParticlePrefab(GameObject prefab)
    {
        if (prefab == null)
            return;

        voidParticlePrefab = prefab;
        if (_wallBody != null)
            AttachVoidParticles();
    }

    private void AttachVoidParticles()
    {
        if (_voidParticlesRoot != null || voidParticlePrefab == null || _wallBody == null)
            return;

        var go = Instantiate(voidParticlePrefab, _wallBody);
        go.name = voidParticlePrefab.name;
        var t = go.transform;
        t.localPosition = Vector3.zero;
        t.localRotation = Quaternion.identity;
        _voidParticlesRoot = t;
        _voidParticles = go.GetComponent<ParticleSystem>();
        if (_voidParticles == null)
            _voidParticles = go.GetComponentInChildren<ParticleSystem>(true);
        if (_voidParticles != null)
        {
            var main = _voidParticles.main;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            _particleBaseColor = main.startColor.color;
            _voidParticleRenderer = _voidParticles.GetComponent<ParticleSystemRenderer>();
            _voidParticles.Play(true);
        }

        MatchParticleWorldScale();
    }

    private void MatchParticleWorldScale()
    {
        if (_voidParticlesRoot == null || _wallBody == null)
            return;

        Vector3 s = _wallBody.localScale;
        _voidParticlesRoot.localScale = new Vector3(
            Mathf.Abs(s.x) > 1e-4f ? 1f / s.x : 1f,
            Mathf.Abs(s.y) > 1e-4f ? 1f / s.y : 1f,
            Mathf.Abs(s.z) > 1e-4f ? 1f / s.z : 1f);
    }

    private Transform CreateGooVolume()
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = "VoidGooVolume";
        go.transform.SetParent(_visualRoot, false);
        var col = go.GetComponent<Collider>();
        if (col != null)
            Destroy(col);

        var rend = go.GetComponent<Renderer>();
        if (rend != null)
        {
            rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            rend.receiveShadows = false;
            rend.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            rend.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            if (_slimeMat != null)
                rend.sharedMaterial = _slimeMat;
            _wallRenderer = rend;
        }

        return go.transform;
    }

    private void PlaceTunnelFade(float width, float height, float boundsPad, float closeness)
    {
        if (_fadeBody == null)
            return;
        _ = closeness;
        const float overlap = 1.1f;
        float length = Mathf.Max(10f, tunnelFadeLength);
        float depth = length + overlap;
        _fadeBody.localPosition = new Vector3(0f, 0f, (length - overlap) * 0.5f);
        _fadeBody.localRotation = Quaternion.identity;
        _fadeBody.localScale = new Vector3(width * boundsPad, height * boundsPad, depth);
        if (_fadeRenderer != null)
            _fadeRenderer.enabled = true;

        if (_fadeMat == null)
            return;

        _fadeMat.SetColor(ColorId, tunnelFadeColor);
        _fadeMat.SetFloat(DensityId, Mathf.Max(3.2f, tunnelFadeDensity));
        _fadeMat.SetFloat(FadePowerId, tunnelFadePower);
        _fadeMat.SetFloat(EdgeSoftId, 0.28f);
        _fadeMat.SetFloat(MaxAlphaId, 1f);
    }

    private Transform CreateFadeVolume()
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = "VoidTunnelFade";
        go.transform.SetParent(_visualRoot, false);
        var col = go.GetComponent<Collider>();
        if (col != null)
            Destroy(col);

        var rend = go.GetComponent<Renderer>();
        if (rend != null)
        {
            rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            rend.receiveShadows = false;
            rend.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            rend.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            if (_fadeMat != null)
                rend.sharedMaterial = _fadeMat;
            _fadeRenderer = rend;
        }

        return go.transform;
    }

    private Material CreateFadeMaterial()
    {
        var mat = CreateRuntimeMaterialFromResources("VoidTunnelFade", "Racing/VoidTunnelFade");
        if (mat == null)
            return null;

        mat.SetColor(ColorId, tunnelFadeColor);
        mat.SetFloat(MaxAlphaId, tunnelFadeOpacity);
        mat.renderQueue = 3100;
        return mat;
    }

    private Material CreateSlimeMaterial()
    {
        var mat = CreateRuntimeMaterialFromResources("VoidWallGoo", "Racing/VoidWallGoo");
        if (mat == null)
            return null;

        mat.SetColor(ColorId, wallColor);
        mat.SetColor(RimColorId, new Color(0.045f, 0.045f, 0.05f, 1f));
        return mat;
    }

    /// <summary>
    /// Player builds strip shaders that only exist via Shader.Find. A Resources material
    /// keeps Racing/VoidWallGoo and Racing/VoidTunnelFade in the build.
    /// </summary>
    private static Material CreateRuntimeMaterialFromResources(string resourceName, string shaderName)
    {
        Material template = Resources.Load<Material>(resourceName);
        if (template != null && template.shader != null)
        {
            var mat = new Material(template);
            mat.name = resourceName + "_Runtime";
            mat.hideFlags = HideFlags.HideAndDontSave;
            return mat;
        }

        Shader shader = Shader.Find(shaderName);
        if (shader == null)
        {
            Debug.LogError(
                "[RacingVoidWall] Missing shader " + shaderName + " in this build. " +
                "Ensure Assets/Resources/" + resourceName + ".mat exists and the shader is in Always Included Shaders.");
            return null;
        }

        var created = new Material(shader);
        created.name = resourceName + "_Runtime";
        created.hideFlags = HideFlags.HideAndDontSave;
        return created;
    }

    private void EnsureFarClip()
    {
        if (_gameCam == null)
        {
            if (_look != null)
                _gameCam = _look.GetComponent<Camera>() ?? _look.GetComponentInChildren<Camera>();
            if (_gameCam == null)
                _gameCam = Camera.main;
        }

        if (_gameCam == null)
            return;

        if (_originalFarClip < 0f)
            _originalFarClip = _gameCam.farClipPlane;

        if (_gameCam.farClipPlane < minCameraFarClip)
            _gameCam.farClipPlane = minCameraFarClip;
    }

    private void RestoreFarClip()
    {
        if (_gameCam != null && _originalFarClip > 0f)
            _gameCam.farClipPlane = _originalFarClip;
        _originalFarClip = -1f;
    }

    private void SetVisualActive(bool on)
    {
        if (_visualRoot == null)
            return;

        if (_visualRoot.gameObject.activeSelf != on)
            _visualRoot.gameObject.SetActive(on);

        if (on && _voidParticles != null && !_voidParticles.isPlaying)
            _voidParticles.Play(true);
        if (!on)
            _visualPoseInited = false;
    }

    private void PlaceSmoothedVisual(Vector3 pos, Quaternion rot)
    {
        float dt = ScaledOrRealtime(Time.deltaTime);

        const float rotSharpness = 14f;
        if (!_visualPoseInited)
        {
            _smoothedVisualPos = pos;
            _smoothedVisualRot = rot;
            _visualPoseInited = true;
        }
        else
        {
            // Stay on the spline. World-space lag cut across bends, then teleported
            // forward once the sample was more than a few dozen meters away.
            _smoothedVisualPos = pos;
            float k = 1f - Mathf.Exp(-rotSharpness * Mathf.Max(dt, 0.0001f));
            _smoothedVisualRot = Quaternion.Slerp(_smoothedVisualRot, rot, k);
        }

        _visualRoot.SetPositionAndRotation(_smoothedVisualPos, _smoothedVisualRot);
    }

    private float _smoothedScreenProx;

    private void TickScreenProximity(float playerAlong)
    {
        var gm = GameManager_Racing.Instance;
        bool runOver = gm != null && gm.RunEnded;
        bool overlapping = (_armed || _runEndSurging)
            && playerAlong < _voidAlong - killPenetration
            && !IsCuttingTowardLaterRoad();
        float target = 0f;
        if (!runOver)
            target = (_killed || overlapping) ? 1f : GetCloseness01(playerAlong);

        float dt = ScaledOrRealtime(Time.deltaTime);
        float rate;
        // A crash launch flickers overlap for a frame and used to snap the iris shut, then open.
        bool crashUnstable = IsCrashBodyUnstable() || _crashReleaseLeft > 0f;
        if (_killed || (overlapping && !crashUnstable))
        {
            _smoothedScreenProx = 1f;
            return;
        }
        if (runOver)
            rate = 8f;
        else if (crashUnstable)
            rate = 1.05f;
        else if (target < _smoothedScreenProx)
            rate = 1.15f;
        else
            rate = 4.6f;
        _smoothedScreenProx = Mathf.MoveTowards(_smoothedScreenProx, target, rate * dt);
    }

    private void ApplyVoidTvStatic()
    {
        var gm = GameManager_Racing.Instance;
        bool runOver = gm != null && gm.RunEnded;
        float prox = _smoothedScreenProx;

        if (_tv == null)
            _tv = FindObjectOfType<VintageTVController>(true);
        // Normal racing stays on the clean CRT look. Empty-tank static holds,
        // then this closeness ramps extra grain as the wall closes in.
        float tvProx = (!runOver && IsPlayerOutOfFuel()) ? prox : 0f;
        _tv?.SetVoidProximity01(tvProx);
        PushVoidPostExposure(prox);

        if (runOver)
            GooIrisScreenTransition.Instance?.ReleaseVoidGooDrive();
        else if (IsRunIntroPlaying() && !_killed)
            ApplyVoidGooIris(0f);
        else
            ApplyVoidGooIris(prox);
    }

    private void PushVoidPostExposure(float proximity01)
    {
        // Car prefab and the scene Volume each have a controller on the same profile.
        // Update every one so a later LateUpdate cannot snap exposure back to the base.
        if (_postFx == null || _postFx.Length == 0)
            _postFx = FindObjectsOfType<ForcefieldPostFXController>(true);

        bool any = false;
        for (int i = 0; i < _postFx.Length; i++)
        {
            if (_postFx[i] == null)
                continue;
            any = true;
            _postFx[i].SetVoidProximity01(proximity01);
        }

        if (!any)
            _postFx = null;
    }

    private RunStartIntroUI _runIntro;
    private bool _runIntroSearched;

    /// <summary>RUN N text + TV static still on screen. Chase goo waits until it clears.</summary>
    private bool IsRunIntroPlaying()
    {
        if (_runIntro == null && !_runIntroSearched)
        {
            _runIntro = FindObjectOfType<RunStartIntroUI>(true);
            _runIntroSearched = true;
        }
        return _runIntro != null && _runIntro.IsPlaying;
    }

    private void ApplyVoidGooIris(float proximity01)
    {
        var iris = GooIrisScreenTransition.Instance != null
            ? GooIrisScreenTransition.Instance
            : GooIrisScreenTransition.EnsureExists();
        iris.SetVoidGooProximity01(proximity01, allowFullClose: _killed);
    }

    private void ClearVoidTvStatic()
    {
        _smoothedScreenProx = 0f;
        _screenGooFromCameraArmed = false;
        _screenGooArmedStartGap = 0f;
        if (_tv == null)
            _tv = FindObjectOfType<VintageTVController>(true);
        _tv?.SetVoidProximity01(0f);
        PushVoidPostExposure(0f);
        GooIrisScreenTransition.Instance?.SetVoidGooProximity01(0f);
    }

    private bool TrySample(float dist, out Vector3 position, out Vector3 forward)
    {
        if (dist < 0f)
            return TrySampleBehindStart(dist, out position, out forward);

        // Prefer the wall's Bind-time centerline. TrackDistanceMeter can briefly hold an
        // empty/stale path across garage ClearTrack → rebuild, which made TrySample fail
        // and UpdateVisual hide the wall on later (preloaded) runs.
        if (_path.Count >= 2 && _totalLength > 1e-4f)
        {
            TrackPathSampling.SampleAlongPath(_path, _cumLengths, _totalLength, dist, out position, out forward);
            return true;
        }

        if (_meter != null && _meter.TrySample(dist, out position, out forward))
            return true;

        position = Vector3.zero;
        forward = Vector3.forward;
        return false;
    }

    private bool TrySampleBehindStart(float dist, out Vector3 position, out Vector3 forward)
    {
        if (_path.Count < 2)
            RebuildPath();

        position = Vector3.zero;
        forward = Vector3.forward;
        if (_path.Count < 2)
            return false;

        forward = TrackPathSampling.ComputeMiteredForward(_path, 0);
        forward.y = 0f;
        if (forward.sqrMagnitude < 1e-6f)
            forward = Vector3.forward;
        forward.Normalize();
        position = _path[0] + forward * dist;
        return true;
    }

    private static Vector3 Flatten(Vector3 v)
    {
        v.y = 0f;
        return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward;
    }

}
