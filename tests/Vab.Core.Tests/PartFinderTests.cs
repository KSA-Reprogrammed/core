using Vab.Core;

namespace Vab.Core.Tests;

public class PartFinderTests
{
    private static readonly PartInfo[] Parts =
    [
        new() { Id = "dish", Title = "Long Range High Gain Antenna", Mod = "Squad", Subcategory = "Relay", Sizes = ["Surface"], Tags = ["comms", "relay"], MassKg = 70, Cost = 600, TechCost = 90 },
        new() { Id = "whip", Title = "Stub Aerial 16", Description = "A simple antenna.", Mod = "Squad", Subcategory = "Direct", Sizes = ["Surface"], MassKg = 5, Cost = 300, TechCost = 5 },
        new() { Id = "tank", Title = "Small Fuel Tank", Mod = "Squad", Sizes = ["1 m"], Tags = ["fuel"], MassKg = 250, Cost = 500, TechCost = 45 },
        new() { Id = "big", Title = "Large Tank", Mod = "Bluedog DB", Sizes = ["2 m", "1 m"], MassKg = 2000, Cost = 1550, TechCost = 160 },
        new() { Id = "wing", Title = "Swept Wing", Mod = "KSA", Sizes = ["Mk2"], MassKg = 100 },
    ];

    private static string[] Find(PartQuery query, params string[] favourites) =>
        PartFinder.Find(Parts, query, favourites.ToHashSet()).Select(i => Parts[i].Id).ToArray();

    [Fact]
    public void Nothing_asked_shows_every_part_in_its_own_order() => Assert.Equal(["dish", "whip", "tank", "big", "wing"], Find(new()));

    [Fact]
    public void Every_typed_word_must_fit_and_case_does_not_matter() => Assert.Equal(["dish"], Find(new() { Text = "ANTENNA gain" }));

    [Fact]
    public void Title_matches_come_before_tag_and_description_matches()
    {
        // "antenna": a word of the dish's title; only in the whip's description.
        Assert.Equal(["dish", "whip"], Find(new() { Text = "antenna" }));
        // "tank": starts a word in both tank titles; they keep their own order.
        Assert.Equal(["tank", "big"], Find(new() { Text = "tank" }));
    }

    [Fact]
    public void Search_reaches_tags_mod_size_and_id()
    {
        Assert.Equal(["tank"], Find(new() { Text = "fuel" }));
        Assert.Equal(["big"], Find(new() { Text = "bluedog" }));
        Assert.Equal(["wing"], Find(new() { Text = "mk2" }));
        Assert.Equal(["whip"], Find(new() { Text = "whip" }));
    }

    [Fact]
    public void Filters_combine()
    {
        Assert.Equal(["dish"], Find(new() { Subcategory = "relay" }));
        Assert.Equal(["tank", "big"], Find(new() { Sizes = new HashSet<string> { "1 m" } }));
        Assert.Equal(["big"], Find(new() { Sizes = new HashSet<string> { "1 m", "Mk2" }, Mod = "bluedog db" }));
        Assert.Equal(["whip"], Find(new() { FavouritesOnly = true }, "whip"));
    }

    [Fact]
    public void A_chosen_order_wins_over_relevance_and_can_be_reversed()
    {
        Assert.Equal(["whip", "dish", "wing", "tank", "big"], Find(new() { Sort = PartSort.Mass }));
        Assert.Equal(["big", "tank", "wing", "dish", "whip"], Find(new() { Sort = PartSort.Mass, Descending = true }));
        Assert.Equal(["whip", "dish"], Find(new() { Text = "antenna", Sort = PartSort.Tech }));
        // Diameters from small to large (a part counts by its smallest), then shapes.
        Assert.Equal(["tank", "big", "dish", "whip", "wing"], Find(new() { Sort = PartSort.Size }));
    }

    [Fact]
    public void Facets_count_what_can_be_narrowed_by()
    {
        var facets = PartFinder.Facets(Parts);
        Assert.Equal([("Direct", 1), ("Relay", 1)], facets.Subcategories);
        Assert.Equal([("1 m", 2), ("2 m", 1), ("Mk2", 1), ("Surface", 2)], facets.Sizes);
        Assert.Equal([("Bluedog DB", 1), ("KSA", 1), ("Squad", 3)], facets.Mods);
    }

    [Fact]
    public void A_query_narrows_only_when_it_filters()
    {
        Assert.False(new PartQuery { Sort = PartSort.Name, Text = "  " }.Narrows);
        Assert.True(new PartQuery { Mod = "Squad" }.Narrows);
    }

    [Fact]
    public void Part_info_files_are_read_leniently()
    {
        var parts = PartInfo.Read("""[{"Id":"a","Title":"A","Sizes":["1 m"],"Stats":[["Data rate","3 kB/s"]],"Unknown":1},{"Id":""}]""", out string error);
        Assert.Equal("", error);
        var part = Assert.Single(parts);
        Assert.Equal(("A", "1 m", "3 kB/s"), (part.Title, part.Sizes[0], part.Stats[0][1]));
        Assert.Empty(PartInfo.Read("not json", out error));
        Assert.NotEqual("", error);
    }

    [Fact]
    public void Parts_gather_by_sub_category_in_the_sub_categories_own_order()
    {
        PartInfo[] parts =
        [
            new() { Id = "probe", Subcategory = "Probes", SubcategoryOrder = 20 }, new() { Id = "loose" },
            new() { Id = "pod", Subcategory = "Command Pods", SubcategoryOrder = 5 }, new() { Id = "probe2", Subcategory = "Probes", SubcategoryOrder = 20 },
        ];
        var groups = PartFinder.Groups(parts, [0, 1, 2, 3]);
        Assert.Equal(["Command Pods", "Probes", ""], groups.Select(g => g.Name));
        Assert.Equal([0, 3], groups[1].Positions);
    }

    [Fact]
    public void Size_tags_are_short_and_coloured_by_size()
    {
        Assert.Equal(["1.5", "MK2", "SRF"], new[] { "1.5 m", "Mk2", "Surface" }.Select(SizeTag.Label));
        var (small, large) = (SizeTag.Colour("0.5 m"), SizeTag.Colour("4 m"));
        Assert.True(small.R > small.B && large.B > large.R, "small sizes are red, large ones blue");
        Assert.Equal(SizeTag.Colour("2 m"), SizeTag.Colour("Mk2"));
        Assert.Equal(((byte)150, (byte)150, (byte)150), SizeTag.Colour("Surface"));
    }

    [Fact]
    public void State_remembers_favourites_and_recent_parts()
    {
        var state = new VabState { Sort = PartSort.Mass };
        Assert.True(state.ToggleFavourite("a"));
        Assert.False(state.ToggleFavourite("a"));
        state.ToggleFavourite("b");
        for (int i = 0; i < 20; i++) state.Used("p" + i);
        state.Used("p5");
        var back = VabState.FromJson(state.ToJson());
        Assert.Equal((PartSort.Mass, VabState.RecentCount, "p5", "p19"), (back.Sort, back.Recent.Count, back.Recent[0], back.Recent[1]));
        Assert.Equal(["b"], back.Favourites);
        Assert.Empty(VabState.FromJson("{ broken").Favourites);
    }
}
