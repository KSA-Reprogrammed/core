using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// The game's own signal network, working by the campaign's rules. The game keeps everything it does with a signal
/// (who controls a vessel, the COMMS light, its map lines and range shells, its reasons for a lost signal); how a
/// signal finds its way home is asked of <see cref="Relays"/>, the one network the science link uses too, so the
/// two cannot disagree. What differs from the game's own way of working it out:
/// <list type="bullet">
/// <item>a vessel links up with its strongest antenna and others reach it by its relay antenna, if it has one (the
/// game: one antenna a vessel, and any antenna relays);</item>
/// <item>a signal takes the way home that keeps most of it (the game: the fewest hops);</item>
/// <item>every range is stretched to the size of the system in play, as the campaign's are
/// (<see cref="CampaignRuntime.SystemRangeScale"/>), under the player's own range rule.</item>
/// </list>
/// The one ground station, at the space center, and its power are set in the game's own data
/// (<see cref="Relays"/>): nothing is patched for them. Removed, the game's network runs by its own rules.
/// </summary>
internal static class GameNetwork
{
    // The game keeps a solve's nodes and vessels in a frame of its own, filled on the main thread and solved on a
    // worker: our routes are worked out as it is filled, and handed over where the game would work out its own.
    private static readonly Type Frame = typeof(CommsNetwork).Assembly.GetType("KSA.CommsSolveFrame")!;
    private static readonly AccessTools.FieldRef<object, CommsNode[]> NodesOf = AccessTools.FieldRefAccess<CommsNode[]>(Frame, "Nodes");
    private static readonly AccessTools.FieldRef<object, int> CountOf = AccessTools.FieldRefAccess<int>(Frame, "NodeCount");
    private static readonly AccessTools.FieldRef<object, Vehicle?[]> VehiclesOf = AccessTools.FieldRefAccess<Vehicle?[]>(Frame, "VehicleOf");
    private static readonly AccessTools.FieldRef<object, Antenna?[]> AntennasOf = AccessTools.FieldRefAccess<Antenna?[]>(Frame, "AntennaOf");
    private static readonly System.Reflection.FieldInfo Shown = AccessTools.Field(typeof(CommsNetwork), "_shown");
    private static readonly System.Reflection.FieldInfo FixedNodes = AccessTools.Field(typeof(CommsNetwork), "_fixed");
    private static readonly object NoStations = AccessTools.Field(FixedNodes.FieldType, "Empty").GetValue(null)!;
    private static readonly Dictionary<Vehicle, int> nodeOf = new(ReferenceEqualityComparer.Instance);
    private static CommsNode[] solvedNodes = [];
    private static CommsRoute[] solved = [];
    private static int solvedCount;

    internal static void Install(Harmony harmony)
    {
        var scale = new HarmonyMethod(typeof(GameNetwork), nameof(Scale));
        harmony.Patch(AccessTools.Method(typeof(CommsRules), nameof(CommsRules.VehiclePower)), postfix: scale);
        harmony.Patch(AccessTools.Method(typeof(CommsRules), nameof(CommsRules.StationPower)), postfix: scale);
        harmony.Patch(AccessTools.Method(typeof(CommsNetwork), "Gather"), postfix: new HarmonyMethod(typeof(GameNetwork), nameof(AfterGather)));
        // Both of the game's ways of routing, fewest hops and strongest signal, answer with ours.
        var solve = new HarmonyMethod(typeof(GameNetwork), nameof(Solve));
        harmony.Patch(AccessTools.Method(typeof(CommsGraph), nameof(CommsGraph.Solve)), prefix: solve);
        harmony.Patch(AccessTools.Method(typeof(CommsGraph), nameof(CommsGraph.SolveStrongest)), prefix: solve);
        harmony.Patch(AccessTools.Method(typeof(CommsGraph), nameof(CommsGraph.ExplainLoss)), prefix: new HarmonyMethod(typeof(GameNetwork), nameof(ExplainLoss)));
        harmony.Patch(AccessTools.Method(typeof(CommsNetwork), "HopBetween"), postfix: new HarmonyMethod(typeof(GameNetwork), nameof(AfterHop)));
    }

    /// <summary>The home body's stations changed: the game's network lists them again the next time it is worked out.</summary>
    internal static void CountStationsAgain() => FixedNodes.SetValue(null, NoStations);

    private static void Scale(ref double __result) => __result *= CampaignRuntime.SystemRangeScale;

