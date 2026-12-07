using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

[CustomEditor(typeof(PolygonCanvasRaycastFilter))]
public sealed class PolygonCanvasRaycastFilterEditor : Editor
{
    private static readonly Color OutlineColor = new Color(0.05f, 1f, 1f, 1f);
    private SerializedProperty pointsProperty;
    private bool editInScene;
    private bool showCoordinates;
    private bool showPreview;
    private bool previousToolsHidden;

    private void OnEnable()
    {
        pointsProperty = serializedObject.FindProperty("points");
        SetSceneEditing(true);
    }
    private void OnDisable() { SetSceneEditing(false); }

    public override void OnInspectorGUI()
    {
        serializedObject.Update();
        PolygonCanvasRaycastFilter filter = target as PolygonCanvasRaycastFilter;
        if (filter == null || pointsProperty == null) { return; }

        EditorGUILayout.HelpBox("Scene sekmesinde butonun üzerindeki camgöbeği P1–P4 noktalarını tutup sürükle. Renkli alan butonun tıklanabilir bölgesidir. Butonu seçtiğinde düzenleme otomatik açılır; Ctrl+Z ile geri alabilirsin.", MessageType.Info);
        if (GUILayout.Button(editInScene ? "Köşe düzenlemeyi kapat" : "Scene köşelerini düzenle"))
        {
            SetSceneEditing(!editInScene);
            if (editInScene && SceneView.lastActiveSceneView != null) { SceneView.lastActiveSceneView.Focus(); }
        }
        showPreview = EditorGUILayout.Foldout(showPreview, "Inspector önizlemesi (isteğe bağlı)", true);
        if (showPreview) { DrawPreview(filter.GetComponent<RectTransform>()); }
        if (GUILayout.Button("Dört köşeyi dikdörtgene sıfırla"))
        {
            pointsProperty.arraySize = 4;
            pointsProperty.GetArrayElementAtIndex(0).vector2Value = new Vector2(0f, 0f);
            pointsProperty.GetArrayElementAtIndex(1).vector2Value = new Vector2(1f, 0f);
            pointsProperty.GetArrayElementAtIndex(2).vector2Value = new Vector2(1f, 1f);
            pointsProperty.GetArrayElementAtIndex(3).vector2Value = new Vector2(0f, 1f);
            SceneView.RepaintAll();
        }
        showCoordinates = EditorGUILayout.Foldout(showCoordinates, "Köşe koordinatları", true);
        if (showCoordinates)
        {
            for (int i = 0; i < pointsProperty.arraySize; i++)
            {
                SerializedProperty point = pointsProperty.GetArrayElementAtIndex(i);
                EditorGUI.BeginChangeCheck();
                Vector2 value = EditorGUILayout.Vector2Field($"P{i + 1}", point.vector2Value);
                if (EditorGUI.EndChangeCheck())
                {
                    point.vector2Value = new Vector2(Mathf.Clamp01(value.x), Mathf.Clamp01(value.y));
                }
            }
        }
        if (serializedObject.ApplyModifiedProperties()) { SceneView.RepaintAll(); }
        DrawWarnings(filter);
    }

    private void SetSceneEditing(bool enabled)
    {
        if (editInScene == enabled) { return; }
        if (enabled) { previousToolsHidden = Tools.hidden; Tools.hidden = true; }
        else { Tools.hidden = previousToolsHidden; }
        editInScene = enabled;
        SceneView.RepaintAll();
    }

