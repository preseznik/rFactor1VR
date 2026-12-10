# rFactor 1 VR

Play rFactor (2005) in stereo VR with head tracking, with a launcher that picks your mod, car and
track, installs downloaded car and track mods, and keeps seat and HUD settings for each mod.

## Get started

You need:
- **Windows 10/11 (64-bit)** and a graphics card with Direct3D 12. The game's Direct3D 9 runs
  through Windows' own D3D9On12.
- **rFactor 1.255**: the Steam version, or a copy of the 2007 release updated to 1.255. Other builds
  are refused with a message; the game runs as usual without VR.
- A headset with a **32-bit OpenXR runtime that supports Direct3D 12**, such as Virtual Desktop
  (VDXR) or SteamVR.
- For the Steam version, Steam running and signed in.

1. Start rFactor once (the Steam version from Steam) and create your driver profile. It runs its
   DirectX setup and the rF Config dialog on the first start.
2. Close rFactor and run `rFactor1VR-<version>-Setup.exe`. Keep the detected rFactor folder, or
   choose another one. The launcher goes into `<rFactor>\rFactor1VR`; no game file is changed by
   the installer.
3. Open **rFactor 1 VR** from the Start menu. On the **Drive** tab, use **Installation and profile**
   to choose a game folder and driver. Pick a mod (or **None** for any car on any track), then
   choose a car, track and driving mode.
   - **Practice**: alone on the track.
   - **Race**: rFactor's quick race against the AI. Set its opponents, laps, AI strength and the
     rest under **Race settings**; what you change there is written into the profile when you
     launch.
   - **Main menu**: rFactor's menus, as usual.
4. Connect your headset and click **Launch VR**. rFactor skips its intro videos and, for Practice
   and Race, loads your track and puts you in the cockpit of your car. **Launch** does the same
   without VR. Untick **Skip the intro videos** to see them.
5. Quit rFactor as usual. The launcher takes its files out of the game folder and puts your
   settings back. After a crash or a power cut, click **Restore original files**.

The portable ZIP works the same way: extract it into your rFactor folder and run
`rFactor1VR\rFactor1VR.exe`.

Use **Browse** on either preview card to search by name or filename. The cards use artwork from
your installed content when available. Use the card’s **⋯** menu to import a local image or restore
the installed artwork. **Capture car preview** briefly opens rFactor’s showroom, saves an image of
the selected car, and closes the game. Your imported and captured previews stay in the launcher’s
local settings.

**Generate missing car previews** checks the selected installation across all series and opens the
showroom for each drivable car still missing artwork. Existing previews are kept. Use **Stop after
this car** to pause, then run the same action again to pick up the remaining cars.

Use the **Video** tab to pick a display adapter, resolution, windowed or fullscreen mode, shader
level, desktop anti-aliasing, VSync, widescreen UI, multiview and game language. The launcher
uses these settings in place of rFactor's Video Setup dialog. VR and showroom capture use
windowed mode. If the selected fullscreen mode is unavailable, the launcher opens the game in
a window and reports the fallback.

### Post-processing filters

In **Video → Filters**, choose a **Desktop filter** and a **VR filter** for each game folder.
**Original** skips post-processing. Try **Natural** for a little sharpening, **Vivid** for
stronger colours, **Muted** for softer contrast, **Cinematic** for adaptive exposure or
**Classic** for a warm tint. **Clear VR** favours cockpit detail, **Golden Hour** warms the
sunlight and **Endurance** balances bright skies with darker interiors. Changes apply on the next launch. The HUD,
menus and showroom previews stay unchanged.

Open **Manage filters…** to compare the effect on your latest screenshot. Drag the divider
with the slider or choose another JPG, BMP or PNG. With no screenshot, you get a colour chart.
The preview estimates the settled exposure. In VR both eyes share the same exposure, and
the desktop mirror shows the filtered left eye.

Edit **Day** and **Night** separately. **Automatic** blends them using the track's sun position.
**Always Day** or **Always Night** locks one look for the entire session. You can adjust colour,
sharpening, bloom and exposure. **Save as…** makes an editable copy of any built-in.
Choose **Use on desktop** or **Use in VR**, then **Done** and **Save settings**.

- **Colour** adjusts vibrance, tint and colour temperature in kelvin.
- **Tone** adjusts black and white points, softens bright highlights with a filmic shoulder
  and lets you warm or cool shadows and highlights separately. Vignette applies only on desktop.
