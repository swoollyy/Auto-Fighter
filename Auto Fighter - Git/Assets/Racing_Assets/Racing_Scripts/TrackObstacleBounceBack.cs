using DG.Tweening;
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// AAA version:
/// - Kinematic RB + non-trigger collider => real collisions (can land on other obstacles).
/// - DOTween drives bounce progress in <b>Fixed</b> update so it stays in lockstep with MovePosition (Update-loop tweens cause huge per-step teleports and phantom hits).
/// - Follows the track path until a cross obstacle hits it, which launches it with physics.
/// - Car hit triggers full crash sim via OnCollisionEnter when impact speed meets the car's Min Impact Speed (frozen or bouncing).
/// </summary>
[RequireComponent(typeof(Collider))]
[RequireComponent(typeof(Rigidbody))]
public class TrackObstacleBounceBack : MonoBehaviour
{
    [Header("Track Reference")]
    [SerializeField] private ProceduralTrackGenerator trackGenerator;

    [Header("Path Sampling (match spawner)")]
    [SerializeField] private bool useSmoothing = true;
    [SerializeField, Min(1)] private int smoothingSubdivisionsPerSegment = 6;

    [Header("Bounce Movement")]
    [Tooltip("How far (meters) each bounce moves backward along the track.")]
    [SerializeField, Min(0.1f)] private float bounceStepDistance = 18f;

    [Tooltip("Seconds per bounce (arc duration).")]
    [SerializeField, Min(0.05f)] private float bounceDuration = 0.25f;

    [Tooltip("Seconds to wait between bounces. Fully frozen during this time.")]
    [SerializeField, Min(0f)] private float bounceCooldown = 0.65f;

    [Header("Initial Cooldown Randomization")]
    [Tooltip("Randomize the initial cooldown on spawn so obstacles don't bounce in sync.")]
    [SerializeField] private bool randomizeInitialCooldown = true;

    [Tooltip("Range for the random initial cooldown (min, max) in seconds.")]
    [SerializeField] private Vector2 initialCooldownRange = new Vector2(0f, 1.5f);

    [Tooltip("If true, bounce + cooldown uses real time (ignores Time.timeScale).")]
    [SerializeField] private bool useUnscaledTime = true;

    [Header("Hit collider while jumping")]
    [Tooltip("While bouncing, BoxCollider size is set to this on every axis (local). Restored to prefab size when landed / frozen.")]
    [SerializeField, Min(0.01f)] private float bounceCollisionBoxSize = 0.65f;

    [Header("Bounce Arc")]
    [Tooltip("Peak hop height during a bounce (meters).")]
    [SerializeField, Min(0f)] private float bounceJumpHeight = 1.0f;
    [Tooltip("When landing on a ramp (SurfaceType.Ramp), multiply jump height by this so the hop clears the ramp. Flat boost pads do not get this extra height.")]
    [SerializeField, Min(1f)] private float bounceJumpHeightRampMultiplier = 1.8f;

    [Header("Lateral Clamp")]
    [SerializeField] private bool clampToRoadWidth = true;
    [Range(0.1f, 1f)]
    [SerializeField] private float lateralClampFraction = 0.95f;

    [Header("Grounding / Landing")]
    [Tooltip("What counts as 'ground' for landing. Include Road + Obstacle layers if you want it to land on obstacles.")]
    [SerializeField] private LayerMask groundMask;

    [SerializeField, Min(0.1f)] private float raycastStartHeight = 8f;
    [SerializeField, Min(0.1f)] private float raycastDownDistance = 40f;

    [Tooltip("Extra gap above the hit surface so it doesn't z-fight / stick.")]
    [SerializeField, Min(0f)] private float heightOffset = 0.02f;

    [Header("Rotation")]
    [Tooltip("Face opposite the track forward (since we travel backward).")]
    [SerializeField] private bool faceDirectionOfTravel = true;

    [Tooltip("Lock up axis to Vector3.up for stability (recommended).")]
    [SerializeField] private bool keepUpright = true;

    [Header("Collision Filtering (AAA)")]
    [SerializeField, Tooltip("Layers to briefly ignore with this collider after a contact (reduces snagging). Car hits use normal collisions; ensure the layer matrix allows obstacle vs car.")]
    private LayerMask noPhysicalCollisionMask;

    [Header("Landing Preview (Decal / GroundRing)")]
    [SerializeField, Tooltip("Use the SAME prefab you use for ThrownObstacleDirector.groundRingPrefab (pooled).")]
    private GameObject landingTelegraphPrefab;

    [SerializeField, Tooltip("If true, use this obstacle's collider footprint as telegraph radius.")]
    private bool telegraphRadiusFromCollider = true;

    [SerializeField, Min(0.1f)]
    private float telegraphRadiusOverride = 1.5f;

    [SerializeField]
    private Vector2 telegraphRadiusClamp = new Vector2(0.75f, 4.0f);

    private bool _forcefieldDetached;

    [Header("Frog Animation")]
    [Tooltip("frogAnim. Stand plays while waiting. Run plays during the hop. Leave empty to use whatever controller is already on the frog.")]
    [SerializeField] private RuntimeAnimatorController frogController;
    [SerializeField] private Avatar frogAvatar;
    [SerializeField] private string runningBool = "Running";

    [Header("Screen Shake")]
    [SerializeField] private bool enableScreenShake = true;
    [Tooltip("Rumble while it sits between hops, so a nearby one feels armed.")]
    [SerializeField] private float idleShakeIntensity = 0.22f;
    [SerializeField] private float idleShakeFrequency = 11f;
    [Tooltip("Rumble for the whole hop, while it is coming at the car.")]
    [SerializeField] private float airShakeIntensity = 0.44f;
    [SerializeField] private float airShakeFrequency = 18f;
    [SerializeField] private float launchShakeIntensity = 0.68f;
    [SerializeField] private float launchShakeFrequency = 28f;
    [SerializeField] private float launchShakeHold = 0.16f;
    [SerializeField] private float landShakeIntensity = 0.82f;
    [SerializeField] private float landShakeFrequency = 32f;
    [SerializeField] private float landShakeHold = 0.24f;
    [SerializeField] private float shakeMaxDistance = 22f;
    [SerializeField] private float shakeFullIntensityDistance = 4.5f;

