using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Generators that need no engine, for ported KSP parts. The game's own generator is an engine's alternator: it
/// makes power while the engine of its part runs, and nothing on a part without one. A ported RTG, launch clamp
/// supply or fuel cell carries that same generator (so the game shows it, wires it and counts it like any other)
/// and this runs it.
/// <para>
/// A plain generator gives its rated power always. A fuel cell (<c>ported/&lt;mod&gt;/cells.json</c>, written by
/// tools/port_ksp_parts.py from Kerbalism's fuel cell process or a KSP converter) burns propellants for it:
/// hydrogen and oxygen, or what an APU takes. They are drawn through the game's own plumbing from the tanks
/// within its reach, and it follows the load: it tops the batteries of its circuit up to nine tenths and rests
/// above that, so that solar panels are used first and nothing is burnt for a full battery. To the tanks it is a
/// consumer like an engine, or like a thruster when it burns what thrusters do: a tank none of those claims
/// offers its mix and is filled with it, and a tank filled with the same for an engine feeds it too.
/// </para>
/// </summary>
internal static class Generators
{
    private sealed record Recipe(double Watts, Dictionary<string, double> Burns, string? Role = null)
    {
        /// <summary>Whose tanks it draws from: the engines', or the thrusters' with the small plumbing those have.</summary>
        internal bool Service => Role == "Thruster";

        private ReactantMix? mix;

        /// <summary>Reactants burnt per joule made, kg.</summary>
        internal double KgPerJoule => kgPerJoule ??= Burns.Values.Sum();
        private double? kgPerJoule;

        /// <summary>What it burns, by mass share. Built on first use: substances load after the mod.</summary>
        internal ReactantMix Mix => mix ??= new ReactantMix([.. Burns.Select(burn =>
        {
            var hash = KeyHash.Make(burn.Key);
            return new Reactant { Hash = hash, MassFraction = (float)(burn.Value / KgPerJoule), SubstancePhase = SubstanceLibrary.GetSubstancePhaseOrThrow(hash, burn.Key) };
        })]);
    }

    /// <summary>One fuel cell, as the game's plumbing sees it, and the energy of the reactants it has drawn and not yet given.</summary>
    private sealed class Cell(Part part, Recipe recipe) : IResourceConsumer
    {
        internal readonly Recipe Recipe = recipe;
        internal ResourceManager? Tanks;
        internal double Credit;

        public ConsumerRole Role => Recipe.Service ? ConsumerRole.Thruster : ConsumerRole.Engine;
        public ReactantMix DesiredMix => Recipe.Mix;
        public float MaxConsumptionRate => (float)(Recipe.Watts * Recipe.KgPerJoule);
        public ReadOnlySpan<Tank> FeedTanks => part.FullPart.SubtreeModules.Get<Tank>();
        public ReadOnlySpan<Part.Connector> FeedConnectors => part.FullPart.Connectors;
        public ConnectorCapability PlumbingCapability => Recipe.Service ? ConnectorCapability.ServiceFluid : ConnectorCapability.BulkFluid;
    }

    private const string Ported = "Ksp_";
    // A fuel cell rests while the batteries it can reach are fuller than this.
    internal const double FullChargeFraction = 0.9;
    // Reactants are drawn in lumps, as the game draws a crew's air: a tank's contents are single precision, and
    // the few milligrams a step would ask for are below what a large tank can lose at all.
    private const double LumpKg = 0.02;
    // A tank offers the mix of the nearest consumer that reaches it. A fuel cell stands back behind any engine.
    private const int Behind = 1 << 16;

    private static readonly Dictionary<string, Recipe> Recipes = [];
    private static readonly ConditionalWeakTable<Generator, Cell> Cells = [];

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string ported = Path.Combine(modDirectory, "ported");
        if (!Directory.Exists(ported)) return;
        foreach (string file in Directory.GetFiles(ported, "cells.json", SearchOption.AllDirectories))
            foreach (var (part, recipe) in JsonSerializer.Deserialize<Dictionary<string, Recipe>>(File.ReadAllText(file)) ?? [])
                if (recipe is { Watts: > 0, Burns.Count: > 0 } && recipe.KgPerJoule > 0) Recipes[part] = recipe;

