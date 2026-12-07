using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public sealed class SettingsModalPresentation : IDisposable
{
    private struct HiddenHud
    {
        public CanvasGroup group;
        public float alpha;
        public bool interactable;
        public bool blocksRaycasts;
    }

    private readonly Transform canvasRoot;
    private readonly RectTransform settingsPanel;
    private readonly Transform soundPanel;
    private readonly Transform calibrationPanel;
    private readonly Transform calibrationOverlay;
    private readonly List<HiddenHud> hiddenHud = new List<HiddenHud>();
    private readonly List<CanvasGroup> ownedGroups = new List<CanvasGroup>();
    private GameObject backdrop;
    private Material blurMaterial;
    private bool visible;
    private bool disposed;

    public SettingsModalPresentation(Transform canvasRoot)
    {
        this.canvasRoot = canvasRoot;
        if (canvasRoot == null) return;
        Transform panelsRoot = canvasRoot.Find("SafeArea") ?? canvasRoot;
        settingsPanel = panelsRoot.Find("Ayarlar") as RectTransform;
        soundPanel = panelsRoot.Find("SesAyari");
        calibrationPanel = panelsRoot.Find("EkranKalibrasyonuCanvas");
        calibrationOverlay = calibrationPanel != null ? calibrationPanel.Find("KalibrasyonPaneli") : null;
        if (settingsPanel != null) settingsPanel.gameObject.SetActive(false);
    }

    public void Refresh()
    {
        if (disposed || canvasRoot == null || settingsPanel == null) return;
        bool open = settingsPanel.gameObject.activeInHierarchy
            || (soundPanel != null && soundPanel.gameObject.activeInHierarchy)
            || (calibrationOverlay != null && calibrationOverlay.gameObject.activeInHierarchy);
        if (open == visible) return;
        if (open)
        {
            EnsureBackdrop();
            HideHud();
        }
        else RestoreHud();
        visible = open;
        if (backdrop != null) backdrop.SetActive(open);
    }

    public void Close()
    {
        if (settingsPanel != null) settingsPanel.gameObject.SetActive(false);
        if (soundPanel != null) soundPanel.gameObject.SetActive(false);
        if (calibrationOverlay != null) calibrationOverlay.gameObject.SetActive(false);
        RestoreHud();
        visible = false;
        if (backdrop != null) backdrop.SetActive(false);
    }

    private void EnsureBackdrop()
    {
        if (backdrop != null) return;
        backdrop = new GameObject("SettingsModalBackdrop", typeof(RectTransform), typeof(Image), typeof(Button));
        backdrop.SetActive(false);
        backdrop.layer = canvasRoot.gameObject.layer;
        RectTransform rect = backdrop.GetComponent<RectTransform>();
        rect.SetParent(canvasRoot, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;

        // Insert only the new backdrop; keep every existing panel in its original order.
        Transform panelBranch = settingsPanel;
        while (panelBranch.parent != canvasRoot) panelBranch = panelBranch.parent;
        rect.SetSiblingIndex(panelBranch.GetSiblingIndex());

        Image image = backdrop.GetComponent<Image>();
        if (image != null)
        {
            image.raycastTarget = true;
            Shader shader = Resources.Load<Shader>("Shaders/SettingsModalBlur");
            if (shader != null && shader.isSupported)
            {
                blurMaterial = new Material(shader);
                image.material = blurMaterial;
                image.color = Color.white;
            }
            else
            {
                image.color = new Color(0f, 0f, 0f, 0.08f);
                Debug.LogWarning("[Settings] Arka plan bulanıklık shader'ı yüklenemedi.");
            }
        }
        Button button = backdrop.GetComponent<Button>();
        if (button != null)
        {
            button.transition = Selectable.Transition.None;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(Close);
        }
    }

    private void HideHud()
    {
        Transform branch = settingsPanel;
        while (branch != null && branch != canvasRoot)
        {
            Transform parent = branch.parent;
            if (parent == null) break;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform sibling = parent.GetChild(i);
                if (sibling == branch || (backdrop != null && sibling == backdrop.transform)
                    || Contains(sibling, soundPanel) || Contains(sibling, calibrationPanel)) continue;

                CanvasGroup group = sibling.GetComponent<CanvasGroup>();
                if (group == null)
                {
                    group = sibling.gameObject.AddComponent<CanvasGroup>();
                    ownedGroups.Add(group);
                }
                hiddenHud.Add(new HiddenHud
                {
                    group = group,
                    alpha = group.alpha,
                    interactable = group.interactable,
                    blocksRaycasts = group.blocksRaycasts
                });
                group.alpha = 0f;
                group.interactable = false;
                group.blocksRaycasts = false;
            }
            branch = parent;
        }
    }

    private static bool Contains(Transform branch, Transform panel)
    {
        return panel != null && (branch == panel || panel.IsChildOf(branch));
    }

    private void RestoreHud()
    {
        foreach (HiddenHud state in hiddenHud)
        {
            if (state.group == null) continue;
            state.group.alpha = state.alpha;
            state.group.interactable = state.interactable;
            state.group.blocksRaycasts = state.blocksRaycasts;
        }
        hiddenHud.Clear();
    }

    public void Dispose()
    {
        if (disposed) return;
        Close();
        if (backdrop != null) UnityEngine.Object.Destroy(backdrop);
        if (blurMaterial != null) UnityEngine.Object.Destroy(blurMaterial);
        foreach (CanvasGroup group in ownedGroups)
            if (group != null) UnityEngine.Object.Destroy(group);
        ownedGroups.Clear();
        disposed = true;
    }
}
