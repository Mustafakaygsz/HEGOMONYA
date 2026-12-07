using System;
using System.Collections.Generic;

// Legacy JSON DTO only (schema 1/2). No decisions, centres or waits are restored.
[Serializable]
public sealed class BotPeaceState
{
    public string countryTag;
    public List<string> landCenters = new List<string>(), navalCenters = new List<string>();
    public int landWaitUntil = -1, navalWaitUntil = -1;
    public bool landProduction, navalProduction;
}

