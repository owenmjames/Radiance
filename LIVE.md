# Radiance 0.50.0 desktop testing

See the [Radiance roadmap](ROADMAP.md) for the next milestones and their verification criteria.

Run `./live.py` from `~/TeliosAtmoFix/Radiance`. The plugin is active when Flight of Nova is running. Wait until `./live.py status` shows `armed=True air=True unified=True` after startup. Leave the game rendering. Run `./live.py reset` to clear client overrides, reload the embedded shader and restore configured mode. Left Shift+F10 toggles the manual exposure hold. Both reset and hold 0 clear manual and client holds. Diagnostic views still freeze gain until view 0 or reset.

## Quick comparisons

```bash
./live.py compare
./live.py sweep
./live.py sweep 10 12 22.5 25 100 120
./live.py perf 300
```

Compare captures the held composite, no-π composite, game input, transmittance, direct and sky factors, transmitted scene and in-scattering. It locks camera rotation if no pose is active. The scene continues to move. For a fixed horizon use an altitude pose before compare. Sweep aims at the horizon from 1, 6, 12, 25, 100, 180 and 760 km by default. Both restore the previous diagnostic view and release any camera override they created. If interrupted, use reset.

Each capture prints an absolute PNG path. A matching text file records the frame, active body, flight altitude, camera override, gain, mode and shader status. The screenshots include the HUD and final grade. Frame timings are Unity unscaled frame intervals, including frame caps and CPU work. Measure separately from capture and compilation.

## Commands

| Command | Effect |
| --- | --- |
| `status`, `capture`, `perf 120` | Inspect state, capture a full frame or sample 10–600 frames |
| `hold 1`, `hold 0` | Hold or release auto exposure |
| `ev -1`, `scatter 0.6` | Set pre-exposure offset in stops (−5 to 5) or scattering multiplier (0 to 8) |
| `view 0` through `view 8` | Normal rendering or a [diagnostic view](Bruneton/README.md) |
| `mode unified`, `mode baseline`, `mode stock` | Select the atmosphere implementation |
| `camera lock`, `camera off` | Hold world rotation or release the pose |
| `camera 10 90 0` | Set Unity world Euler pitch, yaw and roll in degrees |
| `altitude 180 90 -13.5` | Place render cameras above local N31 at height in km, bearing from projected world up and elevation above horizontal in degrees |
| `reload`, `revert` | Compile and replace unifiedPS or restore embedded bytecode |
| `glint 0.18` | Scale the N31 globe specular color in unified mode. Zero removes the highlight and one restores the original strength. |
| `reset` | Clear live session overrides |

The camera moves only during rendering. It follows the radial direction of the active camera. Flight physics, saves, game time, planetary selection, terrain streaming and the choice of orbital globe versus local terrain remain under game control. Near the surface from the menu the orbital texture will look blurry. For real terrain and interplanetary tests use the corresponding flight location. From Telios the client can inspect a visible N31 disk.

## N31 and Telios twilight comparison

On N31 use base 158 (3.07° N, 160.92° W) when Noren is near the horizon. Look across the valley and repeat the comparison below with `body=N31`. Repeat at 5–8° solar elevation on both worlds. Below 5 km with fully opaque terrain expect `weight=1` throughout daylight. The `twilight` switch controls shared terrain lighting at all sun angles. Near datum, look for a dark strip between distant hills and sky and verify that station silhouettes still block the haze. For the equivalent D3D11 test use `RADIANCE_N31_TWILIGHT=1` with N31.bin and N31Sky.bin.

Load Telios in a desktop flight and park at T13 (SP-9183). The recorded view is near latitude −2.8723°, longitude −151.692°, 1.4 km above datum, heading 95°, pitch −29°. Check the current solar elevation because it changes over time. A proxy globe cannot reproduce this test.

1. Run `./live.py status`. Confirm `body=TOS`, `unified=True` and `proxy=False`. Record `sunEl` in degrees, `sunFilter` (red transmission applied to local light) and `weight` (shared lighting fraction).
2. With a fixed camera and stable gain, run `./live.py hold 1`. Capture once with `./live.py twilight 0` and again with `./live.py twilight 1` using `./live.py capture` after each change. Compare the same slopes across the 1.5 km camera boundary.
3. Leave `twilight 1` enabled and run `./live.py hold 0`. Repeat under automatic exposure and check the station lamps.

