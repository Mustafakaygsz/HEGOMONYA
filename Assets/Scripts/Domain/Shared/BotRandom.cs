using System;
using System.Collections.Generic;

// TurnManager'ın bot yaşam döngüsü sahiplenir. Ortak oyun RNG'sine dokunmaz.
internal sealed class BotRandom
{
    readonly Dictionary<string, uint> streams = new Dictionary<string, uint>(StringComparer.Ordinal);
    internal int Seed { get; }

    internal BotRandom(int seed) { Seed = seed; }

    uint InitialState(string country)
    {
        unchecked
        {
            uint hash = (2166136261u ^ (uint)Seed) * 16777619u;
            foreach (char c in "HEGOMONYA.Bot.v1:" + country) hash = (hash ^ c) * 16777619u;
            return hash == 0 ? 0x9E3779B9u : hash;
        }
    }

    uint Next(string country)
    {
        if (!streams.TryGetValue(country, out uint value)) value = InitialState(country);
        // xorshift32; algoritma veya seed türetimi değişirse kayıt sürümü değişmelidir.
        value ^= value << 13;
        value ^= value >> 17;
        value ^= value << 5;
        streams[country] = value;
        return value;
    }

    internal int NextInt(string country, int exclusiveMaximum)
    {
        if (exclusiveMaximum <= 0) throw new ArgumentOutOfRangeException(nameof(exclusiveMaximum));
        uint bound = (uint)exclusiveMaximum;
        // xorshift32 sıfır üretmez; [1, limit] aralığı bound'un tam katıdır.
        uint limit = uint.MaxValue - uint.MaxValue % bound;
        uint value;
        do { value = Next(country); } while (value > limit);
        return (int)((value - 1u) % bound);
    }

    internal double NextUnit(string country) => Next(country) / 4294967296d;

    internal List<BotRandomStreamState> Export()
    {
        var tags = new List<string>(streams.Keys);
        tags.Sort(StringComparer.Ordinal);
        var result = new List<BotRandomStreamState>(tags.Count);
        foreach (string tag in tags) result.Add(new BotRandomStreamState { countryTag = tag, state = streams[tag] });
        return result;
    }

    internal void Import(List<BotRandomStreamState> saved)
    {
        streams.Clear();
        foreach (var stream in saved) streams.Add(stream.countryTag, stream.state);
    }
}
