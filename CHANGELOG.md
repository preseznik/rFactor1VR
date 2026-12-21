# Changelog

## 0.1.37 (Experimental)

- **Get mods** replaces the unavailable Classic Motorsport Hub with **Mirafiori tracks** and **Mirafiori cars**. The tab now opens directly to the track list. OverTake and ModDB are still available.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.36 (Experimental)

- Fixed a white monitor window when mirroring VR in windowed mode. The monitor now shows the selected eye.
- The launcher supplies the missing headlight texture for the Top Gear Suzuki Liana. This prevents the `MATH` and `LIANA_HFLARE` errors that left the grid full of TEMP cars. Existing installs work without reinstalling the mod.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.35 (Experimental)

**Multiplayer**

- Chat stays available during the race. If the game fails or stops, the host can retry in the same lobby with the same password and shared event files.
- Chat announces event changes and counts down five seconds before ready drivers join. Update both launchers for automatic joining. Tick **Auto-join in VR** before **Ready** to join in VR. Use **Cancel ready** to sit out.
- In original rFactor, **Ready** now confirms **Load Circuit** automatically when the selected car matches your lobby choice. You still choose when to click **Race**.
- The server list refreshes automatically after the first search. **Join** becomes unavailable when a server returns to the lobby or disappears.

**Rendering**

- Fixed a D3D9On12 crash when loading cars such as Clio Cup 2024. You can keep your desktop rendering features enabled when hosting.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.34 (Experimental)

**Multiplayer**

- In wide **Join** and **Host** windows, the lobby and server preview now extend down to the footer. Chat and the connected player list grow with the window, and the message box stays at the bottom of the chat.
- You can scroll through server settings while keeping the lobby and preview in view. Smaller windows keep the stacked layout.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.33 (Experimental)

**Multiplayer**

- Choose **Open lobby** before starting a server. If **Share event files with guests** is on, the launcher prepares the event ZIP before enabling **Host** and **Host in VR**. Sharing stays optional.
- When you change the car or track in an open lobby, hosting waits until you confirm the update and any shared files are ready. Cancel to keep the current event.
- **Join** and **Host** now use the full window width. On wide screens, lobby chat and the player list move to the right of the server preview. In smaller windows, the lobby moves back above the event. Resizing keeps your connection, ready status and unsent message.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.32 (Experimental)

**Multiplayer**

- Multiplayer opens on **Join**. Use one **Refresh** button for Internet servers, LAN servers or both. Select a server to see its track, access requirements and available cars.
- Set up races in **Host** with a live preview of the event, driver slots and ports to forward. You can browse the server list while your lobby stays open.
- Original rFactor now loads cars as drivers join, so late arrivals should no longer stay on screen as grey TEMP cars. Your previous loading preference returns when the session ends.
- Shared events now include the series’ safety car when available. This helps both PCs show the same car in the pits even with zero AI opponents. For an older download, have the host reopen the lobby with sharing enabled and choose **Check and repair event content** on the guest PC.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.31 (Experimental)

**Internet multiplayer**

- The launcher now includes its version when contacting the Internet server directory. This helps us see which versions players still use for multiplayer.
- The directory keeps anonymous daily counts of server list refreshes and newly hosted servers for 90 days. These statistics contain no player names, IP addresses or installation IDs.
- Older launchers can still use the directory. LAN and direct IP connections are unchanged.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.30 (Experimental)

**Automatic series selection**

- In Quick Drive and Multiplayer, choosing a car from **All Tracks and Vehicles** now selects its own series when there’s a clear match for the car and track. This works in both 32-bit rFactor and 64-bit Open-rFactor.
- This helps mods find the graphics files they need. For example, choosing a WRC Subaru Impreza now selects **WRC SUBARU 1.2**, avoiding the `UNDERSHADOW` error and the grey placeholder car.
- Your track layout stays selected. If several series fit equally well or the car’s series doesn’t support that layout, you can choose the series manually.
- Hosts can review the new series before applying changes to a waiting lobby. Guests use the host’s series.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.29 (Experimental)

**Multiplayer event downloads**

- Guests can now join events using compatible mods without installing the full mod separately. In both 32-bit rFactor and 64-bit Open-rFactor, the event ZIP can include the selected series’ custom menus, driver data and showroom files alongside the cars and track.
- The launcher tells you when a download includes custom menus. The original game menus stay untouched.
- If an installed file differs from the host’s copy, the launcher names the conflicting file and stops before installing anything.

**How to use it**

Update both launchers to 0.1.29. The host installs the full mod, selects its series, enables sharing and opens or reopens the lobby. Guests choose **Download event content** and join when the lights turn green.

For example, to host a WRC Subaru event, select **WRC SUBARU 1.2** instead of **All Tracks and Vehicles**.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.28 (Experimental)

**Multiplayer**

