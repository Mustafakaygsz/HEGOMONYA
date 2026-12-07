using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

public partial class MapManager
{
    PeaceConferenceView peaceSelectionView;
    readonly HashSet<string> peaceSelectedProvinces = new HashSet<string>();
    int peaceRemainingPoints;
    readonly HashSet<string> peaceBrushVisited = new HashSet<string>();
    bool peaceSelectionGesturePending, peaceBrushActive, peaceBrushRemove, peaceBrushHasPosition;
    int peaceBrushFinger = -1;
    Vector2 peaceBrushPosition;
    const float PeaceBrushStartThresholdPixels = 10f;

    void ResetPeaceBrush()
    {
        if (peaceBrushActive) NewGameUIManager.Instance?.SetPeaceProvinceBrushActive(false);
        peaceSelectionGesturePending = peaceBrushActive = peaceBrushHasPosition = false;
        peaceBrushFinger = -1;
        peaceBrushVisited.Clear();
    }

    bool HandlePeaceSelectionInput()
    {
        var ui = NewGameUIManager.Instance;
        if (ui == null || !ui.IsPeaceProvinceSelectionActive) { ResetPeaceBrush(); return false; }
        Vector2 position = Input.mousePosition;
        bool began = Input.GetMouseButtonDown(0), held = Input.GetMouseButton(0), ended = Input.GetMouseButtonUp(0);
        int finger = -1;
        if (Input.touchCount > 0)
        {
            if (Input.touchCount != 1) { ResetPeaceBrush(); return true; }
            Touch touch = Input.GetTouch(0);
            finger = touch.fingerId; position = touch.position;
            began = touch.phase == TouchPhase.Began;
            held = touch.phase == TouchPhase.Moved || touch.phase == TouchPhase.Stationary || began;
            ended = touch.phase == TouchPhase.Ended;
            if (touch.phase == TouchPhase.Canceled) { ResetPeaceBrush(); return true; }
        }
        bool blocked = !CanInteractWithProvinces || idMap == null ||
            (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject(finger));
        if (began)
        {
            ResetPeaceBrush();
            if (!blocked)
            {
                var first = GetProvinceAtScreen(position);
                var war = WarManager.Instance;
                if (first != null && war != null && peaceSelectionView != null &&
                    war.IsPeaceProvinceEligible(first.id, peaceSelectionView))
                {
                    peaceSelectionGesturePending = true;
                    peaceBrushFinger = finger;
                    peaceBrushRemove = ui.IsPeaceProvinceSelected(first.id);
                    peaceBrushVisited.Add(first.id);
                    peaceBrushPosition = position;
                    peaceBrushHasPosition = true;
                    if (peaceBrushRemove) ui.RemovePeaceProvince(first.id);
                    else ui.SelectPeaceProvince(first.id);
                }
            }
        }
        bool sameGesture = peaceSelectionGesturePending && peaceBrushFinger == finger;
        if (sameGesture && (held || ended) && !blocked)
        {
            float dragDistance = Vector2.Distance(peaceBrushPosition, position);
            if (!peaceBrushActive && dragDistance >= PeaceBrushStartThresholdPixels)
            {
                peaceBrushActive = true;
                ui.SetPeaceProvinceBrushActive(true);
            }
            if (peaceBrushActive)
            {
                ui.StopPeaceProvinceListScroll();
                // Sample the segment as well as the endpoint so fast drags do not skip narrow provinces.
                Vector2 start = peaceBrushHasPosition ? peaceBrushPosition : position;
                int steps = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(start, position) / 2f));
                for (int i = 1; i <= steps; i++) ApplyPeaceBrush(GetProvinceAtScreen(Vector2.Lerp(start, position, (float)i / steps)), ui);
                peaceBrushPosition = position;
                peaceBrushHasPosition = true;
            }
        }
        else if (sameGesture) peaceBrushHasPosition = false;
        bool captured = sameGesture && (held || ended);
        if (ended || !held) ResetPeaceBrush();
        return captured;
    }

    void ApplyPeaceBrush(ProvinceData province, NewGameUIManager ui)
    {
        if (province == null || ui == null || !peaceBrushVisited.Add(province.id)) return;
        if (peaceBrushRemove) ui.RemovePeaceProvince(province.id);
        else if (!ui.IsPeaceProvinceSelected(province.id)) ui.SelectPeaceProvince(province.id);
    }

    public void SetPeaceSelection(PeaceConferenceView view, IEnumerable<string> selectedIds, int remaining)
    {
        peaceSelectionView = view;
        peaceRemainingPoints = Mathf.Max(0, remaining);
        peaceSelectedProvinces.Clear();
        if (selectedIds != null) foreach (string id in selectedIds) peaceSelectedProvinces.Add(id);
        if (CurrentMapMode == MapMode.PeaceNegotiation) RefreshMapMode();
    }

    public void ClearPeaceSelection()
    {
        ResetPeaceBrush();
        peaceSelectionView = null;
        peaceSelectedProvinces.Clear();
    }

    Color32 GetPeaceMapData(ProvinceData province)
    {
        var war = WarManager.Instance;
        int points = war != null ? war.GetNegotiationPoints(province.id) : 1;
        byte state = 0;
        if (peaceSelectionView != null && war != null)
        {
            if (peaceSelectedProvinces.Contains(province.id)) state = 2;
            else if (war.IsPeaceProvinceEligible(province.id, peaceSelectionView) && points <= peaceRemainingPoints) state = 1;
        }
        return new Color32((byte)Mathf.RoundToInt((points - 1) * 255f / 19f), state, 255, 255);
    }
}
