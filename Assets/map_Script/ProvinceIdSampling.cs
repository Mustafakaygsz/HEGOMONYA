using UnityEngine;

// Categorical interpolation: interpolate coverage, never the RGB province identifier.
// Keep the tie order and weights in sync with Shaders/ProvinceIdSampling.cginc.
public static class ProvinceIdSampling
{
    public static int GetPixelIndex(Color32[] pixels, int width, int height, Vector2 uv, bool wrap)
    {
        float x = (wrap ? Mathf.Repeat(uv.x, 1f) : Mathf.Clamp01(uv.x)) * width - 0.5f;
        float y = Mathf.Clamp01(uv.y) * height - 0.5f;
        int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
        float tx = x - ix, ty = y - iy;
        int x0 = Column(ix, width, wrap), x1 = Column(ix + 1, width, wrap);
        int y0 = Mathf.Clamp(iy, 0, height - 1), y1 = Mathf.Clamp(iy + 1, 0, height - 1);
        int a = y0 * width + x0, b = y0 * width + x1;
        int c = y1 * width + x0, d = y1 * width + x1;
        float wa = (1 - tx) * (1 - ty), wb = tx * (1 - ty), wc = (1 - tx) * ty, wd = tx * ty;
        int best = a;
        float score = Score(pixels[a], pixels[a], pixels[b], pixels[c], pixels[d], wa, wb, wc, wd);
        float candidate = Score(pixels[b], pixels[a], pixels[b], pixels[c], pixels[d], wa, wb, wc, wd);
        if (candidate > score) { score = candidate; best = b; }
        candidate = Score(pixels[c], pixels[a], pixels[b], pixels[c], pixels[d], wa, wb, wc, wd);
        if (candidate > score) { score = candidate; best = c; }
        candidate = Score(pixels[d], pixels[a], pixels[b], pixels[c], pixels[d], wa, wb, wc, wd);
        if (candidate > score) best = d;
        return best;
    }

    private static int Column(int x, int width, bool wrap) => wrap ? (x % width + width) % width : Mathf.Clamp(x, 0, width - 1);
    private static bool Same(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b;
    private static float Score(Color32 id, Color32 a, Color32 b, Color32 c, Color32 d, float wa, float wb, float wc, float wd)
        => (Same(id, a) ? wa : 0) + (Same(id, b) ? wb : 0) + (Same(id, c) ? wc : 0) + (Same(id, d) ? wd : 0);
}
