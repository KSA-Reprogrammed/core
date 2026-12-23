namespace Campaign.Core;

/// <summary>
/// A vessel passing signal on at one instant: where it is, the power it reaches home or another relay with (its
/// strongest antenna, of any kind) and the power others reach it with (its strongest relay antenna).
/// </summary>
public readonly record struct RelayNode(Vector3d Position, double Power, double Relay)
{
    /// <summary>A relay with the one antenna, which does both.</summary>
    public RelayNode(Vector3d position, double power) : this(position, power, power) { }
}

/// <summary>
/// The relays' ways home at one instant, one entry a relay: what it keeps of a signal (0: no way home), where it
/// sends on (another relay's place, -1 for home) and how many hops its way counts, the last one home included.
/// <c>Order</c> lists the relays' places from the one that keeps most to the one that keeps least, so a search for
/// the best relay can stop at the first that cannot do better.
/// </summary>
public sealed record RelayRoutes(double[] Upstream, int[] Next, int[] Hops, int[] Order)
{
    public static readonly RelayRoutes None = new([], [], [], []);
}

/// <summary>
/// Relays, as CommNet's: a vessel links home, or to a relay, with its strongest antenna; a vessel with a relay
/// antenna offers the link it has to others, who reach it by that relay antenna. So a hop up is in range within
/// the root of the sender's power times the relay antenna's, and loses signal with distance; a way home keeps the
/// product of its hops, and a signal takes the way that keeps most (CommNet takes the shortest). Nothing here knows
/// the game: without relays every answer is the direct link.
/// </summary>
public static class RelayRules
{
    /// <summary>Every relay's best way home.</summary>
    /// <param name="open">The view past every body, the home one included.</param>
    /// <param name="station">The home body's station, where it has one (<see cref="LinkRules.Evaluate"/>).</param>
    public static RelayRoutes Routes(LinkSettings settings, IReadOnlyList<RelayNode> relays, Sphere home, Sight open, Vector3d? station = null)
    {
        int count = relays.Count;
        if (count == 0) return RelayRoutes.None;
        var routes = new RelayRoutes(new double[count], new int[count], new int[count], new int[count]);
        var (upstream, next, hops, order) = routes;
        for (int i = 0; i < count; i++)
        {
            upstream[i] = LinkRules.Strength(settings, relays[i].Power, LinkRules.Evaluate(relays[i].Position, home, open, station));
            next[i] = -1;
        }
        // Settled from the relay that keeps most down. A hop only ever loses signal, so the best of those left can
        // gain by none of them: its way is final, and it is offered to the rest. A hop is looked along for bodies
        // in the way only when, by its length alone, it would be a gain: most are not, and cost a distance.
        Span<bool> settled = count <= 512 ? stackalloc bool[count] : new bool[count];
        for (int done = 0; done < count; done++)
        {
            int best = -1;
            for (int i = 0; i < count; i++)
                if (!settled[i] && (best < 0 || upstream[i] > upstream[best])) best = i;
            settled[best] = true;
            order[done] = best;
            if (upstream[best] <= 0) continue;   // No way home, nor any of those left: they only take their place in the order.
            var to = relays[best];
            for (int i = 0; i < count; i++)
            {
                if (settled[i] || upstream[best] <= upstream[i]) continue;
                var from = relays[i];
                double through = LinkRules.Strength((to.Position - from.Position).Length, LinkRules.Range(settings, from.Power, to.Relay)) * upstream[best];
                if (through > upstream[i] && open(from.Position, to.Position)) (upstream[i], next[i]) = (through, best);
            }
        }
        for (int i = 0; i < count; i++)
            if (upstream[i] > 0)
                for (int at = i; at >= 0; at = next[at]) hops[i]++;
        return routes;
    }

    /// <summary>
    /// Fills a table (a square of the relays' count at least) with what each hop between two relays keeps: at
    /// <c>[i, j]</c> the hop up from relay i, sending with its strongest antenna, to relay j's relay antenna.
    /// </summary>
    public static void Hops(LinkSettings settings, IReadOnlyList<RelayNode> relays, Sight open, double[,] hops)
    {
        for (int i = 0; i < relays.Count; i++)
        {
            hops[i, i] = 0;
            for (int j = i + 1; j < relays.Count; j++)
            {
                // One way between the two, looked along once; each end sends up it with its own antenna.
                RelayNode a = relays[i], b = relays[j];
                double distance = (b.Position - a.Position).Length;
                double up = LinkRules.Strength(distance, LinkRules.Range(settings, a.Power, b.Relay));
                double down = LinkRules.Strength(distance, LinkRules.Range(settings, b.Power, a.Relay));
                if ((up > 0 || down > 0) && !open(a.Position, b.Position)) up = down = 0;
                (hops[i, j], hops[j, i]) = (up, down);
            }
        }
    }

    /// <summary>
    /// The link that leaves most of the signal of an antenna of this power: the direct one, or the first hop to a relay.
    /// </summary>
    /// <param name="self">The vessel's own place among the relays, which it does not use; -1 for none.</param>
    public static LinkState Best(LinkSettings settings, double power, Vector3d vessel, LinkState direct,
        IReadOnlyList<RelayNode> relays, RelayRoutes routes, Sight open, int self = -1) =>
        Best(settings, power, vessel, direct, relays, routes, open, self, out _);

    /// <param name="relay">The place of the relay the link goes to, or -1 for the direct one.</param>
    public static LinkState Best(LinkSettings settings, double power, Vector3d vessel, LinkState direct,
        IReadOnlyList<RelayNode> relays, RelayRoutes routes, Sight open, int self, out int relay)
    {
        relay = -1;
        var best = direct;
        double strength = LinkRules.Strength(settings, power, direct);
        foreach (int i in routes.Order)
        {
            if (routes.Upstream[i] <= strength) break;   // A hop only ever loses signal, and the rest keep less still.
            if (i == self) continue;
            double through = Hop(settings, vessel, power, relays[i], open) * routes.Upstream[i];
            if (through <= strength) continue;
            (strength, relay) = (through, i);
            best = new(true, (relays[i].Position - vessel).Length, relays[i].Relay, routes.Upstream[i]);
        }
        return best;
    }

    /// <summary>
    /// What one hop up to a relay keeps of a signal sent with this power: 0 out of range of its relay antenna or with
    /// a body in the way.
    /// </summary>
    public static double Hop(LinkSettings settings, Vector3d from, double power, RelayNode to, Sight open)
    {
        double strength = LinkRules.Strength((to.Position - from).Length, LinkRules.Range(settings, power, to.Relay));
        return strength > 0 && open(from, to.Position) ? strength : 0;
    }
}
