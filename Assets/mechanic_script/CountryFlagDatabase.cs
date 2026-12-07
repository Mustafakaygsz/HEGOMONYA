using System.Collections.Generic;
using UnityEngine;

public static class CountryFlagDatabase
{
    private static readonly Dictionary<string, Sprite> _cache = new Dictionary<string, Sprite>();

    public static Sprite GetFlagSprite(string countryTag)
    {
        if (string.IsNullOrWhiteSpace(countryTag)) return null;

        string key = Normalize(countryTag);
        if (string.IsNullOrEmpty(key)) return null;

        if (_cache.TryGetValue(key, out Sprite cached))
            return cached;

        Sprite sprite = Resources.Load<Sprite>($"Flags/{key}");
        _cache[key] = sprite;
        return sprite;
    }

    static string Normalize(string tag)
    {
        return tag.Trim().ToLowerInvariant().Replace(" ", "");
    }
}