For the synthetic D3D11 comparison, run the shader test executable with `RADIANCE_TELIOS_ONLY=1` in a directory containing the native renderer and both Telios tables. It compares RGB for the same pre-lit input and depth in the Mid and Far passes. Unity lighting requires the in-game check.

## Shader iteration

Edit Shaders/Bloom.hlsl, run `./live.py reload`, inspect with `./live.py capture`, then `./live.py revert`. The client runs Shaders/compile.exe in a temporary folder with Wine. Set WINEPREFIX to override its compiler prefix. Rebuild the compiler with `bash Shaders/build.sh compiler` if needed. The running game needs an active N31 renderer to swap programs. Rejected shaders leave the previous program in place. Only the unified pixel shader changes. Keep its binary bindings and vertex interface compatible. Native code, table layout, other entry points and managed code still need an ordinary build and restart.

## Local access

The plugin polls BepInEx/RadianceLive every 150 ms on desktop. There is no network listener. The client serializes requests with a file lock. A session ID and ten-second command expiry reject stale requests. The directory is trusted local input, including GPU bytecode, so keep it private to the game user. There is no shell execution or general input injection in the plugin. Captures remain in that directory until removed. Plugin controls are session-only.

## Planet survey

Run `./live.py survey` with no camera override and unified N31 visible for four fixed-gain captures from daylight through the terminator to a distant disk. It respects an existing exposure hold. Otherwise it targets a daylight render scale of 0.0065 within the live EV range and restores exposure, view, camera and visibility on exit. For individual angles try

```bash
./live.py bodies
./live.py view 8
./live.py clean 1
./live.py goto N31 0 sunset 185 90 -14
./live.py mark dusk
./live.py move 0 5000 0
./live.py turn 5 30 0
./live.py where
./live.py capture
./live.py recall dusk
./live.py camera off
./live.py clean 0
./live.py view 0
```

Use a visible body name or `here`, latitude, longitude, altitude above the reference sphere in km, heading clockwise from north, elevation above the horizon and optional roll. Angles are degrees. Longitude accepts noon, midnight, sunrise or sunset. Move uses camera right, up and forward in metres. Turn applies local pitch down, yaw right and roll. Bookmarks last for the session. Clean hides screen canvases and player renderers. World-space overlays can remain. Use Left Ctrl+F10 for emergency release of overrides including exposure hold.

## Experimental vessel positioning

Only use this in undocked free flight outside menus at normal time. These commands move the actual vessel and can affect the running flight. Use `flight` to check state. To test a circular orbit while paused, run these in order and check each response.

```bash
./live.py pause 1
./live.py ship N31 0 noon 185 90 orbit
./live.py flight
./live.py return
./live.py flight
./live.py pause 0
```

Use the same body, latitude, longitude, km and heading as goto. The final argument is orbit or rest. Rest pauses at zero relative velocity and the vessel will fall on resume. Allow clearance for terrain and check the destination before resuming. Return swaps position and velocity with the previous point on this vessel. It cannot undo collisions, time or mission changes. Reset releases pause without returning the vessel.

## Celestial planetshine

Use `./live.py bounce` to inspect the source filter, relative positions, radii,
phase-weighted RGB coefficients and last sampled material ambients (N31, ASH, TOS).
With exposure held, compare `bounce off`, `bounce ASH`, `bounce TOS` and
`bounce all` at `goto N31 0 midnight 18000 0 -90`. For the reverse direction,
compare `bounce off` and `bounce N31` at `phase ASH -110 6`.
The filter affects terrain and globes only. The master `shine 0` disables the
vessel probe as well. Restore `bounce all`, `camera off` and the previous exposure hold.

## Opposition testing

Use `./live.py phase ASH 0 15` for full Ashir at 15 radii from its center or `./live.py phase TOS 90 15` for half Telios. The render camera moves without changing the vessel. Use `./live.py camera off` to return. The angle is measured at the body center between the camera and star. Check `ash` and `tos` in status for phase degrees, apparent angular radius in degrees and nominal linear-light gain, separated by slashes. Negative angles in status indicate unavailable geometry.

Use `./live.py regolith 0` for stock moon shading and `./live.py regolith 1` for the new shading. Use `./live.py surge 0` to disable only opposition brightening or `./live.py surge 1` to restore it. Intermediate strengths are allowed. The stock atmosphere switch is independent.

