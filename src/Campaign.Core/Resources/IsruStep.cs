namespace Campaign.Core.Resources;

/// <summary>
/// One step of a vessel's drills and converters, solved as rates over the step rather than in the order the parts
/// run. Within a step every rate is constant, so a drill feeding a converter through a small tank gives the same
/// totals over one long step as over many short ones: what the tank cannot hold is what the converter takes as it
/// is made, and what the drill cannot keep up with is what the converter goes without. Exact at any warp.
/// </summary>
public static class IsruStep
{
    /// <summary>One running unit: kilograms per second of each substance it takes and gives at full rate, and the
    /// share of full rate it may run at this step (its power, at most 1).</summary>
    public sealed record Unit(IReadOnlyDictionary<string, double> In, IReadOnlyDictionary<string, double> Out, double Cap);

    /// <summary>What the vessel holds of a substance, and the room left for it, kg.</summary>
    public readonly record struct Store(double Stock, double Room);

    private const int Rounds = 8;
    private const double Settled = 1 - 1e-12;

    /// <summary>The share of full rate each unit runs at over the step.</summary>
    public static double[] Run(IReadOnlyList<Unit> units, IReadOnlyDictionary<string, Store> stores, double seconds)
    {
        var share = units.Select(u => Math.Clamp(u.Cap, 0, 1)).ToArray();
        if (seconds <= 0) return [.. share.Select(_ => 0.0)];
        var substances = units.SelectMany(u => u.In.Keys.Concat(u.Out.Keys)).Distinct().ToArray();
        var made = new Dictionary<string, double>(substances.Length);
        var taken = new Dictionary<string, double>(substances.Length);
        // Each round lowers the units that something stops; lowering one can only relieve the others, so a few rounds settle it.
        for (int round = 0; round < Rounds; round++)
        {
            foreach (string s in substances)
            {
                double give = 0, take = 0;
                for (int i = 0; i < units.Count; i++)
                {
                    give += share[i] * units[i].Out.GetValueOrDefault(s) * seconds;
                    take += share[i] * units[i].In.GetValueOrDefault(s) * seconds;
                }
                var store = stores.GetValueOrDefault(s);
                double produced, consumed;
                if (store.Stock + store.Room <= 0) (produced, consumed) = (0, 0);  // Nowhere to put it, nothing to take it from.
                else if (give >= take) (consumed, produced) = (take, Math.Min(give, store.Room + take));
                else (produced, consumed) = (give, Math.Min(take, store.Stock + give));
                made[s] = give > 0 ? produced / give : 1;
                taken[s] = take > 0 ? consumed / take : 1;
            }
            bool settled = true;
            for (int i = 0; i < units.Count; i++)
            {
                double scale = 1;
                foreach (string s in units[i].Out.Keys) scale = Math.Min(scale, made[s]);
                foreach (string s in units[i].In.Keys) scale = Math.Min(scale, taken[s]);
                if (scale < Settled && share[i] > 0)
                {
                    share[i] *= scale;
                    settled = false;
                }
            }
            if (settled) break;
        }
        return share;
    }
}
