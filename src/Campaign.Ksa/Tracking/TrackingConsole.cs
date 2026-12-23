using Brutal.ImGuiApi;
using Campaign.Ksa.UI;
using KSA;
using static Campaign.Ksa.UI.OurUi;

namespace Campaign.Ksa.Tracking;

/// <summary>
/// The Tracking Station where KSP's pictures of it are not installed, laid out as KSP's: the tracked objects in a panel
/// down the left of the map, KSP's kind filters over them as tiles (a click hides a kind, a right click shows it alone),
/// the vessels under the body each is at, the one picked with its figures and its keys: Fly, and Recover where it stands
/// on the home body (with what it pays back) or Terminate anywhere else, which asks first. Time warp, the signal's lines
/// and the way the camera travels are along the foot.
/// </summary>
internal static partial class TrackingStation
{
    private static Vehicle? shownChosen;
    private static (Vehicle Vessel, bool Recover)? ending;

    private static readonly string[] KindNames = ["Ships", "Probes", "EVA", "Debris"];

    private static void Console(Paint p, CelestialSystem system, IGameViewport game, float height)
    {
        using var figures = new Figures();
        bool live = ending == null;
        Pane(p, 0, 0, Width, height);
        Mark(p, Icon.Dish, Gap, 16, 22, Sub);
        Write(p, Gap + 34, 13, 19, Text, "Tracking Station", bold: true);
        if (IconButton(p, "close", Width - Gap - 36, 10, Icon.Close, "Back to the space center", live, size: 36)) Leave(game);
        p.Line(0, BarHeight, Width, BarHeight, Edge, 1);

        Filters(p, Gap, BarHeight + 16, Width - 2 * Gap, live);
        const float footer = 104;
        float detail = chosen is null ? 0 : 250;
        float listTop = BarHeight + 16 + 64, listH = height - listTop - footer - detail;
        Rows(p, system, game, Gap, listTop, Width - 2 * Gap, listH, live);
        if (chosen is { } picked) Detail(p, system, game, picked, Gap, height - footer - detail + 8, Width - 2 * Gap, detail - 16, live);
        Foot(p, Gap, height - footer, Width - 2 * Gap, live);

        if (ending is var (vessel, recover))
        {
            int aboard = Aboard(vessel);
            string text = recover
                ? CampaignRuntime.State is { Mode: not Core.CampaignMode.Sandbox } && Economy.Refund(vessel) is > 0 and var refund
                    ? $"It is brought home and its parts sold back for {refund:N0}. Whoever is aboard comes home with it." : "It is brought home. Whoever is aboard comes home with it."
                : aboard > 0 ? $"It is destroyed, and the {aboard} aboard are lost with it." : "It is destroyed: it stops being tracked.";
            int answer = Ask(p, Width, height, recover ? $"Recover {vessel.Id}?" : $"Terminate {vessel.Id}?", text,
                [recover ? "Recover" : "Terminate", "Keep"], Good, danger: !recover);
            if (answer == 0) End(system, vessel);
            if (answer >= 0) ending = null;
        }
    }

    /// <summary>A tile a kind, as KSP's filters, with how many there are: a click shows or hides it, a right click shows it alone (again: all).</summary>
    private static void Filters(Paint p, float x, float y, float width, bool live)
    {
        float each = (width - 3 * 8) / 4;
        for (int i = 0; i < 4; i++)
        {
            float kx = x + i * (each + 8);
            bool clicked = p.Hit("kind" + i, kx, y, each, 44) && live;
            bool over = ImGui.IsItemHovered();
            if (over) ImGui.SetTooltip("Click: show or hide. Right click: only these.");
            float hot = OurUi.Ease("kind" + i, over && live ? 1 : 0);
            Tile(p, null, kx, y, 44, shown[i] ? TrackingHue : Muted, shown[i], dim: !shown[i]);
            Glyph(p, (Kind)i, kx + 22, y + 22, 9, shown[i] ? Text : Muted);
            if (hot > 0) p.Box(kx, y, each, 44, Paint.Rgb(0xFFFFFF, 0.04f * hot));
            Write(p, kx + 54, y + 4, 14, shown[i] ? Text : Muted, KindNames[i], bold: true);
            Write(p, kx + 54, y + 23, 14, shown[i] ? Sub : Muted, $"{counts[i]}");
            if (over && live && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                bool alone = shown[i] && shown.Count(s => s) == 1;
                for (int k = 0; k < 4; k++) shown[k] = alone || k == i;
                scroll = 0;
            }
            else if (clicked) (shown[i], scroll) = (!shown[i], 0);
        }
    }