    [Header("Landing Settle (Fix Shake)")]
    [SerializeField, Min(0f), Tooltip("Time in seconds to let physics settle after landing before freezing.")]
    private float landingSettleTime = 0.06f;

    [SerializeField, Min(0f), Tooltip("Extra upward lift on landing to avoid micro-penetration.")]
    private float landingLift = 0.03f;

    private float _settleUntil;
    private bool _isSettling;


    [Header("Cross-track hit")]
    [Tooltip("Upward speed as a fraction of the cross obstacle's speed. Keeps the hop short.")]
    [SerializeField, Range(0.05f, 0.8f)] private float crossHitUpSpeedFraction = 0.34f;
    [Tooltip("Clamp on the hop (m/s) so a fast cross pops this into the air without flinging it across the track.")]
    [SerializeField] private Vector2 crossHitUpSpeedClamp = new Vector2(2f, 4.2f);
    [Tooltip("Tumble (radians/sec) per m/s of cross speed.")]
    [SerializeField, Min(0f)] private float crossHitSpinPerSpeed = 0.45f;

    [Header("Obstacle Reactions")]
    [SerializeField] private bool reactToOtherObstacles = true;

    [Tooltip("Layers considered as other obstacles that should get pushed when hit.")]
    [SerializeField] private LayerMask obstacleReactMask;

    [SerializeField, Min(0f)] private float obstacleImpulse = 10f;
    [SerializeField, Min(0f)] private float obstacleUpImpulse = 2f;

    [Tooltip("Minimum time between applying impulse to other obstacles (prevents spam vibration).")]
    [SerializeField, Min(0f)] private float obstacleImpactCooldown = 0.10f;

    [Header("Obstacle clash popup (Crash style)")]
    [SerializeField] private bool enableObstacleClashCrashPopup = true;
    [SerializeField, Min(0f)] private float obstacleClashPopupHeight = 1f;
    [SerializeField, Min(0f)] private float obstacleClashMinRelativeSpeed = 2f;
    [SerializeField, Min(0f)] private float obstacleClashPairCooldown = 0.2f;

    [Header("Damage On Player Hit")]
    [SerializeField] private bool damagePlayerOnHit = true;

    [Tooltip("If true, uses the car's CrashSeverityConfig (obstacle kind BounceBack): closing speed × mass × scale × per-kind weight. Ignores Hit HP Damage / Hit Fuel Percent.")]
    [SerializeField] private bool useCentralizedCrashSeverity = true;

    [Tooltip("When centralized severity is on: multiplied into the computed severity after the config (1 = default).")]
    [SerializeField, Min(0f)] private float centralizedSeverityExtraMultiplier = 1f;

    [Tooltip("Flat HP damage applied on hit (only when Use Centralized Crash Severity is off).")]
    [SerializeField, Min(0f)] private float hitHpDamage = 1f;

    [Tooltip("Fuel damage as a FRACTION of max fuel (only when centralized severity is off). 0.05 = 5% of max fuel.")]
    [SerializeField, Range(0f, 1f)] private float hitFuelPercent = 0.02f;

    [Tooltip("Cooldown between player damage applications.")]
    [SerializeField, Min(0f)] private float hitDamageCooldown = 0.5f;

    [Tooltip("Fallback 0–1 severity when the car has no CrashSeverityConfig assigned, or extra tuning hint. Also used for legacy flat-damage mode as FX severity.")]
    [SerializeField, Range(0f, 1f)] private float crashFxSeverity = 0.65f;

    [Tooltip("Unused for player hits — impact speed comes from the collision (same Min Impact Speed gate as other obstacles). Kept for prefab compatibility.")]
    [SerializeField, Min(0f)] private float crashImpactSpeed = 14f;

    [Tooltip("If true (recommended), hitting the player car does not take the obstacle off its bounce spline. NPC traffic is never detached here.")]
    [SerializeField] private bool keepPathingOnVehicleHit = true;

    [Tooltip("Only used when Keep Pathing On Vehicle Hit is off: obstacle goes dynamic and receives this impulse away from the car (0 = use estimated speed, min 5).")]
    [SerializeField, Min(0f)] private float carHitDetachImpulse = 0f;

    [Header("Per-Instance Ignore (Fix global ignore)")]
    [SerializeField, Min(0f), Tooltip("How long to ignore collisions with a masked collider after contact.")]
    private float ignoreCollisionSeconds = 0.25f;

    private readonly Dictionary<Collider, float> _ignoredUntil = new();
    private readonly List<Collider> _toRestore = new();


    // ---------------- internals ----------------

    private readonly List<Vector3> _path = new();
    private float[] _cumLengths;
    private float _totalLength;

    private float _dist;
    private float _lateralOffset;

    public float DistanceAlongTrack => _dist;


    private Rigidbody _rb;
    private Collider _col;
    private BoxCollider _boxCol;
    private Vector3 _defaultBoxColliderSize;
    private Vector3 _defaultBoxColliderCenter;
    private bool _hasResizableBoxCollider;

    private float _telegraphRadiusCached = 1.5f;
    private GameObject _landingTeleInst;

    // stable pivot->bottom offset along world up
    private float _pivotToBottomUp;

    private bool _initialized;

    private enum State { FrozenCooldown, Bouncing }
    private State _state = State.FrozenCooldown;

    private float _frozenUntil;
    private Vector3 _frozenPos;
    private Quaternion _frozenRot;

    private float _bounceStartDist;
    private float _bounceEndDist;

    // DOTween drives this
    private float _bounceT;
    private Tween _bounceTween;
    private bool _landingOnRamp;

    // gating
    private float _nextAllowedCarHitTime;
    private float _nextAllowedObstacleImpulseTime;

    private static readonly int StandStateHash = Animator.StringToHash("Stand");
    private static readonly int RunStateHash = Animator.StringToHash("Run");

    private Animator _frogAnim;
    private int _runningHash;
    private bool _frogAnimReady;
    private bool _hasRunningParam;
    private bool _frogRunning;
    private bool _frogRunningKnown;

    // for impact velocity
    private Vector3 _prevPos;
    private Vector3 _estimatedVel;

