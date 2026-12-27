# Radiance 0.44.0 unified atmosphere

See the [Radiance roadmap](../ROADMAP.md) for planned lighting, lens flare and multi-planet work.

See [Live controls](../LIVE.md) for the desktop client and shader reload instructions.

Desktop D3D11, Gamma, Radiance HDR, N31 from the surface through orbit or visible as a distant mesh. Left Ctrl+B switches between the existing and Bruneton atmospheres in this session. Left Ctrl+F9 holds gain. Left Ctrl+F11 includes the rendered atmosphere in live-far and subsequent live captures. The comparison camera renders without the new pass. The game log records the blend weight, radius, camera height and draw submission. A standby notice means the replacement did not submit in that frame.

## Inspecting N31 in 0.43.2

With unified N31 active on desktop, Left Ctrl+H alternates between the composite without the scattering π factor and the normal composite. The first press removes π. Left Ctrl+Shift+G exits diagnostics. Exposure stays fixed throughout the comparison and the meter skips diagnostic frames. A manual hold set with Left Ctrl+F9 survives exiting diagnostics. Switching atmosphere modes or changing bodies also exits diagnostics.

Left Ctrl+G cycles through the following views in order. The ninth press returns to normal operation.

1. Input shows the game’s pre-lit scene entering the unified pass, with the legacy sky already hidden.
2. Transmittance shows the fraction of light reaching the camera through the air.
3. Direct factor shows the sunlight transmission and visible solar disk at the Far surface.
4. Sky factor shows the indirect irradiance multiplier at that surface.
5. Transmitted scene shows the surface after both factors and view extinction.
6. In-scattering shows the added atmospheric light.
7. Composite without π divides only the added atmospheric term by π before color correction.
8. Composite shows the normal result with exposure still held.

Views 2–4 use sRGB-encoded ratios independent of scene gain. Mid objects receive their lighting in Unity, so their Far factors appear black. Views 5 and 6 add in linear light before the warm terrain color correction. The final grade, foreground objects and HUD still apply. Left Ctrl+F11 records the selected view in scene.txt alongside live captures. Cases 61–69 compare a constant warm patch across a synthetic terminator at 760 km. The input and held composite are checked against their original values.

