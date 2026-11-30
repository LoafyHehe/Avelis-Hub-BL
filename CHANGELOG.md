# Avelis Hub BL — Version History Changelog

## v1.1.0 (Current Release)
- **Gameplay & Physics Enhancements**:
  - **Explosive Bullets**: Impact-triggered physics blasts and fiery spark bursts on surface and entity collisions.
  - **Hitmarkers & Audio Chime**: Procedural high-frequency audio chimes and 3D spark bursts when hitting NPCs or remote players.
  - **Weightless Guns & Super Grip**: Removes weapon mass/sag and strengthens one-handed weapon grip stability.
  - **Infinite Air-Jump**: Re-jump mid-air indefinitely by flicking the right thumbstick upward.
- **Visuals & World**:
  - **Snapline Tracers**: Thin glowing lines from hand/head to remote players and hosts in Fusion lobbies.
  - **NPC & Weapon ESP**: 2D boxes, distance, and name tags for spawned NPCs and loose weapons in the world.
  - **Head Flashlight / Night Vision**: Adjustable spotlight attached to the head for dark levels and unlit maps.
- **Player Utility & LabFusion**:
  - **Follow / Orbit Selected Player**: Smoothly follow or orbit around targeted remote players in Fusion sessions.
- **VR UI & Quality of Life**:
  - **Floating Toast Notifications**: 2-second pop-up HUD alerts for toggle changes and player joins.
  - **Controller Quick-Binds**: Button chord shortcuts (e.g. both thumbclicks = God Mode, Left thumb = Flight) to toggle mods without opening the wrist menu.
  - **Menu Accent Colors**: 6 color themes (Blue, Cyan, Purple, Crimson, Emerald, Gold) with instant theme swapping.
  - **Config Profiles**: Save and load custom gameplay settings across 3 slots.
- **Bug Fixes**:
  - Fixed built-in slow motion triggering when pressing `X + Y` to open the wrist menu by automatically suppressing/resetting `TimeManager` time dilation.

## v1.0.2
- Implemented Avelis V2 dual-panel wrist-anchored UI layout.
- Added Glass UI CSS theme rendering from embedded resources.
- Added onboarding setup flow for language and dominant hand.
- Added world-space pin-to-float toggle and unscaled cursor pointer ray.

## v1.0.1
- Added MelonLoader preferences persistence for all settings and favorite spawn barcodes.
- Added Quest Browser Dashboard server on port 6720.

## v1.0.0
- Initial release of Avelis Hub BL for BONELAB (LemonLoader 0.6.5.1 / BoneLib 3.2.2).
