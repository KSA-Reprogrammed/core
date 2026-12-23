namespace Campaign.Core.Crew;

/// <summary>
/// The seeded numbers and the string hash a crew member is drawn with, so that a name makes here the one it makes
/// in KSP: same courage, stupidity and trait.
/// </summary>
public sealed class KspRandom
{
    private readonly int[] seeds = new int[56];
    private int a, b = 31;

    public KspRandom(int seed)
    {
        int last = 161803398 - (seed == int.MinValue ? int.MaxValue : Math.Abs(seed));
        seeds[55] = last;
        int next = 1;
        for (int i = 1; i < 55; i++)
        {
            int at = 21 * i % 55;
            seeds[at] = next;
            next = last - next;
            if (next < 0) next += int.MaxValue;
            last = seeds[at];
        }
        for (int round = 1; round < 5; round++)
            for (int k = 1; k < 56; k++)
            {
                seeds[k] = unchecked(seeds[k] - seeds[1 + (k + 30) % 55]);
                if (seeds[k] < 0) seeds[k] += int.MaxValue;
            }
    }

    public double NextDouble()
    {
        if (++a >= 56) a = 1;
        if (++b >= 56) b = 1;
        int value = seeds[a] - seeds[b];
        if (value < 0) value += int.MaxValue;
        seeds[a] = value;
        return value * (1.0 / int.MaxValue);
    }

    /// <summary>From 0 up to, not including, <paramref name="most"/>.</summary>
    public int Next(int most) => (int)(NextDouble() * most);

    /// <summary>From <paramref name="least"/> up to, not including, <paramref name="most"/>.</summary>
    public int Next(int least, int most) => most - least <= 1 ? least : (int)((uint)(NextDouble() * (uint)(most - least)) + least);

    public static int Hash(string text)
    {
        int hash = 0;
        foreach (char c in text) hash = unchecked(hash * 31 + c);
        return hash;
    }
}
