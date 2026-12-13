using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Camera follow with yaw‑only tracking, optional screen shake,
/// runtime FOV control utilities, plus optional speed‑based automatic FOV.
/// </summary>
public class CameraFollow : MonoBehaviour
{
    [Header("Follow Target")]
    [SerializeField] public Transform target;

    [Header("Camera Settings")]
    [SerializeField] private Vector3 offset = new Vector3(0, 8, -10);
    [SerializeField, Range(5f, 45f)] private float cameraPitch = 20f;

    [Header("Void Wall Barrier")]
    [Tooltip("Air gap kept in front of the visible wall. The camera eases toward the car instead of riding the wall.")]
    [SerializeField, Min(0.35f)] private float voidWallClearance = 1.5f;
    [Tooltip("Closest the camera will come. Nearer than this, the wall is allowed to pass the camera.")]
    [SerializeField, Min(0f)] private float voidWallMinBack = 1.8f;
    [Tooltip("How far the camera drops toward the ground when the wall has pulled it all the way in. The chase height never falls more than 0.5.")]
    [SerializeField, Range(0f, 2f)] private float voidWallCloseDrop = 1f;
    [Tooltip("Seconds to ease in when the wall arrives, and back out when it leaves. Higher is smoother.")]
    [SerializeField, Min(0.35f)] private float voidWallPoseSmooth =  .9f;
    [Tooltip("Extra meters of clearance used only for iris arming, so goo starts before the chase cam zooms in.")]
    [SerializeField, Min(0f)] private float voidWallIrisLeadMeters = 7f;

    [Header("FOV")]
    [Tooltip("Camera used for FOV changes. If null, auto-grab Camera.main at runtime.")]
    [SerializeField] private Camera cam;
    [SerializeField] private float defaultFOV = 60f;
    [SerializeField] private bool overrideDefaultFOVFromCamera = true;

    [Header("FOV Control")]
    [SerializeField] private KeyCode fovIncreaseKey = KeyCode.Tab;

    [Header("Map Peek (Hold Key)")]
    [SerializeField] private float mapPeekMultiplier = 1.25f;   // 1.15–1.35 feels good
    [SerializeField] private float mapPeekMaxFOV = 95f;         // safety cap
    [SerializeField] private float mapPeekRampIn = 0.10f;       // seconds
    [SerializeField] private float mapPeekRampOut = 0.18f;      // seconds

    [Header("Look Behind (Hold R3 / C)")]
    [Tooltip("Instant 180° flip of the current chase view while R3 / C is held.")]
    [SerializeField] private bool lookBehindInstant = true;

    [Header("FOV Animation")]
    [Tooltip("Curve speed for FOV lerp. Higher = faster.")]
    [SerializeField] private float fovLerpSpeed = 6f;

    // ★ Speed-based FOV settings
    [Header("Auto Speed FOV")]
    [SerializeField] private bool useSpeedBasedFOV = true;                 // enable automatic speed FOV
    [SerializeField] private CarController car;                            // optional explicit reference
    [SerializeField] private float fovSpeedMin = 0f;                       // speed where FOV = fovAtMinSpeed
    [SerializeField] private float fovSpeedMax = 40f;                      // speed where FOV = fovAtMaxSpeed
    [SerializeField] private float fovAtMinSpeed = 58f;                    // low-speed FOV
    [SerializeField] private float fovAtMaxSpeed = 70f;                    // high-speed FOV
    [SerializeField] private float speedFovSmooth = 4f;                    // smoothing factor (lerp rate)

    [Header("Smoothing")]
    [SerializeField] private float positionFollowSpeed = 8f;
    [SerializeField] private float rotationFollowSpeed = 8f;

    [Tooltip("How quickly the *camera's forward* catches up to the car's forward.\nLower = more lag, more looseness.")]
    [SerializeField] private float rotationLag = 4f;
    [Tooltip("While drifting, multiply all camera follow rates by this (higher = less lag / sharper). Eases back after drift.")]
    [SerializeField, Min(1f)] private float driftLagSharpness = 2.2f;
    [Tooltip("How quickly follow rates snap up when drift starts.")]
    [SerializeField, Min(0.5f)] private float driftLagSharpnessRampIn = 12f;
    [Tooltip("How quickly follow rates ease back to normal after drift ends.")]
    [SerializeField, Min(0.5f)] private float driftLagSharpnessRampOut = 4f;

    [Header("Turn Lag Tightening")]
    [Tooltip("At full steer, multiply all camera follow rates by this (position, rotation lag, look, roll). Higher = less lag / tighter tracking. 1 = no change.")]
    [SerializeField, Min(1f)] private float turnLagSharpness = 1.85f;
    [Tooltip("Steer strength (0–1) where lag tightening begins.")]
    [SerializeField, Range(0f, 1f)] private float turnLagTightenStart = 0.25f;
    [Tooltip("Steer strength (0–1) where lag tightening reaches full Turn Lag Sharpness.")]
    [SerializeField, Range(0f, 1f)] private float turnLagTightenFull = 1f;
    [Tooltip("How quickly lag tightens as you push into a turn (higher = snappier).")]
    [SerializeField, Min(0.5f)] private float turnLagSharpnessRampIn = 10f;
    [Tooltip("How quickly lag loosens when you ease off the stick (higher = faster return to base lag).")]
    [SerializeField, Min(0.5f)] private float turnLagSharpnessRampOut = 5f;

    [Header("Drift Camera Tremor")]
    [Tooltip("Maximum local positional shake while drifting. Keep this small.")]
    [SerializeField, Min(0f)] private float driftTremorStrength = 0.0225f;
    [Tooltip("How rapidly the small drift tremors change direction.")]
    [SerializeField, Min(0f)] private float driftTremorFrequency = 28f;
    [Tooltip("How quickly the tremor fades in and out with drifting.")]
    [SerializeField, Min(0f)] private float driftTremorResponse = 18f;

    [Header("Drift FOV Zoom")]
    [Tooltip("How many FOV degrees to zoom in (subtract) at full drift charge.")]
    [SerializeField, Min(0f)] private float driftZoomInDeltaFOV = 8f;
    [Tooltip("Seconds to blend the drift zoom-in.")]
    [SerializeField, Min(0.01f)] private float driftFovRampIn = 0.15f;
    [Tooltip("Seconds to blend the drift zoom back out.")]
    [SerializeField, Min(0.01f)] private float driftFovRampOut = 0.25f;
                                                        
    [Header("Air Trick Camera Lock")]
    [Tooltip("While tricking in the air: keep camera upright with a fixed heading, but still follow the car's position.")]
    [SerializeField] private bool enableTrickCameraFreeze = true;
    [Tooltip("How fast the camera blends into the frozen trick pose.")]
    [SerializeField, Min(0.5f)] private float trickCameraBlendInSpeed = 12f;
    [Tooltip("Unused for release (release uses catch-up lag). Kept so existing scene values don't warn.")]
    [SerializeField, Min(0.5f)] private float trickCameraBlendOutSpeed = 3.5f;
    [Tooltip("Heading catch-up rate after a trick ends (in air or on landing). Higher = faster ease off the lock. Then settles to normal Rotation Lag.")]
    [SerializeField, Min(0.1f)] private float trickReleaseCatchupLag = 9f;
    [Tooltip("How quickly post-trick catch-up lag blends down to the normal Rotation Lag.")]
    [SerializeField, Min(0.1f)] private float trickReleaseLagReturnSpeed = 6f;

    [Header("Air Jump Camera")]
    [Tooltip("FOV kick on takeoff. Camera drops while rising and lifts while falling, then shakes and eases back on landing.")]
    [SerializeField] private bool enableAirJumpCamera = true;
    [Tooltip("Ignore tiny hops shorter than this.")]
    [SerializeField, Min(0f)] private float airCamMinAirborneSeconds = 0.14f;
    [Tooltip("Extra FOV on the way up off a ramp/hill. Scaled toward this at max air-cam speed.")]
    [SerializeField, Min(0f)] private float airCamFovKick = 7f;
    [Tooltip("Vertical speed (m/s) that counts as a full rise or drop pose.")]
    [SerializeField, Min(0.5f)] private float airCamVertRef = 8f;
    [SerializeField, Min(0.05f)] private float airCamBlendInSeconds = 0.22f;
    [Tooltip("How quickly FOV and height return after landing.")]
    [SerializeField, Min(0.05f)] private float airCamBlendOutSeconds = 0.2f;
    [SerializeField, Min(0.05f)] private float airCamLandingShakeDuration = 0.24f;
    [SerializeField, Min(1)] private int airCamLandingShakeVibrato = 14;
    [SerializeField, Min(0f)] private float airCamLandingShakeRandomness = 0.4f;

    [Header("Air Jump Camera / Speed")]
    [Tooltip("At or below this speed, Y and landing shake use their Min values.")]
    [SerializeField, Min(0f)] private float airCamSpeedMin = 12f;
    [Tooltip("At or above this speed, Y and landing shake use their Max values.")]
    [SerializeField, Min(0f)] private float airCamSpeedMax = 42f;

    [Header("Air Jump Camera / Y Offset")]
    [Tooltip("Camera Y while falling at min speed (camera lifts).")]
    [SerializeField] private float airCamRiseYMin = 0.5f;
    [Tooltip("Camera Y while falling at max speed.")]
    [SerializeField] private float airCamRiseYMax = 1.85f;
    [Tooltip("Camera Y while rising at min speed. Negative lowers the camera as the car climbs.")]
    [SerializeField] private float airCamDropYMin = -0.4f;
    [Tooltip("Camera Y while rising at max speed.")]
    [SerializeField] private float airCamDropYMax = -1.6f;

    [Header("Air Jump Camera / Landing Shake")]
    [Tooltip("Landing shake strength at min speed.")]
    [SerializeField, Min(0f)] private float airCamShakeStrengthMin = 0.16f;
    [Tooltip("Landing shake strength at max speed.")]
    [SerializeField, Min(0f)] private float airCamShakeStrengthMax = 0.52f;

    [Header("Soft Crash Hop Landing")]
    [Tooltip("Shake strength when a hopped obstacle lands within 2 units of the car. Falls off to zero at 25 units.")]
    [SerializeField, Min(0f)] private float softCrashHopShakeStrength = 0.45f;
    [SerializeField, Min(0f)] private float softCrashHopShakeDuration = 0.2f;
    [SerializeField, Range(1, 30)] private int softCrashHopShakeVibrato = 14;
    [SerializeField, Range(0f, 180f)] private float softCrashHopShakeRandomness = 70f;

    [Header("Air Jump Camera / Landing Punch")]
    [Tooltip("Extra camera Y dip on landing at min speed (negative = down), then eases back.")]
    [SerializeField] private float airCamLandingPunchYMin = -0.28f;
    [Tooltip("Extra camera Y dip on landing at max speed.")]
    [SerializeField] private float airCamLandingPunchYMax = -0.72f;
    [Tooltip("Seconds to hit the downward landing punch.")]
    [SerializeField, Min(0.02f)] private float airCamLandingPunchInSeconds = 0.055f;
    [Tooltip("Seconds to ease from the punch back to regular camera height.")]
    [SerializeField, Min(0.05f)] private float airCamLandingPunchOutSeconds = 0.28f;

