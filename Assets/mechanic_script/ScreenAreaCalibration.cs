using UnityEngine;
using UnityEngine.UI;

// Edits the shared player-defined area; Crystal.SafeArea alone applies the layout.
public sealed class ScreenAreaCalibration : MonoBehaviour
{
    [SerializeField] RectTransform safeArea;
    [SerializeField] Button openButton;
    [SerializeField] GameObject panel;
    [SerializeField] RectTransform selection;
    [SerializeField] RectTransform controls;
    [SerializeField] RectTransform[] shades;
    [SerializeField] Button automaticButton;
    [SerializeField] Button applyButton;
    [SerializeField] Button backButton;

    Vector4 draft;
    Vector4 saved;
    Vector2Int screenSize;
    Rect lastNative;
    bool hasSaved;

    public void Configure(RectTransform target, Button opener, GameObject overlay,
        RectTransform frame, RectTransform controlPanel, RectTransform[] outside,
        Button automatic, Button apply, Button back)
    {
        safeArea = target;
        openButton = opener;
        panel = overlay;
        selection = frame;
        controls = controlPanel;
        shades = outside;
        automaticButton = automatic;
        applyButton = apply;
        backButton = back;
    }

    void OnEnable()
    {
        BindDraggableEdges();
        if (openButton != null) openButton.onClick.AddListener(Open);
        if (automaticButton != null) automaticButton.onClick.AddListener(Automatic);
        if (applyButton != null) applyButton.onClick.AddListener(Apply);
        if (backButton != null) backButton.onClick.AddListener(Cancel);
        Reload();
    }

    void BindDraggableEdges()
    {
        if (selection == null) return;
        string[] names = { "SolKenar", "SagKenar", "AltKenar", "UstKenar" };
        for (int edge = 0; edge < names.Length; edge++)
        {
            Transform line = selection.Find(names[edge]);
            if (line == null || !line.TryGetComponent<Image>(out var image)) continue;
            image.raycastTarget = true;
            // Keep the fine border, but give the entire edge a wider touch target.
            image.raycastPadding = new Vector4(-30, -30, -30, -30);
            if (!line.TryGetComponent<ScreenAreaDragHandle>(out var drag))
                drag = line.gameObject.AddComponent<ScreenAreaDragHandle>();
            if (drag != null) drag.Configure(this, edge);
        }
    }

    void OnDisable()
    {
        if (openButton != null) openButton.onClick.RemoveListener(Open);
        if (automaticButton != null) automaticButton.onClick.RemoveListener(Automatic);
        if (applyButton != null) applyButton.onClick.RemoveListener(Apply);
        if (backButton != null) backButton.onClick.RemoveListener(Cancel);
        if (panel != null) panel.SetActive(false);
    }

    void Start()
    {
        if (!ScreenAreaSettings.TryLoad(out _)) Open();
    }

    void Reload()
    {
        screenSize = new Vector2Int(Screen.width, Screen.height);
        hasSaved = ScreenAreaSettings.TryLoad(out saved);
        if (!hasSaved) saved = Vector4.zero;
        draft = hasSaved ? saved : SuggestedInsets();
        lastNative = ScreenAreaMath.NativeArea();
        RefreshPreview();
    }

    void Update()
    {
        if (screenSize.x != Screen.width || screenSize.y != Screen.height)
            Reload(); // Cancel the uncommitted draft when orientation/resolution changes.
        Rect native = ScreenAreaMath.NativeArea();
        if (lastNative != native)
        {
            lastNative = native;
            RefreshPreview();
        }
        if (panel != null && panel.activeSelf && Input.GetKeyDown(KeyCode.Escape)) Cancel();
    }

    public void Open()
    {
        if (panel == null || selection == null) return;
        Reload();
        panel.SetActive(true);
        Canvas.ForceUpdateCanvases();
        RefreshPreview();
    }

    public void Automatic()
    {
        draft = SuggestedInsets();
        // Inspector navigation events may hide the panel before this listener runs.
        if (panel != null) panel.SetActive(true);
        RefreshPreview();
    }

    public void Apply()
    {
        // Persistent Inspector events execute before AddListener callbacks. Saving
        // must still work when those events have already closed the overlay.
        if (panel == null || !ScreenAreaMath.IsValid(draft)) return;
        saved = draft;
        hasSaved = true;
        ScreenAreaSettings.Save(saved);
        panel.SetActive(false);
    }

    public void Cancel()
    {
        draft = saved;
        if (panel != null) panel.SetActive(false);
    }

    public Vector4 Draft { get { return draft; } }

    public void DragEdge(int edge, Vector4 initial, Vector2 delta)
    {
        if (panel == null || !panel.activeSelf) return;
        draft = ScreenAreaMath.MoveEdge(initial, ScreenAreaMath.FullScreen, edge, delta);
        RefreshPreview();
    }

    Vector4 SuggestedInsets()
    {
        if (safeArea != null && safeArea.TryGetComponent<Crystal.SafeArea>(out var adapter))
            return ScreenAreaMath.FromPixels(adapter.GetAutomaticArea(), Screen.width, Screen.height);
        return ScreenAreaMath.FromRect(ScreenAreaMath.NativeArea());
    }

    void RefreshPreview()
    {
        Rect native = ScreenAreaMath.NativeArea();
        Rect area = ScreenAreaMath.Resolve(ScreenAreaMath.FullScreen, draft);
        if (selection != null) Place(selection, area);
        if (controls != null)
        {
            controls.anchorMin = controls.anchorMax = ParentAnchor(controls, native.center);
            controls.anchoredPosition = Vector2.zero;
        }
        if (shades == null || shades.Length != 4) return;
        if (shades[0] != null) Place(shades[0], Rect.MinMaxRect(0, 0, area.xMin, 1));
        if (shades[1] != null) Place(shades[1], Rect.MinMaxRect(area.xMax, 0, 1, 1));
        if (shades[2] != null) Place(shades[2], Rect.MinMaxRect(area.xMin, area.yMax, area.xMax, 1));
        if (shades[3] != null) Place(shades[3], Rect.MinMaxRect(area.xMin, 0, area.xMax, area.yMin));
    }

    static void Place(RectTransform target, Rect area)
    {
        target.anchorMin = ParentAnchor(target, area.min);
        target.anchorMax = ParentAnchor(target, area.max);
        target.offsetMin = target.offsetMax = Vector2.zero;
    }

    static Vector2 ParentAnchor(RectTransform target, Vector2 screenPoint)
    {
        var parent = target.parent as RectTransform;
        if (parent == null || parent.rect.width <= 0 || parent.rect.height <= 0) return screenPoint;
        var canvas = target.GetComponentInParent<Canvas>();
        var root = canvas != null ? canvas.rootCanvas : null;
        Camera camera = root != null && root.renderMode != RenderMode.ScreenSpaceOverlay ? root.worldCamera : null;
        Vector2 pixels = Vector2.Scale(screenPoint, new Vector2(Screen.width, Screen.height));
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, pixels, camera, out var local))
            return screenPoint;
        // Saved bounds use the full display, even when an ancestor is inside SafeArea.
        return new Vector2((local.x - parent.rect.xMin) / parent.rect.width,
            (local.y - parent.rect.yMin) / parent.rect.height);
    }
}

