# Radiance for Flight of Nova

Radiance is a lighting mod for *Flight of Nova*. It adds HDR rendering, automatic exposure and reflected light from nearby worlds. Bruneton atmospheric scattering shaders give N31 and Telios different skies, haze and sunsets.

| Stock | Radiance |
| :---: | :---: |
| [![A dark shuttle over N31's red canyons under brown clouds](docs/comparisons/n31-stock.jpg)](docs/comparisons/n31-stock.jpg) | [![The same shuttle lit by blue sky above the hazy canyons](docs/comparisons/n31-radiance.jpg)](docs/comparisons/n31-radiance.jpg) |

[Comparisons](#in-flight) · [Changes from the base game](#changes-from-the-base-game) · [Installation](#installation) · [Controls](#controls) · [Releases](https://github.com/owenmjames/Radiance/releases)

On Telios, Radiance changes the air density and moves MEREEK to 150 km by default. You can [keep the stock settings](#keeping-stock-settings) and use the new lighting.

## In flight

Stock graphics are on the left. Radiance is on the right. Each pair uses the same flight settings. Select an image for full resolution.

### Sunset at N158 on N31

Sunlight catches the haze between the ridges while the underside of the ship stays in shadow.

| Stock | Radiance |
| :---: | :---: |
| [![The towers at N158 against a bright blue horizon](docs/comparisons/sunset-stock.jpg)](docs/comparisons/sunset-stock.jpg) | [![Orange sunset beyond the towers and a shuttle hovering above the base](docs/comparisons/sunset-radiance.jpg)](docs/comparisons/sunset-radiance.jpg) |

### Climbing into orbit

Above N31, the bright strip along the horizon gives way to a gradual fade through blue into black.

| Stock | Radiance |
| :---: | :---: |
| [![A shuttle banking above a narrow cyan band around N31](docs/comparisons/orbit-stock.jpg)](docs/comparisons/orbit-stock.jpg) | [![A blue gradient above N31's clouds and reflected light on the banking shuttle](docs/comparisons/orbit-radiance.jpg)](docs/comparisons/orbit-radiance.jpg) |

Noren sets behind N31 in this orbital pass.

https://github.com/user-attachments/assets/9d4df0a6-0c66-4b5e-992b-397fc702e028

### Approaching a station

The bright light of N31 drowns out the faint stars in the sky, leaving the planet suspended in the inky blackness of space. Light from Noren reflected off the planet surface lights up the station and the spacecraft facing away from the Sun.

| Stock | Radiance |
| :---: | :---: |
| [![A shuttle alongside a station above orange terrain](docs/comparisons/station-stock.jpg)](docs/comparisons/station-stock.jpg) | [![Sunlight on the station truss and shuttle above N31's pale horizon](docs/comparisons/station-radiance.jpg)](docs/comparisons/station-radiance.jpg) |

The station blocks the glare as its trusses pass in front of Noren.

https://github.com/user-attachments/assets/b3fdb4ec-9f24-45d6-804c-098580ae7a3a

### Low flight on Telios

Dust in the thin atmosphere scatters sunlight around Noren. The ridges appear paler with distance.

| Stock | Radiance |
| :---: | :---: |
| [![A shuttle silhouetted against the green sky of Telios](docs/comparisons/telios-stock.jpg)](docs/comparisons/telios-stock.jpg) | [![Noren above layered grey ridges with warm light along the horizon](docs/comparisons/telios-radiance.jpg)](docs/comparisons/telios-radiance.jpg) |

### Looking back at N31 from Ashir

On Ashir, the crater rim meets black sky even in daylight. N31 and Telios are both visible above the horizon. Ashir's phantom atmosphere is gone.

| Stock | Radiance |
| :---: | :---: |
| [![A golden haze along Ashir's horizon below N31 and Telios](docs/comparisons/ashir-stock.jpg)](docs/comparisons/ashir-stock.jpg) | [![Grey craters against black sky with N31 and Telios above the shuttle](docs/comparisons/ashir-radiance.jpg)](docs/comparisons/ashir-radiance.jpg) |

### Night side of N31

In darkness, N31's upper atmosphere shows faint stratified airglow while planetshine from N31 lights the shadowed face of Ashir's crescent.

| Orbital airglow | Ashir over N31 |
| :---: | :---: |
| [![Stratified airglow along N31's night limb beneath the Milky Way](docs/images/n31-airglow.jpg)](docs/images/n31-airglow.jpg) | [![A shuttle over dark canyons with Ashir's N31-lit crescent below the Milky Way](docs/images/n31-night-crescent.jpg)](docs/images/n31-night-crescent.jpg) |

## Changes from the base game

The defaults below apply to a fresh install. The stock values come from Steam build `25295661`.

### Telios and MEREEK

- At zero altitude, Telios has one tenth of the stock air density. Density falls off more slowly with altitude. Above about 3.7 km, the new atmosphere is **denser** than stock at the same altitude.
- The game switches to space flight at 65.6 km above Telios, up from 14 km.
- MEREEK moves from a 75 km circular orbit to 150 km. Radiance updates the station's position, orbital speed and motion around Telios. The map and target markers now read `MER-150` instead of `MER-75`.

<details>
<summary>Telios atmosphere, instruments and effects</summary>

| Setting | Stock | Radiance |
| --- | ---: | ---: |
| Air density at zero altitude | 0.199 kg/m³ | 0.0199 kg/m³ |
| Density scale height | 1.33 km | 7.99 km |
| Density divisor | 6 | 60 |
| Density exponent divisor | 10,000 m | 60,000 m |
| Space flight mode | 14,000 m | 65,593 m |
| Space status | 14,000 m | 65,593 m |
| Zero Displace Mode physics threshold | 50,000 m | 140,464 m |
| Atmospheric instrument range | 7,500 to 70,000 m | 26,593 to 70,000 m |
| Windball velocity marker | 7,500 m | 26,593 m |
| Vertical speed display | 70,000 m | 70,000 m |
| Wind particles | 6,000 m | 17,593 m |
| Airflow effect on the hull | 8,000 m | 29,593 m |
| Wind sound | 8,000 m | 29,593 m |

The upper instrument limit and vertical speed threshold stay at 70,000 m. Radiance sets both explicitly.

</details>

### Planetary motion

Radiance sets Noren's mass to 34% of the Sun's for orbital calculations. All seven planets travel more slowly along their existing orbits. The system view shows the revised periods and speeds.

Flight of Nova runs in real time, so interplanetary transfers are impractical in ordinary play. The orbits of Ashir and Telios around N31 stay the same.

<details>
<summary>Orbital periods in days</summary>

| Planet | Stock | Radiance |
| --- | ---: | ---: |
| Kalden | 3.85 | 6.61 |
| Planet 6 | 7.68 | 13.18 |
| Planet 7 | 9.89 | 16.98 |
| N31 | 12.60 | 21.62 |
| Argento | 20.44 | 35.09 |
| Planet 8 | 35.01 | 60.09 |
| Planet 9 | 44.17 | 75.80 |

</details>

### Graphics

- **Noren** appears as a disk that grows as you approach it. The star model sets the colour of sunlight using a temperature of 3,350 K. Doubling the distance cuts the intensity to a quarter, except near the star where Radiance caps the brightness.
- **Glare and eclipses** respond to how much of Noren is visible. Mountains, ships and stations can block the glare, lens reflections and diffraction rays. Planets and moons cast eclipse shadows with soft edges.
- **N31 and Telios** use the Bruneton shaders with separate scattering tables for sunlight, skylight and haze. N31's clouds change colour and brightness with the sun angle. The shaders account for Mie scattering by airborne particles, which creates the glow around the low sun.
- **Ashir** has a black sky all the way to the surface. Radiance removes the ground fog and atmospheric halo without changing the physics.
- **Planet surfaces** use custom `Radiance/SolidPlanet` and `Radiance/SolidPlanetFade` shaders (replacing `SolidPlanetGamma_III`) with `ZWrite Off` during orbital cross-fades, `N·L`-gated specular, no fake twilight band, and no Fresnel limb glow on Ashir. The atmosphere cross-fade keeps the horizon anchored to terrain radius on N31 and Telios. When Noren is directly behind you, the full disks of Ashir and Telios appear brighter. This effect is stronger on Ashir.
- **Planetshine** lights spacecraft, stations and terrain with sunlight reflected by nearby worlds. The colour and strength depend on the world, its distance and how much of its sunlit side you can see.
- **Night lighting** adds airglow around N31 and amber lights at 598 outposts (200 on N31, 200 on Telios, 198 on Ashir) that scale with camera exposure and clear active planet spheres. Distant planets and moons appear as points of light when their disks become too small to see. Radiance adjusts the brightness of the existing starfield.
- **HDR rendering** adds automatic exposure, white balance, tone mapping and bloom. Radiance replaces the stock colour grading and draws the external HUD and orbit lines after these effects. Windows HDR can stay off.
- **Flight effects** no longer include the radial streaks around the ship at high speed. Dust, exhaust and vapour trails remain visible.
- **Cockpit VR** uses a separate view for each eye with shared exposure and white balance. Radiance applies the desktop lighting settings to the external preview. Switching between VTOL and cruise keeps the cockpit in view. **F5** opens the preview manually. Compatible VR builds can skip an unused desktop view.

### Keeping stock settings

After the first launch, close the game and open `BepInEx/config/owen.floo.radiance.cfg`. Edit the existing entries for the changes you want to undo.

| To keep | Section | Setting |
| --- | --- | --- |
| Stock Telios atmosphere and MEREEK orbit | `[Telios]` | `EnableAtmosphereAndMereekFix = false` |
| Stock MEREEK altitude with the new atmosphere | `[Telios]` | Leave the fix enabled and set `MereekTargetAltitudeMeters = 75000` |
| Stock planetary speeds | `[NorenStar]` | `OverridePlanetOrbits = false` |
| Ashir's stock sky | `[Ashir]` | `RemoveAtmosphere = false` |
| Air-rush streaks | `[Visuals]` | `RemoveAirRushStreaks = false` |

## Installation

Radiance requires the **64-bit Windows game**, **Direct3D 11** and **BepInEx 5 x64 for Mono**. Cockpit VR is optional.

Use the packaged ZIP from [Radiance releases](https://github.com/owenmjames/Radiance/releases) or the one supplied by the author. GitHub's **Source code** archive lacks the built plugin.

1. Close the game. In Steam, open **Manage** and select **Browse local files** for *Flight of Nova*.
2. Download the latest `win_x64` release of BepInEx 5 from [github.com/bepinex/bepinex](https://github.com/bepinex/bepinex) (latest verified version: **`5.4.23.6`**) and extract all contents of the archive into your game directory next to `FlightOfNova.exe`.
3. If you are upgrading, move the old `Radiance.dll` and `RadianceBloom` folder out of `BepInEx/plugins`. Back up your config.
4. Move any copies of `TeliosAtmoFix.dll`, `AshirAtmoRemoval.dll`, `DynamicSky.dll` and `BlackSky.dll` out of the plugins folder. Radiance includes the Telios and Ashir fixes.
5. Extract the Radiance ZIP and move its `BepInEx` folder into your game directory as well, merging with the `BepInEx` folder you just extracted. Keep the DLLs and atmosphere files together.

### Linux (Proton)

Follow the steps above, then in Steam switch the game to Proton (**Properties → Compatibility → Force the use of a specific Steam Play compatibility tool**) and set the launch option to:

```text
WINEDLLOVERRIDES="winhttp.dll=n,b" %command%
```

**Proton-GE latest** is verified to work; YMMV with other Proton versions.

```text
FlightOfNova.exe
BepInEx/
  plugins/
    Radiance.dll
    RadianceBloom/
      RadianceBloom.dll
      SolidPlanet.bundle
      N31.bin
      N31Sky.bin
      N31Mie.bin
      Telios.bin
      TeliosSky.bin
      TeliosMie.bin
      Bruneton-LICENSE.txt
```

Launch the game and press **F8** in flight. The lighting overlay confirms that Radiance loaded. If it stays hidden, check `BepInEx/LogOutput.log` for `Loading [Radiance`.

To uninstall, close the game and remove `Radiance.dll` and the `RadianceBloom` folder. You can keep the config for a later install.

## Controls

| Default key | Action |
| --- | --- |
| **F1** or **F2** | Brighten or darken the view by a quarter stop. Hold the key for larger adjustments. Radiance saves your setting. |
| **F8** | Show or hide the lighting overlay. |
| **Left Shift + F10** | Hold or resume automatic exposure on desktop. |
| **Left Ctrl + V** | Switch between Radiance and the full stock graphics view. |
| **Left Alt + P** | Pause or resume physics. |
| **Left Alt + U** | Hide or show the UI (keeps the ship visible). |
| **Left Ctrl + F8** | Toggle desktop HDR rendering. |
| **Left Shift + F8** | Toggle bloom around bright lights. |

To reset exposure, close the game and set `EVBias = 0` under `[Exposure]` in the config. With [FlightOfNovaVR](https://github.com/owenmjames/FlightOfNovaVR), both eyes share one exposure. The headset has its own `CockpitVREVBias` setting.

## Known limits and support

Reflected light can change abruptly as detailed terrain replaces a moon's distant globe.

If you spot a problem, save `BepInEx/LogOutput.log` before restarting. [Open an issue](https://github.com/owenmjames/Radiance/issues/new) with the log, your GPU, the world, altitude and camera view. Include a screenshot with **F8** visible.

[How the lighting works](SCIENCE.md) · [Test results](docs/release-audit.md) · [Roadmap](ROADMAP.md) · [Developer tools](LIVE.md) · [VR timing](docs/vr-pacing.md)

Radiance uses Eric Bruneton's *Precomputed Atmospheric Scattering*. The package includes the [Bruneton licence](Bruneton/Bruneton-LICENSE.txt).
