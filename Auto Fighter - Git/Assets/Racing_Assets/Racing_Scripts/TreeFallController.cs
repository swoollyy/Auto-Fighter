using UnityEngine;

/// <summary>
/// Kinematic tree tip-over. The trunk stays planted on road/terrain and rotates
/// away from the hit. Slow start, slight acceleration, no bounce.
/// </summary>
[DisallowMultipleComponent]
public class TreeFallController : MonoBehaviour
{
    [SerializeField] private float fallDuration = 1.85f;
    [SerializeField] private float minFallDuration = 1.35f;
    [SerializeField] private float restAngle = 84f;
    [SerializeField] private LayerMask groundMask;
    [SerializeField] private float groundProbeUp = 4f;
    [SerializeField] private float groundProbeDown = 22f;

    const float FastFallDuration = 0.2f;

    private bool _falling;
    private bool _landed;
    private bool _fast;
    private float _elapsed;
    private float _duration;
    private float _restAngle;
    private Quaternion _startRot;
    private Vector3 _axis;
    private Vector3 _baseXZ;
    private Vector3 _localBase;
    private Rigidbody _rb;

    public bool IsFalling => _falling;
    public bool HasLanded => _landed;

    private void Reset()
    {
        groundMask = LayerMask.GetMask("Road", "RoadSurface", "Grass");
    }

    public void BeginFall(Vector3 planarHitDir, float impactSpeed, bool fast = false)
    {
        if (_falling || _landed)
            return;

        if (groundMask.value == 0)
            groundMask = LayerMask.GetMask("Road", "RoadSurface", "Grass");

        TerrainEmbeddedAnchor.Release(this);

        _rb = GetComponent<Rigidbody>();
        if (_rb == null)
            _rb = GetComponentInParent<Rigidbody>();
        if (_rb != null)
        {
            _rb.isKinematic = true;
            _rb.useGravity = false;
            _rb.velocity = Vector3.zero;
            _rb.angularVelocity = Vector3.zero;
            _rb.constraints = RigidbodyConstraints.None;
            _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            _rb.interpolation = RigidbodyInterpolation.Interpolate;
        }

        Vector3 fallDir = planarHitDir;
        fallDir.y = 0f;
        if (fallDir.sqrMagnitude < 0.0001f)
            fallDir = transform.forward;
        fallDir.Normalize();
    
        // World-space tip: Cross(up, fallDir) then AngleAxis * startRot.
        // Local multiply (_startRot * axis) made randomly-yawed trees fall sideways.
        _axis = Vector3.Cross(Vector3.up, fallDir);
        if (_axis.sqrMagnitude < 0.0001f)
            _axis = Vector3.right;
        _axis.Normalize();

        _startRot = transform.rotation;
        Bounds worldBounds = GetWorldBounds();
        Vector3 worldBase = new Vector3(worldBounds.center.x, worldBounds.min.y, worldBounds.center.z);
        if (TryGetGround(worldBase, out float gy, out _))
            worldBase.y = gy;
        _baseXZ = worldBase;
        _localBase = transform.InverseTransformPoint(worldBase);

        _fast = fast;
        if (fast)
            _duration = FastFallDuration;
        else
        {
            float speed01 = Mathf.InverseLerp(2f, 16f, Mathf.Max(0f, impactSpeed));
            _duration = Mathf.Lerp(fallDuration, minFallDuration, speed01);
        }
        _restAngle = restAngle;
        _elapsed = 0f;
        _falling = true;
        _landed = false;
    }

    private void LateUpdate()
    {
        if (!_falling)
            return;

        _elapsed += Time.deltaTime;
        float t = _duration > 0.001f ? Mathf.Clamp01(_elapsed / _duration) : 1f;
        // Planted hits ease in. Explosion hits slam down.
        float eased = _fast ? 1f - (1f - t) * (1f - t) * (1f - t) : t * t;
        float angle = _restAngle * eased;

        transform.rotation = Quaternion.AngleAxis(angle, _axis) * _startRot;
        SnapBaseToGround();

        if (t >= 1f)
            FinishLanded();
    }

    private void SnapBaseToGround()
    {
        if (!TryGetGround(_baseXZ, out float groundY, out _))
            groundY = _baseXZ.y;

        Vector3 planted = new Vector3(_baseXZ.x, groundY, _baseXZ.z);
        Vector3 currentBase = transform.TransformPoint(_localBase);
        transform.position += planted - currentBase;

        if (_rb != null)
        {
            _rb.position = transform.position;
            _rb.rotation = transform.rotation;
        }
    }

    private Bounds GetWorldBounds()
    {
        var renderers = GetComponentsInChildren<Renderer>();
        bool any = false;
        Bounds b = new Bounds(transform.position, Vector3.one * 0.1f);
        for (int i = 0; i < renderers.Length; i++)
        {
            if (renderers[i] == null || !renderers[i].enabled)
                continue;
            if (!any)
            {
                b = renderers[i].bounds;
                any = true;
            }
            else
            {
                b.Encapsulate(renderers[i].bounds);
            }
        }
        return b;
    }

    private void FinishLanded()
    {
        _falling = false;
        _landed = true;
        SnapBaseToGround();

        if (_rb == null)
            return;

        _rb.isKinematic = true;
        _rb.useGravity = false;
        _rb.velocity = Vector3.zero;
        _rb.angularVelocity = Vector3.zero;
        _rb.constraints = RigidbodyConstraints.FreezeAll;
    }

    private bool TryGetGround(Vector3 worldXZ, out float y, out Vector3 normal)
    {
        Vector3 origin = new Vector3(worldXZ.x, worldXZ.y + groundProbeUp, worldXZ.z);
        RaycastHit[] hits = Physics.RaycastAll(
            origin,
            Vector3.down,
            groundProbeUp + groundProbeDown,
            groundMask,
            QueryTriggerInteraction.Ignore);

        float bestY = float.NegativeInfinity;
        normal = Vector3.up;
        bool found = false;

        for (int i = 0; i < hits.Length; i++)
        {
            Collider col = hits[i].collider;
            if (col == null)
                continue;
            if (col.transform == transform || col.transform.IsChildOf(transform))
                continue;
            if (transform.IsChildOf(col.transform))
                continue;

            if (hits[i].point.y > bestY)
            {
                bestY = hits[i].point.y;
                normal = hits[i].normal;
                found = true;
            }
        }

        y = found ? bestY : worldXZ.y;
        return found;
    }
}
