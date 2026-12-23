using Brutal.ImGuiApi;
using Campaign.Core;
using KSA;

namespace Campaign.Ksa.UI;

/// <summary>The colours a skin lends the picker's list: its ink, a dimmer one, its mark, its warning, and a lit line with the ink that goes on it.</summary>
internal readonly record struct ListInk(uint Main, uint Dim, uint Mark, uint Alarm, uint Lit, uint OnLit, bool Glow);

/// <summary>
/// The vessel panel's picker: the vessels in flight as a list on the panel's own screen, in the order they are most
/// likely wanted (the one flown, the one looked at before this, those about the same body from the nearest out, then
/// the rest by where they are). Each line says where the vessel is, what its battery holds, whether home hears it,
/// what data waits aboard, and wears a mark when something there wants attention. Typing narrows the list, the
/// arrows walk it, Enter or a click picks, Escape puts it away: no field to click first.
/// </summary>
internal static class ShipPicker
{
    private readonly record struct Line(Vehicle Vessel, string Name, string Where, float Power, bool? Heard, double Mb, int Rank, double Away, string Urgent);

    private static readonly List<Line> Lines = [];
    private static ImInputString typed = new(24, "");
    private static int at;
    private static Vehicle? before;

    internal static bool Open { get; private set; }

    /// <summary>The vessels listed, in the order read.</summary>
    internal static IEnumerable<string> Names => Lines.Select(l => l.Name);

    internal static void Toggle()
    {
        Open = !Open;
        (typed, at) = (new(24, ""), 0);
    }

