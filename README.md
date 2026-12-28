# Radiance for Flight of Nova

Radiance is a physically grounded lighting, atmosphere, and HDR rendering mod for *Flight of Nova*. It replaces stock atmosphere domes, sun sprites, and flat ambient fallbacks with precomputed multi-scattering atmospheres, a main-sequence M3.2V stellar model for Noren, occlusion-aware solar optics, mutual planetshine, opposition surge, and location-accurate night outpost lights.



https://github.com/user-attachments/assets/b3fdb4ec-9f24-45d6-804c-098580ae7a3a


https://github.com/user-attachments/assets/9d4df0a6-0c66-4b5e-992b-397fc702e028


[![Swirling clouds and warm desert terrain beneath the thin limb of N31 from 250 km orbit](docs/images/n31-orbit.jpg)](docs/images/n31-orbit.jpg)

## What It Changes

- **Precomputed Bruneton atmospheres (`N31` & `Telios`) & airless `Ashir`:** Four-order multiple-scattering LUTs baked with wavelength-dependent mineral dust and the `3,350 K` M3.2V `NOREN_STAR` spectrum, running simultaneously for both local flight and distant planetary proxies. Includes stratified night airglow on N31, folds in `TeliosAtmoFix` (atmosphere rebalance + `MEREEK` station at `150 km`), and folds in `AshirAtmoRemoval` (removes Ashir's stock atmosphere at close, mid, and >7,100 km proxy ranges while keeping its night side).
- **M3.2V star & orbital model:** Scales planetary orbital velocities to match `0.34 M☉` while preserving distances, and aligns direct sunlight, planet shaders, and the solar flare to the same `3,350 K` blackbody spectrum with configurable von Kries chromatic adaptation (`0.75` default, applied before the HUD layer).
- **Occlusion-aware solar optics:** Replaces the stock sun sprites with an analytic photosphere, veiling glare, diffraction rays, and internal lens reflections driven by a GPU occlusion integral across wings, stations, and planetary limbs.
- **Planetshine & opposition surge:** Single-bounce mutual illumination between N31, Ashir, and Telios, paired with lunar/Martian-style phase brightening and Lommel-Seeliger shading on airless and dusty globes.
- **Auto-exposure & post-grader HUD:** HDR histogram metering with a `1×` night ceiling (isolated to the main desktop camera so cockpit MFD cameras never blow out exposure) and a dedicated post-grader camera so external HUD elements stay crisp through bloom and white balance.
- **Night outposts & distant planets:** Subtle amber lights at real in-game base coordinates across N31, Ashir, and Telios (fading across twilight and handing off to stock lamps on approach), plus phase-coloured subpixel rendering for unresolved outer planets.
- **High-speed clarity:** Removes the translucent `windBall` air-rush sphere around the craft while keeping particles, dust, vapour trails, and exhaust intact.

## N31 at Night

Stratified green, amber, and faint red airglow trace N31's night limb beneath the Milky Way, transitioning cleanly down to night-side flight and crescent moons.

| Night airglow from orbit | Low flight beneath a crescent moon |
| :---: | :---: |
| [![Stratified green, amber, and red airglow along N31's night limb beneath the Milky Way](docs/images/n31-airglow.jpg)](docs/images/n31-airglow.jpg) | [![Night flight over N31 beneath the Milky Way and a sunlit crescent moon](docs/images/n31-night-crescent.jpg)](docs/images/n31-night-crescent.jpg) |

## Telios & Noren Solar Optics

Noren hangs in the dusty CO₂ sky above Telios. Its angular size follows physical distance, and glare and lens reflections respond smoothly as ridges, craft, or planetary limbs cross the disk.

[![Noren over the ridges of Telios, with golden glare and lens reflections catching a hovering ship](docs/images/telios-noren.jpg)](docs/images/telios-noren.jpg)

## Ashir, Planetshine & Un-adapted Glare

Low sunlight picks out Ashir's crater walls against a black sky, with N31 and Telios rising together over the horizon and the spacecraft lit to match Noren's spectrum.

| N31 and Telios rising over Ashir | Noren flare over Ashir's craters |
| :---: | :---: |
| [![Sunlit shuttle above Ashir's cratered horizon with N31 and Telios rising](docs/images/ashir.jpg)](docs/images/ashir.jpg) | [![Backlit shuttle over Ashir's craters with Noren glare and chromatic lens ghosts](docs/images/ashir-noren.jpg)](docs/images/ashir-noren.jpg) |

*All screenshots are unedited in-game captures from desktop HDR development builds. Select any image for full resolution.*

## Install

Requires **BepInEx 5.x (x64, net472)** and **Direct3D 11** (*Flight of Nova* Build 150.0.75 tested).

1. Extract the release zip into your *Flight of Nova* root folder so you have:
   ```text
   BepInEx/plugins/Radiance.dll
   BepInEx/plugins/RadianceBloom/
     RadianceBloom.dll
     N31.bin
     N31Sky.bin
     Telios.bin
     TeliosSky.bin
     Bruneton-LICENSE.txt
   ```
2. Remove or disable standalone `TeliosAtmoFix.dll` and `AshirAtmoRemoval.dll` (plus `DynamicSky.dll` / `BlackSky.dll`) if installed — Telios and Ashir fixes are built directly into Radiance.
3. Launch the game. Settings are written automatically to `BepInEx/config/owen.floo.radiance.cfg`.

To uninstall, delete `BepInEx/plugins/Radiance.dll` and `BepInEx/plugins/RadianceBloom/`.

## Project Notes

- [Roadmap](ROADMAP.md) — completed milestones, open flight checks, and post-release plans
- [Science](SCIENCE.md) — physical models, LUT bake parameters, and known approximations
- [Atmosphere profiles](Bruneton/README.md) — how to bake and add new planetary LUTs
- [Live testing](LIVE.md) — camera controls, comparisons, and captures
- [Lighting map](LIGHTING-MAP.md) — how *Flight of Nova* controls lighting
