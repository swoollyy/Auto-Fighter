using System.Collections.Generic;
using UnityEngine;

/// <summary>
    /// Kinematic log that rolls along the procedural track and rams other obstacles.
/// Hitting the player soft-crashes the car and knocks this log into a physics tumble.
/// Hitting another obstacle launches that obstacle; the log keeps its path (it wins the contact).
/// A tree is the exception: the trunk falls, and the log leaves the path.
/// It also leaves the scripted path when struck by a beast, when colliding/overlapping another rolling log
/// (both logs detach), or when forcefield-launched.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Rigidbody))]
public class RollingLogAlongTrack : MonoBehaviour
{
    [Header("Track")]
    [SerializeField] private ProceduralTrackGenerator trackGenerator;
    [Tooltip("Ignored at runtime — follows ProceduralTrackGenerator's road mesh centerline.")]
    [SerializeField] private bool useSmoothing = true;
    [SerializeField, Min(1)] private int smoothingSubdivisionsPerSegment = 6;

    [Header("Placement")]
    [SerializeField] private LayerMask roadLayer = ~0;
    [SerializeField] private float raycastStartHeight = 6f;
    [SerializeField] private float raycastDownDistance = 24f;
    [SerializeField] private float heightOffset = 0.12f;
    [Tooltip("Clamp lateral offset to this fraction of half road width.")]
    [SerializeField, Range(0.05f, 1f)] private float lateralClampFraction = 0.85f;

    [Header("Roll visual")]
    [SerializeField, Min(0.05f)] private float rollRadius = 0.35f;
    [SerializeField] private Vector3 rollLocalAxis = Vector3.right;

    [Header("Collision (scripted phase)")]
    [Tooltip("Discrete avoids speculative early contacts on fast kinematic movers. Continuous can register hits before the mesh visually reaches the car.")]
    [SerializeField] private CollisionDetectionMode scriptedCollisionDetection = CollisionDetectionMode.Discrete;
    [Tooltip("Interpolation blends between FixedUpdate steps so the mesh can lag behind the rigidbody pose used for physics — crashes can feel early. None keeps visuals aligned with hit detection.")]
    [SerializeField] private RigidbodyInterpolation scriptedInterpolation = RigidbodyInterpolation.None;
    [Tooltip("Clamp contact offset on solid colliders (smaller = tighter contacts). 0 = leave prefab values unchanged.")]
    [SerializeField, Min(0f)] private float maxColliderContactOffset = 0.02f;

    [Header("Lifecycle")]
    [SerializeField, Min(5f)] private float despawnDistanceFromPlayer = 120f;
    [Tooltip("Despawn scripted logs if they have barely moved for this many seconds.")]
    [SerializeField, Min(0.25f)] private float stuckDespawnSeconds = 3.5f;
    [Tooltip("Movement under this distance per FixedUpdate counts as 'not moving' for stuck despawn.")]
    [SerializeField, Min(0.0001f)] private float stuckMoveEpsilonPerStep = 0.02f;

    [Header("Ramp blocking")]
    [Tooltip("If enabled, scripted logs that are regressing (rolling backward along the track, e.g. toward the player) stop before entering ramp surfaces instead of climbing onto ramps.")]
    [SerializeField] private bool stopBeforeRamps = true;
    [Tooltip("If enabled, scripted logs progressing forward along the track ride up ramps and launch off the lip into physics instead of stopping.")]
    [SerializeField] private bool forwardLogsRideRamps = true;
    [Tooltip("Distance ahead (meters along track) used to detect the ramp lip so forward logs launch at the top edge instead of snapping back down.")]
    [SerializeField, Min(0.05f)] private float rampLaunchLookahead = 0.75f;
    [Tooltip("Multiplies the vertical climb speed the log built up on the ramp when launching. >1 exaggerates the pop off the lip.")]
    [SerializeField, Min(0f)] private float rampLaunchUpMultiplier = 1.1f;
    [Tooltip("Minimum upward launch speed off a ramp lip so forward logs always get airborne naturally.")]
    [SerializeField, Min(0f)] private float rampLaunchMinUpSpeed = 2.5f;
    [Tooltip("Rolling spin applied when launching off a ramp (scaled by launch speed) so the log keeps tumbling naturally in the air.")]
    [SerializeField, Min(0f)] private float rampLaunchSpinFactor = 0.15f;

    [Header("Physics release")]
    [Tooltip("Optional extra layers to ignore for detaching (in addition to static world with no obstacle scripts).")]
    [SerializeField] private LayerMask detachIgnoreLayers;
    [SerializeField, Min(0f)] private float ramHorizontalImpulse = 14f;
    [SerializeField, Min(0f)] private float ramUpImpulse = 3f;
    [Tooltip("Player CarController + NPC: multiplies ramUpImpulse (old generic car path used 0.6×).")]
    [SerializeField, Min(0f)] private float vehicleRamUpMultiplier = 1.65f;
    [Tooltip("Player + NPC: multiplies ramHorizontalImpulse for vehicle hits.")]
    [SerializeField, Min(0f)] private float vehicleRamHorizontalMultiplier = 1f;
    [SerializeField, Min(0f)] private float selfDetachExtraUp = 1.5f;
    [SerializeField, Min(0f)] private float beastKnockHorizontal = 16f;
    [SerializeField, Min(0f)] private float beastKnockUp = 14f;
    [Header("Scripted overlap fallback")]
    [Tooltip("Fallback for kinematic-vs-kinematic setups: if collision callbacks don't fire, detect overlaps and still ram bounce-back obstacles.")]
    [SerializeField] private bool enableScriptedOverlapRamFallback = true;
    [SerializeField, Min(0f)] private float overlapRamCooldown = 0.2f;
    [Tooltip("Scripted logs and NPCTrafficCar are both kinematic while driving; PhysX will not emit contact callbacks between them. Overlap probe applies the same crash+ram as a real collision.")]
    [SerializeField] private bool enableScriptedNpcTrafficOverlapHit = true;
    [Tooltip("Scripted logs are kinematic; PhysX usually skips log-vs-log collision callbacks. Overlap probe detaches BOTH logs from their paths when they intersect.")]
    [SerializeField] private bool enableScriptedLogOverlapRelease = true;
    [Tooltip("While overlapping a dynamic player/NPC vehicle, keep applying ram force each FixedUpdate so a crashed car cannot pin the log and make it look like it slowed down.")]
    [SerializeField] private bool enableScriptedVehicleSustainedPush = true;
    [Tooltip("If the log barely moves for this long while wedged against a vehicle, detach to physics with full scripted momentum.")]
    [SerializeField] private bool enableVehicleBlockRelease = true;
    [SerializeField, Min(0.05f)] private float vehicleBlockReleaseSeconds = 0.35f;
    [Tooltip("Actual displacement / expected displacement per step below this counts as wedged.")]
    [SerializeField, Range(0.05f, 0.95f)] private float vehicleBlockMoveFraction = 0.35f;

    [Header("RacingObstacle ram (props)")]
    [Tooltip("Extra horizontal oomph vs RacingObstacle: base ramHorizontalImpulse is multiplied by this.")]
    [SerializeField, Min(0.01f)] private float racingObstacleRamPushMultiplier = 1.15f;
    [Tooltip("Extra upward oomph vs RacingObstacle: base ramUpImpulse is multiplied by this.")]
    [SerializeField, Min(0.01f)] private float racingObstacleRamUpMultiplier = 1.22f;
    [Tooltip("Added on top after the multiplier (impulse units). Small nudge without changing global ram.")]
    [SerializeField, Min(0f)] private float racingObstacleRamPushAdd = 1.25f;
    [SerializeField, Min(0f)] private float racingObstacleRamUpAdd = 0.35f;

