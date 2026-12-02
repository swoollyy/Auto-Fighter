using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Expanding glass-bubble shockwave sized to a meteor's real impact / explosion radius.
/// Pooled; no prefab required.
/// </summary>
public sealed class MeteorImpactBubble : MonoBehaviour
{
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly List<MeteorImpactBubble> Pool = new List<MeteorImpactBubble>(8);

    private static Mesh _sphereMesh;
    private static Material _sharedMat;
    private static bool _lookReady;
                            
    [SerializeField, Min(0.05f)] private float expandSeconds = 0.2f;
    [SerializeField, Min(0.05f)] private float fadeSeconds = 0.22f;
    [SerializeField, Range(0.02f, 0.4f)] private float startScale01 = 0.08f;

    private Renderer _renderer;
    private MaterialPropertyBlock _mpb;
    private Coroutine _playCr;
    private Color _tint = new Color(1f, 0.52f, 0.14f, 0.9f);

    public static void Play(Vector3 worldPos, float radiusMeters, bool explosive = false)
    {
        EnsureLook();
        if (_sphereMesh == null || _sharedMat == null)
            return;

        MeteorImpactBubble bubble = Rent();
        bubble.Begin(worldPos, Mathf.Max(0.35f, radiusMeters), explosive);
    }

    private static void EnsureLook()
    {
        if (_lookReady && _sharedMat != null && _sphereMesh != null)
            return;

        if (_sphereMesh == null)
        {
            var tmp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _sphereMesh = tmp.GetComponent<MeshFilter>().sharedMesh;
            Destroy(tmp);
        }

        if (_sharedMat == null)
        {
            Material template = Resources.Load<Material>("MeteorImpactBubble");
            Shader shader = template != null ? template.shader : Shader.Find("Racing/MeteorImpactBubble");
            if (shader == null)
                shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null)
                shader = Shader.Find("Sprites/Default");
            if (shader == null)
                return;

            _sharedMat = template != null
                ? new Material(template)
                : new Material(shader);
            _sharedMat.name = "MeteorImpactBubble_Runtime";
            _sharedMat.hideFlags = HideFlags.HideAndDontSave;
            if (_sharedMat.HasProperty(ColorId))
                _sharedMat.SetColor(ColorId, new Color(1f, 0.52f, 0.14f, 0.9f));
        }

        _lookReady = _sphereMesh != null && _sharedMat != null;
    }

    private static MeteorImpactBubble Rent()
    {
        for (int i = Pool.Count - 1; i >= 0; i--)
        {
            var existing = Pool[i];
            if (existing == null)
            {
                Pool.RemoveAt(i);
                continue;
            }

            if (!existing.gameObject.activeSelf)
                return existing;
        }

        var go = new GameObject("MeteorImpactBubble");
        var filter = go.AddComponent<MeshFilter>();
        filter.sharedMesh = _sphereMesh;
        var rend = go.AddComponent<MeshRenderer>();
        rend.sharedMaterial = _sharedMat;
        rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        rend.receiveShadows = false;
        rend.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        rend.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;

        var bubble = go.AddComponent<MeteorImpactBubble>();
        bubble._renderer = rend;
        bubble._mpb = new MaterialPropertyBlock();
        Pool.Add(bubble);
        return bubble;
    }

    private void Begin(Vector3 worldPos, float radiusMeters, bool explosive)
    {
        transform.SetPositionAndRotation(worldPos, Quaternion.identity);
        transform.localScale = Vector3.one * (radiusMeters * 2f * startScale01);
        _tint = explosive
            ? new Color(1f, 0.38f, 0.08f, 0.95f)
            : new Color(1f, 0.68f, 0.22f, 0.82f);
        ApplyTint(1f);
        gameObject.SetActive(true);

        if (_playCr != null)
            StopCoroutine(_playCr);
        _playCr = StartCoroutine(PlayRoutine(radiusMeters));
    }

    private IEnumerator PlayRoutine(float radiusMeters)
    {
        // Unity sphere mesh is 1m diameter; scale 2r makes the visual radius match the blast.
        float peak = radiusMeters * 2f;
        float start = peak * startScale01;

        float t = 0f;
        float expand = Mathf.Max(0.05f, expandSeconds);
        while (t < expand)
        {
            t += Time.deltaTime;
            float u = Mathf.Clamp01(t / expand);
            float eased = 1f - (1f - u) * (1f - u);
            transform.localScale = Vector3.one * Mathf.Lerp(start, peak, eased);
            ApplyTint(Mathf.Lerp(1f, 0.72f, eased));
            yield return null;
        }

        transform.localScale = Vector3.one * peak;

        t = 0f;
        float fade = Mathf.Max(0.05f, fadeSeconds);
        while (t < fade)
        {
            t += Time.deltaTime;
            float u = Mathf.Clamp01(t / fade);
            float eased = u * u;
            transform.localScale = Vector3.one * (peak * Mathf.Lerp(1f, 1.12f, eased));
            ApplyTint(Mathf.Lerp(0.72f, 0f, eased));
            yield return null;
        }

        _playCr = null;
        gameObject.SetActive(false);
    }

    private void ApplyTint(float alphaMul)
    {
        if (_renderer == null)
            return;
        if (_mpb == null)
            _mpb = new MaterialPropertyBlock();

        Color c = _tint;
        c.a *= Mathf.Clamp01(alphaMul);
        _renderer.GetPropertyBlock(_mpb);
        _mpb.SetColor(ColorId, c);
        if (_sharedMat != null && _sharedMat.HasProperty("_BaseColor"))
            _mpb.SetColor("_BaseColor", c);
        _renderer.SetPropertyBlock(_mpb);
    }
}
