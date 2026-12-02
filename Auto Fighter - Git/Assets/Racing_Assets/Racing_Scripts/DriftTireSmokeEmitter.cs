using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// World-space tire drift smoke. Particles are born at the tire contact and stay there
/// (they do not follow the car), then fade. Amount and throw follow how hard the player
/// is turning while drifting — a light steer is a haze, max turn is full smoke.
/// Direction swaps ease through zero with the live drift; they do not throw the new
/// way until the drift itself commits.
/// </summary>
[DisallowMultipleComponent]
public class DriftTireSmokeEmitter : MonoBehaviour
{
    [System.Serializable]
    private class WheelEmit
    {
        public Transform point;
        public bool rear = true;
        [HideInInspector] public Vector3 lastContact;
        [HideInInspector] public bool hasLast;
    }

    [Header("Sources")]
    [SerializeField] private WheelEmit[] wheels;
    [SerializeField] private LayerMask groundLayer;
    [SerializeField] private float rayLength = 2.2f;
    [SerializeField] private float contactOffset = 0.04f;

    [Header("When smoke can appear")]
    [SerializeField] private float minEmitIntensity = 0.05f;
    [SerializeField] private float intensityRiseRate = 7f;
    [SerializeField] private float intensityFallRate = 3.25f;

    [Header("Amount")]
    [Tooltip("Minimum travel along a tire before the next puff can spawn. Higher = less stacking.")]
    [SerializeField] private float minPuffDistance = 0.32f;
    [SerializeField] private float rearParticlesPerSecond = 28f;
    [SerializeField] private float frontParticlesPerSecond = 8f;
    [SerializeField] private int maxLiveParticles = 200;

    [Header("Look (scales with intensity)")]
    [SerializeField] private float minLifetime = 1.15f;
    [SerializeField] private float maxLifetime = 2.7f;
    [SerializeField] private float minSize = 0.32f;
    [SerializeField] private float maxSize = 1.9f;
    [SerializeField, Range(0f, 1f)] private float minAlpha = 0.16f;
    [SerializeField, Range(0f, 1f)] private float maxAlpha = 0.7f;
    [SerializeField] private float minRiseSpeed = 0.22f;
    [SerializeField] private float maxRiseSpeed = 1.2f;
    [SerializeField] private float minSpreadSpeed = 0.12f;
    [SerializeField] private float maxSpreadSpeed = 1.05f;
    [Tooltip("How hard a remapped-full drift throws smoke sideways. Light drifts throw less.")]
    [SerializeField] private float throwSpeed = 8f;
    [Tooltip("Tiny leftover of the car's planar speed so puffs smear, then hang.")]
    [SerializeField, Range(0f, 0.35f)] private float velocityInherit = 0.07f;

    [Header("Look")]
    [Tooltip("Soft smoke puff sprite (white + alpha works best). Drop your own here.")]
    [SerializeField] private Sprite smokeSprite;
    [Tooltip("Optional raw texture if you are not using a Sprite.")]
    [SerializeField] private Texture2D smokeTexture;
    [Tooltip("Optional material override. Leave empty to use the built-in URP smoke material.")]
    [SerializeField] private Material smokeMaterial;

    [Header("Tint")]
    [SerializeField] private Color roadSmokeColor = new Color(0.78f, 0.78f, 0.8f, 1f);
    [SerializeField] private Color dirtSmokeColor = new Color(0.62f, 0.54f, 0.4f, 1f);

    private CarController _car;
    private CarDriftHop _hop;
    private Rigidbody _rb;
    private ParticleSystem _ps;
    private Material _runtimeMat;
    private Texture2D _generatedPuff;
    private float _signedSmoke;
    private float _emitSmoke;
    private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
    private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly string[] DefaultTireNames =
    {
        "LB_TirePoint", "RB_TirePoint", "LF_TirePoint", "RF_TirePoint"
    };

    private void Reset()
    {
        // Road (13) + RoadSurface (14) + Grass (16)
        groundLayer = (1 << 13) | (1 << 14) | (1 << 16);
        TryBindDefaultTirePoints();
    }

    private void Awake()
    {
        _car = GetComponent<CarController>();
        if (_car == null)
            _car = GetComponentInParent<CarController>();
        _hop = GetComponent<CarDriftHop>();
        if (_hop == null)
            _hop = GetComponentInParent<CarDriftHop>();

        _rb = GetComponent<Rigidbody>();
        if (_rb == null && _car != null)
            _rb = _car.GetComponent<Rigidbody>();

        if (groundLayer.value == 0)
            groundLayer = (1 << 13) | (1 << 14) | (1 << 16);

        TryBindDefaultTirePoints();
        EnsureSystem();
        ConfigureSystem();
        ApplySmokeMaterial();
    }