    [Header("RacingObstacle hit feedback (popup + VFX)")]
    [Tooltip("Spawn Crash-style popup text at the hit (same asset as car crashes).")]
    [SerializeField] private bool racingObstacleHitShowCrashPopup = true;
    [Tooltip("World-space height above the contact point for the popup (matches other world popups).")]
    [SerializeField, Min(0f)] private float racingObstacleHitPopupHeight = 1.15f;
    [Tooltip("Optional one-shot VFX at the impact point.")]
    [SerializeField] private GameObject racingObstacleHitVfxPrefab;
    [Tooltip("Seconds before the instantiated VFX root is destroyed. 0 = never auto-destroy.")]
    [SerializeField, Min(0f)] private float racingObstacleHitVfxLifetime = 4f;
    [Tooltip("Added to the contact point for VFX spawn position.")]
    [SerializeField] private Vector3 racingObstacleHitVfxOffset = new Vector3(0f, 0.2f, 0f);

    private Rigidbody _rb;
    private Transform _player;

    private List<Vector3> _path = new();
    private float[] _cumLengths;
    private float _totalLength;

    private float _s;
    private float _signedSpeed;
    private float _lateral;
    /// <summary>Lane position as a fraction of clamped half road width (-1 = inner left, +1 = inner right). Preserved through turns.</summary>
    private float _lateralFraction;
    private float _rollAngleDeg;
    private float _pivotToBottom;
    private Quaternion _prefabRootRotation = Quaternion.identity;
    private Vector3 _lastScriptedPos;
    private Vector3 _lastActualPos;
    private float _stuckTimer;
    private float _vehicleBlockTimer;

    private bool _ready;
    private bool _freedToPhysics;
    private bool _softCrashConsumed;
    private readonly HashSet<int> _flungObstacleIds = new();

    public bool SoftCrashConsumed => _softCrashConsumed;
    private Vector3 _cachedWorldVel;
    private Collider _ramProbeCollider;
    private readonly Dictionary<int, float> _overlapRamUntilByRootId = new();
    private readonly Dictionary<int, float> _overlapNpcHitUntilByRootId = new();
    private static readonly Dictionary<long, float> s_logPairReleaseUntil = new();
    private const float LogPairReleaseTtlSeconds = 2.5f;
    private ProceduralTrackGenerator _subscribedTrackGenerator;

    public bool IsScriptedAlongPath => _ready && !_freedToPhysics;
    public float CurrentScriptedSpeed => Mathf.Abs(_signedSpeed);
    public float RigidbodyMass => _rb != null ? _rb.mass : 1f;

    public Vector3 GetWorldVelocity()
    {
        if (_freedToPhysics && _rb != null && !_rb.isKinematic)
            return _rb.velocity;
        return _cachedWorldVel;
    }

    /// <summary>
    /// Planar push unit and impulse strengths for player/NPC vehicles. NPC applies Δv = impulse / mass in <see cref="NPCTrafficCar"/> to match <see cref="Rigidbody.AddForce"/> Impulse.
    /// </summary>
    /// <param name="collision">Optional; unused except for API symmetry with <see cref="OnCollisionEnter"/>. May be null for overlap-driven hits.</param>
    public bool TryGetVehicleRamImpulse(Collision collision, out Vector3 planarUnit, out float horizontalImpulse, out float upImpulse)
    {
        planarUnit = Vector3.forward;
        horizontalImpulse = 0f;
        upImpulse = 0f;
        if (!isActiveAndEnabled || (!_ready && !_freedToPhysics))
            return false;

        Vector3 planar;
        if (_freedToPhysics && _rb != null && !_rb.isKinematic)
        {
            planar = _rb.velocity;
            planar.y = 0f;
            if (planar.sqrMagnitude < 1e-4f)
                planar = transform.forward;
        }
        else
        {
            planar = _cachedWorldVel;
            planar.y = 0f;
            if (planar.sqrMagnitude < 1e-4f)
                planar = transform.forward * Mathf.Sign(_signedSpeed);
        }
        planar.Normalize();
        planarUnit = planar;

        _ = collision;
        horizontalImpulse = ramHorizontalImpulse * vehicleRamHorizontalMultiplier;
        upImpulse = ramUpImpulse * vehicleRamUpMultiplier;
        return true;
    }

    public void BeginRoll(
        Transform player,
        float startDistanceAlongTrack,
        float signedSpeedAlongTrack,
        float lateralOffsetWorldRoad)
    {
        _player = player;
        _signedSpeed = signedSpeedAlongTrack;
        _rollAngleDeg = Random.Range(0f, 360f);
        _prefabRootRotation = transform.localRotation;
        _freedToPhysics = false;

        if (!trackGenerator)
            trackGenerator = FindObjectOfType<ProceduralTrackGenerator>();

        SubscribeTrackRegenerated();

        _rb = GetComponent<Rigidbody>();
        _rb.isKinematic = true;
        _rb.useGravity = false;
        _rb.collisionDetectionMode = scriptedCollisionDetection;
        _rb.interpolation = scriptedInterpolation;
        _rb.constraints = RigidbodyConstraints.None;

        ApplyColliderContactOffsets();
        ResolveRamProbeCollider();

        RebuildPath();
        if (_path.Count < 2 || _totalLength <= 0.01f)
        {
            Destroy(gameObject);
            return;
        }

        // The spawner already picked this arclength. Closest-point projection snaps a log
        // 60m+ ahead onto an older bend that is nearer in a straight line, then the void wall deletes it.
        _s = Mathf.Clamp(startDistanceAlongTrack, 0f, _totalLength);
        _lateral = lateralOffsetWorldRoad;
        ApplyLateralClampFromRoadWidth();
        CacheLateralFraction();
        EstimatePivotToBottom();
        SnapToPath();
        _cachedWorldVel = ComputeScriptedWorldVelocity();
        _lastScriptedPos = _rb.position;
        _lastActualPos = _rb.position;
        _stuckTimer = 0f;
        _vehicleBlockTimer = 0f;
        _ready = true;
    }

    /// <summary>
    /// Beast creature hit the log (trigger path) — log leaves the spline and flies away.
    /// </summary>
    public void ApplyBeastStrike(Vector3 beastPosition, float strikeSpeed)
    {
        if (_freedToPhysics || !_ready) return;

        Vector3 away = _rb.position - beastPosition;
        away.y = 0f;
        if (away.sqrMagnitude < 1e-4f) away = -transform.forward;
        away.Normalize();

        float rel = Mathf.Max(strikeSpeed, 4f);
        ReleaseToPhysics(null, away, rel, beastKnockHorizontal, beastKnockUp + rel * 0.35f);
    }

    /// <summary>
    /// Forcefield interception: detach this log from scripted pathing and launch into physics.
    /// </summary>
    public void ApplyForcefieldLaunch(Vector3 forcefieldPosition, float relativeSpeed, float horizontalImpulse, float upImpulse)
    {
        if (_freedToPhysics || !_ready) return;

        Vector3 away = _rb.position - forcefieldPosition;
        away.y = 0f;
        if (away.sqrMagnitude < 1e-4f) away = transform.forward;
        away.Normalize();

        float rel = Mathf.Max(relativeSpeed, CurrentScriptedSpeed, 3f);
        ReleaseToPhysics(null, away, rel, Mathf.Max(0f, horizontalImpulse), Mathf.Max(0f, upImpulse));
    }

    /// <summary>
    /// Player hit while the fuel-focus soft crash is on. The car stays upright and sheds speed.
    /// This log leaves the spline and tumbles away instead of flipping the car.
    /// </summary>
    public void HitPlayerSoftCrash(CarController car, Vector3 contact, float impactSpeed)
    {
        if (car == null || _softCrashConsumed || !car.FuelFocusSoftCrash)
            return;

        _softCrashConsumed = true;

        float speed = Mathf.Max(impactSpeed, CurrentScriptedSpeed, 8f);
        if (_freedToPhysics && _rb != null && !_rb.isKinematic)
            speed = Mathf.Max(speed, _rb.velocity.magnitude);

        car.ApplyFuelFocusSoftCrash(contact, speed, questCrashSource: this);
        LaunchAwayFromCar(car.GetSoftCrashLaunchDirection(transform.position), car);
    }

