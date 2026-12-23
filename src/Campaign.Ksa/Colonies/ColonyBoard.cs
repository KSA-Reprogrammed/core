using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using Campaign.Core.Colonies;
using Campaign.Core.Crew;
using Campaign.Ksa.UI;
using KSA;

namespace Campaign.Ksa.Colonies;

/// <summary>
/// The colony's board (Alt+C): one flat dark sheet, no imitation of materials. Every resource has one colour,
/// the same wherever it shows. A status row says at a glance what is wrong; the supplies are tanks for fluids
/// and counted portions for stock; production is a flow: the buildings by kind, the lines of what they take and
/// give, and what one more of each costs; the supply horizon draws when each need runs out and when that kills;
/// power is a dial; the colonists fill one slot a bed; the log is a list. With no colony where the controlled
/// vessel stands, it offers to found one. Everything it does goes through <see cref="ColonyRuntime"/>.
/// </summary>
internal static class ColonyBoard
{
    internal static bool Visible;
    /// <summary>The colony shown; null: the one the controlled vessel is at, else the first.</summary>
    internal static string? ColonyId;

    private const float Width = 1480, Height = 820, Top = 104, Foot = 24;
    // Graphite, off-white, one mint accent; amber and red for trouble only; one colour a resource.
    private static readonly uint Ground = Paint.Rgb(0x0D0E10, 0.97f), Print = Paint.Rgb(0xF2F0EA), PrintSoft = Paint.Rgb(0x9A978F);
    private static readonly uint Ice = Paint.Rgb(0xD9D6CE), IceDim = Paint.Rgb(0x86837B);
    private static readonly uint Amber = Paint.Rgb(0xFFB000), Red = Paint.Rgb(0xFF4A32), Go = Paint.Rgb(0x38E1B8);
    private static readonly uint Draft = Paint.Rgb(0xF2F0EA), DraftSoft = Paint.Rgb(0xF2F0EA, 0.38f), DraftFaint = Paint.Rgb(0xF2F0EA, 0.10f);
    private static readonly Dictionary<string, uint> Tints = new(StringComparer.Ordinal)
    {
        ["O2(g)"] = Paint.Rgb(0x9FE3FF), ["H2O(l)"] = Paint.Rgb(0x3F8CFF), ["Food(s)"] = Paint.Rgb(0x9BD46A), ["LiOH(s)"] = Paint.Rgb(0xC59BFF),
        ["Ore"] = Paint.Rgb(0xC8A27A), ["Metal"] = Paint.Rgb(0xB8C4CC)
    };

    private static uint Tint(string resource) => Tints.GetValueOrDefault(resource, Ice);
    private static float needle = 180;

    internal static void Draw()
    {
        var io = ImGui.GetIO();
        if (!io.WantTextInput && io.KeyAlt && ImGui.IsKeyPressed(ImGuiKey.C, false)) Visible = !Visible;
        if (!Visible || !Program.IsLoaded || Program.Editor is not null || !ColonyRuntime.Active || CampaignRuntime.State is not { } state) return;
        VesselPanel.Tick();

        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale;
        using var sheet = new Sheet("##ColonyBoard", view.WorkPos + new float2((view.WorkSize.X / unit - Width) / 2 * unit, 44 * unit), new float2(Width * unit, Height * unit), unit,
            Sheet.Fixed | ImGuiWindowFlags.NoSavedSettings);
        if (!sheet.Open) return;
        var p = sheet.Paint;
        ImGui.SetNextItemAllowOverlap();
        p.Hit("colonyboard", 0, 0, Width, Height);
        Case(p);
        if (Key(p, "close", "CLOSE", Width - 28 - 84, 30, 84, 38)) Visible = false;

        var here = Program.ControlledVehicle is { IsDisposed: false } vessel ? vessel : null;
        var standing = here is null ? null : ColonyRuntime.At(here);
        var colonies = state.Colonies.Colonies;
        var colony = (ColonyId is null ? null : state.Colonies.Find(ColonyId)) ?? standing ?? (colonies.IsDefaultOrEmpty ? null : colonies[0]);
        if (colony is null) Empty(p, here);
        else Site(p, state, colony, ColonyRuntime.Visitor(colony), here is not null && standing is null ? here : null);
    }

    // ------------------------------------------------------------------ the sheet

    private static void Case(Paint p)
    {
        p.Box(0, 0, Width, Height, Ground);
        p.Box(0, 0, Width, 4, Go);
        p.Line(24, 88, Width - 24, 88, DraftFaint | 0x20000000);
    }

    /// <summary>The sheet's title. Its width.</summary>
    private static float Label(Paint p, float x, float y, string text)
    {
        Paint.Face = Faces.Stamp;
        float w = p.Text(x, y, 34, Print, text, 0);
        Paint.Face = null;
        return w;
    }

    private static void Empty(Paint p, Vehicle? here)
    {
        Label(p, 30, 24, "NO SITE SURVEYED");
        p.Text(Width / 2, Top + 250, 22, Draft, "A COLONY IS FOUNDED BY A VESSEL STANDING ON THE GROUND", 0.5f);
        var founding = CampaignRuntime.Content.Colonies.Founding ?? new Founding();
        string cost = string.Join(" and ", (founding.Cost ?? new Dictionary<string, double>()).Select(c => $"{c.Value:0} kg of {ColonyRuntime.Label(c.Key)}"));
        p.Text(Width / 2, Top + 286, 14, DraftSoft, $"Its builders lay the core: {founding.Builders} aboard{(cost.Length > 0 ? ", with " + cost + " in its tanks" : "")}. Land one, then come back here.", 0.5f);
        if (here is not null) Founding(p, here, Width / 2 - 170, Top + 340);
    }

