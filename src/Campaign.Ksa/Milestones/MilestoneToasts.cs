using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using Campaign.Core.Contracts;
using Campaign.Core.Milestones;
using Campaign.Core.Strategies;
using Campaign.Ksa.UI;
using KSA;

namespace Campaign.Ksa.Milestones;

/// <summary>One notification lane shared by the flight and space center looks.</summary>
internal static class MilestoneToasts
{
    private const float LifetimeSeconds = 5.8f, RiseSeconds = 0.24f, FadeSeconds = 0.32f;
    private const int PendingLimit = 3;
    private static readonly List<Toast> Pending = [];
    private static Toast? current;
    private static float elapsed;

    /// <summary>The currencies in the order every payout row shows them.</summary>
    internal static readonly Currency[] Currencies = [Currency.Funds, Currency.Science, Currency.Reputation];

    internal static double Amount(Payout pay, Currency currency) => currency switch
    {
        Currency.Funds => pay.Funds,
        Currency.Science => pay.Science,
        _ => pay.Reputation
    };

    /// <summary>One toast: a single award, or one flight's records (up to three tracks, each shown in turn at its best).</summary>
    private sealed class Toast(MilestoneEntry first)
    {
        private const int TrackLimit = 3;
        private readonly List<MilestoneEntry> records = new(TrackLimit);

        internal MilestoneEntry First { get; } = first;
        internal MilestoneEntry Latest { get; private set; } = first;
        internal int Count { get; private set; }
        internal Payout Paid { get; private set; } = Payout.None;
        internal bool FlightRecords { get; private set; } = first.Tier > 0;

        internal MilestoneEntry Display(float duration, out float seconds)
        {
            seconds = elapsed;
            if (!FlightRecords) return Latest;
            float interval = duration / records.Count;
            int index = Math.Min(records.Count - 1, (int)(elapsed / interval));
            seconds -= index * interval;
            return records[index];
        }

        internal bool CanGroup(MilestoneEntry entry) => FlightRecords && entry.Tier > 0 && entry.Vessel == First.Vessel
            && (records.Count < TrackLimit || Track(entry) >= 0);

        internal void Add(MilestoneEntry entry)
        {
            Count++;
            Paid += entry.Paid;
            Latest = entry;
            FlightRecords &= CanGroup(entry);
            if (!FlightRecords) { records.Clear(); return; }
            int track = Track(entry);
            if (track < 0) records.Add(entry);
            else if (records[track].Value <= entry.Value) records[track] = entry;
        }

        private int Track(MilestoneEntry entry) => records.FindIndex(r => r.Id == entry.Id && r.Body == entry.Body);
    }

    internal static (MilestoneEntry Shown, int Awards, Payout Paid)? DrawnLastFrame { get; private set; }

    internal static void Reset()
    {
        Pending.Clear();
        current = null;
        layout = null;
        elapsed = 0;
        DrawnLastFrame = null;
    }

    internal static void Publish(ReadOnlySpan<MilestoneEntry> entries)
    {
        foreach (var entry in entries)
        {
            var last = Pending.Count > 0 ? Pending[^1] : current;
            if (last is not null && last.CanGroup(entry) && (last != current || elapsed < 0.8f))
                last.Add(entry);
            else if (Pending.Count == PendingLimit)
                Pending[^1].Add(entry);
            else
            {
                var next = new Toast(entry);
                next.Add(entry);
                Pending.Add(next);
            }
        }
    }