    private void LaunchAwayFromCar(Vector3 planarDir, CarController car)
    {
        Vector3 dir = planarDir;
        dir.y = 0f;
        if (dir.sqrMagnitude < 1e-4f)
            dir = GetWorldVelocity();
        dir.y = 0f;
        if (dir.sqrMagnitude < 1e-4f)
            dir = transform.forward;
        dir.Normalize();

        float carry = CurrentScriptedSpeed;
        if (_freedToPhysics && _rb != null && !_rb.isKinematic)
        {
            Vector3 planarVel = _rb.velocity;
            planarVel.y = 0f;
            carry = Mathf.Max(carry, planarVel.magnitude);
        }

        if (!_freedToPhysics)
            ReleaseToPhysics(null, dir, carry, 0f, 0f);

        if (_rb == null)
            return;

        _rb.useGravity = true;
        _rb.constraints = RigidbodyConstraints.None;
        _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        _rb.interpolation = RigidbodyInterpolation.Interpolate;
        _rb.WakeUp();

        float horiz = Mathf.Max(carry, 14f);
        _rb.velocity = dir * horiz + Vector3.up * 8.5f;

        Vector3 axis = Vector3.Cross(Vector3.up, dir);
        if (axis.sqrMagnitude < 1e-4f)
            axis = Vector3.right;
        _rb.angularVelocity = axis.normalized * 9f;
        _rb.position += dir * 0.7f + Vector3.up * 0.45f;

        IgnorePlayerCollisions(car);
    }

    private void IgnorePlayerCollisions(CarController car)
    {
        if (car == null && GameManager_Racing.Instance != null)
            car = GameManager_Racing.Instance.ActiveCar;
        if (car == null)
            return;

        Collider[] mine = GetComponentsInChildren<Collider>(true);
        Collider[] theirs = car.GetComponentsInChildren<Collider>(true);
        IgnoreColliderPairs(mine, theirs);
    }

    private void IgnoreAgainst(Transform otherRoot)
    {
        if (otherRoot == null)
            return;
        Collider[] mine = GetComponentsInChildren<Collider>(true);
        Collider[] theirs = otherRoot.GetComponentsInChildren<Collider>(true);
        IgnoreColliderPairs(mine, theirs);
    }

    private static void IgnoreColliderPairs(Collider[] mine, Collider[] theirs)
    {
        if (mine == null || theirs == null)
            return;
        for (int i = 0; i < mine.Length; i++)
        {
            Collider a = mine[i];
            if (a == null)
                continue;
            for (int j = 0; j < theirs.Length; j++)
            {
                Collider b = theirs[j];
                if (b == null || b == a)
                    continue;
                Physics.IgnoreCollision(a, b, true);
            }
        }
    }