    private static void Founding(Paint p, Vehicle here, float x, float y)
    {
        if (ColonyRuntime.Refused(here, null) is { } why)
        {
            p.Text(x, y + 10, 12.5f, Amber, why);
            return;
        }
        if (!Key(p, "found", "CHOOSE WHERE THE CORE GOES", x, y, 340, 38)) return;
        ColonyCenter.Survey(here);
        Visible = false;
    }

    // ------------------------------------------------------------------ a site

    private static void Site(Paint p, CampaignState state, Colony colony, Vehicle? docked, Vehicle? elsewhere)
    {
        var settings = CampaignRuntime.Content.Colonies;
        double at = colony.Clock, day = settings.DaySeconds;
        var colonists = ColonyRules.Colonists(state, colony).ToList();
        var (made, wanted) = ColonyRules.Power(colony, settings, at);
        int beds = ColonyRules.Housing(colony, settings, at);
        var left = ColonyRules.Forecast(colony, settings, colonists.Count);

        float x = 30 + Label(p, 30, 24, colony.Name.ToUpperInvariant()) + 24;
        p.Text(x, 32, 12, Print, $"{colony.Body.ToUpperInvariant()}   {Math.Abs(colony.Latitude):F2}° {(colony.Latitude >= 0 ? "N" : "S")}   {Math.Abs(colony.Longitude):F2}° {(colony.Longitude >= 0 ? "E" : "W")}");
        p.Text(x, 50, 12, PrintSoft, $"DAY {(at - colony.Founded) / day:F0}   SELF-SUFFICIENT {ColonyRules.SelfSufficiency(colony, settings, colonists.Count):P0}");

        // The lamp row: one lamp a worry, dark when there is nothing to say.
        float lamp = 520;
        foreach (var need in settings.Needs)
        {
            double seconds = left.GetValueOrDefault(need.Resource, double.PositiveInfinity);
            Lamp(p, ref lamp, ColonyRuntime.Label(need.Resource).ToUpperInvariant(), colonists.Count == 0 ? 0 : seconds <= 1 ? 3 : seconds < 10 * day ? 2 : 1);
        }
        lamp += 14;
        Lamp(p, ref lamp, "POWER", wanted > made + 1e-9 ? 3 : made > 0 ? 1 : 0);
        Lamp(p, ref lamp, "BEDS", beds == 0 ? 0 : colonists.Count >= beds ? 2 : 1);

        var all = state.Colonies.Colonies;
        float keys = Width - 28 - 84 - 12;
        if (all.Length > 1 && Key(p, "next", "NEXT SITE", keys -= 110, 30, 110, 38)) ColonyId = all[(all.IndexOf(colony) + 1) % all.Length].Id;
        if (elsewhere is not null && all.Length < ColonyBook.Most) Founding(p, elsewhere, keys - 12 - 340, 30);

        const float Left = 24, LeftW = 372, Mid = 412, MidW = 680, Right = 1108, RightW = Width - Right - 24, Tall = Height - Top - Foot;
        Supplies(p, colony, settings, colonists.Count, left, docked, Left, Top, LeftW, Tall);
        Flow(p, colony, settings, colonists.Count, Mid, Top, MidW, 500);
        Horizon(p, colony, settings, colonists.Count, left, Mid, Top + 516, MidW, Tall - 516);
        Meter(p, made, wanted, Right, Top, RightW, 178);
        Hooks(p, state, colonists, beds, docked, Right, Top + 190, RightW, 278);
        Strip(p, colony, settings, Right, Top + 480, RightW, Tall - 480);
    }

    /// <summary>A status mark: 0 nothing to say, 1 well, 2 watch it, 3 trouble (a solid block, which blinks).</summary>
    private static void Lamp(Paint p, ref float x, string label, int state)
    {
        uint lit = state switch { 1 => Go, 2 => Amber, 3 => Red, _ => IceDim };
        if (state == 3)
        {
            bool on = ImGui.GetTime() % 1.0 < 0.62;
            float w = p.Text(x + 10, 44, 13, 0u, label) + 20;
            if (on) p.Box(x, 38, w, 26, Red);
            else p.Frame(x, 38, w, 26, Red);
            p.Text(x + 10, 44, 13, on ? Paint.Rgb(0x07111D) : Red, label);
            x += w + 22;
            return;
        }
        if (state == 0) p.Frame(x, 45, 11, 11, lit);
        else p.Box(x, 45, 11, 11, lit);
        x += p.Text(x + 18, 44, 13, state == 0 ? IceDim : Print, label) + 18 + 22;
    }

    // ------------------------------------------------------------------ supplies