    internal static void Draw(double dt)
    {
        DrawnLastFrame = null;
        if (!Program.IsLoaded || Debrief.Current is not null || Observation.Telescope.TelescopeView.Active) return;
        if (current is null && Pending.Count > 0)
        {
            current = Pending[0];
            Pending.RemoveAt(0);
            elapsed = 0;
        }
        if (current is not { } toast) return;

        float duration = Pending.Count == PendingLimit ? 3.8f : LifetimeSeconds;
        elapsed += (float)Math.Clamp(dt, 0, 0.2);
        if (elapsed >= duration) { current = null; return; }
        float alpha = Math.Clamp(Math.Min(elapsed / RiseSeconds, (duration - elapsed) / FadeSeconds), 0, 1);
        var view = ImGui.GetMainViewport();
        if (view.WorkSize.X < 240 || view.WorkSize.Y < 220) return;
        float unit = Math.Min(Math.Clamp(ImGuiHelper.InterfaceScale, 0.9f, 1.3f), (view.WorkSize.X - 36) / 260);
        float width = Math.Min(456, (view.WorkSize.X - 36) / unit);
        float y = Math.Min(Math.Max(view.WorkSize.Y * 0.235f, 100 * unit), Math.Max(6, view.WorkSize.Y - 220 * unit));
        float x = 22 * unit - (1 - alpha) * (1 - alpha) * 54 * unit;
        var priorFace = Paint.Face;
        Paint.Face = Faces.KspNoto ?? Faces.Ksp ?? ImGui.GetFont();
        float fontRatio = Sheet.FontRatio();
        try
        {
            var paint = new Paint(ImGui.GetForegroundDrawList(), view.WorkPos + new float2(x, y), unit, fontRatio);
            var entry = toast.Display(duration, out float seconds);
            Render(paint, width, fontRatio, toast, alpha, entry, seconds, CampaignRuntime.Content);
            if (alpha >= 0.9f) DrawnLastFrame = (entry, toast.Count, toast.Paid);
        }
        finally { Paint.Face = priorFace; }
    }

    private const float ScreenWidth = 355;

    private readonly record struct Reward(Currency Currency, string Text, float X, float Y);

    /// <summary>A toast's words and where they go: worked out once per award shown and size, not every frame.</summary>
    private sealed record Layout(MilestoneEntry Entry, int Count, float Width, float Scale, float Ratio, string? Source,
        string[] Lines, float Size, float Panel, float Height, string[] Digits, float Cell, string? Body, Reward[] Rewards);

    private static Layout? layout;

    private static void Render(Paint p, float width, float fontRatio, Toast toast, float alpha,
        MilestoneEntry entry, float seconds, CampaignContent content)
    {
        uint Ink(uint rgb, float opacity = 1) => Paint.Rgb(rgb, alpha * opacity);
        var regular = Paint.Face;
        Paint.Face = Faces.KspNotoBold ?? Faces.KspBold ?? regular;
        var l = Arrange(p, width, fontRatio, toast, entry, content);
        bool screen = width >= ScreenWidth, measured = l.Digits.Length > 0;
        float left = screen ? 144 : 14, room = width - left - 14, height = l.Height;
        Chassis(p, 1, 4, width, height, Ink(0x000000, 0.48f));
        Chassis(p, 0, 0, width, height, Ink(0x17171D));
        Chassis(p, 1, 1, width - 2, height - 4, Ink(0x64636C));
        Chassis(p, 3, 3, width - 6, height - 7, Ink(0x35343D));
        Chassis(p, left - 7, 6, room + 13, height - 12, Ink(0x24232B));
        if (screen)
        {
            Chassis(p, 6, height / 2 - 49, 108, 98, Ink(0x121217));
            var display = new Paint(p.List, p.Pixel(11, height / 2 - 44), p.Unit, fontRatio);
            ToastDisplay.Draw(display, entry.Kind, alpha, seconds);
            p.Dot(125, 19, 7, Ink(0x15141B));
            p.Dot(125, 19, 5, Ink(0x7DF739));
            p.Dot(124, 17, 1.6f, Ink(0xDEFFC7));
            for (int i = -1; i <= 1; i++)
            {
                float slot = i == 0 ? 32 : 22;
                p.Box(123 + i * 5, height / 2 - slot / 2, 3, slot, Ink(0x16151C), 1.5f);
            }
        }

        for (int i = 0; i < 3; i++)
        {
            float x = width - 58 + i * 14;
            p.List.AddQuadFilled(p.Pixel(x, 21), p.Pixel(x + 7, 11), p.Pixel(x + 16, 11), p.Pixel(x + 9, 21), Ink(0xEB8135));
        }
        if (l.Source is { } source) p.Text(left, 10, 16, Ink(0x91E561), source);
        float top = measured ? 9 : 33;
        for (int i = 0; i < l.Lines.Length; i++)
            p.Text(left, top + i * (l.Size + 3), l.Size, Ink(0xF9F9F8), l.Lines[i]);
        if (measured) Counter(p, l, Units(entry), left, l.Panel - 36, alpha);
        if (l.Rewards.Length > 0) p.Line(left - 4, l.Panel, width - 10, l.Panel, Ink(0x515059));
        foreach (var reward in l.Rewards)
        {
            uint ink = Ink(reward.Currency switch { Currency.Funds => 0x85E66Cu, Currency.Science => 0x65DAFFu, _ => 0xFFD16Au });
            RewardIcon(p, reward.Currency, ink, reward.X + 8, reward.Y + 11);
            p.Text(reward.X + 22, reward.Y, 18, ink, reward.Text);
        }
        Paint.Face = regular;
    }

