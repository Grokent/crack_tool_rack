# CRACK Tool Rack

A standalone BepInEx 5 / Harmony plugin that adds a buildable **Tool Rack** to
CRACK's toolbox scaffolding. The rack is a horizontal crossbeam with four of the
game's tool-holder clamps on its front face. It bolts between two poles exactly
like a vanilla crossbeam, holds four tools, and costs one toolbox part.

![Tool Rack](docs/images/tool-rack-banner.webp)

## ⚠️ Disclaimer

This project is **100% vibe coded** and **100% the product of AI use**. It is an
unofficial fan mod. I make **no claims of ownership** over CRACK, its code,
assets, names, or anything derived from it. **All credit and all rights belong to
Rafoli.** If you own the game, you are welcome to use this mod for private play.
No game code or game asset files are redistributed here.

## Install

### Recommended: Thunderstore

Install from the [Tool Rack listing](https://thunderstore.io/c/crack/p/Grokent/Tool_Rack/)
with r2modman or Gale. BepInEx is pulled in automatically from the BepInExPack
dependency. Every player in a co-op session needs the same version.

### Manual

1. Install BepInEx 5.4.23.6 (or a newer 5.x) for CRACK.
2. Download the plugin-only zip from
   [Releases](https://github.com/Grokent/crack_tool_rack/releases/latest).
3. Copy `CrackToolRack.dll` into `BepInEx/plugins/CrackToolRack/`.
4. Native Linux only: add this once under Steam → CRACK → Properties → Launch
   Options. Native Windows needs no launch option.

   ```
   ./run_bepinex.sh %command%
   ```

The release zip contains only the plugin. It does not bundle BepInEx.

### Uninstall

Delete `BepInEx/plugins/CrackToolRack/`. Remove BepInEx itself only if you do not
use any other BepInEx mod.

## Using it

1. Hold the toolbox and press **Use** to start placing scaffolding.
2. Scroll until the piece name reads **Tool Rack**.
3. Aim between two poles, the same way you place a horizontal crossbeam, then
   tighten both bolts.
4. Press **R** before placing to flip the clamps to the opposite face of the
   beam. The placement preview shows the clamp row, so you can see which way it
   will face.
5. Drop tools onto the clamps to stow them. Press **E** on a stowed tool to take
   it back.

The rack holds **4 tools**. It costs **1 toolbox part** and has the same
stability values as a horizontal crossbeam.

## What it changes

| Area | Vanilla | Mod |
| --- | --- | --- |
| Toolbox pieces | 7 pieces | adds a Tool Rack piece |
| Rack capacity | carts only | 4 tools on a built rack |
| Rack placement | cart beds | crossbeam-style, between two poles |
| Rack cost | n/a | 1 part, crossbeam stability |

No game files are modified. The scaffold definition, the networked rack, and the
toolbox entry are registered at runtime with Harmony.

## Notes

- Story mode only. Incremental already has fixed tool racks, so the new piece is
  not added there.
- Racks built facing either way are saved as ordinary scaffold pieces, so the
  chosen side survives reload and co-op.
- Tools on the rack are saved as world items. After loading a save they are
  restored and automatically re-stowed.
- Dismantling the rack or letting it collapse drops its tools.
- CRACK detects mod loaders itself. As with any BepInEx plugin, the save and
  session are marked modded, which disables leaderboard uploads and modded-host
  co-op restrictions. Offline play is unaffected.

## Logs and settings

- Log: `BepInEx/LogOutput.log` (look for `Tool Rack loaded`)
- Config: `BepInEx/config/Grokent.CrackToolRack.cfg`

The config exposes `SlotSpacingScale`, `HeightOffset`, and `ForwardOffset` for the
holder layout, `ShowPlacementPreview` to turn the clamp hologram off, `RotateKey`
to rebind the facing toggle (default `<Keyboard>/r`), plus verbose logging.

## Build from source (developers)

Requires a legitimate copy of the game, plus `curl` and `unzip`.

```bash
./setup.sh      # project-local .NET 9 SDK + BepInEx compile references
./build.sh      # builds the plugin
./deploy.sh     # copies the plugin into the local game's BepInEx/plugins
```

Set `GAME_DIR` if the game is not in the default Steam library. Everything is
installed project-locally under `tools/`; nothing is installed system-wide.

Reference game assemblies are read from the installed game and are never
committed. `tools/`, `bin/`, `obj/`, and release outputs are gitignored.

## Layout

```
src/CrackToolRack/   plugin source
thunderstore/        Thunderstore manifest, icon, listing README, changelog
docs/images/         README preview images
```

The Thunderstore package is built from `thunderstore.toml`; the published listing
is <https://thunderstore.io/c/crack/p/Grokent/Tool_Rack/>.

## License and credits

The plugin's own code is MIT licensed (see `LICENSE`). BepInEx and Harmony are
compile-time references and are not redistributed in this repository; see
`THIRD_PARTY_NOTICES.md`.

CRACK and all related content are © Rafoli. This is an unofficial, fan-made,
AI-generated mod with no affiliation with or endorsement from Rafoli. All rights
to the game and its assets remain with them.

Repository: <https://github.com/Grokent/crack_tool_rack>
