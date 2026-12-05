# rFactor 1 VR

Play rFactor (2005) in stereo VR with head tracking, with a launcher that picks your mod, car and
track, installs downloaded car and track mods, and keeps seat and HUD settings for each mod.

## Get started

You need:
- **Windows 10/11 (64-bit)** and a graphics card with Direct3D 12. The game's Direct3D 9 runs
  through Windows' own D3D9On12.
- **rFactor from Steam, build 1.255.** Other builds are refused with a message; the game runs as
  usual without VR.
- A headset with a **32-bit OpenXR runtime that supports Direct3D 12**, such as Virtual Desktop
  (VDXR) or SteamVR.
- Steam running and signed in.

1. Start rFactor once from Steam and create your driver profile. It runs its DirectX setup and the
   rF Config dialog on the first start.
2. Close rFactor and run `rFactor1VR-<version>-Setup.exe`. Keep the detected rFactor folder, or
   choose another one. The launcher goes into `<rFactor>\rFactor1VR`; no game file is changed by
   the installer.
3. Open **rFactor 1 VR** from the Start menu. On the **Drive** tab, pick the game folder, your
   profile, then the mod (or **None** for any car on any track), car and track, and under
   **Start-up** how to start:
   - **Practice**: alone on the track.
   - **Race**: rFactor's quick race against the AI, with your profile's opponents and laps.
   - **Main menu**: rFactor's menus, as usual.
4. Connect your headset and click **Launch VR**. rFactor skips its intro videos and, for Practice
   and Race, loads your track and puts you in the cockpit of your car. **Launch** does the same
   without VR. Untick **Skip the intro videos** to see them.
5. Quit rFactor as usual. The launcher takes its files out of the game folder and puts your
   settings back. After a crash or a power cut, click **Restore original files**.

The portable ZIP works the same way: extract it into your rFactor folder and run
`rFactor1VR\rFactor1VR.exe`.

## In VR

- The menus and loading screens appear on a screen in front of you. In the car, the cockpit is in
  stereo and the HUD floats in front of you.
- **Recentre** with **Ctrl+Delete**, or the key set under **VR → In the cockpit**. The view is also
  recentred each time you get into the car.
- **VR → In the cockpit → Turn off head movement, look-ahead and vibration** (recommended) sets the
  profile's head physics for VR sessions only; your own values come back after the session.
- **VR → Mirrors and shadows** sets the mirrors for VR sessions. Drawing mirrors and shadows once per
  frame is faster.
- **VR → Seat and HUD for this mod** moves your seat and the HUD for the mod picked on the Drive tab,
  or only for its car. A car's values win over its mod's.
- **VR → Headset → VR runtime** picks this PC's default 32-bit OpenXR runtime, VDXR or SteamVR.

## Mods

- **Mods → Install from an archive** takes a downloaded `.rar`, `.zip` or `.7z` car or track mod.
  The archive is unpacked into a temporary folder first. You see which files go where, and which
  existing files would be replaced, before anything changes. Programs inside archives are never
  run.
- **Mods → Installed with rFactor 1 VR → Uninstall** removes exactly the files a mod added and puts
  back any file it replaced. Files changed since then are left alone.
- Cars and tracks that no mod lists (loose content) can be driven with **None: any car on any
  track** in the Drive tab's Mod list. In a race you race cars of your car's class on the track you
  pick; the mod file rFactor 1 VR adds for this is removed again after the session.
- **Drive → Add folder…** adds another rFactor folder, for example a copy kept for one league's mods.
  Each folder keeps its own mod receipts and recovery data.

Another mod's `d3d9.dll` in the game folder (a ReShade or ENB, say) cannot run alongside rFactor 1
VR; the launcher names it and asks you to move it out first.

## Help

Use **Open logs** in the launcher and attach the newest session folder when you report a problem.
Settings, mod receipts and logs live in `%LOCALAPPDATA%\rFactor1VR`. They are kept when you update
or uninstall.

Uninstalling rFactor 1 VR leaves mods you installed with it in the game folder. To remove them,
uninstall them on the Mods tab first.

rFactor 1 VR needs your own copy of rFactor. No game files, saves or mods are included.

## Building

`tools/build.ps1` builds the 32-bit renderer (`d3d9.dll`, MSVC x86 with CMake and Ninja) and the
launcher (.NET 10). `tools/bootstrap.ps1` fetches the pinned MinHook and OpenXR SDK sources.
`tools/package.ps1 -Version 0.1.0` builds both from committed source and writes the installer
(Inno Setup 7), the portable ZIP and `SHA256SUMS.txt` to `artifacts/packages`.

## Third-party software

- OpenXR loader (Apache 2.0; the other licenses of its parts are listed there): `licenses\OpenXR`.
- MinHook (BSD 2-clause): `licenses\MinHook`.
- SharpCompress (MIT): `licenses\SharpCompress`.
