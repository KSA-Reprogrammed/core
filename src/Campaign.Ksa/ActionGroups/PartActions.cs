using System.Runtime.CompilerServices;
using Campaign.Ksa.Resources;
using Campaign.Ksa.UI;
using KSA;

namespace Campaign.Ksa.ActionGroups;

/// <summary>What a group's key asks of an action: its group just came on, just went off, or no state at all (flip).</summary>
internal enum Act { On, Off, Flip }

/// <summary>One thing a part does from a group: an id unique on the part (kept in saves), its name, the groups it is in
/// on a new part (bits, <see cref="Groups"/>), and the deed.</summary>
internal sealed record PartAction(string Id, string Name, int Default, Action<Vehicle, Act> Run);

/// <summary>
/// What each part can do from an action group, from what it carries: KSA's own modules (light switch, engines, RCS
/// thrusters, decouplers, chutes, deploy animation, docking ports) and this mod's systems (the gear and brakes of
/// wheels, ISRU units, science instruments), in KSP's words. As KSP's modules do: a light, a deploy toggle, gear and
/// brakes follow their group (on while it is on); an engine's, an RCS thruster's and a converter's toggle flip
/// whatever the group; the rest do one thing on any press. Built once a part, from its template. Main thread.
/// </summary>
internal static class PartActions
{
    private static readonly ConditionalWeakTable<Part, PartAction[]> Built = [];

    internal static PartAction[] Of(Part part) => Built.GetValue(part, Build);

    private static string W(int id, string ours, params object[] fill) => KspWords.Of("#autoLOC_" + id, ours, fill);

    private static bool Wanted(Act act, bool now) => act switch { Act.On => true, Act.Off => false, _ => !now };

    private static PartAction[] Build(Part part)
    {
        var list = new List<PartAction>();
        int none = 0;

        foreach (var consumer in part.Modules.Get<PowerConsumer>())
            if (consumer.LightSwitch)
            {
                list.Add(new("light", W(6001405, "Toggle Light"), Groups.Bit(Groups.Light), (_, act) => Light(part, act)));
                list.Add(new("light.on", W(6001406, "Light On"), none, (_, _) => Light(part, Act.On)));
                list.Add(new("light.off", W(6001407, "Light Off"), none, (_, _) => Light(part, Act.Off)));
                break;
            }

        EngineController[] engines = part.Modules.Get<EngineController>().ToArray();
        if (engines.Length > 0)
        {
            list.Add(new("engine", W(6001380, "Toggle Engine"), none, (v, _) => Activate(engines, v, !engines[0].IsActive)));
            list.Add(new("engine.on", W(6001382, "Activate Engine"), none, (v, _) => Activate(engines, v, true)));
            list.Add(new("engine.off", W(6001381, "Shutdown Engine"), none, (v, _) => Activate(engines, v, false)));
        }

        ThrusterController[] thrusters = part.Modules.Get<ThrusterController>().ToArray();
        if (thrusters.Length > 0)
            list.Add(new("rcs", W(6001370, "Toggle RCS Thrust"), none, (v, _) => Activate(thrusters, v, !thrusters[0].IsActive)));

        Decoupler[] decouplers = part.Modules.Get<Decoupler>().ToArray();
        if (decouplers.Length > 0)
            list.Add(new("decouple", W(6001443, "Decouple"), none, (v, _) =>
            {
                if (!part.IsRoot) Activate(decouplers, v, true);
            }));

        Parachute[] chutes = part.Modules.Get<Parachute>().ToArray();
        if (chutes.Length > 0)
        {
            // KSP's deploy arms the chute: it opens where it is safe, as KSA's Arm.
            list.Add(new("chute", W(6001348, "Deploy Chute"), none, (_, _) => { foreach (var chute in chutes) chute.Arm(); }));
            list.Add(new("chute.cut", W(6001347, "Cut Chute"), none, (_, _) => { foreach (var chute in chutes) chute.CutAway(); }));
        }

        DockingPort[] ports = part.Modules.Get<DockingPort>().ToArray();
        if (ports.Length > 0)
            list.Add(new("undock", W(6001444, "Undock"), none, (v, _) =>
            {
                foreach (var port in ports)
                    if (port.Docked)
                        InputEvents.VehicleDockingInputBuffer.Add(new InputEvents.VehicleDockingInputData { Vehicle = v, DockingPort = port, Undock = true });
            }));

        var (brakes, gear) = Tyres.Kit(part.Template.Id);
        if (gear)
            list.Add(new("gear", W(6001461, "Extend/Retract"), Groups.Bit(Groups.Gear), (_, act) => PartAnimations.Move(part, Wanted(act, Deployed(part)))));
        if (brakes)
            list.Add(new("brakes", W(6001458, "Brake"), Groups.Bit(Groups.Brakes), (_, act) => Groups.Brake(part, Wanted(act, Groups.Braking(part)))));
        if (!gear && part.Modules.Get<KeyframeAnimationModule>().Length > 0)
            Deployable(part, list);

        Isru(part, list);
        Instruments(part, list);
        return list.ToArray();
    }