- **Grade** imports a 3D `.cube` file with 2 to 65 samples per axis. The preset embeds a
  resampled 16³ table. Day and Night have separate strengths. Twilight day bias changes
  how long the Day look lasts around sunrise and sunset in Automatic mode.
- **Bloom** separates the tight glow, wide halo and horizontal glare streaks.
  A larger soft knee makes the threshold more gradual.
- **Exposure** can favour the centre, protect highlights and react at different speeds
  to light and dark. Set Darken to zero to use the same speed for both directions.

Custom presets are shared across game folders in `%LOCALAPPDATA%\rFactor1VR\filters`.
**Export…** and **Import…** share `.rf1vrfilter.json` files. Import creates a new copy.
Version 1 presets still open. New saves use version 2.

**Import AC…** reads an Assetto Corsa post-processing INI. Review the conversion before
saving. The launcher maps supported colour values and estimates exposure, gamma, white
balance, tone mapping and glare for rFactor. It skips scripts, external assets, weather
logic and CSP or Pure extensions. Both times of day start with the same imported look.

### DLSS 5 Neural Rendering on desktop

This experimental feature is off by default. In **Video → Configure DLSS 5…**, choose
your own 64-bit `nvngx_dlssnr.dll`. The launcher checks the file's signature and remembers
its SHA-256 for this game folder. A changed file requires a fresh selection. An unverified
file requires explicit approval and runs with your Windows account's permissions.
Only choose a runtime you trust. The NVIDIA runtime is not included.

Try **Screenshots → DLSS 5 copy…** first. It saves a separate PNG and processes everything
in the screenshot, including any HUD. To process the 3D scene while driving, enable
**live rendering** and save settings. The desktop renderer uses D3D9On12 and waits for
the same frame to return from a 64-bit helper before applying your filter and drawing the HUD.
VR and showroom sessions bypass neural rendering.

Start with one pass. Lower **Resolution** to reduce GPU work. Live rendering can reduce
frame rate and increase input latency. GPU, driver and runtime compatibility varies.
If processing fails during a drive, the game continues with the ordinary scene and your
chosen filter. Check `neural-helper.log` and `proxy.log` in that session's logs.

## Modern and Classic interface

The launcher opens in the **Modern** interface: pages grouped under **Drive**, **Results**,
**Content**, **Media** and **Settings**. **Content → Cars** and **Content → Tracks** show every
installed car and track as a picture, with a filter, a series list, the details of the selected one
and your best laps with it. **Select for Quick drive** (or a double-click) puts it on Quick drive;
**Change…** on Quick drive's car and track cards opens these pages. To pick by name without leaving
Quick drive, type in **Find a car…** or **Find a track…** beside the list: what matches drops down
(by name, and for cars also team, driver, number or class; for tracks venue or location), and Enter
or a click picks it. The Classic interface's **Browse** finds by the same words.

To rate a car or a track from 1 to 5, click the circles beside its name on Quick drive's cards or in
its details on **Content → Cars** and **Tracks**: 1 shows red, 2 orange, 3 yellow, 4 light green and
5 green. Clicking the rating already set clears it. The Cars and Tracks pictures show the ratings,
which count for every rFactor install (they are kept in `%LOCALAPPDATA%\rFactor1VR\ratings.json`).

