using UnityEditor;
using UnityEngine;

[CustomPropertyDrawer(typeof(NewGameUIManager.BuildingRow))]
public sealed class BuildingRowReferenceDrawer : PropertyDrawer
{
    static readonly string[] BuildingNames =
    {
        "Liman", "Deniz Feneri", "Kale", "Ordugah",
        "Gözetleme Kulesi", "Ordu Kampı", "Çiftlik"
    };

    public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
    {
        float height = EditorGUIUtility.singleLineHeight * 10 + EditorGUIUtility.standardVerticalSpacing * 9;
        return property.isExpanded ? height : EditorGUIUtility.singleLineHeight;
    }

    public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
    {
        var kind = property.FindPropertyRelative("kind");
        var nameText = property.FindPropertyRelative("nameText");
        var buildButton = property.FindPropertyRelative("buildButton");
        var upgradeButton = property.FindPropertyRelative("upgradeButton");
        var demolishButton = property.FindPropertyRelative("demolishButton");
        var levelText = property.FindPropertyRelative("levelText");
        var costText = property.FindPropertyRelative("costText");
        var researchRequirementText = property.FindPropertyRelative("researchRequirementText");
        var researchLockObject = property.FindPropertyRelative("researchLockObject");

        int index = Mathf.Clamp(kind.enumValueIndex, 0, BuildingNames.Length - 1);
        property.isExpanded = EditorGUI.Foldout(
            new Rect(position.x, position.y, position.width, EditorGUIUtility.singleLineHeight),
            property.isExpanded, BuildingNames[index], true);
        if (!property.isExpanded) return;

        EditorGUI.indentLevel++;
        float line = EditorGUIUtility.singleLineHeight;
        float gap = EditorGUIUtility.standardVerticalSpacing;
        float y = position.y + line + gap;
        Field("Bina Türü", kind);
        Field(BuildingNames[Mathf.Clamp(kind.enumValueIndex, 0, BuildingNames.Length - 1)] + " adı ve seviyesi (TMP)", nameText);
        Field("İnşa et butonu", buildButton);
        Field("Yükselt butonu", upgradeButton);
        Field("Yık butonu", demolishButton);
        Field("Ayrı seviye / durum yazısı (TMP, isteğe bağlı)", levelText);
        Field("Maliyet yazısı (TMP)", costText);
        Field("Sonraki seviye için gereken AR-GE (TMP)", researchRequirementText);
        Field("AR-GE yetersizken açılacak obje", researchLockObject);
        EditorGUI.indentLevel--;

        void Field(string fieldLabel, SerializedProperty field)
        {
            EditorGUI.PropertyField(new Rect(position.x, y, position.width, line), field, new GUIContent(fieldLabel));
            y += line + gap;
        }
    }
}
