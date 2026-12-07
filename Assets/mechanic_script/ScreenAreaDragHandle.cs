using UnityEngine;
using UnityEngine.EventSystems;

public sealed class ScreenAreaDragHandle : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    [SerializeField] ScreenAreaCalibration owner;
    [SerializeField] int edge;
    Vector2 start;
    Vector4 initial;
    int pointer;
    bool dragging;

    public void Configure(ScreenAreaCalibration calibration, int side)
    {
        owner = calibration;
        edge = side;
    }

    public void OnBeginDrag(PointerEventData e)
    {
        if (owner == null || e == null || dragging || e.button != PointerEventData.InputButton.Left) return;
        pointer = e.pointerId;
        start = e.position;
        initial = owner.Draft;
        dragging = true;
    }

    public void OnDrag(PointerEventData e)
    {
        if (owner == null || e == null || !dragging || pointer != e.pointerId
            || Screen.width <= 0 || Screen.height <= 0) return;
        Vector2 delta = e.position - start;
        owner.DragEdge(edge, initial, new Vector2(delta.x / Screen.width, delta.y / Screen.height));
    }

    public void OnEndDrag(PointerEventData e)
    {
        if (e != null && pointer == e.pointerId) dragging = false;
    }

    void OnDisable() { dragging = false; }
}
