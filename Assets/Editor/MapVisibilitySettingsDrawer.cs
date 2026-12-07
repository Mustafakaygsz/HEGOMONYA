using UnityEditor;
using UnityEngine;

[CustomPropertyDrawer(typeof(MapVisibilitySettings))]
public sealed class MapVisibilitySettingsDrawer : PropertyDrawer
{
    const float HelpHeight = 76f;
    const float MinimumWeatherWindow = .001f;

    public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
    {
        float line = EditorGUIUtility.singleLineHeight;
        float gap = EditorGUIUtility.standardVerticalSpacing;
        if (!property.isExpanded) return line;
        return line + gap + HelpHeight + gap + 6f * (line + gap)
            + EditorGUI.GetPropertyHeight(property.FindPropertyRelative("maximumAtmosphereOpacity"), true) + gap
            + EditorGUI.GetPropertyHeight(property.FindPropertyRelative("outerBorders"), true) + gap;
    }

    public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
    {
        EditorGUI.BeginProperty(position, label, property);
        float gap = EditorGUIUtility.standardVerticalSpacing;
        var row = new Rect(position.x, position.y, position.width, EditorGUIUtility.singleLineHeight);
        property.isExpanded = EditorGUI.Foldout(row, property.isExpanded, label, true);
        if (property.isExpanded)
        {
            row.y += row.height + gap;
            row.height = HelpHeight;
            EditorGUI.HelpBox(row, "Yalnızca iki mesafeyi ayarla. 0 = yakın, 1 = uzak. Ülke yazıları ve ticaret birlikte; iç sınırlar, askerler ve binalar birlikte açılır/kapanır. Hava durumu arayı otomatik doldurur. Mevcut geçiş yumuşaklığı korunur; Play Mode'da canlı uygulanır.", MessageType.Info);
            row.y += row.height + gap;
            row.height = EditorGUIUtility.singleLineHeight;

            var country = property.FindPropertyRelative("countryLabels");
            var details = property.FindPropertyRelative("troops");
            var countryRange = Read(country);
            var detailRange = Read(details);
            float detailHalfWidth = (detailRange.start - detailRange.end) * .5f;
            float countryHalfWidth = (countryRange.start - countryRange.end) * .5f;
            DrawDistance(ref row, country, "Ülke Yazıları + Ticaret Mesafesi",
                Mathf.Min(1f - countryHalfWidth, detailRange.start + MinimumWeatherWindow + countryHalfWidth),
                1f - countryHalfWidth);
            countryRange = Read(country);
            DrawDistance(ref row, details, "İç Sınırlar + Askerler + Binalar Mesafesi",
                detailHalfWidth, Mathf.Max(detailHalfWidth, countryRange.end - MinimumWeatherWindow - detailHalfWidth));
            detailRange = Read(details);

            EditorGUI.LabelField(row, "Hava Belirme (Otomatik)", Format(countryRange));
            row.y += row.height + gap;
            EditorGUI.LabelField(row, "Hava Sönme (Otomatik)", Format(detailRange));
            row.y += row.height + gap;
            DrawProperty(ref row, property.FindPropertyRelative("maximumAtmosphereOpacity"));
            DrawProperty(ref row, property.FindPropertyRelative("outerBorders"));
        }
        EditorGUI.EndProperty();
    }

    static MapZoomTransition Read(SerializedProperty property)
    {
        float start = property.FindPropertyRelative("start").floatValue;
        float end = property.FindPropertyRelative("end").floatValue;
        return new MapZoomTransition(Mathf.Clamp01(Mathf.Max(start, end)), Mathf.Clamp01(Mathf.Min(start, end)));
    }

    static string Format(MapZoomTransition transition) => $"{transition.start:0.###} → {transition.end:0.###}";

    static void DrawDistance(ref Rect row, SerializedProperty property, string title, float minimum, float maximum)
    {
        float gap = EditorGUIUtility.standardVerticalSpacing;
        var transition = Read(property);
        float midpoint = (transition.start + transition.end) * .5f;
        EditorGUI.LabelField(row, title, EditorStyles.boldLabel);
        row.y += row.height + gap;
        EditorGUI.BeginChangeCheck();
        bool previousMixed = EditorGUI.showMixedValue;
        EditorGUI.showMixedValue = property.hasMultipleDifferentValues;
        float distance = EditorGUI.Slider(row, GUIContent.none, midpoint, minimum, maximum);
        EditorGUI.showMixedValue = previousMixed;
        if (EditorGUI.EndChangeCheck())
        {
            float halfWidth = (transition.start - transition.end) * .5f;
            property.FindPropertyRelative("start").floatValue = distance + halfWidth;
            property.FindPropertyRelative("end").floatValue = distance - halfWidth;
        }
        row.y += row.height + gap;
    }

    static void DrawProperty(ref Rect row, SerializedProperty property)
    {
        row.height = EditorGUI.GetPropertyHeight(property, true);
        EditorGUI.PropertyField(row, property, true);
        row.y += row.height + EditorGUIUtility.standardVerticalSpacing;
        row.height = EditorGUIUtility.singleLineHeight;
    }
}