    private void OnValidate()
    {
        if (!Application.isPlaying || _ps == null)
            return;
        ApplySmokeMaterial();
    }

    private void OnDestroy()
    {
        if (_runtimeMat != null)
            Destroy(_runtimeMat);
        if (_generatedPuff != null)
            Destroy(_generatedPuff);
    }

    private void LateUpdate()
    {
        if (_car == null || _ps == null)
            return;

        float emitTarget = 0f;
        float signedTarget = 0f;
        if (TryGetDriftSmoke(out float driftingEmit, out float driftingThrow))
        {
            emitTarget = driftingEmit;
            signedTarget = driftingThrow;
        }

        float emitRate = emitTarget >= _emitSmoke ? intensityRiseRate : intensityFallRate;
        _emitSmoke = Mathf.MoveTowards(
            _emitSmoke,
            emitTarget,
            Mathf.Max(0.01f, emitRate) * Time.deltaTime);

        bool sameSide = Mathf.Abs(signedTarget) > 0.001f
            && Mathf.Abs(_signedSmoke) > 0.001f
            && Mathf.Sign(signedTarget) == Mathf.Sign(_signedSmoke);
        bool increasing = Mathf.Abs(signedTarget) > Mathf.Abs(_signedSmoke);
        // Unwinding or swapping sides uses the fall rate so smoke cannot get ahead of the car.
        float rate = (sameSide && increasing) ? intensityRiseRate : intensityFallRate;
        _signedSmoke = Mathf.MoveTowards(
            _signedSmoke,
            signedTarget,
            Mathf.Max(0.01f, rate) * Time.deltaTime);

        float emitIntensity = _emitSmoke;
        if (emitIntensity < minEmitIntensity || _ps.particleCount >= maxLiveParticles)
        {
            ClearWheelHistory();
            return;
        }

        Color tint = Color.Lerp(roadSmokeColor, dirtSmokeColor, Mathf.Clamp01(_car.OffDefaultFraction));
        for (int i = 0; i < wheels.Length; i++)
            EmitFromWheel(wheels[i], emitIntensity, emitIntensity, _signedSmoke, tint);
    }

    private bool TryGetDriftSmoke(out float emit, out float signedThrow)
    {
        emit = 0f;
        signedThrow = 0f;
        if (!_car.IsDrifting || !_car.IsGrounded || _car.CurrentSpeed < 0.35f)
            return false;

        if (_hop != null && !_hop.AllowsTireSmoke)
            return false;

        // Smoke strength and throw follow the car's current steer, not the raw stick
        // and not a charge curve that hits full before the turn does.
        float steered = Mathf.Clamp01(_car.DriftSteerIntensity);
        int carSign = _car.SteerDirectionSign;
        if (carSign == 0 || steered <= 0.001f)
        {
            emit = minEmitIntensity;
            return true;
        }

        emit = Mathf.Lerp(minEmitIntensity, 1f, steered);
        signedThrow = carSign * steered;
        return true;
    }

    private void EmitFromWheel(WheelEmit wheel, float emitIntensity, float charge, float laggedThrow, Color tint)
    {
        if (wheel == null || wheel.point == null)
            return;

        float pps = wheel.rear ? rearParticlesPerSecond : frontParticlesPerSecond;
        if (pps <= 0.01f || emitIntensity < minEmitIntensity)
        {
            wheel.hasLast = false;
            return;
        }

        if (!TryGetContact(wheel.point, out Vector3 contact, out Vector3 normal))
        {
            wheel.hasLast = false;
            return;
        }

        float spacing = Mathf.Max(0.12f, minPuffDistance);
        if (wheel.hasLast && Vector3.Distance(wheel.lastContact, contact) < spacing)
            return;

        wheel.lastContact = contact;
        wheel.hasLast = true;

        float charge01 = Mathf.Clamp01(charge);
        bool minimumPuff = charge01 <= minEmitIntensity + 0.001f;
        float size = minimumPuff ? minSize : Mathf.Lerp(minSize, maxSize, charge01);
        float life = minimumPuff ? minLifetime : Mathf.Lerp(minLifetime, maxLifetime, charge01);
        float rise = minimumPuff ? minRiseSpeed : Mathf.Lerp(minRiseSpeed, maxRiseSpeed, charge01);
        float sideThrow = minimumPuff ? 0f : throwSpeed * laggedThrow;
        float alpha = minimumPuff
            ? minAlpha
            : Mathf.Lerp(minAlpha, maxAlpha, Mathf.Lerp(0.35f, 1f, charge01));

        Vector3 vel = Vector3.up * rise;
        Vector3 carRight = GetCarRight();
        if (carRight.sqrMagnitude > 0.0001f)
            vel += carRight * -sideThrow;

        Color c = tint;
        c.a = alpha;

        var emit = new ParticleSystem.EmitParams
        {
            position = contact + normal * 0.03f,
            applyShapeToPosition = false,
            velocity = vel,
            startSize = size,
            startLifetime = life,
            startColor = c,
            rotation = Random.Range(0f, 360f)
        };
        _ps.Emit(emit, 1);
    }

