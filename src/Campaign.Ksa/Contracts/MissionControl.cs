using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using Campaign.Core.Contracts;
using Campaign.Ksa.UI;
using KSA;

namespace Campaign.Ksa.Contracts;

/// <summary>
/// Mission Control: KSP's three lists of contracts, which one is out and which contract is picked; drawn by
/// <see cref="MissionControlKspSkin"/>. The space center opens it by setting <see cref="Visible"/>, which it finds by name.
/// </summary>
internal static class MissionControl
{
    internal static bool Visible;

    internal enum Tray { Offered, Active, Record }
    internal sealed record Slip(ContractDefinition Contract, ActiveContract? Active, int Times);

    // Which tray is out and which contract is picked up: the same in either look.
    internal static Tray Out;
    internal static string Picked = "";

    internal static void Draw()
    {
        if (!Visible || !Program.IsLoaded || CampaignRuntime.State is not { } state) return;
        VesselPanel.Tick();
        MissionControlKspSkin.Draw(state, CampaignRuntime.Content);
    }

    /// <summary>In flight, in the campaign window: the contracts taken and how each stands for the vessel being flown.</summary>
    internal static void DrawList(CampaignState state)
    {
        var content = CampaignRuntime.Content;
        if (ImGui.Button(Visible ? "Close Mission Control" : "Mission Control")) Visible = !Visible;
        if (state.Contracts.Active.IsEmpty) ImGui.TextDisabled("No contract taken.");
        var vessel = Program.ControlledVehicle is { IsDisposed: false } flown and not KittenEva ? ContractRuntime.Sight(flown, state) : null;
        foreach (var active in state.Contracts.Active)
        {
            if ((active.Own ?? ContractRules.Definition(state, content, active.Id)) is not { } contract) continue;
            if (!ImGui.CollapsingHeader(contract.Title, ImGuiTreeNodeFlags.DefaultOpen)) continue;
            foreach (var row in ContractRules.Status(state, content, active, vessel))
            {
                if (row is { Depth: 0, Objective: Group } || row.Objective.Hidden) continue;
                string line = new string(' ', Math.Max(0, row.Depth - 1) * 3) + (row.Objective is Group ? "" : row.Met ? "[x] " : "[ ] ") + row.Objective.TextFor(content)
                    + (!row.Met && row.Note.Length > 0 ? $"  ({row.Note})" : "");
                if (row.Met) ImGui.TextColored(new float4(0.37f, 0.88f, 0.69f, 1), line);
                else ImGui.Text(line);
            }
        }
    }

    internal static List<Slip> Slips(CampaignState state, CampaignContent content) => Out switch
    {
        Tray.Offered => [.. ContractRules.Available(state, content, ContractRuntime.Fleet).Where(c => !c.AutoAccept).Select(c => new Slip(c, null, 0))],
        Tray.Active => [.. state.Contracts.Active.Select(a => (Active: a, Contract: a.Own ?? ContractRules.Definition(state, content, a.Id)))
            .Where(x => x.Contract is not null).Select(x => new Slip(x.Contract!, x.Active, 0))],
        _ => [.. state.Contracts.Completed.Select(c => (c.Value, Contract: content.Contracts.TryGet(c.Key, out var known) ? known : null))
            .Where(x => x.Contract is not null).Select(x => new Slip(x.Contract!, null, x.Value))]
    };
}
