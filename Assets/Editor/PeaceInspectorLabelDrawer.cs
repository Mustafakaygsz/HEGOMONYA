using UnityEditor;
using UnityEngine;

[CustomPropertyDrawer(typeof(PeaceInspectorLabelAttribute))]
public sealed class PeaceInspectorLabelDrawer : PropertyDrawer
{
    public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
    {
        float line = EditorGUIUtility.singleLineHeight;
        if (!CanExpand(property)) return line;
        if (!property.isExpanded) return line;

        float height = line;
        float spacing = EditorGUIUtility.standardVerticalSpacing;
        SerializedProperty iterator = property.Copy();
        SerializedProperty end = iterator.GetEndProperty();
        bool enterChildren = true;
        while (iterator.NextVisible(enterChildren) && !SerializedProperty.EqualContents(iterator, end))
        {
            enterChildren = false;
            height += spacing + EditorGUI.GetPropertyHeight(iterator, true);
        }
        return height;
    }

    public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
    {
        var peaceLabel = (PeaceInspectorLabelAttribute)attribute;
        GUIContent translatedLabel = new GUIContent(peaceLabel.displayName, label.tooltip);
        EditorGUI.BeginProperty(position, translatedLabel, property);

        switch (property.propertyType)
        {
            case SerializedPropertyType.ObjectReference:
                property.objectReferenceValue = EditorGUI.ObjectField(
                    position, translatedLabel, property.objectReferenceValue, fieldInfo.FieldType, true);
                break;
            case SerializedPropertyType.String:
                property.stringValue = EditorGUI.TextField(position, translatedLabel, property.stringValue);
                break;
            case SerializedPropertyType.Color:
                property.colorValue = EditorGUI.ColorField(position, translatedLabel, property.colorValue);
                break;
            default:
                DrawFoldoutAndChildren(position, property, translatedLabel);
                break;
        }

        EditorGUI.EndProperty();
    }

    static bool CanExpand(SerializedProperty property) =>
        property.isArray || property.propertyType == SerializedPropertyType.Generic;

    static void DrawFoldoutAndChildren(Rect position, SerializedProperty property, GUIContent label)
    {
        float line = EditorGUIUtility.singleLineHeight;
        Rect foldoutRect = new Rect(position.x, position.y, position.width, line);
        property.isExpanded = EditorGUI.Foldout(foldoutRect, property.isExpanded, label, true);
        if (!property.isExpanded) return;

        float spacing = EditorGUIUtility.standardVerticalSpacing;
        float y = position.y + line + spacing;
        int originalIndent = EditorGUI.indentLevel;
        EditorGUI.indentLevel++;

        SerializedProperty iterator = property.Copy();
        SerializedProperty end = iterator.GetEndProperty();
        bool enterChildren = true;
        while (iterator.NextVisible(enterChildren) && !SerializedProperty.EqualContents(iterator, end))
        {
            enterChildren = false;
            float childHeight = EditorGUI.GetPropertyHeight(iterator, true);
            EditorGUI.PropertyField(
                new Rect(position.x, y, position.width, childHeight), iterator, true);
            y += childHeight + spacing;
        }

        EditorGUI.indentLevel = originalIndent;
    }
}
