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
    private static readonly AccessTools.FieldRef<CelestialSystem?> BuiltFor = Field<CelestialSystem?>("_builtFor");
    private static readonly AccessTools.FieldRef<Vehicle?[]> VehicleOf = Field<Vehicle?[]>("_vehicleOf");
    private static readonly AccessTools.FieldRef<Antenna?[]> AntennaOf = Field<Antenna?[]>("_antennaOf");
    private static readonly Dictionary<Vehicle, int> nodeOf = new(ReferenceEqualityComparer.Instance);

    private static AccessTools.FieldRef<T> Field<T>(string name) => AccessTools.StaticFieldRefAccess<T>(AccessTools.Field(typeof(CommsNetwork), name));

    internal static void Install(Harmony harmony)
    {
        var scale = new HarmonyMethod(typeof(GameNetwork), nameof(Scale));
        harmony.Patch(AccessTools.Method(typeof(CommsRules), nameof(CommsRules.VehiclePower)), postfix: scale);
        harmony.Patch(AccessTools.Method(typeof(CommsRules), nameof(CommsRules.StationPower)), postfix: scale);
        harmony.Patch(AccessTools.Method(typeof(CommsGraph), nameof(CommsGraph.Solve)), prefix: new HarmonyMethod(typeof(GameNetwork), nameof(Solve)));
        harmony.Patch(AccessTools.Method(typeof(CommsGraph), nameof(CommsGraph.ExplainLoss)), prefix: new HarmonyMethod(typeof(GameNetwork), nameof(ExplainLoss)));
        harmony.Patch(AccessTools.Method(typeof(CommsNetwork), "HopBetween"), postfix: new HarmonyMethod(typeof(GameNetwork), nameof(AfterHop)));
    }

    /// <summary>The home body's stations changed: the game's network lists them again the next time it is worked out.</summary>
    internal static void CountStationsAgain() => BuiltFor() = null;

    private static void Scale(ref double __result) => __result *= CampaignRuntime.SystemRangeScale;

    /// <summary>
    /// In place of the game's own: every vessel's route, from the campaign's network at this instant. The game's
    /// nodes are its stations, then its vessels with an antenna; a route says where a node's signal goes next.
    /// </summary>
    private static bool Solve(ReadOnlySpan<CommsNode> nodes, Span<CommsRoute> routes)
    {
        var vessels = VehicleOf();
        var antennas = AntennaOf();
        var content = CampaignRuntime.Content;
        // The station signals come home to: the campaign's, among the game's (one, unless a mod's body brings its own).
        var site = Relays.Station(Universe.GetElapsedSeconds())?.At;
        int home = -1;
        double nearest = double.PositiveInfinity;
        nodeOf.Clear();
        for (int i = 0; i < nodes.Length; i++)
        {
            if (nodes[i].Type != CommsNodeType.Station)
            {
                routes[i] = CommsRoute.Lost;
                if (vessels[i] is { } vessel) nodeOf[vessel] = i;
                continue;
            }
            routes[i] = new(SignalStatus.Connected, -1, 0, i, -1);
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
            var (linked, via, hops) = Relays.Route(vessel);
            if (!linked) continue;
            int next = home;
            if (via is not null && !nodeOf.TryGetValue(via, out next)) continue;
            routes[node] = new(SignalStatus.Connected, next, hops - ends, home, -1);
        }
        nodeOf.Clear();
        return false;
    }

    /// <summary>
    /// In place of the game's own: why a vessel has no signal, as the most hopeful thing to say of any linked node
    /// that could carry it. Vessels without a relay antenna carry nothing and are not counted; one whose relay
    /// antenna is in reach and in sight would carry it, so it must be without power.
    /// </summary>
    private static bool ExplainLoss(ReadOnlySpan<CommsNode> nodes, CommsOccluders occluders, ReadOnlySpan<CommsRoute> routes, int lost, ref CommsRoute __result)
    {
        var vessels = VehicleOf();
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
