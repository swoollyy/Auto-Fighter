using UnityEngine;

/// <summary>
/// Ground-spot warning for meteors and gorilla throws.
/// A disc planted on the landing point, aligned to that surface normal.
/// It grows and glows hotter as the thrown object arrives.
/// </summary>
public class ThrownLandingCircle : MonoBehaviour
{
    const int Segments = 48;

    Transform _disc;
    MeshRenderer _renderer;
    Material _material;
    Vector3 _ground;
    Vector3 _normal = Vector3.up;
    float _hazardRadius;
    float _duration;
    float _age;
    float _spin;
    Color _cool;
    Color _hot;
    bool _played;

    /// <summary>Shows a circle planted on <paramref name="groundPos"/> that swells until impact.</summary>
    public static void Show(Vector3 groundPos, float hazardRadius, float secondsUntilImpact)
    {
        Show(
            groundPos,
            hazardRadius,
            secondsUntilImpact,
            new Color(1f, 0.42f, 0.08f, 0.45f),
            new Color(1f, 0.92f, 0.55f, 1f));
    }

    /// <summary>Same disc, with a cool color at spawn and a hot color as the object arrives.</summary>
    public static void Show(Vector3 groundPos, float hazardRadius, float secondsUntilImpact, Color cool, Color hot)
    {
        var go = new GameObject("ThrownLandingCircle");
        var circle = go.AddComponent<ThrownLandingCircle>();
        circle.Begin(groundPos, hazardRadius, secondsUntilImpact, cool, hot);
    }

    void Begin(Vector3 groundPos, float hazardRadius, float secondsUntilImpact, Color cool, Color hot)
    {
        PlantOnGround(groundPos, out _ground, out _normal);
        _hazardRadius = Mathf.Max(0.8f, hazardRadius);
        _duration = Mathf.Max(0.12f, secondsUntilImpact);
        _age = 0f;
        _spin = Random.Range(0f, 360f);
        _cool = cool;
        _hot = hot;

        _material = CreateMaterial();
        _disc = CreateDisc();
        _played = true;
        Apply(0f, 1f);
    }

    void Update()
    {
        if (!_played)
            return;

        _age += Time.deltaTime;
        _spin = Mathf.Repeat(_spin + 48f * Time.deltaTime, 360f);

        float fade = 1f;
        float t = _duration > 0.001f ? Mathf.Clamp01(_age / _duration) : 1f;
        if (_age > _duration)
        {
            float outT = Mathf.Clamp01((_age - _duration) / 0.16f);
            fade = 1f - outT;
            t = 1f;
            if (outT >= 1f)
            {
                Destroy(gameObject);
                return;
            }
        }

        Apply(t, fade);
    }

    void Apply(float approach01, float fade)
    {
        float ease = approach01 * approach01;
        float radius = Mathf.Lerp(Mathf.Max(0.45f, _hazardRadius * 0.22f), _hazardRadius, ease);
        float hot = Mathf.Lerp(0.2f, 1f, ease);
        float pulse = 1f + 0.06f * Mathf.Sin(Time.time * 14f);
        float brightness = Mathf.Lerp(0.7f, 3.2f, hot) * pulse;

        Color tint = Color.Lerp(_cool, _hot, hot);
        tint.a *= fade;
        Color lit = new Color(tint.r * brightness, tint.g * brightness, tint.b * brightness, tint.a);

        Vector3 normal = _normal.sqrMagnitude > 0.01f ? _normal.normalized : Vector3.up;
        Vector3 tangent = Vector3.Cross(normal, Vector3.forward);
        if (tangent.sqrMagnitude < 0.001f)
            tangent = Vector3.Cross(normal, Vector3.right);
        tangent.Normalize();

        // Local +Z is the ground normal, so the disc (built in XY) lies on the surface.
        Quaternion plant = Quaternion.LookRotation(normal, tangent) * Quaternion.AngleAxis(_spin, Vector3.forward);
        transform.SetPositionAndRotation(_ground + normal * 0.12f, plant);

        if (_disc != null)
            _disc.localScale = new Vector3(radius, radius, 1f);

        if (_material != null)
        {
            if (_material.HasProperty("_BaseColor"))
                _material.SetColor("_BaseColor", lit);
            if (_material.HasProperty("_Color"))
                _material.SetColor("_Color", lit);
            if (_material.HasProperty("_EmissionColor"))
                _material.SetColor("_EmissionColor", lit);
        }
    }

