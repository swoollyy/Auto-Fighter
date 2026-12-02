using UnityEngine;

/// <summary>
/// Mesh-only air attitude. Physics stays on the driving root (upright recovery, tricks, landing).
/// Leaving a ramp holds the nose-up angle the car had on the slope. Once the car is falling,
/// the nose eases downward. Tricks zero this pose; releasing them eases it back, including nose-down.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(50)]
public class CarAirborneVisualPitch : MonoBehaviour
{
    [Tooltip("Mesh to pitch. Leave empty to use Car Drift Hop's visual root, or a child named \"car\".")]
    [SerializeField] private Transform visualRoot;

    [Tooltip("How quickly the nose moves from the ramp angle into a downward pitch.")]
    [SerializeField, Min(0.02f)] private float noseFollowSeconds = 0.2f;

    [Tooltip("After tricks release and the spin bleeds off, how long the air pose eases back in.")]
    [SerializeField, Min(0.02f)] private float trickReleaseMellowSeconds = 1.14f;

    [Tooltip("How quickly the extra pitch clears when a trick starts, or when the wheels touch down.")]
    [SerializeField, Min(0.02f)] private float clearSeconds = 0.12f;

    [Tooltip("Downward speed (m/s) before the held ramp angle gives way to a nose-down pose.")]
    [SerializeField, Min(0.05f)] private float descendEnterSpeed = 0.75f;

    [SerializeField, Range(10f, 80f)] private float maxNoseUp = 32f;
    [SerializeField, Range(10f, 80f)] private float maxNoseDown = 18f;

    [Tooltip("Downward speed (m/s) that reaches a full nose-down pose, so fast shallow arcs still tip.")]
    [SerializeField, Min(1f)] private float readableDropAtVerticalSpeed = 18f;

    [Tooltip("While falling, the pose starts handing back to the body this far above the ground.")]
    [SerializeField, Min(0.2f)] private float nearGroundFullPose = 2.6f;

    [Tooltip("While falling, the extra pitch is gone once the ground is this close, so landing matches the slope.")]
    [SerializeField, Min(0.05f)] private float nearGroundClear = 0.65f;

    [Tooltip("Skip the pose while the body is rolled past this (wheels not roughly down), so it does not stack on a trick.")]
    [SerializeField, Range(0f, 0.6f)] private float minUpDot = 0.2f;

    private CarController _car;
    private Rigidbody _rb;
    private float _heldPitch;
    private float _visualPitch;
    private float _pitchVel;
    private float _influence;
    private float _influenceVel;
    private bool _wasAirborne;
    private bool _noseDown;
    private readonly RaycastHit[] _groundHits = new RaycastHit[12];

    private void Awake()
    {
        _car = GetComponent<CarController>();
        if (_car == null)
            _car = GetComponentInParent<CarController>();

        if (_car != null)
            _rb = _car.GetComponent<Rigidbody>();

        if (visualRoot == null)
        {
            CarDriftHop hop = GetComponent<CarDriftHop>();
            if (hop != null)
                visualRoot = hop.VisualRoot;
        }

        if (visualRoot == null)
            visualRoot = FindVisualRoot();

        if (_car == null || visualRoot == null)
            enabled = false;
    }

