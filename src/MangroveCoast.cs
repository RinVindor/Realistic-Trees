using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.ServerMods;

namespace RealisticTreeHeights;

/// <summary>
/// Plants mangroves along warm sea coasts in new terrain. The game's own tree pass can't: it only plants where the
/// ground is fertile, and the sea floor and shore are sand. Red mangroves stand in salt water up to
/// <see cref="MaxDepth"/> blocks deep and at its edge, black mangroves on the low ground behind them.
/// The coast alternates between groves and open stretches, and stays open where the game puts a sandy beach.
/// Fresh water in the tropics is left to the game's tree pass (see <see cref="NewTrees"/>).
/// Both stay out of chunk columns where another mod plants these trees itself (see <see cref="IsPlantedByOther"/>).
/// </summary>
public class MangroveCoast
{
    public const string Red = "game:redmangrove", Black = "game:blackmangrove";
    /// <summary>Yearly mean temperature (degrees C) below which no mangrove grows, and from which they grow to full size.</summary>
    public const int MinTemp = 19;
    private const int FullTemp = 25;
    private const int MaxDepth = 3, TriesPerChunk = 60, ChunkSize = 32;
    /// <summary>How far from salt water, in blocks, a black mangrove may stand, and how far above the water's surface.</summary>
    private static readonly int[] ShoreDistances = { 2, 5, 9 };
    private const int MaxRise = 2;

    /// <summary>
    /// The mark on a chunk column where Realistic World (mod id realisticrivers) picks the mangroves' spots and grows this
    /// mod's trees on them. That mod sets it before the Vegetation pass, and only where it does grow them: a version that
    /// doesn't never sets it, so one of the two mods always plants.
    /// </summary>
    public const string PlantedByOtherKey = "realisticrivers:mangroves";

    private static int markLogged;

    private static readonly FieldInfo modifiersField = AccessTools.Field(typeof(GenVegetationAndPatches), "patchMod");

    private readonly ICoreServerAPI sapi;
    private readonly System.Func<string, float> abundance;
    private readonly LCGRandom rnd = new();
    private IWorldGenBlockAccessor blocks;
    private NormalizedSimplexNoise groves;
    private int seed;
    private float forestation;
    private bool failed;

    public MangroveCoast(ICoreServerAPI api, System.Func<string, float> abundance)
    {
        sapi = api;
        this.abundance = abundance;
        markLogged = 0;
        api.Event.InitWorldGenerator(Init, "standard");
        api.Event.GetWorldgenBlockAccessor(p => blocks = p.GetBlockAccessor(true));
        api.Event.ChunkColumnGeneration(OnChunkColumn, EnumWorldGenPass.Vegetation, "standard");
    }

    private void Init()
    {
        // 1.23 split the world's seed in two; 1.22 has only Seed.
        var worldgenSeed = typeof(IWorldManagerAPI).GetProperty("SeedWorldgen");
        seed = worldgenSeed?.GetValue(sapi.WorldManager) as int? ?? sapi.WorldManager.Seed;
        groves = NormalizedSimplexNoise.FromDefaultOctaves(3, 1 / 90.0, 0.6, seed + 40961);
        forestation = sapi.WorldManager.SaveGame.WorldConfiguration.GetString("globalForestation").ToFloat();
    }

    private void OnChunkColumn(IChunkColumnGenerateRequest request)
    {
        if (failed || blocks == null || groves == null || !TerraGenConfig.GenerateVegetation || forestation <= -1f) return;
        try { Plant(request); }
        catch (Exception e)
        {
            failed = true;
            sapi.Logger.Error("[RealisticTreeHeights] Planting mangroves along the coast failed, no more are planted: {0}", e);
        }
    }

