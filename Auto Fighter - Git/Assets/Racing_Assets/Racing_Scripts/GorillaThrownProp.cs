using UnityEngine;

/// <summary>
/// Marks an environment prop that a gorilla has claimed and thrown.
/// Handles physics launch and applying crash damage if it hits the player car.
/// </summary>
public class GorillaThrownProp : MonoBehaviour
{
    private float _crashSeverity;
    private float _knockback;
    private float _lift;
    private float _torque;
    private bool _hasHitPlayer;
    private bool _treeBounced;
    private Rigidbody _rb;

    public void Launch(
        Vector3 velocity,
        float angularSpeed,
        float lifetime,
        int layer,
        float crashSeverity,
        float knockback,
        float lift,
        float torque,
        Transform thrower = null)
    {
        _crashSeverity = Mathf.Clamp01(crashSeverity);
        _knockback = Mathf.Max(0f, knockback);
        _lift = Mathf.Max(0f, lift);
        _torque = Mathf.Max(0f, torque);
        _hasHitPlayer = false;
        _treeBounced = false;

        TerrainEmbeddedAnchor.Release(this);

        if (layer >= 0 && layer <= 31)
            SetLayerRecursively(transform, layer);

        CollapseToSingleRigidbody();

        // Player builds cannot cook these environment meshes into a convex hull that
        // hits the road. A primitive box does. It has to exist before the body
        // leaves kinematic mode, or PhysX ignores the throw velocity.
        ReplaceMeshCollidersWithBox();

        _rb = GetComponent<Rigidbody>();
        if (_rb == null)
            _rb = gameObject.AddComponent<Rigidbody>();

        _rb.constraints = RigidbodyConstraints.None;
        _rb.isKinematic = false;
        _rb.useGravity = true;
        _rb.detectCollisions = true;
        _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        _rb.interpolation = RigidbodyInterpolation.Interpolate;
        _rb.mass = Mathf.Clamp(_rb.mass, 2f, 18f);
        _rb.drag = 0.05f;
        _rb.angularDrag = 0.15f;
        Physics.SyncTransforms();
        _rb.velocity = velocity;
        _rb.angularVelocity = Random.onUnitSphere * Mathf.Max(0f, angularSpeed);
        _rb.WakeUp();

        Collider[] cols = GetComponentsInChildren<Collider>(true);

        IgnoreCollidersOn(thrower, cols);

        if (lifetime > 0.05f)
            Destroy(gameObject, lifetime);
    }

    /// <summary>
    /// How far the visible mesh hangs below this transform. The throw aims the pivot
    /// this far above the ground so the mesh, not an oversized hull, meets the road.
    /// </summary>
    public static float VisualBottomDrop(Transform prop)
    {
        if (prop == null || !TryGetVisualBottomY(prop, out float bottomY))
            return 0f;
        return Mathf.Max(0f, prop.position.y - bottomY);
    }

    private void ReplaceMeshCollidersWithBox()
    {
        MeshCollider[] meshes = GetComponentsInChildren<MeshCollider>(true);
        for (int i = 0; i < meshes.Length; i++)
        {
            MeshCollider mesh = meshes[i];
            if (mesh == null)
                continue;
            mesh.enabled = false;
            mesh.sharedMesh = null;
            DestroyImmediate(mesh);
        }

        // Drop every previous hull. The centered min-size box sat below the mesh,
        // so the prop visually stopped short of the ground.
        Collider[] leftover = GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < leftover.Length; i++)
        {
            Collider col = leftover[i];
            if (col == null)
                continue;
            col.enabled = false;
            DestroyImmediate(col);
        }

        if (!TryGetLocalMeshBounds(out Bounds local))
            local = new Bounds(Vector3.zero, Vector3.one * 0.4f);

        // Tight to the visible mesh, shrunk upward. A full-size hull was catching
        // the road on a corner and leaving the mesh floating above the impact.
        const float fit = 0.62f;
        Vector3 full = local.size;
        Vector3 size = new Vector3(
            Mathf.Max(0.08f, full.x * fit),
            Mathf.Max(0.08f, full.y * fit),
            Mathf.Max(0.08f, full.z * fit));
        float meshBottom = local.center.y - full.y * 0.5f;
        float inset = Mathf.Clamp(full.y * 0.08f, 0.04f, 0.2f);
        Vector3 center = new Vector3(local.center.x, meshBottom + size.y * 0.5f + inset, local.center.z);

        var box = gameObject.AddComponent<BoxCollider>();
        box.center = center;
        box.size = size;
        box.isTrigger = false;
        box.contactOffset = 0.01f;

