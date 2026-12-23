using Brutal.ImGuiApi;
using Vab.Ksa.Looks;

namespace KsaShared;

/// <summary>The faces <see cref="KspLayout"/> and <see cref="KspPopup"/> set KSP's dialogs in: in this mod, the editor's.</summary>
internal static class Faces
{
    internal static ImFontPtr? KspNoto => Ksp.Regular;
    internal static ImFontPtr? KspNotoBold => Ksp.Bold;
}