        harmony.Patch(AccessTools.Method(typeof(VehicleUpdateState), nameof(VehicleUpdateState.UpdateModules)),
            postfix: new HarmonyMethod(typeof(Generators), nameof(AfterModules)));
        harmony.Patch(AccessTools.Method(typeof(Generator), nameof(Generator.RecreateManager)),
            postfix: new HarmonyMethod(typeof(Generators), nameof(AfterRecreate)));
        harmony.Patch(AccessTools.Method(typeof(Generator), nameof(Generator.Dispose)),
            postfix: new HarmonyMethod(typeof(Generators), nameof(AfterDispose)));
        Log.Info($"generators: {Recipes.Count} ported part(s) are fuel cells.");
    }

    // The game is rebuilding what feeds what on a vehicle (in the editor, at launch, after staging or docking), and
    // has just rebuilt this generator's wiring: a fuel cell's plumbing is rebuilt with it.
    private static void AfterRecreate(Generator __instance, PartTree tree)
    {
        if (!Recipes.TryGetValue(__instance.Parent.FullPart.Template.Id, out var recipe)) return;
        var cell = Cells.GetValue(__instance, generator => new Cell(generator.Parent, recipe));
        cell.Tanks?.Dispose();
        var tanks = cell.Tanks = new ResourceManager(tree, __instance.Parent, cell) { FlowRule = FlowRule.NearestToFurtherest };
        foreach (var tank in tree.Modules.Get<Tank>())
            for (int i = 0; i < tank.AvailableConsumers.Count; i++)
                if (tank.AvailableConsumers[i].Manager == tanks) tank.AvailableConsumers[i] = (tanks, tank.AvailableConsumers[i].Distance + Behind);
    }

    private static void AfterDispose(Generator __instance)
    {
        if (!Cells.TryGetValue(__instance, out var cell)) return;
        cell.Tanks?.Dispose();
        cell.Tanks = null;
    }

    // Worker thread, once per step of a vehicle's modules, after the game's own have run.
    private static void AfterModules(VehicleUpdateState __instance, SimStep step)
    {
        var updaters = __instance.UpdateData.Updaters;
        double seconds = step.DeltaTime;
        if (seconds <= 0
            || !updaters.TryGetOrCreateTypeStateUpdater(out ModuleStateful<Generator, GeneratorState, EmptyStruct, EmptyStruct>.StateUpdater generators)
            || !ModuleStateful<Battery, BatteryState, EmptyStruct, EmptyStruct>.TryGetOrCreateFrom(updaters, out var batteries))
            return;

        foreach (var entry in generators.GetModulesAndNewStates())
        {
            var generator = entry.Module;
            // An engine's alternator is the game's to run.
            if (generator.EngineInstanceId != 0 || !generator.Parent.FullPart.Template.Id.StartsWith(Ported, StringComparison.Ordinal)
                || generator.Parent.FullPart.SubtreeModules.Get<EngineController>().Length > 0) continue;
            var circuit = generator.PowerManager;  // Asking for it also has the game rebuild the vehicle's plumbing if it changed.
            var charges = batteries.GetNewStates();
            double due = generator.Produced.Value() * seconds;
            Cell? cell = null;
            if (Recipes.ContainsKey(generator.Parent.FullPart.Template.Id))
                due = Cells.TryGetValue(generator, out cell) ? Burn(cell, circuit, charges, updaters, due) : 0;

            var given = new Joules(0f);
            if (due > 0) circuit.Produce(charges, new Joules((float)due), out given);
            if (cell is not null) cell.Credit -= given.Value();
            entry.State.Active = due > 0;
            entry.State.Produced = given.Differentiate(seconds);
        }
    }

    /// <summary>What a fuel cell gives this step, of the most it could: what its batteries are short of, as far as
    /// it has reactants for it. Draws those from the tanks when it runs out of what it drew before.</summary>
    private static double Burn(Cell cell, PowerManager circuit, Span<BatteryState> charges, ModuleStateUpdaters updaters, double most)
    {
        double capacity = 0, charge = 0;
        foreach (var battery in circuit.Batteries)
        {
            capacity += battery.MaximumCapacity.Value();
            charge += charges[battery.StatesIdx].Charge.Value();
        }
        double wanted = Math.Min(most, FullChargeFraction * capacity - charge);
        if (wanted <= 0) return 0;

        if (cell.Credit < wanted && cell.Tanks is { } tanks
            && ModuleStateful<Mole, MoleState, MoleGlobalState, EmptyStruct>.TryGetOrCreateFrom(updaters, out var moles))
        {
            var stored = moles.GetNewStates();
            var reactants = cell.Recipe.Mix.Reactants;
            // No more than the scarcer reactant allows: the other is not burnt for nothing.
            double lump = Math.Max(LumpKg, (wanted - cell.Credit) * cell.Recipe.KgPerJoule);
            foreach (var reactant in reactants) lump = Math.Min(lump, Stored(tanks, stored, reactant.SubstancePhase) / reactant.MassFraction);
            if (lump > 0)
            {
                foreach (var reactant in reactants) tanks.Consume(stored, reactant.SubstancePhase, (float)(lump * reactant.MassFraction), out _);
                cell.Credit += lump / cell.Recipe.KgPerJoule;
            }
        }
        return Math.Min(wanted, cell.Credit);
    }

    /// <summary>Main thread: true when the vehicle carries a fuel cell that still has credit or reactants to burn.</summary>
    internal static bool HasFueledCell(Vehicle vehicle, out Part? carrier)
    {
        carrier = null;
        var tree = vehicle.Parts;
        var generators = tree.Generators.Modules;
        if (generators.Length == 0 || Recipes.Count == 0) return false;
        ModuleStateful<Mole, MoleState, MoleGlobalState, EmptyStruct>.StateList? moles = null;
        bool checkedMoles = false;
        foreach (var generator in generators)
        {
            if (generator.EngineInstanceId != 0 || !Recipes.ContainsKey(generator.Parent.FullPart.Template.Id)) continue;
            if (!Cells.TryGetValue(generator, out var cell))
            {
                if (generator.Produced.Value() > 0) { carrier = generator.Parent; return true; }
                continue;
            }
            if (cell.Credit > 0) { carrier = generator.Parent; return true; }
            if (cell.Tanks is not { } tanks) continue;
            if (!checkedMoles)
            {
                checkedMoles = true;
                ModuleStateful<Mole, MoleState, MoleGlobalState, EmptyStruct>.TryGetFrom(tree.States, out moles);
            }
            if (moles is null) continue;
            bool hasAll = true;
            foreach (var reactant in cell.Recipe.Mix.Reactants)
            {
                if (Stored(tanks, moles, reactant.SubstancePhase) <= 0) { hasAll = false; break; }
            }
            if (hasAll) { carrier = generator.Parent; return true; }
        }
        return false;
    }

    /// <summary>How much of a substance the tanks a consumer may draw from hold, kg.</summary>
    private static double Stored(ResourceManager tanks, ReadOnlySpan<MoleState> stored, SubstancePhase phase)
    {
        double mass = 0;
        var order = tanks.ConsumptionOrder;
        for (int level = 0; level < order.LevelCount; level++)
            foreach (var tank in order[level])
                if (tank.PropellantUseEnabled && tank.TryGetMole(phase, out Mole mole)) mass += stored[mole.StatesIdx].Mass;
        return mass;
    }

    private static double Stored(ResourceManager tanks, ModuleStateful<Mole, MoleState, MoleGlobalState, EmptyStruct>.StateList moles, SubstancePhase phase)
    {
        double mass = 0;
        var order = tanks.ConsumptionOrder;
        for (int level = 0; level < order.LevelCount; level++)
            foreach (var tank in order[level])
                if (tank.PropellantUseEnabled && tank.TryGetMole(phase, out Mole mole) && mole.StatesIdx >= 0)
                    mass += moles.GetState(mole).Mass;
        return mass;
    }
}
