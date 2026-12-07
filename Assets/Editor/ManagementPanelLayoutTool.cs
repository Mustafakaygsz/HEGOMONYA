using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

public static class ManagementPanelLayoutTool
{
    const float RowHeight = 74f;
    const float RowSpacing = 8f;
    const float LeftColumnWidth = 320f;
    const float FeedLeftOffset = 340f;

    [MenuItem("Tools/Hegemonya/Panel 9 Yonetim Layout Sabitle")]
    public static void FixManagementPanelLayout()
    {
        NewGameUIManager ui = Object.FindObjectOfType<NewGameUIManager>();
        if (ui == null)
        {
            return;
        }

        SerializedObject serializedUi = new SerializedObject(ui);
        SerializedProperty managementPanel = serializedUi.FindProperty("yonetimPaneli");
        SerializedProperty taxSliderProperty = managementPanel != null
            ? managementPanel.FindPropertyRelative("taxSlider")
            : null;
        Slider taxSlider = taxSliderProperty != null ? taxSliderProperty.objectReferenceValue as Slider : null;
        GameObject panel = FindManagementRoot(taxSlider != null ? taxSlider.transform : ui.transform);
        if (panel == null)
        {
            return;
        }

        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("Panel 9 Yonetim Layout Sabitle");

        RectTransform panelRect = panel.GetComponent<RectTransform>();
        ConfigurePanel(panelRect);

        ConfigureRow(panel.transform, new[] { "Vergi" }, new[] { "Vergi_bottombar" }, new[] { "VERGI_slidernav", "VERGİ_slidernav" }, 0);
        ConfigureRow(panel.transform, new[] { "Yatirim", "Yatırım" }, new[] { "Yatirim_bottombar", "Yatırım_bottombar" }, new[] { "YATIRIM_slidernav" }, 1);
        ConfigureRow(panel.transform, new[] { "Nufus", "Nüfus" }, new[] { "Nufus_bottombar", "Nüfus_bottombar" }, new[] { "NUFUS_slidernav", "NÜFUS_slidernav" }, 2);
        ConfigureRow(panel.transform, new[] { "Burokrasi", "Bürokrasi" }, new[] { "Burokrasi_bottombar", "Bürokrasi_bottombar" }, new[] { "BUROKRASI_slidernav", "BÜROKRASİ_slidernav" }, 3);
        ConfigureRow(panel.transform, new[] { "Askeri" }, new[] { "Askeri_bottombar" }, new[] { "ASKERI_slidernav", "ASKERİ_slidernav" }, 4);

        EditorUtility.SetDirty(ui);
        EditorUtility.SetDirty(panel);
        if (panel.scene.IsValid())
            EditorSceneManager.MarkSceneDirty(panel.scene);

        Undo.CollapseUndoOperations(group);
    }

    static GameObject FindManagementRoot(Transform start)
    {
        for (Transform candidate = start; candidate != null; candidate = candidate.parent)
        {
            if (FindDeep(candidate, new[] { "Vergi" }) != null &&
                FindDeep(candidate, new[] { "Askeri" }) != null)
                return candidate.gameObject;
        }
        return null;
    }

    static void ConfigurePanel(RectTransform panel)
    {
        if (panel == null) return;
        Undo.RecordObject(panel, "Configure Panel 9");

        VerticalLayoutGroup vertical = GetOrAdd<VerticalLayoutGroup>(panel.gameObject);
        Undo.RecordObject(vertical, "Configure Panel 9 Vertical Layout");
        vertical.childAlignment = TextAnchor.UpperLeft;
        vertical.spacing = RowSpacing;
        vertical.padding = new RectOffset(0, 0, 0, 0);
        vertical.childControlWidth = true;
        vertical.childControlHeight = false;
        vertical.childForceExpandWidth = true;
        vertical.childForceExpandHeight = false;
    }