    private void Plant(IChunkColumnGenerateRequest request)
    {
        if (IsPlantedByOther(request.Chunks[0].MapChunk))
        {
            if (System.Threading.Interlocked.Exchange(ref markLogged, 1) == 0) sapi.Logger.Notification("[RealisticTreeHeights] Realistic World places the mangroves on its own land.");
            return;
        }

        int cx = request.ChunkX, cz = request.ChunkZ;
        var region = request.Chunks[0].MapChunk.MapRegion;
        // No sea near this chunk: nearly every chunk of most worlds ends here.
        if (!AnySea(sapi, region.OceanMap, cx, cz)) return;

        float red = abundance(Red), black = abundance(Black);
        sapi.World.TreeGenerators.TryGetValue(new AssetLocation(Red), out var redGen);
        sapi.World.TreeGenerators.TryGetValue(new AssetLocation(Black), out var blackGen);
        if (redGen is not MangroveGenerator || !(red > 0)) redGen = null;
        if (blackGen is not MangroveGenerator || !(black > 0)) blackGen = null;
        if (redGen == null && blackGen == null) return;

        var modifiers = modifiersField?.GetValue(sapi.ModLoader.GetModSystem<GenVegetationAndPatches>()) as IBlockPatchModifier[] ?? Array.Empty<IBlockPatchModifier>();
        bool structures = false; // a story location is near: ask about every spot
        foreach (var m in modifiers) structures |= m.PreventPlacementBroadlyAt(cx, cz);

        blocks.BeginColumn();
        rnd.SetWorldSeed(seed + 40961);
        rnd.InitPositionSeed(cx, cz);
        int sea = TerraGenConfig.seaLevel - 1; // the block at the water's surface
        var pos = new BlockPos(0);
        float often = Math.Max(red, black);
        int tries = (int)(TriesPerChunk * GameMath.Clamp(1 + forestation, 0f, 2f) * GameMath.Clamp(often, 0f, 4f));
        for (int i = 0; i < tries; i++)
        {
            int lx = rnd.NextInt(ChunkSize), lz = rnd.NextInt(ChunkSize), x = cx * ChunkSize + lx, z = cz * ChunkSize + lz;
            float roll = rnd.NextFloat(), kind = rnd.NextFloat(), sizeRoll = rnd.NextFloat(), room = rnd.NextFloat();
            if (RegionMap.Lerp(sapi, region.BeachMap, cx, cz, lx, lz) > 0.5f * 255f) continue;
            // Groves with gaps between them, denser towards the middle.
            if (roll > (groves.Noise(x, z) - 0.42) * 6) continue;
            if (!Ground(pos.Set(x, 0, z), sea)) continue;

            int depth = sea - pos.Y;
            bool wet = Salt(pos.X, sea, pos.Z) && depth > 0;
            if (wet ? depth > MaxDepth : depth > 0 || !NearSea(x, z, sea, ShoreDistances.Length)) continue;
            bool isRed = wet || kind < 0.6f && NearSea(x, z, sea, 1);
            var gen = isRed ? redGen : blackGen;
            string code = isRed ? Red : Black;
            if (gen == null || rnd.NextFloat() * often > (isRed ? red : black)) continue;

            int climate = RegionMap.Climate(sapi, region.ClimateMap, cx, cz, lx, lz);
            int temp = Climate.GetScaledAdjustedTemperature(climate >> 16 & 0xFF, 0), rain = Climate.GetRainFall(climate >> 8 & 0xFF, sea);
            if (temp < MinTemp) continue;
            // Cool and dry coasts only have low mangroves.
            float vigour = GameMath.Lerp(0.55f, 1f, GameMath.Clamp((temp - MinTemp) / (float)(FullTemp - MinTemp), 0f, 1f))
                * GameMath.Lerp(0.6f, 1f, GameMath.Clamp((rain - 40) / 90f, 0f, 1f));
            var range = NewTrees.Find(code).Climate;
            float size = Math.Max(range.MinSize, GameMath.Lerp(range.MinSize, range.MaxSize, sizeRoll) * vigour);

            if (structures && Array.Exists(modifiers, m => m.PreventPlacementAt(x, z, ModStdWorldGen.TreesHashCode))) continue;
            if (!Spacing.TryReserve(code, x, z, Spacing.Radius(code, size), room)) continue;
            gen.GrowTree(blocks, pos, new TreeGenParams { size = size, skipForestFloor = true }, rnd);
        }
    }

    /// <summary>Whether another mod plants the mangroves of this chunk column (<see cref="PlantedByOtherKey"/>).</summary>
    public static bool IsPlantedByOther(IMapChunk column) => column?.GetModdata(PlantedByOtherKey) is { Length: > 0 };

    /// <summary>
    /// Harmony postfix on WgenTreeSupplier.GetRandomGenForClimate, after <see cref="Spacing"/>'s: a mangrove the game's tree
    /// pass picks doesn't grow where another mod plants them. The generator in the game's registry, which that mod uses, stays as it is.
    /// </summary>
    public static void AfterGetRandomGen(ref TreeGenInstance __result)
    {
        if (__result?.treeGen is { } gen && Spacing.Unwrap(gen) is MangroveGenerator) __result.treeGen = new UnlessPlantedByOther(gen);
    }

    private sealed class UnlessPlantedByOther : ITreeGenerator
    {
        private readonly ITreeGenerator inner;

        public UnlessPlantedByOther(ITreeGenerator inner) => this.inner = inner;

        public void GrowTree(IBlockAccessor blockAccessor, BlockPos pos, TreeGenParams treeGenParams, IRandom random)
        {
            if (!IsPlantedByOther(blockAccessor.GetMapChunkAtBlockPos(pos))) inner.GrowTree(blockAccessor, pos, treeGenParams, random);
        }
    }

