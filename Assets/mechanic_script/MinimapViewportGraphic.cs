using UnityEngine;
using UnityEngine.UI;

// All objects and references are authored in the scene; no runtime UI creation.
[ExecuteAlways]
public sealed class MinimapViewportGraphic : MaskableGraphic
{
    [SerializeField] private Camera worldCamera;
    [SerializeField] private Camera overviewCamera;
    [SerializeField] private MapManager map;
    [SerializeField, Min(0.5f)] private float lineWidth = 2f;

    private Rect viewport;
    private bool hasViewport;
    private bool wrap;

    protected override void OnEnable()
    {
        base.OnEnable();
        if (overviewCamera != null) overviewCamera.enabled = !Application.isPlaying;
    }

    protected override void OnDisable()
    {
        if (overviewCamera != null) overviewCamera.enabled = false;
        base.OnDisable();
    }

    private void BindPoliticalTexture()
    {
        // Read the live political texture directly: no world camera effects,
        // province strokes, units, labels or selection can enter the minimap.
        if (map != null && map.mapQuad != null)
        {
            var politicalMaterial = map.mapQuad.sharedMaterial;
            var image = transform.parent != null ? transform.parent.GetComponent<RawImage>() : null;
            if (image != null && politicalMaterial != null && politicalMaterial.HasProperty("_PaintTex"))
            {
                var politicalTexture = politicalMaterial.GetTexture("_PaintTex");
                if (politicalTexture != null)
                {
                    if (image.texture != politicalTexture) image.texture = politicalTexture;
                    if (overviewCamera != null) overviewCamera.enabled = false;
                }
            }
        }
    }

    private void LateUpdate()
    {
        if (Application.isPlaying) BindPoliticalTexture();
        bool valid = worldCamera != null && overviewCamera != null && map != null && map.mapQuad != null;
        if (valid && map.UsesHexWorld && !map.IsHexFlatView) valid = false;
        Rect next = default;
        bool nextWrap = valid && map.horizontalWrapEnabled;
        if (valid)
        {
            Transform surface = map.mapQuad.transform;
            // The map uses a unit Quad in local XY, including its runtime vertical scale.
            Vector3 scale = surface.lossyScale;
            float width = Mathf.Abs(scale.x);
            float height = Mathf.Abs(scale.y);
            valid = width > 0.0001f && height > 0.0001f;
            if (valid)
            {
                overviewCamera.transform.SetPositionAndRotation(
                    surface.position - surface.forward * 10f, surface.rotation);
                overviewCamera.orthographic = true;
                overviewCamera.orthographicSize = height * 0.5f;
                overviewCamera.aspect = width / height;

                Plane plane = new Plane(surface.forward, surface.position);
                Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
                Vector2 max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
                for (int i = 0; i < 4; i++)
                {
                    Ray ray = worldCamera.ViewportPointToRay(new Vector3(i & 1, (i >> 1) & 1, 0));
                    if (!plane.Raycast(ray, out float distance)) { valid = false; break; }
                    Vector3 local = surface.InverseTransformPoint(ray.GetPoint(distance));
                    Vector2 uv = new Vector2(local.x + 0.5f, local.y + 0.5f);
                    min = Vector2.Min(min, uv);
                    max = Vector2.Max(max, uv);
                }
                next = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            }
        }
        if (hasViewport != valid || viewport != next || wrap != nextWrap)
        {
            hasViewport = valid;
            viewport = next;
            wrap = nextWrap;
            SetVerticesDirty();
        }
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        if (!hasViewport) return;
        float bottom = Mathf.Clamp01(viewport.yMin);
        float top = Mathf.Clamp01(viewport.yMax);
        if (top <= bottom) return;
        if (!wrap)
        {
            AddFrame(vh, Mathf.Clamp01(viewport.xMin), bottom, Mathf.Clamp01(viewport.xMax), top);
        }
        else if (viewport.width >= 1f)
        {
            AddFrame(vh, 0, bottom, 1, top);
        }
        else
        {
            float left = Mathf.Repeat(viewport.xMin, 1f);
            float right = left + viewport.width;
            AddFrame(vh, left, bottom, Mathf.Min(right, 1f), top);
            if (right > 1f) AddFrame(vh, 0, bottom, right - 1f, top);
        }
    }

    private void AddFrame(VertexHelper vh, float left, float bottom, float right, float top)
    {
        if (right <= left) return;
        Rect area = rectTransform.rect;
        float x0 = area.xMin + left * area.width;
        float x1 = area.xMin + right * area.width;
        float y0 = area.yMin + bottom * area.height;
        float y1 = area.yMin + top * area.height;
        float thickness = Mathf.Min(Mathf.Max(0.5f, lineWidth), (x1 - x0) * 0.5f, (y1 - y0) * 0.5f);
        AddQuad(vh, x0, y0, x1, y0 + thickness);
        AddQuad(vh, x0, y1 - thickness, x1, y1);
        AddQuad(vh, x0, y0 + thickness, x0 + thickness, y1 - thickness);
        AddQuad(vh, x1 - thickness, y0 + thickness, x1, y1 - thickness);
    }

    private void AddQuad(VertexHelper vh, float x0, float y0, float x1, float y1)
    {
        int start = vh.currentVertCount;
        vh.AddVert(new Vector3(x0, y0), color, Vector2.zero);
        vh.AddVert(new Vector3(x0, y1), color, Vector2.zero);
        vh.AddVert(new Vector3(x1, y1), color, Vector2.zero);
        vh.AddVert(new Vector3(x1, y0), color, Vector2.zero);
        vh.AddTriangle(start, start + 1, start + 2);
        vh.AddTriangle(start, start + 2, start + 3);
    }
}
