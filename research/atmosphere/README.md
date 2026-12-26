# Radiance atmospheric highlights

Design study, 25 December 2026. The game and plugin binaries are unchanged by this study.

## Question and evidence

A bright body seen through haze should retain its radiance until after atmospheric attenuation and exposure. A bright crescent may reach white while a sunlit moon against a bright sky often looks pale. The final screen pixel alone cannot distinguish physical haze, early clipping, view adaptation, glass or an authored texture.

In the local game assets the Far, Mid and Near cameras default to HDR off. The live Radiance configuration also leaves EnableHDR off. These are serialized settings, not a measurement of the bound GPU target. The two inspected D3D11 SolidPlanetGamma_III fragment variants finish with color multiplications without a final saturate. Surface lighting can therefore exceed unity if the material, intermediate math and target allow it. The legacy SkyFromAtmosphere and SkyFromSpace passes shape their RGB with 1-exp(-exposure*scatter) before ordinary source-alpha blending. The former uses a uniform alpha. The latter multiplies a uniform by the shaped blue channel to produce alpha. The atmosphere's apparent opacity can therefore vary with exposure. The SGT Sky shader used in a different rendering path has its own alpha and color calculations. Do not assume the same fix applies there.

## First experiment

1. Use the desktop build with one saved view of a distant body at a low elevation. Fix camera pose, time, sun angle, EV bias and actual render scale. Disable bloom during measurement. Repeat from a high elevation and from space. Keep separate results for N31 and Telios.
2. In a frame capture identify the draw issuing the distant disk, the sky draw over it and the final grade. Record target formats, blend equations and floating RGB before and after each draw at a lit pixel, the night side, and adjacent clear sky. Inspect the actual pass order. Unity camera events alone may group both draws in one transparent pass.
3. Sweep planet illumination alone by factors 1, 2 and 4. If the disk stops responding before the sky pass, locate the first shader clamp or normalized attachment. If it responds until sky blending, hold the sky lighting constant and check alpha. If values survive until the LUT, address the grade first. Repeat with the existing HDR option as a diagnostic, verifying the intermediate attachments. F8 and Ctrl+F11 show a downsampled post-composite reading and cannot prove which draw lost detail.
4. If only the target is responsible, first keep the local scene camera stack on a shared floating-point color buffer with correct depth clears. Preserve scene values across all camera handoffs. Verify MSAA, far-to-near layer ordering, UI, gamma conversion and frame cost. A float target allocated after the grade cannot recover lost information.

## Compositing design

Use linear scene light in one consistent exposure scale. Per channel, compute L = T * Lbody + Lsky, where T = exp(-optical depth). Lsky is the integrated light scattered toward the observer. T depends on the path and medium and stays invariant under changes of exposure. If pre-exposing, multiply both radiances by the same gain once. Never multiply T by gain. Decode the game's gamma-authored colors only where required. Floating-point storage alone does not linearize them.

Keep the game's atmospheric appearance initially. Use a replacement for the affected sky pass only if necessary. For a calibrated path, precompute a per-body RGB transmittance table indexed by altitude and view zenith. Handle ground intersections explicitly. Use stock scattering before display compression where accessible or compute scattering separately. A fullscreen composite must only cover pixels behind the atmosphere and must replace the original contribution to avoid double haze. Never brighten pixels identified by screen color. For a gamma-space stack, read the background into a separate texture and explicitly combine in linear light. Ordinary scalar alpha cannot express arbitrary RGB extinction.

Resolve scene highlights with one finite-white shoulder before a bounded grading LUT. Feed bloom bright extraction from the exposed HDR image when possible. Keep overlay UI downstream. Retain the current grade and current rendering as the rollback option. Verify dim terrain, sunset, full daylight, eclipse, stars and transitions at fixed and automatic exposure. Check for popping when the active atmosphere implementation changes.

Run `python3 compare.py` for a synthetic example. Inputs, atmospheric depth and shoulder are illustrative. This isolates clipping order and does not model a specific in-game body.