The [Bruneton reference](https://github.com/ebruneton/precomputed_atmospheric_scattering/tree/34f14e745cff948f4ca3157d1b62a445ffa7286f) generates transmittance and combined scattering at three wavelengths, through order four. Bash generate.sh uses a temporary checkout, exposing texture handles and switching to epoxy for headless EGL. Pass `n31` (default) or `telios` as the first argument, and an optional local reference checkout as the second to avoid downloading. Requires git, make, g++, EGL, libepoxy and an OpenGL 4.1 driver. The shipped tables need no OpenGL at runtime. Each `<Body>.bin` stores 256×64 transmittance then 256×128×32 combined scattering as little-endian RGBA half floats (`<Body>Sky.bin` stores 64×16 irradiance). See Bruneton-LICENSE.txt. Model radius 6360 km scaled to the rendered planet, 100 km atmosphere, Earth-like Rayleigh density and 300 DU ozone, **main-sequence M3.2V `NOREN_STAR` Planck spectrum `{0.433, 1.00, 1.542}` (`440/550/680 nm`, `3,350 K`, `0.01124 L☉`, `0.34 M☉` giving `1.00 S⊕` at N31's `0.10602 AU` orbit)** (previous `v5` late-G `{0.88, 1.00, 1.06}` tables are backed up in `backups/rad0502-pre-m32v-lut/`), coupled mineral-dust aerosol layer (`H = 3.5 km`, `τ₅₅₀ = 0.09`, Ångström `0.45`, `ω₀ = (0.86, 0.93, 0.97)`, `g = 0.72`), and warm desert ground albedo `(0.16, 0.21, 0.26)`. `dust.py` is no longer run by `generate.sh` because dust is baked directly into the 4-order solve (see [SCIENCE.md](../SCIENCE.md#1-atmospheric-scattering--transmittance-n31)).

### Adding another planet (Milestone 6 pipeline)

Per-world optical constants live in `cbuffer BodyAtmo : register(b2)` (`OrbitSetAtmo`) on each `Orbit` handle, so multiple worlds render simultaneously (e.g., N31 visible from Telios and vice versa) with zero shader duplication or `FrameFloats` ABI changes:

1. Add a `Profile` struct in `Bruneton/generate.cpp` (sharing `NOREN_STAR`'s M3.2V spectrum `{0.433, 1.00, 1.542}`), and run `bash Bruneton/generate.sh <name>`.
2. Add an `AtmosphereProfile` entry in `AtmosphereProfile.cs` (geometry, `MieG`, exact 3-band Mie extrapolation ratios, `AirglowScale`, `NightScatterScale`, `HasClouds`, `LinearSkyProbe`, `SkyFillScale`). If `.bin` files are missing, Radiance logs a warning once and leaves that world on its stock sky.
3. Add `<Name>.bin` and `<Name>Sky.bin` to `Radiance.csproj` (`CopyToOutputDirectory`).
4. Verify in-game from surface through orbit (`live.py status`, `live.py skyinfo`), and confirm no floating globe-shell gap or `Mid`/`Far` `ambientProbe` seam.

### Mineral dust

`generate.sh` runs `dust.py` with Python 3 after generating the original tables. To rebuild only the dust column run `python3 Bruneton/dust.py` from Radiance. Deploy `N31.bin` and the matching `RadianceBloom.dll` together. Restart to reload the table.

Transmittance alpha stores dimensionless optical depth from each sample to space. The chosen extinction at reference level is 0.011 per model km and density falls exponentially with a 3.5 km scale height. A vertical column has optical depth 0.0385. The shader subtracts the column beyond the visible endpoint, reversing ground rays to keep both samples in the sky domain. Above the model atmosphere it uses the same boundary samples regardless of camera distance.

For upward views the warm tint follows a continuous saturation curve in slant dust optical depth. The dust fraction of combined dust and green-channel air optical depth weakens the tint in thin air. A transition over one characteristic grazing angle (sqrt(2 × 3.5 / 6360) radians below horizontal) retains the prior descending terrain and orbital response. The tint weights are artistic. The density and transmission tables are unchanged.

[Aircraft profiles over the Sahara](https://acp.copernicus.org/articles/24/12161/2024/acp-24-12161-2024.html) provide a qualitative check on the altitude range. Dust mass is distinct from optical extinction. N31’s exponential profile is a game assumption. [Fixed-exposure comparison](../../live-results/dust047/comparison.jpg) shows the original on the left and the revised tint on the right at 6, 8, 12, 25 and 180 km.

Extinction follows Beer–Lambert transmission. The warm color is an approximation that redistributes existing scattered light, with less warmth behind long paths through upper air. Dust is not included in the multiple-scattering solve or the incident sunlight tables. The earlier low-altitude cyan and cloud corrections retain their own fades.

## Unified N31 experiment

With N31Orbit and ContinuousN31 enabled, UnifiedN31 defaults to true. Left Ctrl+Shift+B switches between the unified and 0.42.5 paths for the session and exits stock mode. Set UnifiedN31 = false in [Bruneton] to start with the baseline. Left Ctrl+B still toggles stock. Compare at fixed gain using Left Ctrl+F9. The frame log includes unified, radiusRatio and the effective rendering height.

The game keeps its original globe transform. The optical radius and center follow the native globe opacity between the flight and visual surfaces. Far depth samples matching the offset shell are treated as optical surface hits. This approximation can also catch objects within a kilometer of that shell. Local depth remains available outside the atmosphere. Scaled N31 uses the proxy radius and the same scattering shader. The unified program bypasses the baseline globe-depth approximation and altitude palette. Both programs share the same precomputed optical tables.

Far estimates a diffuse lighting change at the surface endpoint from transmitted sunlight and indirect irradiance. Mid and Near share a local sun filter and hemisphere approximation when Radiance owns the probe. Mid finite segments are composited before transparency inside the atmosphere. The shader factors out the exposed star multiplier, decodes the Gamma scene, combines linear transmitted radiance with in-scattering, and encodes for the existing HDR stack. The game supplies already-lit colors. A common light multiplier is approximate for material-specific lights, shadows, emission and reflections. Transparent objects without depth and external eclipse shadows remain limitations. The experiment does not replace the game's material shaders or change VR.

The native and managed DLLs must be deployed together. The native table upload now expects transmittance, scattering and sky irradiance in sequence. Warm Far surfaces use a luminance-preserving saturation correction weighted by blue scattering and extinction. This is an approximation for the pre-lit desert material. Cases 56–60 exercise transparent globe depth, a Telios-distance half disk and warm local and orbital surfaces. Cases 41–55 exercise the unified program including daylight, shadow, shell entry, remote planet, exposure, finite paths and foreground occlusion. In flight compare the launch pad, 12 km, globe activation, limb at 100–180 km and the disk from Telios. Verify the globe alignment and local ship lighting on ascent and descent.

## Baseline 0.42.5 and shared build instructions

ContinuousN31 defaults to true. The camera samples the same scattering table from inside the shell or from the top boundary outside. The shader computes finite segments by subtracting transmitted radiance at the depth endpoint. N31Sky.bin stores the matching 64 by 16 RGBA half-float indirect irradiance table. Direct sunlight uses the transmittance table. An approximate hemisphere contribution supplements the custom ambient probe for Far and Mid. The game still shades the terrain. The model blends between flight altitude and globe mesh altitude from 50 to 150 km to account for their radius offset. The model top is at 100 model km, which can differ from the HUD altitude.

The desktop Far pass hides both legacy sky meshes. Inside the shell, stock fog is suppressed through Mid. Each camera uses its own reversed depth before the next clear. Mid runs before transparent objects and skips clear depth. Near, VR and other planets' local lighting keep their original paths. Transparent surfaces without depth writes and custom terrain lighting are limitations. No external eclipse shadows in the tables.

For distant N31 the globe temporarily enters the opaque queue if needed. It writes depth. The scattering event runs before local transparent atmosphere draws so the Telios haze can composite over the distant disk. The local atmosphere still belongs to the game. Confirm timing and depth in flight.

Use Left Ctrl+B for the stock comparison. To keep the orbital replacement but restore the legacy 110–150 km handoff, set ContinuousN31 = false under [Bruneton] and restart. Look for inside=True during descent and proxy=True when viewing N31 from Telios. Test fixed exposure through 150–80 km, 35–20 km and runway approach, then repeat with automatic exposure. Check transparent windows, unlit terrain and the Sun near the horizon. Test Telios ascent from 8 through 30 km with N31 near the horizon.

To rebuild shaders run bash Shaders/build.sh compiler, run compile.exe in the shader directory with D3DCompiler, then bash Shaders/build.sh. Run test.exe next to the DLL, N31.bin and N31Sky.bin. Build Radiance with dotnet build -c Release --no-restore -p:SkipConfigSync=true. Preserve the license alongside the DLL.

When a different world is active, discovery selects N31's planetObject by body name and uses its visible mesh radius, center and current transform scale for scattering and depth. The active world's own sky is left alone. The native shell is retained for tiny disks below two pixels across. The remote pass shares the active scene's exposed star level and is an approximation where the two atmospheres overlap. The atmospheric notice identifies distant draws. Check proxy=True in LogOutput.log.

External HUD protection defaults to off. Leave it off to keep the external canvas and orbital lines on their original camera plane. Bright HUD elements can bloom.

The 0.41.3 desert profile uses a daylight color adjustment for N31. Warm terrain receives a small green and blue lift, with a separate high-albedo lift for pale areas. The blue response to molecular scattering increases toward grazing views and fades at dusk. These are artistic controls over the model output. They do not establish N31's actual gas composition. The GPU test writes a synthetic 512 by 512 RGBA half-float profile.bin with sand at (150,50), cloud at (256,50) and a horizon near (256,195) at model altitude 180 km.

In 0.41.4 the daylight limb fades from pale haze over desert to sky blue above it. The shader reduces the magenta cast where warm ground meets blue scattering. This adjustment tapers off at dusk and near the forward solar lobe. The GPU test includes warm ground along x=256 from y=100 through 194 and checks for a dip in green near the horizon and a blue gradient above it.

0.41.5 reduces daylight red slightly and compresses bright terrain at low local solar elevations before adding scattered light. The GPU test places the Sun about two degrees below the horizon at 180 km with black and bright backgrounds. In both rendering paths N31 now reaches the distant ambient fraction by 145 km by default. Set StarLight N31NightDimKm to zero to restore the general fade range.

0.41.6 reduces warm terrain saturation in deep shadow and on the distant sunlit disk. The correction preserves linear luminance before atmospheric light is added. The distance adjustment fades in between two and seven planetary radii from the center. GPU cases 11 through 13 cover high-gain shadow, remote desert and near-orbit daylight.

0.42.1 adjusts daytime aerial perspective using the blue channel of the path transmittance to estimate optical thickness. Short paths retain terrain color. Longer paths reduce transmitted red and increase diffuse blue scattering, approaching pale haze on the horizon. This artistic correction fades out between 12 and 85 model km. The Far pass continues sampling depth above the model top and blends distant terrain endpoints toward the sphere between 102 and 145 model km. Stock fog stays disabled during the continuous Far pass. Cases 22–26 test warm terrain at 3, 15 and 60 km and check adjacent samples around 100 and 120 model km. The flight HUD datum and mesh radius differ. Native terrain changes still require an ascent test.

0.42.2 computes finite segment transmittance toward the nearer space boundary to avoid underflow at grazing angles. Daytime terrain haze radiance decreases by up to 16 percent over nearer relief, tapering away toward thick haze. Cases 27 and 28 sweep a constant-distance wall across the geometric horizon at 1, 6 and 25 km. Case 29 compares illuminated and shadowed slopes from 5980 m. The visual contrast reference is [the Mojave and San Gabriel Mountains from about 20,000 ft](https://www.flickr.com/photos/38037974@N00/24095593024/).

0.42.3 smooths the full-scale globe depth transition. The stock globe activates at 25 km of game altitude with zero alpha. The continuous N31 Far pass measures the difference between flight and mesh height and eases in an analytical depth limit between 8 and 24 model km. The limit fades away between 29 and 44 km. A soft tangent and a modest reduction in whitening between 8 and 26 km soften the daylight band. Cases 30–33 compare center-column RGB with and without simulated globe depth at 25 km and verify the offset leaves the 6 km view unchanged. The sphere approximates mesh depth. Verify in flight through 10–25 km HUD altitude in both directions.

0.42.4 keeps the 0.42.3 depth treatment. Horizon whitening and brightness now decrease smoothly from 7 to 36 model km. A fraction of the daylight scattering correction persists on paths with intermediate optical thickness, fading to the original orbital response by 170 model km. Camera radius drives this fade even when the scattering lookup begins at the shell boundary. Cases 34–37 sample the daylight horizon and warm terrain at 37, 75, 115 and 180 model km.

0.42.5 replaces the saturated daylight whitening curve during ascent with a gradual optical-depth and elevation response. The extra high-altitude blue correction fades to zero at the geometric tangent to keep it out of the open sky. The 0.42.3 depth transition is unchanged. Cases 38–40 check horizon color separation at 15 model km and reject a second blue peak at 115 and 180 model km.
