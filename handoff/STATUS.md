# Status

Updated 2027-01-02. Update this file at the end of every session.

## Start here

- `main` holds all finished work. No feature branch has anything `main` lacks, so branch from `main`.
- 2026-12-31: a fresh cloud session followed stage 01 with the server downloads. `main` built without warnings against 1.22.7 and
  1.23.0-rc.1, and EngineCheck (300 trees) passed on both.
- Nothing is half-done. What's left is the user's look in game (Open, below) and whatever they ask for next.
- Two Claude projects of the user's work on this repo. Fetch and list the pull requests before you pick a version number.

## Versions

Newest first. The version on `main` is the one in `modinfo.json`.

| Version | Date | Contents |
| --- | --- | --- |
| 0.20.0 | 2027-01-02 | Renamed to Realistic Trees (zip and mod list; ids unchanged). The game's trees with slim branches carry about as many vines as the game would put on a tree that size (`SlimTreeGenerator.HangVines`). The user asked for kapoks and black willows; those were already back to it since 0.19.0's branchy leaves, but the viney kapok had under a third and many others half to three quarters. Table in EngineCheck (`VineCheck.RunAll`) |
| 0.19.1 | 2027-01-02 | The old English oak's trunks no longer arch over and hang down bare (seen by the user in 0.19.0, there since 0.10.0): they end where they start to come down, in leaves (`SlimTreeGenerator.EndBeforeItHangs`). Other limbs are leaves from 3 blocks below their highest point |
| 0.19.0 | 2027-01-02 | Fewer slim branches: each tree has a few heavy limbs like the oak's with up to two forks each, and everything smaller is leaves (`SlimTreeGenerator.AddLimbs`). The user found 0.10.0's branches too many, and picked a style per species from a 3D comparison. Built on 0.18.0 |
| 0.18.0 | 2027-01-02 | `/rt goto <tree> [km]` teleports to the nearest wild tree of a kind, mangroves included (`src/GotoCommand.cs`), and says why when there is none. The user asked for it to check that mangroves grow. Built on 0.17.0. Not tried by a player yet |
| 0.17.0 | 2027-01-02 | Leaves mangroves to the user's Realistic World mod on the land it marks (`MangroveCoast.PlantedByOtherKey`), and plants them itself everywhere else. The added trees' height limits follow the sea where Realistic World puts it lower (`NewTrees.HeightShare`). Built on 0.15.1; 0.16.0 is the `/rt goto` work |
| 0.15.1 | 2027-01-02 | Clicking an item in the creative inventory gives that item again: the added woods are in the client's list of woods too, not only the server's (`src/AddedWood.cs`). Built on 0.15.0 |
| 0.15.0 | 2027-01-02 | 0.13.0 and 0.14.0 together, in one zip. No other change |
| 0.14.0 | 2027-01-02 | Trees from other mods get the real size of their species from a table of 138 (`src/SpeciesTable.cs`, `species.json`), whichever mod adds them; the rest are left alone (`UnknownGeneratorFactor` 2.5 -> 1, `ConfigVersion` 4). The mod's own oak and weeping willow no longer grow too tall with a mod that already enlarged them. Built on 0.12.1; 0.13.0 is the slopes work |
| 0.13.0 | 2027-01-02 | Trunks reach the ground on slopes, and worldgen leaves out trees that would hang over a cliff (`src/TrunkFoot.cs`, `SlopeCheck.cs`). The user chose this over raising the soil or keeping the cliff trees. Built on 0.12.1 |
| 0.12.1 | 2027-01-02 | 0.12.0 with 0.11.4's `modinfo.json` fix. A test zip of 0.12.0 without it went to the user |
| 0.12.0 | 2027-01-02 | The oak has vines and trunk moss, the weeping willow trunk moss (`src/TreeGrowths.cs`), at the game's chances. Check for both in EngineCheck (`VineCheck.cs`) |
| 0.11.4 | 2027-01-02 | No more "This mod requests game version 1.22.0" warning in the 1.23 mod list: `modinfo.json` asks for game `*`. No code change |
| 0.11.3 | 2026-12-30 | For 1.23.0-rc.1: the mod's willow generator now grows `weepingwillow`, the new black willow (`willow`) has its own factors, `IfAboveSize` works with slim branches, black willow trunks fall together, the weeping willow's leaves fall with it, and names and seed chances follow rc.1. `ConfigVersion` 3 |
| 0.11.2 | 2026-12-26 | A factor of 1.0 no longer means "keep the game's own tree" (user's call: the mod's trees should be the only ones). Config files with such values go back to the defaults once (`ConfigVersion` 2) |
| 0.11.0 | 2026-12-25 | Sugi, hinoki, momi fir and giant sequoia have their own wood, leaves, seeds and saplings, as the mangroves do (`src/AddedWood.cs`, which was `MangroveWood.cs`). Tree shapes unchanged |
| 0.10.1 | 2026-12-25 | For 1.23.0-pre5: names for the mangrove pans and windmill sails, and slim branches drop seeds as often as the game's branchy leaves (they gave 5% for every species). No code change |
| 0.10.0 | 2026-12-24 | `SlimBranches` for every species with limbs, the added species and other mods' trees too (`src/SlimTreeGenerator.cs`). Heights and crowns unchanged |
| 0.9.0 | 2026-12-24 | `SlimBranches` (on by default): the English oak has slim branch blocks to stand on and jump between, and a full-width trunk for two thirds of its height (`src/TreeBranch.cs`, `src/SlimLimbs.cs`). The user picked this shape from a 3D concept, for branch jumping in their Shinobi Arts mod |
| 0.8.0 | 2026-12-24 | The mangroves have their own wood, leaves, seeds and saplings (`src/MangroveWood.cs`, now `src/AddedWood.cs`; `tools/gen_wood.py`), and their logs make tannin. Players now need the mod too. Built on 0.7.0 |
| 0.7.0 | 2026-12-24 | Red and black mangroves (`src/MangroveGenerator.cs`, `src/MangroveCoast.cs`): warm sea coasts, and red ones in tropical fresh water. Built on 0.6.0 |
| 0.6.0 | 2026-12-23 | Heights and crowns recalibrated to the sizes worldgen really gives (many were 10-60% too tall in game, a few too short). Calibration now runs in EngineCheck, which fails when a height is off. `ConfigVersion`: old defaults in a config file are updated once |
| 0.5.0 | 2026-12-23 | Four added species: sugi, hinoki, momi fir, giant sequoia (`src/NewTrees.cs`, `src/ConiferGenerator.cs`), in worldgen and `/wgen tree`; `AddedTrees` config. Built on 0.4.3 |
| 0.4.3 | 2026-12-23 | The mod's oaks and willows fall in one piece when chopped: numbered leaves per tree, no logs hanging from leaves. Chop test in EngineCheck |
| 0.4.2 | 2026-12-17 | Spacing loosened after the user found 0.4.1 too sparse and even: random tolerance per tree, spaced by the smaller crown, default 0.55 (~340 trees/ha, ~80 big, as in European old growth) |
| 0.4.1 | 2026-12-17 | `CrownSpacing` (default 0.8): worldgen trees spaced by crown size (`src/Spacing.cs`). Dense forest goes from about 680 to 115 trees per ha. User noticed real-size crowns merging |
| 0.4.0 | 2026-12-17 | Own English oak generator (`src/OakGenerator.cs`): short trunk, heavy twisting limbs, broad lumpy crown about as wide as tall. Shared base `src/OwnTreeGenerator.cs`; willow output unchanged |
| 0.3.0 | 2026-12-16 | Own willow generator (`src/WillowGenerator.cs`) replaces the game's willow: short trunk, arching limbs, domed crown, hanging curtains. User chose this over voxelized 3D models or more TreeGen tuning |
| 0.2.3 | 2026-12-15 | Existing configs pick up changed defaults (`SupersededDefaults`); 0.2.2 in game still used the old willow factors from the saved config |
| 0.2.2 | 2026-12-15 | `RealisticShapes` (on by default): willow reshaped to a short trunk under a domed weeping crown (`src/Shapes.cs`); willow factors hand-set (height 1.5, crown 2.5) |
| 0.2.1 | 2026-12-15 | 2x2 trunks hold until halfway into the crown |
| 0.2.0 | 2026-12-15 | `RealisticWidths` (on by default): wider crowns via `CrownFactors`, thick trunks via `TrunkDiameters` |
| 0.1.0 | 2026-12-14 | Realistic heights for all vanilla trees, unknown-generator scaling, compensation for other tree mods |