## References

SpaceEngine describes its [Bruneton-based atmosphere](https://spaceengine.org/news/blog100301/), [precomputed models](https://spaceengine.org/manual/making-addons/creating-a-planet), [relative brightness examples](https://spaceengine.org/news/blog170312) and [Auto, Manual and HDR modes](https://spaceengine.org/news/blog170415/). The proposed composite follows [Bruneton's reference implementation](https://ebruneton.github.io/precomputed_atmospheric_scattering/atmosphere/functions.glsl.html). SpaceEngine's exact current pass order and buffer formats are not established by those sources.

## 0.40.0 desktop experiment

Installed 25 December. Rollback files live in TeliosAtmoFix/backups/rad039-vx2J/installed. EnableHDR in Exposure controls the experimental stack. Left Ctrl+F8 bypasses it for this session. Left Ctrl+F9 holds the exposure gain until pressed again, changing body, or entering VR. Left Shift+F8 bypasses bloom. Use F8 for status. Keep the target near the center of the screen for at least 12 seconds. Compare against the bypass with gain held. Inspect BepInEx/LogOutput.log for HDR frame lines grouped by frame number.

The shared single-sample half-float target carries Far and Mid into Near before opaque rendering. The main grader receives an intermediate with pre-grade bloom and highlight compression. The meter reads the original. The game still uses its own gamma-space shading, atmosphere opacity and bounded LUT. This does not replace atmospheric scattering. Compare the center 64x64 peak and count above 1 at Far before transparent, Far end, Mid end, grader input and shoulder output. Camera boundaries do not isolate individual atmosphere draws. A frame capture is still needed to prove early clipping inside a shader. Watch for inverted backgrounds, lost antialiasing, unintended clears or missing layers. The native test and meter checks passed. In-game verification remains open.

## Bruneton follow-up

Start with a single N31 profile and cached transmittance, scattering and irradiance tables. Validate the sky and distant disk first. For ground and ships, reconstruct finite ray lengths separately per camera using the correct projection, units and origin. Suppress the stock sky and fog only for paths covered by the replacement. Check surface through orbit, dusk, eclipse, stars, and planet switches. Test Telios separately for Planet Forge terrain and SGT. Share the renderer across worlds and swap profiles only for atmospheres, keeping airless bodies on their existing path. Track GPU timings and resource peaks during loading and transitions. See [Bruneton model API](https://ebruneton.github.io/precomputed_atmospheric_scattering/atmosphere/model.h.html).

## 0.40.3 N31 orbital opacity

Two captures from 25 December at 759.73 km showed SolidPlanet_FullScale with _Alpha 7.95294. The solid shader outputs this as source alpha. FP16 retains the out-of-range blend factor and subtracts 6.95294 times the background. Removing the solid group eliminates the red excess. The same issue remains with the camera HDR flag off on a half-float target. Clouds, space sky and external shell omissions individually failed to remove the problem.

Run check_orbit_alpha.py with the two original capture directories as arguments. Reconstructing the unit-opacity source color predicts the LDR reference within 0.01 per channel on 99.7% of the selected pixels in each image. This measures the blend model, not a live retest. The renderer property block override is limited to the active N31 globe during desktop HDR and leaves the underlying material intact. A corrected Ctrl+F11 capture should show block._Alpha=1 alongside the stock material value when it exceeds one. Check the 80 to 165 km fade independently.

## 0.40.4 red limb

The original two N31 captures have 1143 and 1145 red NaNs in far-hdr. Without the solid globe these counts persist. Without the space sky both drop to zero. Green and blue are finite. The corresponding live shoulder outputs have median red 0.75, the knee of the highlight curve. In the LDR reference, the median ratio of red to green at these coordinates is 1/3. The desktop HDR shader uses that approximation solely for NaN red before adding bloom. D3D11 tests passed with bloom on and off. This handles invalid inputs downstream. It does not fix their origin in SkyFromSpace. Keep this path as a baseline for an opt-in N31 Bruneton sky.
