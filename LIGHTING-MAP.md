# Flight of Nova: lighting write map

Produced by an offline Mono.Cecil pass over `Assembly-CSharp.dll`
(Unity 6000.2.15f1, Built-in RP, **Gamma** colour space), listing every
method whose IL contains a write to a lighting quantity. This is the
inventory step: Radiance cannot own a quantity until it knows who else
writes it.

Names are obfuscated and will shuffle between game builds. They are
recorded here for orientation only — Radiance resolves every type at
runtime by the shape of its public fields, never by these names.

## The system, in one line

**One directional light plus ambient.** `yo` holds a single public
`GameObject dayLight`; that light plus `RenderSettings` is the entire
scene lighting. Everything else — atmosphere, planet shaders, grading —
is shading layered on those two.

## Owned by the game

| quantity | writers | driver |
|---|---|---|
| `RenderSettings.ambientIntensity` | `uw.jye`, `zz.hfy`, `zz.FixedUpdate` | `ambientLightOverAltitude`, altitude only, ~3 s refresh |
| `Light.intensity` (star) | `fk.dhw`, `fk.eqe`, `fk.gbw` | `lightIntensityOverSun01`, floors at **0.101** — the star never switches off |
| `Light.intensity` (everything else) | 17 methods in `bqr`, `brq`, `vp`, `vq`, `bcb`, `brc` | vessel, station, strobe and landing lights — **not ours** |
| `Light.color` (star) | `hc.FixedUpdate`, `hc.gyg`, `vb.jyv` | atmospheric tinting |
| `RenderSettings.ambientSkyColor` | `hc.FixedUpdate`, `hc.gyg`, `vb.jyv` | per-planet tables, day/night lerped |
| `RenderSettings.ambientGroundColor` | `hc.FixedUpdate`, `hc.gyg`, `vb.jyv` | per-planet tables, day/night lerped |
| `RenderSettings.ambientEquatorColor` | `vb.jyv` | per-planet table |
| `RenderSettings.fog*` | 8 methods in `hc`, 7 in `zz` | altitude and body |
| `RenderSettings.skybox` | `brx.flo`, `brx.ime`, `brx.Start`, `vb.jyq`, `vb.kcm` | material swap per body |
| `Shader.SetGlobalVector` | `bqx.Update` | one global |

## Written but inert

`ambientSkyColor`, `ambientGroundColor` and `ambientEquatorColor` are
recomputed and lerped every frame from per-planet tables of 11 entries
on `vb`, and Unity **ignores all of them**, because `ambientMode` is
`Skybox` and in that mode ambient comes from the cubemap convolved to
SH. Someone specified what each world's light looks like and the engine
has never once used it.

Radiance reads `ambientGroundColorDay/Night` as the planetshine tint.
It is the closest thing to an art-directed albedo colour the game has,
and it costs nothing to honour.

## Never written — uncontested

    RenderSettings.ambientMode
    RenderSettings.ambientProbe
    RenderSettings.ambientLight
    RenderSettings.reflectionIntensity
    DynamicGI.UpdateEnvironment
    Camera.allowHDR

Nothing in 583k lines touches these. That is why the **ambient probe is
the injection point** for planetshine: switching `ambientMode` to
`Custom` and writing `ambientProbe` takes the quantity away from the
altitude curve outright, with nobody to fight over it.

`Camera.allowHDR` being unwritten is the other half of the story — it
means the HDR question stays open and uncontested for later.

## What Radiance patches, and why

| target | hook | reason |
|---|---|---|
| the 3 ambient writers | prefix + postfix | learn the value the altitude curve *wants*, so a custom probe can still track altitude instead of freezing |
| the 3 star writers in `fk` | prefix + postfix | learn the stock intensity, so the eclipse term scales it instead of being overwritten 50×/s |

Both pairs sample the quantity either side of the call and act only when
it actually moved. Every one of these assignments is conditional, so a
bare postfix would read back the *scaled* value on the calls that wrote
nothing and adopt it as the new stock value — a geometric decay to zero.
Dynamic Sky 0.2.0 shipped that bug; it is not repeating here.

## Verified duck-type signatures

Each resolves to exactly one type in the current build:

| role | fields matched | resolves to |
|---|---|---|
| sun elevation | `sun01`, `nightTime`, `lightIntensityOverSun01`, `skyBrightnessOverSun01`, `skyExposureOverSun01` | `fk` |
| atmosphere | `nighTimeDetected`, `nightAlpha`, `currentDistFromSurface`, `endOfAtmoAltitude` | `hc` |
| body manager | `bodiesProperties`, `localBodies`, `activeIndex`, `closestIndex`, `closestDist` | `xo` |
| environment root | `sun`, `planetRoot`, `playerCharacter` | `xz` |
| colour tables | `ambientSkyColorDay/Night`, `ambientGroundColorDay/Night`, `ambientEquatorColorDefault` | `vb` |
| light holder | `dayLight` | `yo` |