    static void PlantOnGround(Vector3 worldPos, out Vector3 point, out Vector3 normal)
    {
        point = worldPos;
        normal = Vector3.up;

        LayerMask mask = LayerMask.GetMask("RoadSurface", "Road", "Grass");
        if (mask.value == 0)
            mask = LayerMask.GetMask("RoadSurface");

        const float up = 12f;
        const float down = 50f;
        Vector3 origin = worldPos + Vector3.up * up;
        if (!Physics.Raycast(origin, Vector3.down, out RaycastHit hit, up + down, mask, QueryTriggerInteraction.Ignore))
            return;

        point = hit.point;
        if (hit.normal.sqrMagnitude > 0.01f)
            normal = hit.normal.normalized;
    }

    Transform CreateDisc()
    {
        var go = new GameObject("LandingDisc");
        go.transform.SetParent(transform, false);

        var mesh = new Mesh();
        mesh.name = "LandingDisc";

        var verts = new Vector3[Segments + 1];
        var colors = new Color[Segments + 1];
        var tris = new int[Segments * 3];

        verts[0] = Vector3.zero;
        colors[0] = new Color(1f, 1f, 1f, 0.08f);

        float step = Mathf.PI * 2f / Segments;
        for (int i = 0; i < Segments; i++)
        {
            float ang = step * i;
            verts[i + 1] = new Vector3(Mathf.Cos(ang), Mathf.Sin(ang), 0f);
            colors[i + 1] = Color.white;

            tris[i * 3] = 0;
            tris[i * 3 + 1] = i + 1;
            tris[i * 3 + 2] = (i + 1) % Segments + 1;
        }

        mesh.vertices = verts;
        mesh.colors = colors;
        mesh.triangles = tris;
        mesh.RecalculateBounds();

        var filter = go.AddComponent<MeshFilter>();
        filter.sharedMesh = mesh;

        _renderer = go.AddComponent<MeshRenderer>();
        _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _renderer.receiveShadows = false;
        _renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        _renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        if (_material != null)
            _renderer.sharedMaterial = _material;

        return go.transform;
    }

    static Material CreateMaterial()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
            shader = Shader.Find("Sprites/Default");
        if (shader == null)
            shader = Shader.Find("Unlit/Color");
        if (shader == null)
            return null;

        var mat = new Material(shader);
        mat.name = "ThrownLandingCircle";
        if (mat.HasProperty("_BaseColor"))
            mat.SetColor("_BaseColor", Color.white);
        if (mat.HasProperty("_Color"))
            mat.SetColor("_Color", Color.white);
        if (mat.HasProperty("_Surface"))
            mat.SetFloat("_Surface", 1f);
        if (mat.HasProperty("_Blend"))
            mat.SetFloat("_Blend", 2f);
        if (mat.HasProperty("_SrcBlend"))
            mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        if (mat.HasProperty("_DstBlend"))
            mat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.One);
        if (mat.HasProperty("_ZWrite"))
            mat.SetFloat("_ZWrite", 0f);
        // A flat disc faces up. Back-face cull hid it from the chase camera.
        if (mat.HasProperty("_Cull"))
            mat.SetFloat("_Cull", 0f);
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.EnableKeyword("_EMISSION");
        mat.DisableKeyword("_ALPHATEST_ON");
        mat.SetOverrideTag("RenderType", "Transparent");
        mat.renderQueue = 3100;
        return mat;
    }

    void OnDestroy()
    {
        if (_disc != null)
        {
            var filter = _disc.GetComponent<MeshFilter>();
            if (filter != null && filter.sharedMesh != null)
                Destroy(filter.sharedMesh);
        }

        if (_material != null)
            Destroy(_material);
    }
}