        Physics.SyncTransforms();
    }

    private bool TryGetLocalMeshBounds(out Bounds local)
    {
        local = new Bounds(Vector3.zero, Vector3.zero);
        bool any = false;
        MeshFilter[] filters = GetComponentsInChildren<MeshFilter>(true);
        for (int i = 0; i < filters.Length; i++)
        {
            MeshFilter filter = filters[i];
            if (filter == null || filter.sharedMesh == null)
                continue;
            if (filter.GetComponent<ParticleSystemRenderer>() != null)
                continue;

            Bounds meshBounds = filter.sharedMesh.bounds;
            Vector3 c = meshBounds.center;
            Vector3 e = meshBounds.extents;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 meshPoint = c + new Vector3(
                    (corner & 1) == 0 ? -e.x : e.x,
                    (corner & 2) == 0 ? -e.y : e.y,
                    (corner & 4) == 0 ? -e.z : e.z);
                Vector3 rootLocal = transform.InverseTransformPoint(filter.transform.TransformPoint(meshPoint));
                if (!any)
                {
                    local = new Bounds(rootLocal, Vector3.zero);
                    any = true;
                }
                else
                    local.Encapsulate(rootLocal);
            }
        }

        if (any)
            return true;

        Renderer[] renderers = GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer rend = renderers[i];
            if (rend == null || rend is ParticleSystemRenderer || rend is TrailRenderer || rend is LineRenderer)
                continue;

            Bounds world = rend.bounds;
            Vector3 c = world.center;
            Vector3 e = world.extents;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 worldPoint = c + new Vector3(
                    (corner & 1) == 0 ? -e.x : e.x,
                    (corner & 2) == 0 ? -e.y : e.y,
                    (corner & 4) == 0 ? -e.z : e.z);
                Vector3 rootLocal = transform.InverseTransformPoint(worldPoint);
                if (!any)
                {
                    local = new Bounds(rootLocal, Vector3.zero);
                    any = true;
                }
                else
                    local.Encapsulate(rootLocal);
            }
        }

        return any;
    }

    static bool TryGetVisualBottomY(Transform prop, out float bottomY)
    {
        bottomY = prop != null ? prop.position.y : 0f;
        if (prop == null)
            return false;

        bool any = false;
        MeshFilter[] filters = prop.GetComponentsInChildren<MeshFilter>(true);
        for (int i = 0; i < filters.Length; i++)
        {
            MeshFilter filter = filters[i];
            if (filter == null || filter.sharedMesh == null)
                continue;

            Bounds meshBounds = filter.sharedMesh.bounds;
            Vector3 c = meshBounds.center;
            Vector3 e = meshBounds.extents;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 meshPoint = c + new Vector3(
                    (corner & 1) == 0 ? -e.x : e.x,
                    (corner & 2) == 0 ? -e.y : e.y,
                    (corner & 4) == 0 ? -e.z : e.z);
                float y = filter.transform.TransformPoint(meshPoint).y;
                if (!any || y < bottomY)
                {
                    bottomY = y;
                    any = true;
                }
            }
        }

        if (any)
            return true;

        Renderer[] renderers = prop.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer rend = renderers[i];
            if (rend == null || rend is ParticleSystemRenderer || rend is TrailRenderer || rend is LineRenderer)
                continue;
            float y = rend.bounds.min.y;
            if (!any || y < bottomY)
            {
                bottomY = y;
                any = true;
            }
        }

        return any;
    }

    private void CollapseToSingleRigidbody()
    {
        Rigidbody[] rbs = GetComponentsInChildren<Rigidbody>(true);
        for (int i = 0; i < rbs.Length; i++)
        {
            Rigidbody extra = rbs[i];
            if (extra == null || extra.gameObject == gameObject)
                continue;
            extra.detectCollisions = false;
            DestroyImmediate(extra);
        }
    }

    private static void IgnoreCollidersOn(Transform otherRoot, Collider[] selfCols)
    {
        if (otherRoot == null || selfCols == null)
            return;

        Collider[] otherCols = otherRoot.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < selfCols.Length; i++)
        {
            Collider self = selfCols[i];
            if (self == null) continue;
            for (int j = 0; j < otherCols.Length; j++)
            {
                Collider other = otherCols[j];
                if (other == null) continue;
                Physics.IgnoreCollision(self, other, true);
            }
        }
    }

    /// <summary>
    /// Light natural pop off a tree trunk. Does not explode.
    /// </summary>
    public void ApplyTreeBounce(Vector3 awayFromTree, Vector3 contact)
    {
        if (_treeBounced)
            return;
        _treeBounced = true;

        if (_rb == null)
            _rb = GetComponent<Rigidbody>();
        if (_rb == null)
            return;

        Vector3 dir = awayFromTree;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f)
            dir = transform.forward;
        dir.Normalize();

        _rb.AddForce(dir * 3.4f + Vector3.up * 2.1f, ForceMode.VelocityChange);
        Vector3 torqueAxis = Vector3.Cross(Vector3.up, dir);
        if (torqueAxis.sqrMagnitude > 1e-6f)
            _rb.AddTorque(torqueAxis.normalized * 2.4f, ForceMode.VelocityChange);
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (collision == null)
            return;

        Collider selfCol = collision.contactCount > 0
            ? collision.GetContact(0).thisCollider
            : GetComponentInChildren<Collider>();

        if (TreeHitReactions.IsTree(collision.collider))
        {
            TreeHitReactions.TryBeginTreeFallFromHit(
                collision.collider,
                selfCol,
                transform.position,
                _rb != null ? _rb.velocity : collision.relativeVelocity,
                Mathf.Max(collision.relativeVelocity.magnitude, 4f));
            return;
        }

        if (_hasHitPlayer)
            return;

        var car = collision.collider.GetComponentInParent<CarController>();
        if (car == null)
            return;

        // Already flung by the forcefield — do not apply crash damage on residual contacts.
        var immunity = GetComponentInParent<LaunchImmunityMarker>();
        if (immunity != null && immunity.IsImmune)
        {
            _hasHitPlayer = true;
            return;
        }

        // Match bounce-back / side-shooter: let an armed forcefield consume the hit first.
        if (selfCol != null &&
            car.TryGetComponent(out CarForcefield forcefield) &&
            forcefield.TryInterceptObstacleForOverlapHit(selfCol))
        {
            _hasHitPlayer = true;
            return;
        }

        if (car.FuelFocusSoftCrash)
        {
            _hasHitPlayer = true;
            Vector3 softContact = collision.contactCount > 0
                ? collision.GetContact(0).point
                : transform.position;
            car.ApplyFuelFocusSoftCrash(softContact, collision.relativeVelocity.magnitude, questCrashSource: this);

            Vector3 launchDir = car.GetSoftCrashLaunchDirection(transform.position);
            RacingObstacle racing = GetComponent<RacingObstacle>();
            if (racing == null)
                racing = GetComponentInParent<RacingObstacle>();
            if (racing != null)
                racing.LaunchFromCarSoftCrash(launchDir, car.SoftCrashDestroyVfx);
            else
                SoftCrashHop.Begin(gameObject, launchDir, car.SoftCrashDestroyVfx, 0, car);
            return;
        }

        _hasHitPlayer = true;

        Vector3 hitDir = collision.relativeVelocity;
        hitDir.y = 0f;
        if (hitDir.sqrMagnitude < 0.01f)
            hitDir = car.transform.position - transform.position;
        hitDir.y = 0f;
        if (hitDir.sqrMagnitude < 0.01f)
            hitDir = transform.forward;
        hitDir.Normalize();

        Vector3 contact = collision.contactCount > 0
            ? collision.GetContact(0).point
            : transform.position;

        float impactSpeed = collision.relativeVelocity.magnitude;
        car.ApplyExternalCrashDamage(
            hitDir,
            impactSpeed,
            contact,
            _crashSeverity,
            transform,
            _rb,
            collision.contactCount > 0 ? collision.GetContact(0).normal : (Vector3?)null,
            1f);

        Rigidbody carRb = car.GetComponent<Rigidbody>();
        if (carRb != null)
        {
            Vector3 forceDir = hitDir + Vector3.up * (_lift / Mathf.Max(1f, _knockback));
            if (forceDir.sqrMagnitude > 1e-6f)
                forceDir.Normalize();
            if (_knockback > 0f)
                carRb.AddForce(forceDir * _knockback, ForceMode.VelocityChange);
            if (_torque > 0f)
                carRb.AddTorque(Vector3.up * _torque * Mathf.Sign(Random.value - 0.5f), ForceMode.VelocityChange);
        }
    }

    private static void SetLayerRecursively(Transform root, int layer)
    {
        if (root == null) return;
        root.gameObject.layer = layer;
        for (int i = 0; i < root.childCount; i++)
            SetLayerRecursively(root.GetChild(i), layer);
    }
}
