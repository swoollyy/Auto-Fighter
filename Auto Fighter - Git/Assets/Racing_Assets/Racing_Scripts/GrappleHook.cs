using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// L3 gives a side-fling speed boost past the aimed obstacle, then lets normal driving and drift use that speed.
/// The extra speed raises the cap and fades off the same way other boosts do.
/// Driving with the rope's pull — turning and moving toward the hooked object — raises that
/// boost, and the lens, FOV, and camera drop that come with it. Holding your own line keeps the base tier.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(80)]
public class GrappleHook : MonoBehaviour
{
    [SerializeField] private bool grappleEnabled = true;
    [SerializeField, Min(0.2f)] private float cooldownSeconds = 3.5f;
    [SerializeField, Min(2f)] private float maxAcquireRange = 24f;
    [SerializeField, Min(0.5f)] private float minLatchRadius = 2f;
    [Tooltip("Speed added toward the side of the obstacle you are hooking from. This can exceed max speed.")]
    [SerializeField, Min(0f)] private float pullSpeed = 15f;
    [Tooltip("How far beside the obstacle the fling is aimed, on the side you are coming from.")]
    [SerializeField, Min(0f)] private float aimSideOffset = 1f;
    [Tooltip("Pull toward the hooked object, in meters per second squared. Strongest when the hook sits off your travel line. Holds briefly after the rope vanishes, then fades.")]
    [SerializeField, Min(0f)] private float sidePushSpeed = 12.8f;
    [Tooltip("How much stronger the grapple gets when you drive with its pull. 0.5 means 50% more speed, lens, FOV, and camera drop than the base hook.")]
    [SerializeField, Range(0f, 1.5f)] private float flowTierBonus = 0.5f;
    [Tooltip("How long the car takes to ease from its current velocity into the fling.")]
    [SerializeField, Min(0.05f)] private float speedRiseSeconds = 0.7f;
    [Tooltip("How long the extra speed from the rope takes to fade back off.")]
    [SerializeField, Min(0.05f)] private float speedFallSeconds = .9f;
    [Tooltip("After the rope vanishes, keep the pull and speed for this long before they fade.")]
    [SerializeField, Min(0f)] private float ropeLingerSeconds = 0.14f;
    [Tooltip("How long the leftover pull and speed take to fade out after the linger.")]
    [SerializeField, Min(0.05f)] private float ropeWeenSeconds = 0.175f;
    [SerializeField, Min(0f)] private float crosshairSpinDegreesPerSecond = 42f;
    [SerializeField, Min(0.1f)] private float crosshairSizeFar = 0.55f;
    [SerializeField, Min(0.1f)] private float crosshairSizeNear = 2.35f;
    [SerializeField, Range(0f, 1f)] private float aimConeDot = 0.25f;

    static readonly Collider[] OverlapBuffer = new Collider[48];
    public const string SpeedBoostId = "grapple_rope";

    CarController _car;
    Rigidbody _rb;
    LineRenderer _crosshair;
    LineRenderer _rope;
    float _spin;
    float _cooldownUntil;
    bool _burstPending;
    bool _holdBurst;
    float _phaseStart;
    float _riseEnd;
    float _fallEnd;
    Vector3 _pullDirection;
    float _appliedExtra;
    float _appliedBase;
    float _speedPeak;
    bool _pullScaled;
    bool _ropeDismissed;
    float _connectedTime;
    float _lingerStart = -1f;
    float _plannedRiseEnd;
    Vector3 _lingerPull;
    float _attachShakeAt = -1f;
    bool _attachShakePlayed;
    Transform _anchor;
    Vector3 _localCenter;
    Vector3 _launchForward;
    Vector3 _flowPull;
    float _flow01;
    float _flowVel;

    public bool GrappleEnabled => grappleEnabled && IsLoadoutActive();
    public bool IsLatched => _holdBurst;

    /// <summary>0 = base grapple. 1 = fully driving with the rope's pull.</summary>
    public float FlowAlign01 => _flow01;

    /// <summary>1 on the base tier. 1.5 when <see cref="flowTierBonus"/> is 0.5 and you are fully riding the pull.</summary>
    public float FlowTierScale => 1f + Mathf.Max(0f, flowTierBonus) * Mathf.Clamp01(_flow01);

