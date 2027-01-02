using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.ServerMods.NoObf;

namespace RealisticTreeHeights;

/// <summary>
/// Looks for a growing tree around a place. First it has the game make the maps of each region (climate, forest, sea) without
/// keeping them: every fourth one, then the rest where the climate fits, nearest first. It estimates from those where the tree may stand (<see cref="TreePlaces"/>). Then it loads the
/// likely chunks, which creates them if nobody has been there, and looks for the tree's own logs. So what it finds is really there.
/// Everything here runs on the main thread; the game makes the land on its own threads.
/// </summary>
public class TreeSearch
{
    /// <param name="Tree">The trunk's lowest log.</param>
    /// <param name="Exact">False if the land is from an earlier session and other trees have the same wood.</param>
    public sealed record Found(string Code, BlockPos Tree, bool Exact);

    /// <param name="Shore">May be a coast for mangroves, but its terrain hasn't been looked at yet.</param>
    private readonly record struct Spot(int Cx, int Cz, float Trees, double Distance, bool Shore);

    private const int ChunkSize = 32, RegionsAtOnce = 16, Coarse = 4, FirstBand = 4000;
    /// <summary>Trees per chunk from which a spot is tried before the land farther out is known.</summary>
    private const float Likely = 1f;
    private const int MaxLikelyTries = 30, MaxTries = 60, MaxSeconds = 600, StuckSeconds = 90;

    private readonly ICoreServerAPI sapi;
    private readonly BlockPos centre;
    private readonly int radius;
    private readonly Dictionary<string, HashSet<int>> logs;
    private readonly HashSet<string> shared;
    private readonly Action<TreeSearch> done;
    private List<(int x, int z, double distance)> near = new();
    private Queue<(int x, int z, double distance)> samples = new(); // every fourth region each way: the climate changes slowly
    private Queue<(int x, int z, double distance)> regions = new(); // the others, once the samples are in
    private bool picked = true;
    private int band, bandBefore; // how far out the queues above reach, and where they start
    private readonly List<(int x, int z)> fitting = new();
    private readonly List<Spot> spots = new();
    private readonly System.Diagnostics.Stopwatch time = System.Diagnostics.Stopwatch.StartNew();
    private int step;
    private Found uncertain;

    public TreePlaces Places { get; }
    public Found Result { get; private set; }
    public int Tries { get; private set; }
    /// <summary>Tries in land that was there before this session.</summary>
    public int OldTries { get; private set; }
    /// <summary>The search ran out of time or tries with likely spots left.</summary>
    public bool GaveUp { get; private set; }
    public bool Running { get; private set; } = true;
    /// <summary>How far out, in blocks, the maps have been read.</summary>
    public double Mapped { get; private set; }
    public double Seconds => time.Elapsed.TotalSeconds;

    /// <param name="logs">The trunk blocks of each tree to look for.</param>
    /// <param name="shared">Those of the trees whose wood other trees have too.</param>
    public TreeSearch(ICoreServerAPI api, BlockPos centre, int radius, Dictionary<string, HashSet<int>> logs, HashSet<string> shared, TreePlaces places, Action<TreeSearch> done)
    {
        sapi = api;
        this.centre = centre;
        this.radius = radius;
        this.logs = logs;
        this.shared = shared;
        this.done = done;
        Places = places;

        int size = api.WorldManager.RegionSize;
        for (int x = Math.Max(0, (centre.X - radius) / size); x <= Math.Min(api.WorldManager.MapSizeX - 1, centre.X + radius) / size; x++)
            for (int z = Math.Max(0, (centre.Z - radius) / size); z <= Math.Min(api.WorldManager.MapSizeZ - 1, centre.Z + radius) / size; z++)
            {
                double d = Distance(GameMath.Clamp(centre.X, x * size, (x + 1) * size), GameMath.Clamp(centre.Z, z * size, (z + 1) * size));
                if (d <= radius) near.Add((x, z, d));
            }
        near = near.OrderBy(r => r.distance).ToList();
    }

    /// <summary>A search of 16 km first looks at the land close by, so that it doesn't have to read all maps to find a tree next door.</summary>
    private void NextBand()
    {
        bandBefore = band;
        band = Math.Min(radius, Math.Max(FirstBand, band * 2));
        samples = new(near.Where(r => InBand(r) && Sampled(r)));
        picked = false;
    }

    private bool InBand((int x, int z, double distance) r) => r.distance <= band && (bandBefore == 0 || r.distance > bandBefore);