    private void Awake()
    {
        if (!trackGenerator) trackGenerator = FindFirstObjectByType<ProceduralTrackGenerator>();

        _rb = GetComponent<Rigidbody>();
        _col = GetComponent<Collider>();
        _boxCol = _col as BoxCollider;
        if (_boxCol != null)
        {
            _defaultBoxColliderSize = _boxCol.size;
            _defaultBoxColliderCenter = _boxCol.center;
            _hasResizableBoxCollider = true;
        }

        // Physics setup: kinematic but collides
        _rb.isKinematic = true;
        _rb.interpolation = RigidbodyInterpolation.Interpolate;
        // This mover uses MovePosition while kinematic; speculative CCD helps prevent tunneling through other movers.
        _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;


    }

    private void OnEnable()
    {
        _initialized = false;
        _state = State.FrozenCooldown;
        _frozenUntil = 0f;

        _bounceTween?.Kill();
        _bounceTween = null;
        _bounceT = 0f;

        _nextAllowedCarHitTime = 0f;
        _nextAllowedObstacleImpulseTime = 0f;

        _prevPos = transform.position;
        _estimatedVel = Vector3.zero;

        SetJumpColliderActive(false);
    }

    private void OnDisable()
    {
        _bounceTween?.Kill();
        _bounceTween = null;
        ClearLandingTelegraph();
    }

    private void Start()
    {
        InitializeIfNeeded();
    }

    private void FixedUpdate()
    {
        if (!InitializeIfNeeded())
            return;

        if (HasPassedVoidWall())
        {
            Destroy(gameObject);
            return;
        }

        if (_forcefieldDetached)
        {
            SyncFrogAnim();
            return;
        }

        SyncFrogAnim();

        float dt = Time.fixedDeltaTime;

        // simple velocity estimate for impulses
        Vector3 curPos = _rb.position;
        _estimatedVel = (curPos - _prevPos) / Mathf.Max(0.0001f, dt);
        _prevPos = curPos;

        float now = useUnscaledTime ? Time.unscaledTime : Time.time;

        UpdateIgnoredCollisions(now);

        if (_state == State.FrozenCooldown)
        {
            // Fully kill all motion while frozen (your request)
            if (now < _frozenUntil)
            {
                // If we're in the settle window, let physics resolve contacts without rail forcing.
                if (_isSettling && now < _settleUntil)
                    return;

                // After settle: freeze hard
                _rb.isKinematic = true;
                _rb.velocity = Vector3.zero;
                _rb.angularVelocity = Vector3.zero;
                _rb.MovePosition(_frozenPos);
                _rb.MoveRotation(_frozenRot);
                RequestThreatShake(idleShakeIntensity, idleShakeFrequency);
                return;
            }


            // Start a new bounce
            StartBounce(now);
        }

        // Bouncing
        RequestThreatShake(airShakeIntensity, airShakeFrequency);
        float t01 = Mathf.Clamp01(_bounceT);

        float distNow = Mathf.Lerp(_bounceStartDist, _bounceEndDist, t01);
        _dist = distNow;

        SampleAlongPath(distNow, out Vector3 center, out Vector3 forward);

        Vector3 flatForward = forward;
        flatForward.y = 0f;
        if (flatForward.sqrMagnitude < 0.0001f) flatForward = Vector3.forward;
        flatForward.Normalize();

        Vector3 right = Vector3.Cross(Vector3.up, flatForward).normalized;

        float lateral = _lateralOffset;
        if (clampToRoadWidth && trackGenerator != null)
        {
            float halfWidth = Mathf.Max(0.1f, trackGenerator.RoadWidth * 0.5f);
            float maxLat = halfWidth * lateralClampFraction;
            lateral = Mathf.Clamp(lateral, -maxLat, maxLat);
        }

        Vector3 basePos = center + right * lateral;

        // Ground snap under the track-glued XZ (road OR obstacle if in groundMask)
        float groundY = basePos.y;
        if (RaycastGroundY(basePos, out RaycastHit hit))
        {
            groundY = hit.point.y + _pivotToBottomUp + heightOffset;
        }
        else
        {
            // fallback: keep current Y if we somehow miss
            groundY = _rb.position.y;
        }

        // Arc (parabola): 4h t(1-t). Use higher jump only when landing on a ramp so we clear it; flat boost pads unchanged.
        float effectiveHeight = _landingOnRamp ? bounceJumpHeight * bounceJumpHeightRampMultiplier : bounceJumpHeight;
        float arc = 0f;
        if (effectiveHeight > 0f)
            arc = 4f * effectiveHeight * t01 * (1f - t01);

        Vector3 desired = new Vector3(basePos.x, groundY + arc, basePos.z);

        Quaternion desiredRot = ComputeRotation(flatForward);

        _rb.MovePosition(desired);
        _rb.MoveRotation(desiredRot);

        // End bounce when tween completes
        if (t01 >= 0.9999f)
        {
            EndBounce(now, desired, desiredRot);
        }
    }