- **Join** and **Join in VR** stay disabled while the lobby lights are red. Once the host starts the server and the lights turn green, you can join.
- Both engines follow the race clock and use the host’s weather for launcher-listed events. The Weather app is read-only during multiplayer, and your single-player settings stay saved.
- The launcher warns when it detects missing car files, including shadow textures and upgrade parts. In 32-bit rFactor it can also suggest a different series that supplies the missing files.
- Event downloads now include engine and gearbox files used by optional car upgrades. Missing files could cause an HDV mismatch even after a successful download.

**Racing the WRC Subaru?** Install the full mod on both PCs and choose **WRC SUBARU 1.2** instead of **All Tracks and Vehicles**. The series supplies the missing shadow texture and needs custom menus that the event ZIP doesn’t include.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.27 (Experimental)

**Multiplayer track downloads**

- Fixed incomplete event downloads that could cause “Track Geometry” or terrain file mismatches on tracks such as Targa Florio. Both engines now include shared track files, loose models and textures that older event ZIPs could miss.
- The launcher checks for missing track files before sharing and again before installation. In 32-bit rFactor, the lobby also tells you when an installed track is missing its terrain file.
- Hosts can see the uncompressed event size before sharing. If the cars and track exceed the 2 GB limit, the launcher warns you before building the ZIP.

**Already downloaded an affected track?** Update both launchers. Have the host reopen the lobby with sharing enabled, then choose **Download event content** again. In 32-bit rFactor, this adds missing files without overwriting existing ones.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.26 (Experimental)

**Multiplayer**

- Change the series, car or track from **Multiplayer** while the lobby is open. Confirm with **Update lobby and Quick drive** to update both pages. Everyone stays connected, chat continues and drivers mark themselves ready again.
- Drivers receive event changes directly from the host. If someone is missing content, the host can offer the updated cars and track for download before the race. Sharing is optional. Both sides need the updated launcher.

**Weather and clouds**

- Try eight skies on desktop and in VR in both engines — **Fair weather**, **High cirrus**, **Broken clouds**, **Approaching storm**, **Golden hour**, **Sunset through broken clouds**, **Blue hour** and **Moonlit night**. The three evening presets adjust to the track’s sunset.
- Open **Weather → Clouds** while driving to adjust coverage, density, altitude, wind speed and quality. Save separate defaults for desktop and VR in the launcher.
- Change the time of day even with **Original** weather. The race clock stays unchanged. In 32-bit rFactor, a sun painted into the track’s sky stays in place.

**Fixes**

- The app menu and open apps stay visible when you move the mouse away or click elsewhere. Close them with **×** or **Esc**.
- Improved sky and lighting changes on custom tracks. In 32-bit rFactor, clouds now curve toward the horizon to reduce distant streaks. With dynamic sky enabled, Open-rFactor supplies a sky dome on tracks that need one.
- Fixed distant power lines appearing as black dashes above the trees at EuroRing in Open-rFactor.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.25 (Experimental)

**Lobby chat and starting lights**

- Select a waiting LAN or Internet server and click **Join lobby** to chat, see who’s connected and mark yourself **Ready**. Update both launchers to use lobby chat.
- Five red lights stay on while you wait. When the server opens, they turn green and chat closes. Choose **Join** or **Join in VR** to race.

**Car selection and disconnects**

- In both engines, **Your car** only shows installed cars in the server’s allowed classes. The launcher selects your Quick Drive car if it qualifies, or another eligible car if it doesn’t. Direct IP connections and listings without class details still use the game’s picker.
- Fixed a 32-bit issue where cars such as Kodi #60 could get drivers kicked while loading the track. The launcher applies the matching upgrade package for the session and restores your offline career afterwards.

**Connection checks and diagnostics**

- Hosts can see whether the local server answers queries. When an Internet lobby driver on another network checks the server at startup, the host also sees the result. A reply confirms the query port works, but the game connection can still fail.
- For Internet hosting, forward **UDP 34397** for the game, **UDP 34297** for queries and **TCP 34398** for lobby chat or event downloads. These are the default ports. LAN play needs no forwarding.
- If a join fails, enable **Multiplayer diagnostics** on both PCs before retrying. Use **Open log folder** to find `multiplayer.log`. Logging is off by default and excludes names, IP addresses, passwords and chat.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.24 (Experimental)

**Multiplayer lobbies**

- Use **Open lobby** to list an event before starting the game. Tick **Internet** to show it online too. LAN drivers can mark themselves ready. Choose **Host** or **Host in VR** to start racing.
- In 32-bit rFactor, guests can join as soon as the dedicated server opens, even while the host is choosing a car.

**Car classes and content sharing**

- In both engines, your Quick Drive car sets the default class. See every eligible car under **Allowed cars**, or enable **Mixed classes** to add more. This fixes 32-bit servers sometimes using the wrong class from a previous session.
- Hosts can offer the selected cars and track as a ZIP. Sharing is off by default. Drivers confirm before downloading and again before installing. Both sides need the updated launcher.
- Open-rFactor installs event content as a separate ZIP you can disable in **Mods**. Stock 0.8.1 drivers can still join by IP with matching content. Their car picker may show cars the host won’t accept.

