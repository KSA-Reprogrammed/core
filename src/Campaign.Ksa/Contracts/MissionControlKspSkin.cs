using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using Campaign.Core.Contracts;
using Campaign.Ksa.UI;
using KSA;

using static KsaShared.KspUi;

namespace Campaign.Ksa.Contracts;

/// <summary>
/// Mission Control as KSP1's, from its own pictures and agency logos (tools/port_ksp_mc_ui.py, installed in the mod's
/// missioncontrol folder), laid out as KSP lays it out, in its pixels: a board 1024 wide in the middle of the screen,
/// the header with what Gene says and how many contracts run, the list on the left under its three tabs, the contract
/// picked on the right with its agency, its keys and its text as KSP writes it. The contracts, and what is picked, are
/// <see cref="MissionControl"/>'s.
/// </summary>
internal static class MissionControlKspSkin
{
    private sealed record Agent(string Title, string Logo, string Description);
    /// <summary>A stretch of text in one colour and weight, after a currency's mark where it names one.</summary>
    private readonly record struct Run(string Text, uint Colour, bool Bold = false, string Mark = "");

    private static readonly uint White = Paint.Rgb(0xFFFFFF), Orange = Paint.Rgb(0xDB8310), Title = Paint.Rgb(0xED8B0B), Param = Paint.Rgb(0xBEC2AE);
    private static readonly uint Advance = Paint.Rgb(0xEDED8B), Award = Paint.Rgb(0x8BED8B), Penalty = Paint.Rgb(0xED0B0B), Name = Paint.Rgb(0xFEFA87);
    private static readonly uint Funds = Paint.Rgb(0xB4D455), Science = Paint.Rgb(0x6DCFF6), Reputation = Paint.Rgb(0xE0D503);
    private static readonly string[] Needed =
    [
        "MCBackground", "MCBackground2", "MC_lev1", "missc_tablight_normal", "missc_sortbar_circle", "MCSortingBorder", "MCBackgroundPanel",
        "missc_listitem_false", "missc_listitem_true", "missc_difficon_easy", "missc_logo_bg", "missc_btn_acceptcontract_normal",
        "missc_btn_declinecontract_normal", "missc_btn_cancelcontract_normal", "missc_btn_agentback_normal", "mainBorder_top", "UiElements_13",
        "EditorButtons_exit_0", "scrollbarVbg", "scrollbarVknob", "tooltip_bg",
    ];
    private static readonly string[] Levels = ["MC_lev1", "MC_lev2", "missc_gene_backdrop"], Difficulty = ["easy", "normal", "hard"];
    private static readonly string[] Sorts = ["All", "Completed", "Failed", "Cancelled"];
    private static readonly float[] SortAt = [2, 78, 161, 240];

    private static readonly string Folder = Path.Combine(ModFolders.Content, "missioncontrol");
    private static Dictionary<string, Agent>? agents;

    private sealed class Look(KspTheme theme) : ILook
    {
        private bool? present;
        public string Name => theme.Name;
        public KspTheme Theme => theme;
        public bool Ready => present ??= File.Exists(Path.Combine(Folder, "agents.json")) && Needed.All(n => File.Exists(Path.Combine(theme.In(Folder), n + ".png")));
    }

    private static readonly KspLooks<Look> Looks = new(new Look(KspTheme.Stock), new Look(KspTheme.ZTheme));
    private static KspTheme Theme => Looks.Current.Theme;

    private static float width, height, listScroll, textScroll, textHeight;
    private static int sort;
    private static string shown = "", tip = "";
    private static double shownAt = -1;

    /// <summary>The agency of the contract picked is on the right, in place of the contract.</summary>
    internal static bool Agency;

    /// <summary>The name of the look drawn now.</summary>
    internal static string Shown => Looks.Current.Name;

