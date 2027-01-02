using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealisticTreeHeights;
using Vintagestory.API.Common;
using Vintagestory.ServerMods.NoObf;

/// <summary>
/// Trees from other mods (SpeciesTable, SpeciesFit). The game's own trees stand in for another mod's: given a made-up mod's
/// wood and another species' name, they must come out at that species' size.
/// </summary>
public static class OtherModsCheck
{
    private static readonly Block Air = new() { BlockId = 0, BlockMaterial = EnumBlockMaterial.Air }, Wood = new() { BlockId = 1, BlockMaterial = EnumBlockMaterial.Wood }, Leaves = new() { BlockId = 2, BlockMaterial = EnumBlockMaterial.Leaves };
    private static Block BlockOf(int id) => id == 1 ? Wood : id == 2 ? Leaves : Air;

    private static SpeciesTable Species(string tools) => SpeciesTable.Parse(File.ReadAllText(Path.Combine(tools, "..", "assets/realistictreeheights/config/species.json")));

    private static void Set(string field, object value) => typeof(RealisticTreeHeightsModSystem).GetField(field, BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, value);
    private static object Get(string field) => typeof(RealisticTreeHeightsModSystem).GetField(field, BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);

    public static void Run(string tools, string wg, JObject props, System.Func<string, TreeGenConfig> load, List<string> failures)
    {
        var table = Species(tools);
        Set("species", table);

        var names = table.All.SelectMany(s => s.Names.Append(s.Name.ToLowerInvariant()).Distinct()).ToList();
        foreach (var twice in names.GroupBy(n => n).Where(g => g.Count() > 1)) failures.Add($"species.json: {twice.Key} names two species");
        foreach (var s in table.All)
            if (string.IsNullOrEmpty(s.Source) || s.Height < 0 || s.Height > 100 || s.Height > 0 && (s.Crown <= 0 || s.Trunk <= 0)) failures.Add($"species.json: {s.Name} has no source or an odd size");

        foreach (var (generator, domain, wood, expect, share) in new (string, string, string, string, float)[]
        {
            ("beech", "somemod", "beech", "Fagus sylvatica", 1), ("beechfromsapling", "somemod", "beech", "Fagus sylvatica", 1),
            ("trees/quercus-robur", "somemod", "x", "Quercus robur", 1), ("aspen2", "somemod", "x", "Populus tremula", 1),
            ("westernredcedar", "somemod", "x", "Thuja plicata", 1), ("cedar", "somemod", "cedar", "Cedrus libani", 1), ("cedar", "wildcrafttree", "cedar", "Pinus sibirica", 1),
            ("thinlarch", "somemod", "larch", "Larix decidua", 0.6f), ("smallnorthlarch", "game", "larch", "Larix decidua", 0.6f), ("baldspruce", "somemod", "x", "Picea abies", 1),
            ("thickoldelm", "somemod", "x", "Ulmus americana", 1), ("tree7", "somemod", "teak", "Tectona grandis", 1),
            ("shrubwillow", "somemod", "willow", null, 1), ("dwarfpine", "somemod", "pine", null, 1), ("microbiota", "somemod", "tuja", null, 1),
            ("moonoak", "somemod", "moonoak", null, 1), ("helmwood", "somemod", "helmwood", null, 1), ("worldtree", "game", "oak", null, 1), ("elvenash", "somemod", "elven", null, 1),
            ("washingtonia", "somemod", "x", null, 1), ("ironwood", "somemod", "ironwood", null, 1), ("pinegleam", "somemod", "gleam", null, 1), ("", "somemod", "", null, 1),
        })
        {
            var m = table.Identify(generator, domain, wood);
            if (m.Species?.Name != expect || Math.Abs(m.Share - share) > 0.001f) failures.Add($"Tree \"{generator}\" of {domain}:{wood} is taken for {m.Species?.Name ?? "no species"} x{m.Share}, expected {expect ?? "no species"} x{share}");
        }

        var cfg = (TreeHeightConfig)Get("config");
        var worldgen = props["treegens"].Concat(props["shrubgens"]).Select(t => t.ToObject<TreeVariant>()).ToList();
        string file(string name) => Path.Combine(wg, "treegen", name + ".json");
        TreeGenConfig Foreign(string source, string wood)
        {
            var c = load(file(source));
            c.treeBlocks.logBlockCode = new AssetLocation("somemod", $"log-grown-{wood}-ud");
            return c;
        }
        (float height, float crown) Now(TreeGenConfig c, (float, float) sizes) { var m = SpeciesFit.Measure(c, sizes, BlockOf); return m is { } r ? (r.Height, r.Crown) : (0, 0); }

        Console.WriteLine("Trees from other mods, with the game's trees standing in for them: sized as the species they are named after.");
        Console.WriteLine();
        Console.WriteLine("| Built like | Named | Height before -> after (real) | Crown before -> after (real) |");
        Console.WriteLine("| --- | --- | --- | --- |");
        foreach (var (source, name) in new[]
        {
            ("riverbirch", "beech"), ("scotspine", "norwayspruce"), ("walnut", "aspen"), ("fir", "thinlarch"), ("greenspirecypress", "lombardypoplar"), // the cypress' widthlossCurve can run away
            ("sugarmaplesmall", "kauri"), ("redwoodpine", "douglasfir"), ("crimsonkingmaple", "hawthorn"), ("sugarmaple", "mahogany"),
        })
        {
            var code = new AssetLocation("somemod", name);
            var c = Foreign(source, name);
            var sizes = SpeciesFit.Sizes(worldgen, new AssetLocation(source));
            var before = Now(c, sizes);
            var (changed, line) = RealisticTreeHeightsModSystem.SizeOtherModsTree(code, c, sizes, BlockOf);
            var after = Now(c, sizes);
            var m = table.Identify(name, "somemod", name);
            float h = m.Species.Height * m.Share, w = m.Species.Crown * m.Share;
            Console.WriteLine($"| {source} | {name} | {before.height} -> {after.height} ({h:0.#}) | {before.crown} -> {after.crown} ({w:0.#}) |");
            if (!changed) failures.Add($"{source} as {name}: {line}");
            if (Math.Abs(after.height - h) > Math.Max(1.5, 0.15 * h)) failures.Add($"{source} as {name}: {after.height} blocks tall, real {h}");
            // A tree without real branches can't be given any.
            if (source != "greenspirecypress" && Math.Abs(after.crown - w) > Math.Max(2.5, 0.3 * w)) failures.Add($"{source} as {name}: crown {after.crown} blocks wide, real {w}");
            if (Math.Abs(Spacing.Radius(code.ToString(), (sizes.min + sizes.max) / 2) * 2 - after.crown) > 2) failures.Add($"{source} as {name}: spacing doesn't use its crown of {after.crown} blocks");
        }
        Console.WriteLine();

        // What the player says goes, and trees that aren't a known species keep their size.
        var usual = (0.7f, 1.3f);
        (bool changed, float height) Size(string name, string source = "walnut")
        {
            var c = Foreign(source, name);
            return (RealisticTreeHeightsModSystem.SizeOtherModsTree(new AssetLocation("somemod", name), c, usual, BlockOf).changed, Now(c, usual).height);
        }
        float own = Now(Foreign("walnut", "x"), usual).height;
        if (Size("moonoak") is not (false, var left) || left != own) failures.Add("A fantasy tree from another mod changes");
        cfg.Species["somemod:moonoak"] = "Quercus robur"; cfg.Species["somemod:elm"] = "none";
        if (Math.Abs(Size("moonoak").height - 25) > 4) failures.Add("A species set in the config isn't used");
        if (Size("elm").changed) failures.Add("A tree set to none in the config changes");
        cfg.Species.Clear();
        cfg.Generators["somemod:elm"] = 1f;
        if (Size("elm").height != own) failures.Add("A player's own height factor for another mod's tree isn't used");
        cfg.Generators.Remove("somemod:elm");
        cfg.UnknownGeneratorFactor = 2f;
        if (Size("moonoak").height < own * 1.6) failures.Add("UnknownGeneratorFactor does nothing");
        if (Size("moonoak", "sugarmaplesmall").changed) failures.Add("UnknownGeneratorFactor changes a shrub");
        cfg.UnknownGeneratorFactor = 1f;
        cfg.GlobalMultiplier = 0.5f;
        if (Math.Abs(Size("elm").height - 14) > 2.5) failures.Add("GlobalMultiplier isn't used for other mods' trees");
        cfg.GlobalMultiplier = 1f;
        cfg.RealisticWidths = false;
        var narrow = Foreign("riverbirch", "beech");
        RealisticTreeHeightsModSystem.SizeOtherModsTree(new AssetLocation("somemod", "beech"), narrow, usual, BlockOf);
        if (narrow.trunks.Length != 1 || narrow.branches[0].widthloss != load(file("riverbirch")).branches[0].widthloss) failures.Add("RealisticWidths off: another mod's tree still gets a wider crown or trunk");
        cfg.RealisticWidths = true;

        // The game's own trees aren't another mod's, unless a mod puts a tree of its own wood in their place.
        foreach (var f in Directory.GetFiles(Path.Combine(wg, "treegen"), "*.json"))
            if (RealisticTreeHeightsModSystem.IsFromOtherMod(new AssetLocation("game", Path.GetFileNameWithoutExtension(f)), load(f))) failures.Add($"{Path.GetFileNameWithoutExtension(f)} is taken for another mod's tree");
        if (!RealisticTreeHeightsModSystem.IsFromOtherMod(new AssetLocation("game", "willow"), Foreign("walnut", "willow"))) failures.Add("Another mod's tree by a game tree's name isn't noticed");

        // An old config: the 2.5 that every unknown tree got goes, a player's own value stays.
        var update = typeof(RealisticTreeHeightsModSystem).GetMethod("UpdateConfig", BindingFlags.NonPublic | BindingFlags.Static);
        foreach (var (was, now) in new[] { (2.5f, 1f), (1.7f, 1.7f) })
        {
            var old = new TreeHeightConfig { ConfigVersion = 3, UnknownGeneratorFactor = was };
            update.Invoke(null, new object[] { Stub.Of<Vintagestory.API.Server.ICoreServerAPI>(m => m == "get_Logger" ? ConsoleLogger.Create() : null), old });
            if (old.UnknownGeneratorFactor != now) failures.Add($"UnknownGeneratorFactor {was} in an old config becomes {old.UnknownGeneratorFactor}, expected {now}");
        }
    }