    /// <summary>Measured in the toast's bold face, which the caller has set.</summary>
    private static Layout Arrange(Paint p, float width, float ratio, Toast toast, MilestoneEntry entry, CampaignContent content)
    {
        if (layout is { } last && ReferenceEquals(last.Entry, entry) && last.Count == toast.Count && last.Width == width
            && last.Scale == p.Unit && last.Ratio == ratio) return last;
        bool measured = entry.Tier > 0;
        string body = entry.ObservedBody ?? entry.Body;
        string headline = measured ? MilestoneText.TitleOf(entry, content) : MilestoneText.Headline(entry, content);
        if (content.Achievements.TryGet(entry.Id, out var definition) && definition.ToastTitle is { Length: > 0 } title)
            headline = title.Replace("{body}", body, StringComparison.Ordinal);
        float left = width >= ScreenWidth ? 144 : 14, room = width - left - 14;
        float size = measured ? 24 : 28;
        if (Measure(headline, size, p.Unit, ratio) > room) size -= 3;
        // A measured award keeps the first line clear of the corner stripes.
        string[] lines = Wrap(headline, measured ? room - 49 : room, size, p.Unit, ratio);
        float panel = Math.Max(77, lines.Length * (size + 3) + (measured ? 48 : 36));
        string? source = measured ? null
            : Fit(toast.Count > 1 ? $"{toast.Count} MILESTONES" : "MISSION CONTROL", room - 50, 16, p.Unit, ratio);

        string[] digits = [];
        float cell = 0;
        string? shownBody = null;
        if (measured)
        {
            string value = FormattableString.Invariant($"{entry.Value:000000.##}");
            if (value.Length > 9 || entry.Value < 0.01) value = FormattableString.Invariant($"{entry.Value:0.##E+0}");
            digits = [.. value.Select(c => c.ToString())];
            cell = Math.Min(19, (room - 51) / value.Length);
            float used = 2 + cell * value.Length + 8 + Measure(Units(entry), 20, p.Unit, ratio) + 10;
            if (room - used > 32) shownBody = Fit(body, room - used, 18, p.Unit, ratio);
        }

        // Payouts in rows that fit the panel, each row centred under it.
        Span<float> rowWidths = stackalloc float[3];
        var placed = new List<(Currency Currency, string Text, float X, float Y, int Row)>(3);
        int row = 0;
        float x = 0, y = panel + 5, rail = 0;
        foreach (var currency in Currencies)
        {
            double amount = Amount(toast.Paid, currency);
            if (amount <= 0) continue;
            string text = amount >= 1e9 || amount < 0.005 ? FormattableString.Invariant($"+{amount:0.##E+0}")
                : FormattableString.Invariant($"+{amount:#,##0.##}");
            float w = Measure(text, 18, p.Unit, ratio) + 22;
            if (x > 0 && x + w > room)
            {
                row++;
                x = 0;
                y += 24;
                rail += 24;
            }
            rowWidths[row] = x + w;
            placed.Add((currency, text, x, y, row));
            x += w + 20;
            rail = Math.Max(rail, 22);
        }
        var rewards = new Reward[placed.Count];
        for (int i = 0; i < rewards.Length; i++)
        {
            var at = placed[i];
            rewards[i] = new(at.Currency, at.Text, left + (room - rowWidths[at.Row]) / 2 + at.X, at.Y);
        }
        float height = Math.Max(width >= ScreenWidth ? 110 : 84, panel + rail + 11);
        return layout = new(entry, toast.Count, width, p.Unit, ratio, source, lines, size, panel, height, digits, cell, shownBody, rewards);
    }

    private static string Units(MilestoneEntry entry) => entry.Kind == MilestoneKind.SpeedRecord ? "m/s" : "m";