    private bool InitializeIfNeeded()
    {
        if (_initialized) return true;

        if (!trackGenerator) trackGenerator = FindFirstObjectByType<ProceduralTrackGenerator>();
        if (!trackGenerator) return false;

        RebuildPath();
        if (_path.Count < 2 || _totalLength <= 0.01f)
            return false;

        // Compute a stable pivot->bottom offset along world up.
        // This avoids the "sink deeper every jump" problem.
        if (_col != null)
        {
            // pivot->bottom = pivotY - bottomY ; bottomY = bounds.centerY - extentsY
            // => pivot->bottom = (pivotY - centerY) + extentsY
            Bounds b = _col.bounds;
            _pivotToBottomUp = (transform.position.y - b.center.y) + b.extents.y;
            _pivotToBottomUp = Mathf.Max(0f, _pivotToBottomUp);
        }
        else
        {
            _pivotToBottomUp = 0f;
        }

        if (telegraphRadiusFromCollider && _col != null)
        {
            Bounds b = _col.bounds;
            float r = Mathf.Max(b.extents.x, b.extents.z);
            _telegraphRadiusCached = Mathf.Clamp(r, telegraphRadiusClamp.x, telegraphRadiusClamp.y);
        }
        else
        {
            _telegraphRadiusCached = Mathf.Clamp(telegraphRadiusOverride, telegraphRadiusClamp.x, telegraphRadiusClamp.y);
        }

        // Find current distance + lateral offset at spawn
        _dist = GetDistanceAlongTrack(transform.position);

        SampleAlongPath(_dist, out Vector3 center, out Vector3 forward);
        Vector3 flatForward = forward; flatForward.y = 0f;
        if (flatForward.sqrMagnitude < 0.0001f) flatForward = Vector3.forward;
        flatForward.Normalize();

        Vector3 right = Vector3.Cross(Vector3.up, flatForward).normalized;
        _lateralOffset = Vector3.Dot(transform.position - center, right);

        // Snap once immediately, then start bouncing
        Vector3 snapPos = transform.position;
        if (RaycastGroundY(new Vector3(transform.position.x, transform.position.y, transform.position.z), out RaycastHit hit))
        {
            snapPos.y = hit.point.y + _pivotToBottomUp + heightOffset;
        }

        Quaternion snapRot = ComputeRotation(flatForward);
        _rb.position = snapPos;
        _rb.rotation = snapRot;

        _frozenPos = snapPos;
        _frozenRot = snapRot;

        _state = State.FrozenCooldown;
        SyncFrogAnim();

        // Randomize initial cooldown so obstacles don't all bounce in sync
        float now = useUnscaledTime ? Time.unscaledTime : Time.time;
        if (randomizeInitialCooldown)
        {
            float minDelay = Mathf.Min(initialCooldownRange.x, initialCooldownRange.y);
            float maxDelay = Mathf.Max(initialCooldownRange.x, initialCooldownRange.y);
            _frozenUntil = now + UnityEngine.Random.Range(minDelay, maxDelay);
        }
        else
        {
            _frozenUntil = now; // can bounce immediately
        }

        _initialized = true;
        return true;
    }

    private void StartBounce(float now)
    {
        _isSettling = false;
        _settleUntil = 0f;

        _rb.isKinematic = true;
        _rb.velocity = Vector3.zero;
        _rb.angularVelocity = Vector3.zero;


        _state = State.Bouncing;
        SyncFrogAnim();
        SetJumpColliderActive(true);

        _bounceStartDist = _dist;
        _bounceEndDist = Mathf.Max(0f, _dist - bounceStepDistance);

        // Preview the landing spot for THIS bounce (same as thrown obstacles)
        SampleAlongPath(_bounceEndDist, out Vector3 centerEnd, out Vector3 forwardEnd);

        Vector3 flatForward = forwardEnd;
        flatForward.y = 0f;
        if (flatForward.sqrMagnitude < 0.0001f) flatForward = Vector3.forward;
        flatForward.Normalize();

        Vector3 right = Vector3.Cross(Vector3.up, flatForward).normalized;

        // lateral clamp must match movement
        float lateral = _lateralOffset;
        if (clampToRoadWidth && trackGenerator != null)
        {
            float halfWidth = Mathf.Max(0.1f, trackGenerator.RoadWidth * 0.5f);
            float maxLat = halfWidth * lateralClampFraction;
            lateral = Mathf.Clamp(lateral, -maxLat, maxLat);
        }

        Vector3 landingXZ = centerEnd + right * lateral;

        // project to surface (use hit.point for decal placement)
        Vector3 landingPoint = landingXZ;
        _landingOnRamp = false;
        if (RaycastGroundY(landingXZ, out RaycastHit hit))
        {
            landingPoint = hit.point;
            if (hit.collider != null)
            {
                GroundSurface surface = hit.collider.GetComponent<GroundSurface>() ?? hit.collider.GetComponentInParent<GroundSurface>();
                _landingOnRamp = surface != null && surface.surfaceType == SurfaceType.Ramp;
            }
        }

        // show for (almost) the bounce duration
        float holdSeconds = Mathf.Max(0.05f, bounceDuration - 0.02f);
        SpawnLandingTelegraph(landingPoint, holdSeconds);
        RequestThreatShake(launchShakeIntensity, launchShakeFrequency, launchShakeHold);


        _bounceTween?.Kill();
        _bounceT = 0f;

        // MUST use Fixed update: if this tween runs on the normal Update loop, _bounceT jumps ahead between
        // FixedUpdate ticks and MovePosition teleports several "frames" of arc at once — feels like a huge hitbox.
        _bounceTween = DOTween.To(() => _bounceT, v => _bounceT = v, 1f, Mathf.Max(0.05f, bounceDuration))
            .SetEase(Ease.OutQuad)
            .SetUpdate(UpdateType.Fixed, useUnscaledTime);
    }

    private void EndBounce(float now, Vector3 finalPos, Quaternion finalRot)
    {
        _bounceTween?.Kill();
        _bounceTween = null;
        _bounceT = 1f;

        SetJumpColliderActive(false);

        // HARD snap to ground at end, then FREEZE completely until next bounce.
        // This kills the vibration/jitter during cooldown.
        Vector3 snapPos = finalPos;

        // Snap ground without arc
        Vector3 xz = new Vector3(finalPos.x, finalPos.y, finalPos.z);
        if (RaycastGroundY(xz, out RaycastHit hit))
        {
            snapPos.y = hit.point.y + _pivotToBottomUp + heightOffset;
        }

        _frozenPos = snapPos + Vector3.up * landingLift;
        _frozenRot = finalRot;

        // Let physics settle for a brief moment to prevent kinematic-vs-collider fight jitter
        _isSettling = landingSettleTime > 0f;
        _settleUntil = now + landingSettleTime;

        // Temporarily hand off to physics
        _rb.isKinematic = false;
        _rb.velocity = Vector3.zero;
        _rb.angularVelocity = Vector3.zero;

        // Put it slightly above the surface so it can land cleanly
        _rb.position = _frozenPos;
        _rb.rotation = _frozenRot;

        _state = State.FrozenCooldown;
        SyncFrogAnim();
        _frozenUntil = now + bounceCooldown;
        RequestThreatShake(landShakeIntensity, landShakeFrequency, landShakeHold);
    }

