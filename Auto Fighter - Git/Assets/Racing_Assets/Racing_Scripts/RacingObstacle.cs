using UnityEngine;
using DG.Tweening;

/// <summary>
/// Obstacle type for behaviour and logic. Rock = static/destructible tumble; Tree = topples on collision;
/// NpcCar = traffic (driven by NPCTrafficCar, no rock spawn rotation).
/// </summary>
public enum ObstacleTyping
{
    Rock,
    Tree,
    Cross,
    Shuttle,
    Bounce,
    SideShooter,
    NpcCar
}

[DisallowMultipleComponent]
public class RacingObstacle : MonoBehaviour, IDamageable, ITurretDamageable
{
    [Header("Obstacle Type")]
    [Tooltip("Rock: random spawn tumble. Tree: topples on impact. NpcCar: traffic (NPCTrafficCar). Others: specialised movers.")]
    [SerializeField] private ObstacleTyping obstacleType = ObstacleTyping.Rock;

    [Header("Obstacle Settings")]
    [SerializeField] private bool destructible = true;
    [SerializeField] private float maxHealth = 50f;
    [SerializeField] private float scaleOnHit = 1.07f;
    [SerializeField] private float scalePunchTime = 0.15f;
    [SerializeField] private GameObject destroyVFX;
    [SerializeField] private int rewardCurrency = 3;
    [Header("Tree Topple (ObstacleType.Tree only)")]
    [Tooltip("Minimum impact speed (m/s) to knock the tree down. Below this, the tree won't topple.")]
    [Min(0f)] public float treeToppleMinVelocity = 2f;
    [Tooltip("Impulse force = impactSpeed * this scale, then clamped to min/max. Higher = tree falls harder.")]
    [SerializeField, Min(0f)] private float treeToppleImpulseScale = 2f;
    [SerializeField, Min(0f)] private float treeToppleImpulseMin = 3f;
    [SerializeField, Min(0f)] private float treeToppleImpulseMax = 25f;
    [Tooltip("Height above pivot (meters) where the push force is applied. Higher = more rotation, less slide.")]
    [SerializeField, Min(0.1f)] private float treeToppleForceHeight = 2f;

    [Header("Impact comic (Crash popup — WHAM / KAPOW)")]
    [SerializeField] private bool enableTreeToppleCrashPopup = true;
    [SerializeField, Min(0f)] private float treeToppleCrashPopupHeight = 1.2f;
    [Tooltip("When this prop hits another special mover / prop hard enough, spawn Crash text at the contact.")]
    [SerializeField] private bool enablePropClashCrashPopup = true;
    [SerializeField, Min(0f)] private float propClashPopupHeight = 1f;
    [SerializeField, Min(0f)] private float propClashMinRelativeSpeed = 2.5f;
    [SerializeField, Min(0f)] private float propClashPairCooldown = 0.2f;

    // NEW: Impact damage tuning
    [Header("Forcefield Impact Damage")]
    [Tooltip("Base velocity threshold to qualify as a damaging impact (m/s). Skill chain scales this.")]
    [SerializeField] private float baseImpactVelocityThreshold = 8f;
    [Tooltip("Cooldown (seconds) to avoid repeated damage from sustained contact with the same obstacle.")]
    [SerializeField] private float impactDamageCooldown = 0.25f;

    private float _currentHealth;

    // Track if destroyed by turret to skip coin reward
    private bool _destroyedByTurret = false;

    // Cooldown store per other obstacle
    private System.Collections.Generic.Dictionary<int, float> _lastImpactDamageTime = new System.Collections.Generic.Dictionary<int, float>();

    private bool _treeToppled;
    private bool _softCrashConsumed;
    private Coroutine _bounceBraceRoutine;

    public ObstacleTyping Type => obstacleType;
    public bool IsTreeToppled => _treeToppled;
    public bool SoftCrashConsumed => _softCrashConsumed;

    /// <summary>
    /// The fuel-focus hop owns this prop. Health damage must not delete it mid-air.
    /// </summary>
    public void SuppressDestroyForSoftCrash()
    {
        _softCrashConsumed = true;
    } 

