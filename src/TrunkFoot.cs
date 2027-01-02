using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace RealisticTreeHeights;

/// <summary>
/// Stands a trunk on sloping ground. A trunk's logs all start at the height of the spot the tree was planted on, so on a
/// slope the downhill ones would hang in the air. Each goes on down to the ground instead. Where the ground drops by more
/// than a block between two neighbours, the uphill one sinks into the soil, so that the foot goes down in steps of one
/// block (the Rooted Forests mod draws a 2x2 trunk's roots right only then).
/// </summary>
internal static class TrunkFoot
{
    /// <summary>A trunk reaches down this far, or as far as it is wide if that is more (giant sequoias).</summary>
    private const int MaxDrop = 4;

    /// <summary>How many logs to add below each log of a trunk's lowest layer.</summary>
    /// <param name="baseY">Height of that layer.</param>
    /// <param name="columns">World x and z of its logs.</param>
    /// <param name="own">If the tree stands already: whether a block is one of its logs, to look past.</param>
    /// <returns>Null if the tree shouldn't grow here: worldgen wants it half over a cliff. A planted tree always grows.</returns>
    public static Dictionary<(int x, int z), int> Depths(IBlockAccessor ba, int dimension, int baseY, IEnumerable<(int x, int z)> columns, System.Func<int, bool> own = null)
    {
        var depths = new Dictionary<(int x, int z), int>();
        foreach (var c in columns) depths[c] = 0;
        int limit = Math.Max(MaxDrop, (int)Math.Sqrt(depths.Count));
        var p = new BlockPos(dimension);
        bool slope = false;
        foreach (var (x, z) in depths.Keys.ToList())
        {
            int drop = 0;
            while (drop <= limit && baseY - 1 - drop > 0 && (IsOpen(ba, p.Set(x, baseY - 1 - drop, z)) || own?.Invoke(ba.GetBlockId(p)) == true)) drop++;
            if (drop > limit)
            {
                if (ba is IWorldGenBlockAccessor) return null;
                continue; // no ground in reach: a pillar that ends in the air looks worse than a short overhang
            }
            depths[(x, z)] = drop;
            slope |= drop > 0;
        }
        // Each pass brings the neighbours of a deep log within one block of it, so this takes at most as many as the deepest drop.
        for (bool changed = slope; changed;)
        {
            changed = false;
            foreach (var (x, z) in depths.Keys.ToList())
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (depths.TryGetValue((x + dx, z + dz), out int near) && near - 1 > depths[(x, z)])
                        {
                            depths[(x, z)] = near - 1;
                            changed = true;
                        }
        }
        return depths;
    }

    /// <param name="log">The log to use below the one at this x and z.</param>
    public static void Place(IBlockAccessor ba, int dimension, int baseY, Dictionary<(int x, int z), int> depths, System.Func<(int x, int z), int> log)
    {
        var p = new BlockPos(dimension);
        foreach (var (c, depth) in depths)
            for (int i = 1; i <= depth; i++)
            {
                if (baseY - i <= 0) break;
                var there = ba.GetBlock(p.Set(c.x, baseY - i, c.z));
                if (there?.BlockMaterial == EnumBlockMaterial.Wood && there.Code?.Path.StartsWith("log") == true) continue; // a leaning trunk already has one here, perhaps with resin
                if (!IsOpen(ba, p) && !IsSoil(ba, p)) break;
                ba.SetBlock(log(c), p);
            }
    }

    /// <summary>Air, water, plants and leaves: nothing a trunk can stand on. A planted tree spares berry bushes and the like, which a player may have set there.</summary>
    private static bool IsOpen(IBlockAccessor ba, BlockPos p)
    {
        int id = ba.GetBlockId(p);
        if (id <= 0) return id == 0;
        var b = ba.GetBlock(id);
        return b != null && (b.Replaceable >= 6000 || b.BlockMaterial == EnumBlockMaterial.Leaves || b.BlockMaterial == EnumBlockMaterial.Plant && (b.EntityClass == null || ba is IWorldGenBlockAccessor));
    }

    /// <summary>Ground a trunk may sink into; never rock or anything a player built or keeps things in.</summary>
    private static bool IsSoil(IBlockAccessor ba, BlockPos p)
    {
        var b = ba.GetBlock(p);
        return b != null && b.EntityClass == null && (b.BlockMaterial is EnumBlockMaterial.Soil or EnumBlockMaterial.Sand or EnumBlockMaterial.Gravel);
    }
}
