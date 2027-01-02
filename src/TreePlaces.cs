using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.ServerMods;
using Vintagestory.ServerMods.NoObf;

namespace RealisticTreeHeights;

/// <summary>
/// Works out from a map region (climate, forest, sea) where world generation is likely to plant a kind of tree, before the land
/// exists. An estimate for choosing where <see cref="TreeSearch"/> looks: whether a tree stands there is read from the blocks.
/// </summary>
public class TreePlaces
{
    private const int ChunkSize = 32;
    /// <summary>The game's middle number of tries per chunk, and its smallest chance per try (GenVegetationAndPatches.genTrees).</summary>
    private const float TriesPerChunk = 70, LeastChance = 0.0025f;

    private readonly ICoreServerAPI sapi;
    private readonly TreeVariant[] variants;
    private readonly MangroveCoast coast;
    private readonly HashSet<string> wanted;
    private readonly float forestation;

    // What the land in range is like, to explain a search that finds nothing.
    public int Coldest = int.MaxValue, Warmest = int.MinValue, Driest = int.MaxValue, Wettest = int.MinValue, WarmestCoast = int.MinValue;
    public BlockPos WarmestAt, WarmestCoastAt;

    public TreePlaces(ICoreServerAPI api, TreeVariant[] variants, MangroveCoast coast, IEnumerable<string> wanted)
    {
        sapi = api;
        this.variants = variants;
        this.coast = coast;
        this.wanted = wanted.ToHashSet();
        forestation = api.WorldManager.SaveGame.WorldConfiguration.GetString("globalForestation").ToFloat();
    }

    /// <summary>About how many trees of the wanted kinds a chunk gets.</summary>
    /// <param name="ground">The height of some ground near here. Hills are only known once the land exists, so sea level is tried too.</param>
    /// <param name="shore">True if a shore warm enough for the wanted mangroves may run through here. Where exactly only the terrain shows.</param>
    public float Expected(IMapRegion region, int cx, int cz, int ground, out bool shore)
    {
        shore = false;
        if (region.ClimateMap?.Data is not { Length: > 0 } || region.ForestMap?.Data is not { Length: > 0 }) return 0;
        int sea = TerraGenConfig.seaLevel, middle = ChunkSize / 2;
        int climate = RegionMap.Climate(sapi, region.ClimateMap, cx, cz, middle, middle);
        int temp = Climate.GetScaledAdjustedTemperature(climate >> 16 & 0xFF, 0), rain = Climate.GetRainFall(climate >> 8 & 0xFF, sea);
        Coldest = Math.Min(Coldest, temp);
        if (temp > Warmest) (Warmest, WarmestAt) = (temp, new BlockPos(cx * ChunkSize + middle, sea, cz * ChunkSize + middle, 0));
        Driest = Math.Min(Driest, rain); Wettest = Math.Max(Wettest, rain);

        if (MangroveCoast.MayBeShore(sapi, region, cx, cz))
        {
            if (temp > WarmestCoast) (WarmestCoast, WarmestCoastAt) = (temp, new BlockPos(cx * ChunkSize + middle, sea, cz * ChunkSize + middle, 0));
            shore = coast != null && coast.MayGrow(temp, wanted);
        }

        float forest = GameMath.Clamp(RegionMap.Lerp(sapi, region.ForestMap, cx, cz, middle, middle) + forestation * 255f, 0f, 255f);
        float trees = TriesPerChunk * Math.Max(LeastChance, forest * forest / (255f * 255f));
        if (forestation <= -1f) return 0;
        // Land at sea level is only likely where the ground we know of isn't far above it. Whether there is fresh water isn't known.
        float low = (float)Math.Exp(-Math.Max(0, ground - sea) / 15.0);
        float land = Math.Max(Share(climate, (int)forest, sea + 2, false) * low, Share(climate, (int)forest, Math.Max(ground, sea), false));
        float water = Share(climate, (int)forest, sea - 2, true) * low * 0.01f;
        return trees * Math.Max(land, water);
    }

    /// <summary>About how many of the wanted mangroves grow in a chunk, from its bare terrain.</summary>
    public float ExpectedOnShore(IServerChunk[] chunks, int cx, int cz) => coast.Expected(chunks, cx, cz, wanted);

