using System;

internal sealed partial class BotMemoryStore
{
    internal BotPeaceMemory ReadPeace(string tag) => GetCountry(tag).peace.Copy();

    internal void WritePeace(string tag, BotPeaceMemory data)
    {
        if (data == null || !BotPeaceValidation.Memory(data, owner.CurrentTurn))
            throw new ArgumentException("Barış belleği geçersiz.");
        GetCountry(tag).peace = data.Copy();
    }
}