    private static void Supplies(Paint p, Colony colony, ColonySettings settings, int colonists, IReadOnlyDictionary<string, double> left, Vehicle? docked, float x, float y, float w, float h)
    {
        Instrument(p, x, y, w, h, "LIFE SUPPORT");
        if (docked is not null) p.Text(x + w, y + 5, 11.5f, Ice, docked.Id.ToUpperInvariant() + " HERE · IN / OUT", 1);
        int count = Math.Max(settings.Needs.Count, 1);
        float slot = (w - 32) / count, glass = Math.Min(58, slot - 22), top = y + 92, tall = 240;
        double first = left.Values.DefaultIfEmpty(double.PositiveInfinity).Min();
        for (int n = 0; n < settings.Needs.Count; n++)
        {
            string resource = settings.Needs[n].Resource;
            double stock = colony.Stock(resource), room = ColonyRules.Capacity(colony, settings, resource, colony.Clock);
            double seconds = left.GetValueOrDefault(resource, double.PositiveInfinity);
            uint colour = colonists > 0 && seconds <= 1 ? Red : colonists > 0 && seconds < 10 * settings.DaySeconds ? Amber : Ice;
            float cx = x + 16 + slot * (n + 0.5f), share = room > 0 ? (float)Math.Clamp(stock / room, 0, 1) : 0;

            // How long it lasts is the reading that matters: large, over the glass.
            string lasts = colonists == 0 ? "--" : seconds <= 1 ? "OUT" : double.IsInfinity(seconds) ? "HOLDS" : $"{seconds / settings.DaySeconds:0}";
            p.Text(cx, y + 38, 30, colour == Ice ? Print : colour, lasts, 0.5f);
            if (colonists > 0 && seconds > 1 && !double.IsInfinity(seconds)) p.Text(cx, y + 72, 11, IceDim, seconds == first ? "DAYS · FIRST" : "DAYS", 0.5f);

            if (resource.EndsWith("(s)", StringComparison.Ordinal)) Racks(p, cx - glass / 2, top, glass, tall, share, Tint(resource), colour == Ice ? DraftSoft : colour);
            else Glass(p, cx - glass / 2, top, glass, tall, share, Tint(resource), colour == Ice ? DraftSoft : colour);
            p.Text(cx, top + tall + 12, 11.5f, Ice, ColonyRuntime.Label(resource).ToUpperInvariant(), 0.5f);
            p.Text(cx, top + tall + 28, 11.5f, IceDim, $"{stock:0.#} / {room:0.#} kg", 0.5f);
            if (docked is not null && Tradable(docked, resource))
            {
                double kg = ImGui.GetIO().KeyShift ? 100 : 10;
                if (Key(p, "in" + resource, "IN", cx - 34, top + tall + 46, 32, 22)) ColonyRuntime.Carry(docked, resource, kg);
                if (Key(p, "out" + resource, "OUT", cx + 2, top + tall + 46, 32, 22)) ColonyRuntime.Carry(docked, resource, -kg);
            }
        }

        // The yard: what is stored that nobody eats or breathes, as stacks.
        float row = top + tall + 86;
        p.Line(x + 14, row - 10, x + w - 14, row - 10, Paint.Rgb(0xFFFFFF, 0.07f));
        p.Text(x + 16, row, 11.5f, IceDim, "YARD");
        row += 20;
        var needs = settings.Needs.Select(n => n.Resource).ToHashSet(StringComparer.Ordinal);
        foreach (string resource in settings.Buildings.SelectMany(b => b.Storage?.Keys ?? []).Distinct(StringComparer.Ordinal).Where(r => !needs.Contains(r)))
        {
            if (row + 52 > y + h - 30) break;
            double stock = colony.Stock(resource), room = ColonyRules.Capacity(colony, settings, resource, colony.Clock);
            p.Text(x + 16, row + 2, 11.5f, Ice, ColonyRuntime.Label(resource).ToUpperInvariant());
            p.Text(x + 16, row + 20, 11.5f, IceDim, $"{stock:0} / {room:0} kg");
            const int Cells = 24;
            int full = room > 0 ? (int)Math.Round(Cells * Math.Clamp(stock / room, 0, 1)) : 0;
            for (int i = 0; i < Cells; i++)
            {
                float cx = x + 130 + i % 12 * 18.5f, cy = row + 18 - i / 12 * 16;
                if (i < full) p.Box(cx, cy, 16, 13, Tint(resource));
                else p.Frame(cx, cy, 16, 13, Paint.Rgb(0xF2F0EA, 0.14f));
            }
            row += 54;
        }
        foreach (var (resource, share) in colony.Deposits)
        {
            p.Text(x + 16, y + h - 26, 11.5f, IceDim, $"GROUND HERE   {ColonyRuntime.Label(resource).ToUpperInvariant()} {share:P0}");
            break;
        }
    }

    /// <summary>A tank: what is in it stands in it.</summary>
    private static void Glass(Paint p, float x, float y, float w, float h, float share, uint fill, uint edge)
    {
        float level = (h - 6) * share;
        if (level > 1)
        {
            p.Box(x + 3, y + h - 3 - level, w - 6, level, fill & 0x00FFFFFF | 0xB3000000);
            // The surface moves a little: it is a liquid, not a bar.
            float swell = MathF.Sin((float)ImGui.GetTime() * 1.7f + x) * 0.8f;
            p.Line(x + 3, y + h - 3 - level + swell, x + w - 3, y + h - 3 - level - swell, fill, 2.5f);
        }
        for (int i = 1; i < 8; i++) p.Line(x + w - (i % 2 == 0 ? 14 : 8), y + h * i / 8, x + w, y + h * i / 8, DraftSoft);
        p.Frame(x, y, w, h, edge, 0, 1.6f);
    }

    /// <summary>Counted portions: canisters, rations.</summary>
    private static void Racks(Paint p, float x, float y, float w, float h, float share, uint fill, uint edge)
    {
        const int Columns = 3, Rows = 12;
        int full = (int)Math.Ceiling(Columns * Rows * share - 1e-6);
        float cw = (w - (Columns - 1) * 4) / Columns, ch = (h - (Rows - 1) * 4) / Rows;
        for (int i = 0; i < Columns * Rows; i++)
        {
            float cx = x + i % Columns * (cw + 4), cy = y + h - ch - i / Columns * (ch + 4);
            if (i < full) p.Box(cx, cy, cw, ch, fill);
            else p.Frame(cx, cy, cw, ch, edge == DraftSoft ? Paint.Rgb(0xF2F0EA, 0.14f) : edge & 0x00FFFFFF | 0x66000000);
        }
    }

