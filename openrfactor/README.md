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
- Presets select the day look from 06:00 through 17:59 and the night look otherwise at launch.
  Exposure, tone mapping, bloom, sky and lens switches use the engine's own effects. The world shader
  applies saturation, contrast, brightness, gamma and RGB gains before HUD composition.
  Classic LUTs, custom shader operators, continuous day/night blending and live switching are outside this mapping.
- **Engine settings** leaves post-processing to the engine. **Original** switches off the mapped effects.
  Classic renderer injection, Steam launch arguments and session recovery remain independent.

## Experimental native OpenXR

The main launcher detects the OpenXR integration marker and the adjacent x64 loader. Stock and
earlier desktop builds cannot start a VR session. Desktop and catalog runs do not load OpenXR.
On the VR path the launcher sets `--RF1VRXR 1`, `--RF1VRResolution 50..150` (percent), a windowed
1280×720 mirror, the engine-drawn menu cursor and background simulation. The user's desktop options
are preserved. The active 64-bit Windows runtime must provide a stereo headset, opaque projection
and quad layers, [XR_KHR_vulkan_enable2](https://registry.khronos.org/OpenXR/specs/1.1/man/html/XR_KHR_vulkan_enable2.html)
and an RGBA8 swapchain with transfer-destination support.

- `rf_xr.c` negotiates the Vulkan instance, physical device and logical device with the runtime before
  the renderer builds its resources. It binds the existing graphics queue, polls session events and
  times rendering with `xrWaitFrame`. The desktop mirror can drop a frame instead of stalling the headset.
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
- The screen rain overlay remains hidden in VR. Reflections and some post-processing still share
  the engine's full-width buffers. Check the inner edges in the headset.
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