    private static void Chassis(Paint p, float x, float y, float w, float h, uint ink)
    {
        const float cut = 10;
        p.Box(x + cut, y, w - 2 * cut, h, ink);
        p.List.AddQuadFilled(p.Pixel(x, y + cut), p.Pixel(x + cut, y), p.Pixel(x + cut, y + h), p.Pixel(x, y + h - cut), ink);
        p.List.AddQuadFilled(p.Pixel(x + w - cut, y), p.Pixel(x + w, y + cut), p.Pixel(x + w, y + h - cut), p.Pixel(x + w - cut, y + h), ink);
    }

    private static void Counter(Paint p, Layout l, string units, float x, float y, float alpha)
    {
        float cell = l.Cell, size = Math.Min(25, cell * 1.65f);
        p.Box(x, y, cell * l.Digits.Length + 4, 31, Paint.Rgb(0x0F0F13, alpha), 3);
        x += 2;
        foreach (string digit in l.Digits)
        {
            p.Fade(x, y + 2, cell - 1, 27, Paint.Rgb(0x4C4B53, alpha), Paint.Rgb(0x28272E, alpha));
            p.Line(x, y + 15, x + cell - 1, y + 15, Paint.Rgb(0x15151A, alpha));
            p.Text(x + cell / 2, y + (31 - size) / 2, size, Paint.Rgb(0xFFFFFF, alpha), digit, align: 0.5f);
            x += cell;
        }
        x += 8;
        x += p.Text(x, y + 4, 20, Paint.Rgb(0xE2E2E7, alpha), units) + 10;
        if (l.Body is { } body) p.Text(x, y + 5, 18, Paint.Rgb(0xBCBBC5, alpha), body);
    }

    internal static void RewardIcon(Paint panel, Currency currency, uint ink, float x = 0, float y = 0)
    {
        var p = new Paint(panel.List, panel.Pixel(x, y), panel.Unit, 1);
        switch (currency)
        {
            case Currency.Funds:
                p.Frame(-9, -6, 18, 12, ink, 2, 2);
                p.Dot(0, 0, 3.5f, ink);
                p.Dot(-6, 0, 1, ink);
                p.Dot(6, 0, 1, ink);
                break;
            case Currency.Science:
                p.Line(-4, -8, 4, -8, ink, 2);
                for (int side = -1; side <= 1; side += 2)
                {
                    p.Line(side * 2, -8, side * 2, -2, ink, 2);
                    p.Line(side * 2, -2, side * 7, 6, ink, 2);
                }
                p.List.AddQuadFilled(p.Pixel(-4, 1), p.Pixel(4, 1), p.Pixel(8, 7), p.Pixel(-8, 7), ink);
                break;
            case Currency.Reputation:
                for (int i = 0; i < 5; i++)
                {
                    float angle = i * MathF.Tau / 5;
                    var tip = new float2(MathF.Sin(angle), -MathF.Cos(angle));
                    var side = new float2(-tip.Y, tip.X);
                    var center = p.Pixel(0, 0);
                    p.List.AddTriangleFilled(center + tip * (10 * p.Unit), center + side * (5 * p.Unit), center - side * (5 * p.Unit), ink);
                }
                break;
        }
    }

    private static string[] Wrap(string text, float room, float size, float unit, float fontRatio)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [""];
        string line = words[0];
        int first = 1;
        while (first < words.Length && Measure($"{line} {words[first]}", size, unit, fontRatio) <= room)
            line += $" {words[first++]}";
        line = Fit(line, room, size, unit, fontRatio);
        return first == words.Length ? [line] : [line, Fit(string.Join(' ', words[first..]), room, size, unit, fontRatio)];
    }

    private static string Fit(string text, float room, float size, float unit, float fontRatio)
    {
        if (Measure(text, size, unit, fontRatio) <= room) return text;
        int length = 0, upper = text.Length - 1;
        while (length < upper)
        {
            int middle = (length + upper + 1) / 2;
            if (Measure(text[..middle] + "…", size, unit, fontRatio) <= room) length = middle;
            else upper = middle - 1;
        }
        if (length > 0 && char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length].TrimEnd() + "…";
    }

    private static float Measure(string text, float size, float unit, float fontRatio)
    {
        ImGui.PushFont(Paint.Face ?? ImGui.GetFont(), size * unit / fontRatio);
        float width = ImGui.CalcTextSize(text).X / unit;
        ImGui.PopFont();
        return width;
    }
}