    /// <summary>
    /// Stand while waiting between hops. Run while the bounce is in the air.
    /// </summary>
    private void SyncFrogAnim()
    {
        if (!_frogAnimReady)
            BindFrogAnim();

        if (_frogAnim == null || !_frogAnim.isActiveAndEnabled)
            return;

        bool running = _state == State.Bouncing && !_forcefieldDetached;
        if (_hasRunningParam)
            _frogAnim.SetBool(_runningHash, running);

        if (_frogRunningKnown && _frogRunning == running)
            return;

        _frogRunning = running;
        _frogRunningKnown = true;
        _frogAnim.Play(running ? RunStateHash : StandStateHash, 0, 0f);
    }

    private void BindFrogAnim()
    {
        Transform rig = FindFrogRig();
        Animator[] animators = GetComponentsInChildren<Animator>(true);

        Animator source = null;
        for (int i = 0; i < animators.Length; i++)
        {
            if (animators[i] != null && animators[i].runtimeAnimatorController != null)
            {
                source = animators[i];
                break;
            }
        }

        if (source == null && animators.Length > 0)
            source = animators[0];
        if (rig == null && source != null)
            rig = source.transform;
        if (rig == null)
            return;

        Animator anim = rig.GetComponent<Animator>();
        if (anim == null)
            anim = rig.gameObject.AddComponent<Animator>();

        RuntimeAnimatorController controller = anim.runtimeAnimatorController;
        if (controller == null && source != null)
            controller = source.runtimeAnimatorController;
        if (controller == null)
            controller = frogController;
        if (controller != null)
            anim.runtimeAnimatorController = controller;

        Avatar avatar = anim.avatar != null ? anim.avatar : frogAvatar;
        if (avatar == null && source != null)
            avatar = source.avatar;
#if UNITY_EDITOR
        if (avatar == null)
            avatar = LoadFrogAvatar();
#endif
        if (avatar != null)
            anim.avatar = avatar;

        anim.applyRootMotion = false;
        anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        anim.enabled = true;

        for (int i = 0; i < animators.Length; i++)
        {
            if (animators[i] != null && animators[i] != anim)
                animators[i].enabled = false;
        }

        if (anim.runtimeAnimatorController == null)
            return;

        anim.Rebind();
        anim.Update(0f);

        _frogAnim = anim;
        _runningHash = Animator.StringToHash(string.IsNullOrEmpty(runningBool) ? "Running" : runningBool);
        _hasRunningParam = false;
        AnimatorControllerParameter[] parameters = anim.parameters;
        for (int i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].nameHash == _runningHash
                && parameters[i].type == AnimatorControllerParameterType.Bool)
            {
                _hasRunningParam = true;
                break;
            }
        }

        _frogAnimReady = true;
        _frogRunningKnown = false;
    }

    private Transform FindFrogRig()
    {
        for (int i = 0; i < transform.childCount; i++)
        {
            Transform child = transform.GetChild(i);
            if (child.name == "Frog")
                return child;
        }

        SkinnedMeshRenderer[] skins = GetComponentsInChildren<SkinnedMeshRenderer>(true);
        for (int i = 0; i < skins.Length; i++)
        {
            if (skins[i] == null || skins[i].transform == transform)
                continue;

            Transform top = skins[i].transform;
            while (top.parent != null && top.parent != transform)
                top = top.parent;
            if (top.parent == transform)
                return top;
        }

        return null;
    }

#if UNITY_EDITOR
    private static Avatar LoadFrogAvatar()
    {
        const string modelPath = "Assets/Racing_Assets/Entities/frog/sketchfabfrog.fbx";
        UnityEngine.Object[] assets = UnityEditor.AssetDatabase.LoadAllAssetsAtPath(modelPath);
        for (int i = 0; i < assets.Length; i++)
        {
            if (assets[i] is Avatar avatar)
                return avatar;
        }

        return null;
    }
