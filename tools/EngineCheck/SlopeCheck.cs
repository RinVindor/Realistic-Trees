using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RealisticTreeHeights;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;

/// <summary>
/// Grows every species on slopes of 1:2, 1:1 and 2:1, falling away in each of the four directions, and checks that no log of
/// the trunk's lowest layer hangs in the air. On flat ground nothing may be added below the tree. At the edge of a cliff
/// worldgen must leave a wide tree out, and a planted one must still grow. Runs each tree with slim branches and, through the
/// mod's Harmony patch, as the game's own generator grows it.
/// </summary>
public static class SlopeCheck
{
    private const int Trees = 6, X = 5000, Ground = 1000;
    private static readonly (string name, double steep)[] slopes = { ("flat", 0), ("1:2", 0.5), ("1:1", 1), ("2:1", 2) };
    private static readonly (int x, int z)[] directions = { (1, 0), (-1, 0), (0, 1), (0, -1) };

    public static void Run(IEnumerable<BranchCheck.Species> species, IEnumerable<string> ownRoots, List<string> failures)
    {
        var mod = typeof(RealisticTreeHeightsModSystem);
        var harmony = new Harmony("realistictreeheights.slopecheck");
        harmony.Patch(AccessTools.Method(typeof(TreeGen), nameof(TreeGen.GrowTree)),
            prefix: new HarmonyMethod(AccessTools.Method(mod, "BeforeGrowTree")), postfix: new HarmonyMethod(AccessTools.Method(mod, "AfterGrowTree")));
        Console.WriteLine($"Trunks on slopes: wide trees that grew in worldgen, of {Trees * 4} per slope, and the most logs added below one.");
        Console.WriteLine();
        Console.WriteLine($"| Species | {string.Join(" | ", slopes.Select(s => s.name))} | Cliff edge | Most logs added |");
        Console.WriteLine("| --- | --- | --- | --- | --- | --- | --- |");
        try
        {
            foreach (var sp in species)
            {
                if (ownRoots.Contains(sp.Name)) continue;
                foreach (var (kind, gen) in new[] { ("", sp.Slim), (" (without slim branches)", sp.Before) })
                {
                    string name = sp.Name + kind;
                    var grown = new List<int>(); var all = new List<int>();
                    int most = 0;
                    foreach (var (slope, steep) in slopes)
                    {
                        int count = 0, every = 0;
                        foreach (var d in directions)
                            for (int i = 0; i < Trees; i++)
                            {
                                var w = Grow(gen, sp, i, true, (x, z) => Ground - (int)Math.Floor(steep * (x * d.x + z * d.z) + 1e-9));
                                if (w.Placed.Count == 0) continue;
                                every++;
                                if (w.Hanging() is { } bad) failures.Add($"{name}: log at {bad} hangs in the air on a slope of {slope}, tree {i}");
                                int added = w.Added;
                                most = Math.Max(most, added);
                                if (steep == 0 && added > 0) failures.Add($"{name}: {added} logs below the tree on flat ground, tree {i}");
                                if (w.Base.Count > 1) count++;
                            }
                        grown.Add(count); all.Add(every);
                    }
                    if (all[0] != all[1]) failures.Add($"{name}: {all[1]} trees on a slope of 1:2, {all[0]} on flat ground");
                    // A cliff of 30 blocks right behind the trunk's first log: only trees one block wide fit.
                    int cliff = 0;
                    for (int i = 0; i < Trees; i++)
                    {
                        int Edge(int x, int z) => x > 0 ? Ground - 30 : Ground;
                        var w = Grow(gen, sp, i, true, Edge);
                        if (w.Base.Any(c => c.x > X)) cliff++;
                        if (Grow(gen, sp, i, false, Edge).Placed.Count == 0) failures.Add($"{name}: planted tree {i} doesn't grow at a cliff edge");
                    }
                    // The patch on the game's generator can't know beforehand which way a thin trunk will lean.
                    if (cliff > (kind == "" ? 0 : 1)) failures.Add($"{name}: {cliff} trees grew half over a cliff");
                    if (grown[0] > 0) Console.WriteLine($"| {name} | {string.Join(" | ", grown)} | {cliff} | {most} |");
                }
            }
        }
        finally { harmony.UnpatchAll(harmony.Id); }
        Console.WriteLine();
    }

    private static SlopeWorld Grow(ITreeGenerator gen, BranchCheck.Species sp, int i, bool worldgen, System.Func<int, int, int> ground)
    {
        IBlockAccessor ba = worldgen ? DispatchProxy.Create<IWorldGenBlockAccessor, SlopeWorld>() : DispatchProxy.Create<IBlockAccessor, SlopeWorld>();
        var w = (SlopeWorld)(object)ba;
        w.Types = sp.Types;
        w.Ground = (x, z) => ground(x - X, z - X);
        var pos = new BlockPos(X, Ground, X, 0);
        gen.GrowTree(ba, pos, new TreeGenParams { size = sp.Size(new Random(i + 1)), skipForestFloor = true }, new NormalRandom(i + 1));
        w.BaseY = pos.Y + 1; // the game moves pos by the tree's yOffset
        return w;
    }
}

/// <summary>Soil up to Ground(x, z), air above.</summary>
public class SlopeWorld : DispatchProxy
{
    private static readonly Block soil = new() { BlockId = 9999, Code = new AssetLocation("soil-medium-normal"), Replaceable = 400, Fertility = 100, BlockMaterial = EnumBlockMaterial.Soil };
    public Dictionary<int, Block> Types;
    public System.Func<int, int, int> Ground;
    public int BaseY;
    public readonly Dictionary<(int x, int y, int z), int> Placed = new();

    private bool IsLog(int x, int y, int z) => Placed.TryGetValue((x, y, z), out int id) && Types[id].BlockMaterial == EnumBlockMaterial.Wood && Types[id].Code.Path.StartsWith("log");
    /// <summary>Logs of the trunk's lowest layer (x and z).</summary>
    public List<(int x, int z)> Base => Placed.Keys.Where(k => k.y == BaseY && IsLog(k.x, k.y, k.z)).Select(k => (k.x, k.z)).ToList();
    public int Added => Placed.Keys.Count(k => k.y < BaseY && IsLog(k.x, k.y, k.z));

    /// <summary>A log of the lowest layer with no logs down to the ground, or null.</summary>
    public (int x, int z)? Hanging()
    {
        foreach (var (x, z) in Base)
        {
            int y = BaseY;
            while (IsLog(x, y - 1, z)) y--;
            if (y - 1 > Ground(x, z)) return (x, z);
        }
        return null;
    }

    protected override object Invoke(MethodInfo m, object[] a)
    {
        switch (m.Name)
        {
            case "get_MapSizeX": case "get_MapSizeY": case "get_MapSizeZ": return 10000;
            case "GetBlockId":
            case "GetBlock":
                if (a[0] is AssetLocation code) return Types.Values.FirstOrDefault(b => b.Code.Path == code.Path);
                if (a[0] is int id) return id == soil.BlockId ? soil : Types[id];
                var p = (BlockPos)a[0];
                int found = Placed.TryGetValue((p.X, p.Y, p.Z), out int there) ? there : p.Y <= Ground(p.X, p.Z) ? soil.BlockId : 0;
                return m.Name == "GetBlockId" ? found : found == soil.BlockId ? soil : Types[found];
            case "SetBlock":
                if (a[1] is BlockPos s) Placed[(s.X, s.Y, s.Z)] = (int)a[0];
                return null;
        }
        return m.ReturnType.IsValueType && m.ReturnType != typeof(void) ? Activator.CreateInstance(m.ReturnType) : null;
    }
}
