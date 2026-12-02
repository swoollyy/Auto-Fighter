using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

public class WheelSkidSpawner : MonoBehaviour
{
    [System.Serializable]
    private class WheelData
    {
        public Transform point;
    }

    private struct MarkPoint
    {
        public Vector3 position;
        public Vector3 normal;
        public float time;
        public bool start;
    }

    private class Trail
    {
        public readonly List<MarkPoint> points = new List<MarkPoint>(256);
        public Vector3 lastPos;
        public bool hasLast;
        public Mesh mesh;
        public MeshRenderer renderer;
    }

    [Header("Setup")]
    [SerializeField] private WheelData[] wheels;
    [SerializeField] private GameObject skidSegmentPrefab;
    [SerializeField] private LayerMask roadLayer;
    [SerializeField] private float rayLength = 2f;

    [Header("Skid Settings")]
    [Tooltip("Distance the tire travels before the line extends. Kept at 0.2m or less so a turn stays a smooth curve.")]
    [SerializeField] private float minSegmentDistance = 0.2f;
    [Tooltip("Width of each tire line, in meters. Includes the soft edges of the skid texture.")]
    [SerializeField] private float markWidth = 0.09f;
    [SerializeField] private float skidLifetime = 5f;
    [SerializeField] private float surfaceOffset = 0.02f;
    [Tooltip("Break the line when a wheel jumps farther than this in one frame, so respawns do not draw a skid across the map.")]
    [SerializeField] private float breakDistance = 12f;

    const int MaxPointsPerWheel = 2048;
    // Horizontal slice through the solid middle of the skid stamp.
    // The stamp fades out at its ends, so using the whole texture would bring the patches back.
    const float SliceV = 0.5f;

    Trail[] _trails;
    GameObject _root;

    readonly List<Vector3> _vertices = new List<Vector3>(512);
    readonly List<Vector3> _normals = new List<Vector3>(512);
    readonly List<Vector2> _uvs = new List<Vector2>(512);
    readonly List<Color> _colors = new List<Color>(512);
    readonly List<int> _triangles = new List<int>(1024);

    private void Awake()
    {
        if (wheels == null || wheels.Length == 0)
            return;

        Material material = null;
        int layer = gameObject.layer;
        if (skidSegmentPrefab != null)
        {
            layer = skidSegmentPrefab.layer;
            Renderer source = skidSegmentPrefab.GetComponent<Renderer>();
            if (source != null)
                material = source.sharedMaterial;
        }

        _root = new GameObject("SkidTrails");
        _trails = new Trail[wheels.Length];

        for (int i = 0; i < wheels.Length; i++)
        {
            Trail trail = new Trail();
            GameObject go = new GameObject("SkidRibbon_" + i);
            go.layer = layer;
            go.transform.SetParent(_root.transform, false);

            trail.mesh = new Mesh { name = "SkidRibbonMesh_" + i };
            trail.mesh.MarkDynamic();

            MeshFilter filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = trail.mesh;

            MeshRenderer renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.enabled = false;
            trail.renderer = renderer;

            _trails[i] = trail;
        }
    }

    private void OnDestroy()
    {
        if (_trails != null)
        {
            for (int i = 0; i < _trails.Length; i++)
            {
                if (_trails[i] != null && _trails[i].mesh != null)
                    Destroy(_trails[i].mesh);
            }
        }

        if (_root != null)
            Destroy(_root);
    }

    private void LateUpdate()
    {
        if (_trails == null)
            return;

        for (int i = 0; i < _trails.Length; i++)
            UpdateWheel(i);
    }

    private void UpdateWheel(int index)
    {
        Trail trail = _trails[index];
        Transform point = wheels[index].point;

        if (point != null &&
            Physics.Raycast(point.position, Vector3.down, out RaycastHit hit, rayLength, roadLayer, QueryTriggerInteraction.Ignore))
        {
            Vector3 contact = hit.point;
            float step = trail.hasLast ? Vector3.Distance(trail.lastPos, contact) : 0f;
            bool gap = !trail.hasLast || step > breakDistance;
            // The saved spacing was tuned for separate stamps. A curve needs closer samples.
            float spacing = Mathf.Clamp(minSegmentDistance, 0.05f, 0.2f);

            if (gap || step >= spacing)
            {
                trail.points.Add(new MarkPoint
                {
                    position = contact,
                    normal = hit.normal.sqrMagnitude > 0.0001f ? hit.normal.normalized : Vector3.up,
                    time = Time.time,
                    start = gap || trail.points.Count == 0
                });
                trail.lastPos = contact;
                trail.hasLast = true;
            }
        }
        else
        {
            trail.hasLast = false;
        }

        Trim(trail);
        Rebuild(trail);
    }

