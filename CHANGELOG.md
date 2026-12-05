# Changelog

## 0.1.3 (Experimental)

- New **Controls** tab:
  - **Recentre in VR**: a keyboard shortcut with Ctrl, Alt or Shift (Ctrl+Delete as before), and
    a controller or wheel button, which works even when the game window is not in front.
  - **Driving controls**: bind rFactor's controls in the launcher, without the headset on: keys,
    wheel, pedals, shifter and button boxes. Bind one control or run the binding wizard, set an
    axis's rest position, dead zone and sensitivity, start from one of rFactor's controller presets
    or from the profile's bindings, and save sets of bindings. Controllers are found by name at
    each launch, so it does not matter which one rFactor numbers JOY1. The bindings go into the
    profile's controller file for the session only; a change you make in rFactor's own Controls
    menu during the session is kept.
  - **Live input** shows what each controller sends, named as rFactor names it, and tests force
    feedback.
  - **Steering and force feedback**: wheel rotation, speed-sensitive steering and the force
    feedback device, effects, strength and direction, for the session.
- The mouse pointer is shown on the screen in VR, in the menus.
- Fixed: closing the rFactor window with its X or Alt+F4 left rFactor running in the background.
  Now rFactor quits: from the menus as its own Exit does, on the track at once.

## 0.1.2 (Experimental)

- Launch and Launch VR can go straight into the cockpit on the chosen track with the chosen car,
  past the menus and the monitor, through the game's own start: Drive → Start-up → Start →
  **Practice** (alone on the track, the default) or **Race** (rFactor's quick race, with the
  profile's opponents and laps). **Main menu** starts rFactor as before.
- The Mod list starts with **None: any car on any track** (formerly Quick drive, listed last).
- No intro videos (Drive → Start-up → Skip the intro videos, on by default).
- Fixed: in some cars (such as the RF302) only the sky and part of the track were drawn in the
  headset, because the game's depth buffer was not replaced by the eye's.
- Fixed: Launch VR could start plain rFactor, without VR or the chosen mod, car and track. When
  Steam's copy protection hands the start over to Steam, the launcher now follows the rFactor that
  Steam starts, and the renderer reads its settings from the session's `RF1VR_Session.env`.

## 0.1.0 (Experimental)

First release.

- Stereo VR in the cockpit with head tracking, for rFactor from Steam (build 1.255). The game's
  Direct3D 9 runs through Windows' D3D9On12 into a 32-bit OpenXR runtime with Direct3D 12.
- Menus and loading screens on a screen in front of you; the HUD on its own panel in the car.
- Recentre with Ctrl+Delete (or another key), and automatically on getting into the car.
- Mirrors work in VR; mirrors and shadows can be drawn once per frame for speed.
- Head movement, look-ahead and vibration are turned off for VR sessions and put back afterwards.
- Launcher: pick the rFactor folder, profile, mod, car and track; Launch or Launch VR.
- Several rFactor folders, each with its own mods and recovery data.
- Install car and track mods from `.rar`, `.zip` and `.7z` archives, with a preview of every file
  and of anything replaced. Uninstall puts back exactly what was there.
- Quick drive: any car, including loose cars and tracks that no mod lists, on any track.
- Seat and HUD placement saved per mod or per car.
- Every game file a session changes is recorded before it changes and restored when rFactor
  closes, after a crash, or with Restore original files.

Known issues:
- Only tested with a simulated headset so far.
- Another mod's `d3d9.dll` (ReShade, ENB) cannot run alongside rFactor 1 VR.
