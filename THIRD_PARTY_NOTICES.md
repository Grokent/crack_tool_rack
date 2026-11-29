# Third-party notices

This repository contains only the Tool Rack plugin's own source code. No game
files or third-party binaries are committed here. The project-local toolchain
(`tools/`), build output (`bin/`, `obj/`), and Thunderstore package output are
gitignored.

The Thunderstore package contains only the plugin DLL and listing files. It
declares `BepInEx-BepInExPack-5.4.2305` as a dependency and does **not** bundle
BepInEx.

The plugin is compiled against the following projects:

## BepInEx 5.4.23.6 — LGPL-2.1

- Project: https://github.com/BepInEx/BepInEx
- License: GNU Lesser General Public License v2.1
- License text: https://github.com/BepInEx/BepInEx/blob/master/LICENSE

BepInEx is loaded by the game at runtime and is not redistributed here.

## HarmonyX / 0Harmony — MIT

- Project: https://github.com/BepInEx/HarmonyX
- License: MIT

## MonoMod — MIT

- Project: https://github.com/MonoMod/MonoMod
- License: MIT

## Mono.Cecil — MIT

- Project: https://github.com/jbevain/cecil
- License: MIT

## UnityEngine / Mirror

The plugin references the game's own `Assembly-CSharp.dll`, `Mirror.dll`, and
Unity assemblies from the local CRACK installation at build time. They are not
committed or redistributed.

---

This is an unofficial, AI-generated fan mod. CRACK and its assets belong to
Rafoli.
