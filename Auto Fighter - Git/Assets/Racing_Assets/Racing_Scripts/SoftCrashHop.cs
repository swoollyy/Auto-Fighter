using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Scripted hop used when the fuel-focus car plows through a prop.
/// The prop arcs forward, knocks whatever it meets, then explodes on landing.
/// </summary>
[DisallowMultipleComponent]
public class SoftCrashHop : MonoBehaviour
{
    const float HopDistance = 12f;
    const float HopHeight = 3.1f;
    const float HopDuration = 0.62f;
    const float SpinDegrees = 210f;
    const float ArmDistance = 0.35f;
    const float PushSpeed = 8f;
    const float PushUp = 3.2f;
    const float PushTorque = 7f;
    const float EngineBlastRadius = 4f;
    const float EngineBlastSpeed = 20f;
    const float EngineBlastUp = 8.5f;
    const float EngineBlastSpin = 11f;
                      
    static readonly Collider[] OverlapBuffer = new Collider[48];

    Transform _host;
    Rigidbody[] _bodies;
    Collider[] _cols;
    GameObject _vfx;
    int _reward;
    Vector3 _start;
    Vector3 _end;
    Vector3 _dir;
    Vector3 _spinAxis;
    Quaternion _startRot;
    float _elapsed;
    float _baseClearance;
    float _traveled;
    bool _armed;
    bool _landed;
    LayerMask _groundMask;
    readonly List<Vector3> _path = new List<Vector3>();
    float[] _cumLengths;
    float _pathLength;
    float _along;
    float _lateral;
    bool _onTrack;
    bool _engineBlast;
    readonly HashSet<int> _reacted = new HashSet<int>();

    public static void Begin(GameObject host, Vector3 planarDir, GameObject vfx, int reward, CarController car, bool lockLaunchDirection = false)
    {
        if (host == null)
            return;
        if (host.GetComponent<SoftCrashHop>() != null)
            return;

        SoftCrashHop hop = host.AddComponent<SoftCrashHop>();
        hop.StartHop(planarDir, vfx, reward, car, lockLaunchDirection);
    }

    void StartHop(Vector3 planarDir, GameObject vfx, int reward, CarController car, bool lockLaunchDirection)
    {
        _host = transform;
        _vfx = vfx;
        _reward = reward;
        _engineBlast = _host.GetComponentInChildren<NPCTrafficCar>(true) != null;

        _groundMask = LayerMask.GetMask("Road", "RoadSurface", "Grass");
        if (_groundMask.value == 0)
            _groundMask = LayerMask.GetMask("RoadSurface");

        TerrainEmbeddedAnchor.Release(this);
        if (_host.parent != null)
            _host.SetParent(null, true);
        SilenceMovers(_host);

        _bodies = _host.GetComponentsInChildren<Rigidbody>(true);
        for (int i = 0; i < _bodies.Length; i++)
        {
            Rigidbody body = _bodies[i];
            if (body == null)
                continue;
            if (!body.isKinematic)
            {
                body.velocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
            body.useGravity = false;
            body.constraints = RigidbodyConstraints.None;
            body.isKinematic = true;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            body.interpolation = RigidbodyInterpolation.Interpolate;
        }

        _cols = _host.GetComponentsInChildren<Collider>(true);
        IgnoreCar(_cols, car);

        Vector3 dir = planarDir;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f)
            dir = _host.forward;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f)
            dir = Vector3.forward;
        _dir = dir.normalized;

        float groundAtOrigin = GroundY(_host.position, _host.position.y);
        _baseClearance = _host.position.y - groundAtOrigin;

        // A beast strike flies along the hit. Track-forward would send the wreck down the road instead.
        _onTrack = !lockLaunchDirection && TryBindTrack(_host.position);
        if (_onTrack)
        {
            _along = Mathf.Min(_along + 0.4f, _pathLength);
            _start = SampleTrack(_along, out Vector3 trackFwd);
            if (trackFwd.sqrMagnitude > 0.01f)
                _dir = trackFwd;
            float endAlong = Mathf.Min(_along + HopDistance, _pathLength);
            Vector3 endFlat = SampleTrack(endAlong, out _);
            _end = endFlat;
            _end.y = GroundY(endFlat, endFlat.y) + _baseClearance;
            _start.y = GroundY(_start, _start.y) + _baseClearance;
        }
        else
        {
            _start = _host.position + _dir * 0.4f;
            _end = _start + _dir * HopDistance;
            _end.y = GroundY(_end, groundAtOrigin) + _baseClearance;
            _start.y = GroundY(_start, groundAtOrigin) + _baseClearance;
        }

