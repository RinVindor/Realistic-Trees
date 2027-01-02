using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;
using Vintagestory.ServerMods.NoObf;

namespace RealisticTreeHeights;

/// <summary>
/// Makes trees taller by lowering their trunk widthloss after the game loads its tree generators.
/// Trunk height is roughly (size * sizeMultiplier) / widthloss, so dividing widthloss by a factor
/// multiplies trunk height by that factor while branch lengths, and so crown width, stay close to vanilla.
/// Works on every generator loaded from worldgen/treegen/*.json, including ones other mods add.
/// </summary>
public class RealisticTreeHeightsModSystem : ModSystem
{
    public const string ConfigFile = "realistictreeheights.json";

    private static ICoreServerAPI sapi;
    private static ILogger log;
    private static TreeHeightConfig config;
    private static Dictionary<string, float> factors;
    private static Dictionary<string, float> crownFactors;
    private static Dictionary<string, float> trunkDiameters;
    private static SpeciesTable species;
    private static readonly ConditionalWeakTable<TreeGenConfig, object> scaled = new();
    private static readonly FieldInfo configField = AccessTools.Field(typeof(TreeGen), "config");

    /// <summary>What world generation picks trees from, the mod's species included, and the log each generator builds its trunk of.</summary>
    private static TreeVariant[] worldgenTrees;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, AssetLocation> trunkLogs = new();