    /// <summary>True if the climate somewhere in the region is at least close to what one of the wanted trees needs.</summary>
    public bool ClimateFits(IMapRegion region, int firstX, int firstZ, int chunks)
    {
        if (region.ClimateMap?.Data is not { Length: > 0 }) return false;
        const int warmer = 3, wetter = 25;
        bool mangrove = coast != null && (wanted.Contains(MangroveCoast.Red) || wanted.Contains(MangroveCoast.Black));
        for (int cx = firstX; cx < firstX + chunks; cx += 3)
            for (int cz = firstZ; cz < firstZ + chunks; cz += 3)
            {
                int climate = RegionMap.Climate(sapi, region.ClimateMap, cx, cz, 0, 0);
                int temp = Climate.GetScaledAdjustedTemperature(climate >> 16 & 0xFF, 0), rain = Climate.GetRainFall(climate >> 8 & 0xFF, TerraGenConfig.seaLevel);
                if (mangrove && temp >= MangroveCoast.MinTemp - warmer) return true;
                // Hills are colder than the land at sea level, so only too cold is out.
                foreach (var v in variants)
                    if (wanted.Contains(v.Generator.ToString()) && temp >= v.MinTemp - warmer && rain >= v.MinRain - wetter && rain <= v.MaxRain + wetter) return true;
            }
        return false;
    }

    /// <summary>The share of the wanted trees among those the game would pick here, by the rule of WgenTreeSupplier.GetRandomGenForClimate.</summary>
    private float Share(int climate, int forest, int y, bool underwater)
    {
        int rain = Climate.GetRainFall(climate >> 8 & 0xFF, y), temp = Climate.GetScaledAdjustedTemperature(climate >> 16 & 0xFF, y - TerraGenConfig.seaLevel);
        int height = sapi.WorldManager.MapSizeY;
        int fertility = Climate.GetFertility(rain, temp, (y - TerraGenConfig.seaLevel) / (float)(height - TerraGenConfig.seaLevel));
        float all = 0, mine = 0;
        foreach (var v in variants)
        {
            if (v.Habitat == (underwater ? EnumTreeHabitat.Land : EnumTreeHabitat.Water)) continue;
            float misfit = 0, distance = 0;
            void Compare(float value, float mid, float range)
            {
                float d = Math.Abs(value - mid) / range;
                distance += d;
                misfit += Math.Max(0f, 1.2f * d * d - 1f);
            }
            Compare(fertility, v.FertMid, v.FertRange);
            Compare(rain, v.RainMid, v.RainRange);
            Compare(temp, v.TempMid, v.TempRange);
            Compare(forest, v.ForestMid, v.ForestRange);
            Compare(y / (float)height, v.HeightMid, v.HeightRange);
            float weight = Math.Max(0f, 1f - misfit) * GameMath.Clamp(1f - distance / 5f, 0f, 1f) * v.Weight / 100f;
            all += weight;
            if (wanted.Contains(v.Generator.ToString())) mine += weight;
        }
        return all > 0 ? mine / all : 0;
    }
}

/// <summary>Reads the maps of a region, which hold a value every few chunks or blocks, as the game's vegetation pass does.</summary>
public static class RegionMap
{
    private const int ChunkSize = 32;

    public static int Corner(ICoreServerAPI sapi, IntDataMap2D map, int cx, int cz, int lx, int lz)
    {
        int chunks = sapi.WorldManager.RegionSize / ChunkSize;
        float scale = (float)map.InnerSize / chunks;
        int x = GameMath.Clamp((int)((cx % chunks + lx / (float)ChunkSize) * scale), 0, map.Size - map.TopLeftPadding - 1);
        int z = GameMath.Clamp((int)((cz % chunks + lz / (float)ChunkSize) * scale), 0, map.Size - map.TopLeftPadding - 1);
        return map.GetUnpaddedInt(x, z);
    }

    public static float Lerp(ICoreServerAPI sapi, IntDataMap2D map, int cx, int cz, int lx, int lz)
    {
        if (map?.Data == null || map.Data.Length == 0) return 0;
        int C(int x, int z) => Corner(sapi, map, cx, cz, x, z);
        return GameMath.BiLerp(C(0, 0), C(ChunkSize, 0), C(0, ChunkSize), C(ChunkSize, ChunkSize), lx / (float)ChunkSize, lz / (float)ChunkSize);
    }

    public static int Climate(ICoreServerAPI sapi, IntDataMap2D map, int cx, int cz, int lx, int lz)
    {
        int C(int x, int z) => Corner(sapi, map, cx, cz, x, z);
        return GameMath.BiLerpRgbColor(lx / (float)ChunkSize, lz / (float)ChunkSize, C(0, 0), C(ChunkSize, 0), C(0, ChunkSize), C(ChunkSize, ChunkSize));
    }
}
