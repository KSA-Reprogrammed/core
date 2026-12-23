using Campaign.Core;
using Campaign.Core.Contracts;
using Campaign.Core.Milestones;
using Campaign.Ksa.UI;

namespace Campaign.Ksa.Milestones;

internal static class MilestoneText
{
    internal static string Title => KspWords.Of("#autoLOC_296780", "Kerbalkind Milestones");
    internal static string Format(MilestoneKind kind, double v) => kind == MilestoneKind.SpeedRecord
        ? FormattableString.Invariant($"{v:#,##0.#} m/s")
        : v >= 10000 ? FormattableString.Invariant($"{v / 1000:#,##0.#} km") : FormattableString.Invariant($"{v:#,##0.#} m");

    internal static string Paid(Payout p)
    {
        if (p.IsNone) return "";
        var amounts = new List<string>(3);
        if (p.Funds != 0) amounts.Add(FormattableString.Invariant($"{p.Funds:+#,##0.##;-#,##0.##} Funds"));
        if (p.Science != 0) amounts.Add(FormattableString.Invariant($"{p.Science:+0.##;-0.##} Sci"));
        if (p.Reputation != 0) amounts.Add(FormattableString.Invariant($"{p.Reputation:+0.##;-0.##} Rep"));
        return string.Join("  ", amounts);
    }

    internal static string TitleOf(MilestoneEntry entry, CampaignContent content) =>
        content.Achievements.TryGet(entry.Id, out var definition) ? definition.Title
        : entry.Title ?? (MilestoneCatalog.Default.TryGet(entry.Id, out var bundled) ? bundled.Title : entry.Id);

    internal static string Headline(MilestoneEntry entry, CampaignContent content)
    {
        string body = entry.ObservedBody ?? (entry.Body.Length > 0 ? entry.Body : content.HomeBody);
        string value = entry.Tier > 0 ? Format(entry.Kind, entry.Value) : "";
        if (content.Achievements.TryGet(entry.Id, out var definition)
            || entry.Headline is null && MilestoneCatalog.Default.TryGet(entry.Id, out definition))
        {
            bool home = body == content.HomeBody && definition.HomeHeadline is not null;
            string? key = home ? definition.HomeHeadlineKey : definition.HeadlineKey;
            string fallback = Fill((home ? definition.HomeHeadline : definition.Headline) ?? definition.Title, body, value);
            return key is null ? fallback : KspWords.Of(key, fallback, entry.Tier > 0 ? value : body);
        }
        return Fill(entry.Headline ?? TitleOf(entry, content), body, value);
    }

    private static string Fill(string template, string body, string value) =>
        template.Replace("{body}", body, StringComparison.Ordinal).Replace("{value}", value, StringComparison.Ordinal);
}
