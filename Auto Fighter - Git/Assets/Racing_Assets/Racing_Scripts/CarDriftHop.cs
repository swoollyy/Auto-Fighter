using UnityEngine;

/// <summary>
/// Visual hop on every drift press, plus an extra sideways Tokyo-drift pose while drifting.
/// Mesh only — the rigidbody, collider, and tire contacts stay on the physics root.
/// </summary>
[DisallowMultipleComponent]
public class CarDriftHop : MonoBehaviour
{
    [Tooltip("Mesh to hop / yaw. Leave empty to use the child named \"car\".")]
    [SerializeField] private Transform visualRoot;

    [Tooltip("Peak hop height in the physics root's local space.")]
    [SerializeField] private float hopHeight = 0.28f;

    [SerializeField] private float hopDuration = 0.32f;

    [Tooltip("How much the mesh squashes on landing, as a fraction of its height.")]
    [SerializeField, Range(0f, 0.35f)] private float landSquash = 0.08f;

    [SerializeField] private float noseUpDegrees = 8f;
    [SerializeField] private float bankDegrees = 7f;

    [Header("Tokyo Drift Pose (visual only)")]
    [Tooltip("Extra body yaw at a full drift. Physics heading is unchanged.")]
    [SerializeField] private float extraYawDegrees = 48f;
    [Tooltip("Roll into the turn at a full drift.")]
    [SerializeField] private float extraLeanDegrees = 14f;
    [Tooltip("Slight nose plant while the body is sideways.")]
    [SerializeField] private float extraNoseDownDegrees = 5f;
    [Tooltip("Slide the mesh so the tail kicks out (meters at full yaw).")]
    [SerializeField] private float tailKickMeters = 0.18f;
    [SerializeField] private float poseInSeconds = 0.14f;
    [SerializeField] private float poseOutSeconds = 0.2f;

    private CarController _car;
    private Vector3 _basePos;
    private Quaternion _baseRot;
    private Vector3 _baseScale;
    private bool _wasDriftHeld;
    private bool _hopping;
    private bool _awaitingHopLanding;
    private float _hopTime;
    private int _bankSign;
    private int _poseSign;
    private float _yaw;
    private float _yawVel;
    private float _lean;
    private float _leanVel;
    private float _noseDown;
    private float _noseVel;

    private void Awake()
    {
        _car = GetComponent<CarController>();
        if (_car == null)
            _car = GetComponentInParent<CarController>();

        if (visualRoot == null)
            visualRoot = FindVisualRoot();

        if (visualRoot == null)
        {
            enabled = false;
            return;
        }

        CacheBasePose();

        if (GetComponent<CarAirborneVisualPitch>() == null)
            gameObject.AddComponent<CarAirborneVisualPitch>();
    }

    /// <summary>Mesh posed by this hop. Airborne visual pitch uses the same transform.</summary>
    public Transform VisualRoot => visualRoot;

    /// <summary>
    /// Tire smoke waits until the hop has come back down. True when no hop is in the air.
    /// </summary>
    public bool AllowsTireSmoke
    {
        get
        {
            if (_awaitingHopLanding)
                return false;
            if (!_hopping)
                return true;
            float duration = Mathf.Max(0.05f, hopDuration);
            return (_hopTime / duration) >= 0.76f;
        }
    }

    private void Update()
    {
        if (_car == null)
            return;

        // Update runs before any LateUpdate, so smoke cannot emit on the press frame
        // before the hop has started.
        bool held = _car.IsDriftButtonHeld && _car.IsDriftUnlocked;
        if (held && !_wasDriftHeld)
            _awaitingHopLanding = true;
    }

    private void OnDisable()
    {
        _hopping = false;
        _awaitingHopLanding = false;
        ResetPoseVelocities();
        RestoreBasePose();
    }

    private void LateUpdate()
    {
        if (_car == null || visualRoot == null)
        {
            _awaitingHopLanding = false;
            return;
        }

        if (_car.IsInCrash || _car.IsReorienting)
        {
            _hopping = false;
            _awaitingHopLanding = false;
            _yaw = 0f;
            _lean = 0f;
            _noseDown = 0f;
            ResetPoseVelocities();
            RestoreBasePose();
            return;
        }

        // Button can be held before the Drift skill exists; hop only when drift is actually available.
        bool held = _car.IsDriftButtonHeld && _car.IsDriftUnlocked;
        if (!held && _hopping && !_car.IsDriftUnlocked)
            _hopping = false;
        if (held && !_wasDriftHeld)
            BeginHop();
        _wasDriftHeld = held;

        TickHopTime();
        TickDriftPose();
        ApplyVisual();
    }

    private void BeginHop()
    {
        int sign = _car.DriftSteerDirectionSign;
        if (sign == 0)
            sign = _car.SteerDirectionSign;
        if (sign == 0)
            sign = _poseSign;

        _bankSign = sign;
        _hopTime = 0f;
        _hopping = true;
    }

    private void TickHopTime()
    {
        if (!_hopping)
            return;

        _hopTime += Time.deltaTime;
        float duration = Mathf.Max(0.05f, hopDuration);
        if (_hopTime / duration >= 0.76f)
            _awaitingHopLanding = false;
        if (_hopTime >= duration)
            _hopping = false;
    }

