using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;
using Vintagestory.ServerMods.NoObf;

namespace RealisticTreeHeights;

/// <summary>Grows trees of a generator in an empty world in memory and measures them, with the game's own TreeGen.</summary>
public static class TestGrowth
{
    /// <summary>Medians in blocks. Calls: the most blocks the game set for one of the trees, repeats included.</summary>
    public readonly record struct Result(float Height, float Crown, int Calls);

    /// <summary>A tree that takes more steps than allowed, or whose branches keep branching.</summary>
    public class TooMuch : Exception { }

    /// <param name="sizes">The size rolls to grow, as worldgen gives them.</param>
    /// <param name="maxCalls">A tree that sets more blocks than this is given up on.</param>
    public static Result Measure(TreeGenConfig config, IReadOnlyList<float> sizes, System.Func<int, Block> block, int maxCalls)
    {
        // A floor of its own, so that nothing is shared with the trees worldgen grows. It is empty, which is fine while
        // skipForestFloor is set. The game uses it in one more place: to log that a tree has too many branches, which here
        // ends in a NullReferenceException, and that tells us just what we want to know.
        var floor = (ForestFloorSystem)RuntimeHelpers.GetUninitializedObject(typeof(ForestFloorSystem));
        var gen = new TreeGen(config, 0, floor);
        var heights = new List<int>();
        var crowns = new List<int>();
        int calls = 0;
        for (int i = 0; i < sizes.Count; i++)
        {
            var accessor = DispatchProxy.Create<IBlockAccessor, EmptyWorld>();
            var world = (EmptyWorld)(object)accessor;
            world.Block = block;
            world.MaxCalls = maxCalls;
            try { gen.GrowTree(accessor, new BlockPos(5000, EmptyWorld.Ground, 5000, 0), new TreeGenParams { size = sizes[i], skipForestFloor = true }, new NormalRandom(i + 1)); }
            catch (NullReferenceException) { throw new TooMuch(); }
            heights.Add(world.Height);
            crowns.Add(world.Crown);
            calls = Math.Max(calls, world.Calls);
        }
        return new(Median(heights), Median(crowns), calls);
    }

    private static float Median(List<int> values)
    {
        values.Sort();
        int n = values.Count;
        return (values[(n - 1) / 2] + values[n / 2]) / 2f;
    }

    /// <summary>Air everywhere; remembers how far the blocks set in it reach.</summary>
    public class EmptyWorld : DispatchProxy
    {
        public const int Ground = 100;
        public System.Func<int, Block> Block;
        public int MaxCalls, Calls;
        private int top = Ground, minX = int.MaxValue, maxX = int.MinValue, minZ = int.MaxValue, maxZ = int.MinValue;

        public int Height => top - Ground;
        public int Crown => Calls == 0 ? 0 : Math.Max(maxX - minX, maxZ - minZ) + 1;

        protected override object Invoke(MethodInfo method, object[] args)
        {
            switch (method.Name)
            {
                case "get_MapSizeX": case "get_MapSizeY": case "get_MapSizeZ": return 10000;
                case "GetBlock": return Block(args.Length == 1 && args[0] is int id ? id : 0);
                case "GetBlockOnSide": return Block(0);
                case "SetBlock":
                    if (++Calls > MaxCalls) throw new TooMuch();
                    if (args[1] is not BlockPos p) return null;
                    top = Math.Max(top, p.Y);
                    minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
                    minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z);
                    return null;
            }
            return method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
        }
    }
}