    [Header("Airborne Soft Lock")]
    [Tooltip("While airborne, ease the chase angle this far toward looking at the car model's first child. 0.325 pulls about a third of the way onto the car.")]
    [SerializeField, Range(0f, 1f)] private float airSoftLockStrength = 0.325f;
    [Tooltip("Seconds to ease into that look from the previous camera angle, and back out after landing.")]
    [SerializeField, Min(0.05f)] private float airSoftLockSmoothSeconds = 0.32f;
    [Tooltip("Ignore hops shorter than this.")]
    [SerializeField, Min(0f)] private float airSoftLockMinAirborneSeconds = 0.12f;

    [Header("Out Of Fuel Impact Frame")]
    [Tooltip("How long the game holds when the tank first hits empty. Camera and void wall stay on that frame.")]
    [SerializeField, Min(0f)] private float impactFramesMaxSeconds = 0.1f;

    [Header("Off-Center Catch-Up")]
    [Tooltip("How far from screen center (0 = center, 1 = edge) before follow lag starts tightening.")]
    [SerializeField, Range(0f, 1f)] private float offCenterLagStart = 0.45f;
    [Tooltip("Off-center amount where catch-up is strongest. 1 = the car is at the screen edge.")]
    [SerializeField, Range(0.2f, 2f)] private float offCenterLagFull = 1.1f;
    [Tooltip("Multiply position/rotation follow and heading catch-up when the car is fully off-center. Higher = less lag.")]
    [SerializeField, Min(1f)] private float offCenterLagSharpness = 4f;

    private Vector3 smoothedForward = Vector3.zero;
    private float _trickCameraBlend;
    private Vector3 _trickLockForward = Vector3.forward;
    private Quaternion _trickLockRotation;
    private bool _wasInAirTrickMode;
    private bool _postTrickReleaseActive;
    private float _postTrickLag;
    private float _offCenterLagMul = 1f;
    private Transform _voidAimChild;
    private float _voidWallPull;
    private float _voidWallPullVel;
    private float _voidWallRawPull;
    private float _voidWallIrisPull;
    private Vector3 _voidHoldLocal;
    private bool _lookBehindHeld;
    private Vector3 _voidBarrierOffset;
    private Quaternion _voidFreeRot = Quaternion.identity;
    private bool _voidFreeRotValid;
    private float _airCamYOffset;
    private float _airCamFovOffset;
    private bool _airCamWasGrounded = true;
    private bool _airCamHadJump;
    private float _airCamLastVy;
    private float _airCamJumpSpeed;
    private int _landingPunchPhase;
    private float _landingPunchElapsed;
    private float _landingPunchTargetY;
    private float _airSoftLockBlend;
    private float _airSoftLockVel;
    private Coroutine _impactFramesCR;
    private bool _impactFramesHeld;

    /// <summary>True while the empty-tank hit is holding a still frame. The void wall reads this so it does not chase during the hold.</summary>
    public static bool ImpactFramesHeld { get; private set; }

    /// <summary>True from the static preview frame through the end of the impact hold. TV static stays put until this clears.</summary>
    public static bool ImpactStaticLocked { get; private set; }

    /// <summary>
    /// 0–1 geometric demand for the void-wall camera compress (before pose smooth).
    /// </summary>
    public float VoidWallCameraCompress01 => _voidWallRawPull;

    /// <summary>
    /// 0–1 early arm for screen goo / iris. Same plane math as the chase-cam compress,
    /// but with <see cref="voidWallIrisLeadMeters"/> so the iris starts before the zoom.
    /// </summary>
    public float VoidWallIrisArm01 => _voidWallIrisPull;

    // Screen shake state
    private float shakeTimer = 0f;
    private float shakeDuration = 0f;
    private float shakeStrength = 0f;
    private int shakeVibrato = 10;
    private float shakeRandomness = 0f;
    private float shakeSeed;
    private float _driftTremorBlend;
    private float _driftTremorSeed;
    private float _driftFovOffsetCurrent;
    private float _driftLagSharpnessBlend;
    private float _turnLagSharpnessBlend;
    private Coroutine _mapPeekCR;
    private bool _mapPeekHeld;

    // FOV animation state
    private float _startFOV;
    private float _targetFOV;
    private float _fovLerpT;
    private float _fovLerpDuration;
    private bool _fovAnimating;

    // ★ runtime speed-FOV target
    private float _speedFovCurrent; // smoothed applied value

    // NEW: suppression flag so ZoomPulse can block auto speed-FOV while doing its realtime tween
    private bool _suppressAutoFov = false;
    private bool _forcedFovActive = false;
    private bool _persistentShake = false;

    // Boost VFX + zoom
    [Header("Boost VFX")]
    [Tooltip("Optional GameObject (or ParticleSystem) parented to camera to play during boosts.")]
    [SerializeField] private GameObject boostVFXObject;
    [SerializeField, Tooltip("After a boost ends, keep the boost VFX lines emitting for this long before stopping, so they trail off instead of cutting out instantly. Existing particles also finish their own lifetime on top of this.")]
    private float boostVfxLingerSeconds = 0.35f;
    [SerializeField, Tooltip("Extra FOV degrees added on top of speed-based FOV while boost presentation is active (pads, ramps, manual boost).")]
    private float boostZoomOutDeltaFOV = 6f;

    [Header("Max Speed Presentation")]
    [SerializeField, Tooltip("Extra FOV degrees eased in as the car reaches its own max speed.")]
    private float maxSpeedFovDegrees = 6f;
    [SerializeField, Min(0.05f), Tooltip("Seconds for the max-speed FOV to ease in. Fade-out is at least this long and slows to a stop, so leaving max speed does not snap the FOV back.")]
    private float maxSpeedFovRampSeconds = 1.6f;
    [SerializeField, Range(0.5f, 1f), Tooltip("Speed / max speed where boost lines turn on.")]
    private float maxSpeedLinesOn = 0.78f;
    [SerializeField, Range(0.35f, 0.95f), Tooltip("Speed / max speed where boost lines turn back off.")]
    private float maxSpeedLinesOff = 0.64f;

    [SerializeField, Tooltip("Seconds to blend the boost FOV offset in.")]
    private float boostFovRampIn = 0.12f;
    [SerializeField, Tooltip("Seconds to blend the boost FOV offset out.")]
    private float boostFovRampOut = 0.35f;
    [Tooltip("At high speed, reduce boost FOV offset so velocity-based zoom and boost presentation do not stack.")]
    [SerializeField, Range(0f, 1f)] private float boostFovOffsetSpeedFalloff = 0.85f;

    [Header("Drift Vignette")]
    [SerializeField] private bool enableDriftVignette = true;
    [Tooltip("Optional URP Volume used for the drift vignette. If empty, the first Volume in the scene is used.")]
    [SerializeField] private Volume driftVignetteVolume;
    [Tooltip("Vignette intensity when a drift starts (boost charge = 0).")]
    [SerializeField, Range(0f, 1f)] private float driftVignetteAtZeroCharge = 0.16f;
    [Tooltip("Vignette intensity at full drift-held boost charge.")]
    [SerializeField, Range(0f, 1f)] private float driftVignetteAtFullCharge = 0.48f;
    [SerializeField, Range(0.01f, 1f)] private float driftVignetteSmoothness = 0.38f;
    [SerializeField] private Color driftVignetteColor = Color.black;
    [SerializeField] private bool driftVignetteRounded = false;
    [SerializeField, Min(0.01f)] private float driftVignetteRampIn = 0.16f;
    [SerializeField, Min(0.01f)] private float driftVignetteRampOut = 0.28f;

    [Header("Drift Speed Lines")]
    [SerializeField] private bool enableDriftSpeedLines = true;
    [Tooltip("Optional particle object for drift lines. If empty, a white/bigger copy of Boost VFX is created at runtime.")]
    [SerializeField] private GameObject driftVFXObject;
    [Tooltip("How much larger the drift streaks are versus the cloned boost lines.")]
    [SerializeField, Min(0.1f)] private float driftLineSizeMultiplier = 2.15f;
    [SerializeField] private Color driftLineColor = Color.white;
    [Tooltip("Particle start speed at boost charge 0.")]
    [SerializeField, Min(0f)] private float driftLineSpeedAtZeroCharge = 24f;
    [Tooltip("Particle start speed at full boost charge.")]
    [SerializeField, Min(0f)] private float driftLineSpeedAtFullCharge = 78f;
    [Tooltip("Particle simulation speed at boost charge 0 (also speeds already-spawned lines).")]
    [SerializeField, Min(0.05f)] private float driftLineSimSpeedAtZeroCharge = 0.7f;
    [Tooltip("Particle simulation speed at full boost charge.")]
    [SerializeField, Min(0.05f)] private float driftLineSimSpeedAtFullCharge = 1.55f;
    [SerializeField, Min(0f)] private float driftLineEmissionAtZeroCharge = 10f;
    [SerializeField, Min(0f)] private float driftLineEmissionAtFullCharge = 28f;
    [SerializeField, Tooltip("Keep emitting drift lines this long after the drift ends so they trail off.")]
    private float driftVfxLingerSeconds = 0.22f;

    [Header("Grapple Camera")]
    [Tooltip("How far the camera drops while the grapple rope is pulling. Eases back to the normal height after the pull.")]
    [SerializeField, Min(0f)] private float grapplePullDropY = 0.55f;
    [Tooltip("Seconds to ease the camera down when the pull starts.")]
    [SerializeField, Min(0.02f)] private float grapplePullDropInSeconds = 0.1f;
    [Tooltip("Seconds to ease the camera back up after the pull lets go.")]
    [SerializeField, Min(0.05f)] private float grapplePullDropOutSeconds = 0.34f;

    private ParticleSystem _boostPS;
    private CarController _subscribedCar;

    // Boost presentation: additive FOV offset blended into the same pipeline as speed FOV (no fighting coroutines).
    private float _boostFovOffsetTarget;
    private float _boostFovOffsetCurrent;

    // Z-rotation ("roll") mapping to accentuate turns/drift
    [Header("Turn-Driven Z-Rotation (Camera Roll)")]
    [Tooltip("Enable roll mapping (camera Z rotation) based on car turning.")]
    [SerializeField] private bool enableZRoll = true;

    [Tooltip("Invert the Z roll sign (useful if you want opposite roll direction).")]
    [SerializeField] private bool invertZRoll = false;

    [Tooltip("Base scale applied to computed roll from yaw-rate (deg/sec -> degrees).")]
    [SerializeField, Min(0f)] private float zRollScale = 0.06f; // deg roll per deg/sec

    [Tooltip("Divider for converting yaw-rate (deg/sec) into a normalized [-1..1] before scaling.")]
    [SerializeField, Min(1f)] private float zRollYawRateDivisor = 120f;

    [Tooltip("How much drifting/lateral velocity amplifies roll (0 = none).")]
    [SerializeField, Range(0f, 3f)] private float driftInfluence = 0.9f;

    [Tooltip("Maximum allowed absolute roll angle in degrees.")]
    [SerializeField, Range(0f, 45f)] private float maxRollDegrees = 18f;

    [Tooltip("Multiplier applied to camera roll while actively drifting.")]
    [SerializeField, Min(1f)] private float driftRollMultiplier = 2.2f;

    [Tooltip("Maximum camera roll allowed at full drift turn intensity.")]
    [SerializeField, Range(0f, 45f)] private float maxDriftRollDegrees = 6f;

