# Noren optics preview

Run `python3 tools/flare/build.py flare-preview.html` from the Radiance directory. Open the resulting file in a WebGL 2 browser. It works offline.

Choose **N31 sunset** or **Telios sunset** and drag Position to about 76% to put the centre of Noren on the horizon. The white panel swatches compare one central ray with sunlight integrated over the disk. They isolate direct light before ambient fill, white balance and grading. Press **F** to compare flare on and off.

The preview uses the lens function from `Shaders/SolarFlare.hlsl` and the surface rows of the two Bruneton transmittance tables. The landscape, wing and transit are procedural test scenes. The browser samples the disk in two dimensions. For direct ship lighting the plugin integrates 48 horizontal strips near the horizon using the local atmospheric profile and altitude.

Desktop HDR enables the effect by default. Set `Enabled = false` under `[SolarOptics]` to restore the stock sun. The camera measures surviving solar pixels after occlusion for glare. A wing covering the camera's view of Noren must leave direct lighting on other objects alone. Check stock sprite restoration, opaque and transparent occlusion, sunset with Noren behind the camera and the HDR alpha tag in game before enabling by default.

For the standalone D3D11 optics tests set `RADIANCE_OPTICS_ONLY=1` when running `Shaders/test.exe`. The remaining atmosphere tests have a separate dependency on the older dust packing in `Bruneton/dust.py`. Keep generated test fixtures separate from the game tables.

**Interplanetary** sweeps from 40 million km to 1 million km at fixed field of view. This shows angular size at a chosen exposure. In flight Radiance reads the physical Noren transform, including in stellar gravity. A missing transform falls back to the parent planet's orbital radius where available. Use `./live.py solar` to see the source and distance. Automatic exposure and the configured inverse-square limits can change the apparent brightness.
