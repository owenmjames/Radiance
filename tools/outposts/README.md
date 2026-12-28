# Outpost lighting study

Run `python3 tools/outposts/build.py` from Radiance and open outposts.html in a browser. Optional arguments are the local StreamingAssets directory and output HTML path. Keep generated HTML local because it embeds game coordinates.

The preview uses surface map indices and filters orbital maps and blank slots. It prefers career coordinates where the radius matches the body. Otherwise it projects the map-local offsets onto the sphere using the axis signs observed on N31. Verify those offsets on Telios and Ashir in flight before integration. The list represents candidate sites and does not track mission activation.

One illustrative orange-red light per location fades with distance, atmospheric path and sunlight. Terrain and airglow are synthetic. The sphere hides distant sites but has no relief occlusion. No plugin or game changes are required.