Zips are build output, not in git, and there are no GitHub releases: build one from `main` (stage 02). There was also an early 0.11.1
zip without the conifer woods: don't use it.

## Decisions and feedback from the user

- **Wanted:** trees close to 1:1 with real ones. The mod's trees should be the only ones, so there is no "keep the game's tree" value (0.11.2).
- **Own generator per species** was chosen over voxelized 3D models and over more tuning of the game's generator. A later idea of
  theirs: use 3D models as reference shapes.
- **Willow:** they saw 0.3.0 in game and like it. Done, unless rc.1's changes look wrong.
- **Oak:** they picked the tall trunk with angled slim limbs from a concept, tried it in game (0.9.0) and said it looks solid.
- **Conifers:** the game's own are close enough to real; leave their shapes alone.
- **Spacing:** 0.4.1 was "too much and too consistent; some overlap is fine", so 0.4.2 follows old-growth data.
- **Slim branches** exist so that players of the user's Shinobi Arts mod can leap from branch to branch. With 0.9.0, 87 leaps landed. The user finds
  that acceptable and hasn't asked for other spacing or limb lengths. What that mod relies on is in
  [`_shared/mod-internals.md`](_shared/mod-internals.md), "Slim branches".
- **How many branches:** with every limb as bare wood (0.10.0) there were "too many". Large species should have limbs like the oak's, small sprouting
  branches should be leaves (0.19.0). Their picks: oak-style for most, main limbs only for the bristlecone pine, kapok, large kapok and old kapok,
  leafy twigs on the English oak, no change for the weeping willow and the mangroves.
- **Game updates:** when the user pastes Vintage Story release notes without a question, they want the mod checked against that version and
  whatever breaks fixed.