    private void DrawPreview(RectTransform rectTransform)
    {
        Rect preview = GUILayoutUtility.GetRect(80f, 190f, GUILayout.ExpandWidth(true));
        EditorGUI.DrawRect(preview, new Color(0.12f, 0.13f, 0.15f));
        Rect area = new Rect(preview.x + 24f, preview.y + 24f, preview.width - 48f, preview.height - 48f);
        float aspect = rectTransform != null && rectTransform.rect.height > 0f && rectTransform.rect.width > 0f
            ? rectTransform.rect.width / rectTransform.rect.height : 2.5f;
        float width = Mathf.Min(area.width, area.height * aspect);
        float height = width / aspect;
        Rect shape = new Rect(area.center.x - width / 2f, area.center.y - height / 2f, width, height);
        if (shape.width <= 0f || shape.height <= 0f) { return; }
        int count = pointsProperty.arraySize;
        Vector3[] path = new Vector3[count + 1];
        for (int i = 0; i < count; i++)
        {
            Vector2 point = pointsProperty.GetArrayElementAtIndex(i).vector2Value;
            path[i] = new Vector3(shape.xMin + point.x * shape.width, shape.yMax - point.y * shape.height, 0f);
        }
        if (count > 0) { path[count] = path[0]; }
        Handles.BeginGUI();
        using (new Handles.DrawingScope(OutlineColor))
        {
            if (count >= 2) { Handles.DrawAAPolyLine(3f, path); }
            for (int i = 0; i < count; i++) { Handles.DrawSolidDisc(path[i], Vector3.forward, 6f); }
        }
        Handles.EndGUI();
        Event current = Event.current;
        for (int i = 0; i < count; i++)
        {
            Vector2 position = path[i];
            GUI.Label(new Rect(position.x + 8f, position.y - 18f, 38f, 18f), $"P{i + 1}");
            int control = GUIUtility.GetControlID("PolygonCorner".GetHashCode() + i, FocusType.Passive);
            EventType type = current.GetTypeForControl(control);
            if (type == EventType.MouseDown && current.button == 0 && (current.mousePosition - position).sqrMagnitude <= 144f)
            {
                GUIUtility.hotControl = control;
                current.Use();
            }
            else if (type == EventType.MouseDrag && GUIUtility.hotControl == control)
            {
                pointsProperty.GetArrayElementAtIndex(i).vector2Value = new Vector2(
                    Mathf.Clamp01((current.mousePosition.x - shape.xMin) / shape.width),
                    Mathf.Clamp01((shape.yMax - current.mousePosition.y) / shape.height));
                serializedObject.ApplyModifiedProperties();
                SceneView.RepaintAll();
                Repaint();
                current.Use();
            }
            else if (type == EventType.MouseUp && GUIUtility.hotControl == control)
            {
                GUIUtility.hotControl = 0;
                current.Use();
            }
        }
    }

    private static void DrawWarnings(PolygonCanvasRaycastFilter filter)
    {
        if (!filter.HasValidPolygon())
        {
            EditorGUILayout.HelpBox("Köşeler çakışıyor, kenarlar kesişiyor veya alan sıfır. Noktaları sırayla şeklin çevresine yerleştir; bu şekil tıklama kabul etmez.", MessageType.Warning);
        }
        RectTransform rectTransform = filter.GetComponent<RectTransform>();
        if (rectTransform != null && (rectTransform.rect.width <= 0f || rectTransform.rect.height <= 0f))
        {
            EditorGUILayout.HelpBox("RectTransform alanı sıfır. Önizlemede köşeleri ayarlayabilirsin; Scene tutamaçları ve tıklama için butonun layout tarafından boyutlandırılmış olması gerekir.", MessageType.Warning);
        }
        bool hasRaycastGraphic = false;
        foreach (Graphic graphic in filter.GetComponentsInChildren<Graphic>(true))
        {
            if (graphic != null && graphic.raycastTarget) { hasRaycastGraphic = true; break; }
        }
        if (!hasRaycastGraphic)
        {
            EditorGUILayout.HelpBox("Butonda veya alt objesinde Raycast Target açık bir Graphic (Image / SVG Image) bulunmalı.", MessageType.Warning);
        }
    }