**Settings → Advanced → Appearance → Theme** changes the Modern interface's look: **Dark blue** (the
default), **rFactor** (black, white and the logo's orange-red, with square corners and capitals) or
**Bohloney** (black, red and orange, with slanted buttons, cut card corners and italic capitals). It
changes at once and is remembered.

Press **F12** in rFactor, flat or in VR, to take a screenshot (F12 is rFactor's Screenshot control;
rebind it on the **Controls** page if you like). **Media → Screenshots** shows them, newest first,
with Open, Show in folder, Copy and Delete; **Save them as** picks JPG, PNG (no loss), BMP or DDS.
rFactor keeps them in the install's `UserData\ScreenShots` folder. A screenshot taken while driving
shows the car, track and session it was taken in (from rFactor's results for that session), and
**Use as car preview** or **Use as track preview** makes it that car's or track's picture in the
launcher.

The **Classic** interface is the earlier window with tabs. Both use the same settings, presets,
times and championships. Switch under **Settings → Advanced** (in Classic, on the **Advanced**
tab); the launcher remembers the choice. `rFactor1VR.exe --classic` or `--modern` opens one for a
single launch. The rest of this page names the tabs as Classic shows them; in Modern they are pages
of the same names.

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
  When the runtime is SteamVR and it is not running, Launch VR starts it first.
- **VR → Headset → VR resolution** sizes the eye images as a share of what the runtime asks for
  (100% by default). SteamVR asks for larger images on faster graphics cards and wide-angle headsets;
  if the headset stutters because rFactor cannot keep up, try 80%.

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
    the profile's bindings, and **Save…** or **Load…** sets of bindings. Press a button or key, or
    move an axis, and its bindings light up: bright green where a launcher session uses them, dim
    where it does not (the profile's under a launcher binding). The **Live** column shows how far an
    axis is pressed, or that a binding's controller is not connected.
  - **Live input…** shows what each controller sends, named as rFactor names it (JOY1 X axis −,
    JOY2 Button 5), and tests force feedback.

  Controls you do not bind keep the profile's, as set in rFactor's own Controls menu. Controllers
  are found by name at each launch, so it does not matter which one rFactor numbers JOY1. rFactor
  reads at most six controllers.
- **Chase camera**: use **Driving Cameras** to cycle through Swingman, or press **Page Up**
  to open it directly. Both bindings are under **Views**.
  Orbit with the right stick on an Xbox-compatible controller or by dragging with the right
  mouse button by default. Scroll to zoom. **Numpad 5** resets the view. Under **Controls → Chase
  camera**, set vertical inversion, horizontal-only orbit, mouse activation, mouse and stick
  sensitivity, and the maximum zoom-out distance in metres. A distance of 0 uses the car’s built-in limit.
- **Steering and force feedback → Use these steering and force-feedback settings** sets the wheel
  physical wheel rotation, the range needed to reach full lock, speed-sensitive steering, and force feedback.
  Set the physical range to your wheel driver's value. A smaller full-lock range uses less wheel or stick
  travel on a paired analogue steering axis. Speed-sensitive steering defaults to 0% in launcher overrides.
- **Xbox controller rumble (%)** makes rFactor's force feedback effects (impacts, kerbs, jolts)
  rumble an Xbox controller, which rFactor cannot do itself: 300% by default, 100 to 400, 0 off.
  Choose **Rumble pad** as the force feedback device, with effects. The controller rumbles only
  while you drive with it, and not while a force-feedback wheel is connected. **Live input…**
  tests an Xbox controller's rumble.
- **Engine rumble (%)** and **Braking rumble (%)** add what rFactor never sends a controller, built
  from its telemetry: the engine on the light motor, rising with the revs and pulsing at the rev
  limiter (40% by default), and braking on the heavy motor, pulsing when a wheel locks (60%).
  0% turns each off. They need **Xbox controller rumble (%)** on, but not rFactor's force feedback.

The bindings and settings go into the profile's controller file for the session only and are put
back when rFactor closes. A change you make in rFactor's own Controls menu during the session is
kept.

## Times, setups, replays and championships

- **Times** keeps a copy of every results file rFactor writes (rFactor itself keeps only its
  newest few): your best lap with each car on each track, with its sectors and the optimal lap,
  every session with its standings and laps, and driving statistics by car, track, class or
  series. Only laps you drove yourself count. The Drive tab shows your best with the selected car
  on the selected track.
- **Drive → Save as…** keeps the series, car, track, session and race settings as a preset.
- **Setups** lists the setups saved in rFactor's garage for each track, shows their values side by
  side, and imports, exports, copies, renames and deletes them.
- **Replays** lists the replays rFactor saved, with their track, cars and length. **Keep** renames
  one that rFactor would otherwise replace with a newer replay of the same track. **Recording**
  sets rFactor's replay options.
- **Championships** runs a series of quick races in one car with a points system. Create one with
  **New…** (it takes the Drive tab's series, car and race settings), add its tracks as rounds, and
  click **Start round** (or **Start round in VR**). After each race the result is added to the round
  and the standings are updated.

## Mods

- **Mods → Install from an archive** takes a downloaded `.rar`, `.zip` or `.7z` car or track mod.
  The archive is unpacked into a temporary folder first. You see which files go where, and which
  existing files would be replaced, before anything changes. Programs inside archives are never
  run. An archive without a `GameData` folder, such as a track's own folder or its files loose,
  is placed by the track's `.scn` or the car's `.gen` file, which name the folders they belong in.
- **Content → Get mods** (the Classic interface: **Get mods…** on the Mods tab) shows Classic
  Motorsport Hub, OverTake and ModDB in a browser inside the launcher. Their pages get an
  **Install** button beside each mod. It downloads the mod the site's own way and installs it into
  the install chosen on Quick drive, after the same preview as **Install from an archive**. The
  list on the left gathers the mods on the page, with a filter, their details on hover, and
  **Install** (or **Open** for a mod listed on a category page). Clicking a mod there shows it on
  the page, and the list folds away with the arrow at its top. Some OverTake downloads need a free
  account there, which you sign in to in that browser.
  **Clear sign-ins** signs you out again. Only mod archives (`.zip`, `.rar`, `.7z`) are
  downloaded, into `%LOCALAPPDATA%\rFactor1VR\Downloads`; for anything else, **Open in your
  browser** opens the page in your own. Get mods needs Microsoft Edge WebView2, which comes with
  Windows 11 and most Windows 10 PCs.
- **Mods → Installed with rFactor 1 VR → Uninstall** removes exactly the files a mod added and puts
  back any file it replaced. Files changed since then are left alone.
- Cars and tracks that no mod lists (loose content) can be driven with **None: any car on any
  track** in the Drive tab's Mod list. In a race you race cars of your car's class on the track you
  pick; the mod file rFactor 1 VR adds for this is removed again after the session.
- **Mods → Content check** lists what would keep rFactor from loading a car or track, such as files
  a car names that are not installed (often a shared pack of the mod) or a track without an AI
  path.
- **Drive → Add folder…** adds another rFactor folder, for example a copy kept for one league's mods.
  Each folder keeps its own mod receipts and recovery data.
- Cars, tracks and mods you copy into the game folder yourself show up when you switch back to the
  launcher; it says what it found. **Refresh** (Modern, top right), **Refresh content** (Classic,
  beside **Add folder…**) or F5 read the folder again at once.

Another mod's `d3d9.dll` in the game folder (a ReShade or ENB, say) cannot run alongside rFactor 1
VR; the launcher names it and asks you to move it out first.

## Updates

The launcher checks GitHub for a newer release when it starts; when there is one, an **Update
available** button shows next to **?** in the corner. Click it (or open **Help / About** with **?**
or F1) and click **Download and install…**: the launcher
downloads the new `Setup.exe`, checks it against the release's SHA-256, closes, and the installer
updates the same rFactor folder. Your settings are kept. Close rFactor first. **Check for updates at
startup** and **Include experimental releases** are in the same window.

## Help

Use **Open logs** in the launcher and attach the newest session folder when you report a problem.
For a crash, tick **Diagnostic logging** on the Logs tab and reproduce it: the session folder then
also holds rFactor's own trace (`trace.txt`), the last files rFactor opened (in `proxy.log`) and a
full-memory crash dump (`rFactor-<process id>.dmp`, often over 1 GB; only the newest three are kept).
Each part can be turned off on its own.
Settings, mod receipts, logs, Get mods' downloads and its sign-ins live in
`%LOCALAPPDATA%\rFactor1VR`. They are kept when you update or uninstall.

Uninstalling rFactor 1 VR leaves mods you installed with it in the game folder. To remove them,
uninstall them on the Mods tab first.

rFactor 1 VR needs your own copy of rFactor. No game files, saves or mods are included.

## Building

`tools/build.ps1` builds the 32-bit renderer (`d3d9.dll`, MSVC x86 with CMake and Ninja), the
launcher's 64-bit controller reader (`driving_input.dll`, DirectInput), the desktop neural helper
and caller shim, and the launcher (.NET 10). `tools/bootstrap.ps1` fetches the pinned MinHook and OpenXR SDK sources.
The Windows SDK's `fxc.exe` compiles the filter shaders into the renderer during the build.
`tools/package.ps1 -Version 0.1.0` builds both from committed source and writes the installer
(Inno Setup 7), the portable ZIP and `SHA256SUMS.txt` to `artifacts/packages`.

## Third-party software

- OpenXR loader (Apache 2.0; the other licenses of its parts are listed there): `licenses\OpenXR`.
- MinHook (BSD 2-clause): `licenses\MinHook`.
- SharpCompress (MIT): `licenses\SharpCompress`.
- ComfyUI-DLSS5-NR caller shim (MIT) in `licenses\Neural`.
