using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;


[System.Serializable]
public class ObstacleType
{
    [Header("Identity")]
    public string id;                           // purely for your sanity in the inspector
    public GameObject prefab;                  // actual obstacle prefab

    [Header("Base Weight")]
    [Min(0f)] public float baseWeight = 1f;    // relative weight vs. other types

    [Header("Distance Band (normalized 0–1 along track)")]
    [Range(0f, 1f)] public float startAtNormalizedDist = 0f;
    [Range(0f, 1f)] public float fullWeightNormalizedDist = 0.2f;
    [Range(0f, 1f)] public float stopAtNormalizedDist = 1f;

    [Header("Per-Type Placement Tweaks (optional)")]
    [Tooltip("Moves this type's parent this many meters up from the road hit. Negative sinks it and locks that parent so it cannot fall or be shoved through the mesh.")]
    [FormerlySerializedAs("extraHeightOffset")]
    public float extraGroundPadding = 0f;
    public float extraLateralPadding = 0f;     // shrink usable width if needed
}

/// <summary>
/// Streams obstacles along the procedural track.
/// Works similarly to TrackCoinSpawner but uses lower spawn frequency and avoids pattern spawning.
/// </summary>
public class TrackObstacleSpawner : MonoBehaviour, ITrackSpawnQueueSource
{
    [Header("References")]
    [SerializeField] private ProceduralTrackGenerator trackGenerator;
    [SerializeField] private Transform playerTransform;
    [SerializeField] private Transform obstacleParent;

    [Header("Spawn Mode")]
    [Tooltip("If true, fills the whole track with obstacles once in InitializeForRun.")]
    [SerializeField] private bool preSpawnOnInitialize = true;

    [Tooltip("If true, will continue spawning ahead while you drive. Turn OFF if you hate seeing pop-in.")]
    [SerializeField] private bool streamSpawnDuringRun = false;

    [Tooltip("When the spawn queue controls this spawner, keep filling slots ahead of the player (baseline props). " +
             "Without this, only the initial pre-spawn window is used and later spawns wait for the queue.")]
    [SerializeField] private bool streamWhileQueueControlled = true;

    [Header("Obstacle Types")]
    [SerializeField] private List<ObstacleType> obstacleTypes = new List<ObstacleType>();

    [Header("Path Sampling")]
    [SerializeField] private bool useSmoothing = true;
    [SerializeField, Min(1)] private int smoothingSubdivisionsPerSegment = 6;

    [Header("Spawn Settings")]
    [Tooltip("Obstacle spacing in meters. X = at track start, Y = at track end (lower Y = denser later).")]
    [SerializeField] private Vector2 obstacleSpacingByProgress = new Vector2(40f, 18f);

    [SerializeField] private int maxActiveObstacles = 20;

    [Tooltip("Minimum distance in front of the player where new obstacles are allowed to appear.")]
    [SerializeField] private float minSpawnDistanceAhead = 60f;

    [Tooltip("Maximum distance in front of the player we bother filling with obstacles.")]
    [SerializeField] private float maxSpawnDistanceAhead = 280f;


    [Header("Initial Pre-Spawn")]
    [Tooltip("How far ahead (from start) we pre-fill obstacles before the run begins.")]
    [SerializeField] private float initialPreSpawnDistance = 200f;

    [Tooltip("Do not spawn any behind the player. Also used as a fallback; the void-wall death plane culls sooner once armed.")]
    [SerializeField] private float despawnBehindDistance = 10f;

    [Header("Randomization")]
    [SerializeField] private float distanceJitter = 12f;
    [Tooltip("Chance to fill a spawn slot (0–1). X = at track start, Y = at track end.")]
    [SerializeField] private Vector2 spawnChanceByProgress = new Vector2(0.18f, 0.45f);

    [Tooltip("Once a side shooter is allowed by its distance band, force one if the track has gone this far without one. Stops them losing every roll to trees and rocks.")]
    [SerializeField, Min(40f)] private float sideShooterMaxGapMeters = 170f;

    [SerializeField, Range(0f, 1f)] private float lateralFraction = 0.6f;
    [SerializeField] private float edgeInnerMargin = 0.5f;

    [Header("Tree Scale")]
    [Tooltip("Uniform scale applied to spawned track trees relative to the tree prefab. 1 = prefab size.")]
    [SerializeField, Min(0.05f)] private float treeSpawnScale = 0.7f;
                 