    /// <summary>Rope is still on the object and yanking the car.</summary>
    public bool IsPulling => (_burstPending || _holdBurst) && !_ropeDismissed && _anchor != null;

    /// <summary>
    /// Boost FOV while the hook is launching the car.
    /// A connection that snaps immediately does not hold this.
    /// </summary>
    public bool WantsBoostPresentation
    {
        get
        {
            if (!_holdBurst && !_burstPending)
                return false;
            if (!_pullScaled && IsPulling)
                return true;
            return _holdBurst && _speedPeak >= pullSpeed * 0.45f && Time.time < _fallEnd;
        }
    }

    public bool IsCoolingDown => Time.time < _cooldownUntil;
    public float CooldownRemaining => Mathf.Max(0f, _cooldownUntil - Time.time);
    public float CooldownDuration => Mathf.Max(0.01f, cooldownSeconds);
    public bool CooldownHudVisible => IsLoadoutActive() && IsCoolingDown;

    public void ResetCooldownNow()
    {
        _cooldownUntil = 0f;
    }

    bool IsLoadoutActive()
    {
        RacingSkillTreeManager skills = RacingSkillTreeManager.Instance;
        if (skills == null || skills.GetLevel(SkillType.GrappleHookUnlock) <= 0)
            return false;

        RacingQuestUnlockManager quest = RacingQuestUnlockManager.Instance;
        if (quest != null && !quest.IsItemEquipped(RacingQuestRunItem.GrappleHook))
            return false;

        return true;
    }

    void Awake()
    {
        _car = GetComponent<CarController>();
        _rb = GetComponent<Rigidbody>();
        _crosshair = CreateLine("GrappleCrosshair", 0.08f);
        _rope = CreateLine("GrappleRope", 0.06f);
        _crosshair.positionCount = 5;
        _rope.positionCount = 2;
        _crosshair.enabled = false;
        _rope.enabled = false;
    }

    void OnDestroy()
    {
        if (_crosshair != null)
            Destroy(_crosshair.gameObject);
        if (_rope != null)
            Destroy(_rope.gameObject);
    }

    void Update()
    {
        if (!GrappleEnabled || _car == null || _rb == null)
        {
            if (IsLatched || _burstPending || _holdBurst)
                Release(startCooldown: false);
            HideVisuals();
            return;
        }

        if (_car.IsInCrash || _car.IsOutOfFuel)
        {
            if (IsLatched || _burstPending || _holdBurst)
                Release(startCooldown: _car.IsInCrash);
            HideVisuals();
            return;
        }

        if (IsLatched || _burstPending || _holdBurst)
        {
            HideCrosshair();
            if (_anchor == null)
                _ropeDismissed = true;
            UpdateRope();
            TryPlayAttachShake();
            return;
        }

        if (IsCoolingDown)
        {
            HideCrosshair();
            return;
        }

        GrappleAcquire target = FindAcquire(out float distance);
        if (!target.IsValid)
        {
            HideCrosshair();
            return;
        }

        UpdateCrosshair(target, distance);
        if (IsGrapplePressed())
            TryPull(target);
    }