- **Name:** Realistic Trees since 0.20.0, in the zip's file name (`RealisticTrees_<version>.zip`) and the game's mod list, "since it does several things now". The mod id,
  the block codes, the DLL and the config file keep `realistictreeheights`, because worlds and settings depend on them. An old `RealisticTreeHeights_*.zip`
  in `Mods` has to be deleted: the new name doesn't replace it.
- **Mod portal:** no release yet; that's the user's call.

## Verified

- 0.19.1 on 1.22.7 and 1.23.0-rc.1 (2027-01-02): EngineCheck (100 trees) passes, with a new check for limbs that hang down. Not run on a server.
- 0.19.0 on 1.22.7 and 1.23.0-rc.1 (2027-01-02): EngineCheck (300 trees) passes. Chopping leaves no more behind than in 0.17.0. A server of each
  generated 126 chunk columns and grew every species, with no errors in the log and every slim branch joined to a trunk or another branch.
- 0.17.0 (2027-01-02): servers of 1.22.7 and 1.23.0-rc.1 with a stand-in that marks every other 2x2 chunk columns: no mangrove of ours on
  1341 marked columns, over 600 on the 1340 others, and the stand-in's own trees grow. 1.22.7 with Realistic World 0.9.83 (no mark yet), 384 high,
  sea at 110: coast mangroves grow at the sea, and the game picks red mangroves in shallow tropical water again (0 of 5000 before).
  With the real Realistic World 0.9.84 (its PR 78) on 1.22.7 and 1.23.0-rc.1, on a warm coast of a 384-high world (seed 217953208, around 548096, 527104):
  all columns marked, over 720 of our mangroves grown by Realistic World on each version, none by this mod, and no kapok ones.
- 0.15.1 on 1.22.7 and 1.23.0-rc.1 (2027-01-02): on a server of each, the creative inventory was filled a second time as a client does it (a client asset
  manager, the mod's client-side loading, the game's own code). Both lists match in every tab. With 0.15.0, rc.1 had 21,785 wrong slots in General (from slot
  305), Decorative, Items, Mechanics and Tools, and 1.22.7 had 12,152 in General and Decorative. No real client was run.
- 0.15.0 on 1.22.7 and 1.23.0-rc.1 (2027-01-02): EngineCheck (300 trees) passes, slopes included. A 1.22.7 server on the world where 65 of 218 wide trunks
  hung in the air had none left among 207 in the same area, and an rc.1 server had none among 123 (both with 0.13.0's code). Shrubs the mod leaves
  alone, like the small sugar maple, can still lean over a drop.
- 0.14.0 on 1.22.7 and 1.23.0-rc.1 (2027-01-02): EngineCheck (300 trees) passes, and a server of each started with Wildcraft: Trees and Shrubs
  (89 generators: 80 sized, 9 shrubs left alone). No chunks were generated with Wildcraft.
- 0.11.3 on 1.22.7 and 1.23.0-rc.1 (2026-12-30): EngineCheck (300 trees) passes. Servers of both versions grew every species and generated over
  300 chunk columns each, with no errors that an rc.1 server without the mod doesn't have. Each added wood has every block and item its kin
  has (clothes aside).
- Numbers: `tools/calibration.md`. Many tables there were measured on 1.23.0-pre4; the 2026-12-31 run on rc.1 gave the same heights.

## Open

**Not seen in the game client yet** (checked with EngineCheck and servers only). Ask the user how these look:

- 0.15.1 creative inventory: each click should give the item that was clicked.
- 0.14.0 trees from other mods. None of the 11 likeliest mods in the user's Mods folder adds tree generators (2027-01-02), so they need one that does.
- 0.13.0 trunks on slopes, with and without the Rooted Forests mod (the user plays with it), in newly generated hilly land.
- 0.12.0 vines and moss on oaks, and 0.20.0 vines on the other trees, in newly generated land with a wet climate.
- 0.11.3 black willow, in newly generated land. It aims at 20 m tall and 13 m wide (Wikipedia: 10-30 m; NC State: 70-80 ft, 30-60 ft wide). Its
  limbs are short, so it has few places to land on.
- 0.11.0 wood of the sugi, hinoki, momi fir and giant sequoia (textures and shapes), and those four trees themselves (0.5.0).
- 0.19.0 limbs on every species, in newly generated land.
- 0.7.0 mangroves and 0.8.0 mangrove wood.
- 0.4.2 spacing, in a new world.
- 0.4.3 chopping.

**Known limits:**

- Trees grown by a version before 0.4.3 keep their old leaves. About 1 oak in 5 (measured in 0.4.3, before slim branches) is over the axe's limit of
  2500 blocks, so part of its crown is left to decay.
- Dead acacias have fewer vines than in the game (3 strands, not 8): they have next to no leaves for vines to hang from, and vines can't hold on to slim branches.
- `oldenglishoak` still uses the game's generator.
- Medians are on target, but the largest trees go past real records (redwood: about 1 in 15 over 116 m).
- Planted saplings are sized 0.6 to 1.1 by the game, so they grow a bit shorter than wild trees of the rarer species.
