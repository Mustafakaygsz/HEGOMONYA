using TMPro;
using UnityEngine;

/// <summary>
/// TextMeshPro metnini kendi RectTransform sınırları içinde tutarak sağdan sola kaydırır.
/// Objenin konumunu, hiyerarşisini veya RectTransform'unu asla değiştirmez.
/// </summary>
[RequireComponent(typeof(TextMeshProUGUI))]
[DisallowMultipleComponent]
public class SimpleTextMarquee : MonoBehaviour
{
    [Tooltip("Yazının kayma hızı (piksel/saniye)")]
    public float speed = 40f;

    private TextMeshProUGUI _tmpText;
    private RectTransform _rectTransform;
    private CanvasRenderer _canvasRenderer;
    private CanvasRenderer[] _textRenderers;
    private Canvas _rootCanvas;

    private TMP_MeshInfo[] _cachedMeshInfo;
    private float _scrollOffset;
    private float _oneCharacterWidth;
    private string _lastText = "";

    void Awake()
    {
        _tmpText = GetComponent<TextMeshProUGUI>();
        _rectTransform = GetComponent<RectTransform>();
        _canvasRenderer = GetComponent<CanvasRenderer>();
        _rootCanvas = GetComponentInParent<Canvas>();

        // Alt satıra inmeyi kesin olarak kapat
        _tmpText.enableWordWrapping = false;
        _tmpText.overflowMode = TextOverflowModes.Overflow;
    }

    void OnEnable()
    {
        ResetScroll();
    }

    void OnDisable()
    {
        ResetScroll();
        if (_canvasRenderer != null)
        {
            RefreshTextRenderers();
            for (int i = 0; i < _textRenderers.Length; i++)
                if (_textRenderers[i] != null) _textRenderers[i].DisableRectClipping();
        }
    }

    void Update()
    {
        if (_tmpText == null) return;

        // Metin değiştiyse sıfırdan başlat
        if (_tmpText.text != _lastText)
        {
            _lastText = _tmpText.text;
            ResetScroll();
        }

        float rectWidth = _rectTransform.rect.width;
        float textWidth = _tmpText.preferredWidth;

        // Metin kutuya sığıyorsa kaydırma, kırpmayı kaldır ve sabit dur
        if (textWidth <= rectWidth || textWidth <= 0 || rectWidth <= 0)
        {
            if (_scrollOffset != 0) ResetScroll();
            if (_canvasRenderer != null) _canvasRenderer.DisableRectClipping();
            return;
        }

        // Kendi sınırları dışına (bayrağın üstüne vb.) taşmaması için kırpmayı aç
        UpdateClipping();

        // Sola doğru kaydır; sona gelince beklemeden sağdan devam et
        float oneCharacterWidth = _oneCharacterWidth > 0f ? _oneCharacterWidth : GetOneCharacterWidth();
        float loopDistance = textWidth + oneCharacterWidth;
        if (loopDistance <= 0f) return;

        _scrollOffset = Mathf.Repeat(
            _scrollOffset + Mathf.Max(0f, speed) * Time.deltaTime,
            loopDistance);

        ApplyVertexScroll(_scrollOffset, textWidth, oneCharacterWidth);
    }

    private void ResetScroll()
    {
        _scrollOffset = 0f;
        _cachedMeshInfo = null;

        // TMP clears its primary/fallback renderers on disable. Uploading vertices
        // afterwards repopulates those hidden renderers with Turkish glyph meshes.
        if (_tmpText != null && _tmpText.isActiveAndEnabled)
        {
            _tmpText.ForceMeshUpdate();
            RefreshTextRenderers();
            _oneCharacterWidth = GetOneCharacterWidth();
            _tmpText.UpdateVertexData(TMP_VertexDataUpdateFlags.Vertices);
        }
    }

    private void RefreshTextRenderers()
    {
        _textRenderers = GetComponentsInChildren<CanvasRenderer>(true);
    }

    private float GetOneCharacterWidth()
    {
        var textInfo = _tmpText.textInfo;
        if (textInfo != null)
        {
            for (int i = 0; i < textInfo.characterCount; i++)
            {
                var character = textInfo.characterInfo[i];
                if (!character.isVisible) continue;

                float characterWidth = Mathf.Abs(character.xAdvance - character.origin);
                if (characterWidth > 0f)
                    return characterWidth;
            }
        }

        return Mathf.Max(1f, _tmpText.fontSize);
    }

    private void ApplyVertexScroll(float offset, float textWidth, float oneCharacterWidth)
    {
        if (_cachedMeshInfo == null)
        {
            _tmpText.ForceMeshUpdate();
            var info = _tmpText.textInfo;
            if (info == null || info.characterCount == 0) return;
            _cachedMeshInfo = info.CopyMeshInfoVertexData();
        }

        var textInfo = _tmpText.textInfo;
        if (textInfo == null || textInfo.characterCount == 0) return;

        Vector3 shift = new Vector3(-offset, 0f, 0f);

        for (int i = 0; i < textInfo.meshInfo.Length; i++)
        {
            var src = _cachedMeshInfo[i].vertices;
            var dst = textInfo.meshInfo[i].vertices;
            for (int j = 0; j < src.Length; j++)
                dst[j] = src[j] + shift;
        }

        // Çıkan harfleri sağ taraftan akıcı şekilde tekrar içeri sokma
        float loopDistance = textWidth + oneCharacterWidth;
        for (int i = 0; i < textInfo.characterCount; i++)
        {
            var charInfo = textInfo.characterInfo[i];
            if (!charInfo.isVisible) continue;

            int meshIndex = charInfo.materialReferenceIndex;
            int vertexIndex = charInfo.vertexIndex;
            var vertices = textInfo.meshInfo[meshIndex].vertices;

            float maxX = float.MinValue;
            for (int v = 0; v < 4; v++)
            {
                float x = vertices[vertexIndex + v].x;
                if (x > maxX) maxX = x;
            }

            if (maxX < 0)
            {
                for (int v = 0; v < 4; v++)
                    vertices[vertexIndex + v].x += loopDistance;
            }
        }

        _tmpText.UpdateVertexData(TMP_VertexDataUpdateFlags.Vertices);
    }

    private void UpdateClipping()
    {
        if (_canvasRenderer == null) return;
        if (_rootCanvas == null) _rootCanvas = GetComponentInParent<Canvas>();
        if (_rootCanvas == null) return;
        if (_textRenderers == null || _textRenderers.Length == 0)
            RefreshTextRenderers();

        Rect rect = _rectTransform.rect;
        // Metnin üst ve alt harf taşmalarının kesilmemesi için dikeyde esnek, yatayda tam sınır
        Vector3 blWorld = _rectTransform.TransformPoint(new Vector3(rect.xMin, rect.yMin - 15f, 0f));
        Vector3 trWorld = _rectTransform.TransformPoint(new Vector3(rect.xMax, rect.yMax + 15f, 0f));

        Transform canvasTr = _rootCanvas.transform;
        Vector3 blCanvas = canvasTr.InverseTransformPoint(blWorld);
        Vector3 trCanvas = canvasTr.InverseTransformPoint(trWorld);

        Rect clipRect = new Rect(
            blCanvas.x,
            blCanvas.y,
            trCanvas.x - blCanvas.x,
            trCanvas.y - blCanvas.y);

        for (int i = 0; i < _textRenderers.Length; i++)
            _textRenderers[i].EnableRectClipping(clipRect);
    }
}
