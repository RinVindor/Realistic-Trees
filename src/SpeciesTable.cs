using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace RealisticTreeHeights;

/// <summary>
/// Real species and their sizes, and which of them a tree from another mod is. The table is
/// assets/realistictreeheights/config/species.json. A tree is known by the name of its generator ("beech"), or else by
/// the name of its wood. Every part of the name must be a known word, so that "helmwood" isn't an elm and
/// "moonoak" isn't an oak: a name that isn't understood whole is taken for a made-up tree, which keeps its own size.
/// </summary>
public class SpeciesTable
{
    public class Species
    {
        [JsonProperty("species")] public string Name;
        /// <summary>Metres. 0: never becomes a tree, so it is left alone.</summary>
        [JsonProperty("height")] public float Height;
        [JsonProperty("crown")] public float Crown;
        [JsonProperty("trunk")] public float Trunk;
        [JsonProperty("names")] public string[] Names = Array.Empty<string>();
        [JsonProperty("source")] public string Source;
    }

    /// <summary>What a tree was recognised as. Species is null if it should be left alone, for the reason in How.</summary>
    /// <param name="Share">The part of the species' size it gets: below 1 for a mod's young trees.</param>
    public readonly record struct Match(Species Species, float Share, string How);

    [JsonProperty("youngShare")] public float YoungShare = 0.6f;
    [JsonProperty("youngNames")] public string[] YoungNames = Array.Empty<string>();
    [JsonProperty("leaveAlone")] public string[] LeaveAlone = Array.Empty<string>();
    [JsonProperty("ignored")] public string[] Ignored = Array.Empty<string>();
    [JsonProperty("species")] public Species[] All = Array.Empty<Species>();

    private readonly Dictionary<string, Species> byName = new();
    private string[] longestFirst;

    public static SpeciesTable Parse(string json)
    {
        var table = JsonConvert.DeserializeObject<SpeciesTable>(json);
        foreach (var s in table.All)
        {
            table.byName[Letters(s.Name)] = s;
            foreach (var n in s.Names) table.byName[n.Contains(':') ? n : Letters(n)] = s;
        }
        table.longestFirst = table.byName.Keys.Where(n => !n.Contains(':')).OrderByDescending(n => n.Length).ThenBy(n => n, StringComparer.Ordinal).ToArray();
        return table;
    }

    /// <summary>The species a player named in the config: a species or any name in the table. Null if there is none.</summary>
    public Species Find(string name) => byName.TryGetValue(Letters(name), out var s) ? s : null;

    /// <param name="generator">The generator's path, such as "beech" or "trees/beechfromsapling".</param>
    /// <param name="woodDomain">The mod its logs are from.</param>
    /// <param name="wood">The wood its logs are of.</param>
    public Match Identify(string generator, string woodDomain, string wood)
    {
        string name = Letters(generator.Substring(generator.LastIndexOf('/') + 1));
        wood = Letters(wood);
        foreach (string word in LeaveAlone) if (name.Contains(word)) return new(null, 1, $"a {word}");

        foreach (string own in new[] { name, wood })
            if (own != "" && byName.TryGetValue(woodDomain + ":" + own, out var s)) return Found(s, 1, "by its entry for " + woodDomain);
        if (Read(name, out var found, out bool young)) return Found(found, young ? YoungShare : 1, "by its name");
        // The game's own woods say little: a made-up tree may well be given oak logs.
        if (woodDomain != "game" && Read(wood, out found, out bool youngWood)) return Found(found, IsYoung(name) || youngWood ? YoungShare : 1, "by its wood, " + wood);
        return new(null, 1, "no real species by that name");
    }

    private static Match Found(Species s, float share, string how) => s.Height > 0 ? new(s, share, how) : new(null, 1, s.Name + ", which never becomes a tree");

    private bool IsYoung(string name) => YoungNames.Any(name.StartsWith);

    /// <summary>Reads a name as a species with known words before or after it. The longest species name wins ("redcedar", not "cedar").</summary>
    private bool Read(string name, out Species species, out bool young)
    {
        young = false;
        species = null;
        if (name == "") return false;
        if (byName.TryGetValue(name, out species)) return true;
        foreach (string n in longestFirst)
        {
            for (int at = name.IndexOf(n, StringComparison.Ordinal); at >= 0; at = name.IndexOf(n, at + 1, StringComparison.Ordinal))
            {
                young = false;
                if (!KnownWords(name.Substring(0, at), ref young) || !KnownWords(name.Substring(at + n.Length), ref young)) continue;
                species = byName[n];
                return true;
            }
        }
        young = false;
        return false;
    }

    private bool KnownWords(string rest, ref bool young)
    {
        if (rest == "") return true;
        foreach (string w in YoungNames)
            if (rest.StartsWith(w, StringComparison.Ordinal) && KnownWords(rest.Substring(w.Length), ref young)) return young = true;
        foreach (string w in Ignored)
            if (rest.StartsWith(w, StringComparison.Ordinal) && KnownWords(rest.Substring(w.Length), ref young)) return true;
        return false;
    }

    private static string Letters(string s) => s == null ? "" : new string(s.ToLowerInvariant().Where(char.IsLetter).ToArray());
}
