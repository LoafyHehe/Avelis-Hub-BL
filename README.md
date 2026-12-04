<p align="center">
  <img src="WordmarkV3.png" width="350" />
</p>

<hr />

# Avelis Hub BL · Avelis V2

Avelis Hub BL (**Avelis V2**, `v1.0.2`) is an Android-only **BONELAB code mod** for standalone Meta Quest. It features a dual-panel **wrist-anchored VR ClickGUI**, a live **Quest Browser Web Dashboard** (`DashboardServer`), procedural UI audio & haptic feedback, world-space pin-to-float anchoring, animated toggle pills, click ripples, and an onboarding setup flow for **language** and **handedness** (Right-Handed or Left-Handed). Everything works in both Solo and **LabFusion** multiplayer sessions, with networked spawning automatically routed through `LabFusion.RPC.NetworkAssetSpawner` alongside real-time lobby threat defense.

## In-Game Preview (Avelis V2 · v1.0.2)

### Onboarding Setup
| Step 1 — Language Selection | Step 2 — Dominant Hand & Wrist Anchor |
| :---: | :---: |
| ![Avelis V2 Step 1 Language Selector](public/assets/aistudio/com.StressLevelZero.BONELAB-20261130-050748_a26846f8.jpg) | ![Avelis V2 Step 2 Dominant Hand Setup](public/assets/aistudio/com.StressLevelZero.BONELAB-20261130-050755_d503c0df.jpg) |

### Dual-Panel Wrist Interface
| Player | Weapons | Spawning |
| :---: | :---: | :---: |
| ![Avelis V2 Player Tab](public/assets/aistudio/com.StressLevelZero.BONELAB-20261130-050640_2e658b42.jpg) | ![Avelis V2 Weapons Tab](public/assets/aistudio/com.StressLevelZero.BONELAB-20261130-050648_f328f62e.jpg) | ![Avelis V2 Spawning Tab](public/assets/aistudio/com.StressLevelZero.BONELAB-20261130-050655_e04fd223.jpg) |

| Movement | World | NPCs |
| :---: | :---: | :---: |
| ![Avelis V2 Movement Tab](public/assets/aistudio/com.StressLevelZero.BONELAB-20261130-050702_d0d8c456.jpg) | ![Avelis V2 World Tab](public/assets/aistudio/com.StressLevelZero.BONELAB-20261130-050709_cfda03d7.jpg) | ![Avelis V2 NPCs Tab](public/assets/aistudio/com.StressLevelZero.BONELAB-20261130-050715_64e5a2b1.jpg) |

| Visuals | Fusion Ops | Settings |
| :---: | :---: | :---: |
| ![Avelis V2 Visuals Tab](public/assets/aistudio/com.StressLevelZero.BONELAB-20261130-050734_c50afe16.jpg) | ![Avelis V2 Fusion Ops Tab](public/assets/aistudio/com.StressLevelZero.BONELAB-20261130-050727_000bf9c2.jpg) | ![Avelis V2 Settings Tab](public/assets/aistudio/com.StressLevelZero.BONELAB-20261130-050741_a28ff4bc.jpg) |

## Install on Quest

1. Back up your BONELAB data and OBBs before patching. Patch and launch BONELAB with **LemonLoader 0.6.5.1**, grant its requested file permissions, and let the first run finish.
2. Install a Quest build of **BoneLib** that already works with your game patch and loader. The supplied compile reference is BoneLib **3.2.2**; confirm Bone Menu opens with your Quest setup before adding the hub.
3. With BONELAB closed, put **only** `AvelisHubBL.dll` in `/sdcard/MelonLoader/<package name>/Mods/`. Use the package folder created by LemonLoader. Do not put reference DLLs from this repository in `Mods`.
4. Start BONELAB and enter a Solo or LabFusion scene. Open **Bone Menu → Avelis Hub BL**, or press **X + Y** together on the left controller. On first launch, the wrist-anchored panel opens an intro asking for your **language** (English, Español, Français, Deutsch, Português) and **dominant hand**:
   - **Right-Handed (default):** Menu floats above your **Left Wrist**; aim with your right hand and pull **Right Trigger** to select (**A** remains dedicated to jumping).
   - **Left-Handed:** Menu floats above your **Right Wrist**; aim with your left hand and pull **Left Trigger** to select (you can also override wrist side anytime in Settings, or pin the panel in world space with the top-right pin button).

## Controls

