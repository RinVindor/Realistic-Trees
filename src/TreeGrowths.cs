using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.ServerMods.NoObf;

namespace RealisticTreeHeights;

/// <summary>
/// What grows on a tree, as in TreeGen.PlaceBlocks: the blocks come from the tree's treegen file, and the chance from
/// the climate where worldgen plants it (0 for saplings and /wgen tree, as in the game).
/// </summary>
internal static class TreeGrowths
{
    /// <summary>Share of the game's chance that a leaf of the mod's own trees gets a strand under it: a crown has so many that the full chance gives twice the game's vines.</summary>
    public const float UnderLeaves = 0.5f;

    /// <summary>Moss on the sides of a log, most of it on the side away from the sun.</summary>
    public static void Moss(IBlockAccessor ba, BlockPos at, TreeGenBlocks blocks, TreeGenParams p, IRandom rand)
    {
        if (!(p.mossGrowthChance > 0f) || blocks.mossDecorBlock == null) return;
        double roll = rand.NextDouble();
        int side = p.hemisphere != EnumHemisphere.North ? 2 : 0;
        for (int i = 2; i >= 0 && !(roll > p.mossGrowthChance * i); i--)
        {
            var face = BlockFacing.HORIZONTALS[side % 4];
            if (!ba.GetBlock(at.AddCopy(face)).SideSolid[face.Opposite.Index]) ba.SetDecor(blocks.mossDecorBlock, at, face);
            side += rand.NextInt(4);
        }
    }

    /// <summary>Now and then a strand of vines beside a block of the tree. It holds on to logs and branchy leaves, not to plain leaves.</summary>
    public static void Vines(IBlockAccessor ba, BlockPos at, TreeGenBlocks blocks, float chance, IRandom rand)
    {
        if (!(chance > 0f) || !(rand.NextDouble() < chance) || blocks.vinesBlock == null) return;
        var face = BlockFacing.HORIZONTALS[rand.NextInt(4)];
        var q = at.AddCopy(face);
        float left = Length(chance, rand);
        while (ba.GetBlockId(q) == 0 && left-- > 0f)
        {
            var block = left <= 0f && blocks.vinesEndBlock != null ? blocks.vinesEndBlock : blocks.vinesBlock;
            block.TryPlaceBlockForWorldGen(ba, q, face, rand);
            q.Down();
        }
    }

    /// <summary>
    /// The same under a block of plain leaves. The game wouldn't place vines there, because plain leaves have no solid
    /// side, but it lets them hang: BlockVines.ShouldReceiveServerGameTicks keeps a strand whose top is right under leaves.
    /// </summary>
    /// <param name="share">How much of the chance a leaf gets; the length follows the full chance.</param>
    public static void VinesUnderLeaves(IBlockAccessor ba, BlockPos at, TreeGenBlocks blocks, float chance, float share, IRandom rand)
    {
        if (!(chance > 0f) || !(rand.NextDouble() < chance * share) || blocks.vinesBlock == null) return;
        var face = BlockFacing.HORIZONTALS[rand.NextInt(4)];
        var section = Facing(ba, blocks.vinesBlock, face);
        if (section == null) return;
        var end = blocks.vinesEndBlock == null ? section : Facing(ba, blocks.vinesEndBlock, face) ?? section;
        var q = at.DownCopy();
        float left = Length(chance, rand);
        while (ba.GetBlockId(q) == 0 && left-- > 0f)
        {
            ba.SetBlock((left <= 0f ? end : section).BlockId, q);
            q.Down();
        }
    }

    private static float Length(float chance, IRandom rand) => 1f + rand.NextInt(11) * (chance + 0.2f);

    private static Block Facing(IBlockAccessor ba, Block vine, BlockFacing face) => ba.GetBlock(vine.CodeWithParts(face.Code));
}