        _startRot = _host.rotation;
        _spinAxis = Vector3.Cross(Vector3.up, _dir);
        if (_spinAxis.sqrMagnitude < 0.0001f)
            _spinAxis = Vector3.right;
        _spinAxis.Normalize();

        _elapsed = 0f;
        _traveled = 0f;
        _armed = false;
        _landed = false;

        _host.SetPositionAndRotation(_start, _startRot);
        SyncBodies();
    }

    void LateUpdate()
    {
        if (_landed || _host == null)
            return;

        _elapsed += Time.deltaTime;
        float t = HopDuration > 0.001f ? Mathf.Clamp01(_elapsed / HopDuration) : 1f;
        float arc = 4f * HopHeight * t * (1f - t);

        Vector3 pos;
        if (_onTrack)
        {
            float dist = Mathf.Min(_along + HopDistance * t, _pathLength);
            pos = SampleTrack(dist, out Vector3 trackFwd);
            if (trackFwd.sqrMagnitude > 0.01f)
                _dir = trackFwd;
            float roadY = GroundY(pos, pos.y);
            pos.y = roadY + _baseClearance + arc;
        }
        else
        {
            pos = Vector3.Lerp(_start, _end, t);
            pos.y += arc;
        }

        Quaternion rot = Quaternion.AngleAxis(SpinDegrees * t, _spinAxis) * _startRot;
        _host.SetPositionAndRotation(pos, rot);
        SyncBodies();
        Physics.SyncTransforms();

        _traveled = Vector3.Distance(new Vector3(_start.x, 0f, _start.z), new Vector3(pos.x, 0f, pos.z));
        if (!_armed && _traveled >= ArmDistance)
            _armed = true;

        if (_armed)
            ReactToOverlaps();

        bool pastApex = t >= 0.5f;
        float ground = GroundY(pos, _end.y - _baseClearance);
        bool reachedGround = pastApex && pos.y <= ground + _baseClearance + 0.2f;
        if (t >= 1f || reachedGround)
            Land();
    }

    bool TryBindTrack(Vector3 worldPos)
    {
        ProceduralTrackGenerator generator = FindObjectOfType<ProceduralTrackGenerator>();
        if (generator == null)
            return false;
        if (!TrackPathSampling.RebuildPathFromRoadCenterline(generator, _path, ref _cumLengths, out _pathLength))
            return false;
        return TrackPathSampling.ProjectWorldPosition(_path, _cumLengths, _pathLength, worldPos, out _along, out _lateral);
    }

    Vector3 SampleTrack(float dist, out Vector3 forward)
    {
        TrackPathSampling.SampleAlongPath(_path, _cumLengths, _pathLength, dist, out Vector3 center, out forward);
        forward.y = 0f;
        if (forward.sqrMagnitude < 1e-6f)
            forward = _dir.sqrMagnitude > 0.01f ? _dir : Vector3.forward;
        forward.Normalize();

        Vector3 right = Vector3.Cross(Vector3.up, forward);
        if (right.sqrMagnitude < 1e-6f)
            right = Vector3.right;
        else
            right.Normalize();

        return center + right * _lateral;
    }

    void SyncBodies()
    {
        if (_bodies == null)
            return;
        for (int i = 0; i < _bodies.Length; i++)
        {
            Rigidbody body = _bodies[i];
            if (body == null)
                continue;
            body.position = body.transform.position;
            body.rotation = body.transform.rotation;
        }
    }

    void ReactToOverlaps()
    {
        if (_cols == null || _cols.Length == 0)
            return;

        Bounds bounds = _cols[0] != null ? _cols[0].bounds : new Bounds(_host.position, Vector3.one);
        for (int i = 1; i < _cols.Length; i++)
        {
            if (_cols[i] != null && !_cols[i].isTrigger)
                bounds.Encapsulate(_cols[i].bounds);
        }

        Vector3 half = bounds.extents + Vector3.one * 0.12f;
        bool detonate = false;
        int count = Physics.OverlapBoxNonAlloc(
            bounds.center,
            half,
            OverlapBuffer,
            Quaternion.identity,
            ~_groundMask.value,
            QueryTriggerInteraction.Ignore);

        for (int i = 0; i < count; i++)
        {
            Collider other = OverlapBuffer[i];
            OverlapBuffer[i] = null;
            if (other == null || other.isTrigger)
                continue;
            if (IsSelf(other))
                continue;
            if (other.GetComponentInParent<CarController>() != null)
                continue;
            if (other.GetComponentInParent<SoftCrashHop>() != null)
            {
                if (_engineBlast)
                    detonate = true;
                continue;
            }

            int key = ReactionKey(other);
            if (!_reacted.Add(key))
                continue;
            if (IsGroundCollider(other))
                continue;

            if (_engineBlast)
            {
                if (other.GetComponentInParent<CoinPickup>() != null)
                    continue;
                if (TryGetBlastRoot(other, out Transform blastRoot)
                    && blastRoot != _host
                    && !blastRoot.IsChildOf(_host))
                    detonate = true;
                continue;
            }

            if (other.GetComponentInParent<ThrownObstacle>() != null)
                continue;

            if (TryTree(other, fastFall: false))
            {
                IgnorePair(other);
                continue;
            }

            if (IsLiveObstacle(other))
            {
                DestroyLive(other);
                continue;
            }

            if (TryForcePush(other))
                IgnorePair(other);
        }

        if (detonate)
            Land();
    }

    bool IsSelf(Collider other)
    {
        Transform t = other.transform;
        return t == _host || t.IsChildOf(_host);
    }

    static int ReactionKey(Collider other)
    {
        var npc = other.GetComponentInParent<NPCTrafficCar>();
        if (npc != null)
            return npc.gameObject.GetInstanceID();
        var obstacle = other.GetComponentInParent<RacingObstacle>();
        if (obstacle != null)
            return obstacle.gameObject.GetInstanceID();
        if (other.attachedRigidbody != null)
            return other.attachedRigidbody.gameObject.GetInstanceID();
        return other.transform.root.gameObject.GetInstanceID();
    }

    bool TryTree(Collider other, bool fastFall)
    {
        RacingObstacle tree = TreeHitReactions.GetTree(other);
        if (tree == null)
            return false;
        if (tree.transform == _host || tree.transform.IsChildOf(_host))
            return false;

        Vector3 fallDir = _dir;
        if (fallDir.sqrMagnitude < 0.01f)
            fallDir = tree.transform.position - _host.position;
        Collider hitter = _cols != null && _cols.Length > 0 ? _cols[0] : null;
        float speed = HopDistance / Mathf.Max(0.01f, HopDuration);
        tree.TryBeginTreeFall(fallDir, Mathf.Max(speed, tree.treeToppleMinVelocity + 0.05f), hitter, fastFall);
        return true;
    }

    static bool IsLiveObstacle(Collider other)
    {
        if (other.GetComponentInParent<NPCTrafficCar>() != null)
            return true;
        if (other.GetComponentInParent<CrossTrackObstacle>() != null)
            return true;
        if (other.GetComponentInParent<ShuttleTrackObstacle>() != null)
            return true;
        if (other.GetComponentInParent<TrackObstacleBounceBack>() != null)
            return true;
        if (other.GetComponentInParent<TrackSideShooterObstacle>() != null)
            return true;
        if (other.GetComponentInParent<RollingLogAlongTrack>() != null)
            return true;

        RacingObstacle obstacle = other.GetComponentInParent<RacingObstacle>();
        if (obstacle == null)
            return false;

        switch (obstacle.Type)
        {
            case ObstacleTyping.Cross:
            case ObstacleTyping.Shuttle:
            case ObstacleTyping.Bounce:
            case ObstacleTyping.NpcCar:
            case ObstacleTyping.SideShooter:
                return true;
            default:
                return false;
        }
    }

    void DestroyLive(Collider other)
    {
        var npc = other.GetComponentInParent<NPCTrafficCar>();
        if (npc != null)
        {
            npc.DestroyFromCarSoftCrash(_vfx);
            return;
        }

        RacingObstacle obstacle = other.GetComponentInParent<RacingObstacle>();
        if (obstacle != null)
        {
            obstacle.DestroyFromCarSoftCrash(_vfx);
            return;
        }

        Transform root = other.attachedRigidbody != null
            ? other.attachedRigidbody.transform
            : other.transform;
        SpawnVfx(root.position, _vfx, 1f);
        Destroy(root.gameObject);
    }

    bool TryForcePush(Collider other)
    {
        RacingObstacle obstacle = other.GetComponentInParent<RacingObstacle>();
        bool prop = obstacle != null || other.GetComponentInParent<GorillaThrownProp>() != null;
        if (!prop)
            return false;
        if (obstacle != null && obstacle.Type == ObstacleTyping.Tree)
            return false;

        Rigidbody body = other.attachedRigidbody;
        if (body == null && obstacle != null)
            body = obstacle.GetComponent<Rigidbody>() ?? obstacle.GetComponentInChildren<Rigidbody>();
        if (body == null && obstacle == null)
            return false;

        Transform root = body != null ? body.transform : obstacle.transform;
        if (root == _host || root.IsChildOf(_host))
            return false;

        TerrainEmbeddedAnchor.Release(root);
        MakeCollidersDynamicCompatible(root);
        if (root.parent != null)
            root.SetParent(null, true);

        if (body == null)
            body = root.GetComponent<Rigidbody>();
        if (body == null)
            body = root.gameObject.AddComponent<Rigidbody>();

        body.constraints = RigidbodyConstraints.None;
        // Speculative sweeps stay on terrain and thin road meshes. Continuous Dynamic does not.
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        SoftCrashGround.LiftClear(root);
        body.position = body.transform.position;
        body.rotation = body.transform.rotation;
        try
        {
            body.isKinematic = false;
        }
        catch (System.Exception)
        {
            // Non-convex mesh stayed kinematic.
        }

        Vector3 pushDir = _dir;
        pushDir.y = 0f;
        if (pushDir.sqrMagnitude < 0.0001f)
            pushDir = root.position - _host.position;
        pushDir.y = 0f;
        if (pushDir.sqrMagnitude < 0.0001f)
            pushDir = _host.forward;
        pushDir.Normalize();

        if (body.isKinematic)
        {
            var shove = root.GetComponent<SoftCrashShove>();
            if (shove == null)
                shove = root.gameObject.AddComponent<SoftCrashShove>();
            shove.Play(body, pushDir);
            return true;
        }

        body.useGravity = true;
        body.maxDepenetrationVelocity = 2.5f;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.WakeUp();
        body.AddForce(pushDir * PushSpeed + Vector3.up * PushUp, ForceMode.VelocityChange);

        float span = 1f;
        Collider[] pushedCols = root.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < pushedCols.Length; i++)
        {
            Collider pushed = pushedCols[i];
            if (pushed == null || pushed.isTrigger)
                continue;
            span = Mathf.Max(span, pushed.bounds.extents.x, pushed.bounds.extents.y, pushed.bounds.extents.z);
        }
        float torque = PushTorque;
        if (span > 1.25f)
            torque *= Mathf.Clamp(1.25f / span, 0.28f, 1f);

        Vector3 axis = Vector3.Cross(Vector3.up, pushDir);
        if (axis.sqrMagnitude > 0.0001f && torque > 0.01f)
            body.AddTorque(axis.normalized * torque, ForceMode.VelocityChange);

        SoftCrashLaunchClamp clamp = root.GetComponent<SoftCrashLaunchClamp>();
        if (clamp == null)
            clamp = root.gameObject.AddComponent<SoftCrashLaunchClamp>();
        clamp.Arm(body);
        return true;
    }

    static bool IsGroundCollider(Collider other)
    {
        if (other == null)
            return false;
        if (other is TerrainCollider)
            return true;
        int ground = LayerMask.GetMask("Road", "RoadSurface", "Grass");
        if ((ground & (1 << other.gameObject.layer)) != 0)
            return true;
        // Sculpted ground meshes on Default are terrain-sized. Props are not.
        return other.gameObject.layer == 0 && other.bounds.size.sqrMagnitude > 6400f;
    }

    void IgnorePair(Collider other)
    {
        if (_cols == null || other == null)
            return;
        Transform root = other.attachedRigidbody != null ? other.attachedRigidbody.transform : other.transform;
        Collider[] theirs = root.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < _cols.Length; i++)
        {
            Collider mine = _cols[i];
            if (mine == null)
                continue;
            for (int j = 0; j < theirs.Length; j++)
            {
                Collider theirsCol = theirs[j];
                if (theirsCol == null || theirsCol == mine)
                    continue;
                Physics.IgnoreCollision(mine, theirsCol, true);
            }
        }
    }

    static bool TryGetBlastRoot(Collider other, out Transform root)
    {
        root = null;
        if (other == null)
            return false;

        NPCTrafficCar npc = other.GetComponentInParent<NPCTrafficCar>();
        if (npc != null)
        {
            root = npc.transform;
            return true;
        }

        CrossTrackObstacle cross = other.GetComponentInParent<CrossTrackObstacle>();
        if (cross != null)
        {
            root = cross.transform;
            return true;
        }

        ShuttleTrackObstacle shuttle = other.GetComponentInParent<ShuttleTrackObstacle>();
        if (shuttle != null)
        {
            root = shuttle.transform;
            return true;
        }

        TrackObstacleBounceBack bounce = other.GetComponentInParent<TrackObstacleBounceBack>();
        if (bounce != null)
        {
            root = bounce.transform;
            return true;
        }

        TrackSideShooterObstacle shooter = other.GetComponentInParent<TrackSideShooterObstacle>();
        if (shooter != null)
        {
            root = shooter.transform;
            return true;
        }

        RollingLogAlongTrack log = other.GetComponentInParent<RollingLogAlongTrack>();
        if (log != null)
        {
            root = log.transform;
            return true;
        }

        GorillaThrownProp thrown = other.GetComponentInParent<GorillaThrownProp>();
        if (thrown != null)
        {
            root = thrown.transform;
            return true;
        }

        RacingObstacle obstacle = other.GetComponentInParent<RacingObstacle>();
        if (obstacle != null)
        {
            root = obstacle.transform;
            return true;
        }

        return false;
    }

    void LaunchObstaclesFromEngineBlast(Vector3 blastPos)
    {
        Vector3 center = blastPos + Vector3.up * 1.2f;
        Collider[] hits = Physics.OverlapSphere(center, EngineBlastRadius, ~0, QueryTriggerInteraction.Collide);
        var launched = new HashSet<int>();

        for (int i = 0; i < hits.Length; i++)
        {
            Collider other = hits[i];
            if (other == null || IsSelf(other) || IsGroundCollider(other))
                continue;
            if (other.GetComponentInParent<CarController>() != null)
                continue;
            if (other.GetComponentInParent<CoinPickup>() != null)
                continue;
            if (!TryGetBlastRoot(other, out Transform root) || root == null)
                continue;
            if (root == _host || root.IsChildOf(_host))
                continue;
            if (root.GetComponentInParent<SoftCrashHop>() != null)
                continue;
            if (!launched.Add(root.GetInstanceID()))
                continue;

            LaunchObstacleFromBlast(root, blastPos);
        }
    }

    void LaunchObstacleFromBlast(Transform root, Vector3 blastPos)
    {
        RacingObstacle obstacle = root.GetComponent<RacingObstacle>();
        if (obstacle == null)
            obstacle = root.GetComponentInChildren<RacingObstacle>(true);
        if (obstacle != null && obstacle.Type == ObstacleTyping.Tree)
        {
            Vector3 fallDir = obstacle.transform.position - blastPos;
            fallDir.y = 0f;
            if (fallDir.sqrMagnitude < 0.04f)
                fallDir = _dir;
            Collider hitter = _cols != null && _cols.Length > 0 ? _cols[0] : null;
            obstacle.TryBeginTreeFall(fallDir, EngineBlastSpeed, hitter, fastFall: true);
            return;
        }

        SilenceMovers(root);
        TerrainEmbeddedAnchor.Release(root);
        ReleaseJoints(root);
        MakeCollidersDynamicCompatible(root);
        EnsureSolidBodyCollider(root);

        if (root.parent != null)
            root.SetParent(null, true);

        Rigidbody body = root.GetComponent<Rigidbody>();
        if (body == null)
            body = root.GetComponentInChildren<Rigidbody>();
        if (body == null)
            body = root.gameObject.AddComponent<Rigidbody>();

        body.constraints = RigidbodyConstraints.None;
        try
        {
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        }
        catch (System.Exception)
        {
            // Some kinematic bodies reject a mode change until they are dynamic.
        }
        SoftCrashGround.LiftClear(root);
        body.position = body.transform.position;
        body.rotation = body.transform.rotation;

        Vector3 away = body.worldCenterOfMass - blastPos;
        away.y = 0f;
        if (away.sqrMagnitude < 0.04f)
            away = _dir;
        away.y = 0f;
        if (away.sqrMagnitude < 0.0001f)
            away = root.forward;
        away.Normalize();

        float dist = Vector2.Distance(new Vector2(root.position.x, root.position.z), new Vector2(blastPos.x, blastPos.z));
        float falloff = Mathf.Lerp(1f, 0.62f, Mathf.Clamp01(dist / EngineBlastRadius));
        float horiz = EngineBlastSpeed * falloff;
        float up = EngineBlastUp * falloff;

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

        if (!dynamic)
        {
            SoftCrashShove shove = root.GetComponent<SoftCrashShove>();
            if (shove == null)
                shove = root.gameObject.AddComponent<SoftCrashShove>();
            shove.Play(body, away, horiz * 0.42f, up * 0.32f, 0.42f, 150f);
            return;
        }

        body.useGravity = true;
        body.maxDepenetrationVelocity = 3.5f;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        body.WakeUp();
        body.velocity = away * horiz + Vector3.up * up;

        Vector3 axis = Vector3.Cross(Vector3.up, away);
        if (axis.sqrMagnitude < 0.0001f)
            axis = Vector3.right;
        body.angularVelocity = axis.normalized * (EngineBlastSpin * falloff) + Vector3.up * Random.Range(-3.5f, 3.5f);

        SoftCrashLaunchClamp clamp = root.GetComponent<SoftCrashLaunchClamp>();
        if (clamp == null)
            clamp = root.gameObject.AddComponent<SoftCrashLaunchClamp>();
        clamp.Arm(body);
    }

    static void ReleaseJoints(Transform root)
    {
        Joint[] joints = root.GetComponentsInChildren<Joint>(true);
        for (int i = 0; i < joints.Length; i++)
        {
            Joint joint = joints[i];
            if (joint == null)
                continue;
            joint.breakForce = 0f;
            joint.connectedBody = null;
            Destroy(joint);
        }
    }

    static void EnsureSolidBodyCollider(Transform root)
    {
        Collider[] cols = root.GetComponentsInChildren<Collider>(true);
        bool anySolid = false;
        for (int i = 0; i < cols.Length; i++)
        {
            Collider col = cols[i];
            if (col != null && col.enabled && !col.isTrigger)
                anySolid = true;
        }
        if (anySolid)
            return;
        for (int i = 0; i < cols.Length; i++)
        {
            if (cols[i] != null)
                cols[i].isTrigger = false;
        }
    }

    void Land()
    {
        if (_landed)
            return;
        _landed = true;

        Vector3 pos = _host != null ? _host.position : transform.position;
        float groundY = GroundY(pos, pos.y);
        if (SoftCrashGround.TrySupportY(pos, _host, pos.y, out float support))
            groundY = support;
        Vector3 blastPos = new Vector3(pos.x, groundY, pos.z);

        if (_engineBlast)
        {
            // Small engine pop, plus the same kind of radius ring the thrown props use.
            SpawnVfx(blastPos + Vector3.up * 0.35f, _vfx, 0.48f);
            MeteorImpactBubble.Play(blastPos, EngineBlastRadius, true);
            LaunchObstaclesFromEngineBlast(blastPos);
        }
        else
        {
            SpawnVfx(pos, _vfx, 1f);
        }

        CameraFollow follow = Camera.main != null ? Camera.main.GetComponent<CameraFollow>() : null;
        if (follow == null)
            follow = FindObjectOfType<CameraFollow>();
        follow?.ShakeSoftCrashHopLanding(_engineBlast ? blastPos : pos);

        if (_reward > 0 && GameManager_Racing.Instance != null)
            GameManager_Racing.Instance.RegisterObstacleReward(_reward);

        if (_cols != null)
        {
            for (int i = 0; i < _cols.Length; i++)
            {
                if (_cols[i] != null)
                    _cols[i].enabled = false;
            }
        }

        Destroy(_host != null ? _host.gameObject : gameObject);
    }

    float GroundY(Vector3 world, float fallback)
    {
        Vector3 origin = world + Vector3.up * 8f;
        RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 40f, _groundMask, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        bool found = false;
        for (int i = 0; i < hits.Length; i++)
        {
            Transform hitTransform = hits[i].collider != null ? hits[i].collider.transform : null;
            if (hitTransform != null && (_host == hitTransform || hitTransform.IsChildOf(_host)))
                continue;
            if (hits[i].point.y < best)
            {
                best = hits[i].point.y;
                found = true;
            }
        }
        return found ? best : fallback;
    }

    static void SpawnVfx(Vector3 pos, GameObject vfx, float scale)
    {
        if (vfx == null)
            return;
        GameObject fx = Instantiate(vfx, pos, vfx.transform.rotation);
        if (scale > 0.01f && !Mathf.Approximately(scale, 1f))
            fx.transform.localScale = vfx.transform.localScale * scale;
        Destroy(fx, 6f);
    }

    static void IgnoreCar(Collider[] mine, CarController car)
    {
        if (mine == null)
            return;
        if (car == null && GameManager_Racing.Instance != null)
            car = GameManager_Racing.Instance.ActiveCar;
        if (car == null)
            return;

        Collider[] carCols = car.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < mine.Length; i++)
        {
            Collider a = mine[i];
            if (a == null)
                continue;
            for (int j = 0; j < carCols.Length; j++)
            {
                Collider b = carCols[j];
                if (b == null || b == a)
                    continue;
                Physics.IgnoreCollision(a, b, true);
            }
        }
    }

    static void SilenceMovers(Transform host)
    {
        MonoBehaviour[] behaviours = host.GetComponentsInChildren<MonoBehaviour>(true);
        for (int i = 0; i < behaviours.Length; i++)
        {
            MonoBehaviour behaviour = behaviours[i];
            if (behaviour == null)
                continue;
            if (behaviour is CrossTrackObstacle
                || behaviour is ShuttleTrackObstacle
                || behaviour is TrackObstacleBounceBack
                || behaviour is TrackSideShooterObstacle
                || behaviour is RollingLogAlongTrack
                || behaviour is NPCTrafficCar
                || behaviour is GorillaThrownProp
                || behaviour is TreeFallController)
            {
                behaviour.enabled = false;
            }
        }
    }

    static void MakeCollidersDynamicCompatible(Transform root)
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
}

