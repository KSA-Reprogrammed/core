using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Campaign.Core;

namespace Campaign.Ksa.UI;

/// <summary>
/// KSP's own lines by dictionary id, where KSP itself writes them: read from the player's install
/// (tools/port_ksp_words.py, installed as ksp-words.json beside the mod), never shipped. Without that file, the mod's own
/// words given at each use. Each &lt;&lt;n&gt;&gt; takes the n-th value given, "\n" breaks the line, markup goes.
/// </summary>
internal static class KspWords
{
    private static Dictionary<string, string>? said;
    private static Dictionary<string, Dictionary<string, string[]>>? results;
    private static readonly Regex Blank = new(@"<<\d+>>"), Markup = new("<[^<>]+>");

    internal static string Of(string id, string ours, params object[] fill)
    {
        if (!(said ??= Load()).TryGetValue(id, out string? line)) return ours;
        for (int i = 0; i < fill.Length; i++) line = line.Replace($"<<{i + 1}>>", Convert.ToString(fill[i], CultureInfo.InvariantCulture));
        // As KSP's formatted text ends.
        return Markup.Replace(Blank.Replace(line, ""), "").Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\t", "\t");
    }

    /// <summary>A line KSP gives a speaker ("Name:", a break, what they say): who speaks, and what they say.</summary>
    internal static (string Who, string Says) Spoken(string id, string who, string says)
    {
        string[] line = Of(id, who + "\n" + says).Split('\n', 2);
        return (line[0], line.Length > 1 ? line[1].TrimStart('\n') : "");
    }

    /// <summary>A subject's name as KSP writes it: "&lt;experiment&gt; while flying over &lt;body&gt;'s &lt;biome&gt;".</summary>
    internal static string Subject(ExperimentDefinition experiment, SubjectId subject)
    {
        string body = subject.BodyId, biome = subject.Biome.Length > 0 ? Situations.BiomeTitle(subject.Biome) : "";
        string over = biome.Length > 0 ? $"{body}'s {biome}" : body;
        return experiment.Title + " " + subject.Situation switch
        {
            ScienceSituation.SrfLanded => biome.Length > 0 ? $"from {over}" : $"from {body}'s surface",
            ScienceSituation.SrfSplashed => biome.Length > 0 ? $"from {over}" : $"from {body}'s oceans",
            ScienceSituation.FlyingLow => biome.Length > 0 ? $"while flying over {over}" : $"while flying at {body}",
            ScienceSituation.FlyingHigh => biome.Length > 0 ? $"from the upper atmosphere over {over}" : $"from {body}'s upper atmosphere",
            ScienceSituation.InSpaceLow => biome.Length > 0 ? $"from space just above {over}" : $"while in space near {body}",
            ScienceSituation.InSpaceHigh => $"while in space high over {over}",
            _ => $"from somewhere around {over}"
        };
    }

    /// <summary>
    /// What KSP says was found, from the results read from the player's install: the text for exactly this body, situation and
    /// biome; else one of those whose place is part of it; else the experiment's default. Where KSP draws one of
    /// several at random, the same subject always gets the same one here.
    /// </summary>
    internal static string Found(SubjectId subject)
    {
        if (results is null)
        {
            try { results = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string[]>>>(File.ReadAllText(Path.Combine(ModFolders.Content, "science", "ui", "results.json"))); }
            catch (Exception e) { Log.Info($"science results not read: {e.Message}"); }
            results ??= [];
        }
        if (!results.TryGetValue(subject.ExperimentId, out var texts)) return "";
        string place = subject.BodyId + subject.Situation + Situations.BiomeTitle(subject.Biome).Replace(" ", "");
        string[]? found = texts.GetValueOrDefault(place);
        if (found is null)
        {
            var near = texts.Where(t => t.Key != "default" && place.Contains(t.Key.TrimEnd('*'), StringComparison.Ordinal)).SelectMany(t => t.Value).ToArray();
            found = near.Length > 0 ? near : texts.GetValueOrDefault("default");
        }
        if (found is null || found.Length == 0) return "";
        int pick = 0;
        foreach (char c in place) pick = (pick * 31 + c) & 0x7FFFFFFF;
        return found[pick % found.Length];
    }

    private static Dictionary<string, string> Load()
    {
        string file = Path.Combine(ModFolders.Content, "ksp-words.json");
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException) { Log.Error($"KSP words: {file}: {e.Message}"); return []; }
    }
}
