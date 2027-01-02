using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.ServerMods.NoObf;

namespace RealisticTreeHeights;

/// <summary>
/// Gives a tree from another mod the height and crown of its real species. Every mod builds its trees differently, so no
/// factor can be known beforehand: a few trees are grown in memory (<see cref="TestGrowth"/>) and the factors adjusted
/// until the median tree has the right size. That also holds when the mod changes its trees.
/// </summary>
public static class SpeciesFit
{
    /// <summary>A tree that sets more blocks than this (many on top of each other) would hold up worldgen.</summary>
    private const int MaxCalls = 60000;
    private const int Rounds = 6;
    private const int Trees = 15;

    /// <param name="Height">Median in blocks as fitted.</param>
    /// <param name="Fitted">False if the tree was left as its mod made it, because making it bigger costs too much.</param>
    public readonly record struct Result(float HeightFactor, float CrownFactor, float Height, float Crown, bool Fitted);

    /// <summary>
    /// The smallest and largest size worldgen gives a tree. The game adds SuitabilitySizeBonus, less for trees with a high
    /// spawn weight that stand in their best climate: taken here as halfway. Within 6% of the game's own sizes for the
    /// 70 trees of Wildcraft: Trees and Shrubs. A tree that isn't in worldgen gets what a planted sapling gives.
    /// </summary>
    public static (float min, float max) Sizes(IEnumerable<TreeVariant> worldgen, AssetLocation generator)
    {
        var v = worldgen.FirstOrDefault(t => t?.Generator != null && t.Generator.Equals(generator));
        if (v == null) return (0.6f, 1.1f);
        float bonus = Math.Max(0f, v.SuitabilitySizeBonus * (1f - 0.5f * v.Weight / 70f));
        return (v.MinSize + bonus, v.MaxSize + bonus);
    }

    /// <summary>Evenly spread sizes, the largest included.</summary>
    private static float[] Spread((float min, float max) sizes, int n) =>
        Enumerable.Range(0, n).Select(i => sizes.min + (sizes.max - sizes.min) * i / (n - 1)).ToArray();

    /// <summary>The median tree as it is now, or null if it can't be grown.</summary>
    public static TestGrowth.Result? Measure(TreeGenConfig cfg, (float min, float max) sizes, System.Func<int, Block> block)
    {
        try { return TestGrowth.Measure(cfg, Spread(sizes, Trees), block, MaxCalls); }
        catch (TestGrowth.TooMuch) { return null; }
    }

    /// <summary>
    /// Finds the factors and leaves the config changed by them. A fixed factor (the player's own) is used as it is.
    /// </summary>
    /// <param name="apply">Divides the widthloss of trunks by the first factor and of branches by the second.</param>
    public static Result Fit(TreeGenConfig cfg, float height, float crown, float? fixedHeight, float? fixedCrown, (float min, float max) sizes, System.Func<int, Block> block, Action<float, float> apply)
    {
        var own = new Losses(cfg);
        var spread = Spread(sizes, Trees);
        TestGrowth.Result? Grow(float h, float c)
        {
            own.Restore();
            apply(h, c);
            try { return TestGrowth.Measure(cfg, spread, block, MaxCalls); }
            catch (TestGrowth.TooMuch) { return null; }
        }

        float h = fixedHeight ?? 1f, c = fixedCrown ?? 1f;
        float maxCrown = 4f;
        Result? best = null;
        double bestMiss = double.MaxValue;
        for (int round = 0, tries = 0; round < Rounds && tries < 14; tries++)
        {
            var m = Grow(h, c);
            if (m is not { Height: > 0, Crown: > 0 } now)
            {
                if (m != null) break; // grows nothing at all
                // Too many blocks: shorter branches, or else a lower tree.
                if (fixedCrown == null && c > 0.3f) { maxCrown = c * 0.8f; c *= 0.7f; }
                else if (fixedHeight == null) h *= 0.7f;
                else break;
                continue;
            }
            round++;
            double missH = fixedHeight != null ? 0 : Math.Abs(Math.Log(now.Height / height));
            double missC = fixedCrown != null ? 0 : Math.Abs(Math.Log(now.Crown / crown));
            // Height counts most: crowns come in steps of a block and depend on few branches.
            if (missH * 2 + missC < bestMiss)
            {
                bestMiss = missH * 2 + missC;
                best = new Result(h, c, now.Height, now.Crown, true);
            }
            if (missH < 0.04 && missC < 0.08) break;
            if (fixedHeight == null) h = GameMath.Clamp(h * GameMath.Clamp(height / now.Height, 0.3f, 4f), 0.1f, 20f);
            if (fixedCrown == null) c = Math.Min(maxCrown, GameMath.Clamp(c * GameMath.Clamp(crown / now.Crown, 0.5f, 2f), 0.3f, 4f));
        }

        own.Restore();
        if (best is not { } found) return new Result(1f, 1f, 0, 0, false);
        apply(found.HeightFactor, found.CrownFactor);
        return found;
    }

    /// <summary>The values the factors change, to start afresh from the mod's own tree each time.</summary>
    private sealed class Losses
    {
        private readonly (TreeGenBranch part, float loss, NatFloat random, float curve)[] parts;

        public Losses(TreeGenConfig cfg) =>
            parts = cfg.trunks.Concat(cfg.branches ?? Array.Empty<TreeGenBranch>()).Select(b => (b, b.widthloss, b.randomWidthLoss, b.widthlossCurve)).ToArray();

        public void Restore()
        {
            foreach (var (part, loss, random, curve) in parts) (part.widthloss, part.randomWidthLoss, part.widthlossCurve) = (loss, random, curve);
        }
    }
}