Run `./live.py phases 15` or `./live.py phases 80` at the N31 main menu with stable daylight exposure. This pauses simulation, hides the HUD and runs 32 fixed-gain captures. Each off/on pair uses the same pose. Camera, gain, surge and pause overrides are released or restored on exit. Check for eclipses and intervening objects before measuring.

The 0.48.0 shader uses the same body-relative camera rays for full-scale and proxy globes. It reduces stock specular reflections, then applies a bounded Lommel–Seeliger correction and two opposition lobes per visible surface pixel. The gain reported in status is a disk-average estimate for comparison with 0.46.0. The shader calculates the actual angle per pixel. On an active Ashir or Telios flight, the renderer replays the PlanetForge batches into a separate depth target. It compares that depth with the camera depth to identify ground pixels before transparency. A matching pixel receives one correction even when the solid globe overlaps. The directional response peaks opposite the Sun. Existing shadows remain in the input image and low-intensity pixels fade out of the correction. The shader cannot distinguish all cast shadows from dark albedo. Ashir uses 0.62 times the original linear diffuse level. Telios retains its base level. N31 is excluded.

The cockpit plugin supplies separate left and right eye targets. Each eye uses its own camera frustum. Measure frame time on the headset before judging comfort. Terrain depth replay adds work on both Far and Mid. Test the two camera ranges around 1.5 km, the terrain and globe overlap, stereo consistency and ground shadows. `./live.py regolith 0` bypasses the moon render passes for comparison on desktop. Restore with `./live.py regolith 1`.

## N31 lighting comparison (0.49.1)

On desktop, check for `skyprobe=True` in `./live.py status`. Use a local unified N31 flight with a shaded hull visible. Run `./live.py lighting` for four paused captures at the same exposure, in this order.

| Sky fill | Planetshine | View |
|---|---|---|
| Off | Off | Other scene lighting only |
| On | Off | Isolate the effect of adding sky fill |
| On | On | Combined lighting |
| Off | On | Isolate the effect of adding planetshine |

The client keeps the ship visible and restores both switches, pause and exposure hold on exit. The individual commands are `./live.py skyfill 0` and `./live.py shine 0`. Use 1 to re-enable each. These temporary switches leave the saved configuration alone. Check `shineActive` for suppression by settings or diagnostics. The sky switch affects the unified local ambient probe. It leaves the visible sky and filtered sunlight intact. Above the atmosphere, expect no change from toggling sky fill.

The Legacy terrain safeguard still applies outside local unified N31. A distant N31 seen from a moon cannot supply the local sky probe. Check noon, sunset, night, ascent, cockpit and external views separately.

## N31 daylight exposure (0.49.2)

The default `skystrength 0.35` scales the atmospheric contribution to the ambient probe. The separate `skyfill` switch still turns this contribution off and on. `daymeter 1` limits how much unusually bright highlights can raise the meter reading relative to the scene's 70th–90th percentile luminance band. It fades out between 12 and 45 model km and at low sun. The `daylight` field reports the applied meter weight on the sampled frame. A zero value in orbit is expected.

For the previous behavior use `./live.py skystrength 1` and `./live.py daymeter 0`. Restore both defaults with `./live.py skystrength 0.35` and `./live.py daymeter 1`. The commands are session-only. Compare fill strength at held exposure, then release the hold for meter tests. Exposure adaptation requires unpaused time. Allow for slow recovery after turning away from a bright surface. Keep F1/F2 bias fixed during comparisons.

The unified pixel shader also rolls off the brightest opaque Mid-camera surfaces before bloom. It scales RGB together above a peak of 0.62, using the same Sun and altitude fades as the default daylight meter. It runs independently of the meter switch. The controls above reproduce the former fill and metering only.

## Scene exposure in 0.49.4

MaxGain defaults to 1 for the entire scene. DarkSkyBoostStops defaults to zero so the starfield follows the shared exposure. The v15 migration updates the previous defaults of 4 and 2.5 on first launch. HDR highlights may still clip. Use `./live.py gaincap 4` and `./live.py gaincap 1` for a temporary comparison with exposure unlocked. Status reports `gaincap` and the applied `scale`.

## Night outposts

Use `./live.py outposts` to check intensity, loaded site count and the number submitted before depth testing. Compare `./live.py outposts 0` and `./live.py outposts 1` with a fixed camera and held exposure. Use `./live.py outposts reset` to return to the configured intensity. The range is 0–3. Desktop Far camera only.