    void FixedUpdate()
    {
        if (_rb == null)
            return;

        if (_burstPending)
        {
            _burstPending = false;
            if (_pullDirection.sqrMagnitude > 1e-6f)
            {
                _holdBurst = true;
                _appliedExtra = 0f;
                _appliedBase = 0f;
                _pullScaled = false;
                _speedPeak = pullSpeed;
                if (_car != null)
                {
                    float total = Mathf.Max(0.05f, speedRiseSeconds + speedFallSeconds);
                    float ramp = Mathf.Clamp01(speedFallSeconds / total);
                    // Cap starts tiny and grows with speed actually gained, so a snap cannot pay the full boost.
                    _car.AddSpeedBoost(SpeedBoostId, 0.01f, total, ramp, false);
                }
            }
        }

        if (IsRopePulling())
            _connectedTime += Time.fixedDeltaTime;

        UpdateFlow(_holdBurst);

        if (_holdBurst && !_pullScaled && _lingerStart < 0f && !IsRopePulling())
            BeginLingerAfterRope();

        if (!_holdBurst)
            return;

        // Add only the new slice of rope speed. Driving and drift keep the velocity after that.
        // Riding the pull scales that slice. The base curve stays put so a later fade cannot double it.
        float baseExtra = EvaluateRopeExtra(Time.time);
        float extra = _pullScaled ? baseExtra : baseExtra * FlowTierScale;
        if (!_pullScaled && Time.time <= ActiveRiseEnd() && _car != null)
            _car.SetSpeedBoostPeak(SpeedBoostId, Mathf.Max(0.01f, extra));

        float add = extra - _appliedExtra;
        if (add > 0.02f)
        {
            Vector3 v = _rb.velocity;
            Vector3 planar = new Vector3(v.x, 0f, v.z) + _pullDirection * add;
            _rb.velocity = new Vector3(planar.x, v.y, planar.z);
        }
        _appliedExtra = Mathf.Max(_appliedExtra, extra);
        _appliedBase = Mathf.Max(_appliedBase, baseExtra);

        float pullScale = PullAfterRopeScale();
        if (pullScale > 0.02f)
        {
            Vector3 pull = Vector3.zero;
            if (IsRopePulling())
            {
                Vector3 toAnchor = AnchorCenter() - _rb.position;
                toAnchor.y = 0f;
                pull = SidePush(toAnchor);
                if (pull.sqrMagnitude > 0.01f)
                    _lingerPull = pull;
            }
            else if (_lingerPull.sqrMagnitude > 0.01f)
            {
                pull = _lingerPull;
            }

            if (pull.sqrMagnitude > 0.01f)
                _rb.AddForce(pull * pullScale, ForceMode.Acceleration);
        }

        if (Time.time >= ActiveFallEnd())
            Release(startCooldown: false);
    }

    void BeginLingerAfterRope()
    {
        // Fired while already past the object: don't pay the full boost.
        if (_connectedTime < 0.12f)
        {
            ScaleBoostToConnection();
            return;
        }

        float planned = _plannedRiseEnd > _phaseStart ? _plannedRiseEnd : _riseEnd;
        float clockEnd = Mathf.Max(_phaseStart + 0.01f, planned);
        float along = Mathf.Clamp01(Mathf.InverseLerp(_phaseStart, clockEnd, Time.time));
        _speedPeak = Mathf.Max(_appliedBase, pullSpeed * Mathf.SmoothStep(0f, 1f, along));

        _lingerStart = Time.time;
        float hold = Mathf.Max(0.05f, ropeLingerSeconds);
        float ween = Mathf.Max(0.05f, ropeWeenSeconds);
        _riseEnd = Time.time + hold;
        _fallEnd = _riseEnd + ween;

        if (_car == null)
            return;
        float tail = hold + ween;
        _car.SetSpeedBoostPeak(SpeedBoostId, Mathf.Max(_speedPeak, 0.01f), tail, ween / tail);
    }

    float ActiveRiseEnd()
    {
        if (_lingerStart >= 0f)
            return _riseEnd;
        return _plannedRiseEnd > _phaseStart ? _plannedRiseEnd : _riseEnd;
    }

    float ActiveFallEnd()
    {
        return _fallEnd > 0f ? _fallEnd : _riseEnd;
    }

    float PullAfterRopeScale()
    {
        if (_pullScaled)
            return 0f;
        if (IsRopePulling())
            return 1f;
        if (_lingerStart < 0f)
            return 0f;

        float age = Time.time - _lingerStart;
        if (age <= ropeLingerSeconds)
            return 1f;
        float ween = Mathf.Max(0.05f, ropeWeenSeconds);
        float t = (age - ropeLingerSeconds) / ween;
        if (t >= 1f)
            return 0f;
        return 1f - Mathf.SmoothStep(0f, 1f, t);
    }

    /// <summary>
    /// The rope let go before the pull finished. Keep only the speed gained while it was attached.
    /// </summary>
    void ScaleBoostToConnection()
    {
        _pullScaled = true;
        float earned = Mathf.Max(0f, _appliedExtra);
        float fraction = pullSpeed > 0.01f ? Mathf.Clamp01(_appliedBase / pullSpeed) : 0f;
        _speedPeak = earned;
        _riseEnd = Time.time;
        float fall = Mathf.Max(0.05f, speedFallSeconds * fraction);
        _fallEnd = Time.time + fall;
        _appliedExtra = Mathf.Min(_appliedExtra, earned);

        if (_car == null)
            return;
        if (earned < 0.35f)
            _car.RemoveSpeedBoost(SpeedBoostId);
        else
            _car.SetSpeedBoostPeak(SpeedBoostId, earned, fall, 1f);
    }

