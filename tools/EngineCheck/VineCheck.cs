using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RealisticTreeHeights;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;
using Vintagestory.ServerMods.NoObf;

/// <summary>
/// Vines and moss on the mod's own trees, with the game's own vine block: about as many as on the game's tree, and none that
/// the game would take away again.
/// </summary>
public static class VineCheck
{
    private const int FirstVine = 2000;

    /// <summary>Makes the blocks solid where the game's are, adds the vines, and gives them to the tree's config.</summary>
    public static Dictionary<int, Block> Blocks(Dictionary<int, Block> types, TreeGenConfig c)
    {
        var all = new Dictionary<int, Block>();
        foreach (var (id, b) in types)
        {
            var copy = b;
            if (b.Code.Path.StartsWith("leaves")) copy = new BlockLeaves { BlockId = id, Code = b.Code, BlockMaterial = b.BlockMaterial, Replaceable = b.Replaceable, Attributes = b.Attributes };
            bool solid = b.Code.Path.StartsWith("log") || b.Code.Path.StartsWith("leavesbranchy"); // sidesolid in the game's block files
            for (int i = 0; i < 6; i++) copy.SideSolid[i] = solid;
            all[id] = copy;
        }
        int next = FirstVine;
        foreach (string part in new[] { "section", "end" })
            foreach (var face in BlockFacing.HORIZONTALS)
            {
                var vine = new BlockVines { BlockId = next, Code = new AssetLocation($"wildvine-{part}-{face.Code}"), VineFacing = face, BlockMaterial = EnumBlockMaterial.Plant, Replaceable = 6000 };
                for (int i = 0; i < 6; i++) vine.SideSolid[i] = false;
                all[next++] = vine;
            }
        Block Find(AssetLocation code) => code == null ? null : all.Values.FirstOrDefault(b => b.Code.Equals(code));
        c.treeBlocks.vinesBlock = Find(c.treeBlocks.vinesBlockCode);
        c.treeBlocks.vinesEndBlock = Find(c.treeBlocks.vinesEndBlockCode);
        c.treeBlocks.mossDecorBlock = c.treeBlocks.mossDecorCode == null ? null : new Block { BlockId = FirstVine - 1, Code = c.treeBlocks.mossDecorCode };
        return all;
    }

    public static void Run(IEnumerable<(string name, ITreeGenerator gen, bool mine)> trees, Dictionary<int, Block> types, System.Func<Random, float> size, List<string> failures)
    {
        Console.WriteLine("Vines, 60 trees per row: trees with vines, strands and vine blocks per tree (median), longest strand.");
        Console.WriteLine();
        Console.WriteLine("| Tree | Chance from the climate | Trees with vines | Strands | Vine blocks | Longest | ms per tree |");
        Console.WriteLine("| --- | --- | --- | --- | --- | --- | --- |");
        foreach (var (name, gen, mine) in trees)
            foreach (float chance in new[] { 0f, 0.03f, 0.12f, 0.4f })
            {
                var rnd = new Random(1);
                var strands = new List<int>(); var blocks = new List<int>(); int longest = 0, gone = 0, changed = 0;
                var clock = new System.Diagnostics.Stopwatch();
                for (int i = 0; i < 60; i++)
                {
                    float s = size(rnd);
                    BlockWorld Grow(float vines)
                    {
                        var ba = DispatchProxy.Create<IBlockAccessor, BlockWorld>();
                        ((BlockWorld)(object)ba).Types = types;
                        gen.GrowTree(ba, new BlockPos(5000, 100, 5000, 0), new TreeGenParams { size = s, skipForestFloor = true, vinesGrowthChance = vines }, new NormalRandom(i + 1));
                        return (BlockWorld)(object)ba;
                    }
                    clock.Start();
                    var w = Grow(chance);
                    clock.Stop();
                    var vine = w.Placed.Where(kv => kv.Value >= FirstVine).Select(kv => kv.Key).ToHashSet();
                    blocks.Add(vine.Count);
                    strands.Add(vine.Count(k => !vine.Contains((k.x, k.y + 1, k.z))));
                    foreach (var k in vine)
                    {
                        int n = 1;
                        while (vine.Contains((k.x, k.y - n, k.z))) n++;
                        longest = Math.Max(longest, n);
                    }
                    if (!mine) continue;
                    // The rest of the tree must be the same with and without vines, and every vine must stay.
                    var bare = Grow(0f).Placed;
                    if (bare.Count + vine.Count != w.Placed.Count || bare.Any(kv => !w.Placed.TryGetValue(kv.Key, out int id) || id != kv.Value)) changed++;
                    var world = DispatchProxy.Create<IWorldAccessor, ChopWorld>();
                    ((ChopWorld)(object)world).Blocks = (IBlockAccessor)(object)w;
                    foreach (var k in vine)
                        if (((BlockVines)types[w.Placed[k]]).ShouldReceiveServerGameTicks(world, new BlockPos(k.x, k.y, k.z, 0), new Zero(), out _)) gone++;
                }
                strands.Sort(); blocks.Sort();
                Console.WriteLine($"| {name} | {chance} | {100 * blocks.Count(b => b > 0) / 60}% | {strands[30]} | {blocks[30]} | {longest} | {clock.Elapsed.TotalMilliseconds / 60:0.0} |");
                if (!mine) continue;
                if (gone > 0) failures.Add($"{name}: the game would take away {gone} vine blocks at chance {chance}");
                if (changed > 0) failures.Add($"{name}: vines change the rest of the tree in {changed} of 60 trees");
                if (chance == 0 && blocks[^1] > 0) failures.Add($"{name}: vines in a climate without them");
                if (chance >= 0.12f && blocks[30] == 0) failures.Add($"{name}: no vines at chance {chance}");
            }
        Console.WriteLine();
    }

    /// <summary>Moss in a typical wet climate: on most trunks, only on logs, and never between two logs.</summary>
    public static void Moss(string name, ITreeGenerator gen, Dictionary<int, Block> types, System.Func<Random, float> size, List<string> failures)
    {
        var rnd = new Random(1);
        var faces = new List<int>(); int bare = 0, wrong = 0;
        for (int i = 0; i < 60; i++)
        {
            var ba = DispatchProxy.Create<IBlockAccessor, BlockWorld>();
            var w = (BlockWorld)(object)ba;
            w.Types = types;
            gen.GrowTree(ba, new BlockPos(5000, 100, 5000, 0), new TreeGenParams { size = size(rnd), skipForestFloor = true, mossGrowthChance = 0.5f }, new NormalRandom(i + 1));
            var mossy = w.Decor.Distinct().ToList();
            faces.Add(mossy.Count);
            if (mossy.Count == 0) bare++;
            wrong += mossy.Count(d => !w.Placed.TryGetValue((d.x, d.y, d.z), out int id) || id != 1
                || w.Placed.TryGetValue((d.x + d.face.Normali.X, d.y, d.z + d.face.Normali.Z), out int next) && next == 1);
        }
        faces.Sort();
        Console.WriteLine($"Moss on {name} at chance 0.5: {faces[30]} log sides per tree (median), {bare} of 60 trees without any.");
        if (wrong > 0) failures.Add($"{name}: {wrong} patches of moss that aren't on an open side of a log");
        if (bare > 6) failures.Add($"{name}: {bare} of 60 trees have no moss");
    }

    /// <summary>Always 0, so the game's one-in-ten chance to look at a vine always comes up.</summary>
    private sealed class Zero : Random { public override double NextDouble() => 0; }
}
