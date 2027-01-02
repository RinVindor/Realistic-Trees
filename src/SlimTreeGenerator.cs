using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;
using Vintagestory.ServerMods.NoObf;

namespace RealisticTreeHeights;

/// <summary>
/// Grows a tree of the game's own generator with slim branches (<see cref="BlockTreeBranch"/>). It takes the same steps
/// as TreeGen.growBranch, with the same config and the same random numbers, so height, crown and the places of the limbs
/// stay what they were. But it keeps the path of every limb, and builds a few main limbs from branch blocks. The
/// other limbs are leaves. Trunks stay logs, and the leaves stay where they were.
/// </summary>
public class SlimTreeGenerator : ITreeGenerator
{
    private const float LogWidth = 0.3f; // from this width on TreeGenBranch.getBlockId gives logs

    private const float StemFrom = 2f; // blocks a trunk of several spreads before it is a limb

    private const int JoinHeight = 3; // block above the ground up to which trunks that stand apart are joined

    private readonly TreeGenConfig config;
    private readonly TreeGenBlocks blocks; // the config's, without resin logs: those need the original's own state
    private readonly ForestFloorSystem forestFloor;
    private readonly int[] branchIds;
    private readonly bool forks; // whether the main limbs fork
    private readonly float[] trunkAboveSize; // per trunk: smaller trees grow without it

    /// <summary>The game's generator this one stands in for.</summary>
    public ITreeGenerator Original { get; }

    /// <summary>Trees with half as many main limbs as the others, and no forks. The user chose these by eye.</summary>
    public static readonly HashSet<string> MainLimbsOnly = new() { "game:bristleconepine", "game:kapok", "game:largekapok", "game:oldkapok" };

    private static readonly FieldInfo ifAboveSize = AccessTools.Field(typeof(TreeGenBranch), "IfAboveSize"); // since 1.23.0-rc.1; not in 1.22
    private static readonly MethodInfo clone = AccessTools.Method(typeof(object), "MemberwiseClone");

    /// <summary>Null if it isn't the game's generator, or a tree without limbs (cypress) or a shrub.</summary>
    /// <param name="branchIds">The slim branch blocks of the tree's wood (<see cref="BlockTreeBranch.Ids"/>).</param>
    /// <param name="forks">False for half as many main limbs, without forks (<see cref="MainLimbsOnly"/>).</param>
    public static SlimTreeGenerator TryCreate(ITreeGenerator original, TreeGenConfig cfg, int[] branchIds, bool forks = true)
    {
        if (original is not TreeGen || branchIds == null || !HasLimbs(cfg)) return null;
        return new SlimTreeGenerator(original, cfg, branchIds, forks);
    }

    /// <summary>Whether a tree has limbs to replace: not a shrub, and not only a trunk.</summary>
    public static bool HasLimbs(TreeGenConfig cfg) =>
        cfg?.treeBlocks != null && cfg.trunks?.Length > 0 && cfg.branches?.Length > 0 && cfg.sizeMultiplier >= 0.5f && cfg.treeBlocks.logBlockId > 0;

    private SlimTreeGenerator(ITreeGenerator original, TreeGenConfig cfg, int[] branchIds, bool forks)
    {
        this.forks = forks;
        Original = original;
        config = cfg;
        this.branchIds = branchIds;
        blocks = (TreeGenBlocks)clone.Invoke(cfg.treeBlocks, null);
        blocks.otherLogBlockCode = null;
        forestFloor = OwnTreeGenerator.ForestFloorOf(original);
        trunkAboveSize = Array.ConvertAll(cfg.trunks, t => ifAboveSize?.GetValue(t) is float above ? above : 0f);
    }

    /// <summary>The game's generator behind a slim one, or the generator itself.</summary>
    public static ITreeGenerator Unwrap(ITreeGenerator gen) => gen is SlimTreeGenerator s ? s.Original : gen;

