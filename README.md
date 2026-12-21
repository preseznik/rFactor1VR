# rFactor 1 VR

Play rFactor (2005) in stereo VR with head tracking, with a launcher that picks your mod, car and
track, installs downloaded car and track mods, and keeps seat and HUD settings for each mod.

## Get started

**Already using Open-rFactor?** Run Setup and choose the game data folder containing
`GameData` and `UIData\UI.OSC`. A data-only installation opens in 64-bit mode without
`rFactor.exe`. The launcher puts its modified engine in `rFactor1VR\rfpc`, leaving
your existing engine in place. See [Open-rFactor](#open-rfactor--vulkan-and-experimental-openxr)
below for setup and compatibility.

### Original rFactor · Direct3D 9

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

### Open-rFactor · Vulkan and experimental OpenXR

In either launcher interface, open **Drive → Engine** and select **Open-rFactor · Vulkan 64-bit**.
The Modern interface keeps **Drive**, **Results**, **Content**, **Media** and **Settings** in the
same order for both engines. Switch back to **rFactor · Direct3D 9** on Quick Drive. The launcher
remembers your engine choice. Open-rFactor has separate profiles, replays, setups and screenshots.

1. Quick Drive defaults to the data folder you installed into when there is no `rFactor.exe`.
   Otherwise it uses your selected Direct3D 9 game folder. To use different data, open
   **Installation and profile → Choose game data…** and save your choice. The launcher detects the included
   `rfpc/rfpc.exe`. This [modified engine build](openrfactor/README.md) adds Quick Drive and native
   OpenXR to [Open-rFactor, by retromodding90](https://github.com/retromodding90/Open-rFactor).
   The bundled engine provides Quick Drive, VR, filters, driving apps and the launcher's
   multiplayer integration. If you previously selected a different executable, click
   **Use bundled engine** under **Installation and profile**. With original game data,
   the launcher can also open a stock engine at its desktop main menu. You can keep the
   bundled engine selected and race with drivers using stock Open-rFactor 0.8.1.
2. The bundled engine reads content when you open Quick Drive. **Read content** refreshes the catalog
   after installing mods. The first scan copies UserData into the launcher's separate folder.
   New setups include loose mods. Existing setups keep their saved choice. **Mods → Check content**
   compares both catalogs and reports missing paths and unreadable mounted content.
   If you have no profile, launch **Main menu**, create one and refresh.
3. Pick **Practice** or **Race**, a series, car and layout. The Quick Drive cards and the **Cars** and
   **Tracks** browsers share artwork, tags and ratings with the original engine for the same loose content.
   Set time of day with the slider or choose a time mode. **Race settings** includes start type, race
   length, AI strength, rules, damage, wear, weather and time multiplier. Drive presets are shared.
   Open-rFactor keeps its weather, time multiplier and limits of 103 opponents and 1,500 laps when
   you save the same preset in Direct3D 9 without changing those distances or grid sizes.
   To copy a drive once, open **Installation and profile** and choose **Use Direct3D 9 selection**
   or **Use Open-rFactor selection**. Select the same game folder in both engines first. The launcher
   checks the series and full car and layout paths. Switching engines alone keeps your separate choices.
4. Choose the desktop and VR filters on **Video**. **Manage filters…**
   opens the shared preset library. Presets can adjust the grade at dawn, noon, dusk and night, meter the
   track through the cockpit, and shape haze, sun shafts, bloom and headlight streaks. Both eyes share
   the exposure. Lens dirt, ghosts, colour fringing and barrel distortion are desktop effects.
5. On **Apps**, enable the app bar and choose a screen edge. Each engine remembers its own edge.
   While driving, move the mouse to that edge of the game window and select an app.
   The bar runs vertically on the sides and horizontally at the top or bottom. In VR, use the
   desktop mirror. Moving the mouse also shows a pointer in the headset. Drag an app by
   its title bar or resize it from the lower-right corner. Click **‹ Apps** to switch apps.
   - **Filters** switches looks and shows the live histogram and exposure. **Tune** has 24 adjustments
     across Basic, Exposure, Lens and Adaptive. Change day, night or both. **Save copy** keeps a new
     preset and **Use on track** pins the look to this layout. Enable **Switch filters while driving**
     on Video to cycle with **Ctrl+Shift+F** or compare with Original using **Ctrl+Shift+C**.
   - **Seat & HUD** moves the cockpit eye point and the instruments independently. Choose **This car** or **Series** before saving. **Cancel** restores the placement you opened with. Desktop and VR have independent placements. On **VR**, you can also set mirrors for each car or series.
     Configure the shared keyboard, gamepad and wheel shortcuts under **Controls → In-game seat and HUD panel**.
     With the default keys, Tab opens the panel, H switches between seat and HUD, Enter saves and Esc cancels.
   - **Graphics** adjusts road and paint shading, reflections and lighting during the drive. **Restore launch settings** returns to the selected graphics profile. In Open-rFactor, **Wet road** on **Auto** follows the visible weather. A percentage keeps the pavement looking wet even under a clear sky.
   - **Weather** changes the sky while you drive. Drag the 24-hour slider, click **Dawn**, **Noon**, **Dusk** or **Night**, or choose **Follow race time**. In Open-rFactor, selecting a new sky hides session rain. Click **Rain** to show it again or choose **Original** to follow the session. Changing the time alone leaves rain as it was. The session clock and tyre grip stay under the game's control.
     With dynamic sky enabled, Open-rFactor automatically supplies a sky dome for custom tracks that lack a usable one. This works on desktop and in VR and leaves the track files untouched.
   - **Controls** shows the profile's uniquely bound keyboard actions. Click an action, press a free key, then drive with it immediately. Escape cancels capture. Reset one binding or all bindings. These edits last for the session.
6. On **Video** choose desktop mirrors. On **VR** choose per-eye resolution, mirrors and the driving HUD.
   **VR runtime** offers the system default, VDXR and SteamVR. Connect your headset before **Launch VR**.
   The launcher starts SteamVR if needed. The selection applies to this game session and leaves the Windows default unchanged.
   Choose a keyboard shortcut or controller button under **Controls → Recentre in VR**.
   **Open logs** opens the engine's isolated run directory.
7. On **Controls → Chase camera**, adjust sensitivity, vertical inversion, horizontal orbit and zoom limits.
   While driving, use **Driving Cameras** to cycle to Swingman or press **Page Up** with default bindings.
   Hold the right mouse button to orbit or scroll to zoom. Free Move also requires the right
   button for mouse look. Release it to use the pointer, even with apps off. The right stick
   also orbits the car. **Numpad 5** resets the view.

Open-rFactor starts with your saved Direct3D 9 runtime and chase camera settings, then remembers its own choices.
The bundled engine also supports cockpit near clipping, the VR comfort setting, a left-eye desktop
mirror, steering and force-feedback overrides and Xbox controller rumble.
**Video → Graphics profiles…** saves the Vulkan rendering switches, exposure, mirror modes,
HUD size and position, and direct sharing alongside the common graphics choices. The chosen adapter,
DLSS runtime approval, disabled mods and frame-time recording stay local.

By default, desktop uses the car’s cockpit mirrors. VR also shows a centre virtual mirror above the
driving instruments. The VR panel stays in front of the seat as you turn your head. You can keep the
virtual mirrors visible with the HUD hidden, choose side mirrors, or turn mirrors off. **Use player
profile** restores the engine’s mirror settings. These choices leave the original player file unchanged.
The integrated Vulkan engine supports five driving apps. With three VR composition layers you can
move the app independently of the driving HUD. On a two-layer runtime the app shares the HUD layer
while it is open.

For experimental desktop neural rendering, open **Video → Configure desktop DLSS 5…** and choose your
64-bit runtime. **DLSS 5 screenshot copy…** processes a saved image. Live rendering processes
the world before the display filter and HUD. Matching frames can add input latency. A missed
deadline shows the current filtered scene while the helper recovers. **Pipelined correction**
lets driving continue while the helper works. It applies recent colour changes to matching areas
of the current view. **Direct sharing** is an experimental option for matching frames.
During a desktop drive with live rendering enabled, open **Graphics → DLSS 5** to bypass
the effect, switch modes or adjust strength, local tone, detail and blend. The counters show how
often the game applied a new correction, reused a recent one or skipped the effect.
**Restore launch settings** resets the look. These changes last for this session.

Open **Lap times** and **Statistics** to review drives from the selected Open-rFactor profile.
Quick Drive shows your best player-driven lap for the selected car and layout. The car card’s
**⋯** menu can generate a showroom preview. **Generate missing car previews…** runs the showroom
once per missing image. You can stop the batch after the current car. **Replays** opens recordings in the native replay
studio. Choose **Play in VR** for a stereo replay. Press **F10** to switch between the
tracked view and the studio controls. **Esc** returns from the tracked view to the studio.

Create a **Championship** from Quick Drive and add layouts with their own time, weather,
time multiplier, grid size and lap count. Pick a points system, reorder rounds and choose desktop or VR for each round. After the
race, the launcher updates the standings from your profile’s result file.
In **Setups**, select a saved setup to copy it to the selected track, rename, export or
delete it. You can also import a setup. Save permanent controller changes in **Controls**.

To share bindings, select **Open-rFactor → Settings → Controls → Mirror Direct3D 9 controls**.
Each drive starts with a copy of the selected Direct3D 9 profile's controller file, including
launcher overrides enabled for desktop or VR. Open-rFactor supports buttons 1–32 per device.
Turn mirroring off to return to the independent Open-rFactor bindings. Changes made in the
mirrored session stay in that session.
**Screenshots**, **Mods**, **Advanced** and **Logs** use the selected installation.
**Mods → Install from archive…** copies a ZIP or 7z file into the selected game's `Mods` folder.
Enabling or disabling a package changes which content Open-rFactor mounts. Use **Logs** to
record per-frame desktop timings for a drive.

### Classic Quick Drive

Use **Browse** on either preview card to search by name or filename. The cards use artwork from
your installed content when available. Use the card’s **⋯** menu to import a local image or restore
the installed artwork. Use **Capture car preview** on Quick drive or **Generate preview** in a
selected car’s details under **Content → Cars**. The launcher runs rFactor’s showroom in the
background, saves the preview locally and closes the game.

**Generate missing car previews** on either page checks all series in the selected installation and
keeps existing artwork. **Cancel generation** stops the scan or closes the current showroom.
Completed previews stay saved. Run the same action again to resume.

On **Quick drive**, choose Practice or Race and drag **Time of day** to set a start time to the
minute. **Time mode** also offers the mod’s default, random daylight or a random time. Practice
and race keep separate times in the driver profile and in saved drive presets. This sets the
game clock independently of the filter’s visual sky override.

Use the **Video** tab to pick a display adapter, resolution, windowed or fullscreen mode, shader
level, desktop anti-aliasing, VSync, widescreen UI, multiview and game language. The launcher
uses these settings in place of rFactor's Video Setup dialog. VR and showroom capture use
windowed mode. If the selected fullscreen mode is unavailable, the launcher opens the game in
a window and reports the fallback.

### In-game apps

In **Settings → Apps** (Classic has an **Apps** tab), turn on **Show in-game apps
while driving**. Pick Top, Bottom, Left or Right. The default is Top. Start a drive
and pause the pointer at that edge of the focused game window. Click an app in the
bar. In VR, use the mouse in the game window. The bar and apps stay open when
you move or click elsewhere. Click **×** or press **Esc** to close them.

**Use high-resolution, movable app windows** is on by default for both engines.
Drag the title bar to move a window or the lower-right grip to resize it. Each app
remembers its position and size for this drive. Click **‹ Apps** to return to the
bar. Turn this option off to keep the original fixed layout.

- **Filters** lists the looks available at launch, including custom filters.
  Compare with Original and restore the last look. Filter hotkeys are optional.
  Choose **Tune** to change Day or Night settings while driving. Use **Basic**,
  **Exposure**, **Lens** and **Adaptive** to adjust the look. **Undo** reverses the
  last edit and **Reset** restores the launch values. The histogram and exposure
  readout appear when the depth meter has a reading. Click the EV value to hide them.
  **Save as** adds a copy to the library with “· Drive” in its name. Rename it in
  **Manage filters…**. **Use on track** remembers the current look for this layout,
  game folder and display mode. It saves a copy if needed. **Unpin** restores the
  normal desktop or VR choice on the next launch.
- **Seat & HUD** moves the camera and instruments in centimetres. On desktop,
  increasing HUD distance or reducing width makes the HUD smaller. Use the wheel
  over a value or click **−** and **+**. **Reset** returns to launch values.
  **Save** updates the same car or mod presets used in VR. **Cancel**, closing
  the app or switching apps discards unsaved edits.
- **Graphics** controls material shading, wet roads, reflections and lighting.
  For **DLSS 5**, first configure and enable live rendering in Video for a desktop
  drive. You can then bypass it or adjust strength, local tone, detail and blend.
  The app cannot select or authorize a runtime.
- **Weather** changes the visual sky and time for this drive. Use the arrows to
  cycle skies. Drag the time slider from 00:00 to 23:59, use **−** or **+** for
  one-minute adjustments, or scroll over it for five-minute steps. **Dawn**,
  **Noon**, **Dusk** and **Night** are shortcuts. **Original** keeps the game's
  weather when you adjust the time. In Direct3D 9 the original sky texture is
  relit, so a sun painted into it stays in place.
  **Follow race time** keeps the chosen weather and follows the game clock again.
  **Restore launch weather and time** also resets sky layers, scattering and cloud
  shadows. Race timing, grip, native shadows and headlight rules stay unchanged.
- **Controls** lists actions that already have a unique keyboard key. Click a key,
  then press a free key. **Esc** cancels capture. Reset one binding or all of them.
  Use the launcher for permanent assignments, unbound actions, wheels and controllers.

Apps use D3D9On12 and are off by default. Unsaved adjustments, graphics changes
and key assignments last until the game closes.

### Graphics profiles

Open **Video → Graphics profiles…** in either launcher. **Save as…** stores your
current display settings, desktop and VR filters, materials, weather, lighting,
DLSS 5 tuning, VR graphics and Apps settings together. **Update** replaces the
selected profile with the current choices. **Load** applies it to the launcher.
Choose **Save settings** or start a drive to keep those choices.

Profiles are shared across game folders on this PC. They keep a copy of each
selected custom filter. Loading an older profile recovers an edited or deleted
look as a separate copy. Existing track-specific filter assignments still take
priority. Your drive preset, controls, language and DLSS runtime approval stay
local. Configure the runtime before loading a profile with live DLSS 5 enabled.
In-game changes only last for the drive unless the app offers a save action.

### Post-processing filters

In **Video → Filters**, choose a **Desktop filter** and a **VR filter** for each game folder.
**Original** skips the colour filter. Try **Natural** for a little sharpening, **Vivid** for
stronger colours, **Muted** for softer contrast, **Cinematic** for adaptive exposure or
**Classic** for a warm tint. **Clear VR** favours cockpit detail, **Golden Hour** warms the
sunlight and **Endurance** balances bright skies with darker interiors. Changes apply on the next launch. The HUD,
menus and showroom previews stay unchanged.

Try these presets for different conditions.

| Preset | Where to start |
|---|---|
| **Pure Natural** | Neutral daylight, gentle highlight desaturation and light atmospheric haze |
| **Photographic** | Brighter highlights, a stronger tone curve and star-shaped glare |
| **Golden Sunset** | Warm late-afternoon light, low haze and pronounced sun shafts |
| **Endurance Pro** | Metering around the road, quick adjustment to bright exits and slower shadow recovery |
| **Crystal VR** | Cockpit clarity with a custom tone curve and restrained bloom |
| **Pure Dynamic** | Balanced daylight with exposure that follows sunlight and cloud shadows |
| **Nordschleife** | Cooler forest shade, distance haze and extra near-road detail |
| **Motorsport TV** | Crisp, saturated race coverage with a mild camera effect on desktop |
| **Midnight Racing** | Warm lights, softer glow and a stable view under headlights |
| **Crystal VR+** | Restrained glare and steadier exposure across both eyes |

These are native rFactor presets. They require no Assetto Corsa installation. Golden Sunset
changes the lighting treatment and leaves the session clock alone.

Enable **Switch filters while driving** before starting a session. With the game in focus,
press **Ctrl+Shift+F** for the next look and **Ctrl+Shift+C** to compare with Original.
Press the comparison shortcut again to restore the look. Both eyes change together in VR.
The shortcuts change the active preset for this drive. Neural rendering stays as configured.
The launcher takes up to 64 looks from your library at launch. If a shortcut
conflicts with a driving control, the game keeps the binding and the session log explains why.
Desktop uses D3D9On12 if the selected look or live library needs scene depth.
Comparing with Original also removes the active preset's sunlight and atmosphere.
Separate lighting, shadow, ambient occlusion and haze settings remain active.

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
  Choose Original for the original filmic control, Reinhard for gentle compression, ACES fitted
  for stronger contrast, AgX-inspired for softer colour near white, or Hable for a film-like
  response. Custom exposes toe, midpoint and shoulder. The game supplies a display-encoded
  scene. Detail already clipped to white cannot be recovered.
- **Grade** accepts a 3D `.cube` or a horizontal PNG colour strip with 2 to 65 samples per axis.
  Imports embed a 32³ table. Choose **Import tables at 64³** before importing for higher
  precision and a larger preset file. Older 16³ tables still work. Day and Night have
  separate strengths. Twilight day bias changes
  how long the Day look lasts around sunrise and sunset in Automatic mode.
- **Bloom** separates the tight glow, wide halo and horizontal glare streaks.
  A larger soft knee makes the threshold more gradual.
- **Exposure** can favour the centre, protect highlights and react at different speeds
  to light and dark. Set Darken to zero to use the same speed for both directions.
- **Metering** sets the size and position of the area used for adaptive exposure. Reduce
  its height to give the dashboard and sky less influence. Adjust gamma, contrast and
  saturation as exposure changes. Both eyes use the same exposure.
- **Daylight** adjusts brightness at dawn, noon, dusk and night in Automatic mode.
  Sun glow and light shafts use the track's sun direction and each eye's view and depth.
  They fade out at the edge of the view and stop behind opaque obstructions.
- **Lens** controls star streaks and how exposure affects bloom. On desktop, add ghosts,
  diffraction rings or lens dirt. The preset embeds a 128 × 128 greyscale mask from your
  image. White admits the most glare. Removing the image restores the built-in pattern.
- **Histogram** works with adaptive exposure. Trim the darkest and brightest samples,
  reduce the influence of the sky and nearby cockpit, and set stability, tunnel speeds
  and night protection. Tunnel response estimates changes from brightness and visible
  sky. Without usable depth the filter falls back to standard metering.
- **Adaptive** responds to visible sunlight, cloud cover, cloud shadows, wet roads and
  headlights in **Automatic** mode. Adjust warmth, saturation, contrast, bloom and haze
  at dawn, noon, dusk and night. Weather and wet-road effects use your scene settings.
- **Camera** adjusts star rotation, softness and dispersion, streak colour, diffuse
  bloom and red halation. Sun flare, grain, colour fringing and lens distortion apply
  only on desktop. Use **Tone** to adjust filmic contrast.
- **Atmosphere** adds distance haze that changes colour with the sun, horizon scattering,
  distant desaturation and low fog relative to the camera. Check it and the sun controls
  in the cockpit. Still previews have no scene depth, camera orientation or time of day.

Custom presets are shared across game folders in `%LOCALAPPDATA%\rFactor1VR\filters`.
**Export…** and **Import…** share `.rf1vrfilter.json` files. Import creates a new copy.
Versions 1 through 3 still open. New saves use version 4.

**Import AC…** reads an Assetto Corsa post-processing INI. Review the conversion before
saving. The report lists mapped, estimated and skipped settings. Exposure bounds and delay,
metering, gamma, white balance, tone mapping, bloom, star streaks and sun shafts use the
closest supported controls. Supported extensions include metering areas, adaptation
speeds, filmic contrast and colour grading. To load a referenced table, select the INI
in AC's `system/cfg/ppfilters`. The launcher looks for the table by filename in that
installation's `extension/textures/color_grading` folder. It also accepts embedded PNG
tables. Scripts, weather logic and unsupported settings are skipped. HDR exposure is
estimated for rFactor's display range. Both times of day start with the same imported look.

### Materials, lighting and shadows

In **Video**, open **Desktop effects…** or **VR effects…**, then **Apply** and save settings.
All effects start off. Each game folder remembers separate desktop and VR choices.

- **Sky and weather** adds a moving sky driven by the track clock and sun direction.
  Try **Fair weather**, **High cirrus**, **Broken clouds** or **Approaching storm**.
  **Golden hour**, **Sunset through broken clouds**, **Blue hour** and **Moonlit night**
  also set the visual time. The first three find the evening light for the track,
  and Moonlit night starts at midnight. Select **Use preset time for this track**
  to return to that lighting after moving the slider. **Clear**, **Overcast** and
  **Changing** are still available. Changing cycles through lighter and heavier
  cloud cover every ten minutes of simulated time. **Atmospheric
  scattering** controls the glow near the sun and how quickly distant scenery fades.
  Start at 55%. Select **Original** to leave the track's sky alone. These visual
  settings use D3D9On12 and leave race weather and grip unchanged. Enable enhanced
  materials as well to see sunlight on supported surfaces change with the clouds.
- **Visual time of day** follows the race by default. Drag the slider to set
  lighting to a fixed time with any sky. Custom skies also move the visual sun.
  Check **Follow race time** to return to the game's clock.
  The race clock and moving clouds continue normally. The game still draws its
  own shadows and lights according to race time, so they can differ from the sky.
- **Layered sky** adds a middle deck and high cirrus above the low clouds. The three
  layers drift at different speeds. Open **Weather → Clouds** while driving to adjust
  coverage, density, altitude and wind speed. 100% uses the preset value. Set wind
  to zero to stop drift. **Cloud quality** defaults to **Balanced**. Try **Low** if
  VR frame times increase or **High** for finer detail. Save your preferred values
  separately for desktop and VR in the launcher. In-game edits last for that drive.
  **Cloud shadows** projects the moving lower deck onto the track and cars. Try
  **Broken clouds** with 65% shadows. Shadows fade out near the cockpit and stop
  below the horizon. Clear skies keep your shadow setting for the next cloudy drive.
- **Enhanced materials** changes how supported surfaces respond to light before the
  selected filter runs. Try the default 65% settings with **Original** first. Adjust
  **Asphalt detail** for contrast and sheen on neutral track surfaces, **Paint clear coat**
  for richer paint colour and sun glints, **Reflections** for the angle-dependent strength
  of existing environment maps and **Sunlight** for warmer direct light. Some objects
  share these materials. A slider at zero removes that adjustment. Turn off the option
  to restore the previous lighting mode.
- With **Enhanced materials**, try **Road grain** at 45% for fine texture on supported
  asphalt and **Metallic paint** at 55% for a coloured sheen under the clear coat.
  For **Live sky reflections**, also select a sky other than Original. Start at 60%.
  Look at the bodywork as the clouds move. Both eyes share one sky map and sample it
  from their own viewing angles.
- **Scene reflections** adds visible cars and track scenery to supported reflective
  surfaces. Try 60% with **Enhanced materials**. Each eye traces reflections against
  its own scene depth. Nearby paint can also reflect a narrow strip behind the car
  when rFactor draws a rear mirror. On desktop, use Custom quality with mirrors
  enabled. Unseen areas retain their existing environment and sky. Thin objects,
  screen edges and the rear camera's different viewpoint can still cause breaks.
- **Wet road** darkens supported asphalt and adds a patchy reflective film. Try 70%.
  Wetness uses the same visible scene independently of the paint reflection setting.
  Road textures and geometry vary by track. This effect leaves grip, tyres, physics
  and race weather unchanged.
- **Driving beams** adds two overlapping low beams at dusk. Start at 55%. They follow
  the driving camera before VR head movement. Enable **Follow the car’s headlight
  switch** to use the game's light state, including daytime use and automatic overrides.
  An unavailable state falls back to dusk lighting. Beams light visible surfaces
  without casting new shadows.
- **Night lighting** lifts dim surfaces and adds a halo to visible lights. Try 35%,
  especially if the selected filter also has bloom. Both controls work without
  enhanced materials or sky replacement. For a night race,
  set **Time of day** on Quick drive.
- **Scene-linear HDR** is experimental. Enable **Enhanced materials**, then turn on
  HDR separately for Desktop or VR. The world, including sky, fog and transparent
  effects, keeps bright highlights in a floating-point buffer until one tone map
  per view. The selected filter runs afterwards. The HUD and menus stay separate.
  Output is SDR. No HDR monitor is required. Older game shaders can still clip
  highlights internally. MSAA and high eye resolutions increase GPU memory use.
  Unsupported targets or draw states fall back to SDR.
- **Emissive materials** increases the brightness of recognised track lamps,
  race signals and vehicle lights before tone mapping. Try 40% at Mills after
  dark. The game still controls which lights are on. Other textures, including
  custom lights the renderer does not recognise, keep their original appearance.
  Adjust the strength during a drive under **Road & light** in the graphics app.
  If scene-linear HDR falls back to SDR, the app shows why this control is unavailable.
- **HDR bloom** spreads light from highlights above white before tone mapping.
  Try 40% with the Original filter. If your filter also adds bloom, reduce one
  of the two amounts. Both HDR sliders require **Scene-linear HDR**.

- **Soft diffuse lighting** rolls off bright sunlight on supported opaque surfaces before
  the game's normal colour limit. Try it on a sunlit road or car. It works independently
  of the selected filter, including Original.
- **2× dynamic shadows** draws supported vehicle shadow silhouettes at twice their normal
  width and height, up to 512 × 512. Turn shadows on in rFactor. Look at wheel and wing
  edges on a race grid. This adds draw calls and may reduce frame rate.
  **Shadow softness** smooths these edges. Try 60%, or keep 0% for sharp silhouettes.

Road and paint finishes, vehicle shadows and scene-linear HDR work with native D3D9 and D3D9On12.
Sky effects, scene reflections, wet roads and both night controls use D3D9On12.
These effects can reduce frame rate, particularly at high eye resolutions. They leave game files
and shader archives alone. The renderer keeps the game's lighting on unrecognised materials,
including custom shaders. It keeps the game's shadows for unsupported or distant objects
and when all eight extra maps are in use. VR can reuse the first eye's maps for the second.
To compare a scene effect with the original, turn it off and launch another session.
Switching filters during a drive leaves these effects in place.

- **Ambient occlusion** darkens small gaps and contact areas around the cockpit and track.
  Set the strength, the radius in centimetres and the distance where shading fades out.
  Low, Medium and High take 8, 12 and 16 depth samples. Start with Medium.
- **Atmospheric haze** blends distant scenery towards your chosen colour. Set the amount,
  the starting distance and how many more metres it takes to reach half that amount.

Occlusion and haze use the cockpit scene's depth before the HUD is drawn. Desktop uses
D3D9On12 when either is active. VR uses each eye's own depth. Clear sky pixels are skipped.
Mirrors have depth at the glass, so objects in the reflection have no separate distance.
Views without a usable camera projection skip the effects. A screenshot alone has no depth,
so check these settings while driving.

### DLSS 5 Neural Rendering on desktop

This experimental feature is off by default. In **Video → Configure DLSS 5…**, choose
your own 64-bit `nvngx_dlssnr.dll`. The launcher checks the file's signature and remembers
its SHA-256 for this game folder. A changed file requires a fresh selection. An unverified
file requires explicit approval and runs with your Windows account's permissions.
Only choose a runtime you trust. The NVIDIA runtime is not included.

Try **Screenshots → DLSS 5 copy…** first. It saves a separate PNG and processes everything
in the screenshot, including any HUD. To process the 3D scene while driving, enable
**live rendering** and save settings. The desktop renderer uses D3D9On12. By default it
waits for the 64-bit helper to finish the current frame before applying the filter and HUD.
VR and showroom sessions bypass neural rendering.

Start with **Balanced** (67%). **Performance** (50%), **Quality** (85%) and **Native** (100%)
trade GPU work for detail. Each preset selects one pass. At reduced resolution you can
also process the centre at full resolution for extra detail.

**Overlap processing with the next game frame** is experimental. It keeps the current
scene and applies the previous frame's lighting changes where the image still matches.
Fast motion and camera cuts can weaken the effect. If processing falls behind, the renderer
discards late results and can switch back to matching frames.

Live rendering can reduce
frame rate and increase input latency. GPU, driver and runtime compatibility varies.
If processing fails during a drive, the game continues with the ordinary scene and your
chosen filter. Check `neural-helper.log` and `proxy.log` in that session's logs.

## Multiplayer

Open **Drive → Multiplayer** in Modern or the **Multiplayer** tab in Classic.
**Join** opens first. Choose **Both**, **Internet** or **LAN**, then **Refresh**.
While you browse, the list checks LAN servers every two seconds and Internet
servers about every ten seconds. It checks again when a lobby starts or stops
and after a failed Internet join. A waiting lobby has no active **Join** button.
Both engines appear by default. Original rFactor and Open-rFactor run separate
races. Select a server to switch engines automatically and see its event details,
available cars and a track outline when the layout data is available locally.
**Filters** offers more ways to narrow the list. **Direct IP…** and **Favourites…**
are below the list. The engine selection stays in sync with Quick drive.
For 64-bit races the bundled engine supports stock Open-rFactor **0.8.1** on Windows.
Choose **LAN → Refresh** for a local stock host or connect directly by IP and game port.
Stock drivers can also join a launcher host by IP. Open-rFactor 0.8.0 uses an older
protocol. The launcher's private Internet list only shows servers listed through
rFactor1VR. Stock drivers do not need the launcher to join a reachable address.
Check the version, series and layout before joining. The launcher can detect
missing content but the game makes the final file checks. For an unlisted direct
address choose the engine yourself.

**Player name** is the name other drivers see when you host or join. Use 1–16
letters (A–Z, a–z) or digits (0–9). The launcher remembers this name for both
engines. Your profile, offline driver name and server name stay separate. Use the
same player name for every round of a co-op championship.

1. On the **Host** tab, **Choose car and track…** also updates **Quick drive** when you apply
   your selection. Select an installed
   series, car and track. Temporary Quick drive series and Open-rFactor folder mods
   inside `Mods` are for offline driving.
2. Set the server name, driver slots, optional password,
   event, AI, time, weather and race rules. Practice and qualifying can each be turned off.
   Turning both off leaves a two-minute warm-up so drivers can take their grid slots.
3. Choose **Open lobby**. If **Share event files with guests** is on, confirm
   the files and wait for the ZIP to finish. **Host** and **Host in VR** become
   available once the lobby opens. The host can switch to **Join** to browse
   without closing the lobby. Other drivers use **Join → Refresh**, select the
   event, enter the server password if needed and
   click **Join lobby**. The five red lights mean the host is still preparing the race.
   The lobby shows connected players and the last 24 messages. Selecting a listing
   alone does not send your name or enter chat. Check **Your car** and install any
   missing content. Choose **Ready** to join automatically on desktop or tick
   **Auto-join in VR** first. **Cancel ready** lets you sit out. The ready count
   includes the host. Ready does not reserve a place.
   While waiting, the host can use **Change car and track…** in the lobby to change
   the series, car or layout. **Update lobby and Quick drive** confirms the change
   for both pages. **Cancel** leaves both alone. The lobby stays open, chat continues
   and drivers mark themselves ready again for the new event. Co-op follows its calendar.
4. The host clicks **Host** or **Host in VR**. Chat announces event changes,
   the start and a five-second countdown once the launcher detects the game server.
   When the lights turn green, ready drivers join once the server is available.
   Everyone else can use **Join** or **Join in VR**. Automatic joining requires
   the updated launcher on both PCs.
   On original rFactor, guests can join even while the host is still choosing a car.
   If you chose **Ready** and the selected car matches **Your car**, the game
   confirms **Load Circuit** for you. At the track monitor, click **Race** when
   you're ready to drive.
   Direct IP and older listings without class details use the native car picker.
5. Keep the launcher open. You can still chat while the game runs. If the game
   fails or the host exits it, the lobby returns to waiting with the same drivers,
   password and shared files. The host can try again without rebuilding the ZIP.
   Choose **Ready** again if you already joined. **Close lobby** or leaving
   Multiplayer ends the lobby. A completed co-op round closes its lobby when the
   calendar advances.

Quick drive and **Choose car and track…** automatically select a car’s own series
when there’s a clear match for the car and current layout. For example, picking
an Impreza from **All Tracks and Vehicles** selects **WRC SUBARU 1.2** so rFactor
can find `undershadow.dds`. If several series fit equally well or the layout
is unavailable in the car’s series, check **Series** before starting.

The host confirms any changes to a waiting lobby. Guests use the host’s series.
With sharing enabled, guests can use **Download event content** to get the
series files, eligible cars and track together. Both PCs need the updated launcher.

In multiplayer the Weather app shows the server clock and sky without letting
drivers change them. Launcher listings use the host's event weather. Direct IP
and native servers use the game's sky. Your offline sky settings stay saved.

The lobby and running server are advertised on the LAN. For a direct connection enter the host's
IPv4 address and game port, for example `192.168.1.20:34397`. Saved favourites
remember their engine and switch to it when selected. The launcher handles the query port
(34297 by default, always 100 below the game port). LAN discovery uses UDP 34498
on the local network only. Direct connections rely on the game's own
compatibility checks.

### Cars and optional downloads

Original rFactor loads late joiners’ cars immediately during multiplayer sessions.
This can cause a brief pause as the car loads. The launcher restores your previous
vehicle loading preference after the session.

The host's Quick drive car sets the default class. Click **View allowed cars** to see
which vehicles the installed series assigns to that class. Turn on **Mixed classes**
to add more. Co-op uses the round's car class. For a restricted listing the launcher
selects your Quick drive car if eligible, otherwise the first available car in the
allowed classes. You can change it within that list. Confirm **Load Circuit**
yourself on manual joins, if the car differs, or if a custom menu lacks the
standard button. For vehicles such as the Kodi, the launcher applies
the mod's matching upgrade package for the session and restores the offline career
afterwards. Changing upgrades manually can take the vehicle out of class.
On a launcher-hosted Open-rFactor
server, the host checks each driver's vehicle. The updated launcher also filters
the 64-bit team picker when joining a listed event. Stock 0.8.1 clients can still
join by IP with the right content. Their native picker may show other classes.
Choosing one of those cars causes the host to refuse entry.

**Share event files with guests** starts off.
On Host, enable sharing before opening the lobby. You can also
enable **Offer the updated event for download** when changing a waiting event.
The launcher asks before building a temporary ZIP for the selected series, layout
and eligible cars. The current event stays available while a replacement is prepared.
The ZIP can include the series’ custom menus, driver data, showroom, multiplayer
vehicle scene, their referenced archives and matching showroom video textures.
It also includes engine and gearbox files referenced by car upgrades.
If the series specifies a safety car and the launcher finds it in the series'
vehicle folder, the ZIP includes it and its assets. A safety car parked in the
pits does not count as an AI opponent and cannot be selected by a driver.
For older downloads, reopen the lobby with sharing enabled on the updated host.
Guests can use **Check and repair event content** in the lobby to fetch the
new ZIP and review missing files before installing.
Both the host and guest see a notice when the ZIP includes custom menus.
The stock menus stay untouched.
Share only files you have permission to redistribute.
The host must keep the launcher running. Downloads use TCP one above the game
port (34398 by default). Lobby chat uses the same port. Password-protected
events require the same password for downloads.

Connected drivers receive event changes directly from the host over the encrypted
lobby connection. If content is missing and the host offers it, click **Download
event content** in the lobby. Both launchers need this feature for pre-race downloads.
You can also select a running server and request its ZIP directly.
Only accept content from a host you trust. Review the files before confirming installation.
The launcher checks the ZIP and refuses conflicting loose files. Original rFactor
gets an uninstall receipt in Mods. Open-rFactor gets a separate ZIP in the selected
game data folder's Mods subfolder. Disable it in Mods to stop using it. Waiting for
the content scan to finish before joining lets the launcher check compatibility.

The host checks the layout’s grid, terrain, scene archives and geometry before
building the ZIP. A track can use files from several layout folders. The launcher
follows the scene’s search paths and includes loose track models and their local
texture sets. Both PCs still need the base game files, including `CommonMaps.mas`.
The sharing prompt shows the uncompressed size before you start.

If 32-bit rFactor reports a terrain file (`.tdf`) mismatch after an older event
download, update both launchers and have the host reopen the lobby with sharing
enabled. Use **Download event content** again. The launcher can add missing
files without replacing your existing ones. If files differ, check that both
PCs have the same track version before joining.

Open-rFactor hosts can share standard loose files and selected content from ZIP or
7z archives. Use **Read content** after updating to capture the archive names.
Folder mods inside Mods are offline only. Event downloads require the updated
launcher on both PCs. Standard GameData folders are supported,
with a limit of 20,000 files and 2 GB uncompressed. Custom paths and external dependencies may
still require the mod author's installer. The launcher leaves native auto-downloads off.

### Internet servers

Choose **Drive → Multiplayer → Join → Internet → Refresh**. The first
Internet request creates a signing key in your Windows user profile. The launcher
automatically registers the public key and renews access in the background.
You don't need an account or activation code. Both hosts and guests need the
updated launcher. LAN and direct IP connections work without the directory.

Starting with 0.1.31, the launcher includes its version in Internet directory
requests. The directory keeps anonymous daily counts of list refreshes and
newly hosted servers by launcher version for 90 days. These counts contain
no player names, IP addresses or installation IDs. A server counts once when
it becomes joinable. Routine listing updates don't add to the count.

Tick **Internet** next to **Host** or **List this host on the Internet** below
the game port. Both control the same setting for the current session.
Other players can see your engine, server name, event details, series, track,
password requirement, human driver count, approximate region and ping to
Cloudflare. The list omits the host address and port. Entering a chat lobby, joining
a race or requesting an offered download resolves the host address. When the host and guest
share a public IP, the launcher tries to match that server on the LAN first.
Leave listing off if you only want to share your address with invited friends.

The launcher renews the listing once a minute, reports driver counts at most
once every ten seconds and updates the listing promptly when the game starts
or stops. It requests removal when you close the lobby. A listing expires after three minutes
without an update. Keep the launcher open while hosting.

The directory does not relay traffic or configure routers. Hosts need reachable
game and query ports (UDP 34397 and UDP 34297 by default). On the same LAN,
try **LAN → Refresh** or use the host's local IP with the game port, even if the server
is also listed online. If the host's network blocks incoming connections, a listed
server can still be unreachable. Refresh the list before joining. Search by server,
series or layout and filter by engine, event, weather, password or installed
content. Click a column heading to sort.

For Internet lobby chat or event downloads, also forward TCP 34398 (game port plus one).
Chat goes directly to the host over TLS. The host checks the server password for locked
lobbies. The launcher keeps chat in memory for the lifetime of the lobby.
The host automatically checks the local query port. An Internet lobby participant
on another network also queries that same host when the lights turn green and reports
whether the query got a reply. This is a driver report. It cannot guarantee that the
game port is reachable or that a driver will pass the game's content checks.

For troubleshooting, open **Diagnostics…** and turn on **Multiplayer diagnostics** on both PCs before connecting.
It starts off. **Open log folder** opens the folder containing `multiplayer.log`.
The log records UTC times, engine, classes, ports, query results and session events.
It omits player names, IP addresses, passwords and chat. The game's own logs and
race results can contain personal details. Review them before sharing.

- **Drivers** shows connected human drivers and capacity. For example, **1/12**
  means one driver and eleven free places. AI cars are excluded. Before a LAN
  host launches the game, this shows ready drivers. **—/12** means the server
  has twelve places and the current count is unavailable.
- **Region** comes from the host's Internet connection. **EU** means Europe,
  **US** the United States and **NA** the rest of North America. A VPN can
  change the estimate. The launcher needs no location permission.
- **Ping** on the Internet measures the host's round trip to Cloudflare.
  Your own latency to the game server may be very different. On LAN it measures
  the round trip between launchers. Hover over the row for details.

### Track Day and co-op

**Track day** keeps practice open for drivers to come and go while the host stays
in the game. Open-rFactor uses an untimed practice session. Original rFactor has a
165-minute practice timer. The launcher requests **Restart Weekend** after 150
minutes, which returns drivers to the garage. Use the dedicated server controls
if a restart is needed manually.

For **Co-op**, make a calendar in Championships for the selected engine. On the host
page choose **Co-op**, select the calendar, give the new season a name and choose
**Create co-op season**. This copies the calendar and points system with fresh
results. The host chooses the same co-op season each time. The launch uses the
next unscored round. Guests join the listed room as usual. Use a unique, consistent
driver name throughout the season.

End the session after the race has been classified. The host reads the matching
race result and updates the standings. Unfinished races leave the round open.
Use **Copy standings** to share the table with the other drivers. Standings stay
on the host's PC and are separate from offline championship results.

### Original rFactor hosting

Original rFactor hosting requires `rFactor Dedicated.exe` in the game folder. Its
window provides race control and closes when the host ends the session. Use a
unique game password. Original rFactor receives it on its command line, visible
to local processes, and the host's temporary dedicated profile contains it while
the server runs. The launcher leaves passwords out of favourites and LAN messages.

## Modern and Classic interface

The launcher opens in the **Modern** interface: pages grouped under **Drive**, **Results**,
**Content**, **Media** and **Settings**. **Content → Cars** and **Content → Tracks** show every
installed car and track as a picture, with a filter, a series list, the details of the selected one
and your best laps with it. **Select for Quick drive** (or a double-click) puts it on Quick drive;
**Change…** on Quick drive's car and track cards opens these pages. To pick by name without leaving
Quick drive, type in the find box below the list. Search by name, team, driver, number, class,
venue or location. Press Enter or click a result to pick it. Classic’s **Browse** uses the same search.

Use **Save tags** in a car or track’s details to add your own tags. Separate them with spaces or
commas. Clear the field and save to remove your tags. Built-in tags such as `#open-wheel` and
`#oval` stay available. Combine words and whole tags in a search, for example `#weekend Toban`.
Your tags are stored in `%LOCALAPPDATA%\rFactor1VR\tags.json` and follow matching content across installs.

To rate a car or a track from 1 to 5, click the circles beside its name on Quick drive's cards or in
its details on **Content → Cars** and **Tracks**: 1 shows red, 2 orange, 3 yellow, 4 light green and
5 green. Clicking the rating already set clears it. Use **All ratings** to filter Quick drive,
Content or Classic’s Browse by an exact rating or by **Unrated**. The Cars and Tracks pictures show the ratings,
which count for every rFactor install (they are kept in `%LOCALAPPDATA%\rFactor1VR\ratings.json`).

**Settings → Advanced → Appearance → Theme** changes the Modern interface's look: **Dark blue** (the
default), **rFactor** (black, white and the logo's orange-red, with square corners and capitals) or
**Bohloney** (black, red and orange, with slanted buttons, cut card corners and italic capitals). It
changes at once and is remembered. Help, driving bindings, filter, depth and DLSS tools use
the same palette.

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
  Hold the **right mouse button** and drag to orbit or scroll to zoom. In Free Move, hold
  the same button to look around. Release it to bring back the cursor and use the in-game
  apps. You can also orbit with the right stick on an
  Xbox-compatible controller. **Numpad 5** resets the view. Under **Controls → Chase camera**,
  set vertical inversion, horizontal-only orbit, mouse and stick sensitivity, and the maximum
  zoom-out distance in metres. A distance of 0 uses the car’s built-in limit.
- **Steering and force feedback → Use these steering and force-feedback settings** sets the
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

When the launcher applies bindings, rFactor shows **Custom** in Settings so returning
to Race keeps your assignments. The launcher restores the profile's previous settings
when rFactor closes and keeps changes you made in the game's Controls menu.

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
- **Content → Get mods** (**Get mods…** on the Classic interface's Mods tab) opens
  [Mirafiori tracks](https://www.mirafiori.com/rfactor/tracks/) by default. You can also browse
  [Mirafiori cars](https://www.mirafiori.com/rfactor/cars/), OverTake and ModDB. Their pages get an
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
- For the **Top Gear Suzuki Liana**, the launcher adds a missing `MATH.dds` headlight texture
  when you install the mod. Uninstalling the car removes that file too. If you already have the
  car or copied it manually, the launcher supplies the texture for the session when you drive
  the Liana. It keeps any existing texture.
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
`tools/package.ps1 -Version 0.1.37` builds the launcher and both engines from committed source.
It writes the installer (Inno Setup 7), portable ZIP, corresponding Open-rFactor source ZIP and
`SHA256SUMS.txt` to `artifacts/packages`. The [Open-rFactor build instructions](openrfactor/README.md)
list the additional toolchain requirements.

## Third-party software

- OpenXR loader (Apache 2.0; the other licenses of its parts are listed there): `licenses\OpenXR`.
- MinHook (BSD 2-clause): `licenses\MinHook`.
- SharpCompress (MIT): `licenses\SharpCompress`.
- ComfyUI-DLSS5-NR caller shim (MIT) in `licenses\Neural`.
