namespace Campaign.Core.Physics;

/// <summary>A curve as KSP's files write them: a cubic Hermite spline through [x, y, tangent in, tangent out] keys, held flat outside them.</summary>
public static class Hermite
{
    /// <param name="keys">Sorted by x, at least one.</param>
    public static double Evaluate(IReadOnlyList<double[]> keys, double x)
    {
        if (keys.Count == 0) return 0;
        if (x <= keys[0][0]) return keys[0][1];
        if (x >= keys[^1][0]) return keys[^1][1];
        int low = 0, high = keys.Count - 1;
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            if (keys[middle][0] <= x) low = middle; else high = middle;
        }
        double[] a = keys[low], b = keys[high];
        double span = b[0] - a[0];
        if (span <= 0) return a[1];
        double t = (x - a[0]) / span, t2 = t * t, t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * a[1] + (t3 - 2 * t2 + t) * a[3] * span + (-2 * t3 + 3 * t2) * b[1] + (t3 - t2) * b[2] * span;
    }
}