/// <summary>
/// Short kinematic shove for static props whose mesh cannot leave kinematic mode.
/// </summary>
public class SoftCrashShove : MonoBehaviour
{
    const float Duration = 0.28f;
    const float Distance = 1.8f;
    const float Lift = 0.55f;
    const float Tumble = 55f;

    Rigidbody _body;
    Vector3 _from;
    Vector3 _to;
    Quaternion _fromRot;
    Quaternion _toRot;
    float _t;
    float _duration = Duration;

    public void Play(Rigidbody body, Vector3 planarDir, float distance = Distance, float lift = Lift, float duration = Duration, float tumble = Tumble)
    {
        _body = body;
        _duration = Mathf.Max(0.05f, duration);
        _from = body != null ? body.position : transform.position;
        Vector3 dir = planarDir;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f)
            dir = transform.forward;
        dir.Normalize();
        _to = _from + dir * distance + Vector3.up * lift;

        _fromRot = body != null ? body.rotation : transform.rotation;
        Vector3 axis = Vector3.Cross(Vector3.up, dir);
        if (axis.sqrMagnitude < 0.0001f)
            axis = Vector3.right;
        _toRot = Quaternion.AngleAxis(tumble, axis.normalized) * _fromRot;
        _t = 0f;
    }

    void LateUpdate()
    {
        _t += Time.deltaTime / _duration;
        float eased = 1f - (1f - Mathf.Clamp01(_t)) * (1f - Mathf.Clamp01(_t));
        Vector3 pos = Vector3.Lerp(_from, _to, eased);
        Quaternion rot = Quaternion.Slerp(_fromRot, _toRot, eased);
        transform.SetPositionAndRotation(pos, rot);
        SoftCrashGround.LiftClear(transform);
        if (_body != null)
        {
            _body.position = transform.position;
            _body.rotation = transform.rotation;
        }
        if (_t >= 1f)
            Destroy(this);
    }
}

