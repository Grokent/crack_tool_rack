# Tool Rack

Adds a buildable **Tool Rack** to CRACK's toolbox scaffolding.

The rack is a regular horizontal crossbeam with four tool-holder clamps mounted
along its top. It bolts between two poles exactly like the vanilla crossbeam, so
it fits the same bays, follows the same stability rules, and can be dismantled
with a hammer.

## Using it

1. Hold the toolbox and press **Use** to start placing scaffolding.
2. Scroll until the piece name reads **Tool Rack**.
3. Aim between two poles, the same way you place a horizontal crossbeam.
4. Press **R** before placing to flip the clamps to the opposite face of the
   beam. The placement preview shows the clamp row, so you can see which way it
   will face.
5. Drop tools onto the clamps to stow them. Press **E** on a stowed tool to take
   it back.

The rack holds **4 tools** and costs **1 toolbox part**, the same as a horizontal
crossbeam.

## What it changes

| Area | Vanilla | Mod |
| --- | --- | --- |
| Toolbox pieces | 7 pieces | adds a Tool Rack piece |
| Rack capacity | carts only | 4 tools on a built rack |
| Rack placement | cart beds | crossbeam-style, between two poles |
| Rack cost | n/a | 1 part, same stability as a crossbeam |

Everything is runtime: the scaffold piece definition is registered from the
game's own crossbeam and tool rack prefabs. No game files are modified.

## Installation

**Mod manager (recommended):** install with r2modman or Gale. BepInEx is pulled
in automatically from the BepInExPack dependency.

**Manual:** install BepInEx 5, then place `CrackToolRack.dll` in
`BepInEx/plugins/CrackToolRack/`.

## Compatibility

- Story mode. Incremental already has fixed tool racks, so the new piece is not
  added there.
- Single-player and host-side co-op. The host spawns and owns the rack, so
  install it on the host; every client must also have the same version.
- Safe to combine with other BepInEx plugins.
- CRACK detects mod loaders itself. As with any BepInEx plugin, the save and
  session are marked modded, which disables leaderboard uploads and modded-host
  co-op restrictions. Offline play is unaffected.

## Notes

- Racks built facing either way are saved as ordinary scaffold pieces, so the
  chosen side survives reload and co-op.
- Tools on the rack are saved as world items. After loading a save they are
  restored and automatically re-stowed onto the nearest rack.
- If a rack is dismantled or collapses, its tools drop to the ground.
