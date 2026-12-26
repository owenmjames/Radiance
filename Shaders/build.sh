#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
cc=(clang -target x86_64-pc-windows-msvc -O2 -ffreestanding -fno-stack-protector -isystem /usr/include/wine/windows -isystem /usr/include/wine/msvcrt)
link=(lld-link /nodefaultlib /libpath:/usr/lib/wine/x86_64-windows libkernel32.a libucrtbase.a)
if [[ ${1:-} == compiler ]]; then
    "${cc[@]}" -c compile.c
    "${link[@]}" /subsystem:console /entry:mainCRTStartup /out:compile.exe compile.o libd3dcompiler.a libucrtbase.a
    exit
fi
"${cc[@]}" -c Bloom.c
"${link[@]}" /dll /noentry /out:RadianceBloom.dll Bloom.o
"${cc[@]}" -c test.c
"${link[@]}" /subsystem:console /entry:mainCRTStartup /out:test.exe test.o RadianceBloom.lib libd3d11.a
