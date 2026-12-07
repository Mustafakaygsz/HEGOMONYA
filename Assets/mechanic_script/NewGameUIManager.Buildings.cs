using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

public partial class NewGameUIManager
{
    [Serializable]
    public class BuildingRow
    {
        [InspectorName("Bina Türü")]
        public BuildingKind kind;
        [InspectorName("Bina Adı ve Seviye (TMP)")]
        [Tooltip("Örnek: Liman I, Liman II, Liman III. İnşa edilmemişse yalnız bina adı gösterilir.")]
        public TMP_Text nameText;
        [InspectorName("Bina İnşa Et Butonu")]
        public Button buildButton;
        [InspectorName("Bina Yükselt Butonu")]
        [Tooltip("Bina tamamlandıktan sonra yükseltme başlatır.")]
        public Button upgradeButton;
        [InspectorName("Bina Yık Butonu")]
        [Tooltip("Tamamlanmış binayı yıkar; altın iade edilmez.")]
        public Button demolishButton;
        [InspectorName("Ayrı Seviye / Durum Yazısı (TMP, İsteğe Bağlı)")]
        public TMP_Text levelText;
        [InspectorName("Bina Maliyeti (TMP)")]
        public TMP_Text costText;
        [InspectorName("Sonraki Seviye İçin Gereken AR-GE (TMP)")]
        public TMP_Text researchRequirementText;
        [InspectorName("AR-GE Yetersizken Açılacak Şart Objesi")]
        [Tooltip("Hazırladığın AR-GE texti ve ikonunu içeren mevcut obje. Puan yeterliyse veya bina son seviyedeyse kapanır.")]
        public GameObject researchLockObject;
        [NonSerialized] public TMP_Text buttonText;
        [NonSerialized] public UnityAction listener;
        [NonSerialized] public UnityAction upgradeListener;
        [NonSerialized] public UnityAction demolishListener;
    }
    [Header("Binalar")]
    [InspectorName("Bina Satırları")]
    [Tooltip("Her bina türü için mevcut TMP ve butonları buraya ata. Liste boşsa eski BinaAdi satırları aranır.")]
    [SerializeField] private List<BuildingRow> buildingRows = new List<BuildingRow>();
    [InspectorName("Tıklanan Vilayetin Adı (TMP)")]
    [SerializeField] private TMP_Text buildingProvinceText;
    [InspectorName("Bina İşlem Mesajı (TMP, İsteğe Bağlı)")]
    [SerializeField] private TMP_Text buildingFeedbackText;
    [Header("Üretim Vilayet Bilgileri")]
    [InspectorName("Tıklanan Vilayetin Ekonomisi (TMP)")]
    [Tooltip("Seçilen kara vilayetinin güncel ekonomisini gösterir.")]
    [SerializeField] private TMP_Text productionProvinceEconomyText;
    [InspectorName("Tıklanan Vilayetin Nüfusu (TMP)")]
    [Tooltip("Seçilen kara vilayetinin güncel nüfusunu gösterir.")]
    [SerializeField] private TMP_Text productionProvincePopulationText;
    Build buildingSource;

    public void ConnectBuildings(Build source)
    {
        DisconnectBuildings();
        buildingSource = source;
        if (buildingSource == null || !isActiveAndEnabled) return;
        if (buildingRows == null) buildingRows = new List<BuildingRow>();
        if (buildingRows.Count == 0)
        {
            // Saved scene rows still have duplicate names "Liman (n)". Identify by visible title.
            foreach (TMP_Text text in GetComponentsInChildren<TMP_Text>(true))
            {
                if (text.name != "BinaAdi" || !TryResolveBuilding(text.text, out var kind)) continue;
                Transform root = text.transform.parent != null ? text.transform.parent.parent : null;
                if (root == null) continue;
                Button button = root.GetComponentInChildren<Button>(true);
                if (button == null) continue;
                TMP_Text level = null;
                foreach (var label in root.GetComponentsInChildren<TMP_Text>(true))
                    if (label.name == "Binaseviyesi") level = label;
                buildingRows.Add(new BuildingRow { kind = kind, nameText = text, buildButton = button, levelText = level });
            }
        }
        foreach (var row in buildingRows)
        {
            if (row == null) continue;
            BuildingKind kind = row.kind;
            if (row.buildButton != null)
            {
                row.buttonText = row.buildButton.GetComponentInChildren<TMP_Text>(true);
                row.listener = () => StartBuilding(kind);
                row.buildButton.onClick.AddListener(row.listener);
            }
            if (row.upgradeButton != null)
            {
                row.upgradeListener = () => StartUpgrading(kind);
                row.upgradeButton.onClick.AddListener(row.upgradeListener);
            }
            if (row.demolishButton != null)
            {
                row.demolishListener = () => StartDemolishing(kind);
                row.demolishButton.onClick.AddListener(row.demolishListener);
            }
        }
        buildingSource.Changed += OnBuildingsChanged;
        RefreshBuildings();
    }

