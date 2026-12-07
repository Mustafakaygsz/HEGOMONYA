using System;
using UnityEngine;

public static class ScreenAreaSettings
{
    public static event Action Changed;
    static string cachedKey;
    static Vector4 cachedInsets;
    static bool hasSaved;

    // v1 stored extra insets inside the native safe area; v2 stores full-screen insets.
    public static string PreferenceKey => "ColonyEra.ScreenArea.v2." +
        (Screen.width >= Screen.height ? "Landscape" : "Portrait");

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Initialize()
    {
        Changed = null;
        InvalidateCache();
    }

    public static void InvalidateCache() { cachedKey = null; }

    public static bool TryLoad(out Vector4 insets)
    {
        string key = PreferenceKey;
        if (cachedKey != key)
        {
            cachedKey = key;
            cachedInsets = Vector4.zero;
            hasSaved = false;
            if (PlayerPrefs.HasKey(key))
            {
                try
                {
                    cachedInsets = JsonUtility.FromJson<Vector4>(PlayerPrefs.GetString(key));
                    hasSaved = ScreenAreaMath.IsValid(cachedInsets);
                }
                catch (ArgumentException) { hasSaved = false; }
            }
        }
        insets = hasSaved ? cachedInsets : Vector4.zero;
        return hasSaved;
    }

    public static void Save(Vector4 insets)
    {
        if (!ScreenAreaMath.IsValid(insets)) return;
        PlayerPrefs.SetString(PreferenceKey, JsonUtility.ToJson(insets));
        PlayerPrefs.Save();
        InvalidateCache();
        Changed?.Invoke();
    }
}

public static class ScreenAreaMath
{
    public static Rect FullScreen => new Rect(0, 0, 1, 1);
    // Preserve at least 55% of the full display, independently of Screen.safeArea.
    public const float MaxInsetSum = 0.45f;

    public static bool IsValid(Vector4 v)
    {
        for (int i = 0; i < 4; i++)
            if (float.IsNaN(v[i]) || float.IsInfinity(v[i]) || v[i] < 0) return false;
        return v.x + v.y <= MaxInsetSum + .000001f && v.z + v.w <= MaxInsetSum + .000001f;
    }

    public static Rect NativeArea()
    {
        Rect r = Screen.safeArea;
        return Resolve(FullScreen, FromPixels(r, Screen.width, Screen.height));
    }

    public static Vector4 FromPixels(Rect r, int width, int height)
    {
        if (width <= 0 || height <= 0 || !(r.width > 0 && r.height > 0)
            || !(r.xMin >= 0 && r.yMin >= 0 && r.xMax <= width && r.yMax <= height)) return Vector4.zero;
        return FromRect(new Rect(r.x / width, r.y / height, r.width / width, r.height / height));
    }

    public static Vector4 FromRect(Rect r)
    {
        var insets = new Vector4(r.xMin, 1 - r.xMax, r.yMin, 1 - r.yMax);
        return IsValid(insets) ? insets : Vector4.zero;
    }

    public static Rect Resolve(Rect bounds, Vector4 insets)
    {
        if (!IsValid(insets)) insets = Vector4.zero;
        return Rect.MinMaxRect(bounds.xMin + bounds.width * insets.x,
            bounds.yMin + bounds.height * insets.z, bounds.xMax - bounds.width * insets.y,
            bounds.yMax - bounds.height * insets.w);
    }

    public static Vector4 MoveEdge(Vector4 initial, Rect bounds, int edge, Vector2 delta)
    {
        if (!IsValid(initial) || bounds.width <= 0 || bounds.height <= 0
            || float.IsNaN(delta.x) || float.IsNaN(delta.y)
            || float.IsInfinity(delta.x) || float.IsInfinity(delta.y)) return initial;
        Vector4 v = initial;
        switch (edge)
        {
            case 0: v.x = Mathf.Clamp(initial.x + delta.x / bounds.width, 0, MaxInsetSum - initial.y); break;
            case 1: v.y = Mathf.Clamp(initial.y - delta.x / bounds.width, 0, MaxInsetSum - initial.x); break;
            case 2: v.z = Mathf.Clamp(initial.z + delta.y / bounds.height, 0, MaxInsetSum - initial.w); break;
            case 3: v.w = Mathf.Clamp(initial.w - delta.y / bounds.height, 0, MaxInsetSum - initial.z); break;
        }
        return v;
    }
}