    /// <summary>
    /// Every vessel's route for the frame the game just filled, from the campaign's network at this instant. The
    /// game's nodes are its stations, then its vessels with an antenna; a route says where a node's signal goes next.
    /// </summary>
    private static void AfterGather(object frame)
    {
        var nodes = NodesOf(frame);
        int count = CountOf(frame);
        var vessels = VehiclesOf(frame);
        var antennas = AntennasOf(frame);
        var content = CampaignRuntime.Content;
        if (solved.Length < nodes.Length) solved = new CommsRoute[nodes.Length];
        (solvedNodes, solvedCount) = (nodes, count);
        // The station signals come home to: the campaign's, among the game's (one, unless a mod's body brings its own).
        var site = Relays.Station(Universe.GetElapsedSeconds())?.At;
        int home = -1;
        double nearest = double.PositiveInfinity;
        nodeOf.Clear();
        for (int i = 0; i < count; i++)
        {
            if (nodes[i].Type != CommsNodeType.Station)
            {
                solved[i] = CommsRoute.Lost;
                if (vessels[i] is { } vessel) nodeOf[vessel] = i;
                continue;
            }
            solved[i] = new(SignalStatus.Connected, -1, 0, i, -1, Strength: 1);
            var at = nodes[i].PositionEcl;
            double away = site is { } stands ? (new Core.Vector3d(at.X, at.Y, at.Z) - stands).LengthSquared : 0;
            if (away < nearest) (home, nearest) = (i, away);
        }
        // With no station among the game's nodes a way ends at its last vessel: the game walks a route node by node.
        int ends = home >= 0 ? 0 : 1;
        foreach (var (vessel, node) in nodeOf)
        {
            // The antenna the game charges for relaying, and lights up as relaying, is the relay one.
            Relays.Antennas(vessel, content, out _, out var relay);
            antennas[node] = relay;
            var (linked, via, hops, strength) = Relays.Route(vessel);
            if (!linked) continue;
            int next = home;
            if (via is not null && !nodeOf.TryGetValue(via, out next)) continue;
            solved[node] = new(SignalStatus.Connected, next, hops - ends, home, -1, Strength: strength);
        }
        nodeOf.Clear();
        // How far each signal travels, which the game's signal delay is counted from.
        for (int i = 0; i < count; i++)
        {
            double length = 0;
            for (int at = i, step = 0; solved[at].NextHop is >= 0 and var next && step < count; at = next, step++)
                length += (nodes[next].PositionEcl - nodes[at].PositionEcl).Length();
            if (length > 0) solved[i] = solved[i] with { PathLength = length };
        }
    }

    /// <summary>
    /// In place of the game's own, for the network's nodes only: what was worked out when they were gathered. The
    /// game solves other sets of nodes too (its forecast of a signal to come), and those stay its own.
    /// </summary>
    private static bool Solve(ReadOnlySpan<CommsNode> nodes, Span<CommsRoute> routes)
    {
        if (nodes != solvedNodes.AsSpan(0, solvedCount)) return true;
        solved.AsSpan(0, solvedCount).CopyTo(routes);
        return false;
    }

    /// <summary>
    /// In place of the game's own: why a vessel has no signal, as the most hopeful thing to say of any linked node
    /// that could carry it. Vessels without a relay antenna carry nothing and are not counted; one whose relay
    /// antenna is in reach and in sight would carry it, so it must be without power.
    /// </summary>
    private static bool ExplainLoss(ReadOnlySpan<CommsNode> nodes, CommsOccluders occluders, ReadOnlySpan<CommsRoute> routes, int lost, ref CommsRoute __result)
    {
        var frame = Shown.GetValue(null)!;
        if (nodes != NodesOf(frame).AsSpan(0, CountOf(frame))) return true;
        var vessels = VehiclesOf(frame);
        var content = CampaignRuntime.Content;
        var rules = Universe.Rules.Comms;
        __result = CommsRoute.NothingInRange;
        for (int i = 0; i < nodes.Length; i++)
        {
            if (routes[i].Status != SignalStatus.Connected) continue;
            double serves = nodes[i].RangePowerMeters;
            bool station = nodes[i].Type == CommsNodeType.Station;
            if (!station)
            {
                if (vessels[i] is not { } vessel) continue;
                Relays.Antennas(vessel, content, out _, out var relay);
                if (relay is null) continue;
                serves = rules.VehiclePower(relay.RangePowerMeters);
            }
            var between = nodes[lost].PositionEcl - nodes[i].PositionEcl;
            var status = SignalStatus.OutOfRange;
            int occluder = -1;
            if (Brutal.Numerics.double3.Dot(between, between) <= serves * nodes[lost].RangePowerMeters)
                status = (occluder = occluders.FindBlocking(nodes[i].PositionEcl, nodes[lost].PositionEcl)) >= 0 ? SignalStatus.Occluded
                    : station ? SignalStatus.OutOfRange : SignalStatus.RelayUnpowered;
            if (status > __result.Status) __result = new(status, i, 0, -1, occluder);
        }
        return false;
    }

    /// <summary>
    /// A hop the game shows or colours by how much of its range it uses: up to a vessel, that range is by the
    /// vessel's relay antenna, where the game took its strongest.
    /// </summary>
    private static void AfterHop(ref CommsHop __result)
    {
        if (__result.ToVehicle is not { } to) return;
        Relays.Antennas(to, CampaignRuntime.Content, out var strongest, out var relay);
        if (strongest is not null && relay is not null && relay.RangePowerMeters < strongest.RangePowerMeters)
            __result = __result with { Range = __result.Range * Math.Sqrt(relay.RangePowerMeters / strongest.RangePowerMeters) };
    }
}