    /// <summary>The mark a kind is known by: a ship a wedge, a probe a diamond, one on EVA a dot, debris a cross.</summary>
    private static void Glyph(Paint p, Kind kind, float x, float y, float s, uint colour)
    {
        switch (kind)
        {
            case Kind.Ships: p.Triangle(x, y - s, x + s * 0.85f, y + s * 0.75f, x - s * 0.85f, y + s * 0.75f, colour); break;
            case Kind.Probes:
                p.Triangle(x, y - s, x + s * 0.8f, y, x, y + s, colour);
                p.Triangle(x, y - s, x, y + s, x - s * 0.8f, y, colour);
                break;
            case Kind.Eva: p.Dot(x, y, s * 0.6f, colour); break;
            default:
                p.Line(x - s * 0.7f, y - s * 0.7f, x + s * 0.7f, y + s * 0.7f, colour, s * 0.3f);
                p.Line(x - s * 0.7f, y + s * 0.7f, x + s * 0.7f, y - s * 0.7f, colour, s * 0.3f);
                break;
        }
    }

    /// <summary>The vessels, under the body each is at, the home body's first. A click turns the map to one; a second, soon after, flies it.</summary>
    private static void Rows(Paint p, CelestialSystem system, IGameViewport game, float x, float y, float width, float height, bool live)
    {
        if (listed.Count == 0)
        {
            Empty(p, x, y, width, height, counts.Sum() == 0 ? "Nothing is flying" : "Nothing of the kinds shown", counts.Sum() == 0 ? "Launch something, and it is tracked here." : "");
            return;
        }
        var tracks = listed.GroupBy(v => (object?)v.Parent).OrderBy(g => !ReferenceEquals(g.Key, system.HomeBody)).ToList();
        const float row = 60, head = 38;
        float content = tracks.Sum(g => head + g.Count() * (row + 4));
        // One picked on the map is brought into sight.
        if (chosen is { } wanted && !ReferenceEquals(shownChosen, wanted))
        {
            shownChosen = wanted;
            float top = 0;
            foreach (var group in tracks)
            {
                top += head;
                foreach (var v in group)
                {
                    if (ReferenceEquals(v, wanted) && (top < scroll || top + row > scroll + height)) scroll = MathF.Max(0, top - head);
                    top += row + 4;
                }
            }
        }
        Scroll(p, "tracks", ref scroll, x, y, width, height, content, live);
        double now = Universe.GetElapsedSeconds();
        float at = y - scroll;
        foreach (var group in tracks)
        {
            string body = (group.Key as Celestial)?.Id ?? "Nowhere";
            Write(p, x, at + 10, 15, Text, body, bold: true);
            Write(p, x + width - 12, at + 10, 14, Muted, $"{group.Count()}", 1);
            p.Line(x, at + head - 2, x + width - 12, at + head - 2, Edge, 1);
            at += head;
            foreach (var v in group)
            {
                if (at + row >= y && at <= y + height)
                {
                    bool mine = ReferenceEquals(v, chosen);
                    var (click, twice) = Row(p, "v" + v.Id, x, at, width - 12, row, mine, Sub, live);
                    if (twice && mine) { Fly(game, v); p.Unclip(); return; }
                    if (click)
                    {
                        shownChosen = v;
                        Pick(game, v);
                    }
                    Tile(p, null, x + 8, at + 10, 40, TrackingHue, mine);
                    Glyph(p, Of(v), x + 28, at + 30, 8, mine ? Text : TrackingHue);
                    Write(p, x + 62, at + 9, 16, Text, Fit(p, 16, v.Id, width - 12 - 62 - 110, true), bold: true);
                    Write(p, x + 62, at + 33, 13, Sub, Fit(p, 13, Doing(v), width - 12 - 62 - 12));
                    if (v.HasLaunched) Write(p, x + width - 12 - 12, at + 10, 13, Muted, VesselPanel.Clock(Math.Max(0, now - v.LaunchGameTime.Seconds())), 1);
                }
                at += row + 4;
            }
        }
        p.Unclip();
    }

