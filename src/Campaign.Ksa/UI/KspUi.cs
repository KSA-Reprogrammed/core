using KSA;

namespace KsaShared;

/// <summary>
/// What every screen drawn as KSP1's shares here: KSP's calendar. Text at KSP's sizes is its other half
/// (src/Shared/KspUiText.cs).
/// </summary>
internal static partial class KspUi
{
    /// <summary>A time as KSP's clock writes it, in Kerbin's calendar: days of six hours, years of 426.</summary>
    internal static string Date(double seconds)
    {
        long s = (long)Math.Max(0, seconds), day = s / 21600;
        return $"Year {day / 426 + 1}, Day {day % 426 + 1} - {s % 21600 / 3600}h, {s % 3600 / 60}m";
    }

    /// <summary>A length of time as KSP writes it compactly ("2y, 14d, 3h, 20m, 5s"), in the same calendar.</summary>
    internal static string Delta(double seconds)
    {
        long s = (long)Math.Abs(seconds);
        var parts = new (long Count, string Unit)[] { (s / 21600 / 426, "y"), (s / 21600 % 426, "d"), (s % 21600 / 3600, "h"), (s % 3600 / 60, "m"), (s % 60, "s") };
        return s == 0 ? "0s" : string.Join(", ", parts.Where(part => part.Count > 0).Select(part => part.Count + part.Unit));
    }
}

/// <summary>A look of a screen drawn by static code (R&amp;D, the debrief): a name for the shared switch and when it is installed.</summary>
internal sealed class NamedLook(string name, Func<bool> ready) : ILook
{
    public string Name => name;
    public bool Ready => ready();
}