    [Tooltip("How fast signed drift tilt builds toward a harder steer (-1..1 units per second).")]
    [SerializeField, Min(0.1f)] private float driftTiltChangeSpeed = 2.4f;

    [Tooltip("How fast tilt eases back toward neutral when you release / soften drift direction while still drifting. Lower = much slower return to level. This is the main knob for 'stick released, tilt hangs'.")]
    [SerializeField, Min(0.05f)] private float driftTiltNeutralSpeed = 0.35f;

    [Tooltip("While reversing mid-drift, multiply Drift Tilt Change Speed by this so left-right crossfades through center instead of snapping.")]
    [SerializeField, Range(0.05f, 1f)] private float driftTiltCrossfadeSpeedMult = 0.45f;

    [Tooltip("How fast tilt returns to level after the drift fully ends (-1..1 units per second).")]
    [SerializeField, Min(0.1f)] private float driftTiltReleaseSpeed = 1.6f;

    [Tooltip("Roll smoothing after drift fully ends (lower = less snappy level-out).")]
    [SerializeField, Min(0.5f)] private float driftTiltRollReleaseSmooth = 3f;

    [Tooltip("Smoothing speed for roll interpolation (higher = faster).")]
    [SerializeField, Min(0f)] private float rollSmoothing = 8f;

    [Tooltip("Scale used when using lateral velocity to detect drift influence. Higher = less influence from lateral speed.")]
    [SerializeField, Min(0.1f)] private float lateralVelocityNormalization = 6f;




    // internal roll state
    private float _currentZRoll = 0f;
    /// <summary>Smoothed signed drift bank in [-1, 1]. Crosses 0 when flipping sides mid-drift.</summary>
    private float _driftRollSigned = 0f;
    private float _driftRollVel;
    private Vector3 _prevTargetForwardFlat = Vector3.forward;
    private bool _boostVfxPlaying;
    private float _boostVfxLingerTimer;
    private float _maxSpeedFovCurrent;
    private float _maxSpeedFovVel;
    private bool _maxSpeedLinesLatched;
    private float _fovSpeedSmoothed = -1f;
    private float _yawRateSmoothed;
    private float _lateralSmoothed;
    private Vector3 _lastCamShakeOffset;
    private GrappleHook _grappleHook;
    private float _grappleCamY;
    private float _grappleCamYVel;
    private ParticleSystem _driftPS;
    private bool _driftVfxPlaying;
    private float _driftVfxLingerTimer;
    private float _driftVignetteCurrent;
    private float _driftChargeSmoothed;
    private Vignette _driftVignette;
    private bool _driftVignetteReady;
    // Map peek cached values (prevents stacking)
    private float _mapPeekPressBaseline;
    private float _mapPeekPressTarget;

    private void Awake()
    {
        if (cam == null)
            cam = Camera.main;

        if (cam != null && overrideDefaultFOVFromCamera)
            defaultFOV = cam.fieldOfView;

        _startFOV = _targetFOV = defaultFOV;
        _fovLerpDuration = 0f;
        _fovAnimating = false;
        _driftTremorSeed = UnityEngine.Random.value * 1000f;

        // ★ Try to auto-bind car if not supplied
        if (car == null && target != null)
            car = target.GetComponent<CarController>() ?? target.GetComponentInParent<CarController>();

        // cache particle system if VFX object present
        if (boostVFXObject != null)
            _boostPS = boostVFXObject.GetComponent<ParticleSystem>();

        if (_boostPS != null)
            _boostPS.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        else if (boostVFXObject != null)
            boostVFXObject.SetActive(false);

        EnsureDriftPresentation();
        StopDriftVfxParticles();
        ApplyDriftVignette(0f);

        _speedFovCurrent = defaultFOV;

        // initialize prev forward
        if (target != null)
        {
            var tf = target.forward;
            tf.y = 0f;
            if (tf.sqrMagnitude < 0.0001f) tf = Vector3.forward;
            _prevTargetForwardFlat = tf.normalized;
        }

        SubscribeToCarBoosts();
    }

    private void OnDisable()
    {
        EndObstacleImpactFrames();
        UnsubscribeFromCarBoosts();
        StopDriftVfxParticles();
        ApplyDriftVignette(0f);
    }

    private void SubscribeToCarBoosts()
    {
        if (_subscribedCar != null)
        {
            try { _subscribedCar.OnCrash -= HandleCrashForceStopBoostVfx; } catch { }
            _subscribedCar = null;
        }

        if (car == null && target != null)
            car = target.GetComponent<CarController>() ?? target.GetComponentInParent<CarController>();

        if (car != null)
        {
            _subscribedCar = car;
            try { _subscribedCar.OnCrash += HandleCrashForceStopBoostVfx; } catch { }
        }
    }

    private void UnsubscribeFromCarBoosts()
    {
        if (_subscribedCar != null)
        {
            try { _subscribedCar.OnCrash -= HandleCrashForceStopBoostVfx; } catch { }
            _subscribedCar = null;
        }
    }

    private void HandleCrashForceStopBoostVfx(float _)
    {
        _boostFovOffsetTarget = 0f;
        StopBoostVfxParticles();
        _driftVignetteCurrent = 0f;
        _driftChargeSmoothed = 0f;
        StopDriftVfxParticles();
        ApplyDriftVignette(0f);

        // Fuel-empty fires OnCrash so boost presentation stops. That is not a crash:
        // wiping the air camera killed the raise/fall and the landing shake.
        CarController source = _subscribedCar != null ? _subscribedCar : car;
        bool fuelEmptyOnly = source != null
            && source.IsOutOfFuel
            && !source.IsInCrash
            && !source.IsReorienting;
        if (fuelEmptyOnly)
            return;

        _maxSpeedFovCurrent = 0f;
        _maxSpeedLinesLatched = false;
        ResetAirJumpCameraImmediate();
    }

    private void SyncBoostPresentation(bool wantPresentation, float dt)
    {
        if (_grappleHook == null)
        {
            CarController source = car != null ? car : _subscribedCar;
            if (source != null)
                _grappleHook = source.GetComponent<GrappleHook>();
        }

        float tier = 1f;
        if (wantPresentation && _grappleHook != null && _grappleHook.IsLatched)
            tier = _grappleHook.FlowTierScale;
        _boostFovOffsetTarget = wantPresentation ? Mathf.Max(0f, boostZoomOutDeltaFOV) * tier : 0f;
        UpdateBoostLines(wantPresentation || _maxSpeedLinesLatched, dt);
    }

    private void UpdateMaxSpeedPresentation(float speed01, float dt)
    {
        float onAt = Mathf.Clamp(maxSpeedLinesOn, 0.5f, 1f);
        float offAt = Mathf.Min(maxSpeedLinesOff, onAt - 0.02f);
        if (speed01 >= onAt)
            _maxSpeedLinesLatched = true;
        else if (speed01 <= offAt)
            _maxSpeedLinesLatched = false;

        float t = Mathf.Clamp01(Mathf.InverseLerp(Mathf.Min(offAt, 0.5f), 1f, speed01));
        float fov01 = Mathf.SmoothStep(0f, 1f, t);
        float fovTarget = Mathf.Max(0f, maxSpeedFovDegrees) * fov01;
        float ramp = Mathf.Max(0.05f, maxSpeedFovRampSeconds);
        bool falling = fovTarget < _maxSpeedFovCurrent;
        // Rise can stay quick. Fade-out settles — a short ramp cannot yank the extra FOV off.
        float smooth = falling ? Mathf.Max(1.25f, ramp) : ramp * 0.5f;
        _maxSpeedFovCurrent = Mathf.SmoothDamp(_maxSpeedFovCurrent, fovTarget, ref _maxSpeedFovVel, smooth, Mathf.Infinity, dt);
        if (_maxSpeedFovCurrent < 0f)
            _maxSpeedFovCurrent = 0f;
    }

    private void UpdateBoostLines(bool wantLines, float dt)
    {
        if (wantLines)
        {
            _boostVfxLingerTimer = Mathf.Max(0f, boostVfxLingerSeconds);

            if (!_boostVfxPlaying)
            {
                _boostVfxPlaying = true;
                if (boostVFXObject != null)
                {
                    if (_boostPS != null)
                        _boostPS.Play(true);
                    else
                        boostVFXObject.SetActive(true);
                }
            }
            return;
        }

        if (!_boostVfxPlaying)
            return;

        if (_boostVfxLingerTimer > 0f)
        {
            _boostVfxLingerTimer -= dt;
            return;
        }

        StopBoostVfxParticles(hardClear: false);
    }

    private void StopBoostVfxParticles(bool hardClear = true)
    {
        _boostVfxPlaying = false;
        _boostVfxLingerTimer = 0f;

        if (boostVFXObject == null)
            return;

        if (_boostPS != null)
        {
            // Soft stop: stop spawning new particles but let already-spawned lines live out their lifetime
            // (graceful trail-off). Hard clear wipes them instantly (used on crash).
            _boostPS.Stop(true, hardClear
                ? ParticleSystemStopBehavior.StopEmittingAndClear
                : ParticleSystemStopBehavior.StopEmitting);
        }
        else
        {
            boostVFXObject.SetActive(false);
        }
    }

    private void UpdateDriftPresentation(float dt)
    {
        EnsureDriftPresentation();

        bool drifting = car != null && car.IsDrifting;
        float charge = drifting ? Mathf.Clamp01(car.DriftHeldBoostHoldFillNormalized) : 0f;
        if (drifting)
            _driftChargeSmoothed = charge;

        float vigTarget = 0f;
        if (enableDriftVignette && drifting)
            vigTarget = Mathf.Lerp(driftVignetteAtZeroCharge, driftVignetteAtFullCharge, _driftChargeSmoothed);

        float vigRamp = vigTarget > _driftVignetteCurrent
            ? Mathf.Max(0.01f, driftVignetteRampIn)
            : Mathf.Max(0.01f, driftVignetteRampOut);
        _driftVignetteCurrent = Mathf.Lerp(_driftVignetteCurrent, vigTarget, 1f - Mathf.Exp(-dt / vigRamp));
        ApplyDriftVignette(_driftVignetteCurrent);
        bool wantLines = enableDriftSpeedLines && drifting;
        if (wantLines)
        {
            _driftVfxLingerTimer = Mathf.Max(0f, driftVfxLingerSeconds);
            ApplyDriftLineParams(_driftChargeSmoothed);

            if (!_driftVfxPlaying && _driftPS != null)
            {
                _driftVfxPlaying = true;
                if (driftVFXObject != null && !driftVFXObject.activeSelf)
                    driftVFXObject.SetActive(true);
                _driftPS.Play(true);
            }
            return;
        }

        if (!_driftVfxPlaying)
            return;

        if (_driftVfxLingerTimer > 0f)
        {
            _driftVfxLingerTimer -= dt;
            ApplyDriftLineParams(_driftChargeSmoothed);
            return;
        }

        StopDriftVfxParticles(hardClear: false);
    }

