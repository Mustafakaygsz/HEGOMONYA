using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Restricts uGUI raycasts to a polygon inside this object's RectTransform.
/// Add it to the button object or to an ancestor of the button's target Graphic.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(RectTransform))]
public sealed class PolygonCanvasRaycastFilter : MonoBehaviour, ICanvasRaycastFilter
{
    [Tooltip("Polygon corners in normalized RectTransform coordinates. (0,0) is bottom-left; (1,1) is top-right. Use 3 or more points in order around the shape.")]
    [SerializeField]
    private Vector2[] points =
    {
        new Vector2(0f, 0f),
        new Vector2(1f, 0f),
        new Vector2(1f, 1f),
        new Vector2(0f, 1f)
    };

    private RectTransform cachedRectTransform;

    private void Awake()
    {
        cachedRectTransform = GetComponent<RectTransform>();
    }

    private void OnEnable()
    {
        if (cachedRectTransform == null)
        {
            cachedRectTransform = GetComponent<RectTransform>();
        }
    }

    public bool IsRaycastLocationValid(Vector2 screenPoint, Camera eventCamera)
    {
        // Graphic.Raycast also calls disabled ICanvasRaycastFilter components.
        if (!isActiveAndEnabled)
        {
            return true;
        }

        if (cachedRectTransform == null)
        {
            cachedRectTransform = GetComponent<RectTransform>();
        }

        if (cachedRectTransform == null || !HasValidPolygon())
        {
            return false;
        }

        Rect rect = cachedRectTransform.rect;
        if (rect.width <= 0f || rect.height <= 0f)
        {
            return false;
        }

        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                cachedRectTransform,
                screenPoint,
                eventCamera,
                out Vector2 localPoint))
        {
            return false;
        }

        Vector2 normalizedPoint = new Vector2(
            (localPoint.x - rect.xMin) / rect.width,
            (localPoint.y - rect.yMin) / rect.height);

        return IsInsidePolygon(normalizedPoint);
    }

    public bool HasValidPolygon()
    {
        if (points == null || points.Length < 3)
        {
            return false;
        }

        float twiceArea = 0f;
        for (int i = 0; i < points.Length; i++)
        {
            Vector2 a = points[i];
            Vector2 b = points[(i + 1) % points.Length];
            if (float.IsNaN(a.x) || float.IsNaN(a.y) ||
                float.IsInfinity(a.x) || float.IsInfinity(a.y) ||
                (b - a).sqrMagnitude <= 0.00000001f)
            {
                return false;
            }

            twiceArea += a.x * b.y - b.x * a.y;
            for (int j = i + 2; j < points.Length; j++)
            {
                if (i == 0 && j == points.Length - 1)
                {
                    continue; // The first and last edges share a corner.
                }

                Vector2 c = points[j];
                Vector2 d = points[(j + 1) % points.Length];
                if (IsOnSegment(a, c, d) || IsOnSegment(b, c, d) ||
                    IsOnSegment(c, a, b) || IsOnSegment(d, a, b) ||
                    ((Cross(b - a, c - a) > 0f) != (Cross(b - a, d - a) > 0f) &&
                     (Cross(d - c, a - c) > 0f) != (Cross(d - c, b - c) > 0f)))
                {
                    return false;
                }
            }
        }

        return Mathf.Abs(twiceArea) > 0.00000001f;
    }

    private static float Cross(Vector2 a, Vector2 b)
    {
        return a.x * b.y - a.y * b.x;
    }

    private bool IsInsidePolygon(Vector2 point)
    {
        bool isInside = false;

        for (int i = 0, previous = points.Length - 1; i < points.Length; previous = i++)
        {
            Vector2 a = points[previous];
            Vector2 b = points[i];

            if (IsOnSegment(point, a, b))
            {
                return true;
            }

            bool crossesLine = (a.y > point.y) != (b.y > point.y);
            if (crossesLine)
            {
                float crossingX = (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x;
                if (point.x < crossingX)
                {
                    isInside = !isInside;
                }
            }
        }

        return isInside;
    }

    private static bool IsOnSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        const float tolerance = 0.0001f;

        Vector2 edge = b - a;
        Vector2 toPoint = point - a;
        if (edge.sqrMagnitude <= tolerance * tolerance)
        {
            return toPoint.sqrMagnitude <= tolerance * tolerance;
        }

        float cross = edge.x * toPoint.y - edge.y * toPoint.x;
        if (Mathf.Abs(cross) > tolerance)
        {
            return false;
        }

        float dot = Vector2.Dot(toPoint, edge);
        return dot >= -tolerance && dot <= edge.sqrMagnitude + tolerance;
    }
}