    /// <summary>A real mod's trees. The folder holds its treegen files in "treegen", and in props.json its entries for treengenproperties.json: [{"list": "treegens", "value": {...}}].</summary>
    public static void Table(string vs, string folder, string tools, System.Func<string, TreeGenConfig> load)
    {
        Set("species", Species(tools));
        var worldgen = new List<TreeVariant>();
        foreach (var o in JArray.Parse(File.ReadAllText(Path.Combine(folder, "props.json")))) worldgen.Add(o["value"].ToObject<TreeVariant>());
        var files = Directory.GetFiles(Path.Combine(folder, "treegen"), "*.json").OrderBy(f => f, StringComparer.Ordinal).ToArray();
        var rows = new string[files.Length];
        var time = System.Diagnostics.Stopwatch.StartNew();
        Parallel.For(0, files.Length, i =>
        {
            var code = new AssetLocation("game", Path.GetFileNameWithoutExtension(files[i]));
            var c = load(files[i]);
            var sizes = SpeciesFit.Sizes(worldgen, code);
            var before = SpeciesFit.Measure(c, sizes, BlockOf);
            var line = RealisticTreeHeightsModSystem.SizeOtherModsTree(code, c, sizes, BlockOf).line;
            rows[i] = $"| {code.Path} | {before?.Height} | {before?.Crown} ({before?.Calls} calls) | {line} |";
        });
        Console.WriteLine("| Generator | Height before | Crown before | Result |");
        Console.WriteLine("| --- | --- | --- | --- |");
        foreach (var r in rows) Console.WriteLine(r);
        Console.WriteLine($"{time.Elapsed.TotalSeconds:0.0} s");
    }
}