    /// <summary>The list, in a box of the panel (panel units), lines <paramref name="row"/> high.</summary>
    internal static void Draw(Paint p, Vehicle shown, float x, float y, float w, float h, float row, ListInk ink)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            Open = false;
            return;
        }
        // What is typed goes to a field nobody sees, kept under the keys while the list is up; the list shows it.
        ImGui.SetCursorScreenPos(p.Pixel(x, y));
        ImGui.SetNextItemWidth(w * p.Unit);
        if (!ImGui.IsAnyItemActive()) ImGui.SetKeyboardFocusHere();
        foreach (var hidden in (ImGuiCol[])[ImGuiCol.Text, ImGuiCol.InputTextCursor, ImGuiCol.TextSelectedBg, ImGuiCol.FrameBg, ImGuiCol.NavCursor])
            ImGui.PushStyleColor(hidden, in ConsoleStyle.Transparent);
        // No flag that holds the text back until Enter: the list narrows as it is typed.
        if (ImGui.InputText("##vessels", typed)) at = 0;
        ImGui.PopStyleColor(5);
        bool enter = ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false);
        string filter = typed.ToString().Trim();
        Gather(filter);

        int fit = Math.Max(1, (int)((h - 24) / row));
        if (ImGui.IsKeyPressed(ImGuiKey.DownArrow)) at++;
        if (ImGui.IsKeyPressed(ImGuiKey.UpArrow)) at--;
        at = Math.Clamp(at, 0, Math.Max(0, Lines.Count - 1));
        int first = Math.Clamp(at - fit / 2, 0, Math.Max(0, Lines.Count - fit));

        bool wide = w > 600;
        float whereX = x + w * (wide ? 0.36f : 0.44f), battX = x + w * (wide ? 0.74f : 0.86f), linkX = x + w * (wide ? 0.85f : 1) - (wide ? 0 : 8), dataX = x + w - 8;
        bool caret = (int)(ImGui.GetTime() * 2) % 2 == 0;
        p.Text(x + 8, y + 2, 12, filter.Length > 0 ? ink.Main : ink.Dim,
            filter.Length > 0 ? $"FIND: {filter.ToUpperInvariant()}{(caret ? "_" : "")}" : "TYPE A NAME TO FIND IT", glow: ink.Glow && filter.Length > 0);
        p.Text(battX, y + 3, 10, ink.Dim, "BATT", 1);
        p.Text(linkX, y + 3, 10, ink.Dim, "LINK", 1);
        if (wide) p.Text(dataX, y + 3, 10, ink.Dim, "DATA MB", 1);
        p.Line(x, y + 20, x + w, y + 20, ink.Dim, 1);

        if (Lines.Count == 0) p.Text(x + 8, y + 30, 13, ink.Dim, "NO VESSEL BY THAT NAME");
        for (int i = first; i < Math.Min(Lines.Count, first + fit); i++)
        {
            var line = Lines[i];
            float top = y + 24 + (i - first) * row, text = top + (row - 16) / 2;
            ImGui.PushID(i);
            bool click = p.Hit("vessel", x, top, w, row - 2);
            if (ImGui.IsItemHovered() && (ImGui.GetIO().MouseDelta.X != 0 || ImGui.GetIO().MouseDelta.Y != 0)) at = i;
            ImGui.PopID();
            bool lit = i == at;
            if (lit) p.Box(x, top, w, row - 2, ink.Lit, 3);
            uint main = lit ? ink.OnLit : line.Rank == 0 ? ink.Main : ink.Mark, dim = lit ? ink.OnLit : ink.Dim, alarm = lit ? ink.OnLit : ink.Alarm;
            // The flown vessel wears the dot it wears in the panel's header; the one on the panel now, an arrow.
            if (line.Rank == 0) p.Dot(x + 10, top + row / 2 - 1, 4, main);
            else if (ReferenceEquals(line.Vessel, shown)) p.Text(x + 5, text, 13, main, ">");
            int most = (int)((whereX - x - 34) / 8.6f);
            float nameW = p.Text(x + 22, text, 14, line.Urgent.Length > 0 ? alarm : main, line.Name.Length > most ? line.Name[..most] : line.Name, glow: ink.Glow && !lit);
            if (line.Urgent.Length > 0) p.Text(x + 28 + nameW, text + 2, 11, alarm, "! " + line.Urgent);
            int room = (int)((battX - 44 - whereX) / 7.2f);
            p.Text(whereX, text + 2, 11, dim, line.Where.Length > room ? line.Where[..room] : line.Where);
            p.Text(battX, text + 1, 12, line.Power is >= 0 and < 0.1f ? alarm : dim, line.Power < 0 ? "--" : $"{line.Power * 100:0}%", 1);
            p.Text(linkX, text + 1, 12, line.Heard == false ? alarm : dim, line.Heard switch { true => "OK", false => "NONE", _ => "--" }, 1);
            if (wide) p.Text(dataX, text + 1, 12, line.Mb > 0.005 ? main : dim, line.Mb > 0.005 ? $"{line.Mb:0.0}" : "--", 1);
            if (click) Pick(line, shown);
        }
        if (Lines.Count > fit) p.Text(x + w, y + h - 12, 10, ink.Dim, $"{first + 1}-{Math.Min(Lines.Count, first + fit)} OF {Lines.Count}", 1);
        if (enter && at < Lines.Count) Pick(Lines[at], shown);
        VesselPanel.Hint("ARROWS OR POINTER CHOOSE.  ENTER OR A CLICK PICKS.  ESC PUTS THE LIST AWAY.");
    }

    private static void Pick(Line line, Vehicle shown)
    {
        if (!ReferenceEquals(line.Vessel, shown)) before = shown;
        VesselPanel.Watch(line.Rank == 0 ? null : line.Vessel);
        Open = false;
    }

    private static void Gather(string filter)
    {
        Lines.Clear();
        if (CampaignRuntime.State is not { } state) return;
        var content = CampaignRuntime.Content;
        var flown = Program.ControlledVehicle;
        var from = flown?.GetPositionEcl() ?? default;
        foreach (var vessel in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            bool isFlown = ReferenceEquals(vessel, flown);
            if (vessel.IsDisposed || vessel.Parts.Root is not { } root || !isFlown && (vessel.IsDebris || vessel is KittenEva)) continue;
            string name = $"{vessel.Id}".ToUpperInvariant();
            if (filter.Length > 0 && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            var conditions = ConditionsMonitor.Now(vessel);
            var (capacity, charge) = NativeCircuit.Read(vessel, root);
            float power = capacity > 0 ? (float)(charge / capacity) : -1;
            double mb = 0;
            bool? heard = null;
            if (EquipmentIndex.ByVessel.TryGetValue(vessel, out var parts))
            {
                heard = conditions.Link.LineOfSight;
                foreach (var part in parts)
                    if (state.Equipment.TryGetValue(part.Key, out var equipment))
                        mb += VesselSimulation.Stored(content, equipment, samples: false) + VesselSimulation.Stored(content, equipment, samples: true);
            }
            bool near = flown is not null && ReferenceEquals(vessel.Parent, flown.Parent);
            Lines.Add(new(vessel, name, $"{conditions.Body.Id} / {Situations.Classify(content.Body(conditions.Body.Id), conditions).Title()}".ToUpperInvariant(),
                power, heard, mb, isFlown ? 0 : ReferenceEquals(vessel, before) ? 1 : near ? 2 : 3, (vessel.GetPositionEcl() - from).Length(),
                VesselStatus.Urgent(vessel, power, heard)));
        }
        Lines.Sort(static (a, b) => a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank) : a.Rank == 2 ? a.Away.CompareTo(b.Away)
            : string.CompareOrdinal(a.Where, b.Where) is not 0 and var by ? by : string.CompareOrdinal(a.Name, b.Name));
    }
}