/// <summary>
/// Keeps a crash-launched prop on the road or terrain instead of letting a fast spin tunnel through.
/// </summary>
public class SoftCrashLaunchClamp : MonoBehaviour
{
    Rigidbody _body;
    float _until;
    float _armedAt;

    public void Arm(Rigidbody body)
    {
        _body = body;
        _armedAt = Time.time;
        _until = Time.time + 2.6f;
    }

    void OnEnable()
    {
        StartCoroutine(CorrectAfterPhysics());
    }

    System.Collections.IEnumerator CorrectAfterPhysics()
    {
        var wait = new WaitForFixedUpdate();
        while (enabled)
        {
            yield return wait;
            if (_body == null || Time.time > _until)
            {
                Destroy(this);
                yield break;
            }

            Vector3 before = _body.position;
            SoftCrashGround.LiftClear(_body.transform);
            _body.position = _body.transform.position;
            float raised = _body.position.y - before.y;
            if (raised > 0.02f)
            {
                Vector3 velocity = _body.velocity;
                if (velocity.y < 0f)
                    _body.velocity = new Vector3(velocity.x, 0f, velocity.z);
                if (raised > 0.2f)
                    _body.angularVelocity *= 0.45f;
            }

            bool settled = Time.time > _armedAt + 0.45f
                && _body.velocity.sqrMagnitude < 0.2f
                && _body.angularVelocity.sqrMagnitude < 0.35f;
            if (settled)
            {
                Destroy(this);
                yield break;
            }
        }
    }
}