**Connections and ports**

- When you join an Internet listing from the host’s network, the launcher tries the local address first. For 32-bit rFactor, the launcher also warns you if the server query gets no reply.
- The Host page shows which ports to forward for your settings. The defaults are **UDP 34397** for the game, **UDP 34297** for queries and **TCP 34398** only for event downloads. LAN play needs no forwarding.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.23 (Experimental)

**Already using Open-rFactor?**

- Point Setup at your existing game data folder containing `GameData` and `UIData\UI.OSC`. You no longer need `rFactor.exe` to install for 64-bit play. Your existing Open-rFactor engine stays in place.
- The launcher includes a modified 64-bit engine for Quick Drive, VR, filters, in-game apps and launcher multiplayer. If you previously selected stock `rfpc.exe`, choose **Installation and profile → Use bundled engine**.
- **Race with stock Open-rFactor 0.8.1 drivers.** Find local servers with **Refresh LAN** or join by IP. Friends using stock 0.8.1 can join your server by IP without installing rFactor1VR. Everyone needs matching content. Version 0.8.0 uses an older protocol.

**Multiplayer on desktop and in VR**

- Host or join races from **Drive → Multiplayer**. Browse LAN and Internet servers, connect by IP or save favourites. Selecting a listed server automatically switches to the right engine. The 32-bit and 64-bit games still run separate races.
- Set a player name for both engines. Host a race weekend, open a track day or run a co-op championship with its own standings. LAN lobbies let drivers mark themselves ready before launch.
- Search and filter servers by engine, event, weather or installed content. See human driver counts and approximate regions. Internet ping measures the host’s connection to Cloudflare, so your own latency may differ.
- Internet listing is opt-in. The launcher handles access automatically, with no account or activation code. It requests the host’s address only when you click **Join**. Hosts still need reachable game and query ports.

**Graphics, weather and VR**

- Improved **Materials** and **Road & light** in both engines. More cars respond to paint and reflection adjustments. Fixed a 32-bit issue where some cars in traffic could disable HDR and emissive lighting.
- In **Open-rFactor**, changing the sky now clears visible rain and spray, even after starting in Monsoon. Choose **Original** to follow the session again. Weather overrides leave tyre grip unchanged.
- Fixed an upside-down copy of the car floating above the **Open-rFactor VR chase camera**.
- Open-rFactor now looks for loose mods outside the **Mods** folder by default.

VR checks used an OpenXR test compositor. Physical headset testing is still pending.