    private void OnSceneGUI()
    {
        PolygonCanvasRaycastFilter filter = target as PolygonCanvasRaycastFilter;
        if (filter == null || pointsProperty == null) { return; }
        RectTransform rectTransform = filter.GetComponent<RectTransform>();
        if (rectTransform == null || rectTransform.rect.width <= 0f || rectTransform.rect.height <= 0f) { return; }
        serializedObject.Update();
        Rect rect = rectTransform.rect;
        int count = pointsProperty.arraySize;
        Vector3[] path = new Vector3[count + 1];
        for (int i = 0; i < count; i++)
        {
            Vector2 point = pointsProperty.GetArrayElementAtIndex(i).vector2Value;
            path[i] = rectTransform.TransformPoint(new Vector3(rect.xMin + point.x * rect.width, rect.yMin + point.y * rect.height, 0f));
        }
        if (count > 0) { path[count] = path[0]; }
        UnityEngine.Rendering.CompareFunction previousZTest = Handles.zTest;
        Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
        try
        {
            if (filter.HasValidPolygon()) { DrawSceneFill(path, count); }
            using (new Handles.DrawingScope(OutlineColor))
            {
                if (count >= 2) { Handles.DrawAAPolyLine(4f, path); }
                for (int i = 0; i < count; i++)
                {
                    float size = HandleUtility.GetHandleSize(path[i]) * 0.07f;
                    Handles.Label(path[i] + rectTransform.up * size, $"P{i + 1}");
                    if (!editInScene)
                    {
                        if (Event.current.type == EventType.Repaint)
                        {
                            Handles.DotHandleCap(0, path[i], rectTransform.rotation, size, EventType.Repaint);
                        }
                        continue;
                    }
                    EditorGUI.BeginChangeCheck();
                    Vector3 moved = Handles.Slider2D(path[i], rectTransform.forward, rectTransform.right, rectTransform.up,
                        size, Handles.DotHandleCap, Vector2.zero);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Vector3 local = rectTransform.InverseTransformPoint(moved);
                        pointsProperty.GetArrayElementAtIndex(i).vector2Value = new Vector2(
                            Mathf.Clamp01((local.x - rect.xMin) / rect.width), Mathf.Clamp01((local.y - rect.yMin) / rect.height));
                    }
                }
            }
        }
        finally { Handles.zTest = previousZTest; }
        if (serializedObject.ApplyModifiedProperties())
        {
            Repaint();
            SceneView.RepaintAll();
        }
    }

    private void DrawSceneFill(Vector3[] path, int count)
    {
        // Split a quad through its reflex corner so concave areas are shown accurately.
        if (count != 3 && count != 4) { return; }
        using (new Handles.DrawingScope(new Color(0.05f, 1f, 1f, 0.14f)))
        {
            if (count == 3)
            {
                Handles.DrawAAConvexPolygon(path[0], path[1], path[2]);
                return;
            }

            float twiceArea = 0f;
            for (int i = 0; i < count; i++)
            {
                Vector2 a = pointsProperty.GetArrayElementAtIndex(i).vector2Value;
                Vector2 b = pointsProperty.GetArrayElementAtIndex((i + 1) % count).vector2Value;
                twiceArea += a.x * b.y - a.y * b.x;
            }

            int start = 0;
            for (int i = 0; i < count; i++)
            {
                Vector2 before = pointsProperty.GetArrayElementAtIndex((i + count - 1) % count).vector2Value;
                Vector2 corner = pointsProperty.GetArrayElementAtIndex(i).vector2Value;
                Vector2 after = pointsProperty.GetArrayElementAtIndex((i + 1) % count).vector2Value;
                Vector2 incoming = corner - before;
                Vector2 outgoing = after - corner;
                float turn = incoming.x * outgoing.y - incoming.y * outgoing.x;
                if (turn * twiceArea < 0f) { start = i; break; }
            }

            Handles.DrawAAConvexPolygon(path[start], path[(start + 1) % count], path[(start + 2) % count]);
            Handles.DrawAAConvexPolygon(path[start], path[(start + 2) % count], path[(start + 3) % count]);
        }
    }
}
