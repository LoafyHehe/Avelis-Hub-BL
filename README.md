# Avelis Hub BL

Avelis Hub BL is an Android-only **BONELAB code mod** for standalone Meta Quest. It adds a page to BoneLib’s existing Bone Menu and an interactive **wrist-attached** VR panel styled in deep obsidian glass with specular hairline rims, monochrome Lucide icons, subtle procedural UI audio (`UnityEngine.AudioModule`), and an onboarding setup flow for **language** and **handedness** (Right-Handed or Left-Handed). Everything works in both Solo and **LabFusion** multiplayer sessions, with networked spawning automatically routed through `LabFusion.RPC.NetworkAssetSpawner`.

## In-Game Preview (v0.4.0)

**1. Onboarding Intro — Language Selection (Left Wrist)**  
![Avelis Hub BL v0.4.0 Step 1 Language Selector on Left Wrist](public/assets/aistudio/com.StressLevelZero.BONELAB-20261128-132651.jpg)

**2. Onboarding Intro — Dominant Hand & Wrist Anchor**  
![Avelis Hub BL v0.4.0 Step 2 Handedness & Wrist Anchor Setup](public/assets/aistudio/com.StressLevelZero.BONELAB-20261128-132703.jpg)

**3. Left-Wrist Hub — Obsidian Dark UI & Fusion Ops**  
![Avelis Hub BL v0.4.0 Left-Wrist Obsidian Hub Interface](public/assets/aistudio/com.StressLevelZero.BONELAB-20261128-132714.jpg)

## Install on Quest

1. Back up your BONELAB data and OBBs before patching. Patch and launch BONELAB with **LemonLoader 0.6.5.1**, grant its requested file permissions, and let the first run finish.
2. Install a Quest build of **BoneLib** that already works with your game patch and loader. The supplied compile reference is BoneLib **3.2.2**; confirm Bone Menu opens with your Quest setup before adding the hub.
3. With BONELAB closed, put **only** `AvelisHubBL.dll` in `/sdcard/MelonLoader/<package name>/Mods/`. Use the package folder created by LemonLoader. Do not put reference DLLs from this repository in `Mods`.
4. Start BONELAB and enter a Solo or LabFusion scene. Open **Bone Menu → Avelis Hub BL**, or press **X + Y** together on the left controller. On first launch, the wrist-anchored panel opens an intro asking for your **language** (English, Español, Français, Deutsch, Português) and **dominant hand**:
   - **Right-Handed (default):** Menu floats above your **Left Wrist**; aim with your right hand and pull **Right Trigger** to select (**A** remains dedicated to jumping).
   - **Left-Handed:** Menu floats above your **Right Wrist**; aim with your left hand and pull **Left Trigger** to select (you can also override wrist side anytime in Settings).

## Controls

| Page | Controls |
| --- | --- |
| Player | Solo & Fusion God Mode (`LocalHealth.MortalityOverride = false`, `healthMode = Invincible`, and Harmony guards on `OnReceivedDamage` / `TAKEDAMAGE` / `ApplyKillDamage` / `Dying`), restore health, Ragdoll / Unragdoll (`LocalRagdoll` / `PhysicsRig` rig toggle + leg reset), Unstuck hands & posture, Strength & Vitality multipliers (`_strengthUpper`/`_strengthLower`/`_vitality` + `LocalHealth.VitalityOverride`), jump boost, avatar speed, freeze, no-BodyLog Avatar Swapper (`AvatarCrate` search, browse, `SwapAvatarCrate` / Fusion `AvatarOverride`, reset), and custom avatar height override (`0.4m–3.5m`). |
| Weapons | Fusion-safe Infinite reserve ammo (stocks Light/Medium/Heavy `AmmoInventory` cartridges without invalid magazine spam), one-tap Fill ammo reserves (`2000×`), Infinite magazine (`Solo/Host`), Refill empty magazine, no recoil, scoped projectile damage, fire-rate multiplier, weapon & pouch reserve inspector, reset. |
| Spawning | Solo & LabFusion asset spawning (`AssetSpawner.SpawnAsync` / `HelperMethods.SpawnCrate` + `NetworkAssetSpawner.Spawn`), Fusion permission & `Singleplayer Only` / blacklist guardrails, pinned Favorites category, auto-refreshed Asset Warehouse, search by item title, mod/pallet name, or barcode, quantity up to 20, paced bursts (`0.06s` stagger for Mass spawn `10×`, Ring `12×`, Wall `3×3`, Rain `10×`), Despawn aimed prop, Undo last spawn, Despawn my Fusion spawns, distance/yaw/surface placement, and tracked spawn cleanup. |
| Movement | Flight or noclip (left stick moves horizontally, right stick lifts/lowers), headroom-checked Teleport to aim, Save position / Return to saved position checkpoints, speed, jump, and gravity multipliers. |
| World | Level switcher (`LevelCrate` search, browse, Solo `SceneStreamer.Load`, Host `LoadSender.SendLevelLoad`, or Client `SendLevelRequest`), gravity and time multipliers, move/scale/rotate tracked props, Launch aimed/selected prop, Bring props to aim, Scatter nearby props, Clear nearby loose props, reset hub edits, and freeze or clear tracked NPCs. |
| NPCs | Browse NPC crates, inspect and remove selected spawns, and freeze/unfreeze compatible bodies and puppet behaviours. |
| Visuals | Quest-optimized 24-slot Drawing-style ESP: URP unlit Chams (with full material restore), 2D full or corner-only boxes, `[HOST]`-highlighted Name tags, vertical Health bars, held Tools & distance readout, ESP accent themes (`Cyan`, `Sapphire`, `Crimson`, `Emerald`, `Amber`), and max range slider (`15m–150m`). |
| Fusion Ops | LabFusion lobby details & status, Check spawn & lobby rules (`DevTools`, `Mortality`, `Knockout`, blacklist & crate compatibility), Clear blind / knockout screen, Cycle/Inspect Fusion player, Steal/Reset player avatar, Mute/unmute individual or Mute all / Unmute all voice, Spawn log & export, Ghost scan, Health & held item watch, Spoof check, Verify moderation source, Who spawned this?, Despawn by owner (Host), Teleport/Bring/Gather players, Switch/request lobby level, Host Dev Tools & Constrainer Locks, Spawn / Mass spawn / Ring on player, Fusion SlowMo pulse, Despawn my Fusion spawns, Despawn all Fusion props (Host), Kick/Ban (Host), and controller help. |
| Settings | Language switcher, Left-handed mode, Wrist anchor (`Auto` / `Left Wrist` / `Right Wrist`), Wrist scale slider, UI audio toggle, Run intro setup, Save/Load/Restore defaults via MelonPreferences. |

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
