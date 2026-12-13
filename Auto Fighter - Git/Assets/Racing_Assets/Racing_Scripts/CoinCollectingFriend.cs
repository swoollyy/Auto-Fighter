using UnityEngine;

/// <summary>
/// Companion that fetches a coin and brings it back.
/// It prefers the furthest coin in range, and when two are the same distance it takes the one
/// off the car's center line so the driver can keep going straight.
/// </summary>
public class CoinCollectingFriend : MonoBehaviour
{
    private const float CarMaxSpeedMultiplier = 1.3f;
    private const float CatchupAfterSeconds = 3f;
    // Each second past the grace multiplies speed by this. 4s ≈ 2.8x, 6s ≈ 21x.
    private const float CatchupGrowthPerSecond = 2.75f;

    [Header("References")]
    [SerializeField] private CarController playerCar;
    [SerializeField] private Transform carryAnchor;

    [Header("Behavior")]
    [SerializeField, Min(0.1f)] private float collectionCooldown = 3f;
    [SerializeField, Min(0.1f)] private float searchRangeFromPlayer = 16f;
    [SerializeField, Min(0.1f)] private float fallbackMoveSpeed = 14f;
    [SerializeField, Min(0.01f)] private float grabDistance = 1.2f;
    [SerializeField, Min(0.01f)] private float deliverDistance = 2f;

    [Header("Idle Follow")]
    [Tooltip("If true and this object has a parent, idle returns to the exact local pose authored in the prefab.")]
    [SerializeField] private bool idleUsesInitialLocalPose = true;
    [SerializeField] private Vector3 idleOffset = new Vector3(1.5f, 1.2f, -2.5f);
    [SerializeField, Min(0.1f)] private float idleFollowLerp = 8f;

    private float _cooldownRemaining;
    private CoinPickup _targetCoin;
    private bool _returningWithCoin;
    private int _deliveryValueBonus;
    private Transform _initialParent;
    private Vector3 _initialLocalPosition;
    private Quaternion _initialLocalRotation;
    private bool _pendingImmediateRelaunch;
    private bool _collectionCooldownActive;
    private float _chaseSeconds;

    public void ResetCooldownNow()
    {
        // Avoid disrupting in-flight collection/return state; relaunch as soon as current cycle completes.
        if (_targetCoin != null || _returningWithCoin)
        {
            _pendingImmediateRelaunch = true;
            return;
        }

        _cooldownRemaining = 0f;
    }

    private void Awake()
    {
        if (carryAnchor == null) carryAnchor = transform;
        _cooldownRemaining = 0f;
        _initialParent = transform.parent;
        _initialLocalPosition = transform.localPosition;
        _initialLocalRotation = transform.localRotation;
    }

    private void Update()
    {
        EnsurePlayerCar();
        if (playerCar == null) return;

        if (_returningWithCoin)
        {
            UpdateReturn();
            return;
        }

        if (_targetCoin != null)
        {
            UpdateOutbound();
            return;
        }

        UpdateIdleFollow();

        _cooldownRemaining -= Time.deltaTime;
        if (_cooldownRemaining > 0f) return;
        _collectionCooldownActive = false;

        _targetCoin = FindFurthestCoinInRange(playerCar.transform, searchRangeFromPlayer);
        if (_targetCoin == null)
        {
            _collectionCooldownActive = false;
            _cooldownRemaining = 0.25f;
            return;
        }
    }

    private void UpdateOutbound()
    {
        if (_targetCoin == null || !_targetCoin.IsAvailableForCollection)
        {
            LoseCoinAndRecover();
            return;
        }

        Vector3 targetPos = _targetCoin.transform.position;
        _chaseSeconds += Time.deltaTime;
        MoveTowards(targetPos, _chaseSeconds);

        if (Vector3.Distance(transform.position, targetPos) <= grabDistance)
        {
            if (_targetCoin == null || !_targetCoin.IsAvailableForCollection)
            {
                LoseCoinAndRecover();
                return;
            }

            _targetCoin.SetCarriedState(true, carryAnchor);
            if (_targetCoin == null || !_targetCoin.IsCarried)
            {
                LoseCoinAndRecover();
                return;
            }

            _returningWithCoin = true;
            _chaseSeconds = 0f;
        }
    }