    [Header("Spawn Stabilization")]
    [SerializeField] private bool stabilizeRigidbodiesOnSpawn = true;
    [SerializeField, Min(0f)] private float spawnKinematicDuration = 2.0f;
    [SerializeField] private bool disableGravityWhileKinematic = true;

    [Header("Raycast")]
    [SerializeField] private LayerMask roadLayer;
    [SerializeField] private float raycastStartHeight = 50f;
    [SerializeField] private float raycastDownDistance = 80f;

    [Header("Timing")]
    [SerializeField] private float updateInterval = 0.5f;

    [Header("Debug")]
    [SerializeField] private bool verboseDebug = false;

    // ------------------------------------------------------------------------
    // Per-trial config (TrialConfig). ApplyConfig copies a trial's ObstacleSettings
    // into these fields (call BEFORE InitializeForRun). CaptureConfig snapshots the
    // current values into a settings object (used by the editor baker).
    // ------------------------------------------------------------------------
    public void ApplyConfig(TrialConfig.ObstacleSettings s)
    {
        if (s == null || !s.overrideObstacles) return;

        preSpawnOnInitialize = s.preSpawnOnInitialize;
        streamSpawnDuringRun = s.streamSpawnDuringRun;
        streamWhileQueueControlled = s.streamWhileQueueControlled;

        obstacleTypes = s.obstacleTypes != null ? new List<ObstacleType>(s.obstacleTypes) : new List<ObstacleType>();

        useSmoothing = s.useSmoothing;
        smoothingSubdivisionsPerSegment = s.smoothingSubdivisionsPerSegment;

        obstacleSpacingByProgress = s.obstacleSpacingByProgress;
        maxActiveObstacles = s.maxActiveObstacles;
        minSpawnDistanceAhead = s.minSpawnDistanceAhead;
        maxSpawnDistanceAhead = s.maxSpawnDistanceAhead;

        initialPreSpawnDistance = s.initialPreSpawnDistance;
        despawnBehindDistance = s.despawnBehindDistance;

        distanceJitter = s.distanceJitter;
        spawnChanceByProgress = s.spawnChanceByProgress;
        lateralFraction = s.lateralFraction;
        edgeInnerMargin = s.edgeInnerMargin;
        treeSpawnScale = s.treeSpawnScale;

        stabilizeRigidbodiesOnSpawn = s.stabilizeRigidbodiesOnSpawn;
        spawnKinematicDuration = s.spawnKinematicDuration;
        disableGravityWhileKinematic = s.disableGravityWhileKinematic;

        roadLayer = s.roadLayer;
        raycastStartHeight = s.raycastStartHeight;
        raycastDownDistance = s.raycastDownDistance;

        updateInterval = s.updateInterval;
        verboseDebug = s.verboseDebug;
    }

    public TrialConfig.ObstacleSettings CaptureConfig()
    {
        return new TrialConfig.ObstacleSettings
        {
            overrideObstacles = true,
            preSpawnOnInitialize = preSpawnOnInitialize,
            streamSpawnDuringRun = streamSpawnDuringRun,
            streamWhileQueueControlled = streamWhileQueueControlled,
            obstacleTypes = obstacleTypes != null ? new List<ObstacleType>(obstacleTypes) : new List<ObstacleType>(),
            useSmoothing = useSmoothing,
            smoothingSubdivisionsPerSegment = smoothingSubdivisionsPerSegment,
            obstacleSpacingByProgress = obstacleSpacingByProgress,
            maxActiveObstacles = maxActiveObstacles,
            minSpawnDistanceAhead = minSpawnDistanceAhead,
            maxSpawnDistanceAhead = maxSpawnDistanceAhead,
            initialPreSpawnDistance = initialPreSpawnDistance,
            despawnBehindDistance = despawnBehindDistance,
            distanceJitter = distanceJitter,
            spawnChanceByProgress = spawnChanceByProgress,
            lateralFraction = lateralFraction,
            edgeInnerMargin = edgeInnerMargin,
            treeSpawnScale = treeSpawnScale,
            stabilizeRigidbodiesOnSpawn = stabilizeRigidbodiesOnSpawn,
            spawnKinematicDuration = spawnKinematicDuration,
            disableGravityWhileKinematic = disableGravityWhileKinematic,
            roadLayer = roadLayer,
            raycastStartHeight = raycastStartHeight,
            raycastDownDistance = raycastDownDistance,
            obstacleHeightOffset = 0f,
            updateInterval = updateInterval,
            verboseDebug = verboseDebug,
        };
    }


