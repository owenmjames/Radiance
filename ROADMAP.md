# Radiance roadmap

Preserve N31’s desert colors, low-altitude dust, blue orbital limb and moon occlusion throughout.

## Current focus · desktop release preparation

The release build is [1.1.0](README.md#installation). Keep the desktop package independent of OpenXR. The [OpenXR roadmap](https://github.com/owenmjames/FlightOfNovaVR/blob/main/ROADMAP.md) is paused.

- [x] Build from a clean Git export with config sync disabled. Run the Python checks and round-trip the ten desktop files (including `RadianceBloom/SolidPlanet.bundle`) through a local ZIP.
- [ ] Repeat the N31 twilight station approach in desktop and VR. Verify sky probe ownership, then isolate sky fill, reflected light and station lights.
- [ ] Profile desktop frame times in stable orbit and during descent. Time the 10 s planet, 5 s atmosphere and 1 s air-rush searches separately. The periodic spikes were observed in VR and their cause is unconfirmed.
- [x] Resolve the [native regression failures](docs/release-audit.md#regression-status). Fixed the transparent-globe `hasDepth` gap-fill bug (`k=57` / code `55`) and re-baselined stale G2V/pre-dust checks (`26, 37, 43, 44, 48, 57, 62, 63`) to the M3.2V 3350 K + mineral-dust bake; full `Shaders/test.exe` suite exits `0` under Wine + DXVK.
- [ ] Run a clean desktop flight without OpenXR, the compatibility adapter or Survey. Check new and existing configs, HDR and HUD handoff, cockpit and exterior exposure, N31 dusk and night, Ashir terrain and limb, and Telios descent. Compare against matched captures.
- [ ] Review the candidate diff against main, document known limitations, then repeat the package checks on the final commit before tagging.

## Checkpoint · 0.50.2

- [x] Measure the full N31 disk, limb and phase colours and apply them to vessel and celestial planetshine.
- [x] Add matched Ashir tile and globe GPU tests and fix the full-scale colored night limb at its root cause (retired the 12-pixel outlier filter from `Shaders/Bloom.hlsl`).
- [ ] Recheck the backlit Ashir limb during a real climb (including 260–550 km) and in both VR eyes.

## Checkpoint · 0.50.0

- [x] Isolate Ashir and Telios over N31 at midnight and N31 over both crescent moons. The stronger N31 reflection was visible on the moons. Each moon changed N31 by at most one 8-bit step in the sampled disk at fixed scale 0.242.
- [x] Reproduce and fix the bright line on Ashir at −110° phase, six radii and scale 0.055. Retain the GPU regression for the solar terminator.
- [ ] Compare directional globe light with scalar terrain through descent and ascent, especially N31 at night. Repeat in VR before changing the night floor.

## Checkpoint · 0.49.4 · 26 December 2026

- [x] Verify the shared 1× exposure ceiling after restart (`MaxGain = 1`, `DarkSkyBoostStops = 0`, `gaincap=1`). Compared `gaincap 4` vs `gaincap 1` on the N31 night limb from orbit. Still double-check ship/terrain/stars together during normal flight.
- [x] Add natural skyglow (airglow) to N31 and diagnose the dark red band along the night limb. The red band is Rayleigh + dust extinction reddening the bright Milky Way/starfield directly behind the limb (amplified sharply at the old `4×` cap). Added a 3-layer stratified night airglow shell in `Shaders/Bloom.hlsl` (~74 km amber Na/weak OH, ~84 km muted OI 557.7 nm green, ~90.5 km faint OI 630 nm rose) verified at 2 km, 160 km, 269 km, 760 km, sunset and noon. See [SCIENCE.md](SCIENCE.md#2-stratified-night-airglow-n31).
- [x] Fix the crescent moon appearing as a bright full disk. Disassembled `SolidPlanetGamma` and `SolidPlanetGamma_III` and found `_LocalStarAmbientIntensity` is added before multiplying by `_LocalStarIntensity`; `PlanetLighting.Apply` was multiplying it by `scale`, squaring night-side exposure (8× white at `scale=1`, 127× at `scale=4`). Verified fixed on Ashir at 165°, 126°, and −150° (`scale=0.814`) and on Telios above noon N31.
- [x] Remove the fake `_ColorTwilight` terminator stripe on unified N31 and airless Ashir, and drop the 145 km cutoff in `Bloom.hlsl` so N31's night-side ambient (and future outpost lights) stay consistently preserved all the way to orbit (`Bloom.hlsl` verified live via reload; `_ColorTwilight` verified gone on N31 sunset disk and Ashir crescent).
- [x] Fix `_LocalStarAmbientIntensity` compounding across scene reloads in `PlanetLighting.cs` (don't call `m.SetFloat` when `viaBlock` is true, and cache ambient baselines by body/material/property name). Previously Menu → Flight re-captured `0.00064` as stock and crushed flight night sides from ~`25/255` down to `1/255`.
- [x] Hold unified N31's `DistantNightSideScale` flat across all altitudes (`PlanetLighting.cs`) instead of ramping `125×` brighter across `30–145 km` (fixes the extraordinarily bright `~90 km` night side that suddenly darkened above `145 km`).
- [x] Fix the blazing orange glow on N31's sun-facing night surface from orbit (`SolidPlanetGamma_III` computes Phong specular `pow(saturate(dot(reflect(-L, N), V)), _SpecularPowerSurface)` **without** gating on `N·L > 0`, and adds it twice). Defaulted `N31GlobeSpecular` to `0` for dry desert N31 and also zeroed `_ColorTwilight` across all tracked N31/Ashir `SolidPlanetGamma_III`/`SolidPlanetGamma` materials (verified live at `sunset + 24°`: `[211.5, 171.7, 108.0]` → `[24.8, 15.9, 10.3]`, and on your `1394 km` flight via `glint 0`).
- [x] Add faint lower-atmosphere night ambient scattering (`(1 - tr)` dust-weighted term in `Bloom.hlsl`) so N31's lower limb bridges smoothly from the faintly lit night desert up into the stratified airglow shell without lifting the zenith sky or affecting daylight/twilight.

## Checkpoint · 0.49.2 · 26 December 2026

- [x] Capture both moons at all seven target phases at 15 and 80 body radii in 0.47.0. Both sweeps recorded zero clipped pixels. Ashir’s diffuse level changed afterward.
- [x] Check [Ashir’s revised brightness and terrain response](../live-results/ash048/README.md) in 0.48.0. The surge remained visually stable through touchdown in the 11-45-29 Ashir recording. Keep this look as the reference.
- [x] Check Telios independently at 15 radii (`0°, 1°, 2°, 5°, 10°, 30°`) with fixed exposure and zero clipping (`+13.8%` surge at `0°`, smooth center-to-limb darkening; `90°` at `15R` was transited by N31 and needs a clear angle). Keeping Telios's profile unchanged until Milestone 6 adds its thin atmosphere.
- [ ] **Next flight** — ascend from Ashir through the terrain-to-globe change at fixed exposure. Watch for a sudden change in brightness or color, then repeat with auto exposure.
- [ ] Verify stereo alignment and comfort in a headset. Desktop comparisons and simulated eye projections cover only part of this check.

## 1. Opposition surge on Ashir and Telios

**0.48.0 reference.** [Ashir at three distances](../live-results/ash048/views.jpg) and [off/on at three radii](../live-results/ash048/opposition.jpg). At 1° phase and 80 radii the new Ashir disk measures 61% of N31’s average displayed linear luminance at fixed gain. This is a visual target. The surface path shares the angular response and diffuse scale. Synthetic D3D11 tests cover terrain and globe agreement, depth rejection, shadow preservation and asymmetric eye projections. Headset comfort still needs hardware verification.

**0.47.0 baseline.** [Stock and per-pixel shading](../live-results/regolith/comparison.png) and [test controls](LIVE.md#opposition-testing). Ashir’s specular spot is removed. Telios retains 8% of the stock specular color. Both globe paths share the same per-pixel surface response. Fixed-exposure sweeps at [15 radii](../live-results/regolith/measured-15.csv) and [80 radii](../live-results/regolith/measured-80.csv) measure the surge relative to the new diffuse shading. Remaining work includes comparison with [lunar phase observations](https://ntrs.nasa.gov/citations/19990098019) and [Mars photometry](https://www.sciencedirect.com/science/article/pii/S0019103507003156), and full-scale mesh handoff checks.

**Highest priority.** Make each sunlit disk brighten naturally as the Sun and camera align when viewed from the surface. Treat fine regolith as a working assumption for both moons. Use the analogues to guide brightness and shading while retaining each body's own colors.

- [ ] **Ashir — Moon analogue.** Compare lunar disk shading across phases. Model the broad brightening from hidden grain shadows and the narrower peak from coherent backscatter. Keep Ashir airless. See [lunar soil measurements](https://www.sciencedirect.com/science/article/pii/S0019103598959073).
- [ ] **Telios — Mars analogue.** Fit a separate surface response beneath the thin atmosphere. Test how dust changes the visible disk. Use [Martian infrared photometry](https://ntrs.nasa.gov/citations/19920019768) to guide sensitivity to grain size and porosity. Use visible-light references to set the final strength and width.
- [ ] **N31 — evaluate separately.** Keep the current look by default. Compare dusty sand and exposed rock under N31’s atmosphere before deciding whether a surge is visible enough to warrant a separate profile.
- [ ] Verify the measured center-to-limb response across full-scale and distant meshes. Keep the surge confined to reflected sunlight, independent of specular glint, sky glow and lens flare.

**Done when** fixed-exposure captures at 0°, 1°, 2°, 5°, 10°, 30° and 90° phase show a smooth rise toward opposition on both moons. Compare whole-disk brightness and surface detail against each analogue. Check for clipping, false highlights, brightening in shadow and jumps during mesh transitions.

## 2. Atmospheric ambient lighting on N31

Shaded terrain, buildings and spacecraft should pick up light from the same sky the player sees.

- [x] Trace the existing sky irradiance in `BrunetonOrbit.cs` (`ApplyLocalAirLight`). In 0.48.0 both the planetshine switch and the Legacy terrain safeguard could suppress it. Direct sunlight filtering runs separately.
- [x] In 0.49.1, select the ambient probe after the local atmosphere pass is scheduled. Allow unified N31 to supply sky fill independently of planetshine. Keep the Legacy fallback outside that path. Add [four lighting comparisons](LIVE.md#n31-lighting-comparison-0491) at locked exposure.
- [x] [Orbital check](../live-results/sky049/README.md) at 760 km. Sky fill had no visible effect as expected. Planetshine also showed no measurable change on the station, which needs investigation.
- [x] [Daytime external check](../live-results/sky049/README.md#daytime-departure) with all four lighting combinations. Sky fill remained visible with planetshine disabled.
- [ ] Verify [0.49.2 daylight metering](LIVE.md#n31-daylight-exposure-0492) and reduced sky fill in flight. Turn the sunlit hull into and out of view over the same terrain. Check shadow color and terrain brightness with automatic exposure.
- [ ] Check upper hull highlights, cockpit and open terrain. Verify planetshine independently on a shaded hull in orbit.
- [ ] Make skylight respond to sun elevation, altitude and local up. Keep direct sunlight, atmospheric fill and light reflected from the ground independently testable. Avoid adding sky light twice.
- [ ] Compare the same shaded hull and terrain at noon, sunset and night, then during ascent. Check both external and cockpit views.
- [ ] **Bake N31's mineral-dust aerosol layer into the Bruneton LUT (retire horizon cyan tint & terrain desaturation filters).** The muted cyan band at the N31 horizon comes from two stacked post-hoc filters in `Shaders/Bloom.hlsl` (`tintAir = lerp((0.20, 0.53, 1), (0.80, 0.93, 1), pale)` and `tr = lerp(tr, tr.bbb * 0.85, aerial)`), and the mid-range terrain saturation drop comes from three arbitrary distance ramps (`rock` desaturating warm terrain 48% across `0.8–10 km`, `terrainChroma` across `5–25 km`, and `relief` across `0.2–3 km`), all compensating for `Bruneton/generate.cpp` still using clean Earth aerosol parameters (`H_mie = 1.2 km`, achromatic `ω₀ = 0.90`, `g = 0.80`, neutral `ground = 0.24`) with `dust.py` only packed into transmittance alpha outside the multiple-scattering solve. Recompute `N31.bin` and `N31Sky.bin` with a wavelength-dependent, absorbing mineral-dust aerosol layer (higher desert scale height, spectral single-scattering albedo matching dry iron-oxide dust, desert ground albedo matching N31's muted rose terrain, and warm solar spectrum) coupled directly into the 4-order multiple-scattering solve, then remove all post-hoc `tintAir`/`aerial`/`rock`/`terrainChroma`/`relief`/`valley` filters in `Bloom.hlsl`.

**Done when** shadows show believable sky color and retain detail in daylight, dusk transitions smoothly into darkness, and atmospheric fill fades naturally into orbit without exposure jumps.

- [x] Investigate warm, sunlit-looking clouds on N31’s night side. `zl.doc()` reads the player vessel's `hc.nighTimeDetected`, keeping clouds on warm daytime `Cloud_alpha_blend_lod` tints in Survey and leaving unlit night tints too bright. Added `CloudLighting.cs` to scale `_TintColor.rgb` (preserving alpha) from the camera's local solar elevation during unified local N31 `Far` draws. Needs live verification after restart.

### First-frame exposure on startup and scene loads

Tester report for 0.52.12 RC1 — the menu planet appears washed out for several seconds on cold launch. Daytime bases and stations can show the same flash after loading.

- [ ] Trace the first visible frames. Log renderer readiness, predicted luminance, the first valid scene histogram, adapted luminance and gain. Check whether a loading screen seeds the meter or the previous view carries over. `Exposure.Evaluate` already seeds its first target immediately, but `ResetMeter()` clears only the histogram filter.
- [x] Implemented in 0.52.16. On startup and genuine scene loads, including destinations on the same body, discard stale readbacks and ignore loading screens. Seed adaptation from the new camera’s lighting estimate before the first visible draw. If the estimate is unavailable, use a conservative daylight gain for known sunlit views. Correct once from the first valid scene histogram, then resume normal adaptation. Preserve exposure compensation, the 1× ceiling and ordinary in-flight light changes.
- [x] 0.52.17 retries the desktop camera stack during loading and follows new meter readings for 0.65 seconds after the first valid sample.
- [ ] Record cold launch, daylight base and station loads, night-to-day reloads on the same body, and the reverse. Compare the first visible frame with the settled view at a fixed camera angle. Check for clipped terrain, a second brightness jump when metering starts, or an overly dark night arrival.

The 0.52.15 N31 menu log showed atmospheric light at 200.2 on frame 8784
and 1.936 on frame 9192. The exact contribution of loading frames versus
retained adaptation still needs live verification. Check the new `Arrival`
lines for predicted and measured gain. The initial daylight estimate uses
11% of stellar irradiance weighted by daylight and eclipse visibility. The
meter ignores loading screens, rejects stale callbacks and seeds again on
the first positive reading. Prediction-only startup tracking is time limited.

### Native image regression checks

- [x] Fixed `k=57` (code `55`) by clearing `hasDepth` on pure transparent-globe shell hits in `Shaders/Bloom.hlsl`, verified `k=20` (code `35`) passes, and re-baselined checks `26, 37, 43, 44, 48, 57, 62, 63` in `Shaders/test.c` for the M3.2V 3350 K + mineral-dust bake. Full `Shaders/test.exe` exits `0` under Wine + DXVK.

## 3. Planetshine from N31, Ashir and Telios

The ambient probe lights ships and stations. Nearby terrain depends on material support. The flight sweeps below measured the separate body lighting contribution. The ambient probe can also light terrain. The opaque N31 globe and both moon globes receive directional light from their neighbours.

- [x] Give each body its own reflectance (`N31 = 0.30`, `ASH = 0.12`, `TOS = 0.25`) with `Planetshine.Albedo` fallback, and stop `GroundOcclusion` from self-occluding the active planet (fixed the zero-change station test at 760 km). Verified live in PR #1.
- [x] Implement single-bounce illumination between N31, Ashir and Telios. See the [model and limitations](SCIENCE.md#5-planetshine--atmospheric-ambient).
- [ ] Match Ashir terrain to the orbital globe. In the 0.50.2 flight sweep at 0°, −130° and exposure scale 0.05, toggling bounce had essentially no effect at 20, 65, 120 or 185 km. The central 400 px square gained 2.8 red code values at 265 km and 8.7 at 450 km. The tile pass ran but reported zero material ambient. Identify the actual landscape lighting input and separate the stock night floor from reflected light before repeating the sweep.
- [ ] Reassess the distant night floor after confirming surface continuity and flight visibility.
- [ ] Check that the side of the ship facing the illuminated planet picks up its color. Compare full, half and crescent phases at fixed exposure, then increase distance to check the falloff.
- [ ] Check the shaded hull, cockpit and night terrain with each source toggled separately. Verify that reflected light fades as the source sets and that switching off planetshine preserves atmospheric fill.
- [x] Match N31 ground bounce on the shaded hull to the local terrain (and fix `ASH`/`TOS` reflector hues). `live.py tint` showed `vb.ambientGroundColorDay` holds the exact same amber placeholder `(1.000, 0.66, 0.23)` for N31, ASH, and TOS (and white `(1,1,1)` at night). Replaced with measured sunlit hues in `ReflectedColour.cs` (`N31 = (1.000, 0.663, 0.617)`, `ASH = (1.000, 0.804, 0.557)`, `TOS = (1.000, 0.928, 0.709)`), pinned `sunUp = 1` for reflector albedo hue. Verified live on N31 shaded hull (`skyfill=0`, `pause=1`, `hold=1`): rose bounce `[1.000, 0.841–0.862, 0.850–0.862]` with zero yellow cast. Still needs final re-check after baking N31's mineral-dust Bruneton LUT.
- [ ] Account for local ground bounce only once when leaving the surface (confirm no jump between `N31Sky.bin` uniform fill and `N31` planetshine across 0–100 km).

**Done when** the direction, color and intensity of reflected light follow the visible sunlit portion of each body—on vessels, terrain **and** neighboring celestial bodies—without a jump between surface flight and orbit.

### Ashir and Telios debugging plan

Start with the terrain mismatch. The limb has a working desktop workaround in `d2e1bcc`. Local reference captures are in `../live-results/shine0502/` outside Git.

**Terrain lighting**

The original sweeps changed `bounce` only. That control filters the body lighting pass and leaves the reflected ambient probe enabled. Identical screenshots under that toggle cannot establish that terrain receives no planetshine. Compare three states at every altitude and solar angle, holding the camera and exposure fixed.

- `shine 1`, `bounce all` for both contributions
- `shine 1`, `bounce off` for the probe contribution alone
- `shine 0`, `bounce off` for the baseline

Restore `shine 1` and `bounce all` afterwards. Check for double counting before adding any extra terrain light.

1. Load an Ashir flight and move the ship with the camera so terrain streams. Repeat the sweep above looking straight down. Hold exposure and record the actual scale. At each height, wait for tiles to settle and capture `bounce off`, `bounce N31` and `bounce all`. Record `tiles`, `tileAmbient`, `applied` and `lastAmbient` from `./live.py bounce`.
2. At 20 km, instrument `Opposition.cs` in `QueueMoon`. Log the landscape shader name, whether the ambient property exists, its material value and any per-batch override. Check the depth mask over the sampled crater. A zero reading currently conflates a missing property with a real zero. The GPU test uses a nonzero floor.
3. With bounce off, compare `shine 0` and `shine 1` to isolate probe lighting. Trace the scalar through `PlanetLighting.cs` and the actual terrain draw before choosing where to apply RGB. Avoid counting the same light twice.
4. Repeat in both directions with extra samples around 200 km. Compare the on/off RGB difference over the same crater at matched framing. Check for a step in brightness or hue as tile coverage changes and verify that disabling bounce restores the original terrain.

**Telios cross-check**

- The 0.50.2 ship sweep at 0°, −18°, looking straight down, reproduced the weak close-range response. Local captures are under `../live-results/shine0502/telios/` (0.05×, off/N31/all) and `high/` (1×, off/all). Exclude the camera-only 150 km pair in the parent directory.
- At 1×, full-frame RGB was identical with bounce off and on at 20 and 65 km. The central 400 × 400 mean red increase was 0.047, 0.106, 0.201, 0.470 and 1.908 on an 8-bit scale at 120, 150, 185, 265 and 450 km respectively. The reported scalar stayed near 0.00053 with bounce on.
- [ ] Instrument both bodies before comparing material inputs. `QueueMoon` updates tile telemetry only for Ashir, so Telios reporting `tiles=False` says nothing about coverage. Both the packet writer and the HLSL tile RGB correction exclude Telios. Log the actual tile mask, globe opacity and material ambient independently through the transition. Test whether the increasing response follows the globe fade or the altitude-dependent night floor.

At 150 km on Telios near longitude +3°, the ship had reached sunlight while the ground below remained in shadow (phase 106.24°, apparent radius 72.07°). At fixed 0.4×, the same 400 × 400 terrain patch at (1800, 800) averaged RGB 48.26/46.31/43.17 with both contributions, 47.94/46.18/43.03 with the probe alone and 36.59/33.94/27.79 with both off. Restoring the probe reproduced the earlier mean. Local frames are `nadir.png`, `nb.png`, `np.png` and `nb2.png` in the Telios capture directory. Repeat deeper in shadow and isolate each reflector in the probe to test for spill from sunlit Telios onto its own terrain.

**Colored night limb (root cause fixed; workaround retired)**

- [x] Reproduced in flight above Ashir at `./live.py goto ASH 0 -117 300 270 -34` (`SolidPlanet_FullScale`, `SolidPlanetMat_011_ASHIR`, `_Alpha = 0.001079`, `clearFlags = Skybox`).
- [x] **Root cause:** `CameraClearFlags.Skybox` clears depth only and draws the skybox **after** queue `2500`. When `Opposition.cs` moves a `ZWrite On` + `SrcAlpha, OneMinusSrcAlpha` `SolidPlanetGamma_III` material from queue `3000` down to `2445`, the mesh depth-culls the skybox along its silhouette and blends `0.1%` surface over `99.9%` stale pixels from the previous frame. Writing solid blue once in `regolith()` persisted along the exact silhouette arc 30+ frames later under a `return src;` passthrough, and clearing to black eliminated it until it regrew to `[255, 0, 0]` ~2 s later.
- [x] **Fix:** Attach a reusable `BeforeForwardOpaque` `ClearRenderTarget(false, true, Color.black)` command buffer in `Opposition.cs` whenever a `far` `Skybox` camera has a `SolidPlanet` material moved below queue `2500`, plus defensive `_Alpha` clamping matching `DesktopHdr.cs`. Retired Codex's 12-pixel outlier filter from `Shaders/Bloom.hlsl`.
- [x] **Verified live (desktop):** Ashir night limb dropped from `mag=123,444 / red=3,847 / scale=1E-06` down to `mag=0 / red=0` across `260–550 km` night, settled exposure (`0.71–0.78`), and `300 km` day, matching `regolith 0`. Telios `200–450 km` night/sun-low/day also verified clean (`mag=0 / red=0`).
- [ ] Still verify during a real climb and in both VR eyes (and note: the initial origin of the `[255, 0, 0]` flash that used to get trapped behind `2445` was not separately isolated once clearing stopped frame-to-frame retention).

## 4. Extend ship shadows over terrain

The Ashir descent recording (`Screencast From 2026-12-26 11-45-29.mp4`, 00:29–00:37) shows a distinct ship shadow close to the ground around 00:33. Its disappearance farther out needs diagnosis. Track this separately from the opposition effect.

- [ ] Repeat a low-Sun ascent and descent with stock lighting and Radiance. Keep the projected shadow location in frame. Log terrain clearance, camera-to-shadow distance, active cameras, shadow distance, cascades and terrain receiver changes.
- [ ] Test the smallest fix supported by those results. If longer cascades hurt cockpit detail or GPU time, evaluate a ship-only shadow on the terrain. Keep the shadow aligned with sunlight as the external camera moves.
- [ ] Verify touchdown through climb-out on Ashir and N31. Compare GPU frame times, close shadow sharpness and both VR eyes.

**Done when** the shadow remains attached to the terrain over slopes, fades smoothly when too small to resolve and shows no abrupt cutoff, flicker or double shadow.

## 5. Realistic, occlusion-aware sun flare

Desktop HDR uses Radiance solar optics by default in 0.51.2. The [offline preview](tools/flare/README.md) covers the lens response, occultation and changes in distance.

- [x] Replace the stock sun sprites and drive glare and reflections from the visible part of Noren.
- [x] Verify camera tracking and apparent size from survey views near Kalden, N31, Argento and Planet 9.
- [x] Check N31 sunset from low altitude and orbit, and daylight through dust on Telios.
- [ ] Check wing and cockpit edges, station trusses, a moon transit and switching back to the stock sun in flight.
- [ ] Check a stellar gravity transition, compare neutral hull lighting with Noren on and off screen, and verify stereo rendering before enabling VR.

**Done when** a ship wing can progressively cover the sun, full occlusion removes the flare, and moving back into sunlight restores it smoothly. Verify a planetary sunset and a moon transit as well.

## 6. Bring Bruneton to Telios and support future planets

Keep N31 working and make Telios the second planet using the shared atmosphere renderer.

- [x] Separate shared rendering code from N31-specific assumptions. Added `AtmosphereProfile.cs`, per-handle `cbuffer BodyAtmo : register(b2)` (`OrbitSetAtmo`), and per-body `AirState` dictionary in `BrunetonOrbit.cs` (zero `FrameFloats` ABI change).
- [x] Select the profile for the body being rendered, even when the player orbits a different body. Supports full-scale terrain and distant proxies simultaneously (`N31` proxy verified visible from Telios surface; `Telios` proxy wired when viewing from N31/Ashir).
- [x] Build and validate a thin CO₂/dust atmosphere for Telios (`Telios.bin` + `TeliosSky.bin`, baked under M3.2V `3,350 K` `NOREN_STAR` using `TeliosAtmoFix` parameters). Folded `TeliosAtmoFix` (atmosphere rebalance + `MEREEK` `150 km` `MER-150` station fix) into `TeliosFix.cs` and disabled standalone `TeliosAtmoFix.dll`. Disabled airglow (`0`), scaled night scatter (`0.025`), suppressed `planetForge_sky` (`SgtSkyModel`), fixed `LinearSkyProbe = true` / `SkyFillScale = 0` (`Mid`/`Far` blue circle), fixed `TeliosGlobeSpecular = 0`, re-measured un-adapted M3.2V `TeliosGround = (1.000, 0.718, 0.429)`, moved distant proxy `_ColorSpecular`/`_ColorTwilight` overrides into `BrunetonOrbit.cs`, and widened the `Bloom.hlsl` transparent-globe shell snap (`smoothstep(1.0, 3.5, ...)`) to eliminate the `10.97 km` floating ring at `149.7 km` orbit.
- [x] Documented how to add another planet, generate its tables, validate the result and fall back safely if data is missing ([Bruneton/README.md](Bruneton/README.md), [SCIENCE.md](SCIENCE.md)).
- [ ] Quick follow-up check on next restart: confirm distant `N31` proxy has zero specular reflection from Telios, confirm warm belly bounce at `23 km`, and verify `Ashir` `proxy=True` seam + `N31` belly bounce + `twopass=1` `ASH` bug.

### Telios twilight during ascent

- [x] Reproduce the bright slopes at T13 (151.692° W, 2.872° S). The [fixed-exposure comparison](LIVE.md#telios-twilight-comparison) confirmed that 0.52.14 corrected the view near the pad at −9.36° solar elevation.
- [ ] Fix the return of direct light on those slopes during ascent. The 5–15 km camera-height fade in `BrunetonOrbit.cs` reduced the shared lighting weight from 100% at 677 m to 27.4% at 11.5 km and 0.7% at 14.5 km. The local sun filter read zero throughout.
- [ ] Evaluate Noren’s visible disk fraction and atmospheric transmission at each terrain point using Telios’s spherical horizon. Apply these to direct light only. Preserve sky fill, planetshine and station lamps. Match Mid, Far and orbital terrain through their transitions.
- [ ] Track the same slopes while climbing through 5, 11.5, 15 and 32 km into orbit, then descend. At −9.55° solar elevation the upper edge of Noren should first clear the observer’s geometric horizon near 32 km, ignoring relief and refraction. Recompute for the actual sun angle. Verify the ship can enter sunlight while the slopes below stay in shadow. Repeat at fixed and automatic exposure and check the 1.5 km camera boundary.

**Done when** both planets look consistent from the surface through distant views, neither inherits the other’s atmosphere, and a future supported planet can be added through a profile and data without copying the renderer.

## 7. Remove the radial air-rush effect

- [x] Disable only the broad, translucent `windBall` (`MeshBall`, `Vessel_VortexBall`) sphere surrounding the ship during high-speed atmospheric flight (`AirRush.cs`, semantic type-based resolution across all active hosts, `forceRenderingOff = true`, preserving `windBall.transform` for the velocity marker and all particle/trail/exhaust systems). Confirmed gone on desktop; still verify in VR alongside trailing particles.
- [ ] Reproduce on N31 near 8.2 km at 500–700 m/s. Swing the external camera beneath the ship and look up. The fan is clearest against the blue sky at 00:04–00:06 in the local reference `Screencast From 2026-12-26 21-59-02.mp4`. Verify the streaks disappear while the smaller particles remain visible in desktop and VR views.

## 8. Night-side outpost and base lights across all worlds

Add subtle, location-accurate artificial lighting on the dark side of inhabited worlds using the game's actual outpost coordinates instead of invented city sprawl.

- [x] Cross-reference surface maps with the local career coordinate file at build time. Build 150.0.75 yields 31 N31, 25 Ashir and 24 Telios sites. The [offline preview](tools/outposts/README.md) covers these worlds.
- [x] Add one steady orange-red point per site at 1× by default. A depth-tested Far pass keeps the points small on distant globes without changing stock city masks. Fade by solar elevation, viewing angle and estimated atmospheric transmission. Hand off to stock lamps between 15 and 3 km slant range.
- [ ] Verify positions against loaded bases, especially globe rotation and the terrain handoff. Check moon visibility from N31, foreground occlusion, twilight, and the artistic long-distance intensity floor. See [live controls](LIVE.md).
- [ ] Verify mission-dependent availability before expanding to other worlds. Desktop only pending stereo testing.

**Done when** real in-game bases glow faintly on the night sides of N31, Ashir, Telios, and other populated bodies at matching coordinates from orbit down to approach, fade naturally at dawn, and never clip or wash out the starfield or horizon airglow.

## 9. Higher-quality starfield (prospective, lowest priority)

Replace or supplement the stock LDR skybox with a sharper, higher-dynamic-range starfield and galactic band once all core lighting milestones are complete.

- [ ] Audit the stock skybox resolution, compression/banding artifacts, and dynamic range (especially around the Milky Way core and behind planetary limbs where Rayleigh + dust extinction reddens bright background regions).
- [ ] Evaluate a higher-resolution HDR starfield/skybox or procedural point-star layer with realistic stellar color temperatures and magnitude distribution, keeping total background luminance restrained so it fits naturally under the shared `1×` exposure ceiling (`MaxGain = 1`, `DarkSkyBoostStops = 0`).
- [ ] Verify clean interaction with atmospheric transmittance/extinction along the night limb, stratified airglow, scene bloom (avoiding shimmering/aliasing star pixels or blown-out Milky Way bloom), and stereo comfort in VR.

**Done when** stars and galactic dust lanes remain crisp without banding or aliasing across desktop and VR, scale cleanly with shared scene exposure, and redden naturally behind planetary atmospheres without dominating the night sky.

## 10. Dynamic chromatic adaptation (post-release, low priority)

Not a blocker for the upcoming release. Today's white balance applies a fixed `ChromaticAdaptation` strength weighted only by local solar elevation (`SunUp` across `-0.08..0.15`) in `RadiancePlugin.cs` / `NorenStar.WhiteBalanceGain`. Replace that static ramp with time-varying perceptual chromatic adaptation driven by what the observer is actually seeing.

- [ ] Drive adaptation strength and target white point smoothly over time (asymmetric time constants analogous to `ExposureModel`'s `TauLight`/`TauDark`) from the dominant metered/modeled scene illuminant rather than `SunUp` alone, while keeping `ChromaticAdaptation` as a user cap/manual override.
- [ ] Account for viewing transitions—daylight to sunset/night, sunlit exterior to shaded cockpit/station interior, space to atmosphere, and backlit limbs—without snapping or washing out Noren, airglow, stars, or night outpost lights.
- [ ] Keep the post-grader external HUD camera unaffected, and share a single adaptation state across both VR eyes.

**Done when** white balance drifts naturally as lighting changes (matching how human eyes re-adapt across daylight, twilight, shadow and space), never snaps on camera switches or body transitions, and stays consistent between desktop and VR.

## 11. Unified twilight lighting & terrain self-shadowing (post-1.0.0)

Today's twilight accuracy relies on a stack of pragmatic workarounds around Unity's stock Gamma shaders (`SolidPlanetGamma` / `SolidPlanetGamma_III`, unlit cloud sheets, shared `Layer 0` across ship/terrain/clouds/outposts, and split `Far`/`Mid` camera light filters). Moving beyond those workarounds requires evaluating a deeper lighting architecture:

- [ ] **Per-pixel atmospheric transmittance & spherical-horizon eclipse on terrain and clouds:** Instead of filtering a single Unity directional light per camera (`Far` vs. `Mid`), evaluate Noren disk occlusion and `N31.bin`/`Telios.bin` transmittance per fragment from each point's actual world altitude and position. A valley at 0 km, ridge at 4 km, cloud deck at 8 km, and spacecraft at 55 km each receive exact simultaneous sunlight with no camera-split seam.
- [ ] **Terrain self-shadowing (horizon-angle LUT or ray-marched heightmap):** The current exact spherical-horizon cutoff prevents below-horizon leaks on a smooth sphere, but misses mountains and crater rims casting long sunset shadows across adjacent valleys. Precompute or stream local DEM horizon-elevation maps (or march a coarse heightmap pyramid) for N31, Telios and Ashir so ridges shade valleys and outposts realistically at low sun angles.
- [x] **Custom `SolidPlanetGamma_III` replacement shader (shipped in 1.1.0):** `Shaders/SolidPlanet.hlsl` + `tools/build_planet_shader.py` emit `RadianceBloom/SolidPlanet.bundle` containing `Radiance/SolidPlanet` (`ZWrite On`) and `Radiance/SolidPlanetFade` (`ZWrite Off`). Removes the Fresnel limb glow on Ashir, the fake `_ColorTwilight` stripe, and unclamped back-side specular, and eliminates the 23 km / 80 km terrain depth pops on N31 and the thin-limb horizon gap on Telios.
- [ ] **Evaluate a full linear PBR terrain & cloud shader replacement:** Extend beyond the planet globe shader to local terrain and cloud sheets to eliminate remaining `CloudLighting` / camera-split workarounds and integrate multi-light planetshine.
- [ ] **Long-range directional shadows / terrain-to-ship shadow coupling:** Extend directional shadow cascades (paired with section 4) or pair a coarse terrain shadow map with close ship cascades so spacecraft flying through mountain shadow actually darken in unison with the terrain underneath.

**Done when** terrain peaks, valleys, cloud layers, outposts, and spacecraft agree continuously across every twilight elevation and altitude without camera-stack light swapping or spherical-horizon approximations.

## 12. Distant moon & planet proxy occlusion / render-queue ordering (post-1.0.0)

Recorded from `Screencast From 2026-12-30 22-46-54.mp4` (`ALT 182,566 km`, `10,000×` Sidereal warp). Ashir rendered in front of N31 on both the top (far-side) and bottom (near-side) halves of its orbit, while Telios was occluded behind N31 at a stopped frame.

Two root causes were identified:
- **Mismatched stock proxy shells:** *Flight of Nova* places `localBodies[i]` proxy spheres at fixed synthetic shell distances (`6,000 km`, `12,000 km`, `13,000 km`, confirmed in `LogOutput.log` frames `108223`, `109142`, and `521859`) that do not match true `realPlanetLocations` distance order.
- **Radiance queue conflict:** `Opposition.cs` moves `AshirDisk` and `TeliosDisk` down to `renderQueue = 2445`, while `BrunetonOrbit.cs` moves distant `N31` to `renderQueue = 2450`. Because `QueueBackgroundBodies` in `BrunetonOrbit.cs` skips any material with `renderQueue <= 2500`, Ashir and Telios are never re-ordered behind N31.

*Interim workaround:* Sidereal `0.3.3` sorts active `localBodies[i]` proxies onto monotonic non-overlapping radial shells matching true observer distance every `LateUpdate` and warp tick. Consider moving this fix into Radiance for a future release so stock (non-Sidereal) players get correct occlusion too:

- [ ] **Resolve `Opposition.cs` vs. `BrunetonOrbit.cs` queue conflict:** Coordinate `Opposition.cs` (`renderQueue = 2445`) with `BrunetonOrbit.cs` `QueueBackgroundBodies` (`<= 2500` skip guard) so distant moons behind N31's limb are reliably ordered behind N31 and its atmosphere.
- [ ] **Enforce monotonic proxy shell distances (or true relative depth):** Sort active `localBodies[i]` proxy spheres by `realPlanetLocations` observer distance each `Camera Far` `OnPreCull` (preserving angular diameter `r/d`), ensuring correct Z-buffer occlusion across all bodies, orbits, and time-warp modes without needing Sidereal.
- [ ] **Verify transits & occultations:** Check Ashir and Telios passing both in front of and behind N31 from `180,000 km` orbit (including during `10,000×` warp and normal flight), verifying clean silhouettes against N31's Bruneton atmosphere halo and opposition surge passes.

**Done when** distant planets and moons always occlude in true 3D front-to-back order during both normal flight and paused/warped frames, with and without Sidereal installed.

## 13. Radiometric match across `SolidPlanet_FullScale` → local terrain & `zl` clouds (post-1.0.0)

Captured during a locked-exposure plunge into N31 (`gain = 0.009678` held throughout `LogOutput.log` lines `834–1423`):
- `frame 243729` (`6,718 km`, `globeAlpha = 1.0`, `inside = False`): `Mid peak = 0.4922`, `shoulder = 0.4282`.
- `frame 246567` (`101.4 km`, `globeAlpha = 0.2515`, `inside = True`): **`Mid peak = 1.9736` (`aboveWhite = 1,985`, ~4× jump!)**, `shoulder = 0.9785`, plus `Ambient baseline recaptured (drifted): skybox='Skybox2_10' intensity=2.000` (`line 1096`).
- `frame 249541` (`8.9 km`, `globeAlpha = 0.0`): **`Mid peak = 3.7070`** → `frame 253086` (`7.2 km`): `Mid peak = 0.7461`.

- [ ] **Match `SolidPlanet_FullScale` radiance to local terrain + `zl` clouds across `165 → 7 km`:** Audit `CloudLighting.cs`, `BrunetonOrbit.cs` (`insideAir` switch at `100 km`), and the `Ambient baseline recaptured` trigger so clouds and terrain don't flare 4–7× brighter at locked exposure during entry.
- [ ] **Audit night-side glow level:** Verify `DistantNightSideScale` (`nightFactor`) + airglow + ambient fill on N31's night side at fixed orbital exposure.

**Done when** descending from orbit through `165 → 100 → 7 km` at locked exposure shows smooth, continuous cloud and surface brightness with no 4× blow-out or ambient recapture pop.

## Update resilience & repackaging

Keep Radiance decoupled from obfuscated game symbols so minor *Flight of Nova* patches only require a rebuild and smoke test.

- [x] Replace all direct `xo.Planet.*` references (`Opposition.cs`, `PlanetLighting.cs`, `SurveyCamera.cs`) with `bodyName.ToString()` string comparisons.
- [x] Resolve obfuscated `SgtLandscape` members (`Material` property, batch `int` count, batch `MaterialPropertyBlock`) semantically by type in `Opposition.cs` instead of hardcoding `blyp` / `biub` / `biuj`, with graceful fallback logging if ambiguous or missing.
- [ ] Keep future milestones (body-to-body planetshine, ship shadows, sun flare, Telios profiles, outpost lights, starfield) free of hardcoded obfuscated class/field names—resolve via serialized field names, types, or shader properties.
### Desktop repackaging checklist

1. Record the game build, commit and mod version. Build a clean checkout with `dotnet build -c Release -p:SkipConfigSync=true` against that game's managed assemblies and StreamingAssets. Rebuild native code and shader bytecode when their inputs change.
2. Run `python3 -m unittest discover -s tests`, the numerical checks and D3D11 regressions. Verify the camera stack, grader hooks, terrain bindings and both atmospheric profiles after game updates.
3. Stage only `Radiance.dll` and the nine [documented companion files](README.md#installation) from `bin/Release/net472` under `BepInEx/plugins/`. Include `SolidPlanet.bundle` and the Bruneton license. Exclude PDBs, user settings, logs and other mods.
4. Extract the ZIP into a clean staging directory, verify paths and bytes against the build, and test that extracted copy in game. Use `live.py` for matched N31, Ashir and Telios checks. Restore normal exposure and camera controls.
5. Verify an upgrade and removal. Record the tested version, archive checksum, incompatibilities and remaining issues in the release notes.

## Verification for each milestone

Use the [live testing controls](LIVE.md) for matched camera angles and fixed-exposure comparisons. Repeat with automatic exposure, compare frame times against the starting build, and restore normal camera and exposure controls afterward. Prefer camera-only surveys for visual checks. Use an actual flight when testing terrain streaming or body transitions.
