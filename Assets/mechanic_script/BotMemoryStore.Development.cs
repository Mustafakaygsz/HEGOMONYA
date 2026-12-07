using System;
using System.Collections.Generic;

internal sealed partial class BotMemoryStore
{
    internal bool UpdateDevelopment(string tag, long id, int turn, BotDevelopmentPlan data)
    {
        if (data == null || !countries.TryGetValue(tag, out var country)
            || !country.plans.TryGetValue(id, out var plan)
            || Terminal(plan.status) || plan.categoryCode != "development")
            return false;

        plan.development = data.Copy();
        plan.updatedTurn = turn;
        plan.reasonCode = data.purposeCode;
        return true;
    }
}
