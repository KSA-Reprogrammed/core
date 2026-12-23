using Brutal.ImGuiApi;
using Campaign.Core;
using Campaign.Core.Crew;
using Campaign.Ksa.UI;
using KSA;

namespace Campaign.Ksa.Crew;

/// <summary>One line of a crew list: who, how far along, and where (the vessel, or what became of them).</summary>
internal sealed record CrewRow(Kerbal Kerbal, int Level, double Experience, double NextLevel, string Note);

/// <summary>What the Astronaut Complex shows, worked out once a frame. Sizes are in interface units.</summary>
internal sealed record CrewView(CampaignState State, CampaignContent Content, List<CrewRow> Applicants, List<CrewRow> Available,
    List<CrewRow> Assigned, List<CrewRow> Lost, int Active, double Limit, double HireCost, float Width, float Height)
{
    internal bool Full => Active >= Limit;
    internal bool CanHire => !Full && HireCost <= State.Funds;
}

/// <summary>
/// The Astronaut Complex: who applies, who is on the payroll and where, who was lost; hiring and letting go. The
/// space center opens it by setting <see cref="Visible"/>, which it finds by name. <see cref="CrewKspSkin"/> draws it.
/// </summary>
internal static class AstronautComplex
{
    internal static bool Visible;

    private static readonly KspLooks<CrewKspSkin> Skins = new(new CrewKspSkin(KspTheme.Stock), new CrewKspSkin(KspTheme.ZTheme));
    private static double shownAt = -1;

    /// <summary>
    /// KSP's crew tooltip: the trade, then what this one can do at their level, one line for each skill a system here
    /// reads (none for a skill nothing uses yet).
    /// </summary>
    internal static string Tip(CampaignContent content, CrewRow row)
    {
        var k = row.Kerbal;
        var lines = new List<string> { $"{k.Name} ({content.Crew.TitleOf(k.Trait)})" };
        if (content.Crew.Traits.FirstOrDefault(t => t.Id == k.Trait)?.Description is { Length: > 0 } about) lines.Add(about);
        int level = Math.Max(row.Level, 0);
        if (CrewRules.Has(content, k, Autopilot.Skill))
            lines.Add("SAS: " + string.Join(", ", new[] { "attitude hold", "prograde", "normal and radial", "target and manoeuvre" }.Take(Math.Min(level, Autopilot.Full) + 1)));
        if (CrewRules.Has(content, k, Repack.Skill))
            lines.Add(level >= Repack.LevelNeeded ? "Repacks parachutes on EVA" : $"Repacks parachutes on EVA from level {Repack.LevelNeeded}");
        if (CrewRules.Has(content, k, "ConverterSkill") || CrewRules.Has(content, k, "DrillSkill"))
        {
            var units = Resources.ResourceRuntime.Catalog.Parts.Values
                .SelectMany(p => (p.Drills ?? []).Select(d => d.Specialist).Concat((p.Converters ?? []).Select(c => c.Specialist)))
                .Where(s => s?.Trait == k.Trait).ToList();
            if (units.Count > 0) lines.Add($"Drills and converters at {units.Max(s => s!.Bonus(level)):0%}");
        }
        return string.Join("\n", lines);
    }

    internal static void Close() => Visible = false;
    internal static void Hire(string name) => CrewRuntime.Hire(name);
    internal static void Sack(string name) => CrewRuntime.Sack(name);
    internal static void Dismiss(string name) => CrewRuntime.Dismiss(name);

    /// <summary>The look after this one that can be shown, or none when this is the only one.</summary>
    internal static string? OtherSkin => Skins.Other;
    internal static void TurnSkin() => Skins.Turn();

    internal static void Draw()
    {
        if (!Visible || !Program.IsLoaded || CampaignRuntime.State is not { } state) return;
        var content = CampaignRuntime.Content;
        if (!content.Crew.Enabled) { Visible = false; return; }
        VesselPanel.Tick();
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale, width = view.Size.X / unit, height = view.Size.Y / unit;
        Sheet.ToFront(ref shownAt);
        using var sheet = new Sheet("##AstronautComplex", view.Pos, view.Size, unit);
        if (!sheet.Open) return;
        // The whole screen is the building's: one wide button under everything, so nothing behind is clicked or dragged.
        ImGui.SetNextItemAllowOverlap();
        sheet.Paint.Hit("room", 0, 0, width, height);
        Skins.Current.Draw(sheet.Paint, View(state, content, width, height));
    }

    private static CrewView View(CampaignState state, CampaignContent content, float width, float height)
    {
        var steps = content.Crew.LevelExperience;
        CrewRow Row(Kerbal k)
        {
            int level = CrewRules.Level(k, state, content);
            string note = k.Status switch
            {
                RosterStatus.Assigned => k.Vessel is { Length: > 0 } vessel ? vessel : "ON A FLIGHT",
                RosterStatus.Dead => "KILLED IN ACTION",
                RosterStatus.Missing => "MISSING",
                _ => ""
            };
            return new(k, level, CrewRules.Experience(k, content), level < steps.Count ? steps[level] : steps[^1], note);
        }
        List<CrewRow> Rows(Func<Kerbal, bool> which) => [.. state.Crew.Members.Where(which).Select(Row)];
        return new(state, content, Rows(k => !k.Hired), Rows(k => k is { Hired: true, Status: RosterStatus.Available }),
            Rows(k => k is { Hired: true, Status: RosterStatus.Assigned }), Rows(k => k is { Hired: true, Status: RosterStatus.Dead or RosterStatus.Missing }),
            CrewRules.ActiveCount(state), CrewRules.ActiveLimit(state, content), CrewRules.HireCost(state, content), width, height);
    }
}
