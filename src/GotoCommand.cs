using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.ServerMods.NoObf;

namespace RealisticTreeHeights;

/// <summary>
/// <c>/rt goto &lt;tree&gt; [km]</c>: teleports the player to the nearest tree of a kind, found by <see cref="TreeSearch"/>. From the
/// server console, which has no player to move, it searches around the world's spawn and only reports.
/// </summary>
public class GotoCommand
{
    private const int DefaultKm = 4, MaxKm = 16, ReportEverySeconds = 20;

    private readonly ICoreServerAPI sapi;
    private readonly System.Func<TreeVariant[]> worldgenTrees;
    private readonly System.Func<string, AssetLocation> logOf;
    private readonly MangroveCoast coast;
    private TreeSearch search;

    /// <param name="worldgenTrees">The list world generation picks trees from, the mod's own species included.</param>
    /// <param name="logOf">The log a generator builds its trunk of, or null if it isn't a tree of logs (bamboo, tree fern).</param>
    public GotoCommand(ICoreServerAPI api, System.Func<TreeVariant[]> worldgenTrees, System.Func<string, AssetLocation> logOf, MangroveCoast coast)
    {
        sapi = api;
        this.worldgenTrees = worldgenTrees;
        this.logOf = logOf;
        this.coast = coast;
        api.ChatCommands.GetOrCreate("rt")
            .WithDescription("Realistic Tree Heights")
            .RequiresPrivilege(Privilege.tp)
            .BeginSubCommand("goto")
                .WithDescription($"Teleports you to the nearest tree of a kind, within {DefaultKm} km or the distance you add (up to {MaxKm}). Land nobody has seen yet is created where it looks. Without a tree: lists them")
                .WithExamples("/rt goto mangrove", "/rt goto mangrove 16", "/rt goto redwood 8")
                .WithArgs(api.ChatCommands.Parsers.OptionalAll("tree and km"))
                .HandleWith(Goto)
            .EndSubCommand();
    }

