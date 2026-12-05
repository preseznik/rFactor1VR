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

- The menus and loading screens appear on a screen in front of you, with the mouse pointer. In the
  car, the cockpit is in stereo and the HUD floats in front of you.
- **Recentre** with **Ctrl+Delete**, or the shortcut or controller button set under **Controls →
  Recentre in VR**. The view is also recentred each time you get into the car.
- **VR → In the cockpit → Turn off head movement, look-ahead and vibration** (recommended) sets the
  profile's head physics for VR sessions only; your own values come back after the session.
- **VR → Mirrors and shadows** sets the mirrors for VR sessions. Drawing mirrors and shadows once per
  frame is faster.
- **VR → Seat and HUD for this mod** moves your seat and the HUD for the mod picked on the Drive tab,
  or only for its car. A car's values win over its mod's.
- **Move the seat and the HUD from the cockpit**: press **Tab** (or click the left stick on an Xbox
  controller) in the car to open the seat and HUD panel. The arrows (D-pad) move the seat up, down,
  back and forward; Shift with left and right (LB / RB) moves it sideways. **H** (X) switches to the
  HUD, where back and forward bring it closer or further and **-** / **+** (LT / RT) make it narrower
  or wider. **Enter** (A) saves and closes, **Esc** (B) cancels, **Backspace** (Y) resets the page
  shown. What you save is kept for the next launches: for the car if it has its own seat or HUD
  values on the VR tab, otherwise for all cars of the mod. While the panel is open rFactor sees
  neither its keys nor the Xbox controller's buttons.
- **VR → Headset → VR runtime** picks this PC's default 32-bit OpenXR runtime, VDXR or SteamVR.

## Controls

Set up your wheel, pedals and buttons on the **Controls** tab before you put the headset on.

- **Recentre in VR**: click the box and press a shortcut (Ctrl, Alt or Shift with a key), and/or
  **Bind…** a controller or wheel button. The button works even when the game window is not in
  front.
- **In-game seat and HUD panel**: the keys, Xbox controller buttons and wheel buttons of the panel
  that moves your seat and the HUD in the cockpit (see In VR). Click a key and press the new one;
  **Wheel D-pad to move** binds your wheel's D-pad to up, down, back and forward. Wheel buttons
  still reach rFactor while the panel is open, so pick ones you do not use for driving.
- **Driving controls → Use the launcher's bindings** binds rFactor's controls from the launcher,
  for Launch VR or for both Launch VR and Launch:
  - **Binding wizard…** asks for the essentials one by one (steering, pedals, gears), then the
    H-pattern, pit menu, car, driving aids and session controls; skip what you do not use.
  - **Edit bindings…** lists all of rFactor's controls with the launcher's binding next to the
    profile's. **Bind…** takes a controller input, **Key…** a key, and **Axis settings…** an
    axis's rest position, dead zone and sensitivity. Start from one of rFactor's presets or copy
    the profile's bindings, and **Save…** or **Load…** sets of bindings.
  - **Live input…** shows what each controller sends, named as rFactor names it (JOY1 X axis −,
    JOY2 Button 5), and tests force feedback.

  Controls you do not bind keep the profile's, as set in rFactor's own Controls menu. Controllers
  are found by name at each launch, so it does not matter which one rFactor numbers JOY1. rFactor
  reads at most six controllers.
- **Steering and force feedback → Use these steering and force-feedback settings** sets the wheel
  rotation (match your wheel's driver software), speed-sensitive steering and the force feedback.

The bindings and settings go into the profile's controller file for the session only and are put
back when rFactor closes. A change you make in rFactor's own Controls menu during the session is
kept.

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

## Updates

The launcher checks GitHub for a newer release when it starts and says so under the tabs. Open
**Help / About** (**?** in the corner, or F1) and click **Download and install…**: the launcher
downloads the new `Setup.exe`, checks it against the release's SHA-256, closes, and the installer
updates the same rFactor folder. Your settings are kept. Close rFactor first. **Check for updates at
startup** and **Include experimental releases** are in the same window.

## Help

Use **Open logs** in the launcher and attach the newest session folder when you report a problem.
Settings, mod receipts and logs live in `%LOCALAPPDATA%\rFactor1VR`. They are kept when you update
or uninstall.

Uninstalling rFactor 1 VR leaves mods you installed with it in the game folder. To remove them,
uninstall them on the Mods tab first.

rFactor 1 VR needs your own copy of rFactor. No game files, saves or mods are included.

## Building

`tools/build.ps1` builds the 32-bit renderer (`d3d9.dll`, MSVC x86 with CMake and Ninja), the
launcher's 64-bit controller reader (`driving_input.dll`, DirectInput) and the launcher (.NET 10). `tools/bootstrap.ps1` fetches the pinned MinHook and OpenXR SDK sources.
`tools/package.ps1 -Version 0.1.0` builds both from committed source and writes the installer
(Inno Setup 7), the portable ZIP and `SHA256SUMS.txt` to `artifacts/packages`.

## Third-party software

- OpenXR loader (Apache 2.0; the other licenses of its parts are listed there): `licenses\OpenXR`.
- MinHook (BSD 2-clause): `licenses\MinHook`.
- SharpCompress (MIT): `licenses\SharpCompress`.
