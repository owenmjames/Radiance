# VR frame pacing

Radiance 0.52.11 supports the mirror scheduling hook in CockpitVR 0.5.12 and 0.5.13. Keep the managed and native OpenXR pair together. CockpitVR is a separate project. Full stereo rendering, exposure, HDR, optics, shadows and atmospheric quality settings are unchanged.

## Reproducible comparison

Use the same ship, route, view, runtime settings and headset resolution. In each view allow several five-second windows after loading. Include steady cockpit orbit, a sunlit descent through 60–20 km, the launcher, third person, and docking. Check HUD responsiveness, eye alignment, star position and the VTOL audio cue. Ctrl+F10 toggles CockpitVR performance paths as a group. It does not roll back Radiance. Record transitions separately from steady flight.

Run `python3 tools/vr_pacing.py /path/to/OpenXR*.csv` with sessions from BepInEx/FlightOfNovaVR/Telemetry. The report reads old sessions too. Slot and focus in legacy rows describe the end of a window. A window may include loading or a camera switch.

The 0.5.13 report counts submission gaps at 1.5, 2 and 3 nominal 90 Hz periods and lists the largest gaps with local timestamps. It keeps the longest interval per window, including the frame's own panel flags and slot. Timing is approximate. The native queue and end figures belong to preceding work and can overlap the CPU.

| Large measurement | Investigation |
|---|---|
| PreXR | Check its Update and Desktop components, scene loads, focus and collections. |
| StartXR | Check frame wait, prior submission completion, log flushes and any fallback desktop draw. |
| Draw | Compare cockpit and panel windows. Mesh and Instruments are included in Draw. |
| PriorQueue or PriorEnd | Compare against the compositor's frame timing. End includes synchronization. |

A collection during a slow frame does not determine its cost. Use SteamVR frame timing for application GPU time and actual presentation. Application submissions alone cannot establish a stable 90 Hz.

## Regression notes

The dedicated D3D11 test uses `RADIANCE_OPTICS_ONLY=1` and covers the HDR composite, white balance captured at enqueue time, repeated resource views, solar position and depth. Under Wine/DXVK the 65-frame bloom output matched the previous build byte for byte. The wider test still stops at code 67 with the current N31 table because it expects legacy dust alpha values. With the 704ad30 tables both builds reach code 88 in the lunar rim test. Investigate these fixtures separately before changing atmosphere data or expected values.