    /// <summary>One limb, or the top of a trunk where it gets thinner than a log.</summary>
    private sealed class Limb
    {
        /// <summary>0 for the top of a trunk, 1 for a limb of a trunk, 2 for a fork of that, and so on.</summary>
        public int Depth;
        public readonly List<Limb> Children = new();
        /// <summary>The step of the parent it leaves from.</summary>
        public int From;
        /// <summary>Where it leaves its parent, then every step. Relative to the tree's base.</summary>
        public readonly List<Vec3d> Path = new();
        /// <summary>For each step after the first point: whether the game would place a log or branchy leaves there.</summary>
        public readonly List<bool> Wood = new();
        /// <summary>One of several trunks that has spread away from the foot (acacia): a heavy limb.</summary>
        public bool Stem;
    }

    /// <summary>One tree while it grows. Worldgen runs on several threads, so nothing of it is kept in the generator.</summary>
    private sealed class Growing
    {
        public IBlockAccessor Ba;
        public BlockPos Pos, At;
        public IRandom Rand;
        public int SubType, LeavesId, BranchyId;
        public readonly Dictionary<(int x, int y, int z), int> Placed = new(); // what the game would have placed so far
        public readonly Dictionary<(int x, int y, int z), int> Trunk = new();
        public readonly List<(int x, int y, int z)> Leaves = new();
        public readonly List<Limb> Limbs = new();
    }

    public void GrowTree(IBlockAccessor ba, BlockPos pos, TreeGenParams treeGenParams, IRandom rand)
    {
        var g = new Growing { Ba = ba, Pos = pos, At = new BlockPos(pos.dimension), Rand = rand, SubType = rand.NextInt(8) };
        g.LeavesId = blocks.GetLeaves(0, g.SubType);
        g.BranchyId = blocks.GetLeaves(LogWidth, g.SubType); // with this tree's number, so the axe takes them
        float size = treeGenParams.size * config.sizeMultiplier + config.sizeVar.nextFloat(1f, rand);
        pos.Up(config.yOffset);
        var first = config.trunks[0];
        float dieAt = Math.Max(0f, first.dieAt.nextFloat(1f, rand)), loss = first.WidthLoss(rand);
        for (int i = 0; i < config.trunks.Length; i++)
        {
            var trunk = config.trunks[i];
            if (size < trunkAboveSize[i]) continue;
            if (rand.NextDouble() > trunk.probability) continue;
            Grow(g, trunk, 0, trunk.dx, 0f, trunk.dz, trunk.angleVert.nextFloat(1f, rand), trunk.angleHori.nextFloat(1f, rand),
                size * trunk.widthMultiplier, dieAt, loss, config.trunks.Length > 1);
        }
        if (config.trunks.Length > 1) JoinTrunks(g);
        Place(g, treeGenParams);
    }