    private void Awake()
    {
        _currentHealth = maxHealth;
    }

    /// <summary>
    /// Legacy damage interface - used by non-turret sources (forcefield, etc).
    /// Awards COINS when destroyed.
    /// </summary>
    public void ApplyDamage(float amount)
    {
        if (obstacleType == ObstacleTyping.Tree)
        {
            if (!_treeToppled)
                TryBeginTreeFall(transform.forward, treeToppleMinVelocity + 0.05f, null);
            return;
        }

        if (_softCrashConsumed || !destructible)
            return;

        _currentHealth -= amount;
        transform.DOPunchScale(Vector3.one * scaleOnHit, scalePunchTime);

        if (_currentHealth <= 0f)
        {
            _destroyedByTurret = false;
            HandleDestroyed();
        }
    }

    /// <summary>
    /// Turret damage interface - used by RacingBullet.
    /// Does NOT award coins (bullet handles sprocket rewards).
    /// </summary>
    public bool ApplyTurretDamage(float amount, out int sprocketReward)
    {
        sprocketReward = rewardCurrency; // Use same value as coin reward

        if (obstacleType == ObstacleTyping.Tree)
        {
            if (!_treeToppled)
                TryBeginTreeFall(transform.forward, treeToppleMinVelocity + 0.05f, null);
            return false;
        }

        if (!destructible)
        {
            return false;
        }

        _currentHealth -= amount;
        transform.DOPunchScale(Vector3.one * scaleOnHit, scalePunchTime);

        if (_currentHealth <= 0f)
        {
            _destroyedByTurret = true;
            HandleDestroyed();
            return true; // Was killed
        }

        return false; // Survived
    }

    private void HandleDestroyed()
    {
        if (destroyVFX)
            Instantiate(destroyVFX, transform.position, destroyVFX.transform.rotation);

        // Only award coins if NOT destroyed by turret
        // (turret kills award sprockets via RacingBullet)
        if (!_destroyedByTurret)
        {
            if (GameManager_Racing.Instance != null)
                GameManager_Racing.Instance.RegisterObstacleReward(rewardCurrency);
        }

        Destroy(gameObject);
    }

    /// <summary>
    /// Fuel-focus hit on a tree: play the planted fall instead of the hop.
    /// The car is knocked back by the caller. This does not turn collisions off.
    /// </summary>
    public void ToppleFromCarSoftCrash(Vector3 planarDir, float impactSpeed)
    {
        if (obstacleType != ObstacleTyping.Tree || _softCrashConsumed || _treeToppled)
            return;

        _softCrashConsumed = true;

        CarController car = GameManager_Racing.Instance != null ? GameManager_Racing.Instance.ActiveCar : null;
        Collider hitter = null;
        if (car != null)
        {
            Collider[] carCols = car.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < carCols.Length; i++)
            {
                if (carCols[i] != null && !carCols[i].isTrigger)
                {
                    hitter = carCols[i];
                    break;
                }
            }
        }