    private TextCommandResult Goto(TextCommandCallingArgs args)
    {
        var words = ((args[0] as string) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        int km = DefaultKm;
        if (words.Count > 0 && int.TryParse(words[^1].ToLowerInvariant().Replace("km", ""), out int typed))
        {
            km = typed;
            words.RemoveAt(words.Count - 1);
        }
        var all = Kinds();
        if (all.Count == 0) return TextCommandResult.Error("This world's generator plants no trees.");
        if (words.Count == 0) return TextCommandResult.Success("Trees: " + string.Join(", ", all.Select(Path).OrderBy(p => p)) + ".\nA part of a name works too: /rt goto mangrove finds both kinds.");
        if (km is < 1 or > MaxKm) return TextCommandResult.Error($"The distance can be 1 to {MaxKm} km.");

        string asked = string.Concat(words).ToLowerInvariant().Replace("-", "");
        var wanted = Match(all, asked);
        if (wanted.Count == 0)
            return TextCommandResult.Error(sapi.World.TreeGenerators.Keys.Any(k => k.Path.Replace("-", "") == asked)
                ? $"No {Name(asked)} grows in the wild here: world generation doesn't plant it. /wgen tree {asked} 1 grows one where you look."
                : $"No tree called \"{string.Join(" ", words)}\" grows in the wild here. /rt goto lists the trees.");

        var logs = wanted.ToDictionary(c => c, Logs);
        var shared = wanted.Where(c => all.Any(o => o != c && Equals(logOf(o), logOf(c)))).ToHashSet();
        var player = args.Caller.Player as IServerPlayer;
        if (player?.Entity != null && player.Entity.Pos.Dimension != 0) return TextCommandResult.Error("This only works in the normal world.");
        var centre = player?.Entity?.Pos.AsBlockPos ?? sapi.World.DefaultSpawnPosition.AsBlockPos;
        int group = args.Caller.FromChatGroupId;
        void Say(string text)
        {
            sapi.Logger.Notification("[RealisticTreeHeights] {0}", text);
            if (player?.ConnectionState == EnumClientState.Playing) player.SendMessage(group, text, EnumChatType.CommandSuccess);
        }

        bool replaced = search is { Running: true };
        search?.Cancel();
        string name = Name(asked);
        var places = new TreePlaces(sapi, worldgenTrees(), coast, wanted);
        TreeSearch mine = null;
        mine = search = new TreeSearch(sapi, centre, km * 1000, logs, shared, places, s => Done(s, player, centre, km, name, wanted, Say));
        void Report(float _)
        {
            if (!mine.Running) return;
            Say($"Still looking for {name} ({mine.Seconds:0} s). I have read the maps out to {mine.Mapped / 1000:0.0} km and checked {mine.Tries} {(mine.Tries == 1 ? "place" : "places")} for trees.");
            sapi.Event.RegisterCallback(Report, ReportEverySeconds * 1000);
        }
        sapi.Event.RegisterCallback(Report, ReportEverySeconds * 1000);
        sapi.Event.EnqueueMainThreadTask(mine.Start, "realistictreeheights-goto");
        return TextCommandResult.Success($"Looking for the nearest {name} within {km} km{(replaced ? ", instead of the last search" : "")}. This can take a minute or more.");
    }

    private void Done(TreeSearch s, IServerPlayer player, BlockPos centre, int km, string name, List<string> wanted, Action<string> say)
    {
        if (s.Result is not { } found)
        {
            say(WhyNone(s, centre, km, name, wanted));
            return;
        }
        var at = found.Tree.ToLocalPosition(sapi);
        string what = found.Exact ? $"Found: {Name(Path(found.Code))}"
            : $"Found a tree of {logOf(found.Code).Path.Split('-').ElementAtOrDefault(2)} wood, which may be {name} or a relative. I can't tell which: the land is from before you last started the world, or another mod planted the tree";
        say($"{what}, {Away(centre, found.Tree)}, at {at.X}, {at.Y}, {at.Z} ({s.Seconds:0} s).");
        if (player?.Entity == null || player.ConnectionState != EnumClientState.Playing) return;
        player.Entity.TeleportTo(Beside(found.Tree, player.Entity.Pos));
    }

    private string WhyNone(TreeSearch s, BlockPos centre, int km, string name, List<string> wanted)
    {
        var p = s.Places;
        string farther = km < MaxKm ? $" Try a larger distance, such as /rt goto {name.Replace(" ", "")} {MaxKm}." : " Try again from farther away.";
        string none = $"No {name} found within {km} km. ";
        if (p.Coldest > p.Warmest) return none + "The game gave no climate for this land.";

        if (s.Tries > 0)
            return none + $"{s.Tries} {(s.Tries == 1 ? "place" : "places")} looked right, but there was none{(s.OldTries > 0 ? $"; {s.OldTries} of those were created before you last started the world, maybe without this mod" : "")}.{(s.GaveUp ? " There are more places I didn't get to." : "")}{farther}";
        if (wanted.TrueForAll(c => c is MangroveCoast.Red or MangroveCoast.Black))
        {
            if (p.Warmest < MangroveCoast.MinTemp)
                return none + $"They need a sea coast with a yearly average of {MangroveCoast.MinTemp} °C or more, and the warmest place in range has {p.Warmest} °C ({Away(centre, p.WarmestAt)})." + farther;
            if (p.WarmestCoast == int.MinValue) return none + "They grow along the sea, and there is no sea coast in range." + farther;
            if (p.WarmestCoast < MangroveCoast.MinTemp)
                return none + $"They need a coast with a yearly average of {MangroveCoast.MinTemp} °C or more, and the warmest coast in range has {p.WarmestCoast} °C ({Away(centre, p.WarmestCoastAt)})." + farther;
            return none + "The warm coasts in range are cliffs, sandy beaches or open stretches." + farther;
        }
        var climates = worldgenTrees().Where(v => wanted.Contains(v.Generator.ToString())).ToList();
        string needs = string.Join(", or ", climates.Select(v => $"{v.MinTemp} to {v.MaxTemp} °C with {Percent(v.MinRain)} to {Percent(v.MaxRain)}% rain").Distinct());
        return none + $"It needs a yearly average of {needs}, and the right height, soil and forest. The land in range, at sea level, has about {p.Coldest} to {p.Warmest} °C with {Percent(p.Driest)} to {Percent(p.Wettest)}% rain." + farther;
    }

    private static int Percent(int rain) => (int)Math.Round(rain / 2.55);

    /// <summary>Every tree that world generation plants, by generator code.</summary>
    private List<string> Kinds()
    {
        var kinds = (worldgenTrees() ?? Array.Empty<TreeVariant>()).Where(v => v.Weight > 0).Select(v => v.Generator.ToString()).ToList();
        if (coast != null) kinds.AddRange(new[] { MangroveCoast.Red, MangroveCoast.Black }.Where(coast.Plants));
        return kinds.Distinct().Where(c => Logs(c).Count > 0).ToList();
    }

    private static List<string> Match(List<string> all, string asked)
    {
        string Plain(string code) => Path(code).Replace("-", "");
        var exact = all.Where(c => Plain(c) == asked || c == asked).ToList();
        if (exact.Count > 0) return exact;
        // The game calls its redwood "redwoodpine", but it is no pine.
        return all.Where(c => Plain(c).Contains(asked) && !(asked == "pine" && c == "game:redwoodpine")).ToList();
    }

    private HashSet<int> Logs(string code)
    {
        var log = logOf(code);
        if (log == null) return sapi.World.SearchBlocks(new AssetLocation(new AssetLocation(code).Domain, Path(code).Replace("-trunk", "") + "-*")).Select(b => b.Id).ToHashSet();
        // log-grown-oak-ud: the trunk can also have the wood's other logs (resin, the redwood's quarters).
        string wood = log.Path.Split('-').ElementAtOrDefault(2);
        return sapi.World.Blocks.Where(b => b.Code != null && b.Code.Domain == log.Domain && b.Code.Path.StartsWith("log") && b.Code.Path.Split('-') is { Length: > 2 } parts && parts[1] is "grown" or "resin" && b.Code.Path.Split('-')[2] == wood)
            .Select(b => b.Id).ToHashSet();
    }

    private static string Path(string code) => new AssetLocation(code).Path;

    private static readonly string[] Nouns = { "mangrove", "oak", "pine", "birch", "maple", "kapok", "cypress", "larch", "acacia", "willow", "fir", "sequoia", "moses" };

    /// <summary>"redmangrove" as people write it: "red mangrove".</summary>
    private static string Name(string path)
    {
        foreach (string noun in Nouns)
            if (path.Length > noun.Length && path.EndsWith(noun) && path != "baldcypress") return path[..^noun.Length] + " " + noun;
        return path;
    }

    private static string Away(BlockPos from, BlockPos to)
    {
        double dx = to.X - from.X, dz = to.Z - from.Z, distance = Math.Sqrt(dx * dx + dz * dz);
        string[] winds = { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" };
        string wind = winds[(int)Math.Round(Math.Atan2(dx, -dz) / (Math.PI / 4) + 8) % 8];
        return distance < 1000 ? $"{distance:0} blocks to the {wind}" : $"{distance / 1000:0.0} km to the {wind}";
    }

    /// <summary>A place to stand near the trunk, facing it: on dry ground if there is any, else in the water, else on top of the tree.</summary>
    private EntityPos Beside(BlockPos tree, EntityPos like)
    {
        var blocks = sapi.World.BlockAccessor;
        var pos = new BlockPos(0);
        bool Free(int x, int y, int z, bool dry)
        {
            var b = blocks.GetBlock(pos.Set(x, y, z), BlockLayersAccess.Solid);
            return b.GetCollisionBoxes(blocks, pos) is not { Length: > 0 } && (!dry || !blocks.GetBlock(pos, BlockLayersAccess.Fluid).IsLiquid());
        }
        EntityPos Stand(int x, int y, int z)
        {
            var p = like.Copy();
            p.SetPos(x + 0.5, y + 0.1, z + 0.5);
            p.Motion.Set(0, 0, 0);
            p.Yaw = (float)Math.Atan2(tree.X - x, tree.Z - z);
            return p;
        }
        foreach (bool dry in new[] { true, false })
            for (int r = 5; r <= 14; r++)
                for (int a = 0; a < 16; a++)
                {
                    int x = tree.X + (int)Math.Round(r * Math.Cos(a * Math.PI / 8)), z = tree.Z + (int)Math.Round(r * Math.Sin(a * Math.PI / 8));
                    int y = blocks.GetTerrainMapheightAt(pos.Set(x, 0, z)) + 1;
                    if (y <= 1 || Math.Abs(y - tree.Y) > 12) continue;
                    if (!dry) while (blocks.GetBlock(pos.Set(x, y, z), BlockLayersAccess.Fluid).IsLiquid() && y < tree.Y + 12) y++;
                    if (Free(x, y, z, dry) && Free(x, y + 1, z, dry)) return Stand(x, y, z);
                }
        return Stand(tree.X, blocks.GetRainMapHeightAt(pos.Set(tree.X, 0, tree.Z)) + 1, tree.Z);
    }
}