    private void LateUpdate()
    {
        if (_car == null || visualRoot == null)
            return;

        if (_car.IsInCrash || _car.IsReorienting)
        {
            _influence = 0f;
            _influenceVel = 0f;
            _wasAirborne = false;
            _noseDown = false;
            return;
        }

        float dt = Time.deltaTime;
        if (dt <= 0f)
            return;

        bool airborne = !_car.IsGrounded;
        float rootPitch = NosePitchDegrees(_car.transform.forward);

        if (!airborne)
        {
            _heldPitch = Mathf.Clamp(rootPitch, -maxNoseDown, maxNoseUp);
            _noseDown = false;
        }
        else if (!_wasAirborne)
        {
            _visualPitch = _heldPitch;
            _pitchVel = 0f;
            _noseDown = false;
        }

        // Keep the target attitude current during tricks so release eases into nose-down
        // when the car is already falling, instead of snapping from the old ramp angle.
        if (airborne && _rb != null)
            TickAirPitch(dt);

        float targetInfluence = 0f;
        if (airborne && !_car.IsAirTrickControllingRotation
            && Vector3.Dot(_car.transform.up, Vector3.up) >= minUpDot)
        {
            targetInfluence = 1f;
            if (_noseDown)
                targetInfluence *= FallingGroundFade();
        }

        // Takeoff already matches the ramp, so the pose is on immediately. Coming back from a
        // trick eases in. Touchdown and trick-start clear quickly.
        if (airborne && !_wasAirborne && !_car.IsAirTrickControllingRotation)
        {
            _influence = targetInfluence;
            _influenceVel = 0f;
        }
        else
        {
            float influenceTime = targetInfluence > _influence + 0.001f
                ? trickReleaseMellowSeconds
                : clearSeconds;
            _influence = Mathf.SmoothDamp(_influence, targetInfluence, ref _influenceVel, influenceTime, Mathf.Infinity, dt);
        }

        _wasAirborne = airborne;

        float offsetLimit = Mathf.Max(maxNoseUp, Mathf.Abs(_heldPitch));
        float offset = Mathf.Clamp(_visualPitch - rootPitch, -maxNoseDown, offsetLimit) * _influence;
        if (Mathf.Abs(offset) < 0.05f)
            return;

        // Negative pitch around the body's right axis is nose-up, matching the drift hop pose.
        visualRoot.localRotation = Quaternion.AngleAxis(-offset, Vector3.right) * visualRoot.localRotation;
    }

    private void TickAirPitch(float dt)
    {
        Vector3 velocity = _rb.velocity;
        if (_noseDown)
            _noseDown = velocity.y < 0.35f;
        else
            _noseDown = velocity.y < -descendEnterSpeed;

        float desired = _heldPitch;
        if (_noseDown)
        {
            float drop01 = Mathf.Clamp01((-velocity.y) / readableDropAtVerticalSpeed);
            float readable = -maxNoseDown * drop01;
            float alongArc = NosePitchDegrees(velocity);
            desired = Mathf.Max(-maxNoseDown, Mathf.Min(alongArc, readable));
        }

        _visualPitch = Mathf.SmoothDamp(_visualPitch, desired, ref _pitchVel, noseFollowSeconds, Mathf.Infinity, dt);
        _visualPitch = Mathf.Clamp(_visualPitch, -maxNoseDown, Mathf.Max(maxNoseUp, _heldPitch));
    }

    private float FallingGroundFade()
    {
        float dist = ProbeGroundDistance();
        if (float.IsPositiveInfinity(dist))
            return 1f;

        float full = Mathf.Max(nearGroundClear + 0.05f, nearGroundFullPose);
        return Mathf.Clamp01(Mathf.InverseLerp(nearGroundClear, full, dist));
    }

    private float ProbeGroundDistance()
    {
        Vector3 origin = _car.transform.position + Vector3.up * 0.35f;
        int count = Physics.RaycastNonAlloc(
            origin,
            Vector3.down,
            _groundHits,
            14f,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore);

        float best = float.PositiveInfinity;
        Transform root = _car.transform;
        for (int i = 0; i < count; i++)
        {
            Collider col = _groundHits[i].collider;
            if (col == null)
                continue;
            if (col.transform == root || col.transform.IsChildOf(root))
                continue;
            if (_groundHits[i].distance < best)
                best = _groundHits[i].distance;
        }

        return best;
    }

    private static float NosePitchDegrees(Vector3 forward)
    {
        float horiz = new Vector2(forward.x, forward.z).magnitude;
        return Mathf.Atan2(forward.y, Mathf.Max(horiz, 0.0001f)) * Mathf.Rad2Deg;
    }

    private Transform FindVisualRoot()
    {
        Transform root = _car != null ? _car.transform : transform;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            if (child != null && string.Equals(child.name, "car", System.StringComparison.OrdinalIgnoreCase))
                return child;
        }

        return null;
    }
}
