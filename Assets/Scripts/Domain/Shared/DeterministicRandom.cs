using System;

/// <summary>
/// Oyun olaylari icin kayda alinabilir, seed tabanli deterministik zarlar.
/// UnityEngine.Random kullanilmaz; ayni kayit ayni sonucu tekrarlar.
/// </summary>
public static class DeterministicRandom
{
    public const int DefaultWorldSeed = 0x4A3B2C1D;
    public static int WorldSeed { get; private set; }

    public static void EnsureWorldSeed()
    {
        if (WorldSeed == 0)
        {
            unchecked
            {
                WorldSeed = Environment.TickCount ^ (int)DateTime.UtcNow.Ticks;
            }
            if (WorldSeed == 0) WorldSeed = DefaultWorldSeed;
        }
    }

    public static void SetWorldSeed(int seed)
    {
        WorldSeed = seed == 0 ? DefaultWorldSeed : seed;
    }

    public static float HashToUnit(int currentTurn, string provinceId, string eventType)
    {
        unchecked
        {
            uint hash = 2166136261u;
            hash = Mix(hash, (uint)WorldSeed);
            hash = Mix(hash, (uint)Math.Max(0, currentTurn));
            hash = MixString(hash, provinceId);
            hash = MixString(hash, eventType);
            hash ^= hash >> 16;
            hash *= 2246822519u;
            hash ^= hash >> 13;
            return (hash & 0x00FFFFFFu) / 16777216f;
        }
    }

    static uint MixString(uint hash, string value)
    {
        if (string.IsNullOrEmpty(value)) return Mix(hash, 0u);
        for (int index = 0; index < value.Length; index++)
            hash = Mix(hash, value[index]);
        return Mix(hash, 0x9E3779B9u);
    }

    static uint Mix(uint hash, uint value)
    {
        hash ^= value;
        return hash * 16777619u;
    }
}