    private List<Vector3> _path = new();
    private float[] _cumLengths;
    private float _totalLength;

    private Dictionary<int, GameObject> _obstaclesBySlot = new();
    private readonly Dictionary<int, int> _surfaceReservationBySlot = new();
    private int _maxSlotIndex;
    /// <summary>Fine slot grid step (meters). Uses the denser end of the spacing range.</summary>
    private float _slotStep = 12f;
    private float _updateTimer;
    private int _lastClosestIdx = 0;
    private List<int> _toRemove = new();
    private readonly TrackSpawnQueuePendingState _queueState = new();
    private readonly TrackSpawnQueueLastSpawn _queueLastSpawn = new();
    private float _lastSideShooterAlong = -10000f;

    private float GetEffectiveSpacing(float distAlongTrack)
    {
        float norm = TrackProgressRange.NormalizedDistance(distAlongTrack, _totalLength);
        return Mathf.Max(1f, TrackProgressRange.Lerp(obstacleSpacingByProgress, norm));
    }

    private float GetSpawnChance(float distAlongTrack)
    {
        float norm = TrackProgressRange.NormalizedDistance(distAlongTrack, _totalLength);
        return TrackProgressRange.Lerp01(spawnChanceByProgress, norm);
    }

    /// <summary>True if no existing obstacle is closer than <paramref name="requiredSpacing"/> along the track.</summary>
    private bool HasEnoughSpacingFromNeighbors(float dist, float requiredSpacing)
    {
        if (requiredSpacing <= 0.01f) return true;

        foreach (var kvp in _obstaclesBySlot)
        {
            float otherDist = kvp.Key * _slotStep;
            if (Mathf.Abs(otherDist - dist) < requiredSpacing)
                return false;
        }

        return true;
    }

    private void Update()
    {
        if (_path.Count < 2 || playerTransform == null || !HasAnyValidObstacleType())
            return;

        float playerDist = GetPlayerDistance();
        DespawnBehindObstacles(playerDist);

        if (_queueState.IsControlled)
        {
            _updateTimer += Time.deltaTime;
            if (_updateTimer >= updateInterval)
            {
                _updateTimer = 0f;

                if (streamSpawnDuringRun || streamWhileQueueControlled)
                    StreamObstacles();

                _queueState.TrySubmit(this);
            }

            return;
        }

        if (!streamSpawnDuringRun)
            return;

        _updateTimer += Time.deltaTime;
        if (_updateTimer < updateInterval) return;
        _updateTimer = 0f;
        StreamObstacles();
    }


    private void RebuildPath()
    {
        _path.Clear();
        _cumLengths = null;
        _totalLength = 0f;
        _lastClosestIdx = 0;

        if (trackGenerator == null) return;
        TrackPathSampling.RebuildPathFromRoadCenterline(trackGenerator, _path, ref _cumLengths, out _totalLength);
    }

    private void SetupSlots()
    {
        _obstaclesBySlot.Clear();
        _slotStep = Mathf.Max(1f, Mathf.Min(obstacleSpacingByProgress.x, obstacleSpacingByProgress.y));
        _maxSlotIndex = Mathf.FloorToInt(_totalLength / _slotStep);
    }

    private void StreamObstacles()
    {
        if (_totalLength <= 0f || _maxSlotIndex <= 0)
            return;

        float playerDist = GetPlayerDistance();

        float spawnStartDist = Mathf.Clamp(playerDist + minSpawnDistanceAhead, 0f, _totalLength);
        float spawnEndDist = Mathf.Clamp(playerDist + maxSpawnDistanceAhead, 0f, _totalLength);

        int startSlot = Mathf.Clamp(Mathf.FloorToInt(spawnStartDist / _slotStep), 0, _maxSlotIndex);
        int endSlot = Mathf.Clamp(Mathf.FloorToInt(spawnEndDist / _slotStep), 0, _maxSlotIndex);


        // ---------------------------
        // 1) OPTIONAL: spawn ahead
        // ---------------------------
        for (int slot = startSlot; slot <= endSlot; slot++)
        {
            if (_obstaclesBySlot.ContainsKey(slot))
                continue;

            if (_obstaclesBySlot.Count >= maxActiveObstacles)
                break;

            float dist = slot * _slotStep;

            // Just in case, enforce min distance again
            if (dist < playerDist + minSpawnDistanceAhead)
                continue;

            float requiredSpacing = GetEffectiveSpacing(dist);
            if (!HasEnoughSpacingFromNeighbors(dist, requiredSpacing))
                continue;

            float effectiveChance = GetSpawnChance(dist);
            if (effectiveChance <= 0f)
                continue;

            if (Random.value > effectiveChance)
                continue;

            TrySpawnObstacleAtDistance(slot, dist);
        }

        // Behind-player / void-wall despawn runs every Update.
    }