    private static bool Tradable(Vehicle vessel, string resource)
    {
        if (ColonyRuntime.PhaseOf(resource) is not { } phase) return false;
        foreach (var mole in vessel.Parts.Moles.Modules)
            if (ReferenceEquals(mole.SubstancePhase, phase)) return true;
        return false;
    }

    // ------------------------------------------------------------------ production

    /// <summary>
    /// What the colony makes, as a flow. Down the middle the buildings by kind, each a tile: its symbol, one pip a
    /// building (white working, amber being built, red without power), and what one more costs: a click builds it.
    /// On the right everything that flows, with what it gains or loses a day; on the left the ground that is dug;
    /// last, the colonists, who only take. A line is a flow, in the colour of what flows, as thick as its rate, and
    /// dots run along it the way it goes while it flows.
    /// </summary>
    private static void Flow(Paint p, Colony colony, ColonySettings settings, int colonists, float x, float y, float w, float h)
    {
        Instrument(p, x, y, w, h, "PRODUCTION");
        var rates = ColonyRules.Rates(colony, settings, colonists);
        var running = ColonyRules.Running(colony, settings, colony.Clock).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.Count());
        float time = (float)ImGui.GetTime(), top = y + 44, tall = h - 48;

        // Right: everything that flows.
        var resources = settings.Buildings.SelectMany(b => (b.In?.Keys ?? []).Concat(b.Out?.Keys ?? []))
            .Concat(settings.Needs.Select(n => n.Resource)).Distinct(StringComparer.Ordinal).ToList();
        var at = new Dictionary<string, float>(StringComparer.Ordinal);
        float rx = x + w - 150;
        for (int i = 0; i < resources.Count; i++)
        {
            float ry = top + tall * (i + 0.5f) / resources.Count;
            at[resources[i]] = ry;
            double rate = rates.GetValueOrDefault(resources[i]);
            bool steady = Math.Abs(rate) < 0.005;
            p.Box(rx, ry - 15, 6, 30, Tint(resources[i]));
            p.Text(rx + 16, ry - 16, 13, Print, ColonyRuntime.Label(resources[i]).ToUpperInvariant());
            p.Text(rx + 16, ry + 2, 12, steady ? IceDim : rate > 0 ? Go : Ice, steady ? "steady" : $"{rate:+0.#;-0.#} kg a day");
        }

        double most = 1;
        foreach (var type in settings.Buildings)
            foreach (double rate in (type.In?.Values ?? []).Concat(type.Out?.Values ?? [])) most = Math.Max(most, rate);
        float Thick(double rate) => 1.5f + 5 * MathF.Sqrt((float)Math.Clamp(rate / most, 0, 1));