    bool IsRopePulling()
    {
        return !_ropeDismissed && _anchor != null && !HasPassedAnchor();
    }

    float EvaluateRopeExtra(float now)
    {
        if (_pullScaled)
        {
            float scaled = Mathf.Clamp01(Mathf.InverseLerp(_riseEnd, _fallEnd, now));
            return _speedPeak * (1f - Mathf.SmoothStep(0f, 1f, scaled));
        }

        if (_lingerStart >= 0f)
        {
            if (now <= _riseEnd)
                return _speedPeak;
            float faded = Mathf.Clamp01(Mathf.InverseLerp(_riseEnd, Mathf.Max(_riseEnd + 0.01f, _fallEnd), now));
            return _speedPeak * (1f - Mathf.SmoothStep(0f, 1f, faded));
        }

        float clockEnd = _plannedRiseEnd > _phaseStart ? _plannedRiseEnd : _riseEnd;
        if (now <= clockEnd)
        {
            float along = Mathf.Clamp01(Mathf.InverseLerp(_phaseStart, Mathf.Max(_phaseStart + 0.01f, clockEnd), now));
            return pullSpeed * Mathf.SmoothStep(0f, 1f, along);
        }

        float peak = _speedPeak > 0.01f ? _speedPeak : pullSpeed;
        float fall = Mathf.Clamp01(Mathf.InverseLerp(clockEnd, Mathf.Max(clockEnd + 0.01f, _fallEnd), now));
        return peak * (1f - Mathf.SmoothStep(0f, 1f, fall));
    }

    /// <summary>True when an obstacle or beast is inside the hook cone. Used by the first-time pause.</summary>
    public bool TryGetRangeTarget(out float distance)
    {
        distance = 0f;
        if (!GrappleEnabled || IsLatched || _burstPending || _holdBurst)
            return false;
        return FindAcquire(out distance).IsValid;
    }

    void TryPull(GrappleAcquire target)
    {
        if (!target.IsValid)
            return;

        _anchor = target.Anchor;
        _localCenter = _anchor.InverseTransformPoint(target.WorldCenter);
        Vector3 center = AnchorCenter();
        Vector3 to = center - _rb.position;
        to.y = 0f;
        if (to.sqrMagnitude < 0.04f)
            return;

        _pullDirection = SideFlingDirection(center, to);
        _launchForward = FlatDirection(transform.forward);
        _flowPull = to.normalized;
        _flow01 = 0f;
        _flowVel = 0f;
        _ropeDismissed = false;
        _pullScaled = false;
        _speedPeak = pullSpeed;
        _burstPending = true;
        _phaseStart = Time.time;
        _riseEnd = _phaseStart + speedRiseSeconds;
        _plannedRiseEnd = _riseEnd;
        _fallEnd = _riseEnd + speedFallSeconds;
        _connectedTime = 0f;
        _lingerStart = -1f;
        _lingerPull = Vector3.zero;
        _attachShakePlayed = false;
        _attachShakeAt = Time.time + 0.09f;
        _rope.enabled = true;
        HideCrosshair();
        PlayShake(0.07f, 0.16f, 18, 40f);
        _cooldownUntil = Time.time + cooldownSeconds;
    }

    void UpdateFlow(bool riding)
    {
        if (riding)
            RefreshFlowPull();

        float target = riding ? ComputeFlowTarget() : 0f;
        _flow01 = Mathf.SmoothDamp(_flow01, target, ref _flowVel, 0.14f, Mathf.Infinity, Time.fixedDeltaTime);
        if (!riding && _flow01 < 0.001f)
        {
            _flow01 = 0f;
            _flowVel = 0f;
        }
    }

    void RefreshFlowPull()
    {
        if (!IsRopePulling())
            return;

        Vector3 to = AnchorCenter() - _rb.position;
        to.y = 0f;
        if (to.sqrMagnitude < 0.04f)
            return;

        _flowPull = to.normalized;
    }