    /// <summary>Lowers pos to the ground block, looking from just above the shore. False where the ground is too high, too deep, rock, or taken.</summary>
    private bool Ground(BlockPos pos, int sea)
    {
        for (pos.Y = sea + MaxRise + 1; pos.Y >= sea - MaxDepth; pos.Y--)
        {
            var b = blocks.GetBlock(pos, BlockLayersAccess.Solid);
            if (b.Id == 0 || b.Replaceable >= 6000 || b.BlockMaterial is EnumBlockMaterial.Leaves or EnumBlockMaterial.Plant) continue;
            return pos.Y <= sea + MaxRise && b.BlockMaterial is EnumBlockMaterial.Sand or EnumBlockMaterial.Gravel or EnumBlockMaterial.Soil;
        }
        return false;
    }

    private readonly BlockPos probe = new(0);

    private bool Salt(int x, int y, int z) => blocks.GetBlock(probe.Set(x, y, z), BlockLayersAccess.Fluid)?.LiquidCode == "saltwater";

    private bool NearSea(int x, int z, int sea, int rings)
    {
        for (int i = 0; i < rings; i++)
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                    if ((dx != 0 || dz != 0) && Salt(x + dx * ShoreDistances[i], sea, z + dz * ShoreDistances[i])) return true;
        return false;
    }

    /// <summary>False if the player turned this mangrove off.</summary>
    public bool Plants(string code) => abundance(code) > 0;

    /// <summary>False where it is too cold for any of the wanted mangroves, or the player turned those off.</summary>
    public bool MayGrow(int temp, ICollection<string> wanted) => temp >= MinTemp && forestation > -1f && Often(wanted) > 0;

    private float Often(ICollection<string> wanted) => (wanted.Contains(Red) ? abundance(Red) : 0) + (wanted.Contains(Black) ? abundance(Black) : 0);

    /// <summary>
    /// About how many of the wanted mangroves a chunk of a warm coast gets, from its bare terrain: the share of its ground that
    /// <see cref="Plant"/> would accept. For choosing where to look (<see cref="TreeSearch"/>).
    /// </summary>
    public float Expected(IServerChunk[] chunks, int cx, int cz, ICollection<string> wanted)
    {
        var map = chunks[0].MapChunk;
        if (groves == null || map.WorldGenTerrainHeightMap is not { } heights) return 0;
        bool other = IsPlantedByOther(map);
        int sea = TerraGenConfig.seaLevel - 1, samples = 0;
        bool water = false;
        float sum = 0;
        for (int lx = 0; lx < ChunkSize; lx += 2)
            for (int lz = 0; lz < ChunkSize; lz += 2)
            {
                samples++;
                int y = heights[lz * ChunkSize + lx];
                water |= y < sea;
                if (y < sea - MaxDepth || y > sea + MaxRise) continue;
                if (other) { sum += 0.5f; continue; } // it has rules of its own
                var ground = chunks[y / ChunkSize];
                ground.Unpack_ReadOnly();
                var block = sapi.World.Blocks[ground.Data.GetBlockId((y % ChunkSize * ChunkSize + lz) * ChunkSize + lx, BlockLayersAccess.Solid)];
                if (block.BlockMaterial is not (EnumBlockMaterial.Sand or EnumBlockMaterial.Gravel or EnumBlockMaterial.Soil)) continue;
                if (RegionMap.Lerp(sapi, map.MapRegion.BeachMap, cx, cz, lx, lz) > 0.5f * 255f) continue;
                sum += (float)GameMath.Clamp((groves.Noise(cx * ChunkSize + lx, cz * ChunkSize + lz) - 0.42) * 6, 0, 1);
            }
        // Ground without water in the chunk is mostly too far from the sea. The crowns need room, hence not every try counts.
        return sum / samples * TriesPerChunk * 0.5f * (water ? 1f : 0.1f) * Math.Min(Often(wanted), 1f);
    }

    /// <summary>True if the shore of a sea may run through this chunk: there is sea around it, and not only deep sea.</summary>
    public static bool MayBeShore(ICoreServerAPI sapi, IMapRegion region, int cx, int cz)
    {
        if (!AnySea(sapi, region.OceanMap, cx, cz)) return false;
        for (int lx = 0; lx <= ChunkSize; lx += ChunkSize)
            for (int lz = 0; lz <= ChunkSize; lz += ChunkSize)
                if (RegionMap.Corner(sapi, region.OceanMap, cx, cz, lx, lz) < 200) return true;
        return false;
    }

    private static bool AnySea(ICoreServerAPI sapi, IntDataMap2D map, int cx, int cz)
    {
        if (map?.Data == null || map.Data.Length == 0) return false;
        // One chunk around, for shores whose water is in the next chunk.
        for (int lx = -ChunkSize; lx <= 2 * ChunkSize; lx += ChunkSize)
            for (int lz = -ChunkSize; lz <= 2 * ChunkSize; lz += ChunkSize)
                if (RegionMap.Corner(sapi, map, cx, cz, lx, lz) > 0) return true;
        return false;
    }
}