        // Middle: the buildings by kind, then the colonists.
        int rows = settings.Buildings.Count + 1;
        float nx = x + 150, nw = 260, rowH = Math.Min(84, tall / rows), nh = rowH - 10;
        string? told = null;
        for (int r = 0; r < settings.Buildings.Count; r++)
        {
            var type = settings.Buildings[r];
            float ny = top + rowH * r, mid = ny + nh / 2;
            var built = colony.Buildings.Where(b => b.Type == type.Id).ToList();
            int lit = running.GetValueOrDefault(type.Id);
            bool core = type.Id == settings.Core, works = lit > 0;
            var price = type.Cost ?? new Dictionary<string, double>();
            var lacking = price.Where(c => colony.Stock(c.Key) + 1e-9 < c.Value).ToList();
            bool can = !core && lacking.Count == 0;
            bool clicked = p.Hit("kind" + type.Id, nx, ny, nw, nh), over = ImGui.IsItemHovered();
            uint ink = built.Count > 0 ? Print : IceDim;

            foreach (var (resource, rate) in type.Out ?? new Dictionary<string, double>())
                if (at.TryGetValue(resource, out float ry)) Link(p, nx + nw, mid - 7, rx - 12, ry - 4, Tint(resource), Thick(rate), works, time);
            foreach (var (resource, rate) in type.In ?? new Dictionary<string, double>())
                if (at.TryGetValue(resource, out float ry)) Link(p, rx - 12, ry + 4, nx + nw, mid + 7, Tint(resource), Thick(rate), works, time);
            if (type.Mined is { Length: > 0 } mined)
            {
                p.Text(x, mid - 16, 11.5f, IceDim, "GROUND");
                p.Text(x, mid, 12.5f, Tint(mined), $"{ColonyRuntime.Label(mined).ToUpperInvariant()} {colony.Deposits.GetValueOrDefault(mined):P0}");
                Link(p, x + 92, mid, nx, mid, Tint(mined), Thick((type.Out?.GetValueOrDefault(mined) ?? 0) * colony.Deposits.GetValueOrDefault(mined)), works, time);
            }

            p.Box(nx, ny, nw, nh, Paint.Rgb(0xF2F0EA, over && can ? 0.13f : built.Count > 0 ? 0.06f : 0.02f));
            p.Frame(nx, ny, nw, nh, over && can ? Go : built.Count > 0 ? DraftSoft : Paint.Rgb(0xF2F0EA, 0.16f), 0, 1.3f);
            Symbol(p, type.Id, nx + 36, mid, ink, 0.78f);
            p.Text(nx + 74, ny + 7, 13.5f, ink, type.Name.ToUpperInvariant());
            if (type.Power != 0) p.Text(nx + nw - 10, ny + 8, 12, type.Power > 0 ? Go : IceDim, $"{type.Power:+0.#;-0.#} kW", 1);
            // One pip a building.
            int pips = Math.Min(built.Count, 5);
            for (int i = 0; i < pips; i++)
            {
                float px = nx + 74 + i * 16, py = ny + nh - 21;
                if (built[i].Ready > colony.Clock)
                {
                    float done = type.BuildDays > 0 ? (float)Math.Clamp(1 - (built[i].Ready - colony.Clock) / (type.BuildDays * settings.DaySeconds), 0, 1) : 1;
                    p.Frame(px, py, 11, 11, Amber);
                    p.Box(px, py + 11 * (1 - done), 11, 11 * done, Amber);
                }
                else if (lit-- > 0) p.Box(px, py, 11, 11, Print);
                else
                {
                    p.Frame(px, py, 11, 11, Red);
                    p.Line(px, py + 11, px + 11, py, Red, 1.5f);
                }
            }
            var next = built.Where(b => b.Ready > colony.Clock).Select(b => b.Ready).DefaultIfEmpty(0).Min();
            if (next > 0) p.Text(nx + nw - 10, ny + nh - 22, 11.5f, Amber, $"{(next - colony.Clock) / settings.DaySeconds:0.0} d", 1);
            if (!core)
            {
                string cost = string.Join(" + ", price.Select(c => $"{c.Value:0} kg {ColonyRuntime.Label(c.Key).ToLowerInvariant()}"));
                float tx = nx + 74 + (pips > 0 ? pips * 16 + 8 : 0);
                if (built.Count > pips) tx += p.Text(tx, ny + nh - 23, 11.5f, ink, $"x{built.Count}") + 8;
                if (lacking.Count > 0) p.Text(tx, ny + nh - 23, 11.5f, Amber, $"needs {lacking[0].Value:0} kg {ColonyRuntime.Label(lacking[0].Key).ToLowerInvariant()}");
                else if (next <= 0 || pips < 3) p.Text(tx, ny + nh - 23, 11.5f, over ? Go : IceDim, over ? type.Footprint > 0 ? "CLICK, THEN PICK ITS PLACE" : "CLICK TO BUILD" : $"+1  {cost}  {type.BuildDays:0.#} d");
                if (can && clicked)
                {
                    if (type.Footprint > 0)
                    {
                        // It takes ground: the place is chosen from the colony's own view.
                        ColonyCenter.Place(colony.Id, type.Id);
                        Visible = false;
                    }
                    else ColonyRuntime.Order(colony.Id, type.Id);
                }
            }
            if (over) told = Tells(type, colony);
        }

