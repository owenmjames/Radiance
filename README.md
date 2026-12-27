# Radiance for Flight of Nova

Radiance is a work-in-progress lighting and atmosphere mod for *Flight of Nova*. The goal is to make the game look as immersive as possible without sacrificing performance or changing the underlying gameplay loop.

[![Sunlight above the thin blue rim of N31, with the desert visible below](docs/images/n31-orbit.jpg)](docs/images/n31-orbit.jpg)

## From the desert to orbit

On N31, dust softens the horizon while the sky overhead stays blue. As you climb, the haze gives way to a thin blue rim. On the night side, faint bands of airglow trace the planet against the stars.

| Dust above the desert | Night airglow |
| :---: | :---: |
| [![Clouds and dust over red canyons on N31](docs/images/n31-desert.jpg)](docs/images/n31-desert.jpg) | [![Faint green and amber light along N31’s night horizon beneath the Milky Way](docs/images/n31-airglow.jpg)](docs/images/n31-airglow.jpg) |

## Sunset on Telios

Noren hangs in the dust above Telios. Its disk grows as you fly closer to the star, and the flare fades as the horizon hides it.

[![Noren over the ridges of Telios, with golden light catching the hull of a hovering ship](docs/images/telios-noren.png)](docs/images/telios-noren.png)

## Light and shadow

Radiance models how nearby worlds reflect sunlight onto the shaded side of a spacecraft. Exposure adapts as you fly into shadow, with a ceiling on how much the night scene can brighten.

Ashir and Telios also brighten when the Sun is directly behind you. On Ashir, this effect extends down to the ground, where it follows the point opposite the Sun.

[![Low sunlight picks out the ridges and crater walls of Ashir against a black sky](docs/images/ashir.jpg)](docs/images/ashir.jpg)

*Ashir under a low Sun. All screenshots are in-game captures from desktop development builds with tuned settings. Select an image for a larger view.*

## Project notes

- [Roadmap](ROADMAP.md) — current progress, open flight checks, and planned work
- [Science](SCIENCE.md) — the reasoning behind the atmosphere and lighting
- [Live testing](LIVE.md) — camera controls, comparisons, and captures
- [Lighting map](LIGHTING-MAP.md) — how the game controls lighting