    private void TickDriftPose()
    {
        float dt = Time.deltaTime;
        if (dt <= 0f && Time.timeScale > 1e-4f)
            dt = Time.unscaledDeltaTime;

        float targetYaw = 0f;
        float targetLean = 0f;
        float targetNose = 0f;

        float signed = _car.DriftSignedTurn;

        if (_car.IsDrifting && Mathf.Abs(signed) > 0.02f)
        {
            _poseSign = signed > 0f ? 1 : -1;
            float charge = Mathf.Clamp01(_car.DriftCharge);
            float committed = Mathf.Clamp01(Mathf.Abs(signed));
            float intensity = committed * Mathf.Lerp(0.72f, 1f, Mathf.Max(committed, charge));
            targetYaw = extraYawDegrees * Mathf.Sign(signed) * intensity;
            targetLean = extraLeanDegrees * Mathf.Sign(signed) * intensity;
            targetNose = extraNoseDownDegrees * intensity;
        }

        float inTime = Mathf.Max(0.02f, poseInSeconds);
        float outTime = Mathf.Max(0.02f, poseOutSeconds);
        float yawTime = Mathf.Abs(targetYaw) > Mathf.Abs(_yaw) ? inTime : outTime;
        float leanTime = Mathf.Abs(targetLean) > Mathf.Abs(_lean) ? inTime : outTime;
        float noseTime = targetNose > _noseDown ? inTime : outTime;

        _yaw = Mathf.SmoothDamp(_yaw, targetYaw, ref _yawVel, yawTime, Mathf.Infinity, dt);
        _lean = Mathf.SmoothDamp(_lean, targetLean, ref _leanVel, leanTime, Mathf.Infinity, dt);
        _noseDown = Mathf.SmoothDamp(_noseDown, targetNose, ref _noseVel, noseTime, Mathf.Infinity, dt);
    }

    private void ApplyVisual()
    {
        float lift = 0f;
        float squash = 0f;
        float hopNose = 0f;
        float hopBank = 0f;
        if (_hopping)
        {
            float duration = Mathf.Max(0.05f, hopDuration);
            float t = Mathf.Clamp01(_hopTime / duration);
            lift = Lift01(t);
            squash = Squash01(t);
            hopNose = Nose01(t) * noseUpDegrees;
            hopBank = Bank01(t) * bankDegrees * _bankSign;
        }

        float yaw01 = extraYawDegrees > 0.01f
            ? Mathf.Clamp01(Mathf.Abs(_yaw) / extraYawDegrees)
            : 0f;
        int kickSign = _yaw > 0.01f ? 1 : _yaw < -0.01f ? -1 : _poseSign;
        Vector3 kick = Vector3.right * (-kickSign * tailKickMeters * yaw01)
                       + Vector3.forward * (-0.06f * yaw01);

        visualRoot.localPosition = _basePos + Vector3.up * (hopHeight * lift) + kick;

        // Hop + extra drift yaw/lean in the physics root's axes, then the authored mesh rotation.
        Quaternion poseRot =
            Quaternion.AngleAxis(_yaw, Vector3.up) *
            Quaternion.AngleAxis(-hopNose - _noseDown, Vector3.right) *
            Quaternion.AngleAxis(hopBank + _lean, Vector3.forward);
        visualRoot.localRotation = poseRot * _baseRot;

        float squashMul = 1f - landSquash * squash;
        float bulge = 1f + landSquash * squash * 0.35f;
        visualRoot.localScale = new Vector3(
            _baseScale.x * bulge,
            _baseScale.y * squashMul,
            _baseScale.z * bulge);
    }

    private void ResetPoseVelocities()
    {
        _yawVel = 0f;
        _leanVel = 0f;
        _noseVel = 0f;
    }

    private void CacheBasePose()
    {
        _basePos = visualRoot.localPosition;
        _baseRot = visualRoot.localRotation;
        _baseScale = visualRoot.localScale;
    }

    private void RestoreBasePose()
    {
        if (visualRoot == null)
            return;

        visualRoot.localPosition = _basePos;
        visualRoot.localRotation = _baseRot;
        visualRoot.localScale = _baseScale;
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

    // Fast rise, short crest, quicker settle. Squash lands after the mesh is back down.
    private static float Lift01(float t)
    {
        const float riseEnd = 0.2f;
        const float crestEnd = 0.34f;
        const float fallEnd = 0.76f;

        if (t < riseEnd)
            return Mathf.Sin((t / riseEnd) * Mathf.PI * 0.5f);

        if (t < crestEnd)
            return 1f;

        if (t < fallEnd)
        {
            float u = (t - crestEnd) / (fallEnd - crestEnd);
            return Mathf.Cos(u * Mathf.PI * 0.5f);
        }

        return 0f;
    }

    private static float Nose01(float t)
    {
        float u = Mathf.Clamp01(t / 0.62f);
        return Mathf.Sin(u * Mathf.PI);
    }

    private static float Bank01(float t)
    {
        float u = Mathf.Clamp01(t / 0.85f);
        return Mathf.Sin(u * Mathf.PI);
    }

    private static float Squash01(float t)
    {
        if (t < 0.74f)
            return 0f;

        float u = (t - 0.74f) / 0.26f;
        return Mathf.Sin(Mathf.Clamp01(u) * Mathf.PI);
    }
}
