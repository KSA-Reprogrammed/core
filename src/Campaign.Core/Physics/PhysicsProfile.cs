using System.Text.Json;

namespace Campaign.Core.Physics;

/// <summary>
/// How much a star system is resized: factors on its authored sizes. Mass follows the radius so that surface gravity
/// stays as authored, and orbital periods follow Kepler. <see cref="HomeAtmosphereTop"/>, when set, is where the home
/// body's sky ends (m); other skies end where their stretched air thins out.
/// </summary>
public sealed record WorldScale(
    double RadiusScale = 1, double OrbitScale = 1, double AtmosphereScale = 1, double DayLengthScale = 1,
    double TerrainHeightScale = 1, double? HomeAtmosphereTop = null)
{
    public static readonly WorldScale Identity = new();

    public bool IsIdentity => this == Identity;

    internal string? Problem() =>
        new[] { RadiusScale, OrbitScale, AtmosphereScale, DayLengthScale, TerrainHeightScale, HomeAtmosphereTop ?? 1 }
            .All(f => f > 0 && double.IsFinite(f)) ? null : "World factors must be positive";
}

/// <summary>Re-entry heating: a factor on the convective heat flux, and the ablator's heat of ablation (J/kg).</summary>
public sealed record ReentryHeating(double HeatingMultiplier = 1, double HeatOfAblation = 4e6)
{
    public static readonly ReentryHeating Default = new();

    internal string? Problem() =>
        HeatingMultiplier > 0 && double.IsFinite(HeatingMultiplier) && HeatOfAblation > 0 && double.IsFinite(HeatOfAblation)
            ? null : "Reentry values must be positive";
}

/// <summary>
/// The physics of the star systems it governs: those it lists (<see cref="Systems"/>) and the resized copies it makes of
/// others (<see cref="Copies"/>: new system id, system copied). A copy shares the copied system's art and is resized by
/// <see cref="World"/>. <see cref="KspAero"/> lays KSP's aerodynamics over the game's: rocket-like drag below Mach 1.3
/// and lift from ported KSP lifting surfaces.
/// </summary>
public sealed record PhysicsProfile
{
    /// <summary>The game's own physics, for every system no profile governs.</summary>
    public static readonly PhysicsProfile Native = new() { Name = "Native" };

    public string Name { get; init; } = "";
    public IReadOnlyList<string> Systems { get; init; } = [];
    public IReadOnlyDictionary<string, string> Copies { get; init; } = new Dictionary<string, string>();
    public WorldScale World { get; init; } = WorldScale.Identity;
    public bool KspAero { get; init; }
    public ReentryHeating Reentry { get; init; } = ReentryHeating.Default;

    internal string? Problem() =>
        Systems is null || Copies is null || World is null || Reentry is null ? "Systems, Copies, World and Reentry cannot be null"
        : Systems.Any(string.IsNullOrWhiteSpace) ? "Systems entries cannot be null or empty"
        : Copies.Any(c => string.IsNullOrWhiteSpace(c.Key) || string.IsNullOrWhiteSpace(c.Value)) ? "Copies keys and targets cannot be null or empty"
        : World.Problem() ?? Reentry.Problem();
}

/// <summary>The physics profiles (physics/profiles.json), found by star system.</summary>
public sealed class PhysicsCatalog
{
    private static readonly JsonSerializerOptions Json = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    private readonly Dictionary<string, PhysicsProfile> bySystem = new(StringComparer.Ordinal);

    public static PhysicsCatalog Empty { get; } = new([]);

    /// <summary>Every resized copy to make: its id, the system it copies, its profile.</summary>
    public IReadOnlyList<(string Id, string Of, PhysicsProfile Profile)> Copies { get; }

    public PhysicsCatalog(IEnumerable<PhysicsProfile> profiles)
    {
        var copies = new List<(string, string, PhysicsProfile)>();
        foreach (var profile in profiles)
        {
            if (profile.Problem() is { } problem) throw new InvalidDataException($"physics profile '{profile.Name}': {problem}");
            foreach (string id in profile.Systems.Concat(profile.Copies.Keys))
                if (!bySystem.TryAdd(id, profile)) throw new InvalidDataException($"system '{id}' is in two physics profiles");
            copies.AddRange(profile.Copies.Select(c => (c.Key, c.Value, profile)));
        }
        Copies = copies;
    }

    /// <summary>The profiles of a profiles.json: an object of profiles by name.</summary>
    public static PhysicsCatalog Load(string json) =>
        new((JsonSerializer.Deserialize<Dictionary<string, PhysicsProfile>>(json, Json) ?? [])
            .Select(p => (p.Value ?? throw new InvalidDataException($"physics profile '{p.Key}' is empty")) with { Name = p.Key }));

    /// <summary>The profile governing a system, else <see cref="PhysicsProfile.Native"/>.</summary>
    public PhysicsProfile For(string? systemId) =>
        systemId is not null && bySystem.TryGetValue(systemId, out var profile) ? profile : PhysicsProfile.Native;

    /// <summary>Whether a system is a resized copy of another.</summary>
    public bool IsCopy(string? systemId) => systemId is not null && For(systemId).Copies.ContainsKey(systemId);
}
