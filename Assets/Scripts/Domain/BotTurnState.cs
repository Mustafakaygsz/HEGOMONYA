using System;
using System.Collections.Generic;

// Sayısal değerler kayıt sözleşmesidir. Submitted, ortak çözümün bitmesi değildir.
public enum BotTurnStatus { NotStarted = 0, Running = 1, Submitted = 2, Completed = 3, Failed = 4, Interrupted = 5 }

[Serializable]
public sealed class BotRandomStreamState
{
    public string countryTag;
    public uint state;
}

// Yalnız güvenli kayıt sınırında alınır; servis, callback veya Unity referansı içermez.
[Serializable]
public sealed class BotTurnSaveState
{
    public int schemaVersion = 1;
    public int seed;
    public int attemptedTurn;
    public int completedTurn;
    public BotTurnStatus status;
    public List<BotRandomStreamState> randomStreams = new List<BotRandomStreamState>();
}