    internal static void Draw(CampaignState state, CampaignContent content)
    {
        agents ??= Load();
        tip = "";
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale;
        // Under the game's own menu bar, which stays in front of everything.
        (width, height) = (view.WorkSize.X / unit, view.WorkSize.Y / unit);
        Sheet.ToFront(ref shownAt);
        using var sheet = new Sheet("##MissionControlKsp", view.WorkPos, view.WorkSize, unit);
        if (!sheet.Open) return;
        var p = sheet.Paint;
        try
        {
            // The whole screen is the room's: nothing behind is clicked or dragged.
            ImGui.SetNextItemAllowOverlap();
            p.Hit("room", 0, 0, width, height);
            Image(p, "MCBackground", 0, 0, width, height);
            float left = MathF.Round(width / 2) - 512;
            Nine(p, "MCBackground2", left, 191, 1024, height - 191, 7, 40, 146, 0);
            Header(p, state, content, left);
            var slips = MissionControl.Slips(state, content);
            if (MissionControl.Out == MissionControl.Tray.Record && sort >= 2) slips = [];
            if (slips.All(s => s.Contract.Id != MissionControl.Picked)) MissionControl.Picked = slips.FirstOrDefault()?.Contract.Id ?? "";
            if (shown != MissionControl.Picked) (shown, Agency, textScroll) = (MissionControl.Picked, false, 0);
            Rows(p, slips, left + 16, 200, 332, height - 216);
            Dossier(p, state, content, slips.FirstOrDefault(s => s.Contract.Id == MissionControl.Picked), left + 361, 200, 647, height - 216);
            TopBar(p);
            DrawTip(p);
        }
        finally { Paint.Face = null; }
    }