    /// <summary>
    /// 1 when the car is steering and moving along the rope, toward the hooked object.
    /// 0 when the hook is only being used as a straight speed boost.
    /// </summary>
    float ComputeFlowTarget()
    {
        Vector3 pull = _flowPull.sqrMagnitude > 1e-6f ? _flowPull : _pullDirection;
        if (pull.sqrMagnitude < 1e-6f)
            return 0f;
        pull.Normalize();

        Vector3 forward = FlatDirection(transform.forward);
        Vector3 launch = _launchForward.sqrMagnitude > 1e-6f ? _launchForward : forward;
        if (forward.sqrMagnitude < 1e-6f || launch.sqrMagnitude < 1e-6f)
            return 0f;

        Vector3 launchRight = Vector3.Cross(Vector3.up, launch);
        if (launchRight.sqrMagnitude < 1e-6f)
            return 0f;
        launchRight.Normalize();

        // The part of the pull that is not already the line the car was on.
        Vector3 lateral = pull - launch * Vector3.Dot(pull, launch);
        float offAxis = lateral.magnitude;

        float steer = 0f;
        if (_car != null && _car.SteerDirectionSign != 0)
            steer = _car.SteerDirectionSign * _car.SteerIntensity;
        // Reverse flips the stick, so the sign follows the way the nose actually turns.
        if (Vector3.Dot(_rb.velocity, transform.forward) < -0.05f)
            steer = -steer;

        float steerOff = Mathf.Clamp01(Mathf.Abs(steer));
        float travel = TravelAlong(pull);
        // Already aimed at the hook: driving that line is the pull. Steering off it gives the line up.
        float onLine = (1f - steerOff) * Mathf.Lerp(0.55f, 1f, travel);

        float turned = 0f;
        if (offAxis > 0.02f)
        {
            Vector3 lateralDir = lateral / offAxis;
            float pullSign = Mathf.Sign(Vector3.Dot(pull, launchRight));
            float steerInto = Mathf.Clamp01(steer * pullSign);

            Vector3 faceSwing = forward - launch * Vector3.Dot(forward, launch);
            float faceInto = Mathf.Clamp01(Vector3.Dot(faceSwing, lateralDir) / Mathf.Max(0.2f, offAxis));
            float commit = Mathf.Max(steerInto, faceInto);

            float velGain = 0f;
            Vector3 vel = _rb.velocity;
            vel.y = 0f;
            if (vel.sqrMagnitude > 9f)
            {
                Vector3 velDir = vel.normalized;
                Vector3 velSwing = velDir - launch * Vector3.Dot(velDir, launch);
                velGain = Mathf.Clamp01(Vector3.Dot(velSwing, lateralDir) / Mathf.Max(0.2f, offAxis));
            }

            // The stick or the nose has to come with the rope. Speed along that swing then fills the tier.
            turned = commit * Mathf.Lerp(0.7f, 1f, velGain);
        }

        // Dead ahead uses the on-line score. A hook off to the side uses the turn-in score.
        float lineWeight = 1f - Mathf.Clamp01(offAxis / 0.45f);
        return Mathf.Clamp01(Mathf.Lerp(turned, onLine, lineWeight));
    }

    float TravelAlong(Vector3 pull)
    {
        Vector3 vel = _rb.velocity;
        vel.y = 0f;
        if (vel.sqrMagnitude < 9f)
            return 1f;
        return Mathf.Clamp01(Vector3.Dot(vel.normalized, pull));
    }

    static Vector3 FlatDirection(Vector3 v)
    {
        v.y = 0f;
        return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.zero;
    }

    Vector3 SideFlingDirection(Vector3 obstacleCenter, Vector3 toObstacle)
    {
        Vector3 right = transform.right;
        right.y = 0f;
        if (right.sqrMagnitude < 1e-6f)
            right = Vector3.right;
        right.Normalize();

        float side = Vector3.Dot(_rb.position - obstacleCenter, right);
        if (Mathf.Abs(side) < 0.35f)
        {
            Vector3 velocity = _rb.velocity;
            velocity.y = 0f;
            side = Vector3.Dot(velocity, right);
        }

        float sideSign = side >= 0f ? 1f : -1f;
        Vector3 aimPoint = obstacleCenter + right * (sideSign * aimSideOffset);
        Vector3 fling = aimPoint - _rb.position;
        fling.y = 0f;
        if (fling.sqrMagnitude < 0.04f)
            return toObstacle.normalized;
        return fling.normalized;
    }