    /// <summary>
    /// Gameplay left/right. Positive = car right.
    /// </summary>
    private Vector3 GetCarRight()
    {
        Vector3 carRight = Vector3.Cross(Vector3.up, transform.forward);
        carRight.y = 0f;
        if (carRight.sqrMagnitude < 0.0001f)
            return Vector3.zero;
        return carRight.normalized;
    }

    private bool TryGetContact(Transform point, out Vector3 contact, out Vector3 normal)
    {
        Vector3 origin = point.position + Vector3.up * 0.12f;
        if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, rayLength, groundLayer, QueryTriggerInteraction.Ignore))
        {
            contact = hit.point + hit.normal * contactOffset;
            normal = hit.normal;
            return true;
        }

        if (_car != null && _car.IsGrounded)
        {
            contact = point.position;
            normal = Vector3.up;
            return true;
        }

        contact = point.position;
        normal = Vector3.up;
        return false;
    }

    private void ClearWheelHistory()
    {
        if (wheels == null) return;
        for (int i = 0; i < wheels.Length; i++)
        {
            if (wheels[i] == null) continue;
            wheels[i].hasLast = false;
        }
    }

    private void TryBindDefaultTirePoints()
    {
        if (HasAssignedWheels())
            return;

        wheels = new WheelEmit[DefaultTireNames.Length];
        for (int i = 0; i < DefaultTireNames.Length; i++)
        {
            Transform found = FindChildByName(transform, DefaultTireNames[i]);
            wheels[i] = new WheelEmit
            {
                point = found,
                rear = i < 2
            };
        }
    }

    private bool HasAssignedWheels()
    {
        if (wheels == null || wheels.Length == 0)
            return false;
        for (int i = 0; i < wheels.Length; i++)
        {
            if (wheels[i] != null && wheels[i].point != null)
                return true;
        }
        return false;
    }

    private static Transform FindChildByName(Transform root, string name)
    {
        if (root.name == name)
            return root;

        for (int i = 0; i < root.childCount; i++)
        {
            Transform hit = FindChildByName(root.GetChild(i), name);
            if (hit != null)
                return hit;
        }
        return null;
    }

    private void EnsureSystem()
    {
        if (_ps != null)
            return;

        Transform existing = transform.Find("DriftTireSmoke");
        GameObject go = existing != null ? existing.gameObject : new GameObject("DriftTireSmoke");
        go.transform.SetParent(transform, false);
        go.transform.localPosition = Vector3.zero;
        go.transform.localRotation = Quaternion.identity;

        _ps = go.GetComponent<ParticleSystem>();
        if (_ps == null)
            _ps = go.AddComponent<ParticleSystem>();

        var emission = _ps.emission;
        emission.enabled = false;
        _ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
    }

    private void ConfigureSystem()
    {
        var main = _ps.main;
        main.playOnAwake = false;
        main.loop = true;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;
        main.cullingMode = ParticleSystemCullingMode.Automatic;
        main.maxParticles = Mathf.Max(main.maxParticles, maxLiveParticles);
        main.emitterVelocityMode = ParticleSystemEmitterVelocityMode.Transform;
        main.gravityModifier = -0.04f;
        main.startSpeed = 0f;
        main.startLifetime = maxLifetime;
        main.startSize = maxSize;
        main.startColor = roadSmokeColor;
        main.simulationSpeed = 1f;

        var emission = _ps.emission;
        emission.enabled = false;

        var shape = _ps.shape;
        shape.enabled = false;

        var inherit = _ps.inheritVelocity;
        inherit.enabled = false;

        var color = _ps.colorOverLifetime;
        color.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(
            new[]
            {
                new GradientColorKey(Color.white, 0f),
                new GradientColorKey(new Color(0.82f, 0.82f, 0.82f), 1f)
            },
            new[]
            {
                new GradientAlphaKey(0f, 0f),
                new GradientAlphaKey(1f, 0.1f),
                new GradientAlphaKey(0.7f, 0.45f),
                new GradientAlphaKey(0.25f, 0.75f),
                new GradientAlphaKey(0f, 1f)
            });
        color.color = gradient;

        var size = _ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 1.15f));

        var vol = _ps.velocityOverLifetime;
        vol.enabled = false;

        var rot = _ps.rotationOverLifetime;
        rot.enabled = true;
        rot.z = new ParticleSystem.MinMaxCurve(-1.1f, 1.1f);

        var noise = _ps.noise;
        noise.enabled = true;
        noise.strength = 0.12f;
        noise.frequency = 0.22f;
        noise.scrollSpeed = 0.1f;
        noise.damping = true;
        noise.octaveCount = 1;

        var renderer = _ps.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Billboard;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.minParticleSize = 0f;
        renderer.maxParticleSize = 2.4f;
        renderer.alignment = ParticleSystemRenderSpace.View;

        _ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        _ps.Play(true);
    }

    private void ApplySmokeMaterial()
    {
        if (_ps == null)
            return;

        var renderer = _ps.GetComponent<ParticleSystemRenderer>();
        if (renderer == null)
            return;

        if (_runtimeMat != null)
            Destroy(_runtimeMat);

        Shader shader = null;
        if (smokeMaterial != null && smokeMaterial.shader != null)
        {
            _runtimeMat = new Material(smokeMaterial);
        }
        else
        {
            shader = Shader.Find("AutoFighter/DriftSmokeParticle");
            if (shader == null)
                shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (shader == null)
                shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null)
                shader = Shader.Find("Sprites/Default");
            if (shader == null)
                return;
            _runtimeMat = new Material(shader);
        }

        _runtimeMat.name = "DriftTireSmoke (Runtime)";
        SetupTransparentParticle(_runtimeMat);
        ApplySpriteToMaterial(_runtimeMat);
        renderer.sharedMaterial = _runtimeMat;
    }

    private void ApplySpriteToMaterial(Material mat)
    {
        Texture tex = null;
        Vector2 scale = Vector2.one;
        Vector2 offset = Vector2.zero;

        if (smokeSprite != null && smokeSprite.texture != null)
        {
            tex = smokeSprite.texture;
            Rect r = smokeSprite.textureRect;
            float w = Mathf.Max(1f, tex.width);
            float h = Mathf.Max(1f, tex.height);
            scale = new Vector2(r.width / w, r.height / h);
            offset = new Vector2(r.x / w, r.y / h);
        }
        else if (smokeTexture != null)
        {
            tex = smokeTexture;
        }
        else
        {
            tex = GetOrCreateSoftPuffTexture();
        }

        if (mat.HasProperty(BaseMapId))
        {
            mat.SetTexture(BaseMapId, tex);
            mat.SetTextureScale(BaseMapId, scale);
            mat.SetTextureOffset(BaseMapId, offset);
        }

        if (mat.HasProperty(MainTexId))
        {
            mat.SetTexture(MainTexId, tex);
            mat.SetTextureScale(MainTexId, scale);
            mat.SetTextureOffset(MainTexId, offset);
        }

        if (mat.HasProperty(BaseColorId))
            mat.SetColor(BaseColorId, Color.white);
        if (mat.HasProperty(ColorId))
            mat.SetColor(ColorId, Color.white);
    }

    private static void SetupTransparentParticle(Material mat)
    {
        if (mat.HasProperty("_Surface"))
            mat.SetFloat("_Surface", 1f);
        if (mat.HasProperty("_Blend"))
            mat.SetFloat("_Blend", 0f);
        if (mat.HasProperty("_SrcBlend"))
            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        if (mat.HasProperty("_DstBlend"))
            mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        if (mat.HasProperty("_ZWrite"))
            mat.SetFloat("_ZWrite", 0f);

        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        mat.SetOverrideTag("RenderType", "Transparent");
        mat.renderQueue = 3000;
    }

    private Texture2D GetOrCreateSoftPuffTexture()
    {
        if (_generatedPuff != null)
            return _generatedPuff;

        const int size = 64;
        _generatedPuff = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "DriftSmokeSoftPuff",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave
        };

        var pixels = new Color32[size * size];
        float mid = (size - 1) * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float nx = (x - mid) / mid;
                float ny = (y - mid) / mid;
                float d = Mathf.Sqrt(nx * nx + ny * ny);
                float a = Mathf.SmoothStep(1f, 0f, Mathf.Clamp01(d));
                a *= a;
                byte b = (byte)Mathf.RoundToInt(a * 255f);
                pixels[y * size + x] = new Color32(255, 255, 255, b);
            }
        }

        _generatedPuff.SetPixels32(pixels);
        _generatedPuff.Apply(false, true);
        return _generatedPuff;
    }
}