    private void DespawnBehindObstacles(float playerDist)
    {
        _toRemove.Clear();
        float despawnBefore = VoidWallWorldCull.DespawnBeforeAlong(playerDist, despawnBehindDistance);
        foreach (var kvp in _obstaclesBySlot)
        {
            float dist = kvp.Key * _slotStep;
            if (kvp.Value != null && VoidWallWorldCull.HasWorldPassedDeathPoint(kvp.Value.transform.position))
            {
                _toRemove.Add(kvp.Key);
                continue;
            }
            if (dist < despawnBefore)
                _toRemove.Add(kvp.Key);
        }

        for (int i = 0; i < _toRemove.Count; i++)
        {
            int slot = _toRemove[i];
            if (_obstaclesBySlot.TryGetValue(slot, out var obj) && obj != null)
                Destroy(obj);

            if (_surfaceReservationBySlot.TryGetValue(slot, out int reservationId))
            {
                TrackSurfaceSpawnRegistry.Unregister(reservationId);
                _surfaceReservationBySlot.Remove(slot);
            }

            _obstaclesBySlot.Remove(slot);
        }
    }

    private bool TrySpawnOneAhead()
    {
        if (_totalLength <= 0f || _maxSlotIndex <= 0)
            return false;

        float playerDist = GetPlayerDistance();
        float spawnStartDist = Mathf.Clamp(playerDist + minSpawnDistanceAhead, 0f, _totalLength);
        float spawnEndDist = Mathf.Clamp(playerDist + maxSpawnDistanceAhead, 0f, _totalLength);

        int startSlot = Mathf.Clamp(Mathf.FloorToInt(spawnStartDist / _slotStep), 0, _maxSlotIndex);
        int endSlot = Mathf.Clamp(Mathf.FloorToInt(spawnEndDist / _slotStep), 0, _maxSlotIndex);

        for (int slot = startSlot; slot <= endSlot; slot++)
        {
            if (_obstaclesBySlot.ContainsKey(slot))
                continue;

            if (_obstaclesBySlot.Count >= maxActiveObstacles)
                break;

            float dist = slot * _slotStep;
            if (dist < playerDist + minSpawnDistanceAhead)
                continue;

            float requiredSpacing = GetEffectiveSpacing(dist);
            if (!HasEnoughSpacingFromNeighbors(dist, requiredSpacing))
                continue;

            float effectiveChance = GetSpawnChance(dist);
            if (effectiveChance <= 0f)
                continue;

            if (Random.value > effectiveChance)
                continue;

            int before = _obstaclesBySlot.Count;
            TrySpawnObstacleAtDistance(slot, dist);
            if (_obstaclesBySlot.Count > before)
                return true;
        }

        return false;
    }


    private bool HasAnyValidObstacleType()
    {
        if (obstacleTypes == null || obstacleTypes.Count == 0)
            return false;

        for (int i = 0; i < obstacleTypes.Count; i++)
        {
            if (obstacleTypes[i] != null && obstacleTypes[i].prefab != null && obstacleTypes[i].baseWeight > 0f)
                return true;
        }

        return false;
    }

    private float GetPlayerDistance()
    {
        Vector3 p = playerTransform.position;
        float best = float.MaxValue;
        for (int i = 0; i < _path.Count - 1; i++)
        {
            Vector3 a = _path[i], b = _path[i + 1];
            float t = Mathf.Clamp01(Vector3.Dot(p - a, (b - a)) / (b - a).sqrMagnitude);
            Vector3 proj = Vector3.Lerp(a, b, t);
            float d = (p - proj).sqrMagnitude;
            if (d < best) { _lastClosestIdx = i; best = d; }
        }
        float segLen = Vector3.Distance(_path[_lastClosestIdx], _path[_lastClosestIdx + 1]);
        float prog = Mathf.Clamp01(Vector3.Dot(p - _path[_lastClosestIdx], (_path[_lastClosestIdx + 1] - _path[_lastClosestIdx])) / Mathf.Pow(segLen, 2));
        return _cumLengths[_lastClosestIdx] + prog * segLen;
    }