#endif

    private void RequestThreatShake(float intensity, float frequency, float holdSeconds = 0f)
    {
        if (!enableScreenShake || intensity <= 0f)
            return;

        CarController.RequestWorldShake(
            transform.position,
            intensity,
            frequency,
            shakeMaxDistance,
            shakeFullIntensityDistance,
            holdSeconds);
    }

    private void SetJumpColliderActive(bool jumping)
    {
        if (!_hasResizableBoxCollider || _boxCol == null) return;

        if (jumping)
        {
            float s = Mathf.Max(0.01f, bounceCollisionBoxSize);
            _boxCol.size = new Vector3(s, s, s);
            _boxCol.center = _defaultBoxColliderCenter;
        }
        else
        {
            _boxCol.size = _defaultBoxColliderSize;
            _boxCol.center = _defaultBoxColliderCenter;
        }

        RefreshPivotToBottomFromCollider();
    }

    private void RefreshPivotToBottomFromCollider()
    {
        if (_col == null) return;
        Bounds b = _col.bounds;
        _pivotToBottomUp = (transform.position.y - b.center.y) + b.extents.y;
        _pivotToBottomUp = Mathf.Max(0f, _pivotToBottomUp);
    }

    private Quaternion ComputeRotation(Vector3 flatForward)
    {
        Vector3 lookDir = faceDirectionOfTravel ? -flatForward : flatForward;
        if (lookDir.sqrMagnitude < 0.0001f) lookDir = transform.forward;

        if (keepUpright)
            return Quaternion.LookRotation(lookDir, Vector3.up);

        // If you ever want slope tilt later, you’d feed in hit.normal, but upright is the stable/AAA choice here.
        return Quaternion.LookRotation(lookDir, Vector3.up);
    }

    private void SpawnLandingTelegraph(Vector3 landingPoint, float seconds)
    {
        if (landingTelegraphPrefab == null) return;
        if (ProjectilePool.Instance == null) return;

        // Clear any previous preview (safety)
        ClearLandingTelegraph();

        var tele = ProjectilePool.Instance.Get(landingTelegraphPrefab);
        if (tele == null) return;

        _landingTeleInst = tele;
        tele.SetActive(true);

        // Prefer URPDecalTelegraph, fall back to GroundRing, else just return later.
        var decalTele = tele.GetComponent<URPDecalTelegraph>();
        if (decalTele != null)
        {
            decalTele.SetWorldPose(landingPoint);
            decalTele.Play(
                radius: _telegraphRadiusCached,
                seconds: Mathf.Max(0.05f, seconds),
                onComplete: () =>
                {
                    if (_landingTeleInst == tele) _landingTeleInst = null;
                    ProjectilePool.Instance.Return(landingTelegraphPrefab, tele);
                }
            );
            return;
        }

        var gr = tele.GetComponent<GroundRing>();
        if (gr != null)
        {
            gr.Play(
                _telegraphRadiusCached,
                onComplete: () =>
                {
                    if (_landingTeleInst == tele) _landingTeleInst = null;
                    ProjectilePool.Instance.Return(landingTelegraphPrefab, tele);
                },
                holdOverride: Mathf.Max(0.05f, seconds)
            );
            return;
        }

        StartCoroutine(ReturnTelegraphLater(landingTelegraphPrefab, tele, Mathf.Max(0.1f, seconds)));
    }

    private void ClearLandingTelegraph()
    {
        if (_landingTeleInst == null) return;

        // If it was pooled, just return it immediately.
        if (landingTelegraphPrefab != null && ProjectilePool.Instance != null)
            ProjectilePool.Instance.Return(landingTelegraphPrefab, _landingTeleInst);

        _landingTeleInst = null;
    }

    private IEnumerator ReturnTelegraphLater(GameObject prefab, GameObject inst, float delay)
    {
        yield return new WaitForSeconds(delay);

        if (_landingTeleInst == inst) _landingTeleInst = null;

        if (prefab != null && inst != null && ProjectilePool.Instance != null)
            ProjectilePool.Instance.Return(prefab, inst);
    }


    private bool RaycastGroundY(Vector3 aroundPos, out RaycastHit hit)
    {
        Vector3 origin = new Vector3(aroundPos.x, aroundPos.y + raycastStartHeight, aroundPos.z);
        float maxRay = raycastStartHeight + raycastDownDistance;

        return Physics.Raycast(origin, Vector3.down, out hit, maxRay, groundMask, QueryTriggerInteraction.Ignore);
    }

    private void OnCollisionEnter(Collision collision)
    {
        float now = useUnscaledTime ? Time.unscaledTime : Time.time;
        IgnoreCollisionTemporarily(collision.collider, now);

        TryHandleCarCollisionEnter(collision, now);

        if (TreeHitReactions.IsTree(collision.collider))
        {
            Collider selfCol = collision.contactCount > 0
                ? collision.GetContact(0).thisCollider
                : GetComponent<Collider>();
            TreeHitReactions.TryBeginTreeFallFromHit(
                collision.collider,
                selfCol,
                transform.position,
                _estimatedVel,
                Mathf.Max(collision.relativeVelocity.magnitude, 4f));
            return;
        }

        // Other obstacle reaction only
        if (reactToOtherObstacles && obstacleReactMask.value != 0)
        {
            int otherLayerMaskBit = 1 << collision.collider.gameObject.layer;
            if ((obstacleReactMask.value & otherLayerMaskBit) != 0 &&
                RacingObstacleCollisionPopups.IsObstacleBuddy(collision.collider))
            {
                RacingObstacleCollisionPopups.TrySpawnObstacleClash(
                    transform.root,
                    collision.collider.transform.root,
                    collision,
                    collision.collider,
                    collision.relativeVelocity.magnitude,
                    obstacleClashMinRelativeSpeed,
                    obstacleClashPopupHeight,
                    obstacleClashPairCooldown,
                    enableObstacleClashCrashPopup);
            }

            if (now < _nextAllowedObstacleImpulseTime) return;

            if ((obstacleReactMask.value & otherLayerMaskBit) == 0) return;

            Rigidbody otherRb = collision.rigidbody;
            if (otherRb != null && otherRb != _rb && !otherRb.isKinematic)
            {
                ContactPoint cp = collision.GetContact(0);

                Vector3 dir = _estimatedVel;
                dir.y = 0f;
                if (dir.sqrMagnitude < 0.001f) dir = transform.forward;
                dir.Normalize();

                Vector3 impulse = dir * obstacleImpulse + Vector3.up * obstacleUpImpulse;
                otherRb.AddForceAtPosition(impulse, cp.point, ForceMode.Impulse);
            }

            _nextAllowedObstacleImpulseTime = now + obstacleImpactCooldown;
        }
    }


    // ---------------- path utils ----------------

    private void RebuildPath()
    {
        _path.Clear();
        _cumLengths = null;
        _totalLength = 0f;

        List<Vector3> src = trackGenerator.PathPoints;
        if (src == null || src.Count < 2) return;

        if (useSmoothing)
            GenerateSmoothedPath(src, smoothingSubdivisionsPerSegment, _path);
        else
            _path.AddRange(src);

        int n = _path.Count;
        _cumLengths = new float[n];

        float len = 0f;
        for (int i = 1; i < n; i++)
        {
            len += Vector3.Distance(_path[i - 1], _path[i]);
            _cumLengths[i] = len;
        }
        _totalLength = len;
    }

    /// <summary>
    /// Scripted cross obstacle hit. Leaves the bounce path and flies in the cross's
    /// travel direction at the cross's speed, with a short hop. Returns false if already launched.
    /// </summary>
    public bool ApplyCrossTrackHit(CrossTrackObstacle cross)
    {
        if (_forcefieldDetached || cross == null)
            return false;

        Vector3 travel = cross.GetWorldVelocity();
        travel.y = 0f;

        Vector3 dir;
        float speed = travel.magnitude;
        if (speed >= 0.2f)
        {
            dir = travel / speed;
        }
        else
        {
            dir = (_rb != null ? _rb.position : transform.position) - cross.transform.position;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f)
            {
                dir = cross.transform.forward;
                dir.y = 0f;
            }
            if (dir.sqrMagnitude < 1e-6f)
                dir = Vector3.forward;
            dir.Normalize();
            speed = Mathf.Max(speed, 5f);
        }

        _bounceTween?.Kill();
        _bounceTween = null;
        ClearLandingTelegraph();
        DetachForForcefieldLaunch();

        if (_rb == null)
            return true;

        _rb.constraints = RigidbodyConstraints.None;
        _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

        float up = Mathf.Clamp(speed * crossHitUpSpeedFraction, crossHitUpSpeedClamp.x, crossHitUpSpeedClamp.y);
        Vector3 pos = _rb.position;
        SeparateAheadOfCross(cross, dir, ref pos);
        pos += Vector3.up * 0.12f;
        _rb.position = pos;
        _rb.velocity = dir * speed + Vector3.up * up;

        Vector3 spinAxis = Vector3.Cross(Vector3.up, dir);
        if (spinAxis.sqrMagnitude > 1e-6f)
        {
            float spin = Mathf.Clamp(speed * crossHitSpinPerSpeed, 0f, 6f);
            _rb.angularVelocity = spinAxis.normalized * spin;
        }

        _rb.WakeUp();
        Physics.SyncTransforms();
        return true;
    }

    /// <summary>
    /// Places this body just ahead of the cross along <paramref name="dir"/> so the launch
    /// is not immediately cancelled by overlap with the kinematic cross.
    /// </summary>
    private void SeparateAheadOfCross(CrossTrackObstacle cross, Vector3 dir, ref Vector3 pos)
    {
        if (cross == null || dir.sqrMagnitude < 1e-6f)
            return;

        Collider[] cols = cross.GetComponentsInChildren<Collider>();
        if (cols == null || cols.Length == 0)
            return;

        bool any = false;
        Bounds crossBounds = default;
        for (int i = 0; i < cols.Length; i++)
        {
            Collider c = cols[i];
            if (c == null || c.isTrigger)
                continue;
            if (!any)
            {
                crossBounds = c.bounds;
                any = true;
            }
            else
            {
                crossBounds.Encapsulate(c.bounds);
            }
        }

        if (!any)
            return;

        Bounds selfBounds = _col != null ? _col.bounds : new Bounds(pos, Vector3.one * 0.6f);
        Vector3 absDir = new Vector3(Mathf.Abs(dir.x), 0f, Mathf.Abs(dir.z));
        float need = Vector3.Dot(crossBounds.extents, absDir) + Vector3.Dot(selfBounds.extents, absDir) + 0.2f;
        float along = Vector3.Dot(selfBounds.center - crossBounds.center, dir);
        if (along < need)
            pos += dir * (need - along);
    }

    /// <summary>
    /// Rolling log (or similar) hit — leave the bounce spline and take an impulse.
    /// </summary>
    /// <summary>
    /// Tree hit — leave the bounce path and take a light pop away from the trunk.
    /// </summary>
    public void ApplyTreeHit(Vector3 awayFromTree, Vector3 contactPoint, float relativeSpeed)
    {
        if (_forcefieldDetached) return;
        float h = Mathf.Lerp(3.2f, 6.5f, Mathf.InverseLerp(3f, 14f, relativeSpeed));
        float u = Mathf.Lerp(1.4f, 2.8f, Mathf.InverseLerp(3f, 14f, relativeSpeed));
        ApplyRollingLogRam(awayFromTree, h, u, contactPoint);
    }

    public void ApplyRollingLogRam(Vector3 planarDirection, float horizontalImpulse, float upImpulse, Vector3 contactPoint)
    {
        if (_forcefieldDetached) return;

        DetachForForcefieldLaunch();

        Vector3 dir = planarDirection;
        dir.y = 0f;
        if (dir.sqrMagnitude < 1e-6f) dir = transform.forward;
        dir.Normalize();

        if (_rb != null)
        {
            // VelocityChange so a heavy prop still leaves the road. Impulse barely moved them.
            _rb.AddForceAtPosition(dir * horizontalImpulse + Vector3.up * upImpulse, contactPoint, ForceMode.VelocityChange);
            Vector3 torqueAxis = Vector3.Cross(Vector3.up, dir);
            if (torqueAxis.sqrMagnitude > 1e-6f)
                _rb.AddTorque(torqueAxis.normalized * 6f, ForceMode.VelocityChange);
            _rb.position += dir * 0.3f + Vector3.up * 0.35f;
        }

        if (enableObstacleClashCrashPopup && RacingPopups.IsReady)
            RacingPopups.CrashWorld(contactPoint + Vector3.up * obstacleClashPopupHeight);
    }

    public void DetachForForcefieldLaunch()
    {
        if (_forcefieldDetached) return;
        _forcefieldDetached = true;

        SetJumpColliderActive(false);

        // Kill any tween driving bounce param (if used)
        try { DOTween.Kill(this); } catch { } // safe kill if you used SetId(this) patterns

        StopAllCoroutines();

        // Let physics take over
        var rb = GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.isKinematic = false;
            rb.useGravity = true;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        }
    }


    private void IgnoreCollisionTemporarily(Collider other, float now)
    {
        if (other == null || _col == null) return;
        if (ShouldNeverTemporarilyIgnore(other)) return;

        int bit = 1 << other.gameObject.layer;
        if ((noPhysicalCollisionMask.value & bit) == 0) return;

        Physics.IgnoreCollision(_col, other);

        _ignoredUntil[other] = now + ignoreCollisionSeconds;
    }

    private static bool ShouldNeverTemporarilyIgnore(Collider other)
    {
        if (other == null) return false;

        // Keep physical contact with scripted movers so they cannot phase through each other.
        if (other.GetComponentInParent<CrossTrackObstacle>() != null) return true;
        if (other.GetComponentInParent<ShuttleTrackObstacle>() != null) return true;
        if (other.GetComponentInParent<TrackObstacleBounceBack>() != null) return true;

        return false;
    }


    private void UpdateIgnoredCollisions(float now)
    {
        if (_ignoredUntil.Count == 0) return;

        _toRestore.Clear();

        foreach (var kv in _ignoredUntil)
        {
            if (kv.Key == null || now >= kv.Value)
                _toRestore.Add(kv.Key);
        }

        for (int i = 0; i < _toRestore.Count; i++)
        {
            var c = _toRestore[i];
            if (c != null && _col != null)
                Physics.IgnoreCollision(_col, c, false);

            _ignoredUntil.Remove(c);
        }
    }

    private bool HasPassedVoidWall()
    {
        Vector3 pos = _rb != null ? _rb.position : transform.position;
        if (VoidWallWorldCull.HasPassedDeathPoint(_dist))
            return true;
        return VoidWallWorldCull.HasWorldPassedDeathPoint(pos);
    }

    private float GetDistanceAlongTrack(Vector3 worldPos)
    {
        float best = float.MaxValue;
        int bestIdx = 0;
        float bestT = 0f;

        for (int i = 0; i < _path.Count - 1; i++)
        {
            Vector3 a = _path[i];
            Vector3 b = _path[i + 1];
            Vector3 ab = b - a;
            float abSqr = ab.sqrMagnitude;
            if (abSqr < 1e-6f) continue;

            float t = Mathf.Clamp01(Vector3.Dot(worldPos - a, ab) / abSqr);
            Vector3 proj = Vector3.Lerp(a, b, t);
            float d = (worldPos - proj).sqrMagnitude;

            if (d < best)
            {
                best = d;
                bestIdx = i;
                bestT = t;
            }
        }

        float segLen = Vector3.Distance(_path[bestIdx], _path[bestIdx + 1]);
        return _cumLengths[bestIdx] + bestT * segLen;
    }

    /// <summary>
    /// Car damage uses the same contact pipeline as the rest of Unity physics: <see cref="OnCollisionEnter"/> only.
    /// The obstacle must be allowed to collide with the car in the Physics layer matrix (triggers do not fire this).
    /// </summary>
    private void TryHandleCarCollisionEnter(Collision collision, float now)
    {
        if (_forcefieldDetached || !damagePlayerOnHit || now < _nextAllowedCarHitTime) return;

        Collider other = collision.collider;
        if (other == null || other.isTrigger) return;

        CarController car = other.GetComponentInParent<CarController>();
        if (car == null) return;

        if (car.TryGetComponent(out CarForcefield forcefield) &&
            forcefield.TryInterceptObstacleForOverlapHit(_col))
        {
            _nextAllowedCarHitTime = now + hitDamageCooldown;
            return;
        }

        ApplyCarDamageAndDetach(car, collision, now);
    }

    private void ApplyCarDamageAndDetach(CarController car, Collision collision, float now)
    {
        if (!car.TryCrashFromObstacleCollision(
                collision,
                out Vector3 contactPoint,
                out Vector3 contactNormal,
                out float impactSpeed))
        {
            return;
        }

        if (car.FuelFocusSoftCrash)
        {
            car.ApplyFuelFocusSoftCrash(contactPoint, impactSpeed, questCrashSource: this);
            Vector3 launchDir = car.GetSoftCrashLaunchDirection(transform.position);
            RacingObstacle racing = GetComponent<RacingObstacle>();
            if (racing == null)
                racing = GetComponentInChildren<RacingObstacle>(true);
            if (racing != null)
                racing.LaunchFromCarSoftCrash(launchDir, car.SoftCrashDestroyVfx);
            else
                SoftCrashHop.Begin(gameObject, launchDir, car.SoftCrashDestroyVfx, 0, car);

            _nextAllowedCarHitTime = now + hitDamageCooldown;
            return;
        }

        Collider carCol = collision.collider;
        IgnoreCollisionTemporarily(carCol, now);

        Vector3 hitDir = (car.transform.position - _rb.position);
        hitDir.y = 0f;
        if (hitDir.sqrMagnitude < 0.0001f) hitDir = -contactNormal;
        hitDir.Normalize();

        if (useCentralizedCrashSeverity)
        {
            float extra = centralizedSeverityExtraMultiplier > 0f ? centralizedSeverityExtraMultiplier : 1f;
            car.ApplyExternalCrashDamage(
                hitDir,
                impactSpeed,
                contactPoint,
                crashFxSeverity,
                transform,
                _rb,
                contactNormal,
                extra);
        }
        else
        {
            car.ApplyDirectDamageWithCrashFX(
                hitHpDamage,
                hitFuelPercent,
                contactPoint,
                contactNormal,
                hitDir,
                impactSpeed,
                crashFxSeverity,
                questCrashSource: this);
        }

        Vector3 awayFromCar = (_rb.position - car.transform.position);
        awayFromCar.y = 0f;
        if (awayFromCar.sqrMagnitude < 0.0001f) awayFromCar = -hitDir;
        awayFromCar.Normalize();

        if (!keepPathingOnVehicleHit)
        {
            float impulseMag = carHitDetachImpulse > 0f ? carHitDetachImpulse : _estimatedVel.magnitude;
            if (impulseMag < 1f) impulseMag = 5f;

            DetachForForcefieldLaunch();
            _rb.AddForce(awayFromCar * impulseMag + Vector3.up * 2f, ForceMode.Impulse);
        }

        _nextAllowedCarHitTime = now + hitDamageCooldown;
    }


    private void SampleAlongPath(float dist, out Vector3 pos, out Vector3 fwd)
    {
        dist = Mathf.Clamp(dist, 0f, _totalLength);

        int idx = 0;
        for (int i = 0; i < _cumLengths.Length - 1; i++)
        {
            if (_cumLengths[i + 1] >= dist) { idx = i; break; }
        }

        float segLen = _cumLengths[idx + 1] - _cumLengths[idx];
        float t = (dist - _cumLengths[idx]) / Mathf.Max(segLen, 0.0001f);

        pos = Vector3.Lerp(_path[idx], _path[idx + 1], t);
        fwd = (_path[idx + 1] - _path[idx]).normalized;
    }

    private static void GenerateSmoothedPath(List<Vector3> src, int subdivisionsPerSegment, List<Vector3> outPts)
    {
        outPts.Clear();
        if (src == null || src.Count < 2) return;

        for (int i = 0; i < src.Count - 1; i++)
        {
            Vector3 p0 = src[Mathf.Max(i - 1, 0)];
            Vector3 p1 = src[i];
            Vector3 p2 = src[i + 1];
            Vector3 p3 = src[Mathf.Min(i + 2, src.Count - 1)];

            for (int s = 0; s < subdivisionsPerSegment; s++)
            {
                float t = s / (float)subdivisionsPerSegment;
                outPts.Add(CatmullRom(p0, p1, p2, p3, t));
            }
        }

        outPts.Add(src[src.Count - 1]);
    }

    private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float t2 = t * t;
        float t3 = t2 * t;

        return 0.5f * (
            (2f * p1) +
            (-p0 + p2) * t +
            (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
            (-p0 + 3f * p1 - 3f * p2 + p3) * t3
        );
    }
}