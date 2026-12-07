using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public partial class MapManager
{
    [Header("Kamera - Yumusak Zoom")]
    [SerializeField, Min(0.01f)] float desktopZoomSmoothing = 0.045f;
    [SerializeField, Min(0.01f)] float touchZoomSmoothing = 0.055f;

    bool cameraZoomInitialized, cameraZoomUsesTouch;
    float cameraZoomTarget, lastCameraZoomSize;
    Vector2 cameraZoomAnchor;
    bool touchSessionCaptured, touchSessionBlockedByUi, pinchTracking;
    int pinchFingerA, pinchFingerB;
    Vector2 previousPinchCenter;
    float previousPinchDistance;
    PointerEventData cameraPointerData;
    EventSystem cameraPointerEventSystem;
    readonly List<RaycastResult> cameraUiHits = new List<RaycastResult>();

    bool CanProjectScreenPoint(Vector2 screen)
    {
        // Device Simulator can report infinity when the pointer leaves the device screen.
        return cam != null && cam.pixelWidth > 0 && cam.pixelHeight > 0
            && !float.IsNaN(screen.x) && !float.IsNaN(screen.y)
            && !float.IsInfinity(screen.x) && !float.IsInfinity(screen.y);
    }

#if UNITY_EDITOR
    bool HandleSimulatorCameraZoom()
    {
        // Unity 2022.3 Device Simulator only emulates one finger, so pinch needs an editor alternative.
        var window = UnityEditor.EditorWindow.focusedWindow;
        if (window == null || window.GetType().FullName != "UnityEditor.DeviceSimulation.SimulatorWindow"
            || !UnityEngine.Device.Application.isMobilePlatform || Input.touchCount > 0 || Input.GetMouseButton(0))
            return false;

        float direction = (Input.GetKey(KeyCode.Equals) || Input.GetKey(KeyCode.KeypadPlus) ? 1f : 0f)
            - (Input.GetKey(KeyCode.Minus) || Input.GetKey(KeyCode.KeypadMinus) ? 1f : 0f);
        var events = EventSystem.current;
        var selected = events != null ? events.currentSelectedGameObject : null;
        bool inputBlocked = events != null && events.IsPointerOverGameObject();
        if (selected != null)
            inputBlocked |= selected.GetComponent<InputField>()?.isFocused == true
                || selected.GetComponent<TMPro.TMP_InputField>()?.isFocused == true;
        return ProcessSimulatorCameraZoom(direction, Time.unscaledDeltaTime,
            cam != null ? cam.pixelRect.center : Vector2.zero, inputBlocked);
    }

    bool ProcessSimulatorCameraZoom(float direction, float deltaTime, Vector2 anchor, bool inputBlocked)
    {
        if (!IsMapMovementEnabled || inputBlocked || cameraInputBlockedByUiPress || touchSessionBlockedByUi
            || peaceBrushActive || peaceSelectionGesturePending || !CanProjectScreenPoint(anchor) || !cam.orthographic
            || direction == 0f || float.IsNaN(direction) || float.IsInfinity(direction)
            || deltaTime <= 0f || float.IsNaN(deltaTime) || float.IsInfinity(deltaTime) || zoomSpeed <= 0f)
            return false;

        float exponent = -Mathf.Clamp(direction, -1f, 1f) * Mathf.Min(deltaTime, .1f)
            * Mathf.Log(2f) * zoomSpeed / 1.5f;
        QueueCameraZoom(Mathf.Exp(exponent), anchor, false);
        return true;
    }
#endif

    void ResetCameraInputState()
    {
        cameraZoomInitialized = false;
        pinchTracking = touchSessionCaptured = touchSessionBlockedByUi = false;
        isDragging = cameraInputBlockedByUiPress = false;
    }

    void SynchronizeCameraZoom()
    {
        if (cam == null) return;
        // Startup, battle focus and other camera consumers retain control.
        if (!cameraZoomInitialized || !Mathf.Approximately(lastCameraZoomSize, cam.orthographicSize))
        {
            cameraZoomTarget = cam.orthographicSize;
            lastCameraZoomSize = cam.orthographicSize;
            cameraZoomInitialized = true;
        }
        cameraZoomTarget = Mathf.Clamp(cameraZoomTarget, zoomMin, zoomMax);
    }

    void QueueCameraZoom(float ratio, Vector2 screenAnchor, bool touch)
    {
        if (!CanProjectScreenPoint(screenAnchor) || !cam.orthographic
            || ratio <= 0f || float.IsNaN(ratio) || float.IsInfinity(ratio)) return;
        SynchronizeCameraZoom();
        // A reversal responds immediately instead of finishing the previous zoom.
        if ((ratio < 1f && cameraZoomTarget > cam.orthographicSize) ||
            (ratio > 1f && cameraZoomTarget < cam.orthographicSize))
            cameraZoomTarget = cam.orthographicSize;
        cameraZoomTarget = Mathf.Clamp(cameraZoomTarget * ratio, zoomMin, zoomMax);
        cameraZoomAnchor = screenAnchor;
        cameraZoomUsesTouch = touch;
    }

    bool TryGetCameraMapPoint(Vector2 screen, out Vector3 point)
    {
        point = default;
        if (!CanProjectScreenPoint(screen)) return false;
        Plane plane = mapQuad != null
            ? new Plane(mapQuad.transform.forward, mapQuad.transform.position)
            : new Plane(Vector3.forward, Vector3.zero);
        Ray ray = cam.ScreenPointToRay(screen);
        if (!plane.Raycast(ray, out float distance)) return false;
        point = ray.GetPoint(distance);
        return true;
    }

    void UpdateSmoothCameraZoom(float deltaTime)
    {
        if (cam == null || !cam.orthographic || deltaTime <= 0f) return;
        SynchronizeCameraZoom();
        float current = Mathf.Max(0.0001f, cam.orthographicSize);
        float target = Mathf.Max(0.0001f, cameraZoomTarget);
        float difference = Mathf.Log(target / current);
        if (Mathf.Abs(difference) < 0.000001f) return;
        bool anchored = TryGetCameraMapPoint(cameraZoomAnchor, out Vector3 before);
        float smoothing = Mathf.Max(0.01f, cameraZoomUsesTouch ? touchZoomSmoothing : desktopZoomSmoothing);
        // Logarithmic damping gives the same response at every scale and frame rate.
        float blend = 1f - Mathf.Exp(-deltaTime / smoothing);
        cam.orthographicSize = Mathf.Abs(difference) < 0.0001f
            ? target : Mathf.Clamp(current * Mathf.Exp(difference * blend), zoomMin, zoomMax);
        if (anchored && TryGetCameraMapPoint(cameraZoomAnchor, out Vector3 after))
            cam.transform.position += before - after;
        lastCameraZoomSize = cam.orthographicSize;
        // Keep an in-progress mouse drag attached to the same point during zoom.
        if (isDragging && CanProjectScreenPoint(Input.mousePosition))
            dragOrigin = cam.ScreenToWorldPoint(Input.mousePosition);
    }

    bool CameraTouchBeganOverUi(Touch touch)
    {
        EventSystem events = EventSystem.current;
        if (events == null || touch.phase != TouchPhase.Began) return false;
        if (events.IsPointerOverGameObject(touch.fingerId)) return true;
        // Raycast at touch-down too: EventSystem pointer state can be one frame late.
        if (cameraPointerData == null || cameraPointerEventSystem != events)
        {
            cameraPointerData = new PointerEventData(events);
            cameraPointerEventSystem = events;
        }
        cameraPointerData.Reset();
        cameraPointerData.position = touch.position;
        cameraUiHits.Clear();
        events.RaycastAll(cameraPointerData, cameraUiHits);
        for (int i = 0; i < cameraUiHits.Count; i++)
            if (cameraUiHits[i].module is GraphicRaycaster) return true;
        return false;
    }

    bool HandleTouchCameraInput()
    {
        int count = Input.touchCount;
        bool beganOverUi = false;
        for (int i = 0; i < count; i++)
            beganOverUi |= CameraTouchBeganOverUi(Input.GetTouch(i));
        return ProcessCameraTouches(count, count > 0 ? Input.GetTouch(0) : default,
            count > 1 ? Input.GetTouch(1) : default, beganOverUi);
    }

    bool ProcessCameraTouches(int count, Touch first, Touch second, bool beganOverUi)
    {
        if (count == 0)
        {
            bool captured = touchSessionCaptured || touchSessionBlockedByUi;
            pinchTracking = touchSessionCaptured = touchSessionBlockedByUi = false;
            if (captured)
            {
                isDragging = cameraInputBlockedByUiPress = false;
                suppressClickThisFrame = true;
            }
            return captured;
        }
        touchSessionBlockedByUi |= beganOverUi;
        if (touchSessionBlockedByUi)
        {
            cameraZoomInitialized = false;
            pinchTracking = false;
            isDragging = false;
            suppressClickThisFrame = true;
            return true;
        }
        if (count >= 2 || first.phase == TouchPhase.Canceled) touchSessionCaptured = true;
        if (!touchSessionCaptured) return false; // Preserve single-finger drag/tap and peace brush.
        isDragging = cameraInputBlockedByUiPress = false;
        suppressClickThisFrame = true;
        ResetPeaceBrush();
        if (count != 2 || first.phase == TouchPhase.Ended || first.phase == TouchPhase.Canceled ||
            second.phase == TouchPhase.Ended || second.phase == TouchPhase.Canceled)
        {
            pinchTracking = false;
            return true; // Consume the remaining finger until the entire gesture ends.
        }
        Vector2 center = (first.position + second.position) * 0.5f;
        float distance = Vector2.Distance(first.position, second.position);
        bool samePair = pinchTracking && ((pinchFingerA == first.fingerId && pinchFingerB == second.fingerId) ||
            (pinchFingerA == second.fingerId && pinchFingerB == first.fingerId));
        if (samePair) QueuePinchCameraZoom(previousPinchCenter, center, previousPinchDistance, distance);
        else
        {
            cameraZoomInitialized = false;
            pinchFingerA = first.fingerId;
            pinchFingerB = second.fingerId;
        }
        previousPinchCenter = center;
        previousPinchDistance = distance;
        pinchTracking = true;
        return true;
    }

    void QueuePinchCameraZoom(Vector2 previousCenter, Vector2 center, float previousDistance, float distance)
    {
        if (cam == null || previousDistance < 4f || distance < 4f) return;
        if (TryGetCameraMapPoint(previousCenter, out Vector3 before) &&
            TryGetCameraMapPoint(center, out Vector3 after))
            cam.transform.position += before - after;
        QueueCameraZoom(previousDistance / distance, center, true);
    }
}