    /// <summary>
    /// Fills the gap between trunks that stand apart (black willow), up to the third block. Without slim branches their
    /// limbs join them, but an axe never goes from a branch to a log, so the other trunk would stay up as a bare pole.
    /// </summary>
    private void JoinTrunks(Growing g)
    {
        // Each trunk that still stands apart at the third block, as the cells it has there.
        var parts = new List<List<(int x, int y, int z)>>();
        var seen = new HashSet<(int x, int y, int z)>();
        foreach (var start in new List<(int x, int y, int z)>(g.Trunk.Keys))
        {
            if (start.y != JoinHeight || !seen.Add(start)) continue;
            var part = new List<(int x, int y, int z)>();
            var open = new Queue<(int x, int y, int z)>();
            open.Enqueue(start);
            while (open.Count > 0)
            {
                var c = open.Dequeue();
                if (c.y == JoinHeight) part.Add(c);
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                        for (int z = -1; z <= 1; z++)
                        {
                            var next = (c.x + x, c.y + y, c.z + z);
                            if (c.y + y >= JoinHeight && g.Trunk.ContainsKey(next) && seen.Add(next)) open.Enqueue(next);
                        }
            }
            parts.Add(part);
        }
        for (int i = 1; i < parts.Count; i++)
        {
            (int x, int y, int z) a = default, b = default;
            int best = int.MaxValue;
            for (int j = 0; j < i; j++)
                foreach (var from in parts[j])
                    foreach (var to in parts[i])
                    {
                        int d = (from.x - to.x) * (from.x - to.x) + (from.z - to.z) * (from.z - to.z);
                        if (d < best) { best = d; a = from; b = to; }
                    }
            int steps = Math.Max(Math.Abs(a.x - b.x), Math.Abs(a.z - b.z));
            for (int s = 1; s < steps; s++)
                for (int y = 1; y <= JoinHeight; y++)
                {
                    var cell = ((int)Math.Round(a.x + (b.x - a.x) * (double)s / steps), y, (int)Math.Round(a.z + (b.z - a.z) * (double)s / steps));
                    if (!g.Trunk.ContainsKey(cell) && Resume(g, cell, g.Trunk[a], false) == PlaceResumeState.CanPlace) g.Placed[cell] = g.Trunk[cell] = g.Trunk[a];
                }
        }
    }

