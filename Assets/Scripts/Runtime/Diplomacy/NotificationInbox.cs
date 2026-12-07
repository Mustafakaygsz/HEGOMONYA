using System;
using System.Collections.Generic;

public enum GameNotificationKind
{
    ArmyReady, BuildingReady, EconomicLoss, EconomicGrowth,
    War, Ultimatum, Trade, MilitaryAccess, NonAggression, Peace, Alliance, PeaceConference
}

public enum GameNotificationTone { Neutral, Friendly, Negative }

/// <summary>Session-local cards. Dismissal never resolves a diplomatic offer.</summary>
public sealed class NotificationInbox
{
    public sealed class Entry
    {
        public readonly long Id;
        public readonly GameNotificationKind Kind;
        public readonly GameNotificationTone Tone;
        public readonly string CountryTag;
        public readonly int AvailableTurn;
        public readonly string Receipt;
        public readonly string Message;
        public bool IsPendingOffer => Tone == GameNotificationTone.Neutral && IsDiplomatic;
        public bool IsDiplomatic => Kind >= GameNotificationKind.War;
        public bool IsExpired(int turn) =>
            !IsPendingOffer && turn > AvailableTurn;
        public Entry(long id, GameNotificationKind kind, GameNotificationTone tone, string countryTag, int turn, string receipt = null, string message = null)
        { Id = id; Kind = kind; Tone = tone; CountryTag = countryTag; AvailableTurn = turn; Receipt = receipt; Message = message; }
        public int Priority => Kind == GameNotificationKind.War ? 0
            : Kind == GameNotificationKind.Peace || Kind == GameNotificationKind.PeaceConference ? 1 : IsDiplomatic ? 2 : 3;
    }

    readonly List<Entry> entries = new List<Entry>();
    readonly HashSet<string> receipts = new HashSet<string>(StringComparer.Ordinal);
    long nextId;
    public int Count => entries.Count;

    public bool Add(GameNotificationKind kind, GameNotificationTone tone, string countryTag, int turn, string receipt = null, string message = null)
    {
        if (kind >= GameNotificationKind.War && string.IsNullOrWhiteSpace(countryTag)) return false;
        if (!string.IsNullOrEmpty(receipt) && !receipts.Add(receipt)) return false;
        if (kind == GameNotificationKind.PeaceConference) RemovePeaceConference(countryTag);
        if (kind == GameNotificationKind.War || kind == GameNotificationKind.Ultimatum) tone = GameNotificationTone.Negative;
        entries.Add(new Entry(++nextId, kind, tone, countryTag, turn, receipt, message));
        return true;
    }

    public bool Dismiss(long id)
    {
        int index = entries.FindIndex(entry => entry.Id == id);
        if (index < 0) return false;
        entries.RemoveAt(index);
        return true;
    }

    public void ExpireProduction(int turn) { entries.RemoveAll(entry => entry.IsExpired(turn)); }
    public void RemovePeaceConference(string countryTag)
    { entries.RemoveAll(entry => entry.Kind == GameNotificationKind.PeaceConference && entry.CountryTag == countryTag); }
    public void RemoveReceipt(string receipt) { entries.RemoveAll(entry => entry.Receipt == receipt); }
    public bool RetainOffers(HashSet<string> currentReceipts) => entries.RemoveAll(entry => entry.IsPendingOffer
        && entry.Receipt != null && entry.Receipt.StartsWith("offer:", StringComparison.Ordinal)
        && !currentReceipts.Contains(entry.Receipt)) > 0;

    // War, peace, other diplomacy, domestic. Arrival order remains stable within each priority.
    public void GetVisible(int turn, float width, float height, float domesticWidth,
        float diplomaticWidth, float cardHeight, float gap, List<Entry> result)
    {
        result.Clear();
        ExpireProduction(turn);
        if (height < cardHeight) return;
        float used = 0;
        for (int priority = 0; priority < 4; priority++)
        foreach (Entry entry in entries)
        {
            if (entry.AvailableTurn > turn || entry.Priority != priority) continue;
            float required = (entry.IsDiplomatic ? diplomaticWidth : domesticWidth) + (result.Count > 0 ? gap : 0);
            if (used + required > width + 0.001f) return;
            used += required;
            result.Add(entry);
        }
    }

    public void Clear() { entries.Clear(); receipts.Clear(); }
}