        // The colonists: the last consumer.
        {
            float ny = top + rowH * (rows - 1), mid = ny + nh / 2;
            foreach (var need in settings.Needs)
                if (at.TryGetValue(need.Resource, out float ry))
                    Link(p, rx - 12, ry + 4, nx + nw, mid, Tint(need.Resource), Thick(need.PerDay * Math.Max(colonists, 1)), colonists > 0 && colony.Stock(need.Resource) > 0, time);
            p.Box(nx, ny, nw, nh, Paint.Rgb(0xF2F0EA, colonists > 0 ? 0.06f : 0.02f));
            p.Frame(nx, ny, nw, nh, colonists > 0 ? DraftSoft : Paint.Rgb(0xF2F0EA, 0.16f), 0, 1.3f);
            uint ink = colonists > 0 ? Print : IceDim;
            p.Ring(nx + 36, mid - 3, 13, ink, 1.6f);
            p.Box(nx + 28, mid - 8, 16, 8, ink, 4);
            p.Line(nx + 26, mid + 14, nx + 46, mid + 14, ink, 1.6f);
            p.Text(nx + 74, ny + 7, 13.5f, ink, "COLONISTS");
            for (int i = 0; i < Math.Min(colonists, 10); i++) p.Box(nx + 74 + i * 16, ny + nh - 21, 11, 11, Print);
            if (colonists == 0) p.Text(nx + 74, ny + nh - 23, 11.5f, IceDim, "nobody here");
        }
        if (told is not null) ImGui.SetTooltip(told);
    }

    /// <summary>A flow from one point to another: an S of line, with dots running along it while it flows.</summary>
    private static void Link(Paint p, float x0, float y0, float x1, float y1, uint tint, float thick, bool flowing, float time)
    {
        const int Steps = 24;
        uint line = tint & 0x00FFFFFF | (flowing ? 0x80000000u : 0x2E000000u);
        float lx = x0, ly = y0;
        for (int i = 1; i <= Steps; i++)
        {
            float t = i / (float)Steps, px = x0 + (x1 - x0) * t, py = y0 + (y1 - y0) * (t * t * (3 - 2 * t));
            p.Line(lx, ly, px, py, line, thick);
            (lx, ly) = (px, py);
        }
        if (!flowing) return;
        for (int k = 0; k < 3; k++)
        {
            float t = (time * 0.3f + k / 3f) % 1;
            p.Dot(x0 + (x1 - x0) * t, y0 + (y1 - y0) * (t * t * (3 - 2 * t)), thick / 2 + 1.8f, tint);
        }
    }

    private static string Tells(BuildingType type, Colony colony)
    {
        string text = type.Name;
        if (type.Power != 0) text += $"\n{(type.Power > 0 ? "Makes" : "Draws")} {Math.Abs(type.Power):0.#} kW";
        if (type.Housing > 0) text += $"\n{type.Housing} beds";
        foreach (var (resource, rate) in type.In ?? new Dictionary<string, double>()) text += $"\nTakes {rate:0.#} kg of {ColonyRuntime.Label(resource).ToLowerInvariant()} a day";
        foreach (var (resource, rate) in type.Out ?? new Dictionary<string, double>())
            text += $"\nMakes {rate * (type.Mined == resource ? colony.Deposits.GetValueOrDefault(resource) : 1):0.#} kg of {ColonyRuntime.Label(resource).ToLowerInvariant()} a day";
        return text + "\nWithout power the last built go dark first.";
    }

    /// <summary>A building as a plan symbol. Those of the shipped buildings are drawn here; any other gets a plain lot.</summary>
    private static void Symbol(Paint p, string id, float x, float y, uint c, float s)
    {
        switch (id)
        {
            case "core":
                p.Ring(x, y, 24 * s, c, 1.6f);
                p.Ring(x, y, 12 * s, c, 1.2f);
                for (int i = 0; i < 4; i++)
                {
                    float a = (45 + i * 90) * MathF.PI / 180;
                    p.Line(x + 12 * s * MathF.Cos(a), y + 12 * s * MathF.Sin(a), x + 30 * s * MathF.Cos(a), y + 30 * s * MathF.Sin(a), c, 1.4f);
                }
                p.Dot(x, y, 3 * s, c);
                break;
            case "habitat":
                p.Frame(x - 26 * s, y - 15 * s, 52 * s, 30 * s, c, 15 * s, 1.6f);
                p.Line(x - 9 * s, y - 15 * s, x - 9 * s, y + 15 * s, c);
                p.Line(x + 9 * s, y - 15 * s, x + 9 * s, y + 15 * s, c);
                p.Ring(x, y, 4 * s, c);
                break;
            case "solar":
                for (int i = 0; i < 6; i++)
                {
                    float px = x - 27 * s + i % 3 * 19 * s, py = y - 17 * s + i / 3 * 18 * s;
                    p.Frame(px, py, 16 * s, 15 * s, c, 0, 1.3f);
                    p.Line(px, py + 15 * s, px + 16 * s, py, c);
                }
                break;
            case "drill":
                p.Line(x - 18 * s, y + 20 * s, x, y - 24 * s, c, 1.6f);
                p.Line(x + 18 * s, y + 20 * s, x, y - 24 * s, c, 1.6f);
                p.Line(x - 18 * s, y + 20 * s, x + 18 * s, y + 20 * s, c, 1.6f);
                p.Line(x - 10 * s, y, x + 10 * s, y, c);
                p.Line(x - 10 * s, y, x + 14 * s, y + 10 * s, c);
                p.Line(x, y - 24 * s, x, y + 26 * s, c, 1.2f);
                p.Ring(x, y + 20 * s, 5 * s, c);
                break;
            case "pad":
                p.Ring(x, y, 24 * s, c, 1.6f);
                p.Line(x - 9 * s, y - 11 * s, x - 9 * s, y + 11 * s, c, 1.6f);
                p.Line(x + 9 * s, y - 11 * s, x + 9 * s, y + 11 * s, c, 1.6f);
                p.Line(x - 9 * s, y, x + 9 * s, y, c, 1.6f);
                break;
            case "smelter":
                p.Frame(x - 24 * s, y - 8 * s, 34 * s, 28 * s, c, 0, 1.6f);
                p.Frame(x + 12 * s, y - 24 * s, 10 * s, 44 * s, c, 0, 1.4f);
                p.Arc(x - 7 * s, y + 20 * s, 10 * s, 0, 180, c, 1.4f);
                p.Line(x - 24 * s, y + 2 * s, x + 10 * s, y + 2 * s, c);
                break;
            default:
                p.Frame(x - 20 * s, y - 20 * s, 40 * s, 40 * s, c, 0, 1.6f);
                p.Line(x - 20 * s, y - 20 * s, x + 20 * s, y + 20 * s, c);
                p.Line(x - 20 * s, y + 20 * s, x + 20 * s, y - 20 * s, c);
                break;
        }
    }

    // ------------------------------------------------------------------ the supply horizon

    /// <summary>
    /// When each need runs out, drawn on one line of days from now: a bar while it lasts, hatched while the
    /// colonists go without, and a cross where that kills. The buildings being finished are flags on the scale.
    /// </summary>
    private static void Horizon(Paint p, Colony colony, ColonySettings settings, int colonists, IReadOnlyDictionary<string, double> left, float x, float y, float w, float h)
    {
        Instrument(p, x, y, w, h, "SUPPLY HORIZON");
        double day = settings.DaySeconds, furthest = 30;
        foreach (var need in settings.Needs)
            if (left.GetValueOrDefault(need.Resource, double.PositiveInfinity) is var s && double.IsFinite(s)) furthest = Math.Max(furthest, (s + need.DeadHours * 3600) / day);
        double span = Math.Min(Math.Ceiling(furthest * 1.08 / 15) * 15, 360);
        float x0 = x + 104, x1 = x + w - 24, top = y + 40, bottom = y + h - 30;

        for (int i = 0; i <= 6; i++)
        {
            float gx = x0 + (x1 - x0) * i / 6;
            p.Line(gx, top - 4, gx, bottom, Paint.Rgb(0xFFFFFF, i == 0 ? 0.35f : 0.08f));
            p.Text(gx, bottom + 6, 11, IceDim, i == 0 ? "NOW" : $"+{span * i / 6:0} d", 0.5f);
        }
        foreach (var building in colony.Buildings)
            if ((building.Ready - colony.Clock) / day is > 0 and var days && days <= span)
            {
                float fx = x0 + (x1 - x0) * (float)(days / span);
                p.Line(fx, top - 10, fx, bottom, Paint.Rgb(0xFFB000, 0.45f));
                p.Box(fx, top - 10, 9, 6, Amber);
            }
        if (colonists == 0)
        {
            p.Text((x0 + x1) / 2, (top + bottom) / 2 - 8, 13, IceDim, "NOBODY LIVES HERE: NOTHING IS USED", 0.5f);
            return;
        }
        float row = (bottom - top) / Math.Max(settings.Needs.Count, 1);
        for (int n = 0; n < settings.Needs.Count; n++)
        {
            var need = settings.Needs[n];
            double seconds = left.GetValueOrDefault(need.Resource, double.PositiveInfinity);
            float cy = top + row * (n + 0.5f);
            bool holds = double.IsInfinity(seconds);
            uint colour = seconds <= 1 ? Red : seconds < 10 * day ? Amber : Ice;
            p.Text(x + 16, cy - 7, 11, colour, ColonyRuntime.Label(need.Resource).ToUpperInvariant());
            float end = holds ? x1 : x0 + (x1 - x0) * (float)Math.Clamp(seconds / day / span, 0, 1);
            if (end > x0 + 1) p.Box(x0, cy - 5, end - x0, 10, Tint(need.Resource));
            if (holds)
            {
                p.Text(x1 - 6, cy - 19, 11, Go, "HOLDS", 1);
                continue;
            }
            // Going without: hatched to the cross where it kills.
            double fatal = (Math.Max(seconds, 0) + need.DeadHours * 3600 - colony.Deprived.GetValueOrDefault(need.Resource)) / day;
            float dead = x0 + (x1 - x0) * (float)Math.Clamp(fatal / span, 0, 1);
            for (float hx = end + 3; hx < dead - 2; hx += 6) p.Line(hx, cy + 5, hx + 5, cy - 5, Paint.Rgb(0xFF4A32, 0.75f), 1.3f);
            if (fatal <= span)
            {
                p.Line(dead - 5, cy - 5, dead + 5, cy + 5, Red, 2.2f);
                p.Line(dead - 5, cy + 5, dead + 5, cy - 5, Red, 2.2f);
            }
            p.Text(Math.Min(end + 4, x1 - 60), cy - 19, 11, colour, seconds <= 1 ? "OUT" : $"{seconds / day:0.0} d");
        }
    }

    // ------------------------------------------------------------------ power

    private static void Meter(Paint p, double made, double wanted, float x, float y, float w, float h)
    {
        Instrument(p, x, y, w, h, "POWER");
        float cx = x + w / 2, cy = y + h - 34, r = 92;
        double full = Math.Max(Math.Max(made * 1.3, wanted * 1.1), 1);
        float reach = 180 - 180 * (float)Math.Clamp(made / full, 0, 1), want = 180 - 180 * (float)Math.Clamp(wanted / full, 0, 1);
        // The scale: green as far as the generators reach, red past it.
        p.Arc(cx, cy, r, reach, 180, Go & 0x00FFFFFF | 0xB0000000, 6);
        p.Arc(cx, cy, r, 0, reach, Red & 0x00FFFFFF | 0x90000000, 6);
        for (int i = 0; i <= 10; i++)
        {
            float a = (180 - i * 18) * MathF.PI / 180, inner = i % 5 == 0 ? r - 16 : r - 10;
            p.Line(cx + inner * MathF.Cos(a), cy - inner * MathF.Sin(a), cx + (r - 4) * MathF.Cos(a), cy - (r - 4) * MathF.Sin(a), DraftSoft);
        }
        // The needle is what the buildings want; it settles rather than jumps.
        needle += (want - needle) * 0.12f;
        float n = needle * MathF.PI / 180;
        p.Line(cx, cy, cx + (r - 8) * MathF.Cos(n), cy - (r - 8) * MathF.Sin(n), wanted > made + 1e-9 ? Red : Print, 2.4f);
        p.Dot(cx, cy, 5, Print);
        p.Text(x + 18, y + h - 26, 11, Ice, $"LOAD {wanted + 0.0:0.#} kW");
        p.Text(x + w - 18, y + h - 26, 11, Go, $"SUPPLY {made:0.#} kW", 1);
    }

    // ------------------------------------------------------------------ the colonists

    private static void Hooks(Paint p, CampaignState state, List<Kerbal> colonists, int beds, Vehicle? docked, float x, float y, float w, float h)
    {
        Instrument(p, x, y, w, h, $"COLONISTS   {colonists.Count} OF {beds} BEDS");
        const float tw = 100, th = 92;
        int shown = Math.Min(Math.Max(beds, colonists.Count), 3);
        for (int i = 0; i < shown; i++)
        {
            float tx = x + 16 + i % 3 * (tw + 8), ty = y + 44 + i / 3 * (th + 18);
            if (i < colonists.Count)
            {
                var kerbal = colonists[i];
                if (Tag(p, "home" + kerbal.Name, kerbal, tx, ty, tw, th, 1) && docked is not null && ColonyRuntime.Board(docked, kerbal.Name) is { } why) CampaignRuntime.Say(why);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"{kerbal.Name}, {kerbal.Trait}\n" + (docked is null ? "A vessel standing here can take them aboard" : $"Click: aboard {docked.Id}"));
            }
            else
            {
                // A bed with nobody in it: the hook, and where a tag would hang.
                p.Dash(tx, ty, tx + tw, ty, DraftSoft, 1, 4, 4);
                p.Dash(tx, ty + th, tx + tw, ty + th, DraftSoft, 1, 4, 4);
                p.Dash(tx, ty, tx, ty + th, DraftSoft, 1, 4, 4);
                p.Dash(tx + tw, ty, tx + tw, ty + th, DraftSoft, 1, 4, 4);
                p.Text(tx + tw / 2, ty + th / 2 - 6, 11, IceDim, "VACANT", 0.5f);
            }
        }
        if (Math.Max(beds, colonists.Count) > shown) p.Text(x + w, y + 5, 11.5f, IceDim, $"+{Math.Max(beds, colonists.Count) - shown}", 1);

        // Those who could move in: the crew of the vessel standing here, a rail of tags at the foot.
        var aboard = docked is null ? [] : ColonyRuntime.Crew(docked);
        float rail = y + h - 62;
        p.Line(x + 14, rail - 12, x + w - 14, rail - 12, Paint.Rgb(0xFFFFFF, 0.07f));
        if (aboard.Count == 0)
        {
            p.Text(x + 16, rail + 14, 11.5f, IceDim, docked is null ? "NO VESSEL STANDING AT THE COLONY" : $"NOBODY ABOARD {Cut(docked.Id.ToUpperInvariant(), 24)}");
            return;
        }
        bool room = colonists.Count < beds;
        p.Text(x + 16, rail - 6, 11, IceDim, $"ABOARD {Cut(docked!.Id.ToUpperInvariant(), 16)} · " + (room ? "CLICK TO MOVE IN" : beds == 0 ? "NO BED UNTIL THE CORE STANDS" : "NO BED LEFT"));
        for (int i = 0; i < Math.Min(aboard.Count, 3); i++)
        {
            var kerbal = state.Crew.Find(aboard[i]) ?? new Kerbal(aboard[i], Gender.Male, "", 0.5, 0.5);
            if (Tag(p, "in" + kerbal.Name, kerbal, x + 16 + i * (tw + 8), rail + 12, tw, 42, room ? 0.8f : 0.35f) && room && ColonyRuntime.MoveIn(docked, kerbal.Name) is { } why)
                CampaignRuntime.Say(why);
        }
    }

    /// <summary>A crew member in a slot: a helmet for a face, the name, the trade. True when clicked.</summary>
    private static bool Tag(Paint p, string id, Kerbal kerbal, float x, float y, float w, float h, float alpha)
    {
        bool clicked = p.Hit("tag" + id, x, y, w, h), over = ImGui.IsItemHovered(), tall = h > 50;
        uint line = Paint.Rgb(0xD6ECFF, alpha), soft = Paint.Rgb(0x8FB6CF, alpha);
        if (over) p.Box(x, y, w, h, Paint.Rgb(0xD6ECFF, 0.12f));
        p.Frame(x, y, w, h, over ? Draft : Paint.Rgb(0xD6ECFF, 0.45f * alpha), 0, 1.3f);
        if (tall)
        {
            p.Ring(x + w / 2, y + 26, 14, line, 1.6f);
            p.Box(x + w / 2 - 9, y + 21, 18, 9, line, 4);
            p.Line(x + w / 2 - 12, y + 42, x + w / 2 + 12, y + 42, line, 1.6f);
        }
        p.Text(x + w / 2, y + (tall ? 50 : 6), 13.5f, line, Cut(kerbal.Name.Split(' ')[0], 11), 0.5f);
        p.Text(x + w / 2, y + h - 20, 11, soft, Cut(kerbal.Trait.ToUpperInvariant(), 12), 0.5f);
        return clicked;
    }

    // ------------------------------------------------------------------ the log

    private static void Strip(Paint p, Colony colony, ColonySettings settings, float x, float y, float w, float h)
    {
        Instrument(p, x, y, w, h, "SITE LOG   " + colony.Id.ToUpperInvariant());
        int most = (int)((h - 48) / 22);
        float row = y + 42;
        p.Clip(x, y, w, h);
        foreach (var line in colony.Log.TakeLast(most).Reverse())
        {
            bool grave = line.Text.Contains("died");
            p.Text(x + 16, row, 12.5f, IceDim, $"D{(line.At - colony.Founded) / settings.DaySeconds:000}");
            p.Text(x + 64, row, 12.5f, grave ? Red : Ice, line.Text);
            row += 22;
        }
        p.Unclip();
    }

    // ------------------------------------------------------------------ parts

    /// <summary>A part of the sheet: its legend, ruled under, and a mark at the corner.</summary>
    private static void Instrument(Paint p, float x, float y, float w, float h, string legend)
    {
        p.Box(x, y + 4, 4, 14, Go);
        p.Text(x + 16, y + 3, 13, Print, legend);
        p.Line(x, y + 28, x + w, y + 28, DraftSoft);
    }

    private static bool Key(Paint p, string id, string label, float x, float y, float w, float height)
    {
        bool clicked = p.Hit("colony" + id, x, y, w, height);
        bool down = ImGui.IsItemActive(), over = ImGui.IsItemHovered();
        if (over) p.Box(x, y, w, height, Paint.Rgb(0xD6ECFF, down ? 0.32f : 0.14f));
        p.Frame(x, y, w, height, over ? Draft : DraftSoft, 0, 1.3f);
        float size = height > 30 ? 12.5f : 11;
        p.Text(x + w / 2, y + (height - size) / 2 - 2, size, over ? Print : Ice, label, 0.5f);
        return clicked;
    }

    private static string Cut(string text, int most) => text.Length <= most ? text : text[..(most - 3)].TrimEnd() + "...";
}