    private void EnsureDriftPresentation()
    {
        if (enableDriftVignette && !_driftVignetteReady)
            TryBindDriftVignette();

        if (!enableDriftSpeedLines || _driftPS != null)
            return;

        if (driftVFXObject == null && boostVFXObject != null)
        {
            Transform parent = boostVFXObject.transform.parent;
            driftVFXObject = Instantiate(boostVFXObject, parent);
            driftVFXObject.name = "DriftVFX";
            driftVFXObject.hideFlags = HideFlags.DontSave;
            driftVFXObject.transform.localPosition = boostVFXObject.transform.localPosition;
            driftVFXObject.transform.localRotation = boostVFXObject.transform.localRotation;
            driftVFXObject.transform.localScale = boostVFXObject.transform.localScale;
        }

        if (driftVFXObject == null)
            return;

        _driftPS = driftVFXObject.GetComponent<ParticleSystem>();
        if (_driftPS == null)
            return;

        _driftPS.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        ApplyDriftLineParams(0f);
    }

    private void TryBindDriftVignette()
    {
        if (_driftVignetteReady)
            return;

        Volume volume = driftVignetteVolume;
        if (volume == null)
            volume = FindObjectOfType<Volume>();
        if (volume == null)
            return;

        VolumeProfile profile = volume.profile;
        if (profile == null)
            return;

        if (!profile.TryGet(out _driftVignette))
            _driftVignette = profile.Add<Vignette>(true);

        if (_driftVignette == null)
            return;

        _driftVignette.active = true;
        _driftVignette.intensity.overrideState = true;
        _driftVignette.smoothness.overrideState = true;
        _driftVignette.color.overrideState = true;
        _driftVignette.rounded.overrideState = true;
        _driftVignetteReady = true;
        driftVignetteVolume = volume;
    }

    private void ApplyDriftLineParams(float charge01)
    {
        if (_driftPS == null)
            return;

        charge01 = Mathf.Clamp01(charge01);

        var main = _driftPS.main;
        main.startColor = driftLineColor;
        main.startSpeed = Mathf.Lerp(driftLineSpeedAtZeroCharge, driftLineSpeedAtFullCharge, charge01);
        main.simulationSpeed = Mathf.Lerp(driftLineSimSpeedAtZeroCharge, driftLineSimSpeedAtFullCharge, charge01);
        main.startSize3D = true;
        main.startSizeXMultiplier = driftLineSizeMultiplier;
        main.startSizeYMultiplier = driftLineSizeMultiplier;
        main.startSizeZMultiplier = driftLineSizeMultiplier;

        var emission = _driftPS.emission;
        emission.rateOverTime = Mathf.Lerp(driftLineEmissionAtZeroCharge, driftLineEmissionAtFullCharge, charge01);
    }

    private void ApplyDriftVignette(float intensity)
    {
        if (!_driftVignetteReady && enableDriftVignette)
            TryBindDriftVignette();
        if (_driftVignette == null)
            return;

        _driftVignette.intensity.value = Mathf.Clamp01(intensity);
        _driftVignette.smoothness.value = Mathf.Clamp(driftVignetteSmoothness, 0.01f, 1f);
        _driftVignette.color.value = driftVignetteColor;
        _driftVignette.rounded.value = driftVignetteRounded;
    }

    private void StopDriftVfxParticles(bool hardClear = true)
    {
        _driftVfxPlaying = false;
        _driftVfxLingerTimer = 0f;

        if (_driftPS == null)
            return;

        _driftPS.Stop(true, hardClear
            ? ParticleSystemStopBehavior.StopEmittingAndClear
            : ParticleSystemStopBehavior.StopEmitting);
    }

    private float ComputeSpeedFovTarget()
    {
        if (!useSpeedBasedFOV || car == null)
            return defaultFOV;

        float speed = _fovSpeedSmoothed >= 0f ? _fovSpeedSmoothed : car.CurrentSpeed;
        float norm = Mathf.InverseLerp(fovSpeedMin, fovSpeedMax, speed);
        return Mathf.Lerp(fovAtMinSpeed, fovAtMaxSpeed, norm);
    }

    private void UpdateBoostFovOffset(float dt)
    {
        float rampSeconds = _boostFovOffsetTarget > _boostFovOffsetCurrent
            ? Mathf.Max(0.01f, boostFovRampIn)
            : Mathf.Max(0.01f, boostFovRampOut > 0f ? boostFovRampOut : 0.2f);

        float t = 1f - Mathf.Exp(-dt / rampSeconds);
        _boostFovOffsetCurrent = Mathf.Lerp(_boostFovOffsetCurrent, _boostFovOffsetTarget, t);
    }

    private void UpdateDriftFovOffset(float dt)
    {
        // Hold drift zoom through a barrel roll. Charge and ground contact flicker while the car is sideways.
        if (car != null && car.IsInAirTrickMode)
            return;

        // Negative FOV = zoom in. Scales with drift charge while actively drifting.
        float driftTarget = car != null && car.IsDrifting
            ? -Mathf.Max(0f, driftZoomInDeltaFOV)
                * Mathf.Lerp(0.45f, 1f, Mathf.Clamp01(car.DriftCharge))
                * Mathf.Clamp01(car.DriftGroundFeel)
            : 0f;

        float rampSeconds = driftTarget < _driftFovOffsetCurrent
            ? Mathf.Max(0.01f, driftFovRampIn)
            : Mathf.Max(0.01f, driftFovRampOut);

        float t = 1f - Mathf.Exp(-dt / rampSeconds);
        _driftFovOffsetCurrent = Mathf.Lerp(_driftFovOffsetCurrent, driftTarget, t);
    }

    private void UpdateUnifiedAutoFov(float dt)
    {
        if (cam == null || _fovAnimating)
            return;

        if (car != null && car.IsInAirTrickMode)
        {
            if (!_suppressAutoFov)
                cam.fieldOfView = _speedFovCurrent;
            return;
        }

        if (_subscribedCar != null)
        {
            UpdateMaxSpeedPresentation(_subscribedCar.SpeedToMax01, dt);
            SyncBoostPresentation(_subscribedCar.IsBoostPresentationActive, dt);
        }

        UpdateBoostFovOffset(dt);
        UpdateDriftFovOffset(dt);

        // Physics speed steps at the fixed rate; filter it so the FOV doesn't stair-step every frame.
        float rawSpeed = car != null ? car.CurrentSpeed : 0f;
        if (_fovSpeedSmoothed < 0f)
            _fovSpeedSmoothed = rawSpeed;
        _fovSpeedSmoothed = Mathf.Lerp(_fovSpeedSmoothed, rawSpeed, 1f - Mathf.Exp(-5f * dt));

        float baseTarget = useSpeedBasedFOV ? ComputeSpeedFovTarget() : defaultFOV;

        float speedNorm = useSpeedBasedFOV && car != null
            ? Mathf.InverseLerp(fovSpeedMin, fovSpeedMax, _fovSpeedSmoothed)
            : 0f;
        float boostScale = Mathf.Lerp(1f, 1f - boostFovOffsetSpeedFalloff, speedNorm);
        float combinedTarget = baseTarget + _boostFovOffsetCurrent * boostScale + _driftFovOffsetCurrent + _airCamFovOffset + _maxSpeedFovCurrent;
        _speedFovCurrent = Mathf.Lerp(_speedFovCurrent, combinedTarget, 1f - Mathf.Exp(-speedFovSmooth * dt));

        if (!_suppressAutoFov)
            cam.fieldOfView = _speedFovCurrent;
    }

    private void LateUpdate()
    {
        if (target == null) return;

        // Impact hold: leave the camera exactly where the hit frame put it.
        if (_impactFramesHeld)
            return;

        UpdateGrappleCamera(Time.deltaTime);

        // Follow from the unshaken, un-pulled pose so last frame's shake and void-wall
        // close-up aren't fed back into the chase lerp.
        transform.position -= _lastCamShakeOffset;
        _lastCamShakeOffset = Vector3.zero;
        if (_voidFreeRotValid)
        {
            transform.position -= _voidBarrierOffset;
            transform.rotation = _voidFreeRot;
        }
        _voidBarrierOffset = Vector3.zero;

        Vector3 fallbackFlat = smoothedForward.sqrMagnitude > 0.0001f
            ? smoothedForward
            : (_prevTargetForwardFlat.sqrMagnitude > 0.0001f ? _prevTargetForwardFlat : Vector3.forward);
        Vector3 targetForwardFlat = FlattenForward(target.forward, fallbackFlat);

        if (smoothedForward == Vector3.zero)
            smoothedForward = targetForwardFlat;

        // Hold look-behind (R3 / C): instantaneous 180° flip of the current view.
        bool lookBehindHeld = RacingInputReader.Instance != null && RacingInputReader.Instance.LookBehindHeld;
        bool lookBehindEdge = lookBehindHeld != _lookBehindHeld;
        Vector3 chaseForwardFlat = targetForwardFlat;
        if (lookBehindHeld)
        {
            if (lookBehindEdge)
            {
                // Press: flip whatever heading the player is seeing right now.
                Vector3 viewFlat = FlattenForward(
                    _voidFreeRotValid ? (_voidFreeRot * Vector3.forward) : transform.forward,
                    smoothedForward.sqrMagnitude > 0.0001f ? smoothedForward : targetForwardFlat);
                chaseForwardFlat = -viewFlat;
                smoothedForward = chaseForwardFlat;
            }
            else
            {
                // Hold: stay in reverse chase relative to the car.
                chaseForwardFlat = -targetForwardFlat;
                if (lookBehindInstant)
                    smoothedForward = chaseForwardFlat;
            }
        }
        else if (lookBehindEdge)
        {
            chaseForwardFlat = targetForwardFlat;
            if (lookBehindInstant)
                smoothedForward = targetForwardFlat;
        }
        _lookBehindHeld = lookBehindHeld;

        // Smoothed: the multiplier reads the camera's own view, so an instant value can feed back and wobble.
        _offCenterLagMul = Mathf.Lerp(_offCenterLagMul, ComputeOffCenterLagMultiplier(), 1f - Mathf.Exp(-6f * Time.deltaTime));

        UpdateAirJumpCamera(Time.deltaTime);
        UpdateAirborneSoftLockBlend(Time.deltaTime);

        bool inAirTrickMode = enableTrickCameraFreeze && car != null && car.IsInAirTrickMode;

        if (inAirTrickMode && !_wasInAirTrickMode)
            CaptureTrickCameraLock();

        if (!inAirTrickMode && _wasInAirTrickMode)
            BeginTrickCameraRelease(chaseForwardFlat);

        _wasInAirTrickMode = inAirTrickMode;

        bool useTrickLockPose = inAirTrickMode;

        // Only blend INTO trick lock while actively tricking.
        if (inAirTrickMode)
        {
            _trickCameraBlend = Mathf.Lerp(
                _trickCameraBlend,
                1f,
                1f - Mathf.Exp(-trickCameraBlendInSpeed * Time.deltaTime));
        }

        bool fullyLocked = useTrickLockPose && _trickCameraBlend >= 0.995f;
        float blendT = Mathf.SmoothStep(0f, 1f, _trickCameraBlend);

        Vector3 basePos;
        Quaternion baseRot;
        if (fullyLocked)
        {
            smoothedForward = _trickLockForward;
            basePos = ComputeTrickPositionFollow();
            baseRot = AirLockDesired(_trickLockRotation, basePos);
        }
        else if (useTrickLockPose && _trickCameraBlend > 0.001f)
        {
            // Blending into freeze only — mix toward locked pose.
            ComputeNormalFollow(chaseForwardFlat, out Vector3 normalPos, out Quaternion normalRot);
            Vector3 trickPos = ComputeTrickPositionFollow();
            basePos = Vector3.Lerp(normalPos, trickPos, blendT);
            Quaternion trickAimed = AirLockDesired(_trickLockRotation, basePos);
            baseRot = Quaternion.Slerp(normalRot, trickAimed, blendT);
        }
        else
        {
            // Normal follow (including mid-air / post-landing trick release).
            ComputeNormalFollow(chaseForwardFlat, out basePos, out baseRot);
        }

        // Instant look-behind: hard-snap pose so follow lag cannot soften the 180°.
        if (lookBehindInstant && (lookBehindHeld || lookBehindEdge) && !fullyLocked)
        {
            SnapChasePose(chaseForwardFlat, out basePos, out baseRot);
            smoothedForward = chaseForwardFlat;
            _prevTargetForwardFlat = chaseForwardFlat;
        }

        Vector3 freePos = basePos;
        Quaternion freeRot = baseRot;
        ApplyVoidWallBarrier(ref basePos, ref baseRot);
        _voidBarrierOffset = basePos - freePos;
        _voidFreeRot = freeRot;
        _voidFreeRotValid = true;

        Vector3 shakeOffset = ComputeShakeOffset(baseRot) + ComputeDriftTremorOffset(baseRot);

        transform.position = basePos + shakeOffset;
        _lastCamShakeOffset = shakeOffset;
        transform.rotation = baseRot;

        UpdateFOV(Time.deltaTime);
        UpdateDriftPresentation(Time.deltaTime);

        if (cam != null && car != null)
            UpdateUnifiedAutoFov(Time.deltaTime);

        if (!fullyLocked)
            _prevTargetForwardFlat = chaseForwardFlat;

        HandleMapPeekInput();
    }

