using Campaign.Ksa.UI;
using KSA;

namespace Campaign.Ksa.ActionGroups;

/// <summary>
/// The action groups for the editor mod's panel, which carries no reference to this mod: plain delegates left in the
/// application domain's data under "KsaActionGroups.*". Without this mod that panel stays off.
/// </summary>
internal static class Bridge
{
    internal static void Install()
    {
        var domain = AppDomain.CurrentDomain;
        // A part's actions: id, name, the groups it is in, the groups it starts in.
        domain.SetData("KsaActionGroups.Actions", (Func<Part, (string Id, string Name, int Groups, int Default)[]>)(part =>
            Array.ConvertAll(PartActions.Of(part), a => (a.Id, a.Name, Assignments.Of(part, a), a.Default))));
        // Puts one in these groups, on the part and its mirrors.
        domain.SetData("KsaActionGroups.Assign", (Action<Part, string, int>)((part, id, groups) =>
        {
            if (Array.Find(PartActions.Of(part), a => a.Id == id) is { } action) Assignments.Set(part, action, groups);
        }));
        domain.SetData("KsaActionGroups.Reset", (Action<Part>)Assignments.Reset);
        domain.SetData("KsaActionGroups.Changes", (Func<Part, bool>)Assignments.Changes);
        // A group's name and key, by its number (0 Stage ... 16 Custom10).
        domain.SetData("KsaActionGroups.Group", (Func<int, (string Name, string Key)>)(group => (Groups.Name(group), Groups.Key(group))));
        // KSP's own line by its dictionary id, else ours.
        domain.SetData("KsaActionGroups.Word", (Func<string, string, string>)((id, ours) => KspWords.Of(id, ours)));
    }
}
