using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(CountryLabelManager))]
[CanEditMultipleObjects]
public class CountryLabelManagerEditor : Editor
{
    public override void OnInspectorGUI()
    {
        serializedObject.Update();

        EditorGUILayout.LabelField("Kaynaklar", EditorStyles.boldLabel);
        Draw("mapManager", "Harita Yöneticisi");
        Draw("countryManager", "Ülke Yöneticisi");
        Draw("mapQuadTransform", "Harita Quad Dönüşümü");
        Draw("labelFont", "Etiket Fontu");

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Yerleşim Kalitesi", EditorStyles.boldLabel);
        Draw("coverageGridWidth", "Kaplama Izgara Genişliği");
        Draw("maskPaddingCells", "Sınır Güvenlik Payı (Hücre)");
        Draw("rectanglePaddingRatio", "Dikdörtgen İç Pay Oranı");
        Draw("minimumComponentAreaShare", "Minimum Bileşen Alan Oranı");
        Draw("maximumComponentsToEvaluate", "İncelenecek En Fazla Kara Parçası");
        Draw("maximumTiltDegrees", "Maksimum Eğim");
        Draw("angleStepDegrees", "Açı Tarama Adımı");
        Draw("horizontalPreference", "Yatay Okuma Tercihi");

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Uzun ve İnce Ülkeler", EditorStyles.boldLabel);
        Draw("elongatedAxisRatioThreshold", "Minimum PCA Eksen Oranı");
        Draw("elongatedBackboneRatioThreshold", "Minimum İzdüşüm L² / Alan Oranı");
        Draw("elongatedMaximumFillRatio", "Maksimum Sınır Kutusu Doluluk Oranı");
        Draw("elongatedLengthPaddingRatio", "Koridor Boyu Kullanım Oranı");
        Draw("elongatedMaximumCharacterSpacing", "Maksimum Harf Aralığı");
        Draw("elongatedMaximumTiltDegrees", "Uzun Ülkelerde Maksimum Eğim");

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Dengeli Yerleşim ve Deniz Payı", EditorStyles.boldLabel);
        Draw("balancedCharacterSpacing", "Dengeli Harf Aralığı Üst Sınırı");
        Draw("allowBalancedLines", "Dengeli Çok Satırlı Adlar");
        Draw("allowCoastalOverflow", "Ada ve Dar Kıyılarda Deniz Payı");
        Draw("coastalOverflowCells", "Denize Taşma Sınırı (Hücre)");
        Draw("minimumLandCoverage", "Zarfın Minimum Kara Oranı");

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Kamera ve Yumuşak Geçiş", EditorStyles.boldLabel);
        Draw("labelCamera", "Kamera (Boşsa Ana Kamera)");
        Draw("nearHiddenRatio", "Yakınlaşınca Tamamen Gizli — Görüş / Harita Yüksekliği");
        Draw("nearVisibleRatio", "Uzaklaşınca Tamamen Görünür — Görüş / Harita Yüksekliği");
        Draw("fadeDuration", "Solma Süresi (Saniye)");

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Yazı", EditorStyles.boldLabel);
        Draw("minimumFontSize", "Minimum Font Boyutu");
        Draw("maximumFontSize", "Maksimum Font Boyutu");
        Draw("textColor", "Yazı Rengi");
        Draw("outlineColor", "Kontur Rengi");
        Draw("outlineWidth", "Kontur Kalınlığı");
        Draw("labelDepth", "Etiket Derinliği");

        serializedObject.ApplyModifiedProperties();
    }

    void Draw(string propertyName, string label, bool includeChildren = false)
    {
        SerializedProperty property = serializedObject.FindProperty(propertyName);
        if (property != null)
            EditorGUILayout.PropertyField(property, new GUIContent(label), includeChildren);
    }
}