    private static void Light(Part part, Act act)
    {
        if (part.LightSwitch is { } light) light.LightIsActive = Wanted(act, light.LightIsActive);
    }

    private static void Activate<T>(T[] modules, Vehicle v, bool on) where T : IActivate
    {
        foreach (IActivate module in modules)
            if (on) module.Activate(v);
            else module.Deactivate(v);
    }

    private static bool Deployed(Part part) =>
        PartAnimations.DeploymentOf(part) is KeyframeAnimationModule.DeploymentState.Deployed or KeyframeAnimationModule.DeploymentState.Deploying;

    /// <summary>The part's deploy animation: a solar panel's and an antenna's in KSP's three words for them (toggle,
    /// extend, retract), anything else (bay, ladder, cover) KSP's plain toggle.</summary>
    private static void Deployable(Part part, List<PartAction> list)
    {
        Action<Vehicle, Act> toggle = (_, act) => PartAnimations.Move(part, Wanted(act, Deployed(part)));
        bool solar = part.Modules.Get<SolarPanel>().Length > 0;
        bool antenna = !solar && CampaignRuntime.Content.TryEquipment(part.Template.Id, out var equipment) && equipment.Transmitter is not null;
        if (!solar && !antenna)
        {
            list.Add(new("deploy", W(6001329, "Toggle"), 0, toggle));
            return;
        }
        string kind = W(234196, "Antenna");
        list.Add(new("deploy", solar ? W(6001800, "Toggle Panels") : W(6001807, "Toggle " + kind, kind), 0, toggle));
        list.Add(new("deploy.on", solar ? W(6001801, "Extend Panel") : W(6001805, "Extend " + kind, kind), 0, (_, _) => PartAnimations.Move(part, true)));
        list.Add(new("deploy.off", solar ? W(6001802, "Retract Panel") : W(6001806, "Retract " + kind, kind), 0, (_, _) => PartAnimations.Move(part, false)));
    }

    /// <summary>Each drill and converter mode, by its name: KSP's start, stop and toggle (a flip), as the part's own keys work it.</summary>
    private static void Isru(Part part, List<PartAction> list)
    {
        if (!ResourceRuntime.Catalog.Parts.TryGetValue(part.Template.Id, out var does)) return;
        int drills = does.Drills?.Length ?? 0;
        for (int u = 0; u < does.Units; u++)
        {
            int unit = u;
            string name = ": " + (u < drills ? "Drill" : does.Converters![u - drills].Name);
            bool running() => CampaignRuntime.State is { } state && state.Isru.IsRunning(PartIdentity.GetOrAssign(part), unit);
            void run(bool on) => IsruLines.Set(part, does, PartIdentity.GetOrAssign(part), unit, on);
            list.Add(new($"isru.{u}", W(6001473, "Toggle Converter") + name, 0, (_, _) => run(!running())));
            list.Add(new($"isru.{u}.on", W(6001471, "Start Converter") + name, 0, (_, _) => run(true)));
            list.Add(new($"isru.{u}.off", W(6001472, "Stop Converter") + name, 0, (_, _) => run(false)));
        }
    }

    /// <summary>The part's own instruments (not its slots' picks): each follows its group, on while it is on.</summary>
    private static void Instruments(Part part, List<PartAction> list)
    {
        var content = CampaignRuntime.Content;
        if (!content.TryEquipment(part.Template.Id, out var equipment) || equipment.Experiments is not { Count: > 0 } experiments) return;
        foreach (string id in experiments)
        {
            string title = content.TryExperiment(id, out var experiment) ? experiment.Title : id;
            list.Add(new("science." + id, W(6001807, "Toggle " + title, title), 0, (_, act) =>
            {
                var key = PartIdentity.GetOrAssign(part);
                bool on = CampaignRuntime.State is { } state && state.Equipment.TryGetValue(key, out var held)
                    && held.Instruments.TryGetValue(id, out var instrument) && instrument.Enabled;
                CampaignRuntime.SetInstrument(key, id, Wanted(act, on));
            }));
        }
    }
}