    void DisconnectBuildings()
    {
        if (buildingSource != null) buildingSource.Changed -= OnBuildingsChanged;
        if (buildingRows == null) { buildingSource = null; return; }
        foreach (var row in buildingRows)
            if (row != null && row.buildButton != null && row.listener != null)
            {
                row.buildButton.onClick.RemoveListener(row.listener);
                row.listener = null;
            }
        foreach (var row in buildingRows)
            if (row != null && row.upgradeButton != null && row.upgradeListener != null)
            {
                row.upgradeButton.onClick.RemoveListener(row.upgradeListener);
                row.upgradeListener = null;
            }
        foreach (var row in buildingRows)
            if (row != null && row.demolishButton != null && row.demolishListener != null)
            {
                row.demolishButton.onClick.RemoveListener(row.demolishListener);
                row.demolishListener = null;
            }
        buildingSource = null;
    }

    void OnBuildingsChanged()
    {
        if (TurnManager.Instance != null && TurnManager.Instance.IsPresentationRefreshSuppressed)
        {
            refreshPending = true;
            return;
        }
        RefreshManagementPanel();
        RefreshBuildings();
        RefreshMilitaryProduction();
    }

    void StartBuilding(BuildingKind kind)
    {
        if (buildingSource == null) { ShowFeedback("Bina işlemi şu anda hazır değil."); return; }
        SoundEffectManager.Play(SoundEffectManager.Effect.BuildingConstructUpgradeClick);
        bool success = buildingSource.TryBuild(selectedProvinceId, kind, PlayerTag, out string reason);
        ShowFeedback(success ? buildingSource.GetDefinition(kind)?.displayName + " inşası başladı." : "İnşa başlatılamadı: " + reason);
        RefreshBuildings();
    }

    void StartUpgrading(BuildingKind kind)
    {
        if (buildingSource == null) { ShowFeedback("Bina işlemi şu anda hazır değil."); return; }
        SoundEffectManager.Play(SoundEffectManager.Effect.BuildingConstructUpgradeClick);
        bool success = buildingSource.TryUpgrade(selectedProvinceId, kind, PlayerTag, out string reason);
        ShowFeedback(success ? buildingSource.GetDefinition(kind)?.displayName + " yükseltmesi başladı." : "Yükseltme başlatılamadı: " + reason);
        RefreshBuildings();
    }

    void StartDemolishing(BuildingKind kind)
    {
        if (buildingSource == null) { ShowFeedback("Bina işlemi şu anda hazır değil."); return; }
        bool success = buildingSource.TryDemolish(selectedProvinceId, kind, PlayerTag, out string reason);
        ShowFeedback(success ? buildingSource.GetDefinition(kind)?.displayName + " yıkıldı." : "Bina yıkılamadı: " + reason);
        RefreshAll();
    }

