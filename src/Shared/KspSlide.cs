using Brutal.Numerics;

namespace KsaShared;

/// <summary>
/// A panel that comes out of its place while the pointer is on it, as KSP's do (the editor's ship description, flight's
/// abort group, its time quadrant). It turns only at rest and after a wait: none to come out, <paramref name="back"/>
/// seconds to go back, half a second when the pointer had already changed as it arrived. A wait runs to its end, and the
/// panel then stays if the pointer has changed again. It eases over: each frame, sharpness x seconds of the way left.
/// </summary>
internal sealed class KspSlide(float2 home, float2 shown, float sharpness, float back = 0.1f)
{
    // Its two ends, home then out: where it stands, and how long before it leaves.
    private readonly (float2 Place, float Wait)[] ends = [(home, 0), (shown, back)];
    private int end;
    private bool sliding;
    private float? wait;

    /// <summary>Where the panel is now.</summary>
    internal float2 At { get; private set; } = home;

    /// <summary>Whether what it holds shows: always but at rest at home.</summary>
    internal bool Open { get; private set; }

    /// <summary>One frame: whether the pointer is on the panel, the frame's seconds. Returns where it is.</summary>
    internal float2 Step(bool pointer, float dt)
    {
        int asked = pointer ? 1 : 0;
        if (!sliding)
        {
            if (asked != end) wait ??= ends[end].Wait;
            if (wait is null || (wait -= dt) > 0) return At;
            wait = null;
            if (asked == end) return At;
            (end, sliding, Open) = (asked, true, true);
        }
        float2 left = ends[end].Place - At;
        if (left.Length() > 0.01f) return At += left * MathF.Min(1, sharpness * dt);
        (sliding, Open, wait) = (false, end == 1, asked == end ? null : 0.5f);
        return At = ends[end].Place;
    }
}