    private bool Sampled((int x, int z, double distance) r)
    {
        int size = sapi.WorldManager.RegionSize;
        return (r.x - centre.X / size) % Coarse == 0 && (r.z - centre.Z / size) % Coarse == 0;
    }

    private void PickRegions()
    {
        picked = true;
        regions = new(near.Where(r => InBand(r) && !Sampled(r) && fitting.Exists(f => Math.Abs(f.x - r.x) <= Coarse && Math.Abs(f.z - r.z) <= Coarse)));
    }

    public void Start() => Next();

    public void Cancel() => Running = false;

    private double Distance(int x, int z) => Math.Sqrt((double)(x - centre.X) * (x - centre.X) + (double)(z - centre.Z) * (z - centre.Z));

    private void Next()
    {
        if (!Running) return;
        if (samples.Count == 0 && !picked) PickRegions();
        // Nearest first, as far as the maps are known; what is less likely, or hasn't been tried by then, comes at the end.
        bool mapped = samples.Count == 0 && regions.Count == 0 && band >= radius;
        double known = mapped ? double.MaxValue : samples.Count > 0 ? bandBefore : regions.Count > 0 ? regions.Peek().distance : band;
        Mapped = Math.Min(known, radius);
        Spot? best = null;
        if (!mapped || Tries < MaxLikelyTries)
            foreach (var s in spots)
                if ((s.Shore || s.Trees >= Likely) && s.Distance <= known && Tries < MaxLikelyTries && (best == null || s.Distance < best.Value.Distance)) best = s;
        if (best == null && mapped && spots.Count > 0) best = spots.Exists(s => s.Shore) ? spots.Find(s => s.Shore) : spots.MaxBy(s => s.Trees / (1000 + s.Distance));

        bool late = Seconds > MaxSeconds || Tries >= MaxTries;
        if (late && (best != null || !mapped))
        {
            GaveUp = true;
            Finish(uncertain);
        }
        else if (best is { Shore: true }) ReadShores(known);
        else if (best is { } spot) Try(spot);
        else if (samples.Count > 0) ReadMaps(samples);
        else if (regions.Count > 0) ReadMaps(regions);
        else if (!mapped) { NextBand(); Next(); }
        else Finish(uncertain);
    }

    private void Finish(Found result)
    {
        Running = false;
        Result = result;
        done(this);
    }

    /// <summary>Goes on when <paramref name="count"/> answers are in, or without them if the game drops a request.</summary>
    private Action Await(int count)
    {
        int mine = ++step;
        sapi.Event.RegisterCallback(_ => { if (mine == step && Running) { step++; Next(); } }, StuckSeconds * 1000);
        return () =>
        {
            if (mine != step || --count > 0) return;
            step++;
            Next();
        };
    }

    private void ReadMaps(Queue<(int x, int z, double distance)> queue)
    {
        int chunks = sapi.WorldManager.RegionSize / ChunkSize, n = Math.Min(RegionsAtOnce, queue.Count);
        var answer = Await(n);
        for (int i = 0; i < n; i++)
        {
            var (rx, rz, _) = queue.Dequeue();
            int mx = rx * chunks + chunks / 2, mz = rz * chunks + chunks / 2;
            sapi.WorldManager.PeekChunkColumn(mx, mz, new ChunkPeekOptions
            {
                UntilPass = EnumWorldGenPass.Terrain,
                OnGenerated = columns =>
                {
                    try { if (Running && columns.TryGetValue(new Vec2i(mx, mz), out var column)) Estimate(column[0].MapChunk, rx, rz, chunks); }
                    finally { answer(); }
                },
            });
        }
    }

    private void Estimate(IMapChunk middle, int rx, int rz, int chunks)
    {
        if (middle?.MapRegion is not { } region) return;
        int firstX = rx * chunks, firstZ = rz * chunks;
        if (Places.ClimateFits(region, firstX, firstZ, chunks)) fitting.Add((rx, rz));
        int ground = middle.WorldGenTerrainHeightMap[ChunkSize / 2 * ChunkSize + ChunkSize / 2];
        for (int cx = firstX; cx < firstX + chunks; cx++)
            for (int cz = firstZ; cz < firstZ + chunks; cz++)
            {
                double d = Distance(cx * ChunkSize + ChunkSize / 2, cz * ChunkSize + ChunkSize / 2);
                if (d > radius) continue;
                float trees = Places.Expected(region, cx, cz, ground, out bool shore);
                // A try covers the chunks around it too, so every other shore chunk each way is enough.
                shore &= cx % 2 == 0 && cz % 2 == 0;
                if (shore || trees > 0.01f) spots.Add(new(cx, cz, trees, d, shore));
            }
    }