        float speed = Mathf.Max(impactSpeed, treeToppleMinVelocity + 0.05f);
        TryBeginTreeFall(planarDir, speed, hitter);
    }

    /// <summary>
    /// One trunk bounce. Collisions drop only for that shove, then the trunk can hit again.
    /// </summary>
    public void BraceFallingTrunkHit(CarController car, float seconds)
    {
        _softCrashConsumed = true;
        if (car == null)
            return;

        if (_bounceBraceRoutine != null)
            StopCoroutine(_bounceBraceRoutine);
        _bounceBraceRoutine = StartCoroutine(BraceFallingTrunkRoutine(car, seconds));
    }

    public bool OverlapsCar(CarController car)
    {
        if (car == null)
            return false;

        Collider[] treeCols = GetComponentsInChildren<Collider>();
        Collider[] carCols = car.GetComponentsInChildren<Collider>();
        for (int i = 0; i < treeCols.Length; i++)
        {
            Collider treeCol = treeCols[i];
            if (treeCol == null || !treeCol.enabled || treeCol.isTrigger)
                continue;
            for (int j = 0; j < carCols.Length; j++)
            {
                Collider carCol = carCols[j];
                if (carCol == null || !carCol.enabled || carCol.isTrigger)
                    continue;
                if (Physics.ComputePenetration(
                        treeCol, treeCol.transform.position, treeCol.transform.rotation,
                        carCol, carCol.transform.position, carCol.transform.rotation,
                        out _, out float distance) && distance > 0.001f)
                    return true;
            }
        }

        return false;
    }

    System.Collections.IEnumerator BraceFallingTrunkRoutine(CarController car, float seconds)
    {
        Collider[] treeCols = GetComponentsInChildren<Collider>(true);
        Collider[] carCols = car != null ? car.GetComponentsInChildren<Collider>(true) : null;
        SetIgnorePairs(treeCols, carCols, true);
        yield return new WaitForSeconds(Mathf.Max(0.05f, seconds));
        SetIgnorePairs(treeCols, carCols, false);
        _bounceBraceRoutine = null;
    }

    /// <summary>
    /// Fuel-focus hit: hop the prop along the car's travel. It explodes when it lands.
    /// Trees topple instead.
    /// </summary>
    public void LaunchFromCarSoftCrash(Vector3 planarDir, GameObject vfxOverride)
    {
        if (_softCrashConsumed)
            return;
        if (obstacleType == ObstacleTyping.Tree)
        {
            ToppleFromCarSoftCrash(planarDir, treeToppleMinVelocity + 8f);
            return;
        }

        _softCrashConsumed = true;
        _treeToppled = true;

        GameObject vfx = vfxOverride != null ? vfxOverride : destroyVFX;
        CarController car = GameManager_Racing.Instance != null ? GameManager_Racing.Instance.ActiveCar : null;
        SoftCrashHop.Begin(gameObject, planarDir, vfx, rewardCurrency, car);
    }

    /// <summary>
    /// Instant destroy for a live obstacle struck by a hopping prop.
    /// Colliders turn off now so nothing stays stuck against it until end of frame.
    /// </summary>
    public void DestroyFromCarSoftCrash(GameObject vfxOverride)
    {
        if (_softCrashConsumed)
            return;

        _softCrashConsumed = true;
        _treeToppled = true;

        Collider[] cols = GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < cols.Length; i++)
        {
            if (cols[i] != null)
                cols[i].enabled = false;
        }

        GameObject vfx = vfxOverride != null ? vfxOverride : destroyVFX;
        if (vfx != null)
        {
            GameObject fx = Instantiate(vfx, transform.position, vfx.transform.rotation);
            Destroy(fx, 6f);
        }

        if (!_destroyedByTurret && GameManager_Racing.Instance != null)
            GameManager_Racing.Instance.RegisterObstacleReward(rewardCurrency);

        Destroy(gameObject);
    }

    static void SetIgnorePairs(Collider[] a, Collider[] b, bool ignore)
    {
        if (a == null || b == null)
            return;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] == null)
                continue;
            for (int j = 0; j < b.Length; j++)
            {
                if (b[j] == null || b[j] == a[i])
                    continue;
                Physics.IgnoreCollision(a[i], b[j], ignore);
            }
        }
    }

    /// <summary>
    /// Starts a planted kinematic fall away from the hit. Returns false if this is not a tree
    /// or it already fell / the hit was too soft.
    /// </summary>
    public bool TryBeginTreeFall(Vector3 planarFallDir, float impactSpeed, Collider hitter, bool fastFall = false)
    {
        if (obstacleType != ObstacleTyping.Tree || _treeToppled)
            return false;
        if (impactSpeed < treeToppleMinVelocity)
            return false;

        _treeToppled = true;

        var bounceBack = GetComponent<TrackObstacleBounceBack>();
        if (bounceBack != null)
            bounceBack.enabled = false;

        Vector3 fallDir = planarFallDir;
        fallDir.y = 0f;
        if (fallDir.sqrMagnitude < 0.01f)
            fallDir = transform.forward;
        fallDir.Normalize();

        var fall = GetComponent<TreeFallController>();
        if (fall == null)
            fall = gameObject.AddComponent<TreeFallController>();
        fall.enabled = true;
        fall.BeginFall(fallDir, impactSpeed, fastFall);

        Vector3 popupPos = transform.position + Vector3.up * (treeToppleForceHeight + treeToppleCrashPopupHeight);
        bool hitByRollingLog = hitter != null && hitter.GetComponentInParent<RollingLogAlongTrack>() != null;
        if (enableTreeToppleCrashPopup && RacingPopups.IsReady && !hitByRollingLog)
            RacingPopups.CrashWorld(popupPos);

        return true;
    }

    private void ToppleTree(Collision collision)
    {
        Vector3 fallDir = ResolveTreeFallDirFromCollision(collision);
        float impactSpeed = collision.relativeVelocity.magnitude;
        if (collision.rigidbody != null)
            impactSpeed = Mathf.Max(impactSpeed, collision.rigidbody.velocity.magnitude);

        TryBeginTreeFall(fallDir, impactSpeed, collision.collider);
        if (collision.collider != null)
            TreeHitReactions.ApplyHitterReaction(collision.collider, this, fallDir, transform.position, impactSpeed);
    }

    /// <summary>
    /// Fall away along the hitter's travel. Contact normals on a trunk are often sideways,
    /// and Collision.relativeVelocity can point the wrong way depending on which body reports it.
    /// </summary>
    private Vector3 ResolveTreeFallDirFromCollision(Collision collision)
    {
        Vector3 momentum = Vector3.zero;
        if (collision.rigidbody != null)
            momentum = collision.rigidbody.velocity;

        var car = collision.collider != null
            ? collision.collider.GetComponentInParent<CarController>()
            : null;
        if (car != null)
        {
            var carRb = car.GetComponent<Rigidbody>();
            if (carRb != null)
                momentum = carRb.velocity;
        }

        momentum.y = 0f;
        Vector3 away = transform.position;
        Transform other = collision.collider != null ? collision.collider.transform : collision.transform;
        if (other != null)
            away -= other.position;
        away.y = 0f;

        if (momentum.sqrMagnitude > 0.25f && away.sqrMagnitude > 0.0001f)
        {
            if (Vector3.Dot(momentum.normalized, away.normalized) >= 0.2f)
                return momentum;
            return away;
        }
        if (momentum.sqrMagnitude > 0.25f)
            return momentum;
        if (away.sqrMagnitude > 0.0001f)
            return away;

        return transform.forward;
    }

    // NEW: obstacle-on-obstacle impact damage when one was launched by the forcefield
    private void OnCollisionEnter(Collision collision)
    {
        // Tree: topple on collision if impact is strong enough.
        if (obstacleType == ObstacleTyping.Tree && !_treeToppled)
        {
            CarController hittingCar = collision.collider != null
                ? collision.collider.GetComponentInParent<CarController>()
                : null;
            if (hittingCar != null && hittingCar.FuelFocusSoftCrash)
                return;

            float impactSpeed = collision.relativeVelocity.magnitude;
            if (impactSpeed >= treeToppleMinVelocity)
                ToppleTree(collision);
            return;
        }

        var hitCol = collision.collider;
        if (hitCol != null &&
            hitCol.GetComponentInParent<CarController>() == null &&
            RacingObstacleCollisionPopups.IsObstacleBuddy(hitCol))
        {
            RacingObstacleCollisionPopups.TrySpawnObstacleClash(
                transform.root,
                hitCol.transform.root,
                collision,
                hitCol,
                collision.relativeVelocity.magnitude,
                propClashMinRelativeSpeed,
                propClashPopupHeight,
                propClashPairCooldown,
                enablePropClashCrashPopup);
        }

        var otherRb = collision.rigidbody;
        if (!otherRb) return;

        var myRb = GetComponentInParent<Rigidbody>();
        if (myRb == null) return;

        ForcefieldImpactDamageHelper.TryApply(
            collision,
            myRb,
            _lastImpactDamageTime,
            impactDamageCooldown,
            minRelativeSpeed: 0f);
    }
}