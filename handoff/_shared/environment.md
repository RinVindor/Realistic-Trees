# Environment: game versions, paths, the user's PC

## Game versions

- Build and check against **Vintage Story 1.22.7** and **1.23.0-rc.1**. Both run on .NET 10, so the mod
  targets `net10.0`. `modinfo.json` asks for game `*` (any version) on purpose:
  the game's mod list warns when the version named there has another major.minor than the running game, so no single number is free of
  the warning on both 1.22 and 1.23, and `1.23.x` would refuse to load on 1.22. Keep the supported versions in the README.
- Dedicated servers (game code and data, no textures) can be downloaded where the network allows `cdn.vintagestory.at`:
  `gamefiles/stable/vs_server_linux-x64_1.22.7.tar.gz`, `gamefiles/unstable/vs_server_linux-x64_1.23.0-rc.1.tar.gz` (the pre-releases were under `gamefiles/pre/`). They are enough to build and run EngineCheck.
- **Don't use 1.23.0-pre3 to pre5** any more. Their install folders may still be on the PC and shared; ignore them. Up to pre5 `game:willow`
  was the weeping willow, so the mod gives that tree the black willow's factors there.

## The user's Windows PC

| What | Where (under `%APPDATA%`, that is `C:\Users\<user>\AppData\Roaming`) |
| --- | --- |
| 1.22.7 install (DLLs at the root, `Mods\`, `Lib\`, `assets\`) | `Vintagestory 1.22.7\` |
| 1.23.0 installs | Each its own `Vintagestory 1.23.0-pre4`-style folder; confirm the name with the user or the device folder list |
| Data folder: mods, configs, logs | `VintagestoryData\` |
| Installed mods | `VintagestoryData\Mods\` |
| Mod config | `VintagestoryData\ModConfig\realistictreeheights.json` |
| Server log | `VintagestoryData\Logs\server-main.log` |

The csproj defaults `VintageStoryPath` to `%APPDATA%\Vintagestory`; on this PC pass the versioned
folder or set `VINTAGE_STORY`.

## What a cloud agent can do there

- The PC is reached through the device folder tools. Access is given per project, so
  check the device folder list: you may have to ask for `VintagestoryData\Mods` (to hand over a zip) or, read-only, for an install folder.
- **Add only.** An agent can copy files into `Mods` but can't delete or overwrite them. Give each test zip a
  new name and ask the user to remove old ones; two copies of the mod id in `Mods` conflict.
- The user runs the game and does in-game tests. Ask them to; don't assume it happened.

## Cloud session conventions

- `.NET 10`: `sudo apt-get install -y dotnet-sdk-10.0`. Python tools: `pip install json5`.
- Build the mod zip against 1.22.7 (it then loads on 1.23 too). The csproj excludes `tools/**` because
  `tools/EngineCheck/bin` holds game DLLs: before that fix, a leftover EngineCheck build for another game
  version was picked up as the mod's reference (0.4.0 found a 1.22.7 build referencing 1.23.0.0).
- Keep game DLLs outside the repo (for example `~/vs-1.22.7/`, same layout as the install). Never commit them.
- Built zips, source zips and git bundles for the user go in the project's shared folder
  `/mnt/project-files/realistic-tree-heights/`. Each Claude project has its own such folder and memory, and the user has two projects on this
  repo: a zip or note in one can't be seen from the other. What the next agent must know goes in this repo.
- Deliver changes as a branch and a PR to `RinVindor/realistic-tree-heights`. GitHub now shows the repo as
  `RinVindor/Realistic-Trees`; the old name still works. If one name is refused in your session, use the other.
