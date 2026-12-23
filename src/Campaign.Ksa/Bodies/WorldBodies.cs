using Campaign.Core.Contracts;
using KSA;

namespace Campaign.Ksa;

internal static class WorldBodies
{
    private const double G = 6.6743e-11;
    private static CelestialSystem? cachedSystem;
    private static IReadOnlyList<WorldBody> cachedBodies = [];

    internal static IReadOnlyList<WorldBody> Snapshot(CelestialSystem? system)
    {
        if (system is null) return [];
        if (ReferenceEquals(cachedSystem, system)) return cachedBodies;

        var bodies = new List<WorldBody>();
        foreach (var body in system.All.OfType<Astronomical>())
        {
            if (body is not IParentBody parent || body is Vehicle) continue;
            var template = (body as Celestial)?.BodyTemplate;
            bool star = body.IsStar();
            bool hasOcean = template?.OceanReference is not null;
            bool hasSurface = !star && (body is not Celestial
                || template?.HeightReference is not null || template?.TerrainReference is not null || hasOcean);
            bodies.Add(new(body.Id, (body as Celestial)?.Parent?.Id, body.MeanRadius,
                Math.Max(0, parent.GetAtmosphereRadius() - body.MeanRadius), hasSurface,
                body is Celestial celestial ? celestial.SphereOfInfluence : double.PositiveInfinity, 0,
                G * (body switch { Celestial c => c.Mass, StellarBody s => s.Mass, _ => 0 }),
                Star: star, Minor: body is MinorBody, HasOcean: hasOcean));
        }
        cachedSystem = system;
        return cachedBodies = bodies.AsReadOnly();
    }

    internal static void Reset()
    {
        cachedSystem = null;
        cachedBodies = [];
    }
}