    private void UpdateReturn()
    {
        if (_targetCoin == null || !_targetCoin.IsCarried)
        {
            LoseCoinAndRecover();
            return;
        }

        Vector3 playerPos = playerCar.transform.position;
        _chaseSeconds += Time.deltaTime;
        MoveTowards(playerPos, _chaseSeconds);
        // Stick after the move so a fast return cannot leave the coin a frame behind.
        _targetCoin.SnapToCarryAnchor();

        if (_targetCoin == null || !_targetCoin.IsCarried)
        {
            LoseCoinAndRecover();
            return;
        }

        if (Vector3.Distance(transform.position, playerPos) <= deliverDistance)
        {
            _targetCoin.SetCarriedState(false, null);
            // TryCollect applies Raw Coin Value, Double Value, and this compadre's coin boost.
            _targetCoin.TryCollect(playerCar, _deliveryValueBonus);
            ClearTargetAndStartCooldown();
        }
    }

    /// <summary>
    /// The coin was collected or despawned. Do not fly home empty.
    /// Take another coin if one is in range, otherwise snap back to the shoulder.
    /// </summary>
    private void LoseCoinAndRecover()
    {
        _targetCoin = null;
        _returningWithCoin = false;
        _chaseSeconds = 0f;

        CoinPickup next = FindFurthestCoinInRange(playerCar.transform, searchRangeFromPlayer);
        if (next != null)
        {
            _targetCoin = next;
            return;
        }

        SnapToIdle();
        _collectionCooldownActive = false;
        _cooldownRemaining = 0.25f;
        _pendingImmediateRelaunch = false;
    }

    private void SnapToIdle()
    {
        if (idleUsesInitialLocalPose && transform.parent != null && transform.parent == _initialParent)
        {
            transform.localPosition = _initialLocalPosition;
            transform.localRotation = _initialLocalRotation;
            return;
        }

        if (playerCar != null)
            transform.position = playerCar.transform.TransformPoint(idleOffset);
    }

    private void UpdateIdleFollow()
    {
        float t = 1f - Mathf.Exp(-idleFollowLerp * Time.deltaTime);

        if (idleUsesInitialLocalPose && transform.parent != null && transform.parent == _initialParent)
        {
            transform.localPosition = Vector3.Lerp(transform.localPosition, _initialLocalPosition, t);
            transform.localRotation = Quaternion.Slerp(transform.localRotation, _initialLocalRotation, t);
            return;
        }

        Vector3 targetPos = playerCar.transform.TransformPoint(idleOffset);
        transform.position = Vector3.Lerp(transform.position, targetPos, t);
    }

    private void MoveTowards(Vector3 worldTarget, float chaseSeconds)
    {
        Vector3 dir = worldTarget - transform.position;
        float dist = dir.magnitude;
        if (dist <= 0.0001f) return;

        float runtimeMoveSpeed = GetRuntimeMoveSpeed(chaseSeconds);
        Vector3 step = dir / dist * runtimeMoveSpeed * Time.deltaTime;
        if (step.magnitude > dist) step = dir;
        transform.position += step;
    }

    private void OnDisable()
    {
        // Safety: if disabled while carrying a coin, release it so it doesn't stay "stuck carried".
        if (_targetCoin != null && _returningWithCoin)
            _targetCoin.SetCarriedState(false, null);

        _targetCoin = null;
        _returningWithCoin = false;
        _chaseSeconds = 0f;
    }