    private static Dictionary<string, Agent> Load()
    {
        try
        {
            return new(JsonSerializer.Deserialize<Dictionary<string, Agent>>(File.ReadAllText(Path.Combine(Folder, "agents.json"))) ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e)
        {
            Log.Error($"KSP's agencies not read: {e.Message}");
            return [];
        }
    }

    // ---- The top bar and the header ----

    private static void TopBar(Paint p)
    {
        Nine(p, "mainBorder_top", 0, 0, width, 37.3f, 1, 0, 1, 0);
        // The clock, its plate reaching 9.1 above the screen.
        Nine(p, "UiElements_13", 3.6f, -9.1f, 164, 44, 7, 21, 9, 16);
        Face(false);
        // KSP's clock: ZTheme's HUDReplacer paints its text METDisplayColorGreen.
        uint clock = KspTheme.Colour(Theme.In(Folder), "METDisplayColorGreen", Paint.Rgb(0x00FF00));
        Mid(p, 3.6f + 82 - 0.8f, -9.1f + 22 + 0.1f, 12.9f, clock, Date(Universe.GetElapsedSeconds()), 0.5f);
        // Ours: the way to the other look, as one of the screen's own tabs.
        if (Looks.Other is { } other && Tab(p, "look", $"{other} look", width - 56 - 105, 6, false)) Looks.Turn();

        // The exit: 48 by 48, its middle 22 in from the right and 17 down.
        bool clicked = p.Hit("exit", width - 46, -7, 48, 48);
        if (ImGui.IsItemHovered()) tip = "Leave Facility";
        if (Get(ImGui.IsItemActive() ? "EditorButtons_exit_2" : ImGui.IsItemHovered() ? "EditorButtons_exit_1" : "EditorButtons_exit_0") is { } face)
        {
            float h = 48 * face.Height / face.Width;
            p.Image(face.Handle, width - 46, -7 + 48 - h, 48, h, White);
        }
        if (clicked) MissionControl.Visible = false;
    }

    /// <summary>The room at the building's level, what Gene says (he is not there: KSP films him live), and how many contracts run.</summary>
    private static void Header(Paint p, CampaignState state, CampaignContent content, float left)
    {
        int level = content.Economy.Facilities.FirstOrDefault(f => f.Limit == FacilityLimit.ActiveContracts) is { } facility ? state.FacilityLevel(facility.Id) : 3;
        Image(p, Levels[Math.Clamp(level, 1, 3) - 1], left, 0, 1024, 190);
        double limit = ContractRules.ActiveLimit(state, content);
        int running = ContractRules.ActiveCount(state, content);
        var (who, hello) = KspWords.Spoken("#autoLOC_7001013", "Mission Control:", "Welcome. Pick a contract to look at.");
        string says = running >= limit ? "We cannot take on more contracts until this facility is upgraded." : hello;
        Flow(p, [new(who + "\n", Orange, true), new(says, White)], left + 257, 35, 545, 14, 0, height);
        Flow(p, [new("Active Contracts: ", Orange, true), new(double.IsInfinity(limit) ? $" {running}" : $" {running}\t[Max: {limit:0}]", White)], left + 257, 159, 545, 14, 0, height);
    }

    // ---- The list ----

    private static void Rows(Paint p, List<MissionControl.Slip> slips, float x, float y, float w, float h)
    {
        foreach (var each in Enum.GetValues<MissionControl.Tray>())
        {
            string label = each switch { MissionControl.Tray.Offered => "Available", MissionControl.Tray.Active => "Active", _ => "Archives" };
            if (Tab(p, label, label, x + (int)each * 105, y, each == MissionControl.Out)) (MissionControl.Out, listScroll, MissionControl.Picked) = (each, 0, "");
        }
        float top = y + 24, room = w - 16, bottom = y + h;
        Face(false);
        if (MissionControl.Out == MissionControl.Tray.Record)
        {
            // The archive's sorting: the mark beside the one chosen.
            Nine(p, "MCSortingBorder", x, top, room, 20, 2, 1, 1, 1);
            for (int i = 0; i < Sorts.Length; i++)
            {
                if (p.Hit(Sorts[i], x + SortAt[i], top, 76, 20)) (sort, listScroll) = (i, 0);
                if (i == sort) Image(p, "missc_sortbar_circle", x + SortAt[i], top + 1.5f, 13, 17);
                Mid(p, x + SortAt[i] + 13, top + 3 + 8.5f, 14, White, Sorts[i]);
            }
            top += 20;
        }
        Nine(p, "MCBackgroundPanel", x, top, room, bottom - top, 5, 6, 3, 4);
        const float row = 55;
        float most = MathF.Max(0, slips.Count * row - (bottom - top));
        bool over = Over(p, x, top, w, bottom - top);
        if (over) listScroll -= ImGui.GetIO().MouseWheel * row;
        Bar(p, "list bar", x + room, y + 24, 16, h - 24, (bottom - top) / MathF.Max(1, slips.Count * row), most, ref listScroll);
        p.Clip(x, top, room, bottom - top);
        for (int i = 0; i < slips.Count; i++)
        {
            var slip = slips[i];
            float at = top + i * row - listScroll;
            if (at + row < top || at > bottom) continue;
            ImGui.PushID(i);
            if (over && p.Hit("row", x, at, room, row)) MissionControl.Picked = slip.Contract.Id;
            ImGui.PopID();
            Nine(p, slip.Contract.Id == MissionControl.Picked ? "missc_listitem_true" : "missc_listitem_false", x, at, room, row, 81, 6, 6, 6);
            if (AgentOf(slip.Contract) is { Logo.Length: > 0 } agent && Logo(agent) is { } logo) p.Image(logo.Handle, x + 10, at + 8, 64, 40, White);
            Image(p, "missc_difficon_" + Difficulty[(int)slip.Contract.Prestige], x + room - 15.5f, at, 13, 50);
            // The title: 13.3, two lines at most, about the middle of the row.
            var runs = new List<Run>();
            if (slip.Times > 0) runs.Add(new("[Completed] ", Paint.Rgb(0x00FF00)));
            runs.Add(new(slip.Contract.Title, Name));
            float line = 13.3f * LineEm, tall = Flow(p, runs, x + 84, 0, room - 104, 13.3f, 0, -1);
            float shows = MathF.Min(tall, 2 * line), textY = at + row / 2 - shows / 2;
            p.Clip(x + 84, textY, room - 104, shows);
            Flow(p, runs, x + 84, textY, room - 104, 13.3f, top, bottom);
            p.Unclip();
        }
        p.Unclip();
    }

    // ---- The contract picked ----

    private static void Dossier(Paint p, CampaignState state, CampaignContent content, MissionControl.Slip? slip, float x, float y, float w, float h)
    {
        float top = y + 114.6f, room = w - 16, tall = h - 115;
        Nine(p, "MCBackgroundPanel", x, top, room, tall, 5, 6, 3, 4);
        Image(p, "missc_logo_bg", x, y, 175, 116);
        var runs = new List<Run>();
        if (slip is null) runs.Add(new("Select a contract", White));
        else
        {
            var contract = slip.Contract;
            var agent = AgentOf(contract);
            string agentName = agent?.Title ?? (contract.Agent.Length > 0 ? contract.Agent : contract.Pack);
            if (agent is { Logo.Length: > 0 } && Logo(agent) is { } logo) p.Image(logo.Handle, x, y, 170, 110, White);
            if (p.Hit("agent", x, y, 175, 116) && agent is not null) (Agency, textScroll) = (!Agency, 0);
            if (ImGui.IsItemHovered()) tip = "Agent Info";
            bool about = Agency && agent is not null;
            Flow(p, about ? [new("Contract:\n", Orange, true), new(agentName, White)]
                : [new("Contract:\n", Orange, true), new(contract.Title + "\n\n", White), new("Agent:\n", Orange, true), new(agentName, White)], x + 181, y + 1, w - 307, 14, y, y + 107);
            if (about)
            {
                if (Key(p, "agentback", "Back", x + w - 74, y + 7)) (Agency, textScroll) = (false, 0);
                runs.Add(new(agent!.Description, White));
            }
            else
            {
                Keys(p, state, content, slip, x, y, w);
                Written(runs, state, content, slip);
            }
        }
        float most = MathF.Max(0, textHeight + 20 - tall);
        if (Over(p, x, top, w, tall)) textScroll -= ImGui.GetIO().MouseWheel * 3 * 14 * LineEm;
        Bar(p, "text bar", x + room, top, 16, tall, tall / MathF.Max(1, textHeight + 20), most, ref textScroll);
        p.Clip(x + 4, top + 4, room - 8, tall - 8);
        textHeight = Flow(p, runs, x + 10, top + 10 - textScroll, room - 20, 14, top, top + tall);
        p.Unclip();
    }

    /// <summary>What can be done with it: taken or turned down while on offer, given up once taken; and when the offer or the time runs out.</summary>
    private static void Keys(Paint p, CampaignState state, CampaignContent content, MissionControl.Slip slip, float x, float y, float w)
    {
        var contract = slip.Contract;
        (string Label, double Left)? date = null;
        if (slip.Times > 0) { }
        else if (slip.Active is { } active)
        {
            if (contract.Cancellable && Key(p, "cancelcontract", "Cancel Contract", x + w - 74, y + 7)) ContractRuntime.Cancel(contract.Id);
            if (contract.DeadlineSeconds > 0) date = ("Expires:", active.AcceptedAt + contract.DeadlineSeconds - state.UniverseSeconds);
        }
        else
        {
            bool roomFor = contract.AutoAccept || ContractRules.ActiveCount(state, content) < ContractRules.ActiveLimit(state, content);
            if (Key(p, "acceptcontract", "Accept Contract", x + w - 104, y + 7) && roomFor)
            {
                ContractRuntime.Accept(contract.Id);
                (MissionControl.Out, listScroll) = (MissionControl.Tray.Active, 0);
            }
            if (state.Contracts.Offers.FirstOrDefault(o => o.Definition.Id == contract.Id) is { } offer)
            {
                if (contract.Declinable && Key(p, "declinecontract", "Decline Contract", x + w - 48, y + 7)) ContractRuntime.Decline(contract.Id);
                date = ("Offer Expires:", offer.ExpiresAt - state.UniverseSeconds);
            }
        }
        if (date is not { } d) return;
        Face(true);
        Mid(p, x + w - 52, y + 79 - 7 * LineEm, 14, Orange, d.Label, 0.5f);
        Face(false);
        Mid(p, x + w - 52, y + 79 + 7 * LineEm, 14, White, Delta(d.Left), 0.5f);
    }

    /// <summary>The contract's text as KSP writes it: the briefing, its prestige and times, what it asks, what it pays.</summary>
    private static void Written(List<Run> runs, CampaignState state, CampaignContent content, MissionControl.Slip slip)
    {
        var contract = slip.Contract;
        runs.Add(new("Briefing:\n\n", Title, true));
        if (contract.Synopsis.Length > 0) runs.Add(new(contract.Synopsis + "\n\n", White, true));
        void Fact(string name, string value, uint colour, List<Run>? pay = null)
        {
            runs.Add(new(name + ":", colour, true));
            runs.Add(new(" " + value, White));
            if (pay is not null) runs.AddRange(pay);
            runs.Add(new("\n\n", White));
        }
        Fact("Prestige", contract.Prestige.ToString(), Param);
        if (slip.Active is { } taken)
        {
            Fact("Accepted", Date(taken.AcceptedAt), Param);
            if (contract.DeadlineSeconds > 0) Fact("Deadline", Delta(taken.AcceptedAt + contract.DeadlineSeconds - state.UniverseSeconds), Param);
        }
        else if (slip.Times == 0)
        {
            if (state.Contracts.Offers.FirstOrDefault(o => o.Definition.Id == contract.Id) is { } offer) Fact("Expires", Delta(offer.ExpiresAt - state.UniverseSeconds), Param);
            if (contract.DeadlineSeconds > 0) Fact("Duration", Delta(contract.DeadlineSeconds), Param);
        }

        // What it asks, as it stands: against the vessel being flown when it is taken, as written otherwise.
        var vessel = slip.Active is not null && Program.ControlledVehicle is { IsDisposed: false } flown and not KittenEva ? ContractRuntime.Sight(flown, state) : null;
        var rows = slip.Active is { } active
            ? ContractRules.Status(state, content, active, vessel)
            : Objectives.Judge(contract.Goal, new Scene(content.HomeBody, state.UniverseSeconds, state.UniverseSeconds), ContractProgress.None).Status;
        runs.Add(new("Objectives:\n\n", Title, true));
        foreach (var row in rows)
        {
            if (row is { Depth: 0, Objective: Campaign.Core.Contracts.Group } || row.Objective.Hidden) continue;
            string indent = new('\t', Math.Max(0, row.Depth - 1));
            runs.Add(new(indent + row.Objective.TextFor(content) + ":", Param, true));
            runs.Add(new(row.Met || slip.Times > 0 ? " Complete\n" : row.Note.Length > 0 ? $" Incomplete ({row.Note})\n" : " Incomplete\n", White));
            if (row.Objective.Reward is { IsNone: false } reward)
            {
                runs.Add(new(indent + "\tCompletion:", Award, true));
                runs.AddRange(Pay(reward, ""));
                runs.Add(new("\n", White));
            }
            runs.Add(new("\n", White));
        }

        runs.Add(new("Rewards:\n\n", Title, true));
        if (contract.Advance is { IsNone: false } advance) Fact("Advance", "", Advance, Pay(advance, ""));
        if (contract.Reward is { IsNone: false } completion) Fact("Completion", "", Award, Pay(completion, ""));
        if (contract.Failure is { IsNone: false } failure) Fact("Failure", "", Penalty, Pay(failure, "-"));
    }

    /// <summary>An amount as KSP sets it: each currency's mark and figure in its colour.</summary>
    private static List<Run> Pay(Payout pay, string sign)
    {
        var runs = new List<Run>();
        if (pay.Funds != 0) runs.Add(new("  " + sign + pay.Funds.ToString("N0", CultureInfo.InvariantCulture) + "   ", Funds, Mark: "Funds"));
        if (pay.Science != 0) runs.Add(new(" " + sign + pay.Science.ToString("0.#", CultureInfo.InvariantCulture) + "   ", Science, Mark: "Science"));
        if (pay.Reputation != 0) runs.Add(new(" " + sign + pay.Reputation.ToString("0.#", CultureInfo.InvariantCulture) + "   ", Reputation, Mark: "Reputation"));
        return runs;
    }

    private static Agent? AgentOf(ContractDefinition contract) => agents!.GetValueOrDefault(contract.Agent);

    private static ImageTexture? Logo(Agent agent) => ImageTexture.Of(Path.Combine(Folder, "agents", agent.Logo));

    // ---- Helpers ----

    /// <summary>
    /// Runs set one after another in a room, broken between words, a new line at each "\n", a tab every 28: KSP's rich
    /// text as far as this screen uses it. Only what stands between <paramref name="from"/> and <paramref name="to"/>
    /// is drawn (nothing when to is under from: a measure). The height it takes.
    /// </summary>
    private static float Flow(Paint p, List<Run> runs, float x, float y, float room, float size, float from, float to)
    {
        float line = size * LineEm, cx = 0, cy = y;
        foreach (var run in runs)
        {
            Face(run.Bold);
            if (run.Mark.Length > 0 && Get(run.Mark) is { } mark)
            {
                float w = size * mark.Width / mark.Height;
                if (cy + line > from && cy < to) p.Image(mark.Handle, x + cx, cy + (line - size) / 2, w, size, run.Colour);
                cx += w;
            }
            string[] parts = run.Text.Split('\n');
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) (cx, cy) = (0, cy + line);
                foreach (Match piece in Pieces.Matches(parts[i]))
                {
                    if (piece.Value == "\t")
                    {
                        cx = (MathF.Floor(cx / 28) + 1) * 28;
                        continue;
                    }
                    if (cx > 0 && cx + Measure(size, piece.Value.TrimEnd()) > room) (cx, cy) = (0, cy + line);
                    if (cy + line > from && cy < to) p.Text(x + cx, cy, line, run.Colour, piece.Value);
                    cx += Measure(size, piece.Value);
                }
            }
        }
        return cy + line - y;
    }

    private static readonly Regex Pieces = new(@"\t|[^ \t]+ *| +", RegexOptions.Compiled);

    private static void Face(bool bold) => Paint.Face = (bold ? Faces.KspNotoBold : null) ?? Faces.KspNoto ?? Faces.Ksp;

    /// <summary>One of the list's tabs: KSP's lit plate, the green mark when it is the one out. True when clicked.</summary>
    private static bool Tab(Paint p, string id, string label, float x, float y, bool on)
    {
        bool clicked = p.Hit(id, x, y, 105, 24);
        Nine(p, ImGui.IsItemHovered() ? "missc_tablight_over" : "missc_tablight_normal", x, y, 105, 24, 18, 0, 25, 0);
        if (on && Get("missc_sortbar_circle") is { } mark) p.Image(mark.Handle, x + 2.6f, y + 7, 13, 17, Paint.Rgb(0x00FF2C));
        Face(false);
        Mid(p, x + 18, y + 5 + 9, 14, White, label);
        return clicked;
    }

    /// <summary>One of the contract's keys, 48 across, lit under the pointer, with its tip. True when clicked.</summary>
    private static bool Key(Paint p, string name, string says, float x, float y)
    {
        bool clicked = p.Hit(name, x, y, 48, 48);
        if (ImGui.IsItemHovered()) tip = says;
        Image(p, $"missc_btn_{name}_{(ImGui.IsItemHovered() ? "over" : "normal")}", x, y, 48, 48);
        return clicked;
    }

    private static void Bar(Paint p, string id, float x, float y, float w, float h, float share, float most, ref float scroll) =>
        KspWidgets.Scrollbar(p, Sprite, id, false, x, y, w, h, share, most, ref scroll);

    private static void DrawTip(Paint p)
    {
        Face(true);
        KspWidgets.Tip(p, Sprite, tip, width);
    }

    private static (ImTextureRef Handle, float Width, float Height)? Sprite(string name) => Get(name) is { } picture ? (picture.Handle, picture.Width, picture.Height) : null;

    private static bool Over(Paint p, float x, float y, float w, float h) => p.MouseX >= x && p.MouseX < x + w && p.MouseY >= y && p.MouseY < y + h;

    private static void Image(Paint p, string name, float x, float y, float w, float h)
    {
        if (Get(name) is { } picture) p.Image(picture.Handle, x, y, w, h, White);
    }

    private static void Nine(Paint p, string name, float x, float y, float w, float h, float left, float top, float right, float bottom)
    {
        if (Get(name) is { } picture) p.Nine(picture.Handle, x, y, w, h, picture.Width, picture.Height, left, top, right, bottom, White);
    }

    private static ImageTexture? Get(string name) => ImageTexture.Of(Path.Combine(Theme.In(Folder), name + ".png"));
}