    private void ApplyColliderContactOffsets()
    {
        if (maxColliderContactOffset <= 0f) return;
        var cols = GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < cols.Length; i++)
        {
            Collider c = cols[i];
            if (c == null || c.isTrigger) continue;
            c.contactOffset = Mathf.Min(c.contactOffset, maxColliderContactOffset);
        }
    }

    private void OnDisable()
    {
        _ready = false;
        _overlapRamUntilByRootId.Clear();
        _overlapNpcHitUntilByRootId.Clear();
        _flungObstacleIds.Clear();
        UnsubscribeTrackRegenerated();
    }

    private void SubscribeTrackRegenerated()
    {
        UnsubscribeTrackRegenerated();
        if (trackGenerator == null) return;
        trackGenerator.OnTrackGeneratedSuccessfully += HandleTrackRegenerated;
        _subscribedTrackGenerator = trackGenerator;
    }

    private void UnsubscribeTrackRegenerated()
    {
        if (_subscribedTrackGenerator != null)
        {
            _subscribedTrackGenerator.OnTrackGeneratedSuccessfully -= HandleTrackRegenerated;
            _subscribedTrackGenerator = null;
        }
    }

    private void HandleTrackRegenerated(ProceduralTrackGenerator gen)
    {
        if (!_ready || _freedToPhysics || _rb == null) return;

        RebuildPath();
        if (_path.Count < 2 || _totalLength <= 0.01f)
            return;

        if (TryProjectNearCurrent(_rb.position, out float s))
            _s = Mathf.Clamp(s, 0f, _totalLength);

        ApplyLateralClampFromRoadWidth();
        SnapToPath();
        _cachedWorldVel = ComputeScriptedWorldVelocity();
        _lastScriptedPos = _rb.position;
        _lastActualPos = _rb.position;
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (!_ready || _freedToPhysics || collision == null || collision.collider == null)
            return;

        Collider o = collision.collider;
        if (o.transform == transform || o.transform.IsChildOf(transform))
            return;

        RamOtherObstacle(collision);

        var otherLog = o.GetComponentInParent<RollingLogAlongTrack>();
        if (otherLog != null && otherLog != this)
        {
            if (((1 << o.gameObject.layer) & detachIgnoreLayers.value) != 0)
                return;

            Vector3 contact = collision.contactCount > 0 ? collision.GetContact(0).point : o.bounds.center;
            float rel = Mathf.Max(collision.relativeVelocity.magnitude, CurrentScriptedSpeed, otherLog.CurrentScriptedSpeed, 3f);
            TryReleaseBothLogsFromContact(otherLog, contact, rel);
            return;
        }
    }

    private void OnTriggerEnter(Collider other)
    {
        if (!_ready || _freedToPhysics || other == null)
            return;
        if (other.transform == transform || other.transform.IsChildOf(transform))
            return;

        // Fallback for setups where obstacle colliders are triggers or filtered from collision events.
        // Still apply ram logic so bounce/cross/shuttle react correctly.
        Vector3 contact = other.ClosestPoint(transform.position);
        float relSpeed = Mathf.Max(CurrentScriptedSpeed, 3f);
        RamOtherObstacle(other, contact, relSpeed);
    }

    private void ResolveRamProbeCollider()
    {
        _ramProbeCollider = null;
        Collider[] cols = GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < cols.Length; i++)
        {
            Collider c = cols[i];
            if (c == null || c.isTrigger) continue;
            _ramProbeCollider = c;
            return;
        }
    }

    private void ProbePlayerSoftCrashOverlap()
    {
        if (_softCrashConsumed || !_ready || _freedToPhysics || _ramProbeCollider == null)
            return;

        Collider[] hits = OverlapColliderShape(_ramProbeCollider, ~0);
        if (hits == null)
            return;

        for (int i = 0; i < hits.Length; i++)
        {
            Collider hit = hits[i];
            if (hit == null || hit.isTrigger) continue;
            if (hit.transform == transform || hit.transform.IsChildOf(transform)) continue;

            CarController car = hit.GetComponentInParent<CarController>();
            if (car == null || !car.FuelFocusSoftCrash)
                continue;

            Vector3 contact = hit.ClosestPoint(_rb.position);
            HitPlayerSoftCrash(car, contact, Mathf.Max(CurrentScriptedSpeed, 8f));
            return;
        }
    }

    private static bool IsLogPriorityObstacle(Collider hit)
    {
        if (hit == null)
            return false;
        if (hit.GetComponentInParent<TrackObstacleBounceBack>() != null)
            return true;
        if (hit.GetComponentInParent<CrossTrackObstacle>() != null)
            return true;
        if (hit.GetComponentInParent<ShuttleTrackObstacle>() != null)
            return true;
        if (hit.GetComponentInParent<TrackSideShooterObstacle>() != null)
            return true;
        if (hit.GetComponentInParent<ThrownObstacle>() != null)
            return true;
        if (hit.GetComponentInParent<GorillaThrownProp>() != null)
            return true;
        if (hit.GetComponentInParent<RacingObstacle>() != null)
            return true;
        return false;
    }

    private static int LogPriorityObstacleId(Collider hit)
    {
        var bounce = hit.GetComponentInParent<TrackObstacleBounceBack>();
        if (bounce != null) return bounce.GetInstanceID();
        var cross = hit.GetComponentInParent<CrossTrackObstacle>();
        if (cross != null) return cross.GetInstanceID();
        var shuttle = hit.GetComponentInParent<ShuttleTrackObstacle>();
        if (shuttle != null) return shuttle.GetInstanceID();
        var shooter = hit.GetComponentInParent<TrackSideShooterObstacle>();
        if (shooter != null) return shooter.GetInstanceID();
        var thrown = hit.GetComponentInParent<ThrownObstacle>();
        if (thrown != null) return thrown.GetInstanceID();
        var gorilla = hit.GetComponentInParent<GorillaThrownProp>();
        if (gorilla != null) return gorilla.GetInstanceID();
        var racing = hit.GetComponentInParent<RacingObstacle>();
        if (racing != null) return racing.GetInstanceID();
        return hit.GetInstanceID();
    }

    private void ProbeScriptedOverlapRams()
    {
        if (!enableScriptedOverlapRamFallback || !_ready || _freedToPhysics) return;
        if (_ramProbeCollider == null) return;

        float now = Time.time;
        Collider[] hits = OverlapColliderShape(_ramProbeCollider, ~0);
        if (hits == null || hits.Length == 0) return;

        for (int i = 0; i < hits.Length; i++)
        {
            Collider hit = hits[i];
            if (hit == null || hit.isTrigger) continue;
            if (hit.transform == transform || hit.transform.IsChildOf(transform)) continue;

            if (!IsLogPriorityObstacle(hit)) continue;

            int id = LogPriorityObstacleId(hit);
            if (_overlapRamUntilByRootId.TryGetValue(id, out float until) && now < until)
                continue;

            Vector3 contact = hit.ClosestPoint(_rb.position);
            float relSpeed = Mathf.Max(CurrentScriptedSpeed, 3f);
            RamOtherObstacle(hit, contact, relSpeed);
            _overlapRamUntilByRootId[id] = now + 4f;
        }
    }

    private void ProbeScriptedLogOverlapReleases()
    {
        if (!enableScriptedLogOverlapRelease || !_ready || _freedToPhysics) return;
        if (_ramProbeCollider == null) return;

        float now = Time.time;
        Collider[] hits = OverlapColliderShape(_ramProbeCollider, ~0);
        if (hits == null || hits.Length == 0) return;

        for (int i = 0; i < hits.Length; i++)
        {
            Collider hit = hits[i];
            if (hit == null) continue;
            if (hit.transform == transform || hit.transform.IsChildOf(transform)) continue;

            var otherLog = hit.GetComponentInParent<RollingLogAlongTrack>();
            if (otherLog == null || otherLog == this || !otherLog.IsScriptedAlongPath) continue;

            Vector3 contact = hit.ClosestPoint(_rb.position);
            float relSpeed = Mathf.Max(CurrentScriptedSpeed, otherLog.CurrentScriptedSpeed, 3f);
            TryReleaseBothLogsFromContact(otherLog, contact, relSpeed);
        }
    }

    private static long LogPairKey(RollingLogAlongTrack a, RollingLogAlongTrack b)
    {
        int ia = a != null ? a.GetInstanceID() : 0;
        int ib = b != null ? b.GetInstanceID() : 0;
        if (ia > ib)
            (ia, ib) = (ib, ia);
        return ((long)ia << 32) | (uint)ib;
    }

    private static void PruneLogPairReleaseCooldowns(float now)
    {
        if (s_logPairReleaseUntil.Count <= 80) return;

        var toRemove = new List<long>(16);
        foreach (var kv in s_logPairReleaseUntil)
        {
            if (now - kv.Value > LogPairReleaseTtlSeconds)
                toRemove.Add(kv.Key);
        }

        for (int i = 0; i < toRemove.Count; i++)
            s_logPairReleaseUntil.Remove(toRemove[i]);
    }

    /// <summary>
    /// Detaches both scripted logs from track pathing when they meet (collision or overlap probe).
    /// </summary>
    private void TryReleaseBothLogsFromContact(RollingLogAlongTrack otherLog, Vector3 contact, float relSpeed)
    {
        if (otherLog == null || otherLog == this) return;
        if (!_ready || _freedToPhysics) return;
        if (!otherLog.IsScriptedAlongPath) return;

        // One initiator per pair avoids double-release in the same frame.
        if (GetInstanceID() > otherLog.GetInstanceID()) return;

        float now = Time.time;
        PruneLogPairReleaseCooldowns(now);
        long key = LogPairKey(this, otherLog);
        if (s_logPairReleaseUntil.TryGetValue(key, out float until) && now < until)
            return;

        s_logPairReleaseUntil[key] = now + overlapRamCooldown;

        ReleaseFromLogCollisionWith(otherLog, contact, relSpeed);
        otherLog.ReleaseFromLogCollisionWith(this, contact, relSpeed);
    }

    private void ReleaseFromLogCollisionWith(RollingLogAlongTrack otherLog, Vector3 contact, float relSpeed)
    {
        if (_freedToPhysics || !_ready) return;

        Vector3 away = _rb.position - (otherLog != null ? otherLog.transform.position : contact);
        away.y = 0f;
        if (away.sqrMagnitude < 1e-4f)
            away = transform.forward;
        away.Normalize();

        float rel = relSpeed;
        if (otherLog != null)
            rel = Mathf.Max(rel, CurrentScriptedSpeed, otherLog.CurrentScriptedSpeed, 3f);
        else
            rel = Mathf.Max(rel, CurrentScriptedSpeed, 3f);

        ReleaseToPhysics(null, away, rel, ramHorizontalImpulse * 0.25f, selfDetachExtraUp + ramUpImpulse * 0.35f);
    }

    private void ProbeScriptedNpcTrafficOverlapHits()
    {
        if (!enableScriptedNpcTrafficOverlapHit || !_ready || _freedToPhysics) return;
        if (_ramProbeCollider == null) return;

        float now = Time.time;
        Collider[] hits = OverlapColliderShape(_ramProbeCollider, ~0);
        if (hits == null || hits.Length == 0) return;

        Collider logSolid = _ramProbeCollider;
        for (int i = 0; i < hits.Length; i++)
        {
            Collider hit = hits[i];
            if (hit == null) continue;
            if (hit.transform == transform || hit.transform.IsChildOf(transform)) continue;

            var npc = hit.GetComponentInParent<NPCTrafficCar>();
            if (npc == null) continue;

            Transform root = npc.transform.root != null ? npc.transform.root : npc.transform;
            int id = root.GetInstanceID();
            if (_overlapNpcHitUntilByRootId.TryGetValue(id, out float until) && now < until)
                continue;

            Vector3 contact = hit.ClosestPoint(_rb.position);
            float relSpeed = Mathf.Max(CurrentScriptedSpeed, 3f);
            npc.ApplyScriptedRollingLogOverlapHit(this, logSolid, contact, relSpeed);
            _overlapNpcHitUntilByRootId[id] = now + overlapRamCooldown;
        }
    }

    private void ProbeScriptedVehicleSustainedPush()
    {
        if (!enableScriptedVehicleSustainedPush || !_ready || _freedToPhysics) return;
        if (_ramProbeCollider == null) return;

        Collider[] hits = OverlapColliderShape(_ramProbeCollider, ~0);
        if (hits == null || hits.Length == 0) return;

        for (int i = 0; i < hits.Length; i++)
        {
            Collider hit = hits[i];
            if (hit == null) continue;
            if (hit.transform == transform || hit.transform.IsChildOf(transform)) continue;

            CarController player = hit.GetComponentInParent<CarController>();
            if (player != null && player.FuelFocusSoftCrash)
                continue;
            if (player == null && hit.GetComponentInParent<NPCTrafficCar>() == null)
                continue;

            Rigidbody vehicleRb = hit.attachedRigidbody != null ? hit.attachedRigidbody : hit.GetComponentInParent<Rigidbody>();
            if (vehicleRb == null || vehicleRb == _rb || vehicleRb.isKinematic)
                continue;

            ApplySustainedVehiclePush(vehicleRb, hit);
        }
    }

    private void ApplySustainedVehiclePush(Rigidbody vehicleRb, Collider vehicleCol)
    {
        Vector3 planar = _cachedWorldVel;
        planar.y = 0f;
        if (planar.sqrMagnitude < 1e-4f)
            planar = transform.forward * Mathf.Sign(_signedSpeed);
        planar.Normalize();

        Vector3 contact = vehicleCol.ClosestPoint(_rb.position);
        float speed = CurrentScriptedSpeed;
        float speedT = Mathf.Clamp01(speed / 14f);
        float push = ramHorizontalImpulse * vehicleRamHorizontalMultiplier * Mathf.Lerp(5f, 11f, speedT);
        float up = ramUpImpulse * vehicleRamUpMultiplier * 0.14f;
        vehicleRb.AddForceAtPosition(planar * push + Vector3.up * up, contact, ForceMode.Force);
    }

    private bool TryGetOverlappingVehicle(out Collider vehicleCol, out Vector3 awayPlanar)
    {
        vehicleCol = null;
        awayPlanar = transform.forward;

        if (_ramProbeCollider == null) return false;

        Collider[] hits = OverlapColliderShape(_ramProbeCollider, ~0);
        if (hits == null || hits.Length == 0) return false;

        for (int i = 0; i < hits.Length; i++)
        {
            Collider hit = hits[i];
            if (hit == null) continue;
            if (hit.transform == transform || hit.transform.IsChildOf(transform)) continue;

            CarController player = hit.GetComponentInParent<CarController>();
            if (player != null && player.FuelFocusSoftCrash)
                continue;
            if (player == null && hit.GetComponentInParent<NPCTrafficCar>() == null)
                continue;

            Rigidbody vehicleRb = hit.attachedRigidbody != null ? hit.attachedRigidbody : hit.GetComponentInParent<Rigidbody>();
            if (vehicleRb == null || vehicleRb == _rb || vehicleRb.isKinematic)
                continue;

            vehicleCol = hit;
            awayPlanar = _rb.position - vehicleRb.position;
            awayPlanar.y = 0f;
            if (awayPlanar.sqrMagnitude < 1e-4f)
                awayPlanar = _cachedWorldVel.sqrMagnitude > 1e-4f ? _cachedWorldVel : transform.forward;
            awayPlanar.y = 0f;
            awayPlanar.Normalize();
            return true;
        }

        return false;
    }

    private void TryReleaseIfBlockedByVehicle(float expectedMove, float actualMove, float dt)
    {
        if (!enableVehicleBlockRelease || !_ready || _freedToPhysics) return;
        if (expectedMove <= stuckMoveEpsilonPerStep) return;

        float moveRatio = actualMove / expectedMove;
        if (moveRatio >= vehicleBlockMoveFraction || !TryGetOverlappingVehicle(out _, out Vector3 awayPlanar))
        {
            _vehicleBlockTimer = 0f;
            return;
        }

        _vehicleBlockTimer += dt;
        if (_vehicleBlockTimer < vehicleBlockReleaseSeconds)
            return;

        _vehicleBlockTimer = 0f;
        float rel = Mathf.Max(CurrentScriptedSpeed, 3f);
        ReleaseToPhysics(
            null,
            awayPlanar,
            rel,
            ramHorizontalImpulse * vehicleRamHorizontalMultiplier,
            ramUpImpulse * vehicleRamUpMultiplier * 0.45f);
    }

    private static Collider[] OverlapColliderShape(Collider col, LayerMask layerMask)
    {
        if (col == null) return null;

        Transform t = col.transform;
        Vector3 scale = t.lossyScale;

        if (col is BoxCollider box)
        {
            Vector3 center = t.TransformPoint(box.center);
            Vector3 halfExtents = Vector3.Scale(box.size * 0.5f, scale);
            return Physics.OverlapBox(center, halfExtents, t.rotation, layerMask, QueryTriggerInteraction.Collide);
        }

        if (col is SphereCollider sphere)
        {
            Vector3 center = t.TransformPoint(sphere.center);
            float radius = Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z)) * sphere.radius;
            return Physics.OverlapSphere(center, radius, layerMask, QueryTriggerInteraction.Collide);
        }

        if (col is CapsuleCollider cap)
        {
            float height = cap.height;
            float radius = cap.radius;
            int axis = cap.direction; // 0=X, 1=Y, 2=Z
            Vector3 axisDir = axis == 0 ? Vector3.right : (axis == 1 ? Vector3.up : Vector3.forward);
            float halfHeight = Mathf.Max(0f, height * 0.5f - radius);
            Vector3 p1 = t.TransformPoint(cap.center + axisDir * halfHeight);
            Vector3 p2 = t.TransformPoint(cap.center - axisDir * halfHeight);
            float r = Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z)) * radius;
            return Physics.OverlapCapsule(p1, p2, r, layerMask, QueryTriggerInteraction.Collide);
        }

        Bounds b = col.bounds;
        return Physics.OverlapBox(b.center, b.extents, t.rotation, layerMask, QueryTriggerInteraction.Collide);
    }

    private void RamOtherObstacle(Collision collision)
    {
        Collider o = collision.collider;
        ContactPoint cp = collision.contactCount > 0 ? collision.GetContact(0) : default;
        Vector3 contact = collision.contactCount > 0 ? cp.point : o.bounds.center;

        Vector3 planar = _cachedWorldVel;
        planar.y = 0f;
        if (planar.sqrMagnitude < 1e-4f)
            planar = transform.forward * Mathf.Sign(_signedSpeed);
        planar.Normalize();

        float relSpeed = Mathf.Max(collision.relativeVelocity.magnitude, CurrentScriptedSpeed, 3f);
        RamOtherObstacle(o, contact, relSpeed);
    }

    private void RamOtherObstacle(Collider o, Vector3 contact, float relSpeed)
    {
        if (o == null)
            return;

        Vector3 planar = _cachedWorldVel;
        planar.y = 0f;
        if (planar.sqrMagnitude < 1e-4f)
            planar = transform.forward * Mathf.Sign(_signedSpeed);
        planar.Normalize();

        // The car soft-crashes and this log tumbles away. Never shove the car into a flip.
        var car = o.GetComponentInParent<CarController>();
        if (car != null)
        {
            if (car.FuelFocusSoftCrash)
                HitPlayerSoftCrash(car, contact, relSpeed);
            else
            {
                Rigidbody carRb = o.attachedRigidbody != null ? o.attachedRigidbody : o.GetComponentInParent<Rigidbody>();
                if (carRb != null && carRb != _rb && !carRb.isKinematic)
                {
                    float h = ramHorizontalImpulse * vehicleRamHorizontalMultiplier;
                    float u = ramUpImpulse * vehicleRamUpMultiplier;
                    carRb.AddForceAtPosition(planar * h + Vector3.up * u, contact, ForceMode.Impulse);
                }
            }
            return;
        }

        if (o.GetComponentInParent<RollingLogAlongTrack>() != null)
            return;
        if (o.GetComponentInParent<NPCTrafficCar>() != null)
            return;
        if (o.GetComponentInParent<CoinPickup>() != null)
            return;
        if (o.GetComponentInParent<FuelPickup>() != null)
            return;
        if (o.GetComponentInParent<HPPickup>() != null)
            return;

        float flyHoriz = Mathf.Max(relSpeed, Mathf.Max(16f, ramHorizontalImpulse));
        float flyUp = Mathf.Max(7.5f, ramUpImpulse * 2.5f);

        var bounce = o.GetComponentInParent<TrackObstacleBounceBack>();
        if (bounce != null)
        {
            if (!ClaimFling(bounce))
                return;
            bounce.ApplyRollingLogRam(planar, flyHoriz, flyUp, contact);
            IgnoreAgainst(bounce.transform);
            return;
        }

        var cross = o.GetComponentInParent<CrossTrackObstacle>();
        if (cross != null)
        {
            if (!ClaimFling(cross))
                return;
            cross.ApplyRollingLogRam(planar, Mathf.Max(relSpeed, 8f));
            IgnoreAgainst(cross.transform);
            return;
        }

        var shuttle = o.GetComponentInParent<ShuttleTrackObstacle>();
        if (shuttle != null)
        {
            if (!ClaimFling(shuttle))
                return;
            MakeMeshesConvex(shuttle.transform);
            shuttle.ConvertToPhysicsOnHit();
            FlingObstacleRoot(shuttle.transform, planar, flyHoriz, flyUp);
            return;
        }

        var shooter = o.GetComponentInParent<TrackSideShooterObstacle>();
        if (shooter != null)
        {
            if (!ClaimFling(shooter))
                return;
            MakeMeshesConvex(shooter.transform);
            shooter.ConvertToPhysicsOnHit(Vector3.zero);
            FlingObstacleRoot(shooter.transform, planar, flyHoriz, flyUp);
            return;
        }

        var thrown = o.GetComponentInParent<ThrownObstacle>();
        if (thrown != null)
        {
            if (!ClaimFling(thrown))
                return;
            thrown.enabled = false;
            FlingObstacleRoot(thrown.transform, planar, flyHoriz, flyUp);
            return;
        }

        var gorilla = o.GetComponentInParent<GorillaThrownProp>();
        if (gorilla != null)
        {
            if (!ClaimFling(gorilla))
                return;
            FlingObstacleRoot(gorilla.transform, planar, flyHoriz, flyUp);
            return;
        }

        var racing = o.GetComponentInParent<RacingObstacle>();
        if (racing != null)
        {
            if (!ClaimFling(racing))
                return;

            if (racing.Type == ObstacleTyping.Tree)
            {
                // The trunk plays its fall. This log has to leave the spline so it isn't driven through that animation.
                Vector3 fallDir = planar.sqrMagnitude > 1e-6f ? planar : transform.forward;
                float speed = Mathf.Max(relSpeed, CurrentScriptedSpeed, 4f);
                racing.TryBeginTreeFall(fallDir, speed, GetComponent<Collider>());
                PlayRacingObstacleHitFeedback(contact, planar, racing);

                Vector3 away = transform.position - racing.transform.position;
                away.y = 0f;
                if (away.sqrMagnitude < 1e-4f)
                    away = -fallDir;
                ApplyTreeHit(away, speed);
                return;
            }

            FlingObstacleRoot(racing.transform, planar, flyHoriz, flyUp);
            PlayRacingObstacleHitFeedback(contact, planar, racing);
            return;
        }

        if (o is TerrainCollider)
            return;
        if (o.bounds.size.sqrMagnitude > 2500f)
            return;

        Rigidbody otherRb = o.attachedRigidbody != null ? o.attachedRigidbody : o.GetComponentInParent<Rigidbody>();
        if (otherRb == null || otherRb == _rb)
            return;
        if (otherRb.GetComponentInParent<CarController>() != null)
            return;
        Collider bodyCol = otherRb.GetComponent<Collider>();
        if (bodyCol != null && bodyCol.bounds.size.sqrMagnitude > 2500f)
            return;
        if (!ClaimFling(otherRb))
            return;

        FlingObstacleRoot(otherRb.transform, planar, flyHoriz, flyUp);
    }

    private bool ClaimFling(Component key)
    {
        if (key == null)
            return false;
        return _flungObstacleIds.Add(key.GetInstanceID());
    }

    /// <summary>
    /// The log keeps its path. The obstacle leaves as a rigidbody hop with spin.
    /// </summary>
    private void FlingObstacleRoot(Transform root, Vector3 planar, float horiz, float up)
    {
        if (root == null)
            return;

        ReleaseEmbeddedNow(root);
        if (root.parent != null)
            root.SetParent(null, true);

        MakeMeshesConvex(root);

        Rigidbody body = root.GetComponent<Rigidbody>();
        if (body == null)
        {
            Rigidbody[] children = root.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < children.Length; i++)
            {
                Rigidbody child = children[i];
                if (child != null && child.transform != root && child.transform.IsChildOf(root))
                {
                    body = child;
                    break;
                }
            }
        }
        if (body == null)
            body = root.gameObject.AddComponent<Rigidbody>();

        body.constraints = RigidbodyConstraints.None;
        try
        {
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        }
        catch (System.Exception)
        {
            // Mode change can fail until the body is dynamic.
        }

        SoftCrashGround.LiftClear(root);
        body.position = body.transform.position;
        body.rotation = body.transform.rotation;

        bool dynamic = false;
        try
        {
            body.isKinematic = false;
            dynamic = !body.isKinematic;
        }
        catch (System.Exception)
        {
            dynamic = false;
        }

        Vector3 dir = planar;
        dir.y = 0f;
        if (dir.sqrMagnitude < 1e-6f)
            dir = root.forward;
        dir.y = 0f;
        if (dir.sqrMagnitude < 1e-6f)
            dir = Vector3.forward;
        dir.Normalize();

        if (!dynamic)
        {
            SoftCrashShove shove = root.GetComponent<SoftCrashShove>();
            if (shove == null)
                shove = root.gameObject.AddComponent<SoftCrashShove>();
            shove.Play(body, dir, Mathf.Max(4f, horiz * 0.4f), Mathf.Max(1.4f, up * 0.4f), 0.48f, 170f);
            IgnoreAgainst(root);
            return;
        }

        body.useGravity = true;
        body.maxDepenetrationVelocity = 3.5f;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.WakeUp();
        body.velocity = dir * horiz + Vector3.up * up;

        Vector3 axis = Vector3.Cross(Vector3.up, dir);
        if (axis.sqrMagnitude > 1e-4f)
            body.angularVelocity = axis.normalized * 8f;

        body.position += dir * 0.35f + Vector3.up * 0.3f;

        SoftCrashLaunchClamp clamp = root.GetComponent<SoftCrashLaunchClamp>();
        if (clamp == null)
            clamp = root.gameObject.AddComponent<SoftCrashLaunchClamp>();
        clamp.Arm(body);
        IgnoreAgainst(root);
    }

    private static void ReleaseEmbeddedNow(Transform root)
    {
        if (root == null)
            return;

        TerrainEmbeddedAnchor[] anchors = root.GetComponentsInParent<TerrainEmbeddedAnchor>(true);
        for (int i = 0; i < anchors.Length; i++)
        {
            if (anchors[i] != null)
                anchors[i].enabled = false;
        }

        TerrainEmbeddedAnchor[] children = root.GetComponentsInChildren<TerrainEmbeddedAnchor>(true);
        for (int i = 0; i < children.Length; i++)
        {
            if (children[i] != null)
                children[i].enabled = false;
        }

        TerrainEmbeddedAnchor.Release(root);
    }

    private static void MakeMeshesConvex(Transform root)
    {
        if (root == null)
            return;

        MeshCollider[] meshes = root.GetComponentsInChildren<MeshCollider>(true);
        for (int i = 0; i < meshes.Length; i++)
        {
            MeshCollider mesh = meshes[i];
            if (mesh == null || mesh.convex || mesh.sharedMesh == null)
                continue;
            try
            {
                mesh.convex = true;
            }
            catch (System.Exception)
            {
                // Unreadable meshes stay non-convex and get a scripted shove instead.
            }
        }
    }

    private void PlayRacingObstacleHitFeedback(Vector3 contactWorld, Vector3 planarPushDir, RacingObstacle racing)
    {
        if (!racingObstacleHitShowCrashPopup && racingObstacleHitVfxPrefab == null)
            return;

        // Non-tree RacingObstacle: obstacle side spawns CrashWorld with per-pair cooldown (covers duplicate physics contacts).
        bool crashFromObstacleSide = racing != null && racing.Type != ObstacleTyping.Tree;

        if (racingObstacleHitShowCrashPopup && RacingPopups.IsReady && !crashFromObstacleSide)
        {
            Vector3 popupPos = contactWorld + Vector3.up * racingObstacleHitPopupHeight;
            RacingPopups.CrashWorld(popupPos);
        }

        if (racingObstacleHitVfxPrefab == null) return;

        Vector3 spawnPos = contactWorld + racingObstacleHitVfxOffset;
        Vector3 fwd = planarPushDir.sqrMagnitude > 1e-6f ? planarPushDir.normalized : transform.forward;
        Quaternion rot = Quaternion.LookRotation(fwd, Vector3.up);
        GameObject vfx = Instantiate(racingObstacleHitVfxPrefab, spawnPos, rot);
        if (racingObstacleHitVfxLifetime > 0f)
            Destroy(vfx, racingObstacleHitVfxLifetime);
    }

    /// <summary>
    /// Tree hit — leave the scripted roll and get a light knock-away.
    /// </summary>
    public void ApplyTreeHit(Vector3 awayFromTree, float relativeSpeed)
    {
        if (_freedToPhysics) return;
        Vector3 dir = awayFromTree;
        dir.y = 0f;
        if (dir.sqrMagnitude < 1e-4f)
            dir = transform.forward * Mathf.Sign(_signedSpeed);
        dir.Normalize();
        ReleaseToPhysics(null, dir, Mathf.Max(relativeSpeed, 3f), ramHorizontalImpulse * 0.42f, ramUpImpulse * 0.4f);
    }

    private void ReleaseToPhysics(Collision collision, Vector3 planarOutDir, float relativeSpeed, float selfHorizImpulse, float selfUpImpulse)
    {
        if (_freedToPhysics) return;
        _freedToPhysics = true;
        _ready = false;

        _rb.isKinematic = false;
        _rb.useGravity = true;
        _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        _rb.interpolation = RigidbodyInterpolation.Interpolate;
        _rb.constraints = RigidbodyConstraints.None;

        Vector3 v = _cachedWorldVel;
        if (collision != null && collision.relativeVelocity.sqrMagnitude > 1f)
            v += collision.relativeVelocity * 0.35f;
        _rb.velocity = v;

        Vector3 impulseDir = planarOutDir.sqrMagnitude > 1e-4f ? planarOutDir.normalized : transform.forward;
        _rb.AddForce(impulseDir * selfHorizImpulse + Vector3.up * selfUpImpulse, ForceMode.Impulse);

        Vector3 torqueAxis = Vector3.Cross(Vector3.up, impulseDir);
        if (torqueAxis.sqrMagnitude > 1e-4f)
            _rb.AddTorque(torqueAxis.normalized * (relativeSpeed * 0.15f), ForceMode.Impulse);
    }

    /// <summary>
    /// Detaches a forward-progressing log from scripted pathing at a ramp lip and hands it to physics, preserving
    /// its forward momentum and the vertical speed it built while climbing so it flies off the ramp naturally.
    /// </summary>
    private void LaunchOffRamp(Vector3 flatFwd, float verticalClimbSpeed)
    {
        if (_freedToPhysics) return;
        _freedToPhysics = true;
        _ready = false;

        _rb.isKinematic = false;
        _rb.useGravity = true;
        _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        _rb.interpolation = RigidbodyInterpolation.Interpolate;
        _rb.constraints = RigidbodyConstraints.None;

        Vector3 fwd = flatFwd.sqrMagnitude > 1e-6f ? flatFwd.normalized : transform.forward;
        Vector3 horizontal = fwd * _signedSpeed; // _signedSpeed > 0 here, so this points down-track (forward).
        float up = Mathf.Max(verticalClimbSpeed * rampLaunchUpMultiplier, rampLaunchMinUpSpeed);

        Vector3 launchVel = horizontal + Vector3.up * up;
        _rb.velocity = launchVel;
        _cachedWorldVel = launchVel;

        Vector3 spinAxis = Vector3.Cross(Vector3.up, fwd);
        if (spinAxis.sqrMagnitude > 1e-4f)
            _rb.AddTorque(spinAxis.normalized * (launchVel.magnitude * rampLaunchSpinFactor), ForceMode.Impulse);
    }

    private void FixedUpdate()
    {
        if (_freedToPhysics)
        {
            if (VoidWallWorldCull.HasWorldPassedDeathPoint(_rb.position) ||
                (_player != null &&
                (_rb.position - _player.position).sqrMagnitude > despawnDistanceFromPlayer * despawnDistanceFromPlayer))
                Destroy(gameObject);
            return;
        }

        if (!_ready || _player == null)
            return;

        // Trust the scripted arclength. A world-position snap can call a log ahead of the car
        // "behind the goo" when the road folds back on itself.
        if (VoidWallWorldCull.HasPassedDeathPoint(_s))
        {
            Destroy(gameObject);
            return;
        }

        if ((_rb.position - _player.position).sqrMagnitude > despawnDistanceFromPlayer * despawnDistanceFromPlayer)
        {
            Destroy(gameObject);
            return;
        }

        float dt = Time.fixedDeltaTime;
        float nextS = _s + _signedSpeed * dt;
        if (nextS < 0f || nextS > _totalLength)
        {
            Destroy(gameObject);
            return;
        }

        bool progressingForward = _signedSpeed > 0f;
        bool blockedByRamp = false;
        if (stopBeforeRamps && IsRampAtDistance(nextS))
        {
            // Regressing logs stop at the bottom cusp of the ramp. Forward-progressing logs are allowed to
            // climb onto the ramp so they can ride it and launch off the lip (handled after placement below).
            if (!(progressingForward && forwardLogsRideRamps))
            {
                nextS = _s;
                blockedByRamp = true;
            }
        }

        _s = nextS;
        TrackPathSampling.SampleAlongPath(_path, _cumLengths, _totalLength, _s, out Vector3 center, out Vector3 flatFwd);

        _cachedWorldVel = flatFwd * _signedSpeed;

        Vector3 right = Vector3.Cross(Vector3.up, flatFwd).normalized;
        float latUse = GetLateralMeters();

        Vector3 targetXZ = center + right * latUse;

        float y = _rb.position.y;
        Vector3 origin = targetXZ + Vector3.up * raycastStartHeight;
        if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, raycastStartHeight + raycastDownDistance, roadLayer, QueryTriggerInteraction.Ignore))
            y = hit.point.y + _pivotToBottom + heightOffset;

        Vector3 pos = new Vector3(targetXZ.x, y, targetXZ.z);
        float speedMag = Mathf.Abs(_signedSpeed);
        float rollRadPerSec = rollRadius > 1e-4f ? speedMag / rollRadius : 0f;
        float sign = Mathf.Sign(_signedSpeed);
        _rollAngleDeg += sign * rollRadPerSec * Mathf.Rad2Deg * dt;

        Quaternion align = Quaternion.LookRotation(flatFwd, Vector3.up);
        Quaternion rollSpin = Quaternion.AngleAxis(_rollAngleDeg, rollLocalAxis.normalized);
        Quaternion rot = align * _prefabRootRotation * rollSpin;

        // Forward-progressing logs that have ridden up a ramp launch off the lip: once we're on a ramp but the
        // surface a short distance ahead is no longer a ramp, detach to physics with the climb velocity so the log
        // flies off naturally, arcs, and lands under gravity instead of snapping back down to the road.
        if (progressingForward && forwardLogsRideRamps && !blockedByRamp &&
            IsRampAtDistance(_s) &&
            !IsRampAtDistance(Mathf.Min(_totalLength, _s + rampLaunchLookahead)))
        {
            float verticalClimbSpeed = dt > 1e-5f ? (pos.y - _lastScriptedPos.y) / dt : 0f;
            LaunchOffRamp(flatFwd, verticalClimbSpeed);
            return;
        }

        _rb.MovePosition(pos);
        _rb.MoveRotation(rot);

        float expectedMove = Vector3.Distance(pos, _lastScriptedPos);
        float actualMove = Vector3.Distance(_rb.position, _lastActualPos);
        if (actualMove <= stuckMoveEpsilonPerStep || blockedByRamp)
            _stuckTimer += dt;
        else
            _stuckTimer = 0f;
        _lastScriptedPos = pos;
        _lastActualPos = _rb.position;

        if (_stuckTimer >= stuckDespawnSeconds)
        {
            Destroy(gameObject);
            return;
        }

        ProbePlayerSoftCrashOverlap();
        if (_freedToPhysics)
            return;

        TryReleaseIfBlockedByVehicle(expectedMove, actualMove, dt);
        if (_freedToPhysics)
            return;

        ProbeScriptedOverlapRams();
        ProbeScriptedLogOverlapReleases();
        ProbeScriptedNpcTrafficOverlapHits();
        ProbeScriptedVehicleSustainedPush();
    }

    private bool IsRampAtDistance(float distAlongTrack)
    {
        if (_path.Count < 2 || _totalLength <= 0.01f)
            return false;

        TrackPathSampling.SampleAlongPath(_path, _cumLengths, _totalLength, distAlongTrack, out Vector3 center, out Vector3 flatFwd);

        Vector3 right = Vector3.Cross(Vector3.up, flatFwd).normalized;
        float latUse = GetLateralMeters();

        Vector3 targetXZ = center + right * latUse;
        Vector3 origin = targetXZ + Vector3.up * raycastStartHeight;
        if (!Physics.Raycast(origin, Vector3.down, out RaycastHit hit, raycastStartHeight + raycastDownDistance, roadLayer, QueryTriggerInteraction.Ignore))
            return false;

        GroundSurface surface = hit.collider != null ? hit.collider.GetComponentInParent<GroundSurface>() : null;
        return surface != null && surface.surfaceType == SurfaceType.Ramp;
    }

    private Vector3 ComputeScriptedWorldVelocity()
    {
        if (_path.Count < 2 || _totalLength <= 0.01f)
            return Vector3.zero;
        TrackPathSampling.SampleAlongPath(_path, _cumLengths, _totalLength, _s, out _, out Vector3 flatFwd);
        return flatFwd * _signedSpeed;
    }

    private float GetLateralMeters()
    {
        if (trackGenerator == null || lateralClampFraction <= 0f)
            return _lateral;

        float half = trackGenerator.RoadWidth * 0.5f * lateralClampFraction;
        return Mathf.Clamp(_lateralFraction, -1f, 1f) * half;
    }

    private void CacheLateralFraction()
    {
        if (trackGenerator == null || lateralClampFraction <= 0f)
        {
            _lateralFraction = 0f;
            return;
        }

        float half = trackGenerator.RoadWidth * 0.5f * lateralClampFraction;
        _lateralFraction = half > 1e-4f ? Mathf.Clamp(_lateral / half, -1f, 1f) : 0f;
    }

    private void ApplyLateralClampFromRoadWidth()
    {
        if (trackGenerator == null || lateralClampFraction <= 0f) return;
        float half = trackGenerator.RoadWidth * 0.5f * lateralClampFraction;
        _lateral = Mathf.Clamp(_lateral, -half, half);
        CacheLateralFraction();
    }

    private void EstimatePivotToBottom()
    {
        _pivotToBottom = 0.1f;
        var col = GetComponentInChildren<Collider>();
        if (col != null && !col.isTrigger)
        {
            Bounds b = col.bounds;
            _pivotToBottom = Mathf.Max(0.02f, (transform.position.y - b.center.y) + b.extents.y);
        }
        else
        {
            var rend = GetComponentInChildren<Renderer>();
            if (rend != null)
            {
                Bounds b = rend.bounds;
                _pivotToBottom = Mathf.Max(0.02f, (transform.position.y - b.center.y) + b.extents.y);
            }
        }
    }

    private void SnapToPath()
    {
        TrackPathSampling.SampleAlongPath(_path, _cumLengths, _totalLength, _s, out Vector3 center, out Vector3 flatFwd);

        Vector3 right = Vector3.Cross(Vector3.up, flatFwd).normalized;
        float latUse = GetLateralMeters();

        Vector3 targetXZ = center + right * latUse;

        float y = transform.position.y;
        Vector3 origin = targetXZ + Vector3.up * raycastStartHeight;
        if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, raycastStartHeight + raycastDownDistance, roadLayer, QueryTriggerInteraction.Ignore))
            y = hit.point.y + _pivotToBottom + heightOffset;

        Vector3 pos = new Vector3(targetXZ.x, y, targetXZ.z);
        Quaternion align = Quaternion.LookRotation(flatFwd, Vector3.up);
        Quaternion rollSpin = Quaternion.AngleAxis(_rollAngleDeg, rollLocalAxis.normalized);
        _rb.position = pos;
        _rb.rotation = align * _prefabRootRotation * rollSpin;
    }

    /// <summary>
    /// Re-bind after the road is rebuilt, but only along the stretch this log is already on.
    /// A full-path closest point jumps far-ahead logs onto an earlier loop.
    /// </summary>
    private bool TryProjectNearCurrent(Vector3 worldPos, out float along)
    {
        along = _s;
        if (_path.Count < 2 || _cumLengths == null)
            return false;

        const float window = 40f;
        float bestSq = float.MaxValue;
        int bestIdx = -1;
        float bestT = 0f;

        for (int i = 0; i < _path.Count - 1; i++)
        {
            float segStart = _cumLengths[i];
            float segEnd = _cumLengths[i + 1];
            if (segEnd < _s - window || segStart > _s + window)
                continue;

            Vector3 a = _path[i];
            Vector3 b = _path[i + 1];
            Vector3 ab = b - a;
            float abSqr = ab.sqrMagnitude;
            float t = abSqr > 1e-6f ? Mathf.Clamp01(Vector3.Dot(worldPos - a, ab) / abSqr) : 0f;
            Vector3 proj = Vector3.Lerp(a, b, t);
            float sq = (worldPos - proj).sqrMagnitude;
            if (sq < bestSq)
            {
                bestSq = sq;
                bestIdx = i;
                bestT = t;
            }
        }

        if (bestIdx < 0)
            return false;

        float segLen = _cumLengths[bestIdx + 1] - _cumLengths[bestIdx];
        along = _cumLengths[bestIdx] + bestT * segLen;
        return true;
    }

    private void RebuildPath()
    {
        _path.Clear();
        _cumLengths = null;
        _totalLength = 0f;

        if (trackGenerator == null) return;

        TrackPathSampling.BuildCenterlinePath(trackGenerator, _path);
        if (_path.Count < 2) return;

        int n = _path.Count;
        _cumLengths = new float[n];
        TrackPathSampling.BuildCumulativeLengths(_path, _cumLengths, out _totalLength);
    }
}
