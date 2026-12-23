using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace Campaign.Ksa.UI;

/// <summary>
/// What the pilot needs to know while the vessel in hand is being heated by the air (Reentry.cs): how hard, which
/// part is nearest to failing, and the ablator left. A small window in the game's own style, there only while
/// there is something to say.
/// </summary>
internal static class HeatReadout
{
    private static readonly float4 Warning = new(1f, 0.72f, 0.25f, 1f);
    private static readonly float4 Danger = new(1f, 0.35f, 0.25f, 1f);

    internal static void Draw()
    {
        if (!Program.IsLoaded || Program.Editor is not null || Program.ControlledVehicle is not { } vehicle
            || !Reentry.TryRead(vehicle, out var heat) || (heat.FluxWm2 < 20_000 && heat.Kelvin < 450))
            return;
        ImGui.SetNextWindowPos(new float2(1500, 180), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Re-entry heat", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse))
        {
            ImGui.Text($"Heating {heat.FluxWm2 / 1000:0} kW/m2");
            if (heat.MaxKelvin > 0)
            {
                double near = heat.Kelvin / heat.MaxKelvin;
                string line = $"{heat.Hottest}: {heat.Kelvin:0} K of {heat.MaxKelvin:0} K";
                if (near > 0.9) ImGui.TextColored(Danger, line);
                else if (near > 0.75) ImGui.TextColored(Warning, line);
                else ImGui.Text(line);
            }
            if (heat.AblatorLeft >= 0)
            {
                string line = $"Ablator {heat.AblatorLeft * 100:0} %";
                if (heat.AblatorLeft < 0.15) ImGui.TextColored(Danger, line);
                else ImGui.Text(line);
            }
        }
        ImGui.End();
    }
}