    Vector3 SidePush(Vector3 toObstacle)
    {
        Vector3 to = toObstacle;
        to.y = 0f;
        if (to.sqrMagnitude < 0.04f || sidePushSpeed <= 0f)
            return Vector3.zero;

        Vector3 travel = _rb != null ? _rb.velocity : Vector3.zero;
        travel.y = 0f;
        Vector3 axis;
        if (travel.sqrMagnitude > 4f)
            axis = travel.normalized;
        else
        {
            axis = transform.forward;
            axis.y = 0f;
            if (axis.sqrMagnitude < 1e-6f)
                return to.normalized * sidePushSpeed;
            axis.Normalize();
        }

        // Perpendicular to travel, toward the hook. This bends the car onto the rope
        // instead of adding another straight speed boost.
        Vector3 aim = to.normalized;
        Vector3 lateral = aim - axis * Vector3.Dot(aim, axis);
        return lateral * sidePushSpeed;
    }

    void Release(bool startCooldown)
    {
        _burstPending = false;
        _holdBurst = false;
        _phaseStart = 0f;
        _riseEnd = 0f;
        _fallEnd = 0f;
        _appliedExtra = 0f;
        _appliedBase = 0f;
        _speedPeak = 0f;
        _pullScaled = false;
        _ropeDismissed = false;
        _connectedTime = 0f;
        _lingerStart = -1f;
        _plannedRiseEnd = 0f;
        _lingerPull = Vector3.zero;
        _pullDirection = Vector3.zero;
        _launchForward = Vector3.zero;
        _flowPull = Vector3.zero;
        _attachShakeAt = -1f;
        _attachShakePlayed = true;
        _anchor = null;
        _rope.enabled = false;
        if (_car != null)
            _car.RemoveSpeedBoost(SpeedBoostId);
        if (startCooldown)
            _cooldownUntil = Time.time + cooldownSeconds;
    }

    struct GrappleAcquire
    {
        public Transform Anchor;
        public Vector3 WorldCenter;
        public bool IsValid => Anchor != null;
    }

    GrappleAcquire FindAcquire(out float distance)
    {
        distance = 0f;
        int mask = AcquireMask();
        int count = Physics.OverlapSphereNonAlloc(
            transform.position,
            maxAcquireRange,
            OverlapBuffer,
            mask,
            QueryTriggerInteraction.Ignore);

        GrappleAcquire best = default;
        float bestScore = float.MaxValue;
        Vector3 forward = transform.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 1e-6f)
            forward = Vector3.forward;
        forward.Normalize();

        for (int i = 0; i < count; i++)
        {
            Collider col = OverlapBuffer[i];
            OverlapBuffer[i] = null;
            if (col == null || col.isTrigger)
                continue;
            if (col.transform.IsChildOf(transform))
                continue;

            if (!TryResolveAcquire(col, out Transform anchor, out Vector3 center))
                continue;

            Vector3 to = center - transform.position;
            to.y = 0f;
            float dist = to.magnitude;
            if (dist < 0.5f || dist > maxAcquireRange)
                continue;

            float align = Vector3.Dot(forward, to / dist);
            if (align < aimConeDot)
                continue;

            // Closest to the nose line wins. Distance only separates two targets on that same line.
            float offNose = 1f - align;
            float score = offNose * 100f + dist * 0.15f;
            if (score < bestScore)
            {
                bestScore = score;
                best = new GrappleAcquire { Anchor = anchor, WorldCenter = center };
                distance = dist;
            }
        }

