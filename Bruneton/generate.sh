#!/bin/bash
set -eu
cd "$(dirname "$0")"
profile=${1:-n31}
local_repo=${2:-}
root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT
if [[ -n "$local_repo" ]]; then
  git clone -q --local "$local_repo" "$root"
else
  git clone -q https://github.com/ebruneton/precomputed_atmospheric_scattering.git "$root"
fi
git -C "$root" checkout -q 34f14e745cff948f4ca3157d1b62a445ffa7286f
sed -i 's@<glad/glad.h>@<epoxy/gl.h>@;s/^ private:/ public:/' "$root"/atmosphere/model.{cc,h}
make -C "$root" atmosphere/definitions.glsl.inc atmosphere/functions.glsl.inc
g++ -std=c++17 -O2 -I"$root" generate.cpp "$root"/atmosphere/model.cc -lepoxy -o "$root"/generate
EGL_PLATFORM=surfaceless "$root"/generate "$profile"
# Mineral dust is coupled directly into the 4-order scattering solve above;
# do not run dust.py to pack duplicate uncoupled extinction into transmittance alpha.
if [[ "$profile" == "n31" ]]; then
  python3 ../tools/compute_n31_profile.py .
fi
