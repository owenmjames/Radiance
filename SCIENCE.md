# Radiance Scientific Basis & Physical Assumptions

Radiance aims to replace ad-hoc, uncoupled game lighting terms with a single,
radiometrically consistent model where every visual effect follows a stated
physical mechanism—and where artistic approximations are explicitly labeled as
such.

See the [0.52.12 release audit](docs/release-audit.md) for independent numerical checks, calibration limits and pending flight comparisons.

## Guiding Principles

1. **One light budget, linear compositing.** Combine direct sunlight,
   atmospheric transmittance, in-scattering, emission (airglow), and reflected
   body light in linear radiance space before applying a single exposure gain
   and highlight shoulder. Never multiply transmittance by exposure.
2. **Never square exposure or double-count light.** Every quantity has one
   dimensionless or radiometric meaning relative to direct sunlight. For
   example, `SolidPlanetGamma` / `SolidPlanetGamma_III` multiply the entire sum
   `(NdotL + _LocalStarAmbientIntensity)` by `_LocalStarIntensity`, so
   `_LocalStarAmbientIntensity` must stay a dimensionless ratio relative to
   direct starlight rather than carrying the exposure scale a second time.
3. **Preserve real physics over color-keyed hacks.** Darkening, tinting, or
   brightening should follow path length, optical depth, solar elevation, phase
   angle, or gas chemistry—not screen-color heuristics.