        ConsiderBeasts(forward, ref best, ref bestScore, ref distance);
        return best;
    }

    void ConsiderBeasts(Vector3 forward, ref GrappleAcquire best, ref float bestScore, ref float distance)
    {
        // Beasts are on the Wall layer, so the projectile overlap never sees them.
        TrackCreature[] creatures = FindObjectsOfType<TrackCreature>();
        for (int i = 0; i < creatures.Length; i++)
        {
            TrackCreature creature = creatures[i];
            if (creature == null || creature.IsDead || !creature.IsLargeCreature)
                continue;

            Vector3 center = CreatureCenter(creature);
            Vector3 to = center - transform.position;
            to.y = 0f;
            float dist = to.magnitude;
            if (dist < 0.5f || dist > maxAcquireRange)
                continue;

            float align = Vector3.Dot(forward, to / dist);
            if (align < aimConeDot)
                continue;

            float offNose = 1f - align;
            float score = offNose * 100f + dist * 0.15f;
            if (score >= bestScore)
                continue;

            bestScore = score;
            best = new GrappleAcquire { Anchor = creature.transform, WorldCenter = center };
            distance = dist;
        }
    }

    static int AcquireMask()
    {
        int mask = 0;
        // Obstacles the hook already used sit on Projectile. Beasts are scored separately.
        string[] layers = { "Projectile", "Creatures", "Environment", "Log" };
        for (int i = 0; i < layers.Length; i++)
        {
            int layer = LayerMask.NameToLayer(layers[i]);
            if (layer >= 0)
                mask |= 1 << layer;
        }
        return mask == 0 ? ~0 : mask;
    }

    static bool TryResolveAcquire(Collider col, out Transform anchor, out Vector3 center)
    {
        anchor = null;
        center = Vector3.zero;

        // A rock the gorilla has already thrown is a hook target. The same prop
        // sitting in the world is not.
        GorillaThrownProp thrownProp = col.GetComponentInParent<GorillaThrownProp>();
        if (thrownProp != null)
        {
            anchor = thrownProp.transform;
            center = TransformCenter(thrownProp.transform);
            return true;
        }

        if (IsEnvironmentProp(col))
            return false;

        // Beasts live on Wall. Take those before generic obstacles, and do not hook the wall itself.
        TrackCreature creature = col.GetComponentInParent<TrackCreature>();
        if (creature != null && !creature.IsDead && creature.IsLargeCreature)
        {
            anchor = creature.transform;
            center = CreatureCenter(creature);
            return true;
        }

        int wall = LayerMask.NameToLayer("Wall");
        if (wall >= 0 && col.gameObject.layer == wall)
            return false;

        RacingObstacle obstacle = col.GetComponentInParent<RacingObstacle>();
        if (obstacle != null && !obstacle.SoftCrashConsumed && obstacle.GetComponentInParent<SoftCrashHop>() == null)
        {
            anchor = obstacle.transform;
            center = ObstacleCenter(obstacle);
            return true;
        }

        return false;
    }

    static Vector3 CreatureCenter(TrackCreature creature)
    {
        Renderer[] renderers = creature.GetComponentsInChildren<Renderer>();
        bool any = false;
        Bounds bounds = default;
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null || !renderer.enabled)
                continue;
            if (!any)
            {
                bounds = renderer.bounds;
                any = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }

        if (any)
            return bounds.center;

        Collider body = creature.GetComponentInChildren<Collider>();
        return body != null ? body.bounds.center : creature.transform.position;
    }

    void UpdateCrosshair(GrappleAcquire target, float distance)
    {
        _spin = Mathf.Repeat(_spin + crosshairSpinDegreesPerSecond * Time.deltaTime, 360f);
        float closeness = 1f - Mathf.InverseLerp(maxAcquireRange, minLatchRadius, distance);
        float size = Mathf.Lerp(crosshairSizeFar, crosshairSizeNear, closeness);

        Vector3 point = target.WorldCenter;
        Camera cam = Camera.main;
        Vector3 toCam = cam != null ? cam.transform.position - point : -transform.forward;
        if (toCam.sqrMagnitude < 0.01f)
            toCam = Vector3.back;
        _crosshair.transform.SetPositionAndRotation(
            point,
            Quaternion.LookRotation(-toCam.normalized, Vector3.up) * Quaternion.Euler(0f, 0f, _spin));

        float half = size * 0.5f;
        _crosshair.SetPosition(0, new Vector3(-half, -half, 0f));
        _crosshair.SetPosition(1, new Vector3(half, -half, 0f));
        _crosshair.SetPosition(2, new Vector3(half, half, 0f));
        _crosshair.SetPosition(3, new Vector3(-half, half, 0f));
        _crosshair.SetPosition(4, new Vector3(-half, -half, 0f));
        _crosshair.enabled = true;
    }

    void UpdateRope()
    {
        if (_rope == null)
            return;
        if (_ropeDismissed || _anchor == null || _rb == null || HasPassedAnchor())
        {
            _ropeDismissed = true;
            _rope.enabled = false;
            return;
        }

        _rope.enabled = true;
        _rope.SetPosition(0, _rb.position + Vector3.up * 0.45f);
        _rope.SetPosition(1, AnchorCenter());
    }

    bool HasPassedAnchor()
    {
        Vector3 toAnchor = AnchorCenter() - _rb.position;
        toAnchor.y = 0f;
        if (toAnchor.sqrMagnitude < 0.04f)
            return true;

        Vector3 travel = _rb.velocity;
        travel.y = 0f;
        if (travel.sqrMagnitude < 4f)
        {
            travel = transform.forward;
            travel.y = 0f;
        }
        if (travel.sqrMagnitude < 1e-6f)
            return false;

        return Vector3.Dot(toAnchor, travel.normalized) <= 0f;
    }

    Vector3 AnchorCenter()
    {
        if (_anchor == null)
            return transform.position;
        return _anchor.TransformPoint(_localCenter);
    }

    static bool IsEnvironmentProp(Collider col)
    {
        int environment = LayerMask.NameToLayer("Environment");
        if (environment < 0 || col == null)
            return false;

        Transform walk = col.transform;
        while (walk != null)
        {
            if (walk.gameObject.layer == environment)
                return true;
            walk = walk.parent;
        }
        return false;
    }

    static Vector3 TransformCenter(Transform root)
    {
        if (root == null)
            return Vector3.zero;

        Renderer[] renderers = root.GetComponentsInChildren<Renderer>();
        bool any = false;
        Bounds bounds = default;
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null || !renderer.enabled)
                continue;
            if (!any)
            {
                bounds = renderer.bounds;
                any = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }

        if (any)
            return bounds.center;

        Collider body = root.GetComponentInChildren<Collider>();
        return body != null ? body.bounds.center : root.position;
    }

    static Vector3 ObstacleCenter(RacingObstacle obstacle)
    {
        Renderer[] renderers = obstacle.GetComponentsInChildren<Renderer>();
        bool any = false;
        Bounds bounds = default;
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null || !renderer.enabled)
                continue;
            if (!any)
            {
                bounds = renderer.bounds;
                any = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }

        if (any)
            return bounds.center;

        Collider col = obstacle.GetComponentInChildren<Collider>();
        return col != null ? col.bounds.center : obstacle.transform.position;
    }

    void HideCrosshair()
    {
        if (_crosshair != null)
            _crosshair.enabled = false;
    }

    void HideVisuals()
    {
        HideCrosshair();
        if (_rope != null)
            _rope.enabled = false;
    }

    void TryPlayAttachShake()
    {
        if (_attachShakePlayed || _attachShakeAt < 0f || Time.time < _attachShakeAt)
            return;

        _attachShakePlayed = true;
        if (!IsPulling)
            return;

        PlayShake(0.16f, 0.3f, 14, 55f);
    }

    static void PlayShake(float duration, float strength, int vibrato, float randomness)
    {
        Camera cam = Camera.main;
        if (cam == null)
            return;
        CameraFollow follow = cam.GetComponent<CameraFollow>();
        if (follow != null)
            follow.StartShake(duration, strength, vibrato, randomness);
    }

    static bool IsGrapplePressed()
    {
        if (RacingInputReader.Instance != null)
            return RacingInputReader.Instance.GrappleDown;

        if (Gamepad.current != null && Gamepad.current.leftStickButton.wasPressedThisFrame)
            return true;
        Keyboard keyboard = Keyboard.current;
        return keyboard != null && keyboard.fKey.wasPressedThisFrame;
    }

    LineRenderer CreateLine(string name, float width)
    {
        var go = new GameObject(name);
        var line = go.AddComponent<LineRenderer>();
        line.useWorldSpace = name == "GrappleRope";
        line.loop = false;
        line.widthMultiplier = width;
        line.numCapVertices = 2;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
        line.startColor = new Color(0.55f, 0.95f, 1f, 0.95f);
        line.endColor = line.startColor;

        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
            shader = Shader.Find("Sprites/Default");
        if (shader != null)
        {
            var mat = new Material(shader);
            if (mat.HasProperty("_BaseColor"))
                mat.SetColor("_BaseColor", line.startColor);
            else if (mat.HasProperty("_Color"))
                mat.SetColor("_Color", line.startColor);
            line.material = mat;
        }

        return line;
    }
}