    // TreeGen.growBranch, step for step.
    private void Grow(Growing g, TreeGenBranch branch, int depth, float dx, float dy, float dz, float vert, float hori, float width, float dieAt, float trunkLoss, bool wideTrunk, Limb parent = null)
    {
        if (depth > 30) return;
        var rand = g.Rand;
        float loss = depth == 0 ? trunkLoss : branch.WidthLoss(rand);
        float spacing = branch.branchSpacing.nextFloat(1f, rand), start = branch.branchStart.nextFloat(1f, rand);
        float quantity = branch.branchQuantity.nextFloat(1f, rand), multiplier = branch.branchWidthMultiplier.nextFloat(1f, rand);
        float lastBranch = 0f, length = width / loss, perStep = 1f / (width / loss);
        var limb = new Limb { Depth = depth, From = parent == null ? 0 : parent.Path.Count - 1 };
        limb.Path.Add(new Vec3d(dx, dy, dz));
        g.Limbs.Add(limb);
        parent?.Children.Add(limb);
        float footX = dx, footZ = dz;

        for (int step = 1; width > 0f && step <= 5000; step++)
        {
            width -= loss;
            if (branch.widthlossCurve + width / 20f < 1f) loss *= branch.widthlossCurve + width / 20f;
            float sequence = perStep * (step - 1);
            if (width < dieAt) break;
            float v = branch.angleVertEvolve.nextFloat(vert, sequence), h = branch.angleHoriEvolve.nextFloat(hori, sequence);
            float sinV = GameMath.FastSin(v), cosH = GameMath.FastCos(h), sinH = GameMath.FastSin(h);
            float trunkOffsetX = Math.Max(-0.5f, Math.Min(0.5f, 0.7f * sinV * cosH)), trunkOffsetZ = Math.Max(-0.5f, Math.Min(0.5f, 0.7f * sinV * sinH));
            float drag = branch.gravityDrag * (float)Math.Sqrt(dx * dx + dz * dz);
            dx += sinV * cosH / Math.Max(1f, Math.Abs(drag));
            dy += Math.Min(1f, Math.Max(-1f, GameMath.FastCos(v) - drag));
            dz += sinV * sinH / Math.Max(1f, Math.Abs(drag));

            int id = branch.getBlockId(rand, width, blocks, (TreeGen)Original, g.SubType);
            if (id == 0) break;
            var cell = ((int)Math.Floor(dx), (int)Math.Floor(dy), (int)Math.Floor(dz));
            var state = Resume(g, cell, id, wideTrunk);
            if (state == PlaceResumeState.Stop) return;
            bool log = width >= LogWidth && !branch.NoLogs, wood = log || id != g.LeavesId;
            if (depth == 0 && wideTrunk && log && (dx - footX) * (dx - footX) + (dz - footZ) * (dz - footZ) > StemFrom * StemFrom) limb.Stem = true;
            if (depth == 0 && log && !limb.Stem)
            {
                if (state == PlaceResumeState.CanPlace) { g.Placed[cell] = id; g.Trunk[cell] = id; }
                limb.Path.Clear(); // the limb starts at the last log
                limb.Path.Add(new Vec3d(dx, dy, dz));
            }
            else
            {
                if (state == PlaceResumeState.CanPlace) { g.Placed[cell] = id; if (!wood) g.Leaves.Add(cell); }
                limb.Path.Add(new Vec3d(dx, dy, dz));
                limb.Wood.Add(wood);
            }

            float far = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz) / length;
            if (far < start || !(far > lastBranch + spacing * (1f - far))) continue;
            spacing = branch.branchSpacing.nextFloat(1f, rand);
            lastBranch = far;
            float count = branch.branchQuantityEvolve != EvolvingNatFloat.NoValueSet ? branch.branchQuantityEvolve.nextFloat(quantity, sequence) : branch.branchQuantity.nextFloat(1f, rand);
            if (rand.NextDouble() < count % 1.0) count++;
            width = Fork(g, limb, (int)count, branch, depth + 1, width, multiplier, sequence, h, dx + trunkOffsetX, dy, dz + trunkOffsetZ, trunkLoss);
        }
    }

    // TreeGen.GrowBranchesHere, step for step.
    private float Fork(Growing g, Limb parent, int count, TreeGenBranch branch, int depth, float width, float multiplier, float sequence, float hori, float dx, float dy, float dz, float trunkLoss)
    {
        var rand = g.Rand;
        float last = 0f, minApart = Math.Min((float)Math.PI / 5f, branch.branchHorizontalAngle.var / 5f);
        bool first = true;
        var child = config.branches[Math.Min(depth, config.branches.Length) - 1];
        while (count-- > 0)
        {
            width *= branch.branchWidthLossMul;
            float angle = hori + branch.branchHorizontalAngle.nextFloat(1f, rand);
            for (int tries = 10; !first && Math.Abs(angle - last) < minApart && tries > 0; tries--)
            {
                float other = hori + branch.branchHorizontalAngle.nextFloat(1f, rand);
                if (Math.Abs(angle - last) < Math.Abs(other - last)) angle = other;
            }
            float childWidth = branch.branchWidthMultiplierEvolve != EvolvingNatFloat.NoValueSet
                ? width * branch.branchWidthMultiplierEvolve.nextFloat(multiplier, sequence)
                : branch.branchWidthMultiplier.nextFloat(width, rand);
            Grow(g, child, depth, dx, dy, dz, branch.branchVerticalAngle.nextFloat(1f, rand), angle, childWidth, Math.Max(0f, branch.dieAt.nextFloat(1f, rand)), trunkLoss, false, parent);
            first = false;
            last = hori + angle;
        }
        return width;
    }

    private enum PlaceResumeState { CannotPlace, CanPlace, Stop }

    // TreeGen.getPlaceResumeState, with the tree's own blocks looked up in what it would have placed so far.
    private PlaceResumeState Resume(Growing g, (int x, int y, int z) cell, int wantedId, bool wideTrunk)
    {
        var p = g.At.Set(g.Pos.X + cell.x, g.Pos.Y + cell.y, g.Pos.Z + cell.z);
        if (p.X < 0 || p.Y < 0 || p.Z < 0 || p.X >= g.Ba.MapSizeX || p.Y >= g.Ba.MapSizeY || p.Z >= g.Ba.MapSizeZ) return PlaceResumeState.Stop;
        if (!g.Placed.TryGetValue(cell, out int id)) id = g.Ba.GetBlockId(p);
        if (id == -1) return PlaceResumeState.CannotPlace;
        if (id == 0) return PlaceResumeState.CanPlace;
        Block there = g.Ba.GetBlock(id), wanted = g.Ba.GetBlock(wantedId);
        if ((there.Fertility == 0 || wanted.BlockMaterial != EnumBlockMaterial.Wood) && there.BlockMaterial != EnumBlockMaterial.Leaves
            && there.Replaceable < 6000 && !wideTrunk && !config.treeBlocks.blockIds.Contains(id)) return PlaceResumeState.Stop;
        return wanted.Replaceable <= there.Replaceable ? PlaceResumeState.CanPlace : PlaceResumeState.CannotPlace;
    }

    /// <summary>Builds the limbs and places the tree: trunk, leaves, then branches from the trunk outwards.</summary>
    private void Place(Growing g, TreeGenParams p)
    {
        // A leaning trunk's first log can be one lower than a straight one's.
        var foot = new Dictionary<(int x, int z), int>();
        foreach (var (c, id) in g.Trunk) if (c.y is 0 or 1) foot[(g.Pos.X + c.x, g.Pos.Z + c.z)] = id;
        var depths = TrunkFoot.Depths(g.Ba, g.Pos.dimension, g.Pos.Y + 1, foot.Keys);
        if (depths == null) return; // half over a cliff
        var limbs = new SlimLimbs(1f);
        limbs.AddTrunk(g.Trunk.Keys);
        var branchy = AddLimbs(g, limbs);

        short[] outline = OwnTreeGenerator.StartForestFloor(p.skipForestFloor ? null : forestFloor);
        double resin = blocks.otherLogBlockId > 0 ? p.otherBlockChance * blocks.otherLogChance : 0;
        foreach (var (cell, id) in g.Trunk)
        {
            var at = g.At.Set(g.Pos.X + cell.x, g.Pos.Y + cell.y, g.Pos.Z + cell.z);
            bool other = id == blocks.logBlockId && resin > 0 && g.Rand.NextDouble() < resin;
            g.Ba.SetBlock(other ? blocks.otherLogBlockId : id, at);
            TreeGrowths.Moss(g.Ba, at, config.treeBlocks, p, g.Rand);
            TreeGrowths.Vines(g.Ba, at, config.treeBlocks, p.vinesGrowthChance, g.Rand);
            if (outline != null) OwnTreeGenerator.MarkOutline(outline, cell.x, cell.z);
        }
        TrunkFoot.Place(g.Ba, g.Pos.dimension, g.Pos.Y + 1, depths, c => foot[c]);
        limbs.Place((cell, kind) =>
        {
            if (cell.x == 0 && cell.y == 0 && cell.z == 0) return false; // the ground the tree stands on
            var at = g.At.Set(g.Pos.X + cell.x, g.Pos.Y + cell.y, g.Pos.Z + cell.z);
            if (at.Y <= 0 || at.Y >= g.Ba.MapSizeY || !OwnTreeGenerator.CanPlaceBranch(g.Ba, at)) return false;
            g.Ba.SetBlock(branchIds[kind], at);
            if (outline != null) OwnTreeGenerator.MarkOutline(outline, cell.x, cell.z);
            return true;
        });
        foreach (var cell in g.Leaves)
        {
            if (limbs.Has(cell)) continue;
            if (depths.TryGetValue((g.Pos.X + cell.x, g.Pos.Z + cell.z), out int depth) && cell.y <= 0 && cell.y > -depth) continue; // the trunk's foot
            var at = g.At.Set(g.Pos.X + cell.x, g.Pos.Y + cell.y, g.Pos.Z + cell.z);
            if (at.Y <= 0 || at.Y >= g.Ba.MapSizeY) continue;
            g.Ba.SetBlock(branchy.Contains(cell) ? g.BranchyId : g.LeavesId, at);
            TreeGrowths.Vines(g.Ba, at, config.treeBlocks, p.vinesGrowthChance, g.Rand);
            if (outline != null) OwnTreeGenerator.MarkOutline(outline, cell.x, cell.z);
        }
        HangVines(g, branchy, p.vinesGrowthChance);
        OwnTreeGenerator.FinishForestFloor(outline == null ? null : forestFloor, g.Ba, config, g.Pos, g.Rand, p.treesInChunkGenerated);
    }

    /// <summary>
    /// Vines for the limbs: they grow on the game's logs and branchy leaves, but can't hold on to the slim branches and
    /// plain leaves that stand in for those. So plain leaves get the strands that those blocks would have had.
    /// </summary>
    private void HangVines(Growing g, HashSet<(int x, int y, int z)> branchy, float chance)
    {
        if (!(chance > 0f) || config.treeBlocks.vinesBlock == null) return;
        var replaced = new HashSet<(int x, int y, int z)>();
        foreach (var limb in g.Limbs)
            for (int i = 1; i <= limb.Wood.Count; i++)
            {
                var cell = CellOf(limb.Path[i]);
                if (limb.Wood[i - 1] && !g.Trunk.ContainsKey(cell) && !branchy.Contains(cell)) replaced.Add(cell);
            }
        var leaves = new List<BlockPos>();
        var seen = new HashSet<(int x, int y, int z)>();
        foreach (var cell in g.Leaves)
        {
            if (branchy.Contains(cell) || !seen.Add(cell)) continue;
            var at = new BlockPos(g.Pos.X + cell.x, g.Pos.Y + cell.y, g.Pos.Z + cell.z, g.Pos.dimension);
            if (g.Ba.GetBlockId(at) == g.LeavesId && g.Ba.GetBlockId(at.DownCopy()) == 0) leaves.Add(at);
        }
        if (leaves.Count == 0) return;
        // The game tries one side of a block, and grows nothing if that side is taken.
        int open = 0;
        foreach (var (x, y, z) in replaced)
            foreach (var face in BlockFacing.HORIZONTALS)
                if (g.Ba.GetBlockId(g.At.Set(g.Pos.X + x + face.Normali.X, g.Pos.Y + y, g.Pos.Z + z + face.Normali.Z)) == 0) open++;
        float share = open / 4f / leaves.Count;
        foreach (var at in leaves) TreeGrowths.VinesUnderLeaves(g.Ba, at, config.treeBlocks, chance, share, g.Rand);
    }

    private const double ShortestLimb = 3; // blocks; a shorter one is a twig
    private const double MaxDroop = 3; // blocks the wood of a limb may come down from its highest point
    private const double WoodShare = 0.75; // of a limb's length; the rest is leaves

    /// <summary>
    /// Builds a few heavy limbs like the oak's from branch blocks: main limbs spread up and around the trunk, with up to two
    /// forks each. All other limbs, and the ends of these, are leaves, with branchy leaves where the game has logs or
    /// branchy leaves. Adds those to the tree's leaves, and returns the branchy ones.
    /// </summary>
    private HashSet<(int x, int y, int z)> AddLimbs(Growing g, SlimLimbs limbs)
    {
        foreach (var limb in g.Limbs) if (limb.Depth == 0) EndBeforeItHangs(g, limb);
        var length = new Dictionary<Limb, double>();
        double top = 0;
        foreach (var limb in g.Limbs)
        {
            double d = 0;
            for (int i = 1; i < limb.Path.Count; i++) d += limb.Path[i].DistanceTo(limb.Path[i - 1]);
            length[limb] = d;
            foreach (var q in limb.Path) top = Math.Max(top, q.Y);
        }
        float scale = GameMath.Clamp((float)top / 20f, 0.5f, 1f); // limbs of a small tree are thinner, as the oak's

        var wood = new Dictionary<Limb, int>(); // steps built from branch blocks
        void Build(Limb limb, int thick, int thin)
        {
            int steps = limb.Wood.Count;
            wood[limb] = limb.Stem ? steps : (int)Math.Ceiling(steps * WoodShare);
            double high = limb.Path[0].Y;
            for (int i = 1; i <= wood[limb]; i++) // one that droops is leaves from where it hangs down
            {
                high = Math.Max(high, limb.Path[i].Y);
                if (!limb.Stem && limb.Path[i].Y < high - MaxDroop) wood[limb] = Math.Max(1, i - 1);
            }
            limbs.Add(limb.Path.GetRange(0, wood[limb] + 1), Math.Max(6, (int)(thick * scale)), limb.Stem ? thin : Math.Max(4, (int)Math.Round(thin * Math.Max(scale, 0.8f))));
        }
        foreach (var limb in g.Limbs)
            if (limb.Depth == 0 && limb.Wood.Count > 0) Build(limb, 12, limb.Stem ? 8 : 6);
        var main = MainLimbs(g, length);
        foreach (var limb in main) Build(limb, length[limb] >= 6 ? 12 : 10, 6);
        if (forks)
            foreach (var limb in main)
                foreach (var fork in Forks(limb, wood[limb], length)) Build(fork, 8, length[fork] >= 5 ? 6 : 4);

        var branchy = new HashSet<(int x, int y, int z)>();
        bool Joins((int x, int y, int z) c) => limbs.Has(c) || branchy.Contains(c);
        foreach (var limb in g.Limbs) // a limb comes before its forks
        {
            wood.TryGetValue(limb, out int built);
            for (int i = built + 1; i <= limb.Wood.Count; i++)
            {
                if (!limb.Wood[i - 1]) continue; // already among the leaves
                var cell = CellOf(limb.Path[i]);
                // Not where something else stood in the way while it grew.
                if (g.Trunk.ContainsKey(cell) || !g.Placed.ContainsKey(cell) || Joins(cell)) continue;
                g.Leaves.Add(cell);
                // Branchy leaves are solid, so there are none in the room a player needs above a limb. And none that no others
                // join to the tree: the axe never goes from plain leaves back to branchy ones, so they would stay in the air.
                if (limbs.Has((cell.x, cell.y - 1, cell.z)) || limbs.Has((cell.x, cell.y - 2, cell.z))) continue;
                if (Joins(CellOf(limb.Path[i - 1])) || Beside(cell, Joins)) branchy.Add(cell);
            }
        }
        return branchy;
    }

    /// <summary>
    /// Some of the game's trunks (old English oak) bend over in a full arch. At real size their ends come down ten blocks
    /// or more, bare, and look like trunks hanging in the air. So such a trunk ends where it starts to come down, or at
    /// its last limb, in a clump of leaves.
    /// </summary>
    private void EndBeforeItHangs(Growing g, Limb limb)
    {
        int highest = 0, last = 0;
        for (int i = 1; i < limb.Path.Count; i++) if (limb.Path[i].Y > limb.Path[highest].Y) highest = i;
        foreach (var child in limb.Children) last = Math.Max(last, child.From);
        int end = highest;
        while (end < limb.Path.Count && limb.Path[end].Y > limb.Path[highest].Y - 1) end++;
        end = Math.Max(end, last);
        if (end >= limb.Path.Count - 1) return;

        var gone = new HashSet<(int x, int y, int z)>();
        for (int i = end + 1; i < limb.Path.Count; i++) gone.Add(CellOf(limb.Path[i]));
        g.Leaves.RemoveAll(gone.Contains);
        foreach (var cell in gone) if (!g.Trunk.ContainsKey(cell)) g.Placed.Remove(cell);
        limb.Path.RemoveRange(end + 1, limb.Path.Count - end - 1);
        limb.Wood.RemoveRange(end, limb.Wood.Count - end);
        Clump(g, limb.Path[end], 2.6);
        if (end - last >= 4) Clump(g, limb.Path[(end + last) / 2], 2.1);
    }

    /// <summary>A flattened ball of leaves, a little ragged, where there is room.</summary>
    private void Clump(Growing g, Vec3d middle, double radius)
    {
        var (mx, my, mz) = CellOf(middle);
        int r = (int)radius;
        for (int x = -r; x <= r; x++)
            for (int y = -r; y <= r; y++)
                for (int z = -r; z <= r; z++)
                {
                    double far = (x * x + z * z + y * y * 2) / (radius * radius);
                    if (far > 1 || g.Rand.NextDouble() < far * 0.4) continue;
                    var cell = (mx + x, my + y, mz + z);
                    if (g.Placed.ContainsKey(cell) || Resume(g, cell, g.LeavesId, false) != PlaceResumeState.CanPlace) continue;
                    g.Placed[cell] = g.LeavesId;
                    g.Leaves.Add(cell);
                }
    }

    private static (int x, int y, int z) CellOf(Vec3d p) => ((int)Math.Floor(p.X), (int)Math.Floor(p.Y), (int)Math.Floor(p.Z));

    private static bool Beside((int x, int y, int z) c, System.Func<(int x, int y, int z), bool> test)
    {
        for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
                for (int z = -1; z <= 1; z++)
                    if (test((c.x + x, c.y + y, c.z + z))) return true;
        return false;
    }

    /// <summary>The longest limbs of the trunk, spread over its height and all sides: about one per 2.5 blocks of crown, 5 to 14, or half of that without forks.</summary>
    private List<Limb> MainLimbs(Growing g, Dictionary<Limb, double> length)
    {
        var all = g.Limbs.FindAll(l => l.Depth == 1 && length[l] >= ShortestLimb);
        var main = new List<Limb>();
        if (all.Count == 0) return main;
        double low = double.MaxValue, high = double.MinValue;
        foreach (var l in all) { low = Math.Min(low, l.Path[0].Y); high = Math.Max(high, l.Path[0].Y); }
        int count = GameMath.Clamp((int)Math.Round((high - low) / 2.5) + 2, 5, 14);
        if (!forks) count = (count + 1) / 2;
        double band = Math.Max(1.5, (high - low + 1) / count);
        var open = all.ConvertAll(l =>
        {
            Vec3d from = l.Path[0], middle = l.Path[l.Path.Count / 2];
            return (limb: l, from, band: (int)((from.Y - low) / band), side: Math.Atan2(middle.Z - from.Z, middle.X - from.X));
        });
        var inBand = new Dictionary<int, int>();
        while (main.Count < count && open.Count > 0)
        {
            var best = open[0];
            double most = -1;
            foreach (var o in open)
            {
                double score = length[o.limb] / (1 + 2 * inBand.GetValueOrDefault(o.band));
                if (score > most) { most = score; best = o; }
            }
            main.Add(best.limb);
            inBand[best.band] = inBand.GetValueOrDefault(best.band) + 1;
            // No second one right beside it.
            open.RemoveAll(o => o.limb == best.limb || Math.Abs(o.from.Y - best.from.Y) < 4 && o.from.HorizontalSquareDistanceTo(best.from.X, best.from.Z) < 16
                && Math.Abs(Math.IEEERemainder(o.side - best.side, 2 * Math.PI)) < 0.8);
        }
        return main;
    }

    /// <summary>The two longest forks of a limb that leave it where it is wood, not side by side.</summary>
    private static List<Limb> Forks(Limb limb, int wood, Dictionary<Limb, double> length)
    {
        var chosen = new List<Limb>();
        for (int n = 0; n < 2; n++)
        {
            Limb best = null;
            foreach (var f in limb.Children)
                if (f.From >= 1 && f.From <= wood && length[f] >= ShortestLimb && (best == null || length[f] > length[best])
                    && !chosen.Exists(c => Math.Abs(c.From - f.From) < 2)) best = f;
            if (best == null) break;
            chosen.Add(best);
        }
        return chosen;
    }
}