    /// <summary>
    /// The sea map only says roughly where the coast is, and most of it can be cliffs. So the game makes the bare terrain of the
    /// nearest chunks there, which takes far less than a whole chunk, and those without low ground at the sea are dropped.
    /// </summary>
    private void ReadShores(double known)
    {
        var batch = spots.Where(s => s.Shore && s.Distance <= known).OrderBy(s => s.Distance).Take(RegionsAtOnce).ToList();
        spots.RemoveAll(batch.Contains);
        var answer = Await(batch.Count);
        foreach (var s in batch)
            sapi.WorldManager.PeekChunkColumn(s.Cx, s.Cz, new ChunkPeekOptions
            {
                UntilPass = EnumWorldGenPass.Terrain,
                OnGenerated = columns =>
                {
                    try
                    {
                        if (!Running || !columns.TryGetValue(new Vec2i(s.Cx, s.Cz), out var column)) return;
                        float trees = Math.Max(s.Trees, Places.ExpectedOnShore(column, s.Cx, s.Cz));
                        if (trees > 0.01f) spots.Add(s with { Trees = trees, Shore = false });
                    }
                    finally { answer(); }
                },
            });
    }

    private void Try(Spot s)
    {
        Tries++;
        spots.RemoveAll(o => Math.Abs(o.Cx - s.Cx) <= 2 && Math.Abs(o.Cz - s.Cz) <= 2);
        var answer = Await(1);
        sapi.WorldManager.LoadChunkColumnPriority(s.Cx - 1, s.Cz - 1, s.Cx + 1, s.Cz + 1, new ChunkLoadOptions
        {
            OnLoaded = () =>
            {
                if (!Running) return;
                if (Look(s) is { } found)
                {
                    if (found.Exact) { Finish(found); return; }
                    if (uncertain == null || Distance(found.Tree.X, found.Tree.Z) < Distance(uncertain.Tree.X, uncertain.Tree.Z)) uncertain = found;
                }
                answer();
            },
        });
    }

    private Found Look(Spot s)
    {
        Found best = null;
        bool old = true;
        for (int cx = s.Cx - 1; cx <= s.Cx + 1; cx++)
            for (int cz = s.Cz - 1; cz <= s.Cz + 1; cz++)
            {
                var grown = Spacing.TreesIn(cx, cz);
                old &= grown == null;
                foreach (var (code, ids) in logs)
                    foreach (var trunk in Trunks(cx, cz, ids))
                    {
                        // Which tree it is: the one world generation noted here, or the only one with this wood.
                        bool noted = grown != null && grown.Exists(t => t.code == code && Math.Abs(t.x - trunk.X) <= 3 && Math.Abs(t.z - trunk.Z) <= 3);
                        bool exact = noted || !shared.Contains(code);
                        if (!exact && grown != null) continue;
                        double d = Distance(trunk.X, trunk.Z);
                        if (d > radius) continue;
                        if (best == null || exact && !best.Exact || exact == best.Exact && d < Distance(best.Tree.X, best.Tree.Z)) best = new(code, trunk, exact);
                    }
            }
        if (old) OldTries++;
        return best;
    }

    /// <summary>The lowest log of every column with at least three of these logs on top of each other.</summary>
    private IEnumerable<BlockPos> Trunks(int cx, int cz, HashSet<int> ids)
    {
        var run = new int[ChunkSize * ChunkSize];
        var found = new List<BlockPos>();
        for (int cy = 0; cy < sapi.WorldManager.MapSizeY / ChunkSize; cy++)
        {
            var chunk = sapi.WorldManager.GetChunk(cx, cy, cz);
            if (chunk == null) break;
            if (chunk.Empty) { Array.Clear(run); continue; }
            chunk.Unpack_ReadOnly();
            for (int i = 0; i < ChunkSize * ChunkSize * ChunkSize; i++)
            {
                int column = i % run.Length, y = cy * ChunkSize + i / run.Length;
                if (!ids.Contains(chunk.Data.GetBlockId(i, BlockLayersAccess.Solid))) run[column] = 0;
                else if (++run[column] == 3) found.Add(new BlockPos(cx * ChunkSize + column % ChunkSize, y - 2, cz * ChunkSize + column / ChunkSize, 0));
            }
        }
        return found;
    }
}