    private Harmony harmony;

    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI api)
    {
        sapi = api;
        log = api.Logger;
        config = LoadConfig(api);
        if (!config.Enabled)
        {
            api.Logger.Notification("[RealisticTreeHeights] Disabled in config, trees are left as they are.");
            return;
        }
        if (configField == null)
        {
            api.Logger.Error("[RealisticTreeHeights] TreeGen.config not found; this game version is not supported. Trees are left as they are.");
            return;
        }

        // Normalise keys: "englishoak" and "game:englishoak" are the same generator.
        factors = new Dictionary<string, float>();
        foreach (var kv in Defaults.Factors) factors[new AssetLocation(kv.Key).ToString()] = kv.Value;
        foreach (var kv in config.Generators) factors[new AssetLocation(kv.Key).ToString()] = kv.Value;
        crownFactors = Normalise(Defaults.CrownFactors, config.CrownFactors);
        trunkDiameters = Normalise(Defaults.TrunkDiameters, config.TrunkDiameters);
        species = LoadSpecies(api);
        if (!config.RealisticWidths) api.Logger.Notification("[RealisticTreeHeights] RealisticWidths is off: heights only, trunk and crown widths stay vanilla.");

        // The game (re)builds its tree generators in TreeGeneratorsUtil.LoadTreeGenerators: at worldgen
        // start, and on /wgen treegen reload. Scale right after every call.
        harmony = new Harmony(Mod.Info.ModID);
        harmony.Patch(AccessTools.Method(typeof(TreeGeneratorsUtil), nameof(TreeGeneratorsUtil.LoadTreeGenerators)),
            postfix: new HarmonyMethod(typeof(RealisticTreeHeightsModSystem), nameof(AfterLoadTreeGenerators)));

        // Trunks on slopes. The mod's other generators do this themselves; this is for trees the game's own still grows.
        harmony.Patch(AccessTools.Method(typeof(TreeGen), nameof(TreeGen.GrowTree)),
            prefix: new HarmonyMethod(typeof(RealisticTreeHeightsModSystem), nameof(BeforeGrowTree)),
            postfix: new HarmonyMethod(typeof(RealisticTreeHeightsModSystem), nameof(AfterGrowTree)));

        // Worldgen reads its list of trees in WgenTreeSupplier.LoadTrees; the mod's own species go on the end.
        harmony.Patch(AccessTools.Method(typeof(WgenTreeSupplier), "LoadTrees"),
            postfix: new HarmonyMethod(typeof(RealisticTreeHeightsModSystem), nameof(AfterLoadTrees)));

        if (config.CrownSpacing > 0)
        {
            Spacing.Init(api, config.CrownSpacing, CrownScale);
            harmony.Patch(AccessTools.Method(typeof(WgenTreeSupplier), nameof(WgenTreeSupplier.GetRandomGenForClimate)),
                postfix: new HarmonyMethod(typeof(Spacing), nameof(Spacing.AfterGetRandomGen)));
        }

        // The game's tree pass leaves out mangroves where Realistic World plants them. Last, so that Spacing still knows the tree.
        harmony.Patch(AccessTools.Method(typeof(WgenTreeSupplier), nameof(WgenTreeSupplier.GetRandomGenForClimate)),
            postfix: new HarmonyMethod(typeof(MangroveCoast), nameof(MangroveCoast.AfterGetRandomGen)) { priority = Priority.Last });

        // Mangroves in the sea: the game's tree pass doesn't plant on sand.
        MangroveCoast coast = null;
        if (Abundance(MangroveCoast.Red) > 0 || Abundance(MangroveCoast.Black) > 0) coast = new MangroveCoast(api, Abundance);

        new GotoCommand(api, () => worldgenTrees, code => trunkLogs.TryGetValue(code, out var l) ? l : null, coast);

        // Catch generators that other mods register on their own, after vanilla loading.
        api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, AfterLoadTreeGenerators);
    }

    public override void Dispose()
    {
        harmony?.UnpatchAll(harmony.Id);
        Spacing.Clear();
        sapi = null;
        log = null;
        config = null;
        factors = null;
        crownFactors = null;
        trunkDiameters = null;
        species = null;
        worldgenTrees = null;
        trunkLogs.Clear();
        Measured.Clear();
    }

    /// <summary>
    /// How much wider (or narrower) a generator's crown is than the measured crown widths in
    /// <see cref="Defaults.CrownWidths"/>, which were taken with the default crown factors.
    /// </summary>
    private static float CrownScale(string key)
    {
        if (key == null || crownFactors == null) return 1f;
        float def = Defaults.CrownFactors.TryGetValue(key, out float d) && d > 0 ? d : 1f;
        float now = config.RealisticWidths && crownFactors.TryGetValue(key, out float c) && c > 0 ? c : 1f;
        // The mod's own generators keep their real-size crown without RealisticWidths, and otherwise follow
        // the configured crown factor's ratio to the default (see ReplaceGenerators).
        if (NewTrees.Contains(key) || config.RealisticShapes && Array.Exists(OwnGenerators, g => g.key == key)) return config.RealisticWidths ? GameMath.Clamp(now / def, 0.25f, 4f) : 1f;
        return GameMath.Clamp(now / def, 0.25f, 4f);
    }

    private static Dictionary<string, float> Normalise(Dictionary<string, float> defaults, Dictionary<string, float> configured)
    {
        var d = new Dictionary<string, float>();
        foreach (var kv in defaults) d[new AssetLocation(kv.Key).ToString()] = kv.Value;
        if (configured != null) foreach (var kv in configured) d[new AssetLocation(kv.Key).ToString()] = kv.Value;
        return d;
    }

    /// <summary>Harmony prefix on TreeGen.GrowTree: no tree where worldgen would put it half over a cliff (see <see cref="TrunkFoot"/>).</summary>
    internal static bool BeforeGrowTree(TreeGen __instance, IBlockAccessor ba, BlockPos pos, TreeGenParams treeGenParams)
    {
        if (ba is not IWorldGenBlockAccessor || FootConfig(__instance) is not { } cfg) return true;
        // The trunks this tree will have at its foot; the size's small random part isn't known yet.
        float size = treeGenParams.size * cfg.sizeMultiplier + cfg.sizeVar.avg;
        var foot = new List<(int x, int z)>();
        foreach (var t in cfg.trunks)
            if (t.probability >= 1f && (t is not TrunkColumn column || size * t.widthMultiplier >= column.MinWidth))
                foot.Add((pos.X + (int)Math.Floor(t.dx), pos.Z + (int)Math.Floor(t.dz)));
        return TrunkFoot.Depths(ba, pos.dimension, pos.Y + cfg.yOffset + 1, foot) != null;
    }

    /// <summary>Harmony postfix on TreeGen.GrowTree: carries the trunk down to the ground. By now pos includes the tree's yOffset.</summary>
    internal static void AfterGrowTree(TreeGen __instance, IBlockAccessor ba, BlockPos pos, bool __runOriginal)
    {
        if (!__runOriginal || FootConfig(__instance) is not { } cfg) return;
        var p = new BlockPos(pos.dimension);
        var logs = new Dictionary<(int x, int z), int>();
        bool Own(int id) => id > 0 && ba.GetBlock(id) is { BlockMaterial: EnumBlockMaterial.Wood } && cfg.treeBlocks.blockIds.Contains(id);
        // A leaning trunk can start next to its own spot, and its first log can be one lower than a straight one's.
        foreach (var t in cfg.trunks)
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                    for (int y = 0; y <= 1; y++)
                    {
                        var c = (x: pos.X + (int)Math.Floor(t.dx) + dx, z: pos.Z + (int)Math.Floor(t.dz) + dz);
                        int id = ba.GetBlockId(p.Set(c.x, pos.Y + y, c.z));
                        if (Own(id)) logs[c] = id == cfg.treeBlocks.otherLogBlockId ? cfg.treeBlocks.logBlockId : id;
                    }
        var depths = TrunkFoot.Depths(ba, pos.dimension, pos.Y + 1, logs.Keys, Own);
        if (depths != null) TrunkFoot.Place(ba, pos.dimension, pos.Y + 1, depths, c => logs[c]);
    }

    /// <summary>The config of a tree whose trunk may need a foot; null for shrubs and what can't be read.</summary>
    private static TreeGenConfig FootConfig(TreeGen gen) =>
        configField?.GetValue(gen) is TreeGenConfig { trunks.Length: > 0, treeBlocks: not null, sizeMultiplier: >= 0.5f } cfg ? cfg : null;

    private static void AfterLoadTreeGenerators()
    {
        try { ScaleAll(); }
        catch (Exception e) { log?.Error("[RealisticTreeHeights] Failed to scale trees: {0}", e); }
    }

    private static void ScaleAll()
    {
        if (sapi == null || factors == null) return;
        int count = 0;
        var others = new List<(AssetLocation code, TreeGenConfig cfg)>();
        foreach (var kv in sapi.World.TreeGenerators)
        {
            if (kv.Value is not TreeGen gen) continue; // custom generator classes (ferns, bamboo, ...) are not JSON-driven
            if (configField.GetValue(gen) is not TreeGenConfig cfg) continue;
            if (cfg.treeBlocks?.logBlockCode is { } wood) trunkLogs[kv.Key.ToString()] = wood;
            if (scaled.TryGetValue(cfg, out _)) continue;
            scaled.Add(cfg, null);
            if (species != null && IsFromOtherMod(kv.Key, cfg))
            {
                others.Add((kv.Key, cfg));
                continue;
            }
            bool changed = Scale(kv.Key, cfg);
            changed |= ShapeBeforeWidths(kv.Key, cfg);
            if (config.RealisticWidths) changed |= ApplyWidths(kv.Key, cfg);
            ShapeAfterWidths(kv.Key, cfg);
            if (changed) count++;
        }
        count += SizeOtherModsTrees(others);
        if (config.RealisticShapes) count += ReplaceGenerators();
        AddNewTrees();
        int slim = AddSlimBranches();
        if (slim > 0) log.Notification("[RealisticTreeHeights] {0} of the game's and other mods' trees grow slim branches.", slim);
        if (count > 0) log.Notification("[RealisticTreeHeights] Changed {0} tree generators.", count);
    }

    /// <summary>Crown width in blocks and typical worldgen size of other mods' trees, measured at load. For spacing and thick trunks.</summary>
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (float crown, float typicalSize)> Measured = new();

    private static SpeciesTable LoadSpecies(ICoreServerAPI api)
    {
        try
        {
            var table = SpeciesTable.Parse(api.Assets.Get(new AssetLocation("realistictreeheights", "config/species.json")).ToText());
            foreach (var kv in config.Species)
                if (!IsNone(kv.Value) && table.Find(kv.Value) == null)
                    api.Logger.Warning("[RealisticTreeHeights] Species {0}: \"{1}\" isn't in the species table. Use a name from it, or \"none\" to leave the tree alone.", kv.Key, kv.Value);
            return table;
        }
        catch (Exception e)
        {
            api.Logger.Error("[RealisticTreeHeights] Could not read the species table, trees from other mods get UnknownGeneratorFactor only: {0}", e);
            return null;
        }
    }

    private static bool IsNone(string name) => string.Equals(name?.Trim(), "none", StringComparison.OrdinalIgnoreCase);

    /// <summary>A generator the game doesn't have, or one of the game's names on a tree of another mod's wood.</summary>
    internal static bool IsFromOtherMod(AssetLocation code, TreeGenConfig cfg) =>
        cfg.trunks is { Length: > 0 } && cfg.treeBlocks?.logBlockCode is { } wood && (!Defaults.Vanilla.ContainsKey(code.ToString()) || wood.Domain != "game");

    /// <summary>
    /// Gives trees from other mods the size of their real species (<see cref="SpeciesTable"/>, <see cref="SpeciesFit"/>).
    /// Trees that aren't a known species keep the size their mod gave them.
    /// </summary>
    private static int SizeOtherModsTrees(List<(AssetLocation code, TreeGenConfig cfg)> trees)
    {
        if (trees.Count == 0) return 0;
        var worldgen = new List<TreeVariant>();
        try
        {
            var props = sapi.Assets.Get(new AssetLocation("worldgen/treengenproperties.json")).ToObject<TreeGenProperties>();
            worldgen.AddRange(props.TreeGens ?? Array.Empty<TreeVariant>());
            worldgen.AddRange(props.ShrubGens ?? Array.Empty<TreeVariant>());
        }
        catch (Exception e) { log.Warning("[RealisticTreeHeights] Could not read the sizes worldgen gives trees, sizing other mods' trees for planted ones: {0}", e.Message); }

        // Block types don't change any more, so they can be read from several threads at once.
        var blocks = sapi.World.Blocks;
        var results = new (bool changed, string line)[trees.Count];
        var time = System.Diagnostics.Stopwatch.StartNew();
        Parallel.For(0, trees.Count, i =>
        {
            var (code, cfg) = trees[i];
            try { results[i] = SizeOtherModsTree(code, cfg, SpeciesFit.Sizes(worldgen, code), id => blocks[id]); }
            catch (Exception e) { results[i] = (false, "could not be sized, left as it is: " + e); }
        });
        if (config.LogChanges) for (int i = 0; i < trees.Count; i++) log.Notification("[RealisticTreeHeights] {0}: {1}", trees[i].code, results[i].line);
        int changed = results.Count(r => r.changed);
        log.Notification("[RealisticTreeHeights] Trees from other mods: {0} sized as their real species, {1} left alone ({2:0.0} s).", changed, trees.Count - changed, time.Elapsed.TotalSeconds);
        return changed;
    }

    internal static (bool changed, string line) SizeOtherModsTree(AssetLocation code, TreeGenConfig cfg, (float min, float max) sizes, System.Func<int, Block> block)
    {
        string key = code.ToString();
        float typicalSize = (sizes.min + sizes.max) / 2f;
        var own = SpeciesFit.Measure(cfg, sizes, block);
        if (own is { Crown: > 0 } o) Measured[key] = (o.Crown, typicalSize);

        float? setHeight = PlayersOwn(config.Generators, Defaults.Factors, key), setCrown = PlayersOwn(config.CrownFactors, Defaults.CrownFactors, key);
        if (setHeight is { } f) setHeight = GameMath.Clamp(f * config.GlobalMultiplier, 0.1f, 20f);
        if (!config.RealisticWidths) setCrown = 1f;

        var parts = cfg.treeBlocks.logBlockCode.Path.Split('-'); // log-grown-beech-ud
        var match = species.Identify(code.Path, cfg.treeBlocks.logBlockCode.Domain, parts.Length > 2 ? parts[2] : "");
        string named = PlayersOwn(config.Species, key);
        if (named != null) match = IsNone(named) ? new(null, 1, "set to none in the config") : species.Find(named) is { } s ? new(s, 1, "set in the config") : match;

        if (match.Species == null && setHeight == null)
        {
            // Not a species we know. UnknownGeneratorFactor is there for players who want such trees taller too.
            if (named != null || match.How.StartsWith("a ") || Math.Abs(config.UnknownGeneratorFactor - 1f) < 0.001f || cfg.sizeMultiplier < config.UnknownMinSizeMultiplier)
                if (setCrown is null or 1f) return (false, $"left alone ({match.How})");
            setHeight = named == null && cfg.sizeMultiplier >= config.UnknownMinSizeMultiplier ? GameMath.Clamp(config.UnknownGeneratorFactor * config.GlobalMultiplier, 0.1f, 20f) : 1f;
        }

        bool safe = true;
        void Apply(float h, float c)
        {
            if (Math.Abs(h - 1f) > 0.001f) safe &= Lengthen(cfg, h, out _);
            if (Math.Abs(c - 1f) > 0.001f) WidenCrown(cfg, c);
        }
        var sp = match.Species;
        if (sp == null) setCrown ??= 1f;
        float height = (sp?.Height ?? 1f) * match.Share * config.GlobalMultiplier, crown = (sp?.Crown ?? 1f) * match.Share;
        var fit = SpeciesFit.Fit(cfg, height, crown, setHeight, setCrown, sizes, block, Apply);
        if (!fit.Fitted || !safe) return (false, $"{(sp == null ? "" : sp.Name + ", ")}left as it is: it can't be made bigger safely");
        Measured[key] = (fit.Crown, typicalSize);

        // A thick trunk, unless the mod's own is made of several already or its logs are thin ones.
        int columns = 0;
        if (config.RealisticWidths && cfg.trunks.Length == 1 && parts[0] == "log")
        {
            float diameter = PlayersOwn(config.TrunkDiameters, Defaults.TrunkDiameters, key) ?? (sp?.Trunk ?? 0f) * match.Share;
            if (diameter > 0) columns = AddTrunkColumns(key, cfg, diameter);
        }
        return (true, $"{(sp == null ? "not a known species" : $"{sp.Name} ({match.How})")}, height x{fit.HeightFactor:0.##}, crown x{fit.CrownFactor:0.##}{(columns > 0 ? $", {columns} extra trunk columns" : "")}: about {fit.Height:0} m tall, crown {fit.Crown:0} m");
    }

    /// <summary>A value the player set for a tree, or null if there is none or it is only the mod's default, which the config file lists too.</summary>
    private static float? PlayersOwn(Dictionary<string, float> configured, Dictionary<string, float> defaults, string key)
    {
        float? value = null;
        foreach (var kv in configured)
            if (new AssetLocation(kv.Key).ToString() == key && !(defaults.TryGetValue(key, out float def) && Math.Abs(def - kv.Value) < 0.001f)) value = kv.Value;
        return value;
    }

    private static string PlayersOwn(Dictionary<string, string> configured, string key)
    {
        foreach (var kv in configured) if (new AssetLocation(kv.Key).ToString() == key) return kv.Value;
        return null;
    }

    internal static bool Scale(AssetLocation code, TreeGenConfig cfg)
    {
        if (cfg.trunks == null || cfg.trunks.Length == 0) return false;
        string key = code.ToString();

        float factor;
        string reason;
        if (factors.TryGetValue(key, out factor))
        {
            reason = "configured";
            // The shrubs the mod doesn't change (dwarf birch, small sugar maple): a smaller dwarf birch places no blocks at all.
            if (Defaults.Factors.TryGetValue(key, out float def) && def == 1f && factor == 1f) return false;
            if (config.CompensateForOtherTreeMods && Defaults.Vanilla.TryGetValue(key, out var van))
            {
                // Height ~ sizeMultiplier / trunk widthloss. If another mod changed either one, aim for
                // the same final height as on an unmodified vanilla tree.
                float curLoss = TrunkLoss(cfg.trunks[0]);
                float relNow = cfg.sizeMultiplier / curLoss;
                float relVan = van.SizeMultiplier / van.TrunkWidthLoss;
                if (curLoss > 0 && relNow > 0 && Math.Abs(relNow / relVan - 1f) > 0.02f)
                {
                    factor *= relVan / relNow;
                    reason = "configured, adjusted for another tree mod";
                }
            }
        }
        else
        {
            if (cfg.sizeMultiplier < config.UnknownMinSizeMultiplier)
            {
                if (config.LogChanges) log.Notification("[RealisticTreeHeights] {0}: left alone (shrub-sized, sizeMultiplier {1})", key, cfg.sizeMultiplier);
                return false;
            }
            factor = config.UnknownGeneratorFactor;
            reason = "unknown generator, default factor";
        }

        factor *= config.GlobalMultiplier;
        factor = GameMath.Clamp(factor, 0.1f, 20f);
        if (Math.Abs(factor - 1f) < 0.001f) return false;
        if (!Lengthen(cfg, factor, out bool curved))
        {
            log.Warning("[RealisticTreeHeights] {0}: trunk uses widthlossCurve and can't be scaled safely, left alone.", key);
            return false;
        }
        if (config.LogChanges)
            log.Notification("[RealisticTreeHeights] {0}: height x{1:0.##} ({2}{3})", key, factor, reason, curved ? ", widthlossCurve set to 1" : "");
        return true;
    }

    /// <summary>Makes the trunks <paramref name="factor"/> times as long. False, and nothing changed, if that isn't safe.</summary>
    private static bool Lengthen(TreeGenConfig cfg, float factor, out bool curved)
    {
        // A widthlossCurve below 1 shrinks the loss step by step near the top of the trunk. With a
        // smaller widthloss such a trunk may never run out of width and grows to the engine's 5000-block
        // cap. So those trunks get widthlossCurve 1 and a plain widthloss that gives the same trunk length
        // at a typical size, and are then scaled like the rest.
        float lossDivisor = factor;
        curved = false;
        foreach (var trunk in cfg.trunks) curved |= trunk.widthlossCurve < 1f;
        if (curved)
        {
            var t0 = cfg.trunks[0];
            float loss = TrunkLoss(t0);
            float cw0 = 0.6f * cfg.sizeMultiplier * t0.widthMultiplier + cfg.sizeVar.avg;
            int steps = TrunkSteps(cw0, loss, t0.widthlossCurve, Math.Max(0f, t0.dieAt.avg));
            if (steps >= 5000 || cw0 <= 0) return false;
            lossDivisor = factor / ((cw0 / steps) / loss);
            foreach (var trunk in cfg.trunks) trunk.widthlossCurve = 1f;
        }

        // Only trunks[0]'s widthloss drives every trunk in the engine, but scale them all so the
        // values stay consistent for any code that reads them.
        foreach (var trunk in cfg.trunks)
        {
            trunk.widthloss /= lossDivisor;
            if (trunk.randomWidthLoss != null)
            {
                var r = trunk.randomWidthLoss; // may be shared with an inherited trunk: replace, don't edit
                trunk.randomWidthLoss = new NatFloat(r.avg / lossDivisor, r.var / lossDivisor, r.dist) { offset = r.offset / lossDivisor };
            }
        }
        return true;
    }

    /// <summary>
    /// Species-specific branching changes (see <see cref="Shapes"/>), for trees whose vanilla structure
    /// looks wrong once it is real size. Runs after the height change and before widths.
    /// </summary>
    internal static bool ShapeBeforeWidths(AssetLocation code, TreeGenConfig cfg)
    {
        if (!config.RealisticShapes) return false;
        string key = code.ToString();
        if (!Shapes.ApplyBeforeWidths(key, cfg)) return false;
        if (config.LogChanges) log.Notification("[RealisticTreeHeights] {0}: reshaped to the real species' form", key);
        return true;
    }

    /// <summary>
    /// The mod's own generators for trees the game's TreeGen can't shape right: generator code, a factory
    /// (original, its config, height scale, crown scale; null if it can't read the original) and the typical
    /// height in blocks.
    /// </summary>
    private static readonly (string key, System.Func<ITreeGenerator, TreeGenConfig, float, float, OwnTreeGenerator> create, float typical)[] OwnGenerators =
    {
        ("game:weepingwillow", (g, c, h, w) => WillowGenerator.TryCreate(g, c, h, w, SlimBranches(c)), WillowGenerator.TypicalHeight),
        ("game:englishoak", (g, c, h, w) => OakGenerator.TryCreate(g, c, h, w, SlimBranches(c)), OakGenerator.TypicalHeight),
    };

    /// <summary>The slim branch blocks of a tree's wood, or null if they are turned off or the wood has none.</summary>
    private static int[] SlimBranches(TreeGenConfig cfg)
    {
        var code = cfg?.treeBlocks?.logBlockCode;
        if (!config.SlimBranches || code == null || code.FirstCodePart() != "log") return null;
        return BlockTreeBranch.Ids(c => sapi.World.GetBlock(c), code.Path.Split('-') is { Length: > 2 } parts ? parts[2] : ""); // log-grown-oak-ud
    }

    /// <summary>
    /// Gives slim branches to every other tree the game's own generator grows, trees from other mods too as long as their
    /// wood is in the game's list of woods. Runs after everything that needs the generators as the game made them.
    /// </summary>
    private static int AddSlimBranches()
    {
        if (!config.SlimBranches) return 0;
        int count = 0;
        foreach (var key in new List<AssetLocation>(sapi.World.TreeGenerators.Keys))
        {
            if (sapi.World.TreeGenerators[key] is not TreeGen gen || configField.GetValue(gen) is not TreeGenConfig cfg || !SlimTreeGenerator.HasLimbs(cfg)) continue;
            var ids = SlimBranches(cfg);
            if (ids == null)
            {
                if (config.LogChanges) log.Notification("[RealisticTreeHeights] {0}: no branch blocks for its wood ({1}), keeps logs and leaves for limbs", key, cfg.treeBlocks.logBlockCode);
                continue;
            }
            sapi.World.TreeGenerators[key] = SlimTreeGenerator.TryCreate(gen, cfg, ids, !SlimTreeGenerator.MainLimbsOnly.Contains(key.ToString()));
            count++;
        }
        return count;
    }

    /// <summary>The mod's own generators size a tree by the game's sizeMultiplier. If another mod changed that, the tree would grow with it: this takes it back.</summary>
    internal static float UndoOtherMod(string key, TreeGenConfig cfg) =>
        config.CompensateForOtherTreeMods && cfg is { sizeMultiplier: > 0 } ? Defaults.Vanilla[key].SizeMultiplier / cfg.sizeMultiplier : 1f;

    /// <summary>
    /// Swaps in the mod's own generators (<see cref="OwnGenerators"/>). Runs after scaling; a generator that
    /// is already the mod's, or isn't the game's TreeGen, is left alone. A height or crown factor the player
    /// changed in the config scales the tree by its ratio to the mod's default.
    /// </summary>
    private static int ReplaceGenerators()
    {
        int count = 0;
        foreach (var (name, create, typical) in OwnGenerators)
        {
            var key = new AssetLocation(name);
            if (!sapi.World.TreeGenerators.TryGetValue(key, out var gen) || gen is not TreeGen tg) continue;
            var cfg = configField.GetValue(tg) as TreeGenConfig;
            float scale = config.GlobalMultiplier * Ratio(config.Generators, Defaults.Factors, name);
            float crown = config.RealisticWidths ? Ratio(config.CrownFactors, Defaults.CrownFactors, name) : 1f;
            scale *= UndoOtherMod(name, cfg);
            var own = create(tg, cfg, scale, crown);
            if (own == null)
            {
                log.Warning("[RealisticTreeHeights] {0}: couldn't read the game's generator, keeping it.", name);
                continue;
            }
            sapi.World.TreeGenerators[key] = own;
            count++;
            if (config.LogChanges) log.Notification("[RealisticTreeHeights] {0}: grown by the mod's own generator (about {1:0} m typical)", name, typical * config.GlobalMultiplier * Ratio(config.Generators, Defaults.Factors, name));
        }
        return count;
    }

    /// <summary>
    /// Registers the species the mod adds (<see cref="NewTrees"/>). Runs after every load of the game's
    /// generators, because they take their forest floor from those.
    /// </summary>
    private static void AddNewTrees()
    {
        foreach (var s in NewTrees.All)
        {
            var key = new AssetLocation(s.Code);
            sapi.World.TreeGenerators.TryGetValue(new AssetLocation(s.Source), out var source);
            source = SlimTreeGenerator.Unwrap(source);
            if (sapi.World.TreeGenerators.TryGetValue(key, out var existing))
            {
                if (existing is not AddedTreeGenerator mine) continue; // another mod already has a tree by this name
                if (ReferenceEquals(mine.Source, source)) continue;
            }
            float scale = config.GlobalMultiplier * Ratio(config.Generators, Defaults.Factors, s.Code);
            float crown = config.RealisticWidths ? Ratio(config.CrownFactors, Defaults.CrownFactors, s.Code) : 1f;
            var cfg = source is TreeGen ? WithOwnWood(s, configField.GetValue(source) as TreeGenConfig) : null;
            var own = cfg == null ? null : s.Form.Create(source, cfg, scale, crown);
            if (own == null)
            {
                log.Warning("[RealisticTreeHeights] {0}: not added, couldn't read {1}, the game's tree it is based on.", s.Code, s.Source);
                continue;
            }
            own.UseSlimBranches(SlimBranches(cfg));
            trunkLogs[s.Code] = cfg.treeBlocks.logBlockCode;
            sapi.World.TreeGenerators[key] = own;
            if (config.LogChanges) log.Notification("[RealisticTreeHeights] {0}: added (about {1:0} m typical)", s.Code, s.Form.TypicalHeight * scale);
        }
    }

    /// <summary>The config with a species' own blocks in place of the source tree's, or the config itself if those are missing.</summary>
    private static TreeGenConfig WithOwnWood(NewTrees.Species s, TreeGenConfig cfg)
    {
        if (cfg == null) return null;
        var blocks = s.OwnBlocks();
        foreach (var code in new[] { blocks.logBlockCode, blocks.leavesBlockCode, blocks.leavesBranchyBlockCode })
            if (sapi.World.GetBlock(code) == null)
            {
                log.Warning("[RealisticTreeHeights] {0}: block {1} is missing, using the wood of {2}.", s.Code, code, s.Source);
                return cfg;
            }
        if (blocks.otherLogBlockCode != null) blocks.otherLogChance = cfg.treeBlocks.otherLogChance;
        blocks.ResolveBlockNames(sapi, s.Code);
        return new TreeGenConfig { treeBlocks = blocks, Treetype = cfg.Treetype };
    }

    /// <summary>Harmony postfix on WgenTreeSupplier.LoadTrees: adds the mod's species to the trees worldgen picks from.</summary>
    private static void AfterLoadTrees(TreeGenProperties ___treeGenProps)
    {
        try
        {
            if (sapi == null || ___treeGenProps?.TreeGens == null) return;
            var added = NewTrees.Variants(Abundance, TerraGenConfig.seaLevel, sapi.WorldManager.MapSizeY);
            added.RemoveAll(t => !sapi.World.TreeGenerators.TryGetValue(t.Generator, out var gen) || gen is not AddedTreeGenerator);
            var all = new List<TreeVariant>(___treeGenProps.TreeGens);
            all.AddRange(added);
            ___treeGenProps.TreeGens = worldgenTrees = all.ToArray();
        }
        catch (Exception e) { log?.Error("[RealisticTreeHeights] Failed to add the mod's trees to world generation: {0}", e); }
    }

    /// <summary>The player's AddedTrees value for a species (1 if there is none).</summary>
    private static float Abundance(string key)
    {
        // The file can hold both "hinoki" (typed by the player) and "game:hinoki" (the default, written first): the last one counts.
        float value = 1f;
        foreach (var kv in config.AddedTrees) if (new AssetLocation(kv.Key).ToString() == key) value = kv.Value;
        return value;
    }

    /// <summary>The player's value for a generator divided by the mod's default (1 if either is missing).</summary>
    private static float Ratio(Dictionary<string, float> values, Dictionary<string, float> defaults, string key)
    {
        string shortKey = key.StartsWith("game:") ? key.Substring(5) : key;
        if (!values.TryGetValue(key, out float own) && !values.TryGetValue(shortKey, out own)) return 1f;
        if (!defaults.TryGetValue(key, out float def) || def <= 0 || Math.Abs(own - def) < 0.001f) return 1f;
        return GameMath.Clamp(own / def, 0.1f, 10f);
    }

    /// <summary>The part of a shape that depends on the crown factor. Runs after widths.</summary>
    internal static void ShapeAfterWidths(AssetLocation code, TreeGenConfig cfg)
    {
        if (!config.RealisticShapes) return;
        string key = code.ToString();
        float crown = 1f;
        if (config.RealisticWidths && crownFactors.TryGetValue(key, out float c) && c > 0) crown = GameMath.Clamp(c, 0.1f, 10f);
        Shapes.ApplyAfterWidths(key, cfg, crown);
    }

    // Extra trunk columns by level: the real diameter (m) at which a level appears, and its cells as
    // (x, z) offsets from the main trunk's block. 2x2, then a round 4-wide trunk, a full 4x4, and a
    // round 6-wide base. tools/sim.py uses the same table.
    private static readonly (float diameter, (int x, int z)[] cells)[] Levels =
    {
        (1.6f, new[] { (1, 0), (0, 1), (1, 1) }),
        (2.8f, new[] { (-1, 0), (-1, 1), (2, 0), (2, 1), (0, -1), (1, -1), (0, 2), (1, 2) }),
        (3.8f, new[] { (-1, -1), (2, -1), (-1, 2), (2, 2) }),
        (4.8f, new[] { (-2, 0), (-2, 1), (3, 0), (3, 1), (0, -2), (1, -2), (0, 3), (1, 3) }),
    };

    /// <summary>Wider crowns (longer branches) and thicker trunks. Runs after the height change.</summary>
    internal static bool ApplyWidths(AssetLocation code, TreeGenConfig cfg)
    {
        if (cfg.trunks == null || cfg.trunks.Length == 0) return false;
        string key = code.ToString();
        var parts = new List<string>();

        if (crownFactors.TryGetValue(key, out float crown) && crown > 0 && Math.Abs(crown - 1f) > 0.001f && cfg.branches != null)
        {
            crown = GameMath.Clamp(crown, 0.1f, 10f);
            int n = WidenCrown(cfg, crown);
            if (n > 0) parts.Add($"crown x{crown:0.##}");
        }

        if (trunkDiameters.TryGetValue(key, out float diameter) && diameter > 0)
        {
            int added = AddTrunkColumns(key, cfg, diameter);
            if (added > 0) parts.Add($"trunk {diameter:0.#} m ({added} extra columns)");
        }

        if (parts.Count == 0) return false;
        if (config.LogChanges) log.Notification("[RealisticTreeHeights] {0}: {1}", key, string.Join(", ", parts));
        return true;
    }

    /// <summary>Makes the branches <paramref name="crown"/> times as long. Returns how many kinds of branch it changed.</summary>
    private static int WidenCrown(TreeGenConfig cfg, float crown)
    {
        int n = 0;
        foreach (var b in cfg.branches)
        {
            // A curve below 1 shrinks the loss near the tip; a smaller loss could then never reach zero.
            if (b.widthlossCurve < 1f) continue;
            b.widthloss /= crown;
            if (b.randomWidthLoss != null)
            {
                var r = b.randomWidthLoss; // may be shared with an inherited branch: replace, don't edit
                b.randomWidthLoss = new NatFloat(r.avg / crown, r.var / crown, r.dist) { offset = r.offset / crown };
            }
            n++;
        }
        return n;
    }

    /// <summary>
    /// Adds trunk columns around the main trunk. The trunk width at the base of a typical tree stands
    /// for the configured real diameter; a level's columns place logs only while the trunk width is at
    /// least that level's share of it, so the trunk narrows with height and small trees stay thin.
    /// A tree that starts 2x2 stays 2x2 until it is well into the crown (see TrunkColumn).
    /// </summary>
    internal static int AddTrunkColumns(string key, TreeGenConfig cfg, float diameter)
    {
        var main = cfg.trunks[0];
        float typicalSize = Measured.TryGetValue(key, out var mine) ? mine.typicalSize : Defaults.TypicalSizes.TryGetValue(key, out float ts) ? ts : 0.6f;
        float typicalWidth = typicalSize * cfg.sizeMultiplier * main.widthMultiplier + cfg.sizeVar.avg;
        if (typicalWidth <= 0) return 0;

        int cx = (int)Math.Floor(main.dx), cz = (int)Math.Floor(main.dz);
        var used = new HashSet<(int, int)>();
        foreach (var t in cfg.trunks) used.Add(((int)Math.Floor(t.dx), (int)Math.Floor(t.dz)));

        var trunks = new List<TreeGenTrunk>(cfg.trunks);
        // The columns need to know how high the main trunk's logs went, so the main trunk is swapped for
        // a copy that records it. Only a plain TreeGenTrunk is swapped: another mod's subclass keeps its
        // own behaviour, and its columns just taper by width as before.
        MainTrunk record = null;
        if (main.GetType() == typeof(TreeGenTrunk))
        {
            record = new MainTrunk(main);
            trunks[0] = record;
        }
        for (int level = 0; level < Levels.Length; level++)
        {
            var (need, cells) = Levels[level];
            if (need > diameter * 3f) break; // even the largest trees of this kind never get that wide
            float minWidth = Math.Max(0.3f, need / diameter * typicalWidth);
            foreach (var (ox, oz) in cells)
            {
                var cell = (cx + ox, cz + oz);
                if (!used.Add(cell)) continue;
                // The 2x2 level holds on into the crown; wider levels still step in by width.
                trunks.Add(new TrunkColumn(main, record, cell.Item1 + 0.5f, cell.Item2 + 0.5f, minWidth, level == 0));
            }
        }
        int added = trunks.Count - cfg.trunks.Length;
        if (added == 0) return 0; // keep the original main trunk
        cfg.trunks = trunks.ToArray();
        return added;
    }

    private static float TrunkLoss(TreeGenTrunk t) => t.randomWidthLoss != null ? t.randomWidthLoss.avg : t.widthloss;

    /// <summary>Trunk length in blocks for a straight trunk, following TreeGen.growBranch's width loop.</summary>
    private static int TrunkSteps(float width, float loss, float curve, float dieAt)
    {
        int n = 0;
        while (width > 0 && n < 5000)
        {
            n++;
            width -= loss;
            if (curve + width / 20f < 1f) loss *= curve + width / 20f;
            if (width < dieAt) break;
        }
        return n;
    }

    /// <summary>
    /// Defaults that a newer version replaced: (config table, generator, old default). The config file
    /// holds every default it was first written with, so without this a changed default would never
    /// reach an existing install. A value still equal to its old default is updated, once per config file (see
    /// <see cref="TreeHeightConfig.ConfigVersion"/>); a value the player set themselves is kept.
    /// These rows are for files of version 0. When a default in factors.json or widths.json changes, raise
    /// <see cref="CurrentConfigVersion"/> and add the new rows with their own step in <see cref="UpdateConfig"/>.
    /// </summary>
    private static readonly (string table, string key, float old)[] SupersededDefaults =
    {
        // 0.6.0: recalibrated to the sizes worldgen really gives.
        ("Generators", "game:acacia", 1.89f),
        ("Generators", "game:baldcypress", 2.3f),
        ("Generators", "game:baldcypressswamp", 2.41f),
        ("Generators", "game:bristleconepine", 1.4f),
        ("Generators", "game:crimsonkingmaple", 1.74f),
        ("Generators", "game:deadacacia", 1.89f),
        ("Generators", "game:deadkapok", 2.5f),
        ("Generators", "game:deepforestlarch", 2.51f),
        ("Generators", "game:ebony", 2.28f),
        ("Generators", "game:englishoak", 2.7f),
        ("Generators", "game:fir", 2.86f),
        ("Generators", "game:greenspirecypress", 3.8f),
        ("Generators", "game:himalayanbirch", 4.31f),
        ("Generators", "game:japanesemaple", 1.48f),
        ("Generators", "game:kapok", 8.61f),
        ("Generators", "game:larch", 2.97f),
        ("Generators", "game:largekapok", 2.83f),
        ("Generators", "game:largekapok2", 1.88f),
        ("Generators", "game:mountainmaple", 0.83f),
        ("Generators", "game:mountainpine", 1.48f),
        ("Generators", "game:norwaymaple", 1.89f),
        ("Generators", "game:oldenglishoak", 1.68f),
        ("Generators", "game:oldkapok", 3.38f),
        ("Generators", "game:pricklymoses", 1.23f),
        ("Generators", "game:purpleheart", 2.91f),
        ("Generators", "game:redwoodpine", 2.44f),
        ("Generators", "game:riverbirch", 2.33f),
        ("Generators", "game:scotspine", 1.63f),
        ("Generators", "game:silverbirch", 1.95f),
        ("Generators", "game:sugarmaple", 3.96f),
        ("Generators", "game:truemulga", 3.96f),
        ("Generators", "game:vineykapok", 5.29f),
        ("Generators", "game:walnut", 2.26f),
        ("CrownFactors", "game:crimsonkingmaple", 1.48f),
        ("CrownFactors", "game:ebony", 1.17f),
        ("CrownFactors", "game:englishoak", 1.74f),
        ("CrownFactors", "game:kapok", 2.63f),
        ("CrownFactors", "game:norwaymaple", 2.5f),
        ("CrownFactors", "game:purpleheart", 1.31f),
        ("CrownFactors", "game:riverbirch", 1.9f),
        ("CrownFactors", "game:scotspine", 0.77f),
        ("CrownFactors", "game:silverbirch", 1.41f),
        ("CrownFactors", "game:sugarmaple", 1.58f),
        ("CrownFactors", "game:walnut", 1.5f),
    };

    /// <summary>Raise this when a default or the meaning of a setting changes, and add a step to UpdateConfig.</summary>
    private const int CurrentConfigVersion = 4;

    private static void UpdateOldDefaults(ICoreServerAPI api, string table, Dictionary<string, float> values, Dictionary<string, float> defaults)
    {
        foreach (var (t, key, old) in SupersededDefaults)
        {
            if (t != table || !defaults.TryGetValue(key, out float now)) continue;
            foreach (var k in new List<string>(values.Keys))
            {
                if (new AssetLocation(k).ToString() != key || Math.Abs(values[k] - old) > 0.001f) continue;
                values[k] = now;
                api.Logger.Notification("[RealisticTreeHeights] {0} {1}: old default {2} updated to {3}", table, k, old, now);
            }
        }
    }

    /// <summary>
    /// Up to 0.10 a factor of 1.0 was documented as "leave this tree as the game has it". That option is gone, so
    /// a tree set to 1.0 for that reason goes back to the mod's default. Trees of other mods have no default and
    /// keep their value.
    /// </summary>
    private static void DropUnchangedOption(ICoreServerAPI api, string table, Dictionary<string, float> values, Dictionary<string, float> defaults)
    {
        foreach (var k in new List<string>(values.Keys))
        {
            if (Math.Abs(values[k] - 1f) > 0.001f || !defaults.TryGetValue(new AssetLocation(k).ToString(), out float now) || now == 1f) continue;
            values[k] = now;
            api.Logger.Notification("[RealisticTreeHeights] {0} {1}: 1.0 no longer means the game's own tree, set to the default {2}", table, k, now);
        }
    }

    /// <summary>
    /// 1.23.0-rc.1 renamed the willow of the earlier pre-releases to weepingwillow, and gave the name willow to a new tree, the
    /// black willow. Values a player chose for the willow go along to the weeping willow; the black willow starts with the defaults.
    /// </summary>
    /// <remarks>
    /// The mod's own willow follows the ratio of a value to the default, and the weeping willow's defaults are for the size of a planted
    /// tree, so a value is converted to keep that ratio.
    /// </remarks>
    /// <param name="old">Every default the willow has had, the last one last.</param>
    private static void MoveWillow(ICoreServerAPI api, string table, Dictionary<string, float> values, Dictionary<string, float> defaults, params float[] old)
    {
        foreach (var k in new List<string>(values.Keys))
        {
            if (new AssetLocation(k).ToString() != "game:willow") continue;
            float value = values[k];
            values.Remove(k);
            if (Array.Exists(old, o => Math.Abs(o - value) < 0.001f)) continue;
            if (defaults.TryGetValue("game:weepingwillow", out float weeping)) value = (float)Math.Round(value * weeping / old[^1], 2);
            values["game:weepingwillow"] = value;
            api.Logger.Notification("[RealisticTreeHeights] {0} {1}: {2} now applies to the weeping willow, the game's new name for that tree", table, k, value);
        }
        if (defaults.TryGetValue("game:willow", out float now)) values["game:willow"] = now;
    }

    /// <summary>
    /// Brings a config file from an older version up to date. Only once: a player who later sets a value that
    /// happens to be an old default keeps it.
    /// </summary>
    internal static void UpdateConfig(ICoreServerAPI api, TreeHeightConfig cfg)
    {
        if (cfg.ConfigVersion >= CurrentConfigVersion) return;
        if (cfg.ConfigVersion < 3) // first, so that the steps below don't take an old willow value for one of the black willow
        {
            MoveWillow(api, "Generators", cfg.Generators, Defaults.Factors, 2.48f, 1.5f, 0.98f);
            MoveWillow(api, "CrownFactors", cfg.CrownFactors, Defaults.CrownFactors, 1.62f, 2.5f, 1.71f);
            MoveWillow(api, "TrunkDiameters", cfg.TrunkDiameters, Defaults.TrunkDiameters, 1.3f);
        }
        if (cfg.ConfigVersion < 1)
        {
            UpdateOldDefaults(api, "Generators", cfg.Generators, Defaults.Factors);
            UpdateOldDefaults(api, "CrownFactors", cfg.CrownFactors, Defaults.CrownFactors);
            UpdateOldDefaults(api, "TrunkDiameters", cfg.TrunkDiameters, Defaults.TrunkDiameters);
            // 0.4.1 spaced by the sum of both crowns at 0.8; 0.4.2 changed the rule, and 0.8 would space far too much.
            if (Math.Abs(cfg.CrownSpacing - 0.8f) < 0.001f)
            {
                cfg.CrownSpacing = new TreeHeightConfig().CrownSpacing;
                api.Logger.Notification("[RealisticTreeHeights] CrownSpacing: old default 0.8 updated to {0}", cfg.CrownSpacing);
            }
        }
        if (cfg.ConfigVersion < 2)
        {
            DropUnchangedOption(api, "Generators", cfg.Generators, Defaults.Factors);
            DropUnchangedOption(api, "CrownFactors", cfg.CrownFactors, Defaults.CrownFactors);
        }
        if (cfg.ConfigVersion < 4 && Math.Abs(cfg.UnknownGeneratorFactor - 2.5f) < 0.001f)
        {
            // Trees from other mods are sized by species since 0.14.0; the ones that aren't a known species stay as they are.
            cfg.UnknownGeneratorFactor = new TreeHeightConfig().UnknownGeneratorFactor;
            api.Logger.Notification("[RealisticTreeHeights] UnknownGeneratorFactor: old default 2.5 updated to {0}", cfg.UnknownGeneratorFactor);
        }
        cfg.ConfigVersion = CurrentConfigVersion;
    }

    private static TreeHeightConfig LoadConfig(ICoreServerAPI api)
    {
        TreeHeightConfig cfg = null;
        try { cfg = api.LoadModConfig<TreeHeightConfig>(ConfigFile); }
        catch (Exception e) { api.Logger.Error("[RealisticTreeHeights] Could not read ModConfig/{0}, using defaults: {1}", ConfigFile, e.Message); return new TreeHeightConfig(); }
        if (cfg == null)
        {
            cfg = new TreeHeightConfig { ConfigVersion = CurrentConfigVersion };
            api.StoreModConfig(cfg, ConfigFile);
        }
        cfg.Generators ??= new Dictionary<string, float>();
        cfg.CrownFactors ??= new Dictionary<string, float>();
        cfg.TrunkDiameters ??= new Dictionary<string, float>();
        cfg.Species ??= new Dictionary<string, string>();
        cfg.AddedTrees ??= new Dictionary<string, float>();
        UpdateConfig(api, cfg);
        // Write the file back so settings added in a newer version show up in it.
        try { api.StoreModConfig(cfg, ConfigFile); } catch (Exception e) { api.Logger.Warning("[RealisticTreeHeights] Could not update ModConfig/{0}: {1}", ConfigFile, e.Message); }
        return cfg;
    }
}