4. **Separate physical models from artistic fits.** Whenever a parameter is
   tuned for game feel or LDR compatibility (e.g., `TauDark`, mineral dust
   extinction, or N31's desert chroma adjustment), document it as an
   approximation so future work can refine or replace it cleanly.

---

## 1. Atmospheric Scattering & Transmittance (N31)

- **Host star (`NOREN_STAR`) main-sequence model (`NorenStar.cs`):**
  Extracting the system layout directly from `sharedassets1.assets`
  (`StarSystem_Body_Planet_*`, `StarSystem_CartesianPosition_AtStart`, and
  `CelestialBodyProperties_*`) places all seven planets between `0.048 AU` and
  `0.245 AU` (well inside Mercury's `0.39 AU`), with N31 at `15.8602 M km`
  (`0.10602 AU`). Stock Kepler periods imply `M_star = 1.0014 M☉` (hardcoded
  `1.9883774e30 kg` in `xs`), which, assuming solar luminosity, would give N31
  `89×` Earth's sunlight (`121 kW/m²`). Setting N31 to **`1.00 S⊕`
  (`1,361 W/m²`)** fixes the luminosity. We model Noren as an **M3.2V red dwarf**.
  - **Luminosity:** `L = (0.10602)² L☉ = 0.01124 L☉` (`4.30 × 10²⁴ W`)
  - **Empirical mass (Pecaut & Mamajek 2013):** **`M ≈ 0.34 M☉`**
    *(vs `0.27 M☉` from the simpler `L = 0.23 M^2.3` fit)*
  - **Photosphere** at 3,350 K. For uniform blackbody emission,
    `R = a sqrt(F / (σ T⁴))` gives 218,949 km (0.315 R☉) and a diameter
    of `2 asin(R/a) = 1.582°` from N31 at its semimajor axis.
    The [IAU nominal solar constants](https://www.astronomy.ohio-state.edu/pogge.1/Ast2292/Docs/NominalConstants.pdf#page=1)
    supply the reference solar radius and irradiance. The optical model uses
    the project's RGB temperature approximation for the spectrum.
  - **Sunset** uses wavelength-dependent extinction along each visible ray.
    Average linear transmittance over the full projected disk, counting
    hidden strips as zero. This preserves dimming as the star sets.
    Atmospheric refraction and limb darkening are omitted.

  | Body | Parent | `a` (M km / AU) | Stored `T` (d) | Corrected `T` (d) | Flux (`S⊕`) | Mass (kg) | Radius (km) |
  |:---|:---|---:|---:|---:|---:|---:|---:|
  | `KALDEN` | Star | `7.20` (`0.048`) | `3.85` | `6.61` | `4.85×` | `5.97e24` | `6,104.8` |
  | `PLANET_6` | Star | `11.40` (`0.076`) | `7.68` | `13.18` | `1.94×` | `5.97e24` | `6,104.8` |
  | `PLANET_7` | Star | `13.50` (`0.090`) | `9.89` | `16.98` | `1.38×` | `5.97e24` | `6,104.8` |
  | **`N31`** | Star | **`15.86` (`0.106`)** | `12.60` | **`21.62`** | **`1.00×`** | `5.97e24` | `6,300.0` |
  | `ASHIR` | N31 | `0.0300` *(36,752 km start)* | `0.5985` | `0.5985` | `1.00×` | `7.90e22` | `1,803.1` |
  | `TELIOS` | N31 | `0.0744` *(78,044 km start)* | `2.3356` | `2.3356` | `1.00×` | `5.98e23` | `2,703.1` |
  | `ARGENTO` | Star | `21.90` (`0.146`) | `20.44` | `35.09` | `0.52×` | `8.30e23` | `3,303.1` |
  | `PLANET_8` | Star | `31.35` (`0.210`) | `35.01` | `60.09` | `0.26×` | `5.97e24` | `6,104.8` |
  | `PLANET_9` | Star | `36.60` (`0.245`) | `44.17` | `75.80` | `0.19×` | `5.97e24` | `6,104.8` |

  - **Spectrum & chromatic adaptation:** A `3,350 K` Planck blackbody has
    `440/550/680 nm = {0.433, 1.000, 1.542}` (`R/B = 3.56×`, CIE 1931 linear
    sRGB `(1.000, 0.551, 0.227)`, Gamma `(1.000, 0.763, 0.510)`). Integrated
    against CIE photopic `V(λ)`, its bolometric luminous efficacy is
    **`32.2 lm/W`** (`~43,900 lux` at `1,361 W/m²`) vs Earth's `5,772 K` G2V Sun
    at **`92.1 lm/W`** (`~125,300 lux`) — **`0.35×` (`−1.51 stops`)** dimmer to
    human eyes (real M-dwarf TiO/H₂O bands shift this slightly further to
    `~−1.5` to `−2 stops`). Compare to Earth's G2V curve
    (`{0.976, 1.000, 0.836}`) and the earlier `v5`
    late-G bake (`{0.88, 1.00, 1.06}`, backed up in
    `backups/rad0502-pre-m32v-lut/`). Because human eyes chromatically adapt
    (white-balance) to the dominant illuminant—a `3,350 K` halogen bulb reads
    warm golden-white in person, while looking strongly orange on a `6,500 K`
    D65 monitor—`[NorenStar]` exposes `StarSpectrumStrength` (`0..1`),
    `StarTemperatureK`, and `ChromaticAdaptation` (`0.75` default, applied
    uniformly across daylit worlds including airless Ashir) for live
    perceptual tuning. Because stock sunlight and planet materials are already
    warm (`Directional light _DAY` live `(1.000, 0.857, 0.627)`, `level1`
    `(1.000, 0.897, 0.625)`; N31/Telios `_LocalStarColor` `(1.000, 0.831, 0.654)`;
    Ashir `(1.000, 0.906, 0.807)`), `NorenStar.ApplyStarTint`, `BrunetonOrbit`,
    and `PlanetLighting` linearly blend toward `BlackbodyGamma` rather than
    multiplying, keeping ship, terrain, and `SolarOptics` flare locked 1:1 at
    `StarSpectrumStrength = 1`.
  - **Cockpit metering isolation:** `GraderPostfix` only meters main desktop
    HDR frames (`_desktop == null || __state.original != null`), preventing
    secondary `bpr` cameras such as `Camera Belly Cockpit` (`256×256`) from
    driving exposure up to `MaxGain` in cockpit view.
  - **Future bodies:** Per-body Bruneton profiles (e.g., Telios in Milestone 6)
    should share `NOREN_STAR`'s spectrum rather than assuming Earth's G2V curve.
  - **M3.2V `N31` LUT bake stats (Saharan mineral dust):** `sunlight = {0.433, 1.00, 1.542}` baked
    directly into the 4-order solve with exact Bohren–Huffman dust parameters
    below (`H_dust = 3.5 km`, `τ₅₅₀ = 0.09`, `g = 0.7397`).
    `tr zenith = [0.8613, 0.7969, 0.7021]`, `tr horiz = [0.0012, 0.0001, 0.0]`,
    `sc max = [1.9609, 1.3652, 0.7607, 1.0977]`, `0` NaN/Inf. `N31Sky.bin`: noon
    `(1.000, 0.746, 0.438)` (raw `[0.1790, 0.1335, 0.0784]`), low sun
    `(1.000, 0.602, 0.313)`. *(Note: `ReflectedColour.Profile` should be
    re-measured after finalizing chromatic adaptation.)*
- **Reference body:** N31 (`NVA-31`) is an Earth-scale desert world (~12,700 km
  diameter) whose Flight of Nova atmospheric density profile is modeled on
  Earth (breathable N₂/O₂ analog, ~78% N₂ / ~21% O₂, ~1% Ar/trace gases).
- **Model:** Precomputed Eric Bruneton (2017) atmospheric scattering tables
  (`Bruneton/N31.bin` and `Bruneton/N31Sky.bin`) computed through scattering
  order 4 at three reference wavelengths (440, 550, 680 nm):
  - Model radius `R = 6360 km`, top of atmosphere `T = 6460 km` (100 km shell),
    scaled uniformly to the rendered planet radius.
  - Rayleigh scale height `8.0 km`; ozone absorption profile (300 DU,
    centered at 25 km, 15 km half-width).
  - **Coupled mineral-dust aerosol layer (exact Bohren–Huffman Lorenz–Mie):**
    `H = 3.5 km`, vertical `τ₅₅₀ = 0.09`, integrated with
    `tools/mie_phase.py n31` over a modified-gamma Saharan mineral dust
    distribution (`r_eff = 1.5 µm`, `v_eff = 0.4`, `r ∈ [0.06, 14.0] µm`,
    `dr = 0.04 µm`, Dubovik et al. 2002 / Di Biagio et al. 2019):
    - `R (680 nm, m = 1.52 + 0.0010i)`: `Cext = 2.9048`, `ω₀ = 0.9717`, `g = 0.7056`
    - `G (550 nm, m = 1.52 + 0.0025i)`: `Cext = 2.8065`, `ω₀ = 0.9260`, `g = 0.7397`
    - `B (440 nm, m = 1.52 + 0.0050i)`: `Cext = 2.7377`, `ω₀ = 0.8471`, `g = 0.7758`
    - Coarse-mode Ångström exponent `(440–680 nm) = -0.1361`, flux-weighted
      scalar asymmetry `g = 0.7397` for multiple scattering, and warm desert
      Lambertian ground albedo `(0.16, 0.21, 0.26)` (`B, G, R`).
  - Dust extinction and multiple scattering are baked directly into `tr.rgb`,
    `s`, and `N31Sky.bin`—no separate `exp(-tr.a)` extinction or post-hoc
    horizon cyan/sand/terrain-chroma tint hacks remain in `Bloom.hlsl`'s
    unified path. `aerosols(s)` uses the exact spectral Mie extrapolation
    factor `(1, 0.396235, 0.144028)`.
  - Both dust tables average single scattering over Noren's uniformly bright
    1.582° disk at the reference distance. `tools/mie_phase.py` uses 16
    equal-solid-angle rings and 32 azimuths per half-ring, then normalizes
    the linearly interpolated table over the sphere. The phase average assumes
    the full disk even when the separate horizon visibility term fades.
    Regenerate with `python3 tools/mie_phase.py n31` and `python3 tools/mie_phase.py telios`.
  - Local terrain shadows are approximated in the unified camera passes.
    For rays that hit the ground sphere or closer geometry, cap the Mie
    forward peak at the phase value 20° from Noren. The broad dust haze
    and molecular scattering remain visible. This uses the existing depth
    result and one phase lookup. It can understate sunlit haze in front of
    a distant ridge. The cap fades out from 100 to 145 km altitude.
    Run the native test with `RADIANCE_MIE_ONLY=1` for N31 and also set
    `RADIANCE_TELIOS_ONLY=1` for Telios.
  - **Phase LUT (`Bruneton/N31Mie.bin`):** `256 × 4` float32 `(R, G, B, 0)`
    parameterized uniformly in `u = sin(θ/2)`, normalized to unit integral per
    channel, bound to `t8` (`atmoNight.z = 1`). Above `120°`, coherent spherical
    rainbow/glory peaks are suppressed smoothly (`15°` Hermite blend) into a
    gentle `1.35×` rough-grain backscatter rise (Pollack & Cuzzi 1980; Volten
    et al. 2001), giving `P(0°) = 11.916 / 18.652 / 30.739`, `P(180°) = 0.0120 /
    0.0094 / 0.0082`, and pre-disk `g = 0.7554 / 0.7851 / 0.8101` (`R/G/B`).
    *Approximations:* multiple scattering in `N31.bin` retains scalar HG
    `g = 0.7397` while single scattering uses the disk-averaged `0°–120°` Lorenz–Mie
    curve plus the irregular-dust backscatter tail. In unified `Mid`, paths
    under `50 m` exit early and fade smoothly to `150 m` (`smoothstep(0.05,
    0.15, distance)`) so `FP16` `inscatter(r) − tr · inscatter(endR)` residuals
    across `100–300 m` LUT slices are not amplified by the forward Mie peak and
    high exposure gain onto foreground hulls or cockpits.
- **Reddening along the night limb:** On deep-night orbital views, Rayleigh +
  dust extinction removes blue and green far faster than red (`λ⁻⁴`), turning
  bright stars and the Milky Way directly behind the limb dark red. Keeping the
  shared scene exposure ceiling at `1×` (`MaxGain = 1`, `DarkSkyBoostStops = 0`)
  prevents artificial starfield amplification from turning this physical
  extinction into an exaggerated red band.

### Telios (`TOS`) Thin CO₂/Dust Atmosphere (Milestone 6)

- **Folded-in `TeliosAtmoFix` flight/atmosphere model (`TeliosFix.cs`):**
  Telios's gameplay atmosphere matches the `TeliosAtmoFix` rebalance (`atmo_airDensity_Divisor = 60`
  → `ρ₀ = 1.196 / 60 = 0.01993 kg/m³`, Mars-like; `atmo_airDensity_PowDivisor = 60,000`
  → scale height `H = 60,000 / |ln(0.00055)| = 7,994 m ≈ 8.0 km`; `flightMode_Space_AltitudeThreshold = 65,593 m`;
  `MEREEK` station moved from `75 km` to `150 km`, `MER-75 → MER-150`, `v = 3,740.1 m/s`).
  Standalone `TeliosAtmoFix.dll` is replaced by `[Telios] EnableAtmosphereAndMereekFix = true`.
- **Precomputed LUT (`Bruneton/Telios.bin` + `TeliosSky.bin` + `TeliosMie.bin`):**
  - Model radius `R = 2,703.1 km`, top `T = 2,803.1 km` (`100 km` shell covering `65.6 km` space threshold).
  - CO₂ Rayleigh scattering: `H_ray = 8.0 km`, `β_R = 0.0252 × β_R(Earth)` (`(1/60)` density × `1.51` CO₂ cross-section/mass ratio). Zero O₂/O₃ ozone.
  - **Why grey dust on Telios (0.52.15).** The two diffuse textures in
    `SolidPlanetMat_010_TELIOS` have a slight green-grey cast. The previous
    ground model assumed RGB `(0.28, 0.25, 0.18)`, with substantially more red
    than blue. In particular, orange light on the terrain at T99 already
    includes Noren's spectrum, atmospheric scattering and display adaptation.
    Using that apparent colour as ground reflectance would count the lighting twice.
  - **Ground estimate.** In the local game's `sharedassets1.assets`, follow
    `_TexBiome1DiffSpec` and `_TexBiome2DiffSpec` on that material. Decode the
    RGB channels of each 2048² base level from sRGB to linear before averaging
    all texels. Exclude the specular alpha channel.

    | Diffuse texture | Mean linear R | G | B |
    | --- | ---: | ---: | ---: |
    | `TOS_tex_2048_002_seamless` | 0.1306 | 0.1628 | 0.1459 |
    | `TOS_tex_2048_001_seamless` | 0.1172 | 0.1413 | 0.1241 |

    Equal weighting gives the Lambertian boundary RGB `(0.124, 0.152, 0.135)`.
    Biome coverage and material shading vary, so this is an estimate for
    atmospheric multiple scattering only. The terrain textures, planetshine
    calibration and whole-body Bond albedo remain unchanged.
  - **Airborne grains.** Surface colour alone cannot identify the mineralogy
    of suspended dust. We assume that local fines resemble the muted surface
    and use a weakly wavelength-dependent silicate analogue. [Di Biagio et al.
    (2019)](https://acp.copernicus.org/articles/19/15503/2019/) measured real
    refractive indices around 1.48–1.55 and found visible absorption varied
    with iron oxide content in terrestrial mineral dust. These measurements
    motivate the range. The three absorption values below are modelling choices
    for Telios. They reduce the old blue-to-red absorption-index ratio from
    8.33 to 1.25, preserving some extra blue absorption.
  - **Reproduction.** Run `python3 tools/mie_phase.py telios` then
    `bash Bruneton/generate.sh telios`. Keep the Mars-inspired modified-gamma
    size distribution (`r_eff = 1.5 µm`, `v_eff = 0.3`, radii 0.06–8 µm
    in 0.08 µm steps), dust scale height 6 km and vertical τ₅₅₀ = 0.045.
    This keeps the dust column at 550 nm fixed while changing spectral absorption.

    | Band | Complex index | Relative extinction at fixed number density (550 nm = 1) | Single-scattering albedo | Spherical g |
    | --- | --- | ---: | ---: | ---: |
    | 680 nm | 1.52 + 0.0020i | 1.0457 | 0.9453 | 0.7118 |
    | 550 nm | 1.52 + 0.0022i | 1.0000 | 0.9317 | 0.7415 |
    | 440 nm | 1.52 + 0.0025i | 0.9693 | 0.9092 | 0.7663 |

    The four-order bake approximates extinction with the 440–680 nm Ångström
    exponent −0.1741 and uses the green-band scalar `g = 0.7415`. The Mie
    reconstruction factors are `(1, 0.406517, 0.156297)` in RGB, computed as
    `(λ/680)^(4 − Ångström) × ω₀(λ)/ω₀(680)`. Single scattering uses the
    disk-averaged phase and rough-grain backscatter treatment described above.
    The 256-sample table gives RGB phase values of `(11.601, 17.726, 27.718)`
    at 0° and `(0.0112, 0.0093, 0.0074)` at 180° in inverse steradians.
  - **What changed in the bake.** With the same 3,350 K star, ground-level
    diffuse sky irradiance at noon shifts from RGB `(1, 0.572, 0.209)` to
    `(1, 0.635, 0.271)` normalized to red. At zero solar elevation the blue
    channel increases by about 30% while red changes by less than 1%
    (mean of columns 31 and 32, row 0 of `TeliosSky.bin`). These are linear
    hemisphere-integrated values before grading. A warm sunset remains
    plausible under Noren. Zenith transmittance is `(0.9531, 0.9531, 0.9512)`
    and grazing transmittance is `(0.2808, 0.2832, 0.2708)`.
  - **No airglow** (`AirglowScale = 0`); **pressure-scaled night scatter** (`NightScatterScale = 0.025`); **no clouds** (`HasClouds = false`); **`TeliosGlobeSpecular = 0`** (removes unclamped back-side Phong glare from `SolidPlanetGamma_III`).
- **Key multi-world runtime findings:**
  - On N31 the same filtered direct light and sky probe feed both terrain cameras at twilight from 0.52.19. The Far pass skips the corresponding surface attenuation and retains scattering through the air between the observer and the terrain. N31 keeps its original sky fill strength. This approximates nearby terrain using the observer’s lighting and can miss variations in shadow between distant slopes.
  - Telios uses linear sky irradiance. The normal daytime probe scale stays at zero. In 0.52.14, local twilight uses the same filtered Unity light and sky probe across the 1,500 m camera boundary. Previously Far could receive direct light through the broad eclipse ramp while Mid saw a fully hidden disk. The Far atmosphere pass now skips duplicate surface lighting in proportion to the shared contribution, retaining view extinction and in-scattering.
  - From 0.52.20 both worlds share the local light throughout daylight. Two adjacent patches at the 1.5 km camera boundary see nearly the same incident sunlight and diffuse sky. Fading the shared light as the sun rose applied a second, wavelength-dependent attenuation to distant terrain. Both cameras still account for the air along the viewing path. At full terrain opacity the shared weight stays at one below 5 km and fades to zero by 15 km. Only the extra Telios sky fill fades between solar elevation sines 0.04 and 0.14. Widely separated peaks can have different physical horizons.
  - The atmosphere tables use a smooth reference sphere. A ray just below its tangent can still pass above a valley. Where the Far depth buffer contains no surface, both worlds extend grazing sky radiance and transmission into that gap. The approximation fades out over roughly 1.4° to 2.9° below the tangent near the surface and between 45 and 65 km altitude. Geometry depth, stellar disk occultation and foreground Mie limits still use the original ray.
  - At T13, −9.36° solar elevation and fixed 1× exposure, the same distant slopes changed from bright patches to dim relief. The cockpit comparison retained lit instruments and pad lights. See [test procedure](LIVE.md#telios-twilight-comparison).
  - Hiding `planetForge_sky` (`SgtSkyModel`, `Space Graphics Toolkit/Sky`) on local Bruneton worlds removes Telios's stock olive-green, camera-flipping sky dome completely.
  - Widening the transparent globe-shell snap in `Bloom.hlsl` from `smoothstep(0.25, 1.0, abs(above - offset))` to `smoothstep(1.0, 3.5, abs(above - offset))` covers `SolidPlanet_FullScale`'s displaced `11.42 km` Z-buffer edge on Telios (`globeOffsetKm = 10.97`), eliminating the floating dark-gap shell at `150 km` orbit.
  - Re-measured un-adapted M3.2V `TeliosGround = (1.000, 0.718, 0.429)` (inverted from `SgtSky`-hidden `wb = 0.5` sunlit terrain `[1.000, 0.801, 0.619]`), replacing the old G2V `(1.000, 0.928, 0.709)` that caused cyan-blue belly bounce under `wb = 0.5`.

## 2. Stratified Night Airglow (N31)

- **Physical origin:** Faint upper-atmospheric chemiluminescence driven by
  daytime solar photodissociation and nighttime recombination. Seen along an
  orbital grazing sightline, the long chord through a thin emitting shell gives
  strong limb brightening (van Rhijn enhancement: ~40–55× brighter at tangent
  than at ground zenith).
- **Composition justification (Earth-analog N₂/O₂ desert world):**
  Because N31 has an O₂/N₂ atmosphere orbiting a warm star (`NOREN_STAR`,
  `_LocalStarColor ≈ (1.0, 0.83, 0.65)`), its visible nightglow is stratified
  by species altitude rather than a single uniform green band:
  1. **Lower amber-gold ribbon (~74 km, σ = 2.4 km):** Meteoric sodium D-lines
     (`Na`, 589 nm) plus weakened hydroxyl (`OH`) Meinel bands. Fast
     micrometeoroid infall at `0.106 AU` and subdued desert mesospheric water
     vapor favor a narrower, crisper amber ribbon (`0.34`) tucked cleanly below
     the green layer.
  2. **Middle sage/yellow-green band (~84 km, σ = 3.9 km):** Atomic oxygen
     `OI` 557.7 nm green line from three-body oxygen recombination (Barth
     mechanism), sustained by M-dwarf FUV/Ly-α photolysis (`0.68`).
  3. **Upper rose/crimson veil (~92.5 km, σ = 4.6 km):** Compacted
     representation of the EUV-driven `OI` 630.0 nm F-region line (brought
     inside N31's 100 km shell with a `5.5 km` upper taper so it reaches zero
     at `T = 6460 km`). Because active M3.2V EUV/XUV drives a denser daytime
     ionosphere that recombines over hours after sunset, its weight ramps
     smoothly from dusk (`0.56`) past midnight to dawn (`0.18`) along
     `cross(star, +Y)` (Unity's left-handed sunset direction).
- **Implementation (`nightAirglow` in `Shaders/Bloom.hlsl`):**
  - Closed-form logistic-CDF shell integral with smooth tangent secant cap
    (matches a 32-tap radial reference to within ~1–4% at ground zenith, low
    elevation, and orbital tangent, with zero loops or branches).
  - Evaluated only on `!mid` night pixels using solar zenith angle at the
    shell closest point (`1 - smoothstep(-0.16, 0.04, mu)`), so daytime and
    twilight limbs remain untouched.
  - Attenuated by path transmittance `tr` when viewed from below the emitting
    layer (`r < 6428 km`), keeping ground-to-orbit transitions continuous.
  - Ground zenith radiance stays below `1/255` at `gain = 1`, preserving star
    visibility from the surface.
  - **Lower-atmosphere night ambient scattering:** Because the night terrain
    carries a faint ambient floor (`DistantNightSideScale`) while direct solar
    in-scattering is zero, extinction (`tr * dustT`) along grazing limb rays
    otherwise leaves a dark gap between the faintly lit desert edge and the
    ~74–90 km airglow shell. Adding a weak `(1 - tr)` single-scatter term
    weighted by the dust fraction (`lerp((0.56,0.64,0.78), (0.95,0.62,0.36),
    dustFrac * 0.75) * 9.5e-6 * ambNight`) bridges the lower limb softly into
    the airglow without brightening the sky zenith (`< 1/255` overhead) or
    touching daylight/twilight. *Approximation:* fixed scale calibrated to
    N31's `DistantNightSideScale = 0.008`; wiring it directly to the active
    body's live ambient ratio is left for Milestones 6–7.
- *Approximation:* peak heights are compressed into the 68–100 km optical shell,
  species relative weights (`0.34 / 0.68 / 0.18–0.56`, overall `5.5e-8`) are
  visually calibrated at `gain = 1` (`StarIntensity = 200`), and the dusk/dawn
  asymmetry uses world `+Y` as N31's prograde north pole.

## 3. Regolith Opposition Surge (Ashir & Telios)

- **Physical origin:** Fine particulate regolith brightens sharply toward zero
  phase angle through two distinct mechanisms:
  1. **Shadow hiding (broad lobe, ~4–5° HWHM):** At small phase angles,
     observers see into the sunlit sides of grain cavities, hiding cast
     micro-shadows.
  2. **Coherent backscatter (narrow peak, ~0.65–1.1° HWHM):** Constructive
     interference between time-reversed multiple-scattering paths in fine
     porous grains.
- **Analogue profiles (`Opposition.cs` / `regolith()` in `Shaders/Bloom.hlsl`):**
  - **Ashir (airless Moon analogue):** Stronger shadow hiding (`0.36`, 4.0°) and
    coherent backscatter (`0.33`, 0.65°), stronger Lommel–Seeliger center-to-limb
    flattening (`0.65`), zero stock specular spot, `0.62×` linear diffuse
    reflectance scale. Measured 80-radius rise of `+50.2%` at 0° (`1.46×` vs
    10°). This phase interval differs from a 4° to 0° comparison.
  - **Telios (thin-atmosphere Mars analogue):** Softer opposition lobes (`0.17`,
    5.0° and `0.08`, 1.1°), gentler Lommel–Seeliger factor (`0.35`) and zero stock
    globe specular by default with the Telios Bruneton profile. Measured `+20.5%` at 80 radii (`+13.8%` at 15 radii) with smooth
    center-to-limb darkening and zero clipping.
  - **Known limitation (broad phase slope):** Beyond `15°–30°`, both bodies rely
    on the stock Lambertian falloff plus Lommel–Seeliger without a broader
    backscattering single-particle phase function `P(g)`, leaving `30°` and `90°`
    flatter than disk-integrated lunar/Martian curves (`Ashir 90°` ≈ `0.35×` of
    `10°` vs Moon `~0.10–0.15×`). Kept as-is until Telios receives its thin
    atmosphere (Milestone 6).
  - Applied per pixel on sunlit surfaces only (`mu0 > 0`) with a smooth phase
    taper (`15°–30°`), leaving shadowed hemispheres untouched.

## 4. Shared Scene Exposure & Highlight Handling

- **Pre-exposure:** The scene shares one exposure gain (`_renderScale`) applied
  upstream of the grading LUT so HDR highlights survive atmospheric
  attenuation and bloom before tone mapping.
- **1× ceiling (`MaxGain = 1`, `DarkSkyBoostStops = 0`):** Because Flight of
  Nova's authored assets are LDR and exposed for daylight, boosting gain above
  `1×` amplifies quantization, lifts night skybox/cloud artifacts, and
  exaggerates reddened-starfield bands. Stars share the same exposure ceiling as
  planets, terrain, and spacecraft.
- **Physical skybox-to-daylight dynamic range (`SkyboxContrastExponent = 3`):**
  Real sunlit white diffuse surfaces (`~31,831 cd/m²` at `100,000 lux`) and
  thin Martian zenith sky (`~10–100 cd/m²`) outshine the Milky Way
  (`~0.0003–0.002 cd/m²`) by `~10⁴–10⁷×` (`13–23 stops`). Because `Skybox2_10`
  is authored at `~0.25` sRGB so it is visible at `gain = 1`, scaling its
  `_Exposure` linearly by `_renderScale` leaves the Milky Way at only `~1:800`
  of `StarIntensity = 200` (and roughly `1:1–1:5` of Telios's thin zenith haze
  when pitched up at `scale ≈ 0.10`). Applying `pow(skyScale, 3.0)` leaves
  night-adapted space (`scale = 1.0`) unchanged (`1.0×`), smoothly fades stars
  through twilight (`scale = 0.5 → 0.125×`), drops Telios zenith skybox leakage
  to `~0.001×` (`< 0.1 / 255`), and reaches `10⁻⁶` (`~20 stops`) in broad
  daylight (`scale = 0.01`). *Approximation:* a smooth compression curve
  bridging LDR-authored night assets and real daytime dynamic range; tune live
  with `live.py skyexp <1..6>`.
- **Daylight metering:** Caps the influence of small specular/hull highlights
  relative to the 70th–90th percentile surround band (`AdaptiveMeter.cs`),
  fading out above 12–45 model km and at low sun.

## 5. Planetshine & Atmospheric Ambient

- **Distant body night sides (`PlanetLighting.cs`):** In
  `ProceduralPlanets/SolidPlanetGamma` and `SolidPlanetGamma_III`,
  `_LocalStarAmbientIntensity` is added inside the `_LocalStarIntensity`
  product. Keeping it as a dimensionless ratio (`baseline * fraction +
  shineRatio`) prevents quadratic exposure growth on dark hemispheres (fixing
  crescent moons rendering as bright full disks at high night exposure).
- **Planetshine (`SceneModel.cs`):** Integrates reflected starlight across
  each visible body's sunlit cap and projects it into SH L2 (`ambientProbe`).
  Atmospheric sky fill on unified local N31 comes from `N31Sky.bin` irradiance
  independently of planetshine so each component can be isolated and verified.
  - **Per-body Bond albedos:** N31 `0.30` (Earth-like), Ashir `0.12` (lunar
    regolith), Telios `0.25` (Martian dust/rock); other bodies fall back to
    `Planetshine.Albedo`.
  - **Local ground bounce.** As observer distance approaches the reference
    radius, the visible ground fills 2π steradians. At or below that radius
    we use the local tangent plane with a single radial surface normal.
    Its Lambertian radiance is `albedo × stellar irradiance × max(0, sun · up) / π`.
    This keeps the existing diffuse probe continuous through low valleys
    without adding a second ground light. The model averages over the local
    terrain and cannot resolve individual slopes, landing pads or shadows.
  - **No self-occlusion:** Horizon culling (`GroundOcclusion`) applies only to
    bodies other than `GroundBodyIndex`. Previously, N31 culled 90% of its own
    planetshine at 760 km orbit (producing zero measurable change on the menu
    station).
  - **No self-shine on terrain:** `ShineRatio()` excludes the active body's own
    irradiance so N31 never lights its own surface.
  - **Fake `_ColorTwilight` & unclamped Phong `_ColorSpecular` removal:**
    Disassembly of `SolidPlanetGamma_III` (`resources.assets` path_id `383`)
    revealed two unphysical glow terms painted directly onto N31's night side:
    1. `pow(1 - (N·L)², 80) * 0.1 * _ColorTwilight` inside the
       `_LocalStarIntensity` product (up to `~3×` over-white orange at
       `N·L = -0.10`, and present even on airless Ashir). Zeroed on N31
       (`DesktopHdr.cs` + `PlanetLighting.cs`) and Ashir (`Opposition.cs` +
       `PlanetLighting.cs`).
    2. **Unclamped Phong specular** (`pow(saturate(dot(reflect(-L, N), V)),
       _SpecularPowerSurface)`) computed **without** checking `N·L > 0` and
       applied twice (`r0` albedo and `r1` lighting). Looking from the night
       side toward the horizon when the Sun is `10°–40°` below the limb,
       `dot(reflect(-L, N), V) ≈ 1.0`, blasting `~[225, 192, 128]` yellow-orange
       glare right onto the dark desert beneath dark night airglow (even at
       `N31GlobeSpecular = 0.18`). Defaulting `N31GlobeSpecular = 0` for dry
       desert N31 eliminates this glare completely (`[212, 172, 108] →
       [25, 16, 10]` at `sunset + 24°`).
    Likewise, removing the `30–145 km` `local` cutoff from `Bloom.hlsl`'s night
    preservation term ensures `DistantNightSideScale`, terrain planetshine, and
    future night-side outpost lights are not multiplied straight to `0` above
    145 km (view-path transmittance `tr * dustT` still attenuates them).
    On unified N31, `PlanetLighting.cs` also applies `DistantNightSideScale`
    uniformly across all altitudes instead of ramping `125×` brighter below
    `145 km` (`1.0` at `≤ 30 km` vs `0.008` in orbit, which previously caused
    `peak = 3.07` blazing desert at `~93 km` dropping to `0.026` by `195 km`).
  - **Preventing `_LocalStarAmbientIntensity` compounding (`PlanetLighting.cs`):**
    Writing scaled values into shared material assets (`m.SetFloat`) when a
    `MaterialPropertyBlock` already covers the renderer caused cloned/reloaded
    materials (e.g., Menu → Flight) to re-capture `0.00064` (`0.08 × 0.008`) as
    the new "stock" baseline and multiply by `DistantNightSideScale` a second
    time (crushing flight night sides from ~`25/255` to `1/255`). Shared assets
    are now left untouched when `viaBlock` is true, and ambient baselines are
    cached by `(bodyIndex, normalizedMaterialName, property)`.
  - **Body-to-body light (0.50.0).** `BodyShine.cs` uses true relative positions
    in receiver radii. Each neighbour contributes a single Lambertian bounce
    relative to direct sunlight. For Bond albedo A, source radius R, distance
    d from the surface point, and star–source–receiver angle α, the ratio is
    `(2A/3) × [sin α + (π−α) cos α]/π × (R/d)² × max(0, n·L)`.
    Phase uses the receiver centre. Distance and incidence use the surface
    point. The model assumes parallel sunlight, a small apparent source and
    no eclipse of the reflector. Daytime game tints are normalized by luminance.
  - **N31 colour.** The shipping profile is a frozen analytical estimate
    from the 3350 K tables. The corrected offline calculation awaits a
    matched capture comparison. The earlier 0.50.2 measurements below
    include the desktop grade and serve as historical references.
    To measure again, use a clean N31 view at 2560×1440 with the disk centred
    and 334 pixels in radius. Hold render scale at 0.004 and set `bounce off`.
    Use `goto N31 0 noon 14100 0 -90` for `full.png`. Repeat at longitude
    offsets ±45°, ±90° and ±125° from noon for `p45a/b.png`, `east.png`,
    `west.png` and `p125a/b.png`. Restore `bounce all` when finished.
    Run `python3 tools/n31_colour.py CAPTURE_DIRECTORY` with NumPy and Pillow.
    It averages linearized sRGB by solid angle, converts to the game's gamma
    space and normalizes luminance. Re-measured with the `v5` mineral-dust and
    warm `NOREN_STAR` LUT (`scale = 0.003931`, ship at `1,000 km` orbit):
    full-disk RGB ratios were `1.316/0.919/0.872` at noon and
    `1.126/0.951/1.112` at 125° (previously `1.247/0.933/0.933` and
    `0.972/0.982/1.263` on the Earth G2V LUT). Low-altitude surface hues in
    `ReflectedColour.BodyGround` replace the game's inert `vb` placeholder
    (`(1.000, 0.66, 0.23)` on all three bodies): `N31 = (1.000, 0.702, 0.493)`,
    `ASH = (1.000, 0.804, 0.557)`, `TOS = (1.000, 0.718, 0.429)`. Hull lighting
    samples five annuli at each phase. Other worlds use the integrated disk.
    Colour blends from `N31Ground` over the first 100 km. Beyond 125° the last
    profile hue is held while the Lambert phase function continues to zero.
  - **Terrain and globes.** Local materials receive a scalar at the point below
    the observer. On opaque orbital N31, both moon globes and depth-matched
    Ashir tiles, the shader replaces this contribution with directional RGB
    using the material ambient as a texture reference. This requires a nonzero
    ambient floor. On full-scale Ashir the RGB correction fades to the local
    scalar at grazing incidence where the silhouette depth is uncertain.
    At the solar terminator, Ashir limits the reflected term using a nearby
    night-side sample projected into the same eye and checked
    against scene depth. This avoids amplifying partly sunlit relief while
    keeping the shadow side illuminated up to the boundary. If the sample
    misses the globe, the shader uses the conservative fade used on N31 and
    Telios (solar cosines −0.105 to −0.02).
    The active Ashir terrain reported zero ambient in the first live sweep,
    so its RGB replacement remained inactive even with valid tile depth.
    The synthetic tile test exercises the nonzero case only.
  - **Ashir night limb.** At 300 km above longitude −117° a bright edge
    persisted with bounce disabled and a pass-through shader. Turning off
    the entire regolith path removed it. The exact source draw remains
    unidentified. Within two radii of the centre the shader checks for
    red or blue outliers on the depth-matched unlit silhouette and replaces
    them with a sample 12 pixels inward at similar depth before bloom.
    This screen-space workaround still needs a stereo check.
- **N31 cloud lighting (`CloudLighting.cs`):** The stock cloud controller
  (`zl`) drives unlit alpha-blended sheets (`Cloud_alpha_blend_lod`) using the
  *vessel's* `hc.nighTimeDetected` flag, leaving clouds warm and sunlit on the
  night side in Survey (when the vessel is in daylight) and un-exposed at deep
  night. Overriding `_TintColor.rgb` (preserving alpha) from the *camera's*
  local solar elevation keeps daylight clouds untouched (`mu >= 0.20`) and dims
  deep-night clouds (`mu <= -0.10`) to a subtle cool tone.

## 6. Key References

- Eric Bruneton (2017), *Precomputed Atmospheric Scattering* —
  https://ebruneton.github.io/precomputed_atmospheric_scattering/
- Hapke, *Theory of Reflectance and Emittance Spectroscopy* / lunar photometry
  (NTRS 19990098019, Icarus 1998) and Mars photometry (NTRS 19920019768, Icarus
  2007) — see [ROADMAP.md](ROADMAP.md).
- Saharan mineral dust vertical profiles —
  https://acp.copernicus.org/articles/24/12161/2024/acp-24-12161-2024.html
- Saharan mineral dust optical properties — Dubovik et al. (2002), *J. Atmos.
  Sci.* 59, 590–608; Di Biagio et al. (2019), *Atmos. Chem. Phys.* 19,
  15503–15531.
- Martian mineral dust optical properties — Ockert-Bell et al. (1997), *J.
  Geophys. Res.* 102, 9039–9050; Tomasko et al. (1999), *J. Geophys. Res.*
  104, 8987–9007; Wolff et al. (2009), *J. Geophys. Res.* 114, E00D04.
- Bohren & Huffman (1983), *Absorption and Scattering of Light by Small
  Particles* (Lorenz–Mie solver implemented in `tools/mie_phase.py`).
- Pollack & Cuzzi (1980), *J. Atmos. Sci.* 37, 868–881; Volten et al. (2001),
  *J. Geophys. Res.* 106, 17375–17401 (irregular mineral-dust backscatter
  suppression above `120°`).
- Earth nightglow layer stratification: Na D-lines (589 nm, ~90 km), OH
  Meinel bands (~85–87 km), OI green (557.7 nm, ~96 km), OI red (630 nm,
  ~200–300 km).

### Unresolved planets (0.52.3)

Desktop Far replaces Argento, Kalden and PL6–9 below 1.25 pixels in
equivalent projected radius. Their original solid globe regains direct
lighting through 3.25 pixels. The point uses a normalized separable Gaussian
with sigma in pixels of sqrt(0.55² + r²/4), a display filter rather than a
telescope or eye prescription. Far depth testing and the subsequent atmosphere
and camera passes still apply. The point layer is added in the game's
Gamma HDR target, so exact conservation applies to the linear kernel before
encoding, blending and grading.

For each linear RGB channel the incident irradiance at the observer relative
to Noren's reference irradiance is

    (2/3) ρ Φ(α) (15.8602 Gm / d_star)² (R / d_observer)²
    Φ(α) = (sin α + (π − α) cos α) / π

Here α is the star–planet–observer angle. This is Lambert reflection,
with geometric albedo 2ρ/3 for uniform diffuse reflectance ρ. The reference
is 1361 W/m² bolometric and the renderer sets the corresponding scene
intensity. Multiply by Noren's luminance-normalized spectral tint and divide
by the perspective pixel solid angle cos³(θ)/f². θ is the off-axis angle
and f is focal length in pixels. The calculation uses real positions for
distances and render proxies for placement. See the [disk photometry
definitions](https://iopscience.iop.org/article/10.3847/PSJ/ae2ec6).

Run `python3 tools/planet_reflectance.py` to reproduce the equal-weight
mean of the two diffuse biome maps, sampled every fourth texel and decoded
from sRGB. Argento gives (0.25333, 0.18655, 0.10389). Kalden and PL6–9
share the same material and give (0.22171, 0.10887, 0.04749). These are
surface colour estimates, not measurements of Bond or geometric albedo.
The model omits atmospheric and cloud contributions to the reflector,
specular glints, eclipses, thermal emission and real spectral reflectance.

### N31 and its moons as points (0.52.4)

Remote N31, Telios and Ashir use the same Lambert phase and distance
model. Use the existing estimated Bond albedos of 0.30, 0.25 and 0.12 as
grey diffuse reflectances. N31 uses the phase-dependent whole-disk colour
from ReflectedColour. The moons use their existing ground tint estimates
converted to linear light. Normalize each colour to preserve the adopted
brightness and account for the Noren spectrum already in the profile.

Angular disk overlap reduces the more distant source by the obscured area
fraction, approximating uniform brightness across that disk. Optical
footprints can overlap without any physical occultation. Sum their linear
RGB per pixel before encoding to the HDR camera target. The nearest
contributing depth represents that pixel for subsequent scene depth testing.
The active world's normal terrain and atmosphere remain in control.