    void RefreshBuildings()
    {
        RefreshBuildingPointCosts();
        ProvinceData province = MapManager.Instance?.GetProvince(selectedProvinceId);
        SetText(buildingProvinceText, province != null && province.IsLand ? province.DisplayName : "Bir kara vilayeti seç");
        ProvinceRuntimeData runtime = province != null && province.IsLand
            ? EconomyManager.Instance?.GetProvince(province.id) : null;
        SetText(productionProvinceEconomyText, province != null && province.IsLand
            ? (runtime != null ? runtime.Economy : province.ekonomi).ToString("N0") : "—");
        SetText(productionProvincePopulationText, province != null && province.IsLand
            ? (runtime != null ? runtime.Population : province.nufus).ToString("N0") : "—");
        if (buildingSource == null || buildingRows == null) return;
        foreach (var row in buildingRows)
        {
            if (row == null) continue;
            var definition = buildingSource.GetDefinition(row.kind);
            if (definition == null) { SetInteractable(row.buildButton, false); continue; }
            int level = buildingSource.GetLevel(selectedProvinceId, row.kind);
            EconomyManager economy = EconomyManager.Instance;
            int targetLevel = level + 1;
            bool supported = targetLevel <= Build.GetMaxLevel(row.kind);
            string researchReason = "Ülkenin AR-GE kaydı hazır değil.";
            bool researched = supported && economy != null && economy.CheckBuildingResearch(PlayerTag, row.kind, targetLevel, out researchReason);
            SetText(row.researchRequirementText, supported
                ? ResearchRules.FormatScore(ResearchRules.BuildingThreshold(row.kind, targetLevel)) : "—");
            SetText(row.nameText, FormatBuildingName(definition.displayName, level));
            int turns = buildingSource.GetRemainingTurns(selectedProvinceId, row.kind);
            bool upgrading = buildingSource.IsUpgrading(selectedProvinceId, row.kind);
            bool canBuild = buildingSource.CanBuild(selectedProvinceId, row.kind, PlayerTag, out string reason);
            bool canUpgrade = level > 0 && turns == 0
                && buildingSource.CanUpgrade(selectedProvinceId, row.kind, PlayerTag, out _);
            bool isBusy = turns > 0;
            SetVisible(row.researchLockObject, province != null && province.IsLand && supported && !researched && !isBusy);
            SetButtonVisible(row.buildButton, level == 0 && !isBusy && researched);
            SetButtonVisible(row.upgradeButton, level > 0 && supported && !isBusy && researched);
            SetButtonVisible(row.demolishButton, level > 0 && !isBusy);
            SetInteractable(row.buildButton, canBuild);
            SetInteractable(row.upgradeButton, canUpgrade);
            SetInteractable(row.demolishButton, buildingSource.CanDemolish(selectedProvinceId, row.kind, PlayerTag, out _));
            SetText(row.buttonText, "İnşa Et");
            var quote = buildingSource.GetQuote(selectedProvinceId, row.kind, PlayerTag, level > 0);
            string cost = EconomyRules.IsFinite(quote.amount) ? $"{quote.amount:N0}" : "—";
            SetText(row.costText, cost);
            if (row.levelText != row.nameText)
            {
                SetBuildingStatusVisible(row.levelText, isBusy);
                SetText(row.levelText, isBusy ? $"{turns} tur" : level == 0 && !canBuild ? ShortBuildingReason(reason) : "");
            }
        }
    }

    static void SetBuildingStatusVisible(TMP_Text statusText, bool visible)
    {
        if (statusText != null && statusText.gameObject.activeSelf != visible)
            statusText.gameObject.SetActive(visible);
    }

    static void SetButtonVisible(Button button, bool visible)
    {
        if (button != null && button.gameObject.activeSelf != visible)
            button.gameObject.SetActive(visible);
    }

    static string FormatBuildingName(string name, int level)
    {
        return level > 0 ? name + " " + RomanBuildingLevel(level) : name;
    }

    static readonly int[] RomanLevelValues = { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 };
    static readonly string[] RomanLevelSymbols = { "M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I" };

    static string RomanBuildingLevel(int level)
    {
        if (level <= 0) return "";
        if (level > 3999) return level.ToString(CultureInfo.InvariantCulture);
        var result = new StringBuilder();
        for (int i = 0; i < RomanLevelValues.Length; i++)
            while (level >= RomanLevelValues[i])
            {
                result.Append(RomanLevelSymbols[i]);
                level -= RomanLevelValues[i];
            }
        return result.ToString();
    }

    static string ShortBuildingReason(string reason)
    {
        if (reason.StartsWith("İnşa için")) return "Vilayet seç";
        if (reason.StartsWith("Yalnızca")) return "Sana ait değil / işgal";
        if (reason.StartsWith("Turun")) return "Tur bekleniyor";
        if (reason.StartsWith("Liman")) return "Deniz komşusu gerekli";
        if (reason.StartsWith("Vilayette")) return "Uygun yer yok";
        return reason;
    }

    static bool TryResolveBuilding(string value, out BuildingKind kind)
    {
        string decomposed = (value ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var key = new StringBuilder();
        foreach (char c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetter(c))
                key.Append(c == 'ı' ? 'i' : c);
        switch (key.ToString())
        {
            case "liman": kind = BuildingKind.Port; return true;
            case "denizfeneri": kind = BuildingKind.Lighthouse; return true;
            case "kale": kind = BuildingKind.Castle; return true;
            case "ordugah": kind = BuildingKind.Headquarters; return true;
            case "gozlemkulesi": case "gozetlemekulesi": kind = BuildingKind.Watchtower; return true;
            case "ordukamp": case "ordukampi": kind = BuildingKind.ArmyCamp; return true;
            case "ciftlik": kind = BuildingKind.Farm; return true;
            default: kind = default; return false;
        }
    }
}