    private static Vector3 FlattenForward(Vector3 forward, Vector3 fallbackFlat)
    {
        Vector3 flat = forward;
        flat.y = 0f;
        if (flat.sqrMagnitude < 0.0001f)
        {
            flat = fallbackFlat;
            flat.y = 0f;
            if (flat.sqrMagnitude < 0.0001f)
                flat = Vector3.forward;
        }
        return flat.normalized;
    }

    private Vector3 FollowOffset
    {
        get
        {
            Vector3 o = offset;
            o.y += _airCamYOffset + _grappleCamY;
            return o;
        }
    }

    private void UpdateGrappleCamera(float dt)
    {
        if (dt <= 0f)
            return;

        if (_grappleHook == null && car != null)
            _grappleHook = car.GetComponent<GrappleHook>();

        bool pulling = _grappleHook != null && _grappleHook.IsPulling;
        float tier = pulling ? _grappleHook.FlowTierScale : 1f;
        float targetY = pulling ? -Mathf.Max(0f, grapplePullDropY) * tier : 0f;
        float smooth = pulling
            ? Mathf.Max(0.02f, grapplePullDropInSeconds)
            : Mathf.Max(0.05f, grapplePullDropOutSeconds);
        _grappleCamY = Mathf.SmoothDamp(_grappleCamY, targetY, ref _grappleCamYVel, smooth, Mathf.Infinity, dt);
        if (!pulling && Mathf.Abs(_grappleCamY) < 0.001f)
        {
            _grappleCamY = 0f;
            _grappleCamYVel = 0f;
        }
    }

    private void ResetAirJumpCameraImmediate()
    {
        _airCamYOffset = 0f;
        _airCamFovOffset = 0f;
        _airCamWasGrounded = true;
        _airCamHadJump = false;
        _airCamLastVy = 0f;
        _airCamJumpSpeed = 0f;
        _landingPunchPhase = 0;
        _landingPunchElapsed = 0f;
        _landingPunchTargetY = 0f;
    }

    private void UpdateAirJumpCamera(float dt)
    {
        if (dt <= 0f) return;
        if (car != null && car.IsInAirTrickMode)
            return;

        bool crashLocked = car != null && (car.IsInCrash || car.IsReorienting);
        bool grounded = car == null || car.IsGrounded;
        float airTime = car != null ? car.AirborneSeconds : 0f;
        float vy = car != null ? car.VerticalSpeed : 0f;
        // Ramp-lip / trick grounded flicker still has upward speed — not a landing.
        bool stillRising = vy > 1.75f;

        if (!grounded || stillRising)
        {
            _airCamLastVy = vy;
            if (car != null)
                _airCamJumpSpeed = Mathf.Max(_airCamJumpSpeed, car.CurrentSpeed);
        }

        bool jumpAir = enableAirJumpCamera
            && car != null
            && !crashLocked
            && ((!grounded && airTime >= airCamMinAirborneSeconds) || (_airCamHadJump && stillRising));

        float speed01 = AirJumpSpeed01(_airCamJumpSpeed);

        float yTarget = 0f;
        float fovTarget = 0f;
        if (jumpAir)
        {
            _airCamHadJump = true;
            float rise01 = Mathf.InverseLerp(-airCamVertRef, airCamVertRef, vy);
            float riseY = Mathf.Lerp(airCamRiseYMin, airCamRiseYMax, speed01);
            float dropY = Mathf.Lerp(airCamDropYMin, airCamDropYMax, speed01);
            // Climbing (rise01 = 1) uses the downward pose. Falling uses the upward pose.
            yTarget = Mathf.Lerp(riseY, dropY, rise01);
            fovTarget = airCamFovKick * Mathf.Lerp(0.45f, 1f, speed01) * Mathf.Lerp(0.3f, 1f, rise01);
        }

        bool justLanded = enableAirJumpCamera
            && grounded
            && !stillRising
            && !_airCamWasGrounded
            && _airCamHadJump
            && !crashLocked;
        if (justLanded)
        {
            float strength = Mathf.Lerp(airCamShakeStrengthMin, airCamShakeStrengthMax, speed01);
            StartShake(airCamLandingShakeDuration, strength, airCamLandingShakeVibrato, airCamLandingShakeRandomness);

            float punchY = Mathf.Lerp(airCamLandingPunchYMin, airCamLandingPunchYMax, speed01);
            _landingPunchTargetY = _airCamYOffset + punchY;
            _airCamYOffset = Mathf.Lerp(_airCamYOffset, _landingPunchTargetY, 0.65f);
            _landingPunchPhase = 1;
            _landingPunchElapsed = 0f;
        }

        if (crashLocked && _landingPunchPhase != 0)
        {
            _landingPunchPhase = 0;
            _landingPunchElapsed = 0f;
            _landingPunchTargetY = 0f;
        }

        _airCamWasGrounded = grounded && !stillRising;
        if (grounded && !stillRising)
        {
            _airCamHadJump = false;
            _airCamJumpSpeed = 0f;
        }

        float fovRamp = jumpAir ? airCamBlendInSeconds : airCamBlendOutSeconds;
        float fovT = 1f - Mathf.Exp(-dt / Mathf.Max(0.05f, fovRamp));
        _airCamFovOffset = Mathf.Lerp(_airCamFovOffset, fovTarget, fovT);

        if (_landingPunchPhase == 1)
        {
            float remain = Mathf.Max(0.0001f, airCamLandingPunchInSeconds - _landingPunchElapsed);
            _airCamYOffset = Mathf.MoveTowards(_airCamYOffset, _landingPunchTargetY,
                Mathf.Abs(_landingPunchTargetY - _airCamYOffset) * (dt / remain));
            _landingPunchElapsed += dt;
            if (_landingPunchElapsed >= airCamLandingPunchInSeconds
                || Mathf.Abs(_airCamYOffset - _landingPunchTargetY) <= 0.008f)
            {
                _airCamYOffset = _landingPunchTargetY;
                _landingPunchPhase = 2;
                _landingPunchElapsed = 0f;
            }
            return;
        }

        if (_landingPunchPhase == 2)
        {
            float yT = 1f - Mathf.Exp(-dt / Mathf.Max(0.05f, airCamLandingPunchOutSeconds));
            _airCamYOffset = Mathf.Lerp(_airCamYOffset, 0f, yT);
            _landingPunchElapsed += dt;
            if (_landingPunchElapsed >= airCamLandingPunchOutSeconds && Mathf.Abs(_airCamYOffset) <= 0.01f)
            {
                _airCamYOffset = 0f;
                _landingPunchPhase = 0;
                _landingPunchElapsed = 0f;
            }
            return;
        }

        float yRamp = jumpAir ? airCamBlendInSeconds : airCamBlendOutSeconds;
        float yTBlend = 1f - Mathf.Exp(-dt / Mathf.Max(0.05f, yRamp));
        _airCamYOffset = Mathf.Lerp(_airCamYOffset, yTarget, yTBlend);
    }

    private float AirJumpSpeed01(float speed)
    {
        float min = airCamSpeedMin;
        float max = Mathf.Max(min + 0.01f, airCamSpeedMax);
        return Mathf.InverseLerp(min, max, speed);
    }

    private void CaptureTrickCameraLock()
    {
        Vector3 forward = smoothedForward.sqrMagnitude > 0.0001f
            ? FlattenForward(smoothedForward, Vector3.forward)
            : FlattenForward(target.forward, _prevTargetForwardFlat);

        _trickLockForward = forward;

        Vector3 e = Quaternion.LookRotation(forward, Vector3.up).eulerAngles;
        e.x = cameraPitch;
        e.z = 0f;
        _trickLockRotation = Quaternion.Euler(e);
    }

    /// <summary>
    /// Leave trick lock without a hard snap: start from the locked heading, use a fast
    /// catch-up lag briefly, then settle back into the default Rotation Lag.
    /// Used as soon as tricking stops — including still airborne.
    /// </summary>
    private void BeginTrickCameraRelease(Vector3 targetForwardFlat)
    {
        _trickCameraBlend = 0f;
        _currentZRoll = 0f;
        _prevTargetForwardFlat = targetForwardFlat;
        smoothedForward = _trickLockForward;
        _postTrickReleaseActive = true;
        _postTrickLag = Mathf.Max(trickReleaseCatchupLag, rotationLag);
    }

    private Vector3 ComputeTrickPositionFollow()
    {
        Quaternion lockYaw = Quaternion.LookRotation(_trickLockForward, Vector3.up);
        Vector3 desiredPos = target.position + lockYaw * FollowOffset;
        float follow = positionFollowSpeed * _offCenterLagMul;
        return Vector3.Lerp(transform.position, desiredPos, follow * Time.deltaTime);
    }

    /// <summary>Hard chase pose for look-behind — no position/rotation lag.</summary>
    private void SnapChasePose(Vector3 chaseForwardFlat, out Vector3 basePos, out Quaternion baseRot)
    {
        if (chaseForwardFlat.sqrMagnitude < 0.0001f)
            chaseForwardFlat = Vector3.forward;
        chaseForwardFlat.y = 0f;
        if (chaseForwardFlat.sqrMagnitude < 0.0001f)
            chaseForwardFlat = Vector3.forward;
        chaseForwardFlat.Normalize();

        Quaternion yawOnly = Quaternion.LookRotation(chaseForwardFlat, Vector3.up);
        basePos = target.position + yawOnly * FollowOffset;
        Vector3 e = yawOnly.eulerAngles;
        e.x = cameraPitch;
        e.z = 0f;
        baseRot = AirLockDesired(Quaternion.Euler(e), basePos);
    }