    private void Trim(Trail trail)
    {
        List<MarkPoint> points = trail.points;
        float cutoff = Time.time - Mathf.Max(0.05f, skidLifetime);

        int remove = 0;
        while (remove < points.Count && points[remove].time < cutoff)
            remove++;

        int overCap = points.Count - remove - MaxPointsPerWheel;
        if (overCap > 0)
            remove += overCap;

        if (remove <= 0)
            return;

        if (remove >= points.Count)
            points.Clear();
        else
            points.RemoveRange(0, remove);
    }

    private void Rebuild(Trail trail)
    {
        List<MarkPoint> points = trail.points;
        _vertices.Clear();
        _normals.Clear();
        _uvs.Clear();
        _colors.Clear();
        _triangles.Clear();

        if (points.Count < 2)
        {
            if (trail.mesh.vertexCount > 0)
                trail.mesh.Clear();
            trail.renderer.enabled = false;
            return;
        }

        float now = Time.time;
        float life = Mathf.Max(0.05f, skidLifetime);
        float halfWidth = Mathf.Max(0.001f, markWidth) * 0.5f;
        Vector3 previousSide = Vector3.zero;

        for (int i = 0; i < points.Count; i++)
        {
            MarkPoint p = points[i];
            Vector3 normal = p.normal;
            Vector3 tangent = Tangent(points, i);
            tangent = Vector3.ProjectOnPlane(tangent, normal);
            if (tangent.sqrMagnitude < 0.000001f)
                tangent = Vector3.forward;
            tangent.Normalize();

            Vector3 side = Vector3.Cross(tangent, normal);
            if (side.sqrMagnitude < 0.000001f)
                side = Vector3.Cross(tangent, Vector3.up);
            side.Normalize();

            if (!p.start && previousSide.sqrMagnitude > 0.000001f && Vector3.Dot(side, previousSide) < 0f)
                side = -side;
            previousSide = side;

            Vector3 lift = normal * surfaceOffset;
            _vertices.Add(p.position - side * halfWidth + lift);
            _vertices.Add(p.position + side * halfWidth + lift);
            _normals.Add(normal);
            _normals.Add(normal);
            _uvs.Add(new Vector2(0f, SliceV));
            _uvs.Add(new Vector2(1f, SliceV));

            float alpha = Mathf.Clamp01(1f - (now - p.time) / life);
            Color color = new Color(1f, 1f, 1f, alpha);
            _colors.Add(color);
            _colors.Add(color);
        }

        for (int i = 0; i < points.Count - 1; i++)
        {
            if (points[i + 1].start)
                continue;

            int left = i * 2;
            int right = left + 1;
            int nextLeft = left + 2;
            int nextRight = left + 3;

            _triangles.Add(left);
            _triangles.Add(nextLeft);
            _triangles.Add(right);

            _triangles.Add(right);
            _triangles.Add(nextLeft);
            _triangles.Add(nextRight);
        }

        trail.mesh.Clear();
        if (_triangles.Count == 0)
        {
            trail.renderer.enabled = false;
            return;
        }

        trail.mesh.SetVertices(_vertices);
        trail.mesh.SetNormals(_normals);
        trail.mesh.SetUVs(0, _uvs);
        trail.mesh.SetColors(_colors);
        trail.mesh.SetTriangles(_triangles, 0, false);
        trail.mesh.RecalculateBounds();
        trail.renderer.enabled = true;
    }

    private static Vector3 Tangent(List<MarkPoint> points, int index)
    {
        bool hasPrev = index > 0 && !points[index].start;
        bool hasNext = index + 1 < points.Count && !points[index + 1].start;

        if (hasPrev && hasNext)
        {
            Vector3 incoming = points[index].position - points[index - 1].position;
            Vector3 outgoing = points[index + 1].position - points[index].position;
            if (incoming.sqrMagnitude > 0.000001f)
                incoming.Normalize();
            if (outgoing.sqrMagnitude > 0.000001f)
                outgoing.Normalize();

            Vector3 bisector = incoming + outgoing;
            if (bisector.sqrMagnitude > 0.000001f)
                return bisector;
            if (outgoing.sqrMagnitude > 0.000001f)
                return outgoing;
        }

        if (hasNext)
            return points[index + 1].position - points[index].position;
        if (hasPrev)
            return points[index].position - points[index - 1].position;

        return Vector3.forward;
    }
}
