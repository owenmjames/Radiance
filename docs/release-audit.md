# Radiance 0.52.12 release audit

This is a test candidate. Desktop runs independently of OpenXR. Both atmosphere bakes and the unified shader now use Noren’s reference angular radius. The render passes, runtime colour profiles, exposure settings and quality levels are unchanged.

## N31 twilight

In the Dec 29 session Unity started in Skybox mode at intensity 2. The last ambient ownership change before the first VR N31 frame (12340) returned lighting to Legacy terrain. No later takeover was logged. The headset queued its local atmosphere after the normal desktop lighting decision. Consequently the Mid camera could skip the custom probe even though the atmosphere was drawing. This explains how altitude-driven ambient could persist across the terminator. The log lacks the individual lights and solar elevation at touchdown.

The first confirmed local draw now reacquires the probe if needed. Both eyes and the external panel use the same local fill calculation as desktop. The prior successful frame keeps ownership stable between eye draws. A body change clears that evidence. The existing restore path hands back the original probe after Near. The inherited stock sky cannot contribute to the local override, which starts with reflected light and adds the current sky irradiance.

Some illumination below the geometric horizon is expected. [USNO twilight definitions](https://aa.usno.navy.mil/faq/RST_defs) describe Earth as a comparison. N31 has its own aerosol and stellar spectrum. Here is the actual green channel interpolated from the N31 sky table at 2.4 model km, before exposure, display transfer or planetshine.

| Star elevation | 0° | −3° | −6° | −9° | −12° | −18° |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Indirect irradiance relative to incident green | 0.00710 | 0.00104 | 0.0000667 | 0.00000273 | 0.000000077 | 0 |

N31 still gamma-encodes this fill and scales it by 0.35 before projection into the ambient probe. That is an empirical match to Unity's Gamma scene and can exaggerate faint light. Telios disables this sky fill to avoid a terrain seam. Do a paired check before changing either profile.

**Flight check.** Repeat the landing at fixed camera angle on the shaded side of the craft. Compare desktop and both eyes on approach, after landing, and away from the station at the same solar elevation. Expect one takeover, no handoff per eye, a smooth falloff and no bright step at the boundary. Check the external panel and return to cockpit. On desktop use the [four-shot isolation procedure](../LIVE.md) with sky fill and planetshine independently disabled. If illumination remains with both off, inspect station lights, direct light and emissive materials. A high site can still see part of Noren after a sea-level sunset.

## Performance evidence

- Terrain discovery now reuses a live controller on the same body and rereads its current renderer and material arrays. This removes two global resource scans from a normal ten-second refresh. A missing, destroyed or inactive controller triggers discovery again.
- Atmosphere and wind searches use unsorted scene objects. Atmosphere includes inactive shells. Wind searches honour a one-second retry even when empty and reset on body change. Confirm a newly spawned ship loses the wind sphere and retains its trails and dust.
- The four orbit reads keep live field access and a reflection fallback. A local Mono microbenchmark of 500,000 sets of equivalent reads measured 48 bytes per set with reflection and zero with typed access. This is a small allocation saving. It cannot account for multi-millisecond frame stalls by itself.
- Search the game log for `Discovery frame=`. Each search that takes at least 2 ms reports its own wall time, limited to once per source per 30 seconds. Compare frame intervals over several minutes each of orbit and descent, excluding loading. Match route, resolution, view and runtime. Compare p95, p99 and spikes separately. The prior ten-second pattern is circumstantial until matched to actual search timings.

## Physical checks and limits

- **Noren.** At 15.8602 million km, the assumed 1361 W/m² and 3350 K give a blackbody radius of 218,949 km, diameter 1.582° and luminosity 4.302 × 10²⁴ W. The Kepler period for 0.34 solar masses is 21.62 days. These are consistent with the [IAU nominal solar scale](https://arxiv.org/abs/1510.06262) and roughly between the M3 and M3.5 entries in [Mamajek's dwarf sequence](https://www.pas.rochester.edu/~emamajek/EEM_dwarf_UBVIJHK_colors_Teff.txt). Mass alone does not fix luminosity. Orbital period changes do not establish that every stock gravitational calculation uses the new mass.
- **Atmospheres.** The 440, 550 and 680 nm Planck ratios are 0.4331, 1 and 1.5425. Both packaged tables agree with vertical Beer–Lambert extinction and the half versus full grazing chord test. Three wavelengths and four scattering orders approximate transport. Optical depths, composition and dust heights are assumptions. The tables retain their baked spectrum under live temperature changes.
- **Sunset and eclipses.** Both four-order tables and the Far terrain shader now use 0.01380535 rad at the reference orbit. The projected disk and local direct light retain their live distance dependence. The bake assumes one reference distance for both N31 and Telios. It cannot follow runtime temperature changes. The Far path approximates partial cover using Bruneton’s projected smoothstep. The scene eclipse uses a softened cylinder, so exact contact timing can differ. The flare’s ghosts and rays are an artistic lens response.
- **Reflections.** The albedo conversion and phase law are the diffuse-sphere limit described by [Sudarsky et al.](https://arxiv.org/pdf/astro-ph/0501109). They assume a Lambertian reflector. Moon and planet albedos, sparse sampling, two-source limits, the terrain floor and point-spread filter constrain accuracy. The [Bruneton lookup mapping](https://ebruneton.github.io/precomputed_atmospheric_scattering/atmosphere/functions.glsl.html) requires distinct ground and shell normals, correct half-texture orientation and texel centres. The repaired offline calculator uses equal-solid-angle rays and the bake's 120° zenith limit. Its normalized full disk is 1.425/0.910/0.638 versus the frozen 1.339/0.929/0.707. Compare with an ungraded render before adopting it. The Lambertian desert here is an approximation to textured terrain.
- **Surface response.** [Lunar opposition brightening](https://ntrs.nasa.gov/citations/19930054699) motivates the narrow and broad lobes. Their amplitudes and widths are fits. They omit finite-star convolution, important when the stellar radius exceeds Ashir's narrow 0.65° half-width. No measured photometric fit for these fictional bodies is claimed.
- **Night appearance.** [Earth airglow](https://science.nasa.gov/earth/earth-observatory/airglow-over-the-indian-ocean-147367/) motivates the layers. The shell compresses real emission altitudes. Colour, brightness, cloud dimming, outpost visibility floors and the 1× gain cap are display choices. The 0.75 daylight balance is a preference. Because SunUp is already clamped to [0,1], the current smoothstep over [−0.08,0.15] retains about 28% of that setting at night. That changes hue and cannot generate light on black by itself.

## Regression status

Run `python3 -m unittest discover -s tests` with NumPy, the C# meter, reflected-colour and flux fixtures, and the D3D11 suite. On 0.53.0 the full D3D11 suite (`Shaders/test.exe`) is **green** (`exit 0`) under Wine + DXVK after fixing the transparent-globe `hasDepth` gap-fill interaction (`k=57` / code `55`) and re-baselining the remaining stale G2V/pre-dust assertions below to the M3.2V 3350 K + mineral-dust bake.

### Solar radius comparison

The generator ran from pinned Bruneton revision `34f14e745cff948f4ca3157d1b62a445ffa7286f` for both worlds. Transmission was byte-identical across the change, as was noon ground sky irradiance. The old and new native builds differ in only one compiled shader, `unifiedPS`. The GPU direct-light test places the centre of the star half a Noren radius below the surface horizon. It checks grazing red transmission times 5/32 from the projected smoothstep before sRGB encoding. The reference packet and native fallback returned FP16 `0x1c84`. The previous radius returned zero. The direct-light test also runs with the old radius to check that changing the packet has an effect.

| Checks | Finding |
| --- | --- |
| 67, 88 | Replaced the legacy dust alpha check with RGB zenith and grazing checks. The retired lunar fringe filter is now covered by checking that all channels outside the silhouette survive unchanged. |
| 16 | The solar fixture leaves alpha 1. The atmosphere check now compares against its actual input and checks the warmer centre and bright blue limb. |
| 26, 37, 43, 44, 48, 57, 62, 63 | Re-baselined from the legacy G2V / pre-dust palette to the M3.2V 3350 K + mineral-dust bake while preserving physical ordering invariants (limb R<G<B and blue falloff, foreground→15 km→60 km cooling, zenith blue, horizon brighter than zenith, warm desert sky/in-scattering exceeding night side, and ±64 half-step desert drift guard). |
| 35 | Now passes under DXVK (`k=20` near-horizon depth check). |
| 55 | Fixed real shader bug: `Shaders/Bloom.hlsl` now clears `hasDepth` when a depth hit belongs purely to the dummy transparent outer globe shell (`shellWeight >= 0.999`), making `k=57` byte-for-byte identical to `k=56`. |

The diagnostic run also reproduced the direct HDR reference buffers, solar depth and tracking, equal tile and globe opposition samples, and the same opposition falloff in each synthetic eye. Those tests cannot verify actual Unity camera ordering, frame pacing or station lighting.
