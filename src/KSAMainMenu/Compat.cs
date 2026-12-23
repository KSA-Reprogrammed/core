// Fork (KSA Reprogrammed): what the game has renamed since the version upstream was written for (2026.10.25), kept in
// one place so the other files stay upstream's.
//
// 2026.11: the systems one can start in are SystemLibrary.PickerSystems() (SystemTemplate), no longer
// SelectSystem.Systems (SystemInfo).

global using SystemInfo = KSA.SystemTemplate;

using KSA;

namespace KSAMainMenu;

internal static class GameWorlds
{
    public static List<SystemTemplate> All => SystemLibrary.PickerSystems();
}
