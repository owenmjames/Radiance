# Radiance for Flight of Nova

Radiance changes how *Flight of Nova* looks from the landing pad to interplanetary space. Watch Noren set through the dust on Telios, catch the glow of N31 on the underside of your ship, or follow the lights of an outpost across the night side.

[![N31’s desert, high clouds and blue atmospheric limb from 250 km](docs/images/n31-orbit.jpg)](docs/images/n31-orbit.jpg)

[What changes](#what-changes) · [Install](#install) · [Controls](#controls) · [Windows test notes](#windows-test-notes) · [Science](SCIENCE.md)

**Desktop release candidate · 0.52.18-rc1**

For the 64-bit Windows game with BepInEx 5 and Direct3D 11. Radiance runs on its own. The optional cockpit VR integration requires a separate mod.

**Three defaults affect flight planning.** Planets travel around Noren at different speeds, Telios has thinner air, and MEREEK orbits at 150 km. The switches below let you keep the stock orbits and Telios flight model.

## What changes

### Orbits, flight and instruments

| Change from the base game | What to expect | How to keep stock behaviour |
| --- | --- | --- |
| Planetary motion | Planets orbit a star modelled at 0.34 solar masses. Their orbital radii stay fixed, but periods, angular speeds and the corresponding system readouts change. A year on N31 lasts about 21.6 days. The orbits of Ashir and Telios around N31 are unchanged. | Set `OverridePlanetOrbits = false` under `[NorenStar]`. |
| Telios atmosphere | Reference density is about 0.020 kg/m³ with an 8 km scale height. Expect less aerodynamic braking. Flight mode and situation switch to space at 65.6 km. Physics, instrument, vertical speed, wind marker, particle, hull effect and wind audio thresholds also change. | Set `EnableAtmosphereAndMereekFix = false` under `[Telios]`. |
| MEREEK station | Moves from 75 km to a 150 km circular orbit around Telios. Orbital speed, marker and short name follow the new altitude. | The same Telios switch restores both changes. To change just the altitude, set `MereekTargetAltitudeMeters`. |

The orbital adjustment changes the game's planetary motion and readouts. Some stock gravity calculations may still use the original stellar mass. Ashir’s atmosphere removal is visual.

### Noren, sunlight and eclipses

[![Noren over the ridges of Telios, with golden glare and lens reflections behind a hovering ship](docs/images/telios-noren.jpg)](docs/images/telios-noren.jpg)

- **A red dwarf sun.** Noren’s 3,350 K spectrum gives sunlight a warm cast. The model assumes Earth-like incident energy at N31’s orbit and a stellar radius of about 219,000 km. Direct light follows distance with an inverse-square falloff and a close-range safety limit.
- **A disk that changes size.** The stock sprites give way to a projected sphere. Its diameter is about 1.58° at N31. It grows on approach and shrinks farther out, including in interplanetary flight.
- **Partial occlusion.** A wing, station truss, ridge, moon or planetary limb can cover part of the disk. The exposed portion drives the glare, diffraction rays and coloured lens reflections. Each effect has its own intensity control.
- **Sunset colour.** A long path through N31 or Telios air dims and reddens the disk and flare. Direct light on the ship changes too, even when the camera faces away from Noren.
- **Eclipse lighting.** Intervening bodies dim direct sunlight with a soft shadow edge. The scene uses an approximate eclipse model, so contact with the visible disk can differ slightly.

### Three distinct skies and surfaces

| World | From the surface to orbit |
| --- | --- |
| **N31** | A dusty horizon grades into blue sky and a thin blue limb. Distance haze preserves more desert colour and relief. Clouds darken and cool according to the local sun angle. The orbital globe loses its bright, ocean-like reflection and spurious orange glare on the dark side. |
| **Telios** | A separate thin CO₂ and dust atmosphere gives the sky a different colour, visibility and sunset from N31. The distant globe has a dry, matte surface. |
| **Ashir** | Removes the close sky and fog, the mid-range halo and the distant atmospheric shell, including beyond 7,100 km. The black sky and the moon’s own day and night cycle remain. The surface reflects less light and loses its glossy highlight. |

Both atmospheric worlds use precomputed Bruneton scattering for direct sunlight, skylight and the haze between the camera and terrain. Each world has its own tables for four orders of scattering. Local and distant atmospheres can appear together. The renderer accounts for which body lies in front when a moon crosses a limb.

### Reflected light and regolith

| N31 and Telios rising over Ashir | Low sunlight across Ashir’s craters |
| :---: | :---: |
| [![Shuttle above Ashir with N31 and Telios rising together](docs/images/ashir.jpg)](docs/images/ashir.jpg) | [![Noren shining over the cratered surface of Ashir](docs/images/ashir-noren.jpg)](docs/images/ashir-noren.jpg) |

- **Atmospheric fill.** The sky lights surfaces in shadow. The contribution changes with altitude and solar elevation, fading through twilight. Near the ground, nearby terrain also colours the underside of a ship.
- **Planetshine on spacecraft and stations.** Reflected light comes from the direction of the visible, sunlit parts of nearby worlds. Size, distance, phase, colour and reflectivity determine the contribution. N31’s warm local ground colour blends into its phase-dependent disk colour over the first 100 km.
- **Light between worlds.** N31 lights the dark faces of Ashir and Telios. The moons can also light N31 and each other. This is a single bounce, with separate treatment for local terrain and distant globes.
- **Opposition brightening.** Look down at the ground with Noren behind you. Dusty terrain brightens around the point opposite the star. The effect also brightens nearly full disks. Ashir has a stronger, narrower surge than Telios. Both have adjusted brightness from the centre of the disk to its edge. N31 keeps its own desert shading.

### Night flight and distant objects

| Airglow from N31 orbit | Low flight beneath a crescent moon |
| :---: | :---: |
| [![Amber, green and faint red airglow on the night limb of N31](docs/images/n31-airglow.jpg)](docs/images/n31-airglow.jpg) | [![Night flight over N31 beneath the Milky Way and a crescent moon](docs/images/n31-night-crescent.jpg)](docs/images/n31-night-crescent.jpg) |

- **N31 airglow.** Amber, green and faint red emission layers trace the night limb. A weaker glow fills the lower haze. The layers fade towards daylight.
- **Dark terrain and stars.** N31 uses a consistent low level of night illumination from the surface to orbit. The stock starfield dims in bright conditions and fades through long atmospheric paths near the horizon. Radiance keeps the original star texture.
- **80 outpost lights.** One faint amber point marks each mapped site on the night side, including sites seen on another world. There are 31 on N31, 25 on Ashir and 24 on Telios. Sun angle, distance, air and horizon visibility affect the lights. They fade between 15 and 3 km on approach, leaving the base’s existing lamps.
- **Planets smaller than a pixel.** Argento, Kalden, PL6–9, N31, Ashir and Telios transition from globes to points of light. Brightness and colour reflect phase, apparent size, distance from Noren and estimated reflectance. Overlapping points can blend, and a nearer disk can hide a farther one.

### Exposure, colour and visibility

- **HDR rendering.** The scene is rendered internally in high dynamic range, with a soft highlight roll-off, adjustable bloom and a neutral black level. An ordinary SDR display works without enabling Windows HDR.
- **Automatic exposure.** A centre-weighted brightness histogram gives less influence to small bright highlights on the hull. The meter follows the main view independently of cockpit instrument cameras. By default it adapts faster to light than to darkness and caps scene gain at 1×, including the sky.
- **White balance.** The default daylight adaptation of `0.75` keeps some warmth from Noren. The correction weakens at night. Exposure compensation and white balance are separate settings.
- **HUD clarity.** The external HUD and 3D orbit lines draw after bloom and white balance so their colours and edges survive the scene grade.
- **High-speed visibility.** Removes the translucent radial air-rush effect around the ship. Exhaust, vapour trails, dust and individual wind particles remain.

### Optional cockpit VR support

With a compatible [FlightOfNovaVR](https://github.com/owenmjames/FlightOfNovaVR) installation, Radiance renders the atmosphere, solar disk and flare, outposts, distant points and HDR grade for each eye. The eyes share the white balance and exposure decision. VR has its own saved exposure compensation.

The external preview panel receives the desktop grade. Switching VTOL and cruise keeps the cockpit visible and preserves the audio cue. **F5** still opens the preview manually. Compatible versions can skip an unused desktop render. These options live under `[VR]`.

### In motion

https://github.com/user-attachments/assets/b3fdb4ec-9f24-45d6-804c-098580ae7a3a

https://github.com/user-attachments/assets/9d4df0a6-0c66-4b5e-992b-397fc702e028

*The screenshots are unedited in-game captures from desktop development builds. Select an image for full resolution.*

## Install

Use the **Windows x64** version of *Flight of Nova* with **Direct3D 11** and **BepInEx 5 x64**. The reference setup uses game build **150.0.75** and BepInEx **5.4.23.5**. The plugin targets .NET Framework 4.7.2. BepInEx is a separate prerequisite. You can test desktop Radiance without OpenXR, Survey or the development tools.

1. Close the game. In Steam, open **Manage → Browse local files**. You should see `FlightOfNova.exe` and your existing `BepInEx` folder.
2. If upgrading, move the old `Radiance.dll` and the entire `RadianceBloom` directory out of `BepInEx/plugins`. For a clean test, move `BepInEx/config/owen.floo.radiance.cfg` outside the game folder and keep it as a backup. Existing settings can override them.
3. Remove standalone copies of `TeliosAtmoFix.dll`, `AshirAtmoRemoval.dll`, `DynamicSky.dll` and `BlackSky.dll` from the plugins folder. The first two fixes are built in. Radiance normally stands down if it detects Dynamic Sky.
4. Extract the candidate ZIP. Copy its **BepInEx** folder into the game folder and merge it with the existing folder. Keep both DLLs and all six atmosphere tables from the same build.

```text
FlightOfNova.exe
BepInEx/
  plugins/
    Radiance.dll
    RadianceBloom/
      RadianceBloom.dll
      N31.bin
      N31Sky.bin
      N31Mie.bin
      Telios.bin
      TeliosSky.bin
      TeliosMie.bin
      Bruneton-LICENSE.txt
```

Launch once to generate the config. Look for `Loading [Radiance 0.52.18]` and `Loaded 80 outposts` in `BepInEx/LogOutput.log`. Press **F8** in flight to see the lighting overlay.

**To uninstall**, close the game, remove `Radiance.dll` and the `RadianceBloom` folder, and optionally remove the config. To go back to an older version, restore its complete set of files and matching config.

## Controls

| Default shortcut | Action |
| --- | --- |
| **F1 / F2** | Brighten / darken by a quarter stop. Hold for continuous adjustment. Compensation is saved. |
| **F8** | Show or hide lighting and exposure diagnostics. |
| **Left Shift + F10** | Hold or resume automatic exposure on desktop. |
| **Left Ctrl + B** | Compare with the stock atmosphere and sun. This does not undo the orbital or flight changes. |
| **Left Ctrl + F8** | Toggle desktop HDR for comparison. |
| **Left Shift + F8** | Toggle bloom for comparison. |

Edit `BepInEx/config/owen.floo.radiance.cfg` with the game closed. To reset desktop compensation, set `EVBias = 0` under `[Exposure]`. VR uses `CockpitVREVBias`. A positive bias darkens the view.

<details>
<summary>Settings by feature</summary>

| Section | Useful settings |
| --- | --- |
| `General` | `Enabled` switches Radiance on or off at startup. |
| `NorenStar` | Stellar model, orbital override, mass, spectrum, temperature and `ChromaticAdaptation`. Temperature changes leave the baked atmosphere tables at 3,350 K. |
| `StarLight` | Direct intensity and falloff, eclipse softness, distant body lighting and night-side brightness. |
| `Bruneton` | Atmosphere modes, scattering strength and globe highlights for N31 and Telios. |
| `Telios` / `Ashir` | Telios flight and MEREEK changes, station altitude and Ashir’s `RemoveAtmosphere` switch. |
| `Planetshine` / `Ambient` | Bounce strength, reflectivity, sampling, maximum contributing bodies, terrain response and sky fill. |
| `SolarOptics` | `Enabled`, `Glare`, `Rays` and `Reflections`. |
| `Outposts` | `Intensity` defaults to 1. Set it to 0 to hide the added lights. |
| `Visuals` | Set `RemoveAirRushStreaks = false` to restore the wind effect. |
| `Exposure` | HDR, tone mapping, metering, adaptation speeds, gain limits, sky contrast, compensation and shortcuts. |
| `Bloom` | Strength, threshold, soft knee, resolution, blur and external HUD protection. |
| `VR` | Stereo HDR, external panel grading, mirror scheduling and automatic thruster preview suppression. |
| `Diagnostics` | Lighting overlay, probe sphere and diagnostic shortcuts. |

</details>

<details>
<summary>Advanced comparisons and capture tools</summary>

| Shortcut | Action |
| --- | --- |
| Left Shift + F3 / F4 | Select a lighting channel / cycle normal, muted and isolated modes. |
| Left Shift + F11 | Toggle direct starlight to inspect reflected illumination. |
| Left Ctrl + F11 | Write a lighting and exposure report to the log. |
| Left Shift + F12 | **Changes the saved calibration.** Uses current scene luminance as the new exposure reference. |
| Left Ctrl + Shift + B | Compare the unified and baseline atmosphere paths. |
| Left Ctrl + G / H | Cycle atmosphere inspection views / alternate the two composites. Add Shift to return to normal. |
| Left Ctrl + F10 | Release live camera overrides and exposure holds. |

The desktop plugin also accepts local file commands in `BepInEx/RadianceLive`. The repository’s [live testing client](LIVE.md) can capture matched frames, inspect lighting passes, sample frame times, move or bookmark the camera, hide the HUD and reload test shaders. Flight commands can reposition the actual ship and change its trajectory.

</details>

## Windows test notes

Compared with **0.52.12-rc1**, this build adds disk-averaged Mie scattering and a greyer Telios dust profile. It revises twilight lighting, fills gaps between the Telios sky and distant hills, and keeps ground bounce on the hull below the reference surface. Startup and location loads use faster exposure adjustment while the scene comes into view.

- **Startup** — Watch the first visible menu frame and load a daylight base from a night flight. Report any white flash or prolonged change in brightness.
- **Telios** — At T148 in Nellan (78° E, 2.5° S), check the horizon from the pad through 32 km. Watch the underside of the hull as you pass 270 m. Try T13 at dusk as well.
- **First flight** — Check the exterior HUD and orbit lines, switch to the cockpit, then pan past the bright side of the hull. Watch for abrupt changes in ground brightness.
- **N31** — Cross sunset near a station. Check the ship’s shadowed side, cloud colour and ground brightness before and after dark. Pass a wing across the sun to check the flare.
- **Ashir and Telios** — Compare reflected light on approach with the orbital view. Check Ashir’s dark edge, the dusty Telios horizon and MEREEK’s altitude.
- **If something looks wrong**, save the log before relaunching. Include the body, altitude, camera, GPU, config and a screenshot with F8 visible.

Native Windows validation is pending. The full D3D11 test suite still flags atmosphere colour and brightness checks, and a short-distance haze comparison needs investigation. Close moon terrain can differ from the orbital globe under reflected light. Extended ship shadows and a replacement starfield remain on the roadmap.

## Project notes

- [Science and approximations](SCIENCE.md) · [Release audit and test results](docs/release-audit.md)
- [Roadmap](ROADMAP.md) · [Atmosphere profiles and baking](Bruneton/README.md)
- [Live testing](LIVE.md) · [Lighting map](LIGHTING-MAP.md) · [VR frame timing](docs/vr-pacing.md)

The atmosphere tables use Eric Bruneton’s *Precomputed Atmospheric Scattering*. The distribution includes the [Bruneton licence](Bruneton/Bruneton-LICENSE.txt).