The local build reads the game's surface maps and career coordinates into an embedded resource. Rebuild after map updates. Check the BepInEx log for the loaded count. Do not distribute the generated game data.

Desktop 0.52.1 menu checks at 2560×1440, fixed exposure within each pair, 1× versus off

| Camera command | Peak red channel increase (8-bit) |
| --- | ---: |
| `goto N31 -2.1 -85.768 185 0 -90` | 108 at (1279,719) |
| `goto ASH -1 -70 450 0 -90` | 84 |
| `goto TOS 2 -61 450 0 -90` | 83 |
| `phase ASH 145 40` | 2 within the central 200×200 pixels at render scale 0.0093 |

The crescent test is a proxy view. Check from the N31 surface under night exposure before adjusting the distance floor. Moon surface handoff and occlusion still need a flight test.

## Identify distant disks

`./live.py disks` captures a desktop PNG and adds `disk_CODE=x,y,r` to its text sidecar for each available globe. Coordinates are pixels from the top left. The radius is a small-angle estimate, most useful for distant bodies. A projected position alone does not establish visibility. Bodies behind the camera report `behind`.

With camera and exposure held steady, compare against `./live.py disks ARG` to omit Argento's remote globe renderers for the Far pass of that frame. Substitute the reported body code as needed. Take a final normal capture to confirm the point returns. The active world cannot be omitted. The hook restores renderer flags after Far and again on cleanup.

In a paused N31 menu survey at 2560×1440, latitude 0°, longitude 120°, altitude 200 km and elevation 65°, Kalden projected to a radius of 0.33 px. At heading 90.04° its local peak was 117 → 0 → 117 with normal, omitted and restored captures. At 90.06° it was 9 → 0 → 9. Orbital positions vary. This reproduces motion-sensitive subpixel rendering without identifying the exact body in an earlier flight recording.

`./live.py points` reports desktop point mode and last projected radius (px),
phase angle (degrees), orbital distance from Noren (Gm), and uncoloured
signal per pixel solid angle before reflectance, grading and exposure.
`points 0` temporarily restores stock geometry, `points 1` enables
the replacement. Ignore cached geometry when switched off. Compare
`disks` and `disks KAL` while paused and exposure locked.

At 2560×1440 on 0.52.3, nine 0.02° heading steps across Kalden at
y=638.50 gave stock peak channel values 0, 0, 252, 11, 11, 11, 11,
201, 0. The replacement gave 228, 230, 234, 236, 237, 236, 235, 232,
228. Omitting Kalden gave zero. These are post-grade measurements,
not physical flux. Run the independent kernel checks with
`mcs -define:PLANET_FLUX_TEST -out:/tmp/flux.exe PlanetFlux.cs StellarDisk.cs AtmosphereProfile.cs tests/PlanetFluxTest.cs && mono /tmp/flux.exe`.

For a desktop distance study, aim into clear sky and use `pointview 15`
to project the N31 system at 15 Gm with the same point renderer.
`points` also reports top-left pixel coordinates. Try 8, 15, 50, 150 and
500 Gm. Use `pointview off` to return to normal. This diagnostic uses
a virtual observer 45° from the sunward direction and the real positions
of the moons. It draws over the current view without moving the ship or
replacing the active terrain. It tests the point footprints, not the
transition from detailed meshes. Only use ranges where all three radii
are below 3.25 pixels. One Gm is one million km.

## Screenshot comparison build

Build with `dotnet build -c Release -p:ScreenshotBuild=true -p:SkipConfigSync=true -o bin/screenshots`. Use this build on desktop for matched README images. Normal builds omit these shortcuts.

| Keys | Action |
| --- | --- |
| Left Alt + V | Switch between Radiance (initial view) and stock rendering |
| Left Alt + P | Pause or resume simulation time for framing |
| Left Alt + U | Hide or restore screen canvases and the external HUD, retaining the ship |
| Left Ctrl + F10 | Restore Radiance and release the screenshot and survey controls |

In flight, let exposure settle, pause and hide the HUD. Take the Radiance shot, switch graphics, wait for the sky to update, then take the stock shot without moving the camera. Use the same screenshot tool for both. Restore the HUD before using menus. The toggle logs the current view in BepInEx without adding a label to the image.

The stock view returns rendering to the game while retaining simulation changes such as Telios air density and orbital periods. Other installed mods remain active. For a comparison against an unmodified installation use a separate launch with mods disabled.