    private void ComputeNormalFollow(Vector3 targetForwardFlat, out Vector3 basePos, out Quaternion baseRot)
    {
        float driftTarget = car != null && car.IsDrifting
            ? Mathf.Lerp(0.35f, 1f, Mathf.Clamp01(car.DriftCharge)) * Mathf.Clamp01(car.DriftGroundFeel)
            : 0f;
        float sharpnessRamp = driftTarget > _driftLagSharpnessBlend
            ? driftLagSharpnessRampIn
            : driftLagSharpnessRampOut;
        _driftLagSharpnessBlend = Mathf.Lerp(
            _driftLagSharpnessBlend,
            driftTarget,
            1f - Mathf.Exp(-sharpnessRamp * Time.deltaTime));

        float driftSharpness = Mathf.Lerp(1f, Mathf.Max(1f, driftLagSharpness), _driftLagSharpnessBlend);

        // Harder steer → less camera rotation lag so heading matches the car more closely.
        float steer01 = car != null ? Mathf.Clamp01(car.SteerIntensity) : 0f;
        float turnTarget = 0f;
        if (turnLagTightenFull > turnLagTightenStart + 0.0001f)
            turnTarget = Mathf.InverseLerp(turnLagTightenStart, turnLagTightenFull, steer01);
        else if (steer01 >= turnLagTightenFull)
            turnTarget = 1f;

        float turnRamp = turnTarget > _turnLagSharpnessBlend
            ? turnLagSharpnessRampIn
            : turnLagSharpnessRampOut;
        _turnLagSharpnessBlend = Mathf.Lerp(
            _turnLagSharpnessBlend,
            turnTarget,
            1f - Mathf.Exp(-turnRamp * Time.deltaTime));

        float turnSharpness = Mathf.Lerp(1f, Mathf.Max(1f, turnLagSharpness), _turnLagSharpnessBlend);

        // Drift + turn sharpness tighten every camera lag channel (position, heading, look, roll).
        float sharpness = driftSharpness * turnSharpness;
        float effectiveRotationLag = rotationLag * sharpness * _offCenterLagMul;
        float effectivePositionFollow = positionFollowSpeed * sharpness * _offCenterLagMul;
        float effectiveRotationFollow = rotationFollowSpeed * sharpness * _offCenterLagMul;
        float effectiveRollSmoothing = rollSmoothing * sharpness;

        // While entering / holding trick lock, keep orbit heading on the freeze basis.
        if (enableTrickCameraFreeze && car != null && car.IsInAirTrickMode)
        {
            smoothedForward = _trickLockForward;
            _postTrickReleaseActive = false;
        }
        else
        {
            float lag = effectiveRotationLag;
            if (_postTrickReleaseActive)
            {
                // Fast ease off the lock, then blend lag rate itself down to the normal default.
                _postTrickLag = Mathf.Lerp(
                    _postTrickLag,
                    effectiveRotationLag,
                    1f - Mathf.Exp(-trickReleaseLagReturnSpeed * Time.deltaTime));
                lag = Mathf.Max(_postTrickLag, effectiveRotationLag);

                float headingErr = Vector3.Angle(smoothedForward, targetForwardFlat);
                if (headingErr < 2.5f && Mathf.Abs(_postTrickLag - effectiveRotationLag) < 0.08f)
                {
                    _postTrickReleaseActive = false;
                    lag = effectiveRotationLag;
                }
            }

            smoothedForward = Vector3.Slerp(smoothedForward, targetForwardFlat, lag * Time.deltaTime);
        }

        Quaternion yawOnly = Quaternion.LookRotation(smoothedForward, Vector3.up);

        Vector3 desiredPos = target.position + yawOnly * FollowOffset;
        basePos = Vector3.Lerp(transform.position, desiredPos, effectivePositionFollow * Time.deltaTime);

        Vector3 e = yawOnly.eulerAngles;
        e.x = cameraPitch;

        float rollAngle = 0f;
        if (enableZRoll)
        {
            float signedYawDelta = Vector3.SignedAngle(_prevTargetForwardFlat, targetForwardFlat, Vector3.up);
            signedYawDelta = Mathf.Clamp(signedYawDelta, -45f, 45f);
            float yawRateDegPerSec = signedYawDelta / Mathf.Max(1e-6f, Time.deltaTime);
            _yawRateSmoothed = Mathf.Lerp(_yawRateSmoothed, yawRateDegPerSec, 1f - Mathf.Exp(-8f * Time.deltaTime));
            float yawNorm = Mathf.Clamp(_yawRateSmoothed / zRollYawRateDivisor, -1f, 1f);

            float sign = invertZRoll ? -1f : 1f;
            float baseRoll = yawNorm * zRollScale * 180f * sign;

            // Drift bank: signed tilt tracks turn intensity and must ease through 0 when flipping sides.
            bool driftingNow = car != null && car.IsDrifting;
            float signedTiltTarget = 0f;
            if (driftingNow)
            {
                signedTiltTarget = car.DriftSignedTurn;
            }

            // One follow the whole drift, including the reversal. Separate speeds
            // (slow unwind, then a fast cross) whip the roll as the turn changes sides.
            float tiltSmooth = driftingNow
                ? Mathf.Clamp(0.6f / Mathf.Max(0.5f, driftTiltChangeSpeed), 0.08f, 0.35f)
                : Mathf.Max(0.25f, 1f / Mathf.Max(0.2f, driftTiltReleaseSpeed));
            _driftRollSigned = Mathf.SmoothDamp(
                _driftRollSigned,
                Mathf.Clamp(signedTiltTarget, -1f, 1f),
                ref _driftRollVel,
                tiltSmooth,
                Mathf.Infinity,
                Time.deltaTime);
            float rollTarget;
            // Stay on the drift bank through 0. The yaw-rate roll is a different angle,
            // and swapping to it for the center frames is a visible pop.
            if (driftingNow || Mathf.Abs(_driftRollSigned) > 0.001f)
            {
                // Hard steer into the drift → maxDriftRollDegrees; ease / flip → scales with signed tilt.
                rollTarget = sign * (maxDriftRollDegrees * _driftRollSigned);
            }
            else
            {
                // Non-drift camera roll (yaw-based).
                float lateralFactor = 0f;
                var rb = target.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    float lateralVel = Vector3.Dot(rb.velocity, target.right);
                    float lateralRaw = Mathf.Clamp01(Mathf.Abs(lateralVel) / lateralVelocityNormalization);
                    _lateralSmoothed = Mathf.Lerp(_lateralSmoothed, lateralRaw, 1f - Mathf.Exp(-8f * Time.deltaTime));
                    lateralFactor = _lateralSmoothed;
                }

                float rollAmp = 1f + (driftInfluence * lateralFactor);
                rollTarget = Mathf.Clamp(baseRoll * rollAmp, -maxRollDegrees, maxRollDegrees);
            }

            // Softer roll lerp only after drift ends; while drifting, track the signed tilt closely.
            float rollSmooth = (!driftingNow && Mathf.Abs(_driftRollSigned) > 0.001f)
                ? Mathf.Min(effectiveRollSmoothing, driftTiltRollReleaseSmooth)
                : effectiveRollSmoothing;
            _currentZRoll = Mathf.Lerp(_currentZRoll, rollTarget, 1f - Mathf.Exp(-rollSmooth * Time.deltaTime));
            rollAngle = _currentZRoll;
        }