    private void ClearTargetAndStartCooldown()
    {
        _targetCoin = null;
        _returningWithCoin = false;
        _chaseSeconds = 0f;
        bool cooling = !_pendingImmediateRelaunch && collectionCooldown > 0f;
        _cooldownRemaining = cooling ? collectionCooldown : 0f;
        _collectionCooldownActive = cooling;
        _pendingImmediateRelaunch = false;
    }

    private CoinPickup FindFurthestCoinInRange(Transform car, float range)
    {
        if (car == null) return null;

        Vector3 origin = car.position;
        Vector3 right = car.right;
        right.y = 0f;
        if (right.sqrMagnitude < 1e-6f)
            right = Vector3.right;
        else
            right.Normalize();

        float rangeSq = range * range;
        // Coins within this many meters count as the same distance, so the side one wins.
        const float sameDistanceMeters = 1.35f;
        CoinPickup best = null;
        float bestDist = -1f;
        float bestLateral = -1f;

        var allCoins = FindObjectsOfType<CoinPickup>();
        for (int i = 0; i < allCoins.Length; i++)
        {
            var coin = allCoins[i];
            if (coin == null || !coin.IsAvailableForCollection) continue;

            Vector3 flat = coin.transform.position - origin;
            flat.y = 0f;
            float distSq = flat.sqrMagnitude;
            if (distSq > rangeSq) continue;

            float dist = Mathf.Sqrt(distSq);
            float lateral = Mathf.Abs(Vector3.Dot(flat, right));
            if (!IsBetterCoinTarget(dist, lateral, bestDist, bestLateral, sameDistanceMeters))
                continue;

            best = coin;
            bestDist = dist;
            bestLateral = lateral;
        }

        return best;
    }

    /// <summary>
    /// Furthest coin wins. Inside a small distance band, the one farther off the nose wins
    /// (car in the middle, one coin ahead and one to the left at the same distance → left).
    /// </summary>
    private static bool IsBetterCoinTarget(
        float dist,
        float lateral,
        float bestDist,
        float bestLateral,
        float sameDistanceMeters)
    {
        if (bestDist < 0f)
            return true;
        if (dist > bestDist + sameDistanceMeters)
            return true;
        if (bestDist > dist + sameDistanceMeters)
            return false;

        if (lateral > bestLateral + 0.35f)
            return true;
        if (bestLateral > lateral + 0.35f)
            return false;
        return dist > bestDist;
    }

    private void EnsurePlayerCar()
    {
        if (playerCar != null) return;

        var gm = GameManager_Racing.Instance;
        if (gm != null && gm.ActiveCar != null)
            playerCar = gm.ActiveCar;
    }

    private float GetRuntimeMoveSpeed(float chaseSeconds)
    {
        float speed = playerCar != null
            ? Mathf.Max(0.1f, playerCar.EffectiveMaxSpeed * CarMaxSpeedMultiplier)
            : Mathf.Max(0.1f, fallbackMoveSpeed);

        float late = chaseSeconds - CatchupAfterSeconds;
        if (late > 0f)
            speed *= Mathf.Pow(CatchupGrowthPerSecond, late);
        return speed;
    }

    public void ApplySkillStats(float collectionRange, float cooldownSeconds, int valueBonusPerCoin)
    {
        searchRangeFromPlayer = Mathf.Max(0.1f, collectionRange);
        collectionCooldown = Mathf.Max(0.05f, cooldownSeconds);
        _deliveryValueBonus = Mathf.Max(0, valueBonusPerCoin);
    }

    public void SetPlayerCar(CarController car)
    {
        if (car != null) playerCar = car;
    }

    public float AuthoredBaseCooldown => Mathf.Max(0.05f, collectionCooldown);
    public float CollectionCooldownRemaining =>
        isActiveAndEnabled && _collectionCooldownActive ? Mathf.Max(0f, _cooldownRemaining) : 0f;
    public float CollectionCooldownDuration => Mathf.Max(0.05f, collectionCooldown);
    public float AuthoredBaseRange => Mathf.Max(0.1f, searchRangeFromPlayer);
}