The optional 64-bit engine is based on [Open-rFactor](https://github.com/retromodding90/Open-rFactor) by retromodding90.

## 0.1.22 (Experimental)

**Movable in-game apps**

- Filters, Seat & HUD, Graphics, Weather and Controls now have sharper text and resizable windows in both Direct3D 9 and Open-rFactor. Drag the title bar to move an app or its lower-right corner to resize it. Each app remembers its layout for the rest of the drive.
- The new layout is on by default. To switch back, turn off **Use high-resolution, movable app windows** under **Settings → Apps**.

**Controls, cameras and weather**

- Fixed a 32-bit rFactor issue that could reset launcher bindings after **Esc → Settings → Race**.
- Hold the **right mouse button** to look around in Swingman or Free Move. Release it to use the cursor and in-game apps without turning the camera.
- Fixed weather and lighting disappearing in the 32-bit chase camera and some other views when switching away from the cockpit.

Open-rFactor VR testing used an OpenXR test compositor. Physical headset testing is still pending.

Built on [Open-rFactor, by retromodding90](https://github.com/retromodding90/Open-rFactor).

## 0.1.21 (Experimental)

**Open-rFactor in the main launcher**

- Switch between Direct3D 9 and Open-rFactor with the same Quick Drive cards, search, ratings and session controls. Open-rFactor starts with your usual game folder. Under **Installation and profile**, copy your selection in either direction when you want to use the same car and track.
- Use championships, lap times, statistics, car previews, setups, replays and screenshots with your Open-rFactor profile. **Mods → Check content** helps find missing content. Cars and layouts that share a filename in different folders are now selectable separately.
- Turn on **Settings → Controls → Mirror Direct3D 9 controls** to use your existing bindings. Turn it off to return to your separate 64-bit bindings. Swingman now supports right-button mouse orbit, wheel zoom and right-stick controls.

**Filters and in-game apps**

- Try **Pure Dynamic**, **Nordschleife**, **Motorsport TV**, **Midnight Racing** and **Crystal VR+** on Vulkan desktop and in VR. Tune 24 settings for day and night, compare with Original, save a copy or remember a filter for a track.
- Move the pointer to your chosen screen edge to open **Filters**, **Seat & HUD**, **Graphics**, **Weather** and **Controls**. Adjust the view, change the sky and visual time, or rebind keys while driving. In VR, use the mouse in the game window.
- Experimental desktop **DLSS 5** is available in Open-rFactor. Choose your own compatible 64-bit runtime and adjust the effect in the Graphics app. The NVIDIA runtime is not included.

**VR and display**

- Choose the default OpenXR runtime, SteamVR or VDXR for Open-rFactor. Adjust cockpit clipping, comfort, recentring and the desktop mirror. Save separate mirror choices by car or series.
- Switching engines keeps your Vulkan settings, including HUD placement, weather, extended race limits and rendering options.
- Fixed a white window that could appear when starting Direct3D 9 in windowed mode.

VR testing for this build used an OpenXR test compositor. Physical headset testing is still pending.

Built on [Open-rFactor, by retromodding90](https://github.com/retromodding90/Open-rFactor).

## 0.1.20 (Experimental)

- Choose **Open-rFactor · Vulkan 64-bit** in **Drive → Engine** to play on a monitor or in VR. The installer and portable ZIP include the engine. It uses your existing rFactor installation and keeps its profiles and settings in a separate folder.
- Start practice or a race from the launcher. Choose your series, car, track, time and weather, then tune the Vulkan graphics and supported filter settings on **Video**.
- Drive in stereo with head tracking through your headset’s 64-bit OpenXR runtime. Adjust the driving HUD’s width, distance and height, and press **Ctrl+Delete** to recenter. Headset testing is still in progress.
- Choose cockpit mirrors separately for desktop and VR, even when your player profile has rearview disabled. Add a centre virtual mirror, side mirrors or all three. In VR you can keep the virtual mirrors visible with the HUD hidden.

Built on [Open-rFactor, by retromodding90](https://github.com/retromodding90/Open-rFactor).

## 0.1.19 (Experimental)

**Filters and lighting**

- Try five new filters in **Video → Filters** – **Pure Dynamic**, **Nordschleife**, **Motorsport TV**, **Midnight Racing** and **Crystal VR+**.
- Tune day and night settings while driving in **Filters → Tune**. Check the live histogram, undo changes or save a copy. **Use on track** remembers your choice for that layout, separately for desktop and VR.
- Adjust how exposure reacts to sunlight, shade, tunnels and headlights. Both eyes share the same exposure in VR.
- Import more exposure and colour settings from Assetto Corsa filters, including supported PNG colour tables. Scripts are skipped.
- Experimental **Scene-linear HDR** now works on desktop and in VR. Preserve bright highlights and adjust the glow of supported track lamps, signals and vehicle lights. No HDR monitor is needed. High resolutions and anti-aliasing can increase GPU memory use.

**Driving and in-game apps**

- Set separate practice and race start times with the **Quick drive** slider. The new **Weather** app lets you change the sky and visual time while driving without changing the race clock or grip.
- The left and right app bars now open vertically beside the screen edge.
- In Swingman, hold the **right mouse button** and drag to orbit or scroll to zoom. Release it to use the cursor without moving the camera.

**Launcher**

- Save and switch **Graphics profiles** with your desktop and VR filters, display settings, lighting and app preferences.
- Find cars and tracks by rating or tags. Add your own tags in **Content** and combine them with search terms.
- Generate car previews in the background from **Quick drive** or **Content → Cars**. Cancel a batch at any time and resume later without losing completed previews.
- More launcher windows now follow your selected theme.

## 0.1.18 (Experimental)

**Post-processing filters**

- Choose separate looks for desktop and VR in **Video → Filters**. Try **Pure Natural**, **Photographic**, **Golden Sunset**, **Endurance Pro** or **Crystal VR**. Preview them on a screenshot, tune day and night settings, and share your own presets.
- Import colour tables and supported settings from Assetto Corsa filters. The launcher shows which settings it skipped.
- Enable **Switch filters while driving** to cycle through looks with **Ctrl+Shift+F** and compare with Original using **Ctrl+Shift+C**.

**In-game Apps**

- Turn on **Settings → Apps** and choose a screen edge. Move the mouse there while driving to switch filters, adjust the seat and HUD, tune graphics or rebind a keyboard control.
- Save seat and HUD positions for a car or mod. Other changes last until you close the game.

**Lighting and graphics**

- Add moving clouds, cloud shadows, distance haze, ambient occlusion and sharper vehicle shadows. Tune asphalt, metallic paint, reflections and wet roads. Visual weather changes leave grip unchanged.
- Brighten night driving and optionally link extra driving beams to the car’s headlight switch.
- Desktop also supports experimental scene-linear HDR and **DLSS 5 Neural Rendering** for screenshots and live driving. DLSS 5 requires a compatible NVIDIA runtime, supplied separately, and can increase input latency.

**Launcher improvements**

- Cars, tracks and mods you add or remove appear when you return to the launcher. Press **F5** to refresh manually.
- **Edit bindings** now highlights pressed controls and shows pedal and axis movement.
- Fixed a Quick Drive crash when switching car classes in the 2007 version of rFactor.

## 0.1.17 (Experimental)

- Added: **Media → Screenshots** shows the car, the track and the session each screenshot was taken in, beside it and on its tile. The launcher works them out from rFactor's results file for that session, so screenshots taken before this version show them too. Screenshots taken in the menus, or in a session rFactor wrote no results for, show none.
  - **Use as car preview** and **Use as track preview** make the screenshot that car's or track's picture in the launcher (Quick drive, **Content → Cars** and **Tracks**), as **Picture…** there does. The mod's files are not changed. A picture you chose or captured before is replaced only after you confirm.
- Fixed: **Open folder** on the Screenshots page opened Documents instead of the screenshot folder, when the folder's path has a space in it (as `C:\Program Files (x86)\Steam\...` does). **Open folder** on the Replays page with no replay selected did the same, in both interfaces.

## 0.1.16 (Experimental)

- Added: two more looks for the Modern interface, chosen under **Settings → Advanced → Appearance → Theme**.
  - **rFactor**: black, white and the rFactor logo's orange-red. Square corners everywhere, page titles and section headings in capitals with a small square before each heading, an orange edge along the top of the cards, square rating marks, and **Launch** outlined in white beside the orange **Launch VR**.
  - **Bohloney**: black, red and flame orange. The chosen group in the top row is a slanted red block, buttons lean forward, cards have two corners cut off on the diagonal, titles and headings are italic capitals (headings after a red `//`), rating marks are slanted, three slanted stripes run across the title bar, and **Launch VR** has a thick orange edge.
  - **Dark blue**, the look until now, stays the default. A theme shows at once in every Modern window (Get mods, dialogs) and is remembered. The Classic interface keeps its own look.
- Fixed: many tracks and some cars on the mod sites could not be installed: "No GameData, rFm, Vehicles or Locations folder was found in Melbourne25.rar, so there is nothing to install." Their archives hold the track's own folder (`Melbourne25\...`), or its files loose, or a car mod's folder, without the `GameData\Locations` or `GameData\Vehicles` around them. The launcher now places them where their own files look for them: a track's scene file (`.scn`) names its folder under `GameData\Locations`, and a car's `.gen` names its folder under `GameData\Vehicles`. A mod's `.rfm` beside them goes into `rFm`. The preview shows which folder goes where, as before. An archive of skins for a car mod, with no `.gen` to say where it goes, is still not guessed at: the launcher says to unpack it into that mod's folder.

## 0.1.15 (Experimental)

- Added: **Content → Get mods** opens Classic Motorsport Hub, OverTake and ModDB in a browser inside the launcher, and puts an **Install** button beside each mod on their pages.
  - It downloads the mod the site's own way (its sign-in, its mirrors) and installs it into the install chosen on Quick drive, with the same preview of what goes where as **Install from archive**.
  - **Mods on this page**, a list beside the page, gathers the mods on it, with a filter. Each mod shows its size, date and author as the page gives them, and its own **Install**. Resting the pointer on a mod shows the rest: version, rating, downloads, description.
  - On lists of mods (OverTake's categories and tags, ModDB's files), **Open** goes to a mod's page. Clicking a mod in the list shows it on the page, and the list folds away to a narrow strip.
  - Downloads show below the page with their progress. A mod downloaded from any other page there gets an **Install** button. Mods you installed with the launcher show as **✓ Installed** on the sites.
  - Only mod archives (`.zip`, `.rar`, `.7z`) are downloaded, into the launcher's `Downloads` folder, so nothing downloaded is run. For other files, **Open in your browser** opens the page in your own. **Clear sign-ins** signs you out of the sites there.
  - The Classic interface opens it with **Get mods…** on the Mods tab.
  - It needs Microsoft Edge WebView2, which comes with Windows 11 and most Windows 10 PCs. Without it, the page says where to get it.
- Added: **Media → Screenshots** shows the screenshots rFactor saved, newest first, with the selected one large beside them: open it, show it in its folder, copy it, or delete it (to the Recycle Bin). rFactor takes one with **F12** (its Screenshot control, so the page names the key you bound instead when you changed it) and saves it in `UserData\ScreenShots`. **Save them as** chooses JPG, PNG, BMP or DDS for the profile. The Classic interface's **Replays** tab counts them and has the same format choice.
- Added: rate each car and track from 1 to 5 circles: 1 red, 2 orange, 3 yellow, 4 light green, 5 green. Click the circles on Quick drive's car and track cards (both interfaces) or in **Content → Cars** and **Tracks** next to the selected one's name; a click on the rating already set clears it, and with the keyboard 1–5 set it and 0 clears it. The Cars and Tracks pictures show the circles of the ones you rated. Ratings are kept in `ratings.json` beside the launcher's settings and count for every rFactor install.
- Added: **Find a car…** and **Find a track…** beside Quick drive's lists. Typing drops down what matches, by name or by what else is known of it (a car's team, driver, number or class; a track's venue, location or layout), every word in any order, and Enter or a click picks it. The lists keep everything, so nothing changes until you pick. The Classic interface's **Browse** finds by the same words.
- Added: **Launch VR** starts SteamVR first when SteamVR is the VR runtime (chosen on the VR page, or this PC's default OpenXR runtime) and it is not running, and waits up to a minute for it to come up before rFactor starts. The launcher shows "Starting SteamVR…" meanwhile, and the session's log says how long it took.
- Changed: **VR resolution** on the VR page is a slider, in 5% steps with a tick every 10%, and shows its value beside it.

## 0.1.14 (Experimental)

- Fixed: rFactor ran on a single CPU core. Unless started with `+fullproc`, it keeps its whole process on the first core, so the graphics driver, D3D9On12, the VR runtime and the sound all shared that core with the game. In VR this could hold the frame rate under the headset's and show as one core at 100%. The launcher now starts rFactor with `+fullproc`, and the renderer gives a game started without it every core.
- Added: **VR resolution** on the VR page (50–150%, default 100%): the size of the eye images as a share of what the VR runtime asks for. SteamVR asks for larger images on faster graphics cards and on wide-angle headsets; when rFactor cannot keep up with the headset, a lower value gives it room.
- Added, for reports of stutter: the renderer's log now says where rFactor's game thread was whenever it went more than 0.12 s without a frame, splits each VR frame's time into its parts (the game's 3D scene, its draw calls, waiting for the graphics card, the copy into the headset's images, SteamVR's calls), and once per session lists what on the PC can make frames cost more (Windows build, processor, power plan, graphics driver versions, a graphics debug layer left on, and the DLLs loaded into rFactor from outside Windows, such as overlays). The controller recentre button's line says how often its controller had to be opened again.

## 0.1.13 (Experimental)

- Fixed: **Download and install** under Help / About did not install while any rFactor was running, even a copy in another folder, and the reason was shown below the visible part of the page. Only an rFactor running from the folder being updated holds the update back now, and what you start under Help / About (check, download and install, return to stable) scrolls its message into view.

## 0.1.12 (Experimental)

- Fixed: **Download and install** under Help / About started Setup but left the Modern window open, so Setup said rFactor 1 VR was still running and could not go on. The launcher now closes once Setup has started, in both interfaces, and Setup gives it a few seconds to close before asking. Updating from 0.1.11 or earlier still needs the launcher closed by hand when Setup asks: close its window, then click **OK**.

## 0.1.11 (Experimental)

- Fixed: car previews captured from the rFactor showroom cut off the roof of most saloon and rally cars. A capture now starts higher in the showroom picture, just under rFactor's money buttons, and the Quick drive card keeps the top of a car picture when it has to trim it. Previews captured before keep the old picture: **⋯ → Capture from rFactor showroom** on the Quick drive car card captures one again.

## 0.1.10 (Experimental)

- **rFactor 1.255 from 2007, not only Steam's.** rFactor 1 VR now also works with rFactor 1.255 as ISI released it in 2007, the 1.255 update for copies bought outside Steam. Until now it worked only with the Steam version, a 2015 rebuild of the same game. VR, the launcher's display settings, skipping the intro videos, starting straight on the track, closing the window with the session's results and replay kept, and controller rumble all work with it.
  - Run Setup and choose that rFactor folder. The launcher lists the rFactor folder it is installed in by itself, next to the Steam copy if you have one.
  - This version needs no Steam: the launcher no longer asks for Steam to be running when it starts it.
  - It reads only the first three controllers (JOY1 to JOY3) and their first 32 buttons. A control you bind in the launcher beyond those is not written; the profile keeps its own binding, and the launcher says so.
  - If your rFactor.exe is another version, the launcher names the versions it supports, and rFactor runs as usual without VR.

## 0.1.9 (Experimental)

- **Modern interface.** The launcher now opens in a new interface in the style of Content Manager: pages grouped under Drive, Results, Content, Media and Settings, with sections that fold and the same settings, presets, times, setups, replays and championships as before. **Content → Cars** and **Content → Tracks** are new: every installed car and track as a picture, with a filter, a series list, the details of the selected one and your best laps with it. **Select for Quick drive**, or a double-click, puts it on Quick drive and picks a series that has it; **Change…** on Quick drive's car and track cards opens them. The earlier window is still there as the **Classic** interface: switch under Settings → Advanced (and back on Classic's Advanced tab), or start `rFactor1VR.exe --classic` or `--modern` for one launch. Classic's **Modern interface** switch, which sets its dark blue colours, is now called **Dark blue style**.
- **Lap times that last: the Times tab.** rFactor keeps only its newest few results files, so the launcher now keeps a copy of every one it sees, including races driven without it. **Personal bests** lists your best lap with each car on each track, with the best sectors and the optimal lap they add up to. **Sessions** lists every practice, qualifying and race, with the standings and each lap's time, sectors, fuel and pit stops. Only laps you drove yourself count: laps the AI drove for you are left out. The Drive tab shows your best with the selected car on the selected track, and the class's best when it is faster. After a session the launcher says how the session's best lap compares with your personal best.
- **Driving statistics.** Times → **Driving statistics** totals your sessions, races, wins, podiums, laps, distance and lap time, grouped by car, track, class or series.
- Fixed: closing the rFactor window while on the track (or **End session** in the launcher) lost that session's results and replay. rFactor now writes the results and saves the replay first, as leaving the track would: a race's replay is kept when **Record Replays** is on, and other sessions' replays too with **Save All Replay Sessions**. **End session** now gives rFactor up to 30 seconds to finish.
- **Race settings and presets on the Drive tab.** **Race settings** sets rFactor's quick race options for the selected profile: opponents, laps or time, AI strength, time of day, the start, flag rules, damage, mechanical failures, fuel use and tyre wear. Only what you change here is written into the profile, when you launch. **Save as…** keeps the series, car, track, session and race settings under a name; pick the preset later to set them all at once.
- **Setups tab.** Lists the setups saved in rFactor's garage for the selected profile, per track, and marks those saved for another class of car. Import, export, copy to another track, duplicate, rename and delete them (deleted setups go to the Recycle Bin), and see a setup's values as the garage shows them, side by side with another. The Drive tab says how many setups you have for the selected car and track.
- **Replays tab.** Lists the replays rFactor saved, with their track, series, car, number of cars, length and size read from each file, and the cars and drivers of the selected one. The safety car rFactor records with the field is listed as such and not counted: when a mod's own safety car is not one of its cars, rFactor borrows one of the race cars, driver's name and all. rFactor names its replays after the track and replaces the oldest once a track has as many as it keeps: **Keep** gives one a name with its date, so it stays. Rename, delete, import and export replays, and remove the unfinished recordings rFactor leaves when it does not close normally. **Recording** sets rFactor's replay options for the profile: recording on or off, hotlaps, quality, how many to keep per track, compression and the instant replay length.
- **Content check.** Mods → **Content check** looks for what keeps rFactor from loading a car or track: files a car or track names that are not installed (often a shared pack of the mod), a track without an AI path, and mods without cars or tracks. It runs when you open the Mods tab and takes about a second.
- **Championships tab.** A championship is a run of quick races in one car of a series, with its own race settings and points system (Formula 1 since 2010 by default, or the older Formula 1 systems, MotoGP's or a touring car one). **New…** starts one from the Drive tab's series, car and race settings; add its tracks as rounds and put them in order. **Start round** sets the Drive tab to the next round and starts rFactor in the race, in VR or not. When you have left the track, the race's result is added to the round and the standings are counted: points, wins, podiums and best finish, with wins and then second places breaking a tie. Results are kept with the championship, so they stay when rFactor removes its own results files.
- Fixed: Controls → Live input → **Test rumble** rumbled every connected Xbox controller, not only the one chosen. It now rumbles the chosen controller. With two controllers of the same model it still rumbles both, because Windows does not say which of the two is which.

## 0.1.8 (Experimental)

- **Diagnostic logging, for bug reports.** Logs → **Diagnostic logging** turns on extra logging for tracking down a crash, each part with its own switch: **Trace rFactor** starts rFactor with `+trace=5` (its own most detailed log) and copies `UserData\LOG\trace.txt` into the session's log folder; **Full-memory crash dump** writes `rFactor-<process id>.dmp` with all of rFactor's memory into the session's log folder when it crashes (often over 1 GB: the newest three are kept); **Log the last 64 files rFactor opened** lists them in the log when rFactor crashes, which shows the track or car file it was loading. It is off by default.

## 0.1.7 (Experimental)

- **Engine and braking rumble on an Xbox controller.** rFactor sends a controller no engine vibration and nothing for braking, so the mod now builds both from rFactor's own telemetry, as DiRT2VR does: the engine on the light motor, rising with the revs and pulsing at the rev limiter, and braking on the heavy motor, pulsing when a wheel locks. Set them under Controls → Steering and force feedback → **Engine rumble (%)** (40% by default) and **Braking rumble (%)** (60%); 0% turns each off. They work with **Xbox controller rumble (%)** on, even when rFactor's force feedback is off in the profile.
- Fixed: launching a copy of rFactor you added (not Steam's own folder) could start Steam's copy instead, or fail with "rFactor closed at once (exit code 53)". After Steam had been started by a link or another program, its record of which process is Steam could be out of date, so rFactor's copy protection thought Steam was not running. The launcher now corrects that record before it starts rFactor.

## 0.1.6 (Experimental)

- **Redesigned Drive tab.** See the selected car and track before launching, browse installed content by name or filename, and import previews or capture the selected car in rFactor's showroom. Practice, Race and Main menu are available directly below the cards.
- **Batch car previews.** Generate missing previews across all installed series, with progress and a stop button. Existing previews are kept.
- **Video tab.** Choose the adapter, resolution, fullscreen or windowed mode, and rendering settings. Launch straight into desktop, VR, or the showroom without the legacy Video Setup dialog. If rFactor cannot use the chosen fullscreen mode, the launcher reports the fallback to a window.
- **Chase camera.** Cycle to Swingman through Driving Cameras. Orbit with the right stick or mouse, and scroll to zoom. Set vertical inversion, sensitivity, and the zoom-out limit under Controls.
- Fixed Quick Drive loading a different car when some mods use custom vehicle folders.
- **Steering travel.** Set how far a wheel or stick needs to move to reach full lock. Speed-sensitive steering defaults to 0% when using the launcher's steering settings.
- Fixed the desktop VR mirror drawing a blank frame on some graphics devices. It now draws the left-eye image with opaque pixels.
- Stops effects on the wheels rFactor used when the game exits, including when you close the game window during a race.
- **Update button.** When a newer release is out, an **Update available: vX.Y.Z** button shows in the launcher's header, left of **?**, as in the other mods; click it for Help / About, where **Download and install…** updates rFactor1VR. It replaces the line under the tabs.
- The default VR cockpit near clip is 1 cm. You can adjust it under **VR → In the cockpit**.
- **Xbox controller rumble.** rFactor has force feedback only for DirectInput devices, so an Xbox controller never rumbled. Now rFactor's force feedback effects rumble it: impacts, kerbs and jolts. Set the strength under Controls → Steering and force feedback → **Xbox controller rumble (%)**: 300% by default, 100 to 400 (above 100% weak rumble is about that many times stronger, as in the other mods), 0 turns it off. rFactor's force feedback must be on: choose **Rumble pad** as the force feedback device, with effects. The controller rumbles only while you drive with it, and not with a force-feedback wheel connected (the wheel keeps rFactor's force feedback). rFactor sends no engine vibration to a controller, so there is no engine rumble yet.
- Fixed: Live input's force feedback test said an Xbox controller "reports no force feedback". For an Xbox controller the button is now **Test rumble**, and it rumbles the controller for a second.

## 0.1.5 (Experimental)

- **Move the seat and the HUD from the cockpit.** Press **Tab** in the car, or click the left stick on an Xbox controller, to open the seat and HUD panel in front of you: move the seat up, down, back, forward and sideways, and the HUD closer, further, up, down, sideways, narrower and wider, then save. Saved values are kept for the next launches, for the car or for all cars of its mod (as on the VR tab). The keys and buttons, including wheel buttons, are set under Controls → **In-game seat and HUD panel**. While it is open rFactor does not see the panel's keys or the Xbox controller's buttons.
- **HUD sideways.** VR → Seat and HUD for this mod has a new **HUD right (cm)**.
- Fixed: a grey, ringed patch like a piece of road floated in the sky and moved with your head. It was rFactor's racing groove (the darker rubbered line on the track), drawn for where the game's camera looks rather than where your head looks, so it left the road as soon as you turned or tilted your head.

## 0.1.4 (Experimental)

- **Updates from the launcher.** The launcher now checks GitHub for a newer release when it starts and says so under the tabs. In Help / About, **Download and install…** downloads the new installer, checks it against the release's SHA-256, and updates the same rFactor folder; your settings are kept. Earlier versions cannot check for updates, so install 0.1.4 by hand once: close rFactor and the launcher, and run its Setup over your current version.
- **Help / About window.** The **?** button and F1 open Help / About, with the version, links to GitHub and Releases, the update settings (Check for updates at startup, Include experimental releases) and the instructions.

## 0.1.3 (Experimental)

- **Set up your controls in the launcher.** The new Controls → **Driving controls** binds rFactor's controls to keys, a wheel, pedals, a shifter or button boxes before you put the headset on: one control at a time or with the binding wizard, with each axis's rest position, dead zone and sensitivity. Start from one of rFactor's controller presets or from your profile's bindings, and save sets of bindings. Controllers are found by name at every launch, so it does not matter which one rFactor calls JOY1. The bindings go into your profile's controller file for the session only; a change you make in rFactor's own Controls menu during the session is kept. Not yet tried with a real wheel.
- **See what your controllers send.** Controls → **Live input** shows each controller's axes, buttons and hats, named as rFactor names them (JOY1 X axis −, JOY2 Button 5), and tests force feedback.
- **Wheel rotation and force feedback for the session.** Controls → **Steering and force feedback** sets the wheel rotation (match your wheel's driver software), speed-sensitive steering and the force feedback device, effects, strength and direction, and puts your profile's own values back afterwards.
- **Recentre with your own shortcut or a wheel button.** Controls → **Recentre in VR** takes a key with Ctrl, Alt or Shift (Ctrl+Delete as before) and a controller or wheel button. The button works even when the game window is not in front.
- **Mouse pointer in VR.** In the menus, the mouse pointer now shows on the screen in the headset while it is over the rFactor window.
- **Closing the rFactor window quits rFactor.** Its X button and Alt+F4 did nothing, so rFactor kept running in the background. From the menus rFactor now quits as its own Exit does. On the track it quits at once, so what rFactor saves only on a proper exit, such as setup changes made in that session, is not saved.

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
