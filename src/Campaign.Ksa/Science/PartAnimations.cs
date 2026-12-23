using System.Runtime.CompilerServices;
using Campaign.Core;
using KSA;
using Deployment = KSA.KeyframeAnimationModule.DeploymentState;

namespace Campaign.Ksa;

/// <summary>
/// Ties a science part's own deploy animation (the game's Deploy / Retract) to what the campaign does with it.
/// <para>
/// A deployable antenna has two separate states: extended or not, and transmitting or not. It can only
/// transmit while fully extended: retracting it switches transmission off, and it comes on by itself when the
/// antenna finishes extending (it can then be switched off without retracting). An experiment part opens when
/// one of its experiments starts and closes when the last one stops; the player may still move it by hand.
/// </para>
/// Parts without an animation are left alone. Main thread only.
/// </summary>
internal static class PartAnimations
{
    private sealed class Link
    {
        internal KeyframeAnimationModule? Module;
        internal bool Seen;
        /// <summary>The last look: antenna fully extended, or experiments running.</summary>
        internal bool Last;
    }

    private static readonly ConditionalWeakTable<Part, Link> Links = [];

    /// <summary>Brings animations and campaign switches in line; returns the campaign, changed where an antenna's state forced a switch.</summary>
    internal static CampaignState Sync(CampaignState state)
    {
        var content = CampaignRuntime.Content;
        foreach (var parts in EquipmentIndex.ByVessel.Values)
            foreach (var part in parts)
            {
                var link = LinkOf(part.Part);
                if (link.Module is not { } module || !state.Equipment.TryGetValue(part.Key, out var equipment)
                    || !content.TryEquipment(equipment.PartId, out var definition)) continue;

                if (definition.Transmitter is not null)
                {
                    bool extended = StateOf(module) == Deployment.Deployed;
                    if (!extended && equipment.TransmitterEnabled)
                        state = CampaignRules.SetTransmitterEnabled(state, content, part.Key, false).State;
                    else if (extended && link.Seen && !link.Last && !equipment.TransmitterEnabled)
                        state = CampaignRules.SetTransmitterEnabled(state, content, part.Key, true).State;
                    link.Last = extended;
                }
                else
                {
                    bool running = equipment.AnyInstrumentEnabled;
                    if (link.Seen && running != link.Last) Move(module, running);
                    link.Last = running;
                }
                link.Seen = true;
            }
        return state;
    }

    /// <summary>Where a part's deploy animation stands, or null for a part that has none.</summary>
    internal static Deployment? DeploymentOf(Part part) => LinkOf(part).Module is { } module ? StateOf(module) : null;

    /// <summary>Starts extending or retracting a part, as the game's own Deploy / Retract does.</summary>
    internal static void Move(Part part, bool deploy)
    {
        if (LinkOf(part).Module is { } module) Move(module, deploy);
    }

    private static Link LinkOf(Part part) => Links.GetValue(part, static p =>
    {
        var modules = p.Modules.Get<KeyframeAnimationModule>();
        return new Link { Module = modules.Length > 0 ? modules[0] : null };
    });

    private static Deployment StateOf(KeyframeAnimationModule module) =>
        module.Parent?.Tree is { } tree && tree.States.TryGetTypeList(
            out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList states)
            ? states.GetModuleAndState(module).State.DeploymentState
            : Deployment.Retracted;

    private static void Move(KeyframeAnimationModule module, bool deploy) => module.TimeGoal = deploy ? module.Shared.Duration : 0f;
}