        e.z = rollAngle;
        Quaternion desiredRot = AirLockDesired(Quaternion.Euler(e), basePos);
        baseRot = Quaternion.Slerp(transform.rotation, desiredRot, effectiveRotationFollow * Time.deltaTime);
    }

    private void UpdateAirborneSoftLockBlend(float dt)
    {
        bool airborne = car != null
            && !car.IsGrounded
            && car.AirborneSeconds >= airSoftLockMinAirborneSeconds;
        float target = airborne ? Mathf.Clamp01(airSoftLockStrength) : 0f;
        float smooth = Mathf.Max(0.05f, airSoftLockSmoothSeconds);
        _airSoftLockBlend = Mathf.SmoothDamp(
            _airSoftLockBlend,
            target,
            ref _airSoftLockVel,
            smooth,
            Mathf.Infinity,
            dt);
        if (!airborne && _airSoftLockBlend < 0.001f)
        {
            _airSoftLockBlend = 0f;
            _airSoftLockVel = 0f;
        }
    }

    /// <summary>
    /// Mix the chase angle toward a look at the car prefab's first child.
    /// The blend is the lock amount itself (0.25 stays a quarter of the way there),
    /// so it does not tighten further on later frames.
    /// </summary>
    private Quaternion AirLockDesired(Quaternion chaseDesired, Vector3 fromPos)
    {
        if (_airSoftLockBlend <= 0.0001f || target == null)
            return chaseDesired;

        Transform aim = VoidWallAimPoint();
        Vector3 toCar = aim.position - fromPos;
        if (toCar.sqrMagnitude < 0.04f)
            return chaseDesired;

        Quaternion look = Quaternion.LookRotation(toCar, Vector3.up);
        return Quaternion.Slerp(chaseDesired, look, _airSoftLockBlend);
    }

    /// <summary>
    /// Hold the frame when the tank first runs dry, then let time resume.
    /// <paramref name="holdMultiplier"/> is 2 when a crash emptied the tank.
    /// A pause that is already up (results, menu) is left alone.
    /// </summary>
    public void PlayOutOfFuelImpactFrames(float holdMultiplier = 1f)
    {
        if (_impactFramesCR != null)
            return;
        if (TimeScaleHub.IsPaused)
            return;

        float hold = Mathf.Max(0f, impactFramesMaxSeconds) * Mathf.Max(1f, holdMultiplier);
        if (hold <= 0.0001f)
            return;

        _impactFramesCR = StartCoroutine(ImpactFramesRoutine(hold));
    }

    private IEnumerator ImpactFramesRoutine(float holdSeconds)
    {
        // One rendered frame of the empty-tank static, then the hold.
        ImpactStaticLocked = true;
        yield return null;
        _impactFramesHeld = true;
        ImpactFramesHeld = true;
        TimeScaleHub.BeginPause(this);
        yield return new WaitForSecondsRealtime(holdSeconds);
        _impactFramesCR = null;
        ReleaseObstacleImpactPause();
    }

    private void EndObstacleImpactFrames()
    {
        if (_impactFramesCR != null)
        {
            StopCoroutine(_impactFramesCR);
            _impactFramesCR = null;
        }
        ReleaseObstacleImpactPause();
    }

    private void ReleaseObstacleImpactPause()
    {
        ImpactFramesHeld = false;
        ImpactStaticLocked = false;
        if (!_impactFramesHeld)
            return;
        _impactFramesHeld = false;
        TimeScaleHub.EndPause(this);
    }

    /// <summary>
    /// While the default chase pose would sit inside the wall, ease the camera forward
    /// toward a closer pose. It stops well behind the car and lets the wall pass.
    /// Both the move in and the return ease over Void Wall Pose Smooth seconds.
    /// </summary>
    private void ApplyVoidWallBarrier(ref Vector3 basePos, ref Quaternion baseRot)
    {
        float dt = Time.deltaTime;
        // A hitch frame has no scaled time, but a real pause (dialogue, results) must hold the camera.
        if (dt < 1e-5f && Time.timeScale > 1e-4f)
            dt = Time.unscaledDeltaTime;

        float rawPull = 0f;
        var wall = RacingVoidWall.Instance;
        Vector3 origin = default;
        Vector3 planeFwd = Vector3.forward;
        bool havePlane = wall != null && target != null
            && wall.TryGetCameraStopPlane(out origin, out planeFwd);

        if (havePlane)
        {
            Vector3 chaseFwd = smoothedForward.sqrMagnitude > 1e-6f
                ? smoothedForward.normalized
                : FlattenForward(target.forward, Vector3.forward);
            Quaternion yawOnly = Quaternion.LookRotation(chaseFwd, Vector3.up);
            Vector3 desired = target.position + yawOnly * FollowOffset;

            float height = desired.y - target.position.y;
            if (height < 0.5f)
                height = Mathf.Max(0.5f, offset.y);

            float drop = Mathf.Max(0f, voidWallCloseDrop);
            float minY = target.position.y + 0.5f;
            // Past this distance the wall is allowed to sweep by the camera.
            float behind = Mathf.Max(0f, voidWallMinBack);
            Vector3 parked = target.position - chaseFwd * behind;
            parked.y = Mathf.Max(minY, target.position.y + height - drop);

            float gap = Mathf.Max(0.35f, voidWallClearance);
            float sideDesired = Vector3.Dot(desired - origin, planeFwd);
            float slide = Mathf.Max(0.8f, Vector3.Dot(chaseFwd, desired - parked));
            rawPull = Mathf.Clamp01((gap - sideDesired) / slide);
            float irisClearance = gap + Mathf.Max(0f, voidWallIrisLeadMeters);
            _voidWallIrisPull = Mathf.Clamp01((irisClearance - sideDesired) / slide);
            if (rawPull > 0f)
                _voidHoldLocal = parked - target.position;
        }
        else
        {
            _voidWallIrisPull = 0f;
        }

        _voidWallRawPull = rawPull;

        float smooth = Mathf.Clamp(voidWallPoseSmooth, 0.35f, 1.6f);
        _voidWallPull = Mathf.SmoothDamp(_voidWallPull, rawPull, ref _voidWallPullVel, smooth, Mathf.Infinity, dt);
        if (_voidWallPull < 0.001f && rawPull <= 0f)
        {
            _voidWallPull = 0f;
            _voidWallPullVel = 0f;
            _voidWallRawPull = 0f;
            if (_voidWallIrisPull < 0.001f)
                _voidWallIrisPull = 0f;
            return;
        }

        Vector3 held = target.position + _voidHoldLocal;
        basePos = Vector3.Lerp(basePos, held, _voidWallPull);

        Transform aimPoint = VoidWallAimPoint();
        Vector3 toCar = aimPoint.position - basePos;
        if (toCar.sqrMagnitude < 0.04f)
            return;

        float bend = _voidWallPull * _voidWallPull * (3f - 2f * _voidWallPull);
        Quaternion look = Quaternion.LookRotation(toCar, Vector3.up);
        baseRot = Quaternion.Slerp(baseRot, look, bend);
    }

    private Transform VoidWallAimPoint()
    {
        if (_voidAimChild == null || _voidAimChild.parent != target)
            _voidAimChild = target.childCount > 0 ? target.GetChild(0) : target;
        return _voidAimChild;
    }

    /// <summary>
    /// 1 = normal lag. Rises toward Off Center Lag Sharpness as the car moves away from
    /// screen center (or behind the camera). Deadzone keeps typical racing framing untouched.
    /// </summary>
    private float ComputeOffCenterLagMultiplier()
    {
        Camera usedCam = cam != null ? cam : Camera.main;
        if (usedCam == null || target == null)
            return 1f;

        Vector3 vp = usedCam.WorldToViewportPoint(target.position);
        float off;
        if (vp.z <= 0.05f)
        {
            off = 1f;
        }
        else
        {
            float dx = (vp.x - 0.5f) * 2f;
            float dy = (vp.y - 0.5f) * 2f;
            float dist = Mathf.Sqrt(dx * dx + dy * dy);
            float full = Mathf.Max(offCenterLagStart + 0.01f, offCenterLagFull);
            off = Mathf.InverseLerp(offCenterLagStart, full, dist);
        }

        return Mathf.Lerp(1f, Mathf.Max(1f, offCenterLagSharpness), off);
    }

    private Vector3 ComputeShakeOffset(Quaternion baseRot)
    {
        if (shakeTimer <= 0f || shakeDuration <= 0f || shakeStrength <= 0f)
        {
            if (!_persistentShake)
                shakeTimer = 0f;
            return Vector3.zero;
        }

        // Persistent finish-tunnel shake must keep moving while timeScale is 0 on the results screen.
        float dt = _persistentShake ? Time.unscaledDeltaTime : Time.deltaTime;
        if (dt < 0f) dt = 0f;

        float amplitude;
        if (_persistentShake)
        {
            // Hold full strength; advance a free-running clock for the oscillator.
            shakeTimer += dt;
            float elapsed = shakeTimer;
            amplitude = 1f;

            float frequency = Mathf.Max(1, shakeVibrato);
            float angle = (elapsed + shakeSeed) * frequency * Mathf.PI * 2f;
            Vector2 osc = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));

            if (shakeRandomness > 0f)
            {
                float r1 = Mathf.PerlinNoise(shakeSeed, elapsed * 10f) * 2f - 1f;
                float r2 = Mathf.PerlinNoise(shakeSeed + 37.1f, elapsed * 10f) * 2f - 1f;
                osc += new Vector2(r1, r2) * (shakeRandomness / 180f);
            }

            if (osc.sqrMagnitude > 0.0001f)
                osc.Normalize();

            Vector3 right = baseRot * Vector3.right;
            Vector3 up = baseRot * Vector3.up;
            return (right * osc.x + up * osc.y) * (shakeStrength * amplitude);
        }

        shakeTimer -= dt;
        float remaining = Mathf.Max(0f, shakeTimer);
        float elapsedFade = Mathf.Clamp(shakeDuration - remaining, 0f, shakeDuration);
        float t = shakeDuration > 0f ? (elapsedFade / shakeDuration) : 1f;
        amplitude = 1f - t;
        amplitude *= amplitude;

        float frequencyFade = Mathf.Max(1, shakeVibrato);
        float angleFade = (elapsedFade + shakeSeed) * frequencyFade * Mathf.PI * 2f;
        Vector2 oscFade = new Vector2(Mathf.Cos(angleFade), Mathf.Sin(angleFade));

        if (shakeRandomness > 0f)
        {
            float r1 = Mathf.PerlinNoise(shakeSeed, elapsedFade * 10f) * 2f - 1f;
            float r2 = Mathf.PerlinNoise(shakeSeed + 37.1f, elapsedFade * 10f) * 2f - 1f;
            oscFade += new Vector2(r1, r2) * (shakeRandomness / 180f);
        }

        if (oscFade.sqrMagnitude > 0.0001f)
            oscFade.Normalize();

        Vector3 rightFade = baseRot * Vector3.right;
        Vector3 upFade = baseRot * Vector3.up;
        return (rightFade * oscFade.x + upFade * oscFade.y) * (shakeStrength * amplitude);
    }

    private Vector3 ComputeDriftTremorOffset(Quaternion baseRot)
    {
        // Tremor follows smoothed drift-bank intensity (not charge alone), so side flips ease out/in.
        float driftTarget = Mathf.Abs(_driftRollSigned);
        if (car != null && car.IsDrifting)
            driftTarget *= Mathf.Lerp(0.55f, 1f, Mathf.Clamp01(car.DriftCharge)) * Mathf.Clamp01(car.DriftGroundFeel);

        _driftTremorBlend = Mathf.Lerp(
            _driftTremorBlend,
            driftTarget,
            1f - Mathf.Exp(-driftTremorResponse * Time.deltaTime));

        if (_driftTremorBlend <= 0.001f || driftTremorStrength <= 0f || driftTremorFrequency <= 0f)
            return Vector3.zero;

        float sampleTime = Time.time * driftTremorFrequency;
        float x = Mathf.PerlinNoise(_driftTremorSeed, sampleTime) * 2f - 1f;
        float y = Mathf.PerlinNoise(_driftTremorSeed + 37.1f, sampleTime) * 2f - 1f;
        Vector3 right = baseRot * Vector3.right;
        Vector3 up = baseRot * Vector3.up;
        return (right * x + up * y) * (driftTremorStrength * _driftTremorBlend);
    }

    public void SetTarget(Transform t)
    {
        SetTarget(t, snapImmediate: false);
    }

    public void SetTarget(Transform t, bool snapImmediate)
    {
        target = t;
        smoothedForward = Vector3.zero;
        _trickCameraBlend = 0f;
        _wasInAirTrickMode = false;
        _postTrickReleaseActive = false;
        _offCenterLagMul = 1f;
        _airSoftLockBlend = 0f;
        _airSoftLockVel = 0f;
        ResetAirJumpCameraImmediate();
        if (car == null && t != null)
            car = t.GetComponent<CarController>() ?? t.GetComponentInParent<CarController>();

        SubscribeToCarBoosts();

        if (snapImmediate)
            SnapToTargetImmediate();
    }

    /// <summary>
    /// Instantly place the camera in its normal follow pose (no lerp from the previous run location).
    /// Used when quick-replaying so gameplay never opens mid-transition.
    /// </summary>
    public void SnapToTargetImmediate()
    {
        if (target == null) return;

        ResetAirJumpCameraImmediate();
        EndObstacleImpactFrames();
        _airSoftLockBlend = 0f;
        _airSoftLockVel = 0f;

        Vector3 flat = FlattenForward(target.forward, Vector3.forward);
        smoothedForward = flat;
        _prevTargetForwardFlat = flat;

        Quaternion yawOnly = Quaternion.LookRotation(smoothedForward, Vector3.up);
        Vector3 desiredPos = target.position + yawOnly * FollowOffset;

        Vector3 e = yawOnly.eulerAngles;
        e.x = cameraPitch;
        e.z = 0f;
        Quaternion desiredRot = Quaternion.Euler(e);

        transform.position = desiredPos;
        transform.rotation = desiredRot;
        _lastCamShakeOffset = Vector3.zero;
        _fovSpeedSmoothed = -1f;
        _yawRateSmoothed = 0f;
        _lateralSmoothed = 0f;
        _maxSpeedFovVel = 0f;

        // Clear residual motion / FX state from the previous run end.
        EndPersistentShake();
        shakeTimer = 0f;
        shakeDuration = 0f;
        ClearForcedFovImmediate();
        _currentZRoll = 0f;
        _driftRollSigned = 0f;
        _driftRollVel = 0f;
        _driftLagSharpnessBlend = 0f;
        _turnLagSharpnessBlend = 0f;
        _driftTremorBlend = 0f;
        _trickCameraBlend = 0f;
        _wasInAirTrickMode = false;
        _postTrickReleaseActive = false;
        _offCenterLagMul = 1f;

        if (car == null)
            car = target.GetComponent<CarController>() ?? target.GetComponentInParent<CarController>();
    }

    /// <summary>
    /// Landing of a soft-crash hop. Full strength at 2 units from the car, none at 25 or farther.
    /// </summary>
    public void ShakeSoftCrashHopLanding(Vector3 impactWorldPos)
    {
        Transform player = car != null ? car.transform : target;
        if (player == null && GameManager_Racing.Instance != null && GameManager_Racing.Instance.ActiveCar != null)
            player = GameManager_Racing.Instance.ActiveCar.transform;
        if (player == null)
            return;

        float dist = Vector3.Distance(player.position, impactWorldPos);
        const float inner = 2f;
        const float outer = 25f;
        if (dist >= outer)
            return;

        float closeness = 1f - Mathf.InverseLerp(inner, outer, dist);
        float strength = softCrashHopShakeStrength * closeness;
        if (strength <= 0.0001f)
            return;

        StartShake(softCrashHopShakeDuration, strength, softCrashHopShakeVibrato, softCrashHopShakeRandomness);
    }

    public void StartShake(float duration, float strength, int vibrato, float randomness)
    {
        if (!_persistentShake)
        {
            shakeDuration = Mathf.Max(0f, duration);
            shakeTimer = shakeDuration;
        }
        shakeStrength = Mathf.Max(0f, strength);
        shakeVibrato = Mathf.Max(1, vibrato);
        shakeRandomness = Mathf.Max(0f, randomness);
        shakeSeed = UnityEngine.Random.value * 1000f;
    }

    /// <summary>Non-fading shake that keeps going while timeScale is 0 (finish portal / results).</summary>
    public void BeginPersistentShake(float strength, int vibrato = 18, float randomness = 90f)
    {
        _persistentShake = true;
        shakeDuration = 99999f;
        shakeTimer = 0f; // used as elapsed clock while persistent
        shakeStrength = Mathf.Max(0f, strength);
        shakeVibrato = Mathf.Max(1, vibrato);
        shakeRandomness = Mathf.Max(0f, randomness);
        shakeSeed = UnityEngine.Random.value * 1000f;
    }

    public void SetPersistentShakeStrength(float strength)
    {
        if (!_persistentShake) return;
        shakeStrength = Mathf.Max(0f, strength);
    }

    public float CurrentPersistentShakeStrength => _persistentShake ? shakeStrength : 0f;

    public void EndPersistentShake()
    {
        _persistentShake = false;
        shakeTimer = 0f;
        shakeDuration = 0f;
        shakeStrength = 0f;
    }

    // FOV API
    public void SetFieldOfView(float targetFOV, float duration = 0f)
    {
        if (cam == null) return;
        targetFOV = Mathf.Clamp(targetFOV, 1f, 179f);

        if (duration <= 0f)
        {
            cam.fieldOfView = targetFOV;
            _fovAnimating = false;
            // ★ Sync speed-based base to immediate value to avoid snap after animation
            _speedFovCurrent = targetFOV;
            return;
        }

        _startFOV = cam.fieldOfView;
        _targetFOV = targetFOV;
        _fovLerpT = 0f;
        _fovLerpDuration = duration;
        _fovAnimating = true;
    }

    /// <summary>Lock FOV (blocks speed/boost/peek auto FOV) for finish / cinematic sequences.</summary>
    public void BeginForcedFov(float targetFOV, float rampDuration = 0.35f)
    {
        _forcedFovActive = true;
        _suppressAutoFov = true;
        if (_mapPeekCR != null)
        {
            StopCoroutine(_mapPeekCR);
            _mapPeekCR = null;
        }
        _mapPeekHeld = false;
        SetFieldOfView(targetFOV, rampDuration);
    }

    /// <summary>Release forced FOV lock and ease back toward the normal baseline.</summary>
    public void EndForcedFov(float rampDuration = 0.45f)
    {
        if (!_forcedFovActive && !_suppressAutoFov)
            return;

        _forcedFovActive = false;
        _suppressAutoFov = false;
        ResetFieldOfView(rampDuration);
    }

    /// <summary>Hard-reset FOV for a new run — no ramp, no leftover tunnel zoom.</summary>
    public void ClearForcedFovImmediate()
    {
        _forcedFovActive = false;
        _suppressAutoFov = false;
        _fovAnimating = false;
        if (_mapPeekCR != null)
        {
            StopCoroutine(_mapPeekCR);
            _mapPeekCR = null;
        }
        _mapPeekHeld = false;

        float fov = defaultFOV > 1f ? defaultFOV : 60f;
        if (cam != null)
            cam.fieldOfView = fov;
        _speedFovCurrent = fov;
        _startFOV = fov;
        _targetFOV = fov;
    }

    private void HandleMapPeekInput()
    {
        if (cam == null) return;

        bool fovHeld = (RacingInputReader.Instance != null && RacingInputReader.Instance.FovPeekHeld) || Input.GetKey(fovIncreaseKey);

        if (fovHeld && !_mapPeekHeld)
        {
            _mapPeekHeld = true;

            if (_mapPeekCR != null) StopCoroutine(_mapPeekCR);

            _suppressAutoFov = true;
            _mapPeekPressBaseline = GetBaselineFov();
            _mapPeekPressTarget = Mathf.Min(mapPeekMaxFOV, _mapPeekPressBaseline * mapPeekMultiplier);
            float from = cam.fieldOfView;

            _mapPeekCR = StartCoroutine(MapPeekHoldCoroutine(
                fromFOV: from,
                toFOV: _mapPeekPressTarget,
                rampIn: Mathf.Max(0.01f, mapPeekRampIn)
            ));
        }

        if (!fovHeld && _mapPeekHeld)
        {
            _mapPeekHeld = false;

            if (_mapPeekCR != null) StopCoroutine(_mapPeekCR);

            _mapPeekCR = StartCoroutine(MapPeekReturnCoroutine(
                fromFOV: cam.fieldOfView,
                duration: Mathf.Max(0.01f, mapPeekRampOut)
            ));
        }
    }




    private IEnumerator MapPeekCoroutine(float fromFOV, float toFOV, float duration, bool holdUntilRelease)
    {
        float t0 = Time.realtimeSinceStartup;
        float t1 = t0 + duration;

        while (Time.realtimeSinceStartup < t1)
        {
            float u = Mathf.InverseLerp(t0, t1, Time.realtimeSinceStartup);
            float eased = Mathf.SmoothStep(0f, 1f, u);
            cam.fieldOfView = Mathf.Lerp(fromFOV, toFOV, eased);
            yield return null;
        }

        cam.fieldOfView = toFOV;

        if (holdUntilRelease)
        {
            // keep holding this FOV while key is held
            while (_mapPeekHeld)
                yield return null;
        }


        // re-enable auto only after we fully returned
        if (!holdUntilRelease)
            _suppressAutoFov = false;

        _mapPeekCR = null;
    }

    public void ResetFieldOfView(float duration = 0f)
    {
        SetFieldOfView(defaultFOV, duration);
    }

    // existing ZoomPulse (zoom in) left intact
    public void ZoomPulse(float deltaFOV, float totalDuration)
    {
        if (cam == null) return;
        if (totalDuration <= 0f || Mathf.Approximately(deltaFOV, 0f)) return;
        StartCoroutine(ZoomPulseCoroutine(Mathf.Abs(deltaFOV), Mathf.Max(0.05f, totalDuration)));
    }

    private IEnumerator MapPeekHoldCoroutine(float fromFOV, float toFOV, float rampIn)
    {
        float t0 = Time.realtimeSinceStartup;
        float t1 = t0 + rampIn;

        while (Time.realtimeSinceStartup < t1)
        {
            float u = Mathf.InverseLerp(t0, t1, Time.realtimeSinceStartup);
            float eased = Mathf.SmoothStep(0f, 1f, u);
            cam.fieldOfView = Mathf.Lerp(fromFOV, toFOV, eased);
            yield return null;
        }

        cam.fieldOfView = toFOV;

        // HOLD while key is held
        while (_mapPeekHeld)
            yield return null;

        // If release happened while we were holding, LateUpdate KeyUp will start return coroutine.
        _mapPeekCR = null;
    }

    private IEnumerator ZoomPulseCoroutine(float deltaFOV, float totalDuration)
    {
        if (cam == null) yield break;

        // Remember current auto-FOV target so we can return to it exactly
        float autoFovBefore = _speedFovCurrent;

        // Suppress automatic FOV updates while we run the realtime pulse
        _suppressAutoFov = true;

        float half = Mathf.Max(0.01f, totalDuration * 0.5f);
        float startFOV = cam.fieldOfView;
        float targetOut = Mathf.Clamp(startFOV + deltaFOV, 1f, 179f);

        // quick out (unscaled so slow-mo doesn't stall)
        float startRealtime = Time.realtimeSinceStartup;
        float endRealtime = startRealtime + half;
        while (Time.realtimeSinceStartup < endRealtime)
        {
            float u = Mathf.InverseLerp(startRealtime, endRealtime, Time.realtimeSinceStartup);
            float eased = Mathf.SmoothStep(0f, 1f, u);
            cam.fieldOfView = Mathf.Lerp(startFOV, targetOut, eased);
            yield return null;
        }

        // ensure arrived exactly
        cam.fieldOfView = targetOut;

        // back in (unscaled) — return to the remembered auto FOV target
        startRealtime = Time.realtimeSinceStartup;
        endRealtime = startRealtime + half;
        while (Time.realtimeSinceStartup < endRealtime)
        {
            float u = Mathf.InverseLerp(startRealtime, endRealtime, Time.realtimeSinceStartup);
            float eased = Mathf.SmoothStep(0f, 1f, u);
            cam.fieldOfView = Mathf.Lerp(targetOut, autoFovBefore, eased);
            yield return null;
        }

        // Finalize: restore the auto-FOV target and resume auto updates
        cam.fieldOfView = autoFovBefore;
        _speedFovCurrent = autoFovBefore;
        _suppressAutoFov = false;
    }

    private float GetBaselineFov()
    {
        return useSpeedBasedFOV
            ? ComputeSpeedFovTarget() + _boostFovOffsetCurrent + _driftFovOffsetCurrent + _airCamFovOffset
            : defaultFOV;
    }

    private IEnumerator MapPeekReturnCoroutine(float fromFOV, float duration)
    {
        float t0 = Time.realtimeSinceStartup;
        float t1 = t0 + duration;

        while (Time.realtimeSinceStartup < t1)
        {
            float u = Mathf.InverseLerp(t0, t1, Time.realtimeSinceStartup);
            float eased = Mathf.SmoothStep(0f, 1f, u);

            float liveBaseline = GetBaselineFov();
            cam.fieldOfView = Mathf.Lerp(fromFOV, liveBaseline, eased);
            yield return null;
        }

        cam.fieldOfView = GetBaselineFov();
        _suppressAutoFov = false;
        _mapPeekCR = null;
    }

    private void UpdateFOV(float dt)
    {
        if (!_fovAnimating || cam == null) return;

        if (_fovLerpDuration <= 0f)
        {
            cam.fieldOfView = _targetFOV;
            _fovAnimating = false;
            _speedFovCurrent = cam.fieldOfView;
            return;
        }

        // Forced cinematic FOV (finish portal): honor rampDuration in real seconds.
        // Gameplay FOV anims still use fovLerpSpeed (scene value can be tiny for soft peeks).
        float stepDt = _forcedFovActive ? Time.unscaledDeltaTime : dt;
        float speedMul = _forcedFovActive ? 1f : Mathf.Max(0.0001f, fovLerpSpeed);
        _fovLerpT += stepDt * speedMul / _fovLerpDuration;
        float t = Mathf.Clamp01(_fovLerpT);
        cam.fieldOfView = Mathf.Lerp(_startFOV, _targetFOV, t);

        if (t >= 1f)
        {
            _fovAnimating = false;
            _speedFovCurrent = cam.fieldOfView; // ★ hand over to auto system seamlessly
        }
    }
}