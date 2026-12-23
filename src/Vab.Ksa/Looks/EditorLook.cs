using KSA;

namespace Vab.Ksa;

/// <summary>One look of the editor's part list. A look is added to <see cref="EditorLooks.Looks"/>; taking one out leaves the others.</summary>
internal interface IEditorLook : ILook
{
    /// <summary>Draws the part list and the editor's tools, in place of the game's part window.</summary>
    void Draw(VehicleEditor editor, IGameViewport viewport);
}

/// <summary>
/// The looks of the editor and the one in use, by the shared switch (<see cref="KspLooks{T}"/>): KSA_LOOK, else the
/// look turned to last; the player's turn is kept with the list's settings and is where the mod's other KSP screens
/// open too.
/// </summary>
internal static class EditorLooks
{
    internal static readonly IEditorLook[] Looks = [new OursLook(), new Vab.Ksa.Looks.KspEditor(KspTheme.Stock), new Vab.Ksa.Looks.KspEditor(KspTheme.ZTheme)];

    private static KspLooks<IEditorLook>? choice;

    private static KspLooks<IEditorLook> Choice
    {
        get
        {
            if (choice is not null) return choice;
            // The player's last turn wins over "auto".
            if (KspLooks.IsAuto(KspLooks.Chosen) && Palette.State.Look.Length > 0) KspLooks.Chosen = Palette.State.Look;
            return choice = new KspLooks<IEditorLook>(Looks);
        }
    }

    internal static IEditorLook Current => Choice.Current;

    /// <summary>The name of the look <see cref="Next"/> turns to.</summary>
    internal static string Following => Choice.Other ?? Current.Name;

    /// <summary>Turns to the next look that is ready, and remembers it.</summary>
    internal static void Next()
    {
        Choice.Turn();
        Palette.State.Look = Current.Name;
        Palette.Save();
    }

    private sealed class OursLook : IEditorLook
    {
        public string Name => "Ours";
        public bool Ready => true;
        public void Draw(VehicleEditor editor, IGameViewport viewport) => PartList.Draw(editor, viewport);
    }
}

/// <summary>
/// The tip over a part of the list. The campaign mod, where it is installed, draws it in the look asked for (its
/// part tips: it leaves a delegate in the application domain's data under "KsaPartTip.Show"); without it, this
/// mod's own card. No reference between the mods: either works without the other.
/// </summary>
internal static class Tip
{
    private static Action<string, string>? show;
    private static bool looked;

    internal static void Show(VehicleEditor editor, PartTemplate part, bool favourite, string look)
    {
        if (!looked)
        {
            looked = true;
            show = AppDomain.CurrentDomain.GetData("KsaPartTip.Show") as Action<string, string>;
        }
        if (show is null) PartCard.Draw(editor, part, favourite);
        else show(part.Id, look);
    }
}
