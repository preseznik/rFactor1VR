# Open-rFactor integration

This is the rFactor1VR project's modified build of [Open-rFactor, by retromodding90](https://github.com/retromodding90/Open-rFactor).
It targets [v0.8.0](https://github.com/retromodding90/Open-rFactor/tree/v0.8.0), commit `6e7fd39e75c1371e11fac1121ca4bbba506ffd9b`.
The engine changes in this directory are GPL-3.0-or-later with the upstream [NOTICE](https://github.com/retromodding90/Open-rFactor/blob/v0.8.0/NOTICE).
The installer and portable ZIP include the engine under `rfpc`, alongside its licences and credits.
The matching `Open-rFactor-source` archive on the same release includes the modified engine source,
build scripts, OpenXR SDK and third-party library sources.

## Local build

Use Windows x64, Git for Windows including its shell, Python with `ziglang==0.16.0`, Ninja, CMake 3.25+,
Visual Studio 2022 with the C++ build tools, and the Vulkan SDK with `VULKAN_SDK` set (tested with 1.4.363.1). The engine needs Vulkan 1.3.
From the rFactor1VR checkout run the following in PowerShell.

```powershell
./tools/bootstrap.ps1  # includes the pinned OpenXR SDK
./tools/build-openrfactor.ps1
```

From the extracted release source archive, run `./tools/build-openrfactor.ps1 -SourceBundle` instead.
The engine and x64 loader are written to `Open-rFactor/dist/rfpc`.

The script checks out the pinned source under `build/open-rfactor-review`, applies `integration.patch`,
copies the integration sources, builds the x64 Khronos loader and runs the upstream release build. Its first run downloads the pinned
dependencies and theme fonts. Use `-Upstream` on an unmodified checkout to build the reference version first.
Choose `build/open-rfactor-review/dist/rfpc/rfpc.exe` under **Drive → Engine → Open-rFactor → Installation**. Alternatively put the whole
`rfpc` directory beside the launcher for automatic detection. The PDB is optional. Do not copy just the EXE.
The launcher also looks for `rfpc/rfpc.exe` and `rfpc.exe` under the selected game directory.

## How it works

- Integration 13 passes display overrides, live filter shortcuts and the launcher's seat/HUD bindings
  to desktop and OpenXR sessions. The four filter groups have six controls each. Wheel buttons use
  the session's `panel-wheel.state`. Per-car and per-series mirror overrides use a separate `.mirrors`
  file next to the placement, so saving seat coordinates in the game keeps the chosen mirrors.
- The launcher catalog retains eligible vehicles and scenes with the same filename in different folders.
  Quick Drive prefers its exact path among duplicates. Normal menu and multiplayer filtering stay in place.
- Multiplayer uses the launcher's player name for network drivers and race results. The engine
  loads the selected profile as usual for cars, settings and controls.
  Version 2 catalog rows can include classes and a mounted file diagnostic. Old cached rows remain readable.
- Integration 12 adds Quick Drive rules, desktop adapter selection, steering overrides, rumble,
  VR comfort, cockpit near clipping, a left-eye mirror and configurable recentring. The launcher
  probes the engine marker before sending these options. Older engines keep their existing controls.
  VR uses the adapter selected by the OpenXR runtime.
- The Modern launcher shares navigation, content browsers, results, recording and setup pages.
  Media and player settings use the selected engine’s own paths. Vulkan-only graphics choices are
  optional fields on shared graphics profiles. Device names and runtime approvals stay local.
- The launcher passes the original data root and an independent run directory to a separate x64 process.
  The integration forces read-only treatment of data even for copies marked `OpenRFactor.install`.
  Standard 0.8.0 can write directly to such copies, so the launcher only opens that version on unmarked data.
  Settings, logs and profiles live under the installation's `open-rfactor` folder in the launcher data.
  The initial copy includes replays, logs and screenshots in UserData. Check available disk space.
- **Read content** uses the engine's mod mounts and per-series filters, including virtual files in archives.
  It writes a versioned UTF-8 catalog before creating a rendering device. Only selected loose content is
  enabled. No automatic file moves or conversions occur. Re-scan after changes to the installation.
- The integrated engine accepts one normal menu, private test day or quick race request. It resolves
  profile, series, vehicle and layout against the catalog, then requests track load and drive through
  the normal event loop. It reports the result in `run/rf1vr-status.txt`. No autotest input is used.
- Integration 4 reads the validated session snapshot in `filters.live` and numbered BGRA day/night tables.
  Desktop and VR choose independent defaults and track pins. The Vulkan world pass applies the selected
  tone curve, colour adjustments and lookup table before interface composition. The native exposure,
  bloom and glare passes read the live parameters. Downsampling and sampling stay within each stereo eye.
- Integration 6 adds the Weather app on desktop and OpenXR. Original follows the session. Selecting Clear, Broken cloud, Overcast or Changing while driving also clears visible rain, spray and surface water. Toggle Rain to show session precipitation again. The initial sky profile and clock edits alone leave rain unchanged. Tyre grip, the race clock and race rules always follow the simulation. The slider spans 00:00–23:59. Use the minus and plus buttons for one-minute steps, or scroll over the slider for five-minute steps. Follow race time releases the clock override. Restore launch weather and time reloads the desktop or VR graphics profile. Tracks need solar coordinates for time-of-day lighting.
- Integration 7 adds the movable exposure meter and live histogram, four solar grading points, weather and light responses, depth haze, sun glow and shafts. Bloom, diffusion, halation and star streaks respect each eye's viewport. Desktop also supports the preset's lens ghosts, diffraction rings, dirt mask, chromatic aberration, barrel distortion and animated grain.
- Desktop neural rendering uses the selected 64-bit runtime and the launcher's helper. Vulkan and D3D11 share a single-sample SDR world image on the same adapter. The D3D12 helper processes it before the final grade and HUD. Integration 8 starts the helper during loading. Matching mode has an 80 ms reply deadline and discards late results. Direct matching can import the helper’s input and output textures separately. Pipelined mode can apply a recent correction to the current world while another request runs. It checks camera continuity, nearby colours, elapsed time and frame age. **Logs** can record the per-present interval and whether the displayed frame used fresh or retained output. The engine and helper also log their timings.
- Integration 8 can blend the main world in FP16. Legacy material output is converted before blending, including straight and premultiplied alpha. Native emissive output above white survives MSAA resolve into the tone pass and optional bloom. The final grade runs before HUD composition. Reflective paint and wet surfaces can sample per-eye scene history, sky and the current rear camera within its field of view. **Detailed shadows** requests 8192-texel cascades with a lower-resolution fallback if allocation fails.
- Both interfaces read isolated results and replays and expose championships, setups, screenshots, controller profiles, mod management and logs. New native results carry a simulator tag. Older results compare against the original installation so first-start copies of Classic results do not set Open-rFactor personal bests.
- Integration 9 adds the live desktop DLSS 5 page in Materials. The launcher still owns runtime selection, the approved hash, style and input size. A change discards pending corrections from the old look. Switching from direct sharing to pipelined mode changes the imported images and keeps the helper running. Returning to matching restores direct sharing when enabled. A failed helper gets one delayed retry. The ordinary filtered scene remains available.
- Race startup prepares the safety car and additional Vulkan pipelines before driving. The PC controller scan runs in the background. The integrated session sends log lines and optional frame-trace rows to one writer thread. It drains both queues on exit. On supported filesystems the window and capture commands use directory change notifications to avoid repeated opens when no command is waiting. The frame trace includes synchronous pipeline, weather and logging time. Closing after the chequered flag runs the ordinary race shutdown so the launcher can score the result.
- Integration 5 adds Seat/HUD, Materials and Controls to the same edge bar. Cockpit offsets are in centimetres along the car axes. Desktop HUD position and scale use the instrument canvas. OpenXR applies the HUD settings to its seated quad and gives the app its own view-space layer on runtimes that support three layers.
- Saved Open-rFactor placements live in the installation's isolated run folder. The car override takes priority over its series, and desktop and VR have separate files. The launcher supplies the initial seat and HUD values, including matching Classic preset values. Cancel restores the values present when the panel opened.
- Materials uses the current mode's graphics profile. Asphalt and road grain target paved track materials. Paint and metallic paint target reflective car surfaces. Environment reflections adjust the car's reflection map. Scene reflections depend on visible geometry. Wet road at Auto follows the visible weather. A positive percentage overrides the pavement finish even when the rain is off. Headlight strength affects active beams, night lighting needs darkness and emission needs a light-emitting material. Live adjustments last for the drive.
- Integration 10 adds optional controller mirroring. With `--RF1VRMirrorControls 1`, only the named
  `--RF1VRProfile` reads controller settings and bindings from `run/rf1vr-mirror.ini`. The launcher
  rebuilds this copy from the original profile before each drive, applies the mode's launcher bindings,
  and translates JOY4–6 to the port's extended codes. Each device supports up to 32 buttons.
- Integration 11 adds Swingman to the driving camera cycle and accepts the launcher's chase camera
  settings on desktop and in VR. Right-drag, wheel zoom and right-stick orbit leave replay cameras alone.
- Controls reads active keyboard bindings from the engine. A temporary alias routes input through the normal driving command path. Occupied and reserved keys are rejected. The game's own Controls screen continues to handle saved keyboard and device bindings.
- The Filters app uses the configured desktop screen edge and the same pointer coordinates on the OpenXR
  app panel. A filter copy or track pin is written by the launcher through the classic save handoff.
  Integration 3 and earlier continue to receive the older launch-time filter arguments.
- **Engine settings** leaves post-processing to the engine. **Original** switches off the mapped effects.
  Classic renderer injection, Steam launch arguments and session recovery remain independent.

## Experimental native OpenXR

The main launcher detects the OpenXR integration marker and the adjacent x64 loader. Stock and
earlier desktop builds cannot start a VR session. Desktop and catalog runs do not load OpenXR.
On the VR path the launcher sets `--RF1VRXR 1`, `--RF1VRResolution 50..150` (percent), a windowed
1280×720 mirror, the engine-drawn menu cursor and background simulation. The user's desktop options
are preserved. The launcher can select a 64-bit SteamVR or VDXR manifest for the game process via
`XR_RUNTIME_JSON`. System default preserves any inherited override. The selected 64-bit OpenXR
runtime must provide a stereo headset, opaque projection
and quad layers, [XR_KHR_vulkan_enable2](https://registry.khronos.org/OpenXR/specs/1.1/man/html/XR_KHR_vulkan_enable2.html)
and an RGBA8 swapchain with transfer-destination support.

- `rf_xr.c` negotiates the Vulkan instance, physical device and logical device with the runtime before
  the renderer builds its resources. It binds the existing graphics queue, polls session events and
  times rendering with `xrWaitFrame`. The desktop mirror can drop a frame instead of stalling the headset.
- Integration 9 supports `--RF1VRReplayStereo 1` with `--RF1VRXR 1` and an isolated replay filename. F10 switches between the projected replay and the studio quad. Esc leaves stereo playback for the studio. The desktop studio and older integrations keep their existing playback path.
- One simulation supplies two scene draws. Each eye uses its predicted position, orientation and
  asymmetric field of view for projection and culling. Both eyes share an animation step and exposure.
  The first valid head position and yaw define the seated origin. **Ctrl+Delete** resets them.
  Offline VR starts in the cockpit and skips the automatic grid walkthrough. Camera controls still work.
- A double-wide color and depth target keeps the views in separate rectangles. The resolved image is
  copied once to an OpenXR swapchain. Two projection views reference disjoint rectangles and the original
  poses in local space. The same image holds a single view-space quad for menus and loading screens.
  Resolution is limited by the runtime's maximum image and per-view sizes. Frames with invalid driving
  poses or a request to skip rendering submit no layer.
- The engine draws the driving instruments and virtual mirrors onto a separate transparent 16:9 canvas
  (up to 1280×720). OpenXR places it in front of the recentered seat. Desktop mirror captures of the VR
  scene exclude this compositor layer. The panel defaults to 160 cm wide, 130 cm ahead and 8 cm below
  eye level. **VR → Driving HUD and mirrors** adjusts it. The pause menu can still open with the HUD off.
- **Video → Desktop mirrors** and **VR → VR mirrors** select the player profile, off, cockpit only,
  or cockpit plus centre, sides or all virtual mirrors. The launcher passes the selection per session.
  Cockpit and virtual mirrors sample the engine's shared rear-facing camera texture. They require a
  car and track with working rearview content. There is no separate reflected camera per eye.
- The screen rain overlay remains hidden in VR. Each eye samples its own region of the full-width
  reflection history. The rear camera covers the car’s rear-view field of view.
  No compositor depth layer, tracked hand controls or Classic renderer injection are provided.
- On startup failure check `rf1vr-status.txt` and `log.txt` via **Open logs**. A successful driving
  submission logs **OpenXR: first stereo projection submitted**. Restart the session after device loss.

### If cockpit mirrors appear grey

On the tested Campana at Mills Long, **Use player profile** reproduced the blank centre and door
mirrors with `Rearview="0"`. Selecting **Cockpit mirrors** restored both in the same parked cockpit.
That profile also had `Virtual Rearview In Cockpit="0"`. If another car still has blank mirrors with
an explicit mirror selection, check the engine log for its mirror material and render target, and check
that the track defines a `REARVIEW` view. A launcher preference cannot supply missing mirror content.

### Headset acceptance

Start with a stationary cockpit in Practice at Mills Long. Check eye order, scale and steering wheel
depth, then lean and turn in each direction and recenter. Verify that the instruments and virtual mirrors
stay at the chosen panel distance, that the rear view follows traffic, and that hiding the HUD leaves
the chosen mirrors visible. Check pause menu pointer alignment, tracking loss,
return to driving, peripheral clipping, frame pacing and clean shutdown. Repeat with a full lap and a
race before treating the feature as headset-validated. Simulated poses and stereo captures can verify
rendering and submission but cannot establish comfort or real headset timing.