    /// <summary>The vessel picked: where it is and how it is doing, then what can be done with it.</summary>
    private static void Detail(Paint p, CelestialSystem system, IGameViewport game, Vehicle v, float x, float y, float w, float h, bool live)
    {
        p.Line(x - Gap, y - 8, x + w + Gap, y - 8, Edge, 1);
        Write(p, x, y + 4, 20, Text, Fit(p, 20, v.Id, w, true), bold: true);
        Write(p, x, y + 32, 14, Sub, $"{KindNames[(int)Of(v)]}, {Doing(v).ToLowerInvariant()}{(v.Parent is Celestial c ? " at " + c.Id : "")}");
        bool down = v.Situation.HasAnyContact();
        var facts = new (string Label, string Value)[]
        {
            ("Altitude", Far(v.GetRadarAltitude())),
            ("Speed", down ? $"{v.GetSurfaceSpeed():F0} m/s" : $"{v.Orbit.StateVectors.VelocityCci.Length():F0} m/s"),
            ("Mass", $"{v.TotalMass / 1000.0:0.0#} t"),
            ("Crew", v.Crew.Length == 0 ? "No seats" : $"{Aboard(v)} of {v.Crew.Length}"),
            ("Signal", CampaignRuntime.State is not null && Relays.Status(v) is { Strength: > 0 } link ? $"{link.Strength:P0}{(link.ViaRelay ? " by relay" : "")}" : "None"),
            ("Orbit", down || v.Orbit.Eccentricity >= 1 ? "-" : $"{Far(v.Orbit.PeriapsisAltitude)} × {Far(v.Orbit.ApoapsisAltitude)}"),
        };
        // Two columns of figures, a word and its value a line, as an instrument's readouts.
        float colW = (w - Gap) / 2;
        for (int i = 0; i < facts.Length; i++)
        {
            float fx = x + i % 2 * (colW + Gap), fy = y + 66 + i / 2 * 28;
            Write(p, fx, fy, 14, Sub, facts[i].Label);
            Write(p, fx + colW, fy, 15, Text, Fit(p, 15, facts[i].Value, colW - 80), 1, true);
        }
        float ky = y + h - 46;
        if (Button(p, "fly", x, ky, w * 0.5f - 6, "Fly", Role.Main, live, Icon.Rocket, Good, height: 46)) { Fly(game, v); return; }
        bool recover = Recoverable(system, v);
        if (Button(p, "end", x + w * 0.5f + 6, ky, w * 0.5f - 6, recover ? "Recover" : "Terminate", recover ? Role.Plain : Role.Danger, live,
                recover ? Icon.Check : Icon.Delete, height: 46))
            ending = (v, recover);
    }

    /// <summary>Time warp, the signal's lines, the camera's way here and back.</summary>
    private static void Foot(Paint p, float x, float y, float w, bool live)
    {
        p.Line(x - Gap, y, x + w + Gap, y, Edge, 1);
        double speed = Universe.GetSimulationSpeed();
        int at = Math.Max(0, Array.FindLastIndex(WarpRates, rate => rate <= speed));
        Write(p, x, y + 14, 13, Sub, "Time warp", bold: true);
        Write(p, x + 80, y + 14, 13, TrackingHue, $"×{WarpRates[at]:0}", bold: true);
        float each = (w - 150 - 7 * 3) / WarpRates.Length;
        for (int i = 0; i < WarpRates.Length; i++)
        {
            float wx = x + 150 + i * (each + 3);
            if (p.Hit("warp" + i, wx, y + 10, each, 24) && live) Universe.SetSimulationSpeed(WarpRates[i], alert: false);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Time warp ×{WarpRates[i]:0}");
            p.Triangle(wx + 3, y + 14, wx + each - 3, y + 22, wx + 3, y + 30, i <= at ? TrackingHue : Paint.Fade(Muted, 0.6f));
        }
        float by = y + 46;
        if (Button(p, "morning", x, by, 170, "Warp to morning", Role.Plain, live, Icon.Clock, height: 36)) WarpToMorning();
        string[] views = ["Signal: off", "Signal: first hop", "Signal: way home", "Signal: its links", "Signal: all links"];
        if (Button(p, "links", x + 178, by, 170, views[(int)CampaignRuntime.LinkView], Role.Plain, live, height: 36))
            CampaignRuntime.LinkView = (LinkView)(((int)CampaignRuntime.LinkView + 1) % views.Length);
        string[] ways = ["Fly", "Jump", "Fade", "Cut"];
        if (Button(p, "travel", x + 356, by, w - 356, "Camera: " + ways[(int)CampaignRuntime.TrackingTransition], Role.Quiet, live, height: 36))
            CampaignRuntime.TrackingTransition = (Transit)(((int)CampaignRuntime.TrackingTransition + 1) % ways.Length);
    }

    private static int Aboard(Vehicle v)
    {
        int aboard = 0;
        foreach (var seat in v.Crew) if (seat.AssignedKittenHash != KeyHash.Zero) aboard++;
        return aboard;
    }

    /// <summary>What a vessel is doing, in a few words; the body it is at is the heading it is listed under.</summary>
    private static string Doing(Vehicle v)
    {
        if (v.Situation.HasAnyContact())
            return v.Situation switch { Situation.Sailing or Situation.Floating => "Afloat", Situation.Bottomed => "Sunk", Situation.Rolling => "Rolling", _ => "Landed" };
        Orbit orbit = v.Orbit;
        if (orbit.Eccentricity >= 1.0) return "Leaving";
        if (orbit.PeriapsisAltitude < 0.0) return "Falling back";
        return "In orbit";
    }
}