    private void TrySpawnObstacleAtDistance(int slot, float baseDist)
    {
        float jitter = Random.Range(-distanceJitter, distanceJitter);
        float sampleDist = Mathf.Clamp(baseDist + jitter, 0f, _totalLength);

        ObstacleType chosenType = GetChosenTypeForDistance(sampleDist);
        ObstacleType shooterType = FindEligibleSideShooter(sampleDist);
        bool forceShooter = shooterType != null
            && sampleDist - _lastSideShooterAlong >= sideShooterMaxGapMeters;
        if (forceShooter)
            chosenType = shooterType;

        GameObject chosenPrefab = chosenType != null ? chosenType.prefab : null;
        if (chosenPrefab == null)
            return;

        if (TrackSurfaceSpawnUtil.TryGetBoostAlongTrackSpan(chosenPrefab, sampleDist, out float reservedStart, out float reservedEnd) &&
            TrackSurfaceSpawnRegistry.Overlaps(reservedStart, reservedEnd))
        {
            if (verboseDebug)
                Debug.Log($"[TrackObstacleSpawner] Skipped {chosenPrefab.name} at {sampleDist:F1}m (overlaps ice/boost/ramp).");
            return;
        }

        SampleAlongPath(sampleDist, out var pos, out var forward);

        if (forward.sqrMagnitude < 0.0001f)
            forward = Vector3.forward;

        float halfWidth = trackGenerator.RoadWidth * 0.5f;
        float usable = (halfWidth * lateralFraction) - edgeInnerMargin;
        if (usable <= 0f)
            usable = halfWidth * 0.5f;

        Vector3 flatForward = forward;
        flatForward.y = 0f;
        if (flatForward.sqrMagnitude < 0.0001f)
            flatForward = Vector3.forward;
        flatForward.Normalize();

        Vector3 right = Vector3.Cross(Vector3.up, flatForward);

        float extraPad = chosenType != null ? chosenType.extraLateralPadding : 0f;
        float clampedUsable = usable;
        if (extraPad != 0f)
            clampedUsable = Mathf.Max(0f, usable - Mathf.Abs(extraPad));

        float finalLateral = Random.Range(-clampedUsable, clampedUsable);
        bool isSideShooter = chosenPrefab.GetComponentInChildren<TrackSideShooterObstacle>(true) != null;
        if (isSideShooter && clampedUsable > 0.01f)
            finalLateral = (Random.value < 0.5f ? -1f : 1f) * clampedUsable;

        Vector3 xz = pos + right * finalLateral;
        LayerMask groundMask = SpawnGroundMask();
        if (!SpawnUtils.TryRaycastDownFromHigh(xz, groundMask, raycastStartHeight, raycastDownDistance, out RaycastHit hit))
        {
            // A forced roadside turret must not block the slot if the edge ray misses.
            if (!forceShooter)
                return;

            chosenType = GetChosenTypeForDistance(sampleDist);
            if (chosenType == null || chosenType == shooterType || chosenType.prefab == null)
                return;
            chosenPrefab = chosenType.prefab;
            forceShooter = false;
            isSideShooter = false;
            finalLateral = Random.Range(-clampedUsable, clampedUsable);
            xz = pos + right * finalLateral;
            if (!SpawnUtils.TryRaycastDownFromHigh(xz, groundMask, raycastStartHeight, raycastDownDistance, out hit))
                return;
        }

        float typePadding = chosenType != null ? chosenType.extraGroundPadding : 0f;
        Quaternion rot = Quaternion.LookRotation(flatForward, Vector3.up);
        if (ShouldRandomizeYaw(chosenType))
            rot *= Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
        Transform parent = obstacleParent ? obstacleParent : transform;
        Vector3 spawnPos = hit.point + Vector3.up * typePadding;

        GameObject obstacle = Instantiate(chosenPrefab, spawnPos, rot, parent);
        obstacle.transform.position = spawnPos;
        ApplyTreeSpawnScale(chosenType, obstacle, chosenPrefab);
        if (typePadding < 0f && !ManagesOwnPhysics(obstacle))
            SpawnUtils.LockEmbeddedInTerrain(obstacle);
        else
            StabilizeObstacleRigidbodies(obstacle);

        var shuttle = obstacle.GetComponentInChildren<ShuttleTrackObstacle>(true);
        if (shuttle != null && trackGenerator != null)
            shuttle.SetGenerator(trackGenerator);

        var shooter = obstacle.GetComponentInChildren<TrackSideShooterObstacle>(true);
        if (shooter != null)
        {
            _lastSideShooterAlong = sampleDist;
            if (trackGenerator != null)
                shooter.SetGenerator(trackGenerator);
            if (playerTransform != null)
                shooter.SetPlayer(playerTransform);
        }

        _obstaclesBySlot[slot] = obstacle;
        _queueLastSpawn.Record(obstacle.transform.position, chosenPrefab.name);

        if (TrackSurfaceSpawnUtil.TryGetBoostAlongTrackSpan(chosenPrefab, sampleDist, out reservedStart, out reservedEnd))
            _surfaceReservationBySlot[slot] = TrackSurfaceSpawnRegistry.Register(reservedStart, reservedEnd);
    }