static class SoftCrashGround
{
    public static void LiftClear(Transform root)
    {
        if (root == null)
            return;
        float bottom = LowestY(root);
        if (!TrySupportY(root.position, root, bottom, out float groundY))
            return;
        float lift = groundY + 0.04f - bottom;
        if (lift <= 0.015f)
            return;
        root.position += Vector3.up * lift;
    }

    public static float LowestY(Transform root)
    {
        float y = root.position.y;
        bool any = false;
        Collider[] cols = root.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < cols.Length; i++)
        {
            Collider col = cols[i];
            if (col == null || !col.enabled || col.isTrigger)
                continue;
            y = any ? Mathf.Min(y, col.bounds.min.y) : col.bounds.min.y;
            any = true;
        }

        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null || !renderer.enabled)
                continue;
            if (renderer is ParticleSystemRenderer || renderer is TrailRenderer || renderer is LineRenderer)
                continue;
            y = any ? Mathf.Min(y, renderer.bounds.min.y) : renderer.bounds.min.y;
            any = true;
        }
        return y;
    }

    public static bool TrySupportY(Vector3 world, Transform ignore, float nearY, out float y)
    {
        int mask = LayerMask.GetMask("Road", "RoadSurface", "Grass");
        mask |= 1;
        Vector3 origin = new Vector3(world.x, Mathf.Max(world.y, nearY) + 24f, world.z);
        RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 70f, mask, QueryTriggerInteraction.Ignore);
        float bestDist = float.MaxValue;
        y = nearY;
        bool found = false;
        for (int i = 0; i < hits.Length; i++)
        {
            Collider col = hits[i].collider;
            if (col == null)
                continue;
            Transform hitTransform = col.transform;
            if (ignore != null && (hitTransform == ignore || hitTransform.IsChildOf(ignore)))
                continue;
            bool terrain = col is TerrainCollider;
            int ground = LayerMask.GetMask("Road", "RoadSurface", "Grass");
            bool groundLayer = (ground & (1 << col.gameObject.layer)) != 0;
            if (!terrain && !groundLayer)
                continue;

            float hy = hits[i].point.y;
            if (hy > nearY + 6f)
                continue;
            float dist = Mathf.Abs(hy - nearY);
            if (dist < bestDist)
            {
                bestDist = dist;
                y = hy;
                found = true;
            }
        }
        return found;
    }
}