    static void ConfigureRow(Transform panel, string[] rowNames, string[] bottomBarNames, string[] sliderNames, int rowIndex)
    {
        Transform row = FindDeep(panel, rowNames);
        if (row == null) return;

        RectTransform rowRect = row as RectTransform;
        if (rowRect == null) return;
        Undo.RecordObject(rowRect, "Configure Panel 9 Row");
        rowRect.anchorMin = new Vector2(0f, 1f);
        rowRect.anchorMax = new Vector2(1f, 1f);
        rowRect.pivot = new Vector2(0.5f, 1f);
        rowRect.anchoredPosition = new Vector2(0f, -rowIndex * (RowHeight + RowSpacing));
        rowRect.sizeDelta = new Vector2(0f, RowHeight);

        LayoutElement rowLayout = GetOrAdd<LayoutElement>(row.gameObject);
        Undo.RecordObject(rowLayout, "Configure Panel 9 Row Layout");
        rowLayout.minHeight = RowHeight;
        rowLayout.preferredHeight = RowHeight;
        rowLayout.flexibleHeight = 0f;

        Transform bottomBar = FindDeep(row, bottomBarNames);
        Transform sliderNav = FindDeep(row, sliderNames);
        Transform feedNav = FindFeedNav(row);

        ConfigureLeftColumn(bottomBar as RectTransform);
        ConfigureSlider(sliderNav as RectTransform);
        ConfigureFeed(feedNav as RectTransform);
    }

    static void ConfigureLeftColumn(RectTransform rect)
    {
        if (rect == null) return;
        Undo.RecordObject(rect, "Configure Left Column");
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = new Vector2(LeftColumnWidth, 0f);
    }

    static void ConfigureSlider(RectTransform rect)
    {
        if (rect == null) return;
        Undo.RecordObject(rect, "Configure Slider Nav");
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.anchoredPosition = new Vector2(0f, 8f);
        rect.sizeDelta = new Vector2(0f, 24f);
    }

    static void ConfigureFeed(RectTransform rect)
    {
        if (rect == null) return;
        Undo.RecordObject(rect, "Configure Feed Column");
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.offsetMin = new Vector2(FeedLeftOffset, 0f);
        rect.offsetMax = new Vector2(0f, 0f);

        HorizontalLayoutGroup horizontal = GetOrAdd<HorizontalLayoutGroup>(rect.gameObject);
        Undo.RecordObject(horizontal, "Configure Feed Horizontal Layout");
        horizontal.childAlignment = TextAnchor.MiddleLeft;
        horizontal.spacing = 18f;
        horizontal.padding = new RectOffset(0, 0, 0, 0);
        horizontal.childControlWidth = false;
        horizontal.childControlHeight = true;
        horizontal.childForceExpandWidth = false;
        horizontal.childForceExpandHeight = false;

        TMP_Text[] texts = rect.GetComponentsInChildren<TMP_Text>(true);
        for (int i = 0; i < texts.Length; i++)
        {
            TMP_Text text = texts[i];
            Undo.RecordObject(text, "Configure Feed Text");
            text.enableAutoSizing = false;
            text.enableWordWrapping = false;
            text.overflowMode = TextOverflowModes.Ellipsis;
            text.alignment = TextAlignmentOptions.MidlineLeft;

            LayoutElement layout = GetOrAdd<LayoutElement>(text.gameObject);
            Undo.RecordObject(layout, "Configure Feed Text Layout");
            layout.minHeight = RowHeight;
            layout.preferredHeight = RowHeight;
            layout.flexibleHeight = 0f;
            layout.minWidth = IsEffectText(text.name) ? 70f : 210f;
            layout.preferredWidth = IsEffectText(text.name) ? 70f : 210f;
            layout.flexibleWidth = 0f;
        }
    }

    static bool IsEffectText(string name)
    {
        return name != null && name.ToLowerInvariant().Contains("etki");
    }

    static Transform FindFeedNav(Transform row)
    {
        Transform[] all = row.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++)
        {
            string lower = all[i].name.ToLowerInvariant();
            if (lower.Contains("feednav"))
                return all[i];
        }
        return null;
    }

    static Transform FindDeep(Transform root, params string[] names)
    {
        if (root == null || names == null) return null;
        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++)
        {
            for (int n = 0; n < names.Length; n++)
            {
                if (all[i].name == names[n])
                    return all[i];
            }
        }
        return null;
    }

    static T GetOrAdd<T>(GameObject go) where T : Component
    {
        T component = go.GetComponent<T>();
        if (component != null) return component;
        return Undo.AddComponent<T>(go);
    }
}