    private static bool ShouldRandomizeYaw(ObstacleType type)
    {
        if (type == null || string.IsNullOrEmpty(type.id))
            return false;

        string id = type.id.Trim();
        return id.Equals("Rock", System.StringComparison.OrdinalIgnoreCase)
            || id.Equals("Boulder", System.StringComparison.OrdinalIgnoreCase)
            || id.Equals("Tree", System.StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyTreeSpawnScale(ObstacleType type, GameObject obstacle, GameObject prefab)
    {
        if (obstacle == null || !IsTreeObstacle(type, obstacle))
            return;

        Vector3 baseScale = prefab != null ? prefab.transform.localScale : Vector3.one;
        obstacle.transform.localScale = baseScale * Mathf.Max(0.05f, treeSpawnScale);
    }

    private static bool IsTreeObstacle(ObstacleType type, GameObject obstacle)
    {
        if (type != null && !string.IsNullOrEmpty(type.id)
            && type.id.Trim().Equals("Tree", System.StringComparison.OrdinalIgnoreCase))
            return true;

        var racing = obstacle != null ? obstacle.GetComponentInChildren<RacingObstacle>(true) : null;
        return racing != null && racing.Type == ObstacleTyping.Tree;
    }

    public void SetPlayerTransform(Transform player)
    {
        playerTransform = player;
    }

    private void SampleAlongPath(float dist, out Vector3 pos, out Vector3 fwd)
    {
        TrackPathSampling.SampleAlongPath(_path, _cumLengths, _totalLength, dist, out pos, out fwd);
    }

    private void ClearObstacles()
    {
        foreach (var o in _obstaclesBySlot.Values) if (o) Destroy(o);
        _obstaclesBySlot.Clear();
        _surfaceReservationBySlot.Clear();
    }

    private ObstacleType GetChosenTypeForDistance(float distanceAlongTrack)
    {
        if (obstacleTypes == null || obstacleTypes.Count == 0 || _totalLength <= 0f)
            return null;

        float norm = Mathf.Clamp01(distanceAlongTrack / _totalLength);

        float totalWeight = 0f;
        float[] weights = new float[obstacleTypes.Count];

        for (int i = 0; i < obstacleTypes.Count; i++)
        {
            ObstacleType t = obstacleTypes[i];
            if (t == null || t.prefab == null || t.baseWeight <= 0f)
            {
                weights[i] = 0f;
                continue;
            }

            float w = GetWeightForType(t, norm);
            weights[i] = w;
            totalWeight += w;
        }

        if (totalWeight <= 0f)
            return null;

        float rand = Random.value * totalWeight;
        float accum = 0f;

        for (int i = 0; i < weights.Length; i++)
        {
            accum += weights[i];
            if (rand <= accum)
                return obstacleTypes[i];
        }

        // Fallback
        return obstacleTypes[obstacleTypes.Count - 1];
    }

    private GameObject ChooseObstaclePrefab(float distanceAlongTrack)
    {
        ObstacleType t = GetChosenTypeForDistance(distanceAlongTrack);
        return t != null ? t.prefab : null;
    }

    private float GetWeightForType(ObstacleType t, float normDist)
    {
        // Normalize band ordering just in case
        float start = Mathf.Clamp01(Mathf.Min(t.startAtNormalizedDist, t.fullWeightNormalizedDist));
        float full = Mathf.Clamp01(Mathf.Max(t.startAtNormalizedDist, t.fullWeightNormalizedDist));
        float stop = Mathf.Clamp01(Mathf.Max(full, t.stopAtNormalizedDist));

        if (normDist < start || normDist > stop)
            return 0f;

        float factor;

        if (normDist < full)
        {
            // Ramp from 0->1 between start and full
            factor = Mathf.InverseLerp(start, full, normDist);
        }
        else
        {
            // Hold at full weight until stop
            factor = 1f;
        }

        return t.baseWeight * factor;
    }

    private LayerMask SpawnGroundMask()
    {
        int mask = roadLayer.value | LayerMask.GetMask("Road", "RoadSurface");
        return mask;
    }

    /// <summary>Side-shooter type whose distance band currently has weight, if one is configured.</summary>
    private ObstacleType FindEligibleSideShooter(float distanceAlongTrack)
    {
        if (obstacleTypes == null || _totalLength <= 0f)
            return null;

        float norm = Mathf.Clamp01(distanceAlongTrack / _totalLength);
        for (int i = 0; i < obstacleTypes.Count; i++)
        {
            ObstacleType t = obstacleTypes[i];
            if (t == null || t.prefab == null)
                continue;
            if (t.prefab.GetComponentInChildren<TrackSideShooterObstacle>(true) == null)
                continue;
            if (GetWeightForType(t, norm) <= 0f)
                continue;
            return t;
        }

        return null;
    }

    /// <summary>
    /// Fill a window [0 .. initialPreSpawnDistance] with obstacles once, before the run.
    /// This avoids visible pop-in at the very start of the game.
    /// </summary>
    private void PreSpawnInitialWindow()
    {
        if (_totalLength <= 0f || _maxSlotIndex <= 0)
            return;

        float preSpawnEnd = Mathf.Clamp(initialPreSpawnDistance, 0f, _totalLength);
        int endSlot = Mathf.FloorToInt(preSpawnEnd / _slotStep);

        for (int slot = 0; slot <= endSlot; slot++)
        {
            if (_obstaclesBySlot.ContainsKey(slot))
                continue;

            float dist = slot * _slotStep;

            float requiredSpacing = GetEffectiveSpacing(dist);
            if (!HasEnoughSpacingFromNeighbors(dist, requiredSpacing))
                continue;

            float effectiveChance = GetSpawnChance(dist);
            if (effectiveChance <= 0f) continue;
            if (Random.value > effectiveChance) continue;

            TrySpawnObstacleAtDistance(slot, dist);
        }

        if (verboseDebug)
            Debug.Log($"[TrackObstacleSpawner] PreSpawnInitialWindow spawned {_obstaclesBySlot.Count} obstacles up to {preSpawnEnd:0.0}m.");
    }

    /// <summary>
    /// Gently pushes the spawned obstacle out of the ground collider along the ground normal,
    /// using Physics.ComputePenetration. Ignores trigger colliders on the obstacle.
    /// </summary>
    private void ResolveGroundPenetration(GameObject obstacle, Collider groundCol, Vector3 groundNormal)
    {
        if (!obstacle || !groundCol) return;

        // Collect non-trigger colliders from the obstacle
        var cols = obstacle.GetComponentsInChildren<Collider>(true);
        List<Collider> solidCols = new List<Collider>(cols.Length);
        for (int i = 0; i < cols.Length; i++)
        {
            if (cols[i] && !cols[i].isTrigger) solidCols.Add(cols[i]);
        }
        if (solidCols.Count == 0) return;

        Transform root = obstacle.transform;
        const int maxIters = 4;
        const float minStep = 0.0005f;

        for (int iter = 0; iter < maxIters; iter++)
        {
            float maxPushAlongNormal = 0f;

            // Find the largest penetration depth projected onto the ground normal
            for (int i = 0; i < solidCols.Count; i++)
            {
                Collider c = solidCols[i];
                if (!c) continue;

                Vector3 sepDir = Vector3.zero;
                float sepDist = 0f;

                bool penetrating = Physics.ComputePenetration(
                    c, c.transform.position, c.transform.rotation,
                    groundCol, groundCol.transform.position, groundCol.transform.rotation,
                    out sepDir, out sepDist
                );

                if (!penetrating || sepDist <= 0f) continue;

                // Only push outward along ground normal
                float proj = Vector3.Dot(sepDir * sepDist, groundNormal);
                if (proj > maxPushAlongNormal)
                    maxPushAlongNormal = proj;
            }

            if (maxPushAlongNormal <= minStep)
                break; // good enough

            // Apply push
            root.position += groundNormal * maxPushAlongNormal;
            Physics.SyncTransforms();
        }

        // Tiny non-zero lift to avoid z-fighting / hard contacts
        root.position += groundNormal * 0.002f;
        Physics.SyncTransforms();
    }

    private static bool ManagesOwnPhysics(GameObject obstacle)
    {
        if (obstacle == null) return false;
        return obstacle.GetComponentInChildren<CrossTrackObstacle>(true) != null
            || obstacle.GetComponentInChildren<ShuttleTrackObstacle>(true) != null
            || obstacle.GetComponentInChildren<TrackSideShooterObstacle>(true) != null
            || obstacle.GetComponentInChildren<RollingLogAlongTrack>(true) != null
            || obstacle.GetComponentInChildren<NPCTrafficCar>(true) != null;
    }

    private void StabilizeObstacleRigidbodies(GameObject obstacle)
    {
        if (!stabilizeRigidbodiesOnSpawn || obstacle == null) return;

        // Don’t mess with obstacles that manage their own kinematic/dynamic state
        if (ManagesOwnPhysics(obstacle)) return;

        var rbs = obstacle.GetComponentsInChildren<Rigidbody>(true);
        if (rbs == null || rbs.Length == 0) return;

        for (int i = 0; i < rbs.Length; i++)
        {
            var rb = rbs[i];
            if (rb == null) continue;

            bool prevUseGravity = rb.useGravity;

            rb.isKinematic = true;
            if (disableGravityWhileKinematic) rb.useGravity = false;

            var racing = obstacle.GetComponentInChildren<RacingObstacle>(true);
            if (racing != null && racing.Type == ObstacleTyping.Tree)
                continue;

            if (!SpawnUtils.CanSafelySimulateAgainstTerrain(obstacle))
                continue;

            StartCoroutine(CoEnablePhysicsAfterDelay(rb, prevUseGravity, spawnKinematicDuration));
        }
    }

    private IEnumerator CoEnablePhysicsAfterDelay(Rigidbody rb, bool restoreGravity, float delay)
    {
        if (rb == null) yield break;

        // Use realtime so slowmo/timeScale doesn’t make this feel inconsistent
        float end = Time.realtimeSinceStartup + Mathf.Max(0f, delay);
        while (Time.realtimeSinceStartup < end)
        {
            if (rb == null) yield break;
            yield return null;
        }

        if (rb == null) yield break;

        rb.isKinematic = false;
        rb.useGravity = restoreGravity;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.WakeUp();
    }


    public void InitializeForRun(ProceduralTrackGenerator generator, Transform player)
    {
        if (!isActiveAndEnabled)
            return;

        trackGenerator = generator;
        playerTransform = player;

        if (trackGenerator == null || playerTransform == null)
        {
            Debug.LogError("[TrackObstacleSpawner] InitializeForRun missing refs. " +
                           $"trackGenerator={trackGenerator}, player={playerTransform}");
            return;
        }

        if (verboseDebug)
            Debug.Log("[TrackObstacleSpawner] InitializeForRun: rebuilding path + slots.");

        TrackSurfaceSpawnRegistry.Clear();
        RebuildPath();
        ClearObstacles();
        SetupSlots();
        _lastSideShooterAlong = -10000f;

        // 🔹 Pre-spawn a window ahead of the starting line so nothing pops in on countdown.
        PreSpawnInitialWindow();

        _updateTimer = 0f;
    }

    public string SpawnQueueLabel => "Track Obstacles";
    public bool IsSpawnQueueReady => _path.Count >= 2 && playerTransform != null && HasAnyValidObstacleType();
    public bool HasSpawnQueueCapacity => _obstaclesBySlot.Count < maxActiveObstacles;
    public bool HasPendingSpawnRequest => _queueState.HasPending;
    public bool TrySubmitSpawnRequest() => _queueState.TrySubmit(this);
    public bool TryExecutePendingSpawn() => _queueState.TryExecute(TrySpawnOneAhead);
    public bool TryConsumeLastSpawnReport(out TrackSpawnQueueSpawnReport report) => _queueLastSpawn.TryConsume(out report);
    public void CancelPendingSpawnRequest() => _queueState.Cancel();
    public void SetQueueControlledAutonomous(bool controlled, TrackSpawnerQueue owner = null) => _queueState.Bind(controlled, owner);
}
