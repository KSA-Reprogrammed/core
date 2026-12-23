using System.Collections.Immutable;
using System.Reflection;
using Campaign.Core;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Shows only researched parts in the editor's part list. Locked and unmapped parts get the game's own "Hidden" editor
/// tag in campaign mode, which the editor honours, and lose it again when their node is researched or in sandbox;
/// parts the game itself hides stay hidden, and vessels that already use a part are unaffected. Main thread only.
/// </summary>
internal static class PartPalette
{
    private static readonly HashSet<PartTemplate> HiddenByCampaign = new(ReferenceEqualityComparer.Instance);
    private static readonly FieldInfo? AllPartsField = AccessTools.Field(typeof(ModLibrary), "AllParts");
    private static readonly MethodInfo? AllPartsGetList = AllPartsField is not null ? AccessTools.Method(AllPartsField.FieldType, "GetList") : null;
    private static ImmutableSortedSet<string>? syncedNodes;
    private static CampaignMode? syncedMode;
    private static CampaignContent? syncedContent;

    private static List<PartTemplate>? AllParts() =>
        AllPartsField is not null && AllPartsGetList is not null && AllPartsField.GetValue(null) is { } collection
            ? AllPartsGetList.Invoke(collection, null) as List<PartTemplate>
            : null;

    private static bool IsAvailable(CampaignState state, CampaignContent content, PartTemplate template)
    {
        if (CampaignRules.IsPartAvailable(state, content, template.Id)) return true;
        if (!template.HasVariants) return false;
        foreach (var variant in template.Variants)
            if (CampaignRules.IsPartAvailable(state, content, variant.Id)) return true;
        return false;
    }

    /// <summary>Brings the editor's part list in line with the campaign. Cheap when research has not changed.</summary>
    internal static void Sync(CampaignState? state)
    {
        var content = CampaignRuntime.Content;
        if (ReferenceEquals(syncedNodes, state?.UnlockedNodes) && syncedMode == state?.Mode && ReferenceEquals(syncedContent, content))
            return;
        (syncedNodes, syncedMode, syncedContent) = (state?.UnlockedNodes, state?.Mode, content);

        if (state is not { Mode: CampaignMode.Campaign })
        {
            foreach (var template in HiddenByCampaign) template.EditorTags.Remove(EditorTag.Hidden);
            HiddenByCampaign.Clear();
            return;
        }

        if (AllParts() is { } all)
        {
            foreach (var template in all)
            {
                if (template.IsSubPart || template.Test) continue;
                SetHidden(template, !IsAvailable(state, content, template));
            }
            return;
        }

        foreach (var node in content.TechNodes)
        {
            bool locked = !state.UnlockedNodes.Contains(node.Id);
            foreach (string id in node.Parts)
                if (CampaignRuntime.FindPart(id) is { } template) SetHidden(template, locked);
        }
    }

    private static void SetHidden(PartTemplate template, bool locked)
    {
        if (!locked)
        {
            if (HiddenByCampaign.Remove(template)) template.EditorTags.Remove(EditorTag.Hidden);
        }
        else if (!template.EditorTags.Contains(EditorTag.Hidden))
        {
            template.EditorTags.Add(EditorTag.Hidden);
            HiddenByCampaign.Add(template);
        }
    }
}
