using Brutal.Numerics;
using Campaign.Core;
using Campaign.Core.Colonies;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Colonies;

/// <summary>
/// The buildings of a colony that stand on the ground. A kind that names a model stands where it was put once it
/// is finished. A launch site (<see cref="BuildingType.LaunchSite"/>) stands as a landmark of its body, the way
/// the game's own launch pads are: the game then draws it, gives it its collision, and offers it where it offers
/// launch sites. Any other is handed to the game to draw each frame (<see cref="SiteStatics"/>): seen, but
/// nothing collides with it. A kind that asks for it gets level ground when it is ordered (<see cref="Area"/>,
/// applied by <see cref="Terraform"/>). Nothing of this is saved by the game: it is made again from the
/// campaign's colonies whenever they change. A model that is not installed: the building is on the board only.
/// </summary>
internal static class ColonySite
{
    private static readonly List<(CelestialTemplate Body, LandmarkReference Mark)> Standing = [];
    private static readonly List<SiteStatics.Piece> Drawn = [];
    private static ColonyBook? seen;
    private static object? system;
    private static double next = double.PositiveInfinity;

    /// <summary>The landmarks standing now, by key.</summary>
    internal static IEnumerable<string> Keys => Standing.Select(s => s.Mark.Key);
    /// <summary>The models handed to the game to draw, by static object id.</summary>
    internal static IEnumerable<string> Models => Drawn.Select(p => p.Id);

    /// <summary>Whether any kind of building takes ground: only then is the terrain touched at all.</summary>
    internal static bool Wanted(ColonySettings settings) => settings.Buildings.Any(b => b.Level);

    /// <summary>The direction, from its body's centre and in its turning frame, of a point east and north of a colony's core.</summary>
    internal static double3 Direction(Celestial body, Colony colony, double east, double north)
    {
        double lat = colony.Latitude * Math.PI / 180, lon = colony.Longitude * Math.PI / 180;
        var core = new double3(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat));
        var toEast = double3.Cross(double3.UnitZ, core).Normalized();
        return (core * body.MeanRadius + toEast * east + double3.Cross(core, toEast) * north).Normalized();
    }

    /// <summary>The ground to level for a building of this kind put there, at the height the ground has at its middle.</summary>
    internal static GradedArea? Area(Colony colony, BuildingType type, double east, double north)
    {
        if (!type.Level || !(type.Footprint > 0) || Universe.CurrentSystem?.Get(colony.Body) is not Celestial { HasTerrainHeightmap: true } body) return null;
        var dir = Direction(body, colony, east, north);
        return new GradedArea(colony.Body, Math.Asin(dir.Z) * 180 / Math.PI, Math.Atan2(dir.Y, dir.X) * 180 / Math.PI, 90,
            body.GetTerrainHeightFromDirCcf(dir, true), type.Footprint, type.Footprint, type.Footprint * 0.6);
    }

    /// <summary>Main thread, after the commands of a step are applied: the landmarks kept to the colonies.</summary>
    internal static void Follow(CampaignState? state)
    {
        var colonies = state?.Colonies;
        double now = state?.UniverseSeconds ?? 0;
        if (ReferenceEquals(colonies, seen) && ReferenceEquals(Universe.CurrentSystem, system) && now < next) return;
        (seen, system, next) = (colonies, Universe.CurrentSystem, double.PositiveInfinity);

        var wanted = new List<(CelestialTemplate Body, string Key, double3 Dir, string Model)>();
        var pieces = new List<SiteStatics.Piece>();
        if (colonies is not null && Universe.CurrentSystem is { } current && CampaignRuntime.Content.Colonies is { Enabled: true } settings)
            foreach (var colony in colonies.Colonies)
            {
                if (current.Get(colony.Body) is not Celestial { BodyTemplate: { } template } body) continue;
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var building in colony.Buildings)
                {
                    if (settings.Kind(building) is not { Model.Length: > 0 } type) continue;
                    int number = counts[type.Id] = counts.GetValueOrDefault(type.Id) + 1;
                    if (building.Ready > now) next = Math.Min(next, building.Ready);
                    else if (type.LaunchSite)
                        wanted.Add((template, $"{colony.Name} {type.Name}" + (number > 1 ? " " + number : ""), Direction(body, colony, building.East, building.North), type.Model));
                    else if (StaticObject.Find(type.Model) is { } model)
                    {
                        // On the ground as it is there now, levelled or not, its second axis to the east.
                        var dir = Direction(body, colony, building.East, building.North);
                        pieces.Add(new(body, type.Model, dir * (body.MeanRadius + body.GetTerrainHeightFromDirCcf(dir, true) + model.GroundOffset), dir,
                            double3.Cross(double3.UnitZ, dir).Normalized()));
                    }
                }
            }

        foreach (var piece in Drawn) SiteStatics.Pieces.Remove(piece);
        Drawn.Clear();
        Drawn.AddRange(pieces);
        SiteStatics.Pieces.AddRange(pieces);

        for (int i = Standing.Count - 1; i >= 0; i--)
        {
            var (template, mark) = Standing[i];
            if (wanted.Exists(w => ReferenceEquals(w.Body, template) && w.Key == mark.Key && (w.Dir - mark.ForwardCcf).Length() < 1e-9)) continue;
            // Readers on other threads walk the list they took: it is replaced, never changed.
            template.Locations = [.. template.Locations.Where(l => !ReferenceEquals(l, mark))];
            Lookup(template)?.Remove(KeyHash.Make(mark.Key));
            Standing.RemoveAt(i);
        }
        foreach (var (template, key, dir, model) in wanted)
        {
            if (Standing.Exists(s => ReferenceEquals(s.Body, template) && s.Mark.Key == key)) continue;
            if (StaticObject.Find(model) is not { } stands || template.Locations.Exists(l => l.Key == key)) continue;
            var mark = new LandmarkReference
            {
                Key = key, IsLaunchPad = true,
                Latitude = RadianReference.FromRadians(Math.Asin(dir.Z)), Longitude = RadianReference.FromRadians(Math.Atan2(dir.Y, dir.X))
            };
            // What the game works out when it loads a landmark from its files.
            AccessTools.PropertySetter(typeof(LocationReference), nameof(LocationReference.ForwardCcf)).Invoke(mark, [dir]);
            AccessTools.Field(typeof(LocationReference), "_staticObject").SetValue(mark, stands);
            AccessTools.Field(typeof(LocationReference), "_staticObjectResolved").SetValue(mark, true);
            template.Locations = [.. template.Locations, mark];
            Lookup(template)?.TryAdd(KeyHash.Make(key), mark);
            Standing.Add((template, mark));
            Log.Info($"[Colonies] {key} stands on {template.Id}.");
        }
    }

    private static Dictionary<KeyHash, LocationReference>? Lookup(CelestialTemplate template) =>
        AccessTools.Field(typeof(CelestialTemplate), "_locationLookup")?.GetValue(template) as Dictionary<KeyHash, LocationReference>;
}