| Page | Controls |
| --- | --- |
| Player | Solo & Fusion God Mode (`LocalHealth.MortalityOverride`, `healthMode = Invincible`, and Harmony guards), Health regen override, Restore health, Ragdoll / Unragdoll & Arm-control ragdoll, Unstuck hands & posture, Quicksilver bullet-time, Telekinesis grab & range, Laser Eyes (damage & beam width), Strength & Vitality multipliers, Jump boost, Avatar speed, Freeze, no-BodyLog Avatar Swapper, and Custom avatar height override (`0.4m–3.5m`). |
| Weapons | Fusion-safe Infinite reserve ammo, one-tap Fill ammo reserves (`2000×`), Bottomless magazine (`Solo/Host`), Refill empty magazine, No recoil, Full-auto trigger, Silent aim (FOV slider), Projectile damage, Fire-rate & Muzzle velocity multipliers, Weapon & pouch reserve inspector, and Reset. |
| Spawning | Solo & LabFusion asset spawning (`AssetSpawner.SpawnAsync` / `HelperMethods.SpawnCrate` + `NetworkAssetSpawner.Spawn`), Favorites & Recent spawns, Save/Spawn cluster presets, auto-refreshed Asset Warehouse, search by item title/mod/barcode, Mass spawn count (`1–150`) & bursts (`Mass`, `Ring`, `Wall`, `Rain`), Despawn aimed prop, Undo last spawn, Leave Fusion Server & Clear All, and tracked cleanup. |
| Movement | Flight (3D Look, Hand-Aimed, Flat XZ, Flap/Thruster) with Flight boost & speed (`1–16 m/s`), Noclip, headroom-checked Teleport to aim, Drop/Return/Clear visual checkpoint markers, Climb any surface, and Speed/Jump/Gravity multipliers. |
| World | Level switcher (`LevelCrate` search, browse, Solo/Host load or Client request), Gravity & Time scale multipliers, move/scale/rotate tracked props, Launch aimed/selected prop, Bring props to aim, Scatter & Clear nearby loose props, and freeze or clear tracked NPCs. |
| NPCs | Browse tagged NPC crates, search/cycle NPCs, spawn, inspect, freeze/unfreeze compatible bodies & puppet behaviours, and clear tracked NPCs. |
| Visuals | Quest-optimized 24-slot Drawing-style ESP: URP unlit Player Chams, 2D full or corner-only boxes, Skeleton ESP, `[HOST]`-highlighted Name tags, vertical Health bars, held Tools & distance readout, Stats overlay (FPS/Ping/Entities), ESP accent themes (`Cyan`, `Sapphire`, `Crimson`, `Emerald`, `Amber`), and max range (`15m–150m`). |
| Fusion Ops | LabFusion lobby details & status, Threat Defense shields (Protection mode, HUD threat banner, Anti-Teleport, Anti-Blind, Anti-Forced-Ragdoll, Client spawn limit, Auto-leave on Tier-1 crash), Host quota/auto-clean/auto-kick tools, Squad Waypoint sync & teleport, Identity/Voice preferences, Spawn log & export, Ghost/Spoof/Moderation checks, Teleport/Bring/Gather players, Host Dev Tools & locks, Kick/Ban, and controller help. |
| Settings | Language switcher, Left-handed mode, Wrist anchor (`Auto` / `Left Wrist` / `Right Wrist`), Wrist scale slider, UI audio toggle, Dark/Light UI theme, Run intro setup, Save/Load/Restore defaults via MelonPreferences, and Quest Browser Dashboard URL (`http://127.0.0.1:42069`). |

## Build from source

Use the .NET 8 SDK (or the included GitHub Actions workflow `.github/workflows/build.yaml`). The project compiles a managed IL-only DLL for Quest ARM64 under LemonLoader.

Extract `GameReferences.zip` as `GameReferences/`, or pass `-p:GameReferencesDir=/path/to/GameReferences`:

- `GameReferences/MelonLoader/net8/`: `MelonLoader.dll`, `Il2CppInterop.Runtime.dll`, and `0Harmony.dll`
- `GameReferences/MelonLoader/Il2CppAssemblies/`: `Il2Cppmscorlib.dll`
- `GameReferences/Unity/`: `UnityEngine.CoreModule.dll`, `UnityEngine.PhysicsModule.dll`, `UnityEngine.TextRenderingModule.dll`, and `UnityEngine.AudioModule.dll`
- `GameReferences/Mods/`: `BoneLib.dll`

```sh
dotnet publish AvelisHubBL/AvelisHubBL.csproj -c Release
```
