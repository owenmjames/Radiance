#!/usr/bin/env python3
"""Compile Shaders/SolidPlanet.hlsl and package Radiance/SolidPlanet (+Fade) into a UnityFS AssetBundle.

Produces two shaders sharing the exact property/CB/texture ABI of ProceduralPlanets/SolidPlanetGamma_III:
  - Radiance/SolidPlanet      (ZWrite On)  for opaque globes (_Alpha >= 1)
  - Radiance/SolidPlanetFade  (ZWrite Off) for cross-fading globes (0 < _Alpha < 1)

Every DXBC instruction is compiled from Shaders/SolidPlanet.hlsl; zero game shader bytes are copied.
"""
import argparse
import os
import shutil
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

import lz4.block
import UnityPy
import UnityPy.helpers.Tpk as Tpk
from UnityPy.helpers import TypeTreeHelper
from UnityPy.streams import EndianBinaryWriter

ROOT = Path(__file__).resolve().parent.parent
SHADERS = ROOT / "Shaders"
UNITY_VER = "6000.2.15f1"
UNITY_TUPLE = (6000, 2, 15, 1)
# SerializedFile v22, StandaloneWindows64 (19)
SF_VERSION = 22
PLATFORM_WIN64 = 19

# Exact material property layout matching SolidPlanetGamma_III.
# (name, type: 0=Color, 1=Vector, 2=Float, 3=Range, 4=TexEnv, def_vals, range_vals_or_tex_def)
PROPS = [
    ("_TexMaps", 4, (0, 0, 0, 0), ("black", 2)),
    ("_TexBiome1DiffSpec", 4, (0, 0, 0, 0), ("black", 2)),
    ("_TexBiome1Normal", 4, (0, 0, 0, 0), ("bump", 2)),
    ("_TexBiome2DiffSpec", 4, (0, 0, 0, 0), ("black", 2)),
    ("_TexBiome2Normal", 4, (0, 0, 0, 0), ("bump", 2)),
    ("_TexIceDiffuse", 4, (0, 0, 0, 0), ("black", 2)),
    ("_TexClouds", 4, (0, 0, 0, 0), ("black", 2)),
    ("_TexCloudsFar", 4, (0, 0, 0, 0), ("black", 2)),
    ("_TilingHeightBase", 2, (2, 0, 0, 0), None),
    ("_TilingHeightDetail", 2, (8, 0, 0, 0), None),
    ("_TilingBiome", 2, (3, 0, 0, 0), None),
    ("_TilingBiome1", 3, (1, 1, 10, 0), None),
    ("_TilingBiome2", 3, (1, 1, 10, 0), None),
    ("_TilingClouds", 3, (1, 1, 30, 0), None),
    ("_TilingCloudsFar", 3, (1, 1, 30, 0), None),
    ("_FallOff", 3, (2, 0, 10, 0), None),
    ("_LerpCloudsDistance", 3, (1000, 1, 1000000, 0), None),
    ("_TilingCities", 2, (4, 0, 0, 0), None),
    ("_TilingSurface", 2, (11, 0, 0, 0), None),
    ("_DetailHeight", 2, (0.14, 0, 0, 0), None),
    ("_SurfaceRoughness", 3, (4, 0, 10, 0), None),
    ("_LiquidOpacity", 3, (0, 0, 1, 0), None),
    ("_ColorLiquid", 0, (0.015, 0.052, 0.108, 1), None),
    ("_ColorIce", 0, (1, 1, 1, 1), None),
    ("_ColorClouds", 0, (1, 1, 1, 1), None),
    ("_ColorCities", 0, (1, 1, 1, 1), None),
    ("_ColorTwilight", 0, (0, 0, 0, 1), None),
    ("_ColorAtmosphere", 0, (0, 0, 0, 1), None),
    ("_ColorSpecular", 0, (0, 0, 0, 1), None),
    ("_CloudOpacity", 3, (0, 0, 1, 0), None),
    ("_CloudHeight", 3, (0, 0, 10, 0), None),
    ("_CloudSpeed", 3, (0, 0, 1, 0), None),
    ("_CloudShadow", 3, (0, 0, 1, 0), None),
    ("_SpecularPowerLiquid", 3, (8, 0.5, 64, 0), None),
    ("_SpecularPowerSurface", 3, (8, 0.5, 64, 0), None),
    ("_AtmosphereFalloff", 3, (2.77, 0.1, 10, 0), None),
    ("_TexLookupLiquid", 4, (0, 0, 0, 0), ("black", 2)),
    ("_TexLookupPolar", 4, (0, 0, 0, 0), ("black", 2)),
    ("_LocalStarPosition", 1, (0, 1, 0, 0), None),
    ("_LocalStarColor", 0, (1, 1, 1, 1), None),
    ("_LocalStarIntensity", 3, (1, 0, 10, 0), None),
    ("_LocalStarAmbientIntensity", 3, (0.05, 0, 1, 0), None),
    ("_Alpha", 3, (1, 0, 1, 0), None),
]

NAME_LIST = [
    "$Globals", "UnityPerCamera", "UnityPerDraw", "UnityPerFrame",
    "_TilingHeightBase", "_TilingHeightDetail", "_TilingBiome", "_TilingSurface",
    "_AtmosphereFalloff", "_WorldSpaceCameraPos", "unity_ObjectToWorld",
    "unity_WorldToObject", "unity_MatrixVP", "_TexMaps", "_TilingBiome1",
    "_TilingBiome2", "_Alpha", "_LocalStarAmbientIntensity", "_LocalStarIntensity",
    "_LocalStarColor", "_DetailHeight", "_SurfaceRoughness", "_LiquidOpacity",
    "_ColorLiquid", "_ColorIce", "_LocalStarPosition", "_ColorTwilight",
    "_ColorAtmosphere", "_ColorSpecular", "_SpecularPowerLiquid",
    "_ColorClouds", "_CloudOpacity", "_TilingClouds", "_TilingCloudsFar",
    "_LerpCloudsDistance", "_FallOff", "_CloudShadow", "_CloudSpeed",
    "_CloudHeight", "_Time", "_TexIceDiffuse", "_TexLookupLiquid",
    "_TexLookupPolar", "_TexClouds", "_TexCloudsFar", "_TexBiome1DiffSpec",
    "_TexBiome2DiffSpec", "_TexBiome1Normal", "_TexBiome2Normal",
]
NAME_IDX = {n: i for i, n in enumerate(NAME_LIST)}

KEYWORDS = [
    "STEREO_INSTANCING_ON", "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON",
    "STEREO_CUBEMAP_RENDER_ON", "CLOUDS_ON", "CLOUDS_OFF", "LAVA_ON", "LAVA_OFF",
]


def align4(buf: bytearray):
    rem = len(buf) % 4
    if rem:
        buf.extend(b"\x00" * (4 - rem))


def pack_str(s: str) -> bytes:
    b = s.encode("ascii")
    out = bytearray(struct.pack("<I", len(b)) + b)
    align4(out)
    return bytes(out)


def pack_subprog_params(cb_defs, tex_defs) -> bytes:
    """Exact Unity 6000.2.15f1 SerializedShader parameter blob (magic 0x0C0A75BA)."""
    out = bytearray()
    # Header: magic, sectionCount (len(cb_defs) + 1), four zero counts (vec/mat/buf/unused).
    out += struct.pack("<IIIIII", 0x0C0A75BA, len(cb_defs) + 1, 0, 0, 0, 0)
    for cname, csize, cparams in cb_defs:
        out += pack_str(cname)
        out += struct.pack("<II", csize, len(cparams))
        for pname, ptype, rows, cols, arr_sz, idx in cparams:
            out += pack_str(pname)
            # (type, rows, cols, arraySize, unk=0, byteOffset)
            out += struct.pack("<IIIIII", ptype, rows, cols, arr_sz, 0, idx)
        out += struct.pack("<I", 0)  # struct params count
    out += struct.pack("<I", len(tex_defs))
    for tname, ttype, tbind, tsamp, tdim in tex_defs:
        out += pack_str(tname)
        out += struct.pack("<IIII", ttype, tbind, tsamp, tdim)
    return bytes(out)


def pack_dxbc_entry(gpu_type: int, keywords: list, dxbc: bytes, n_samplers: int,
                    n_textures: int, vs_channels=None) -> bytes:
    """Wrap compiled DXBC into a Unity D3D11 SM4.0 subprogram entry (magic 0x0C0A75BA)."""
    is_vs = gpu_type == 15
    # 38-byte Unity D3D11 bytecode header:
    #   [0]=2 (DX11), [1]=n_samplers, [2]=4(VS)/2(PS), [3]=n_textures, [4..37]=0
    hdr38 = bytes([2, n_samplers, 4 if is_vs else 2, n_textures]) + bytes(34)
    code_block = hdr38 + dxbc

    out = bytearray()
    # stats: approximate register/instruction counts (Unity reads them only for heuristics)
    stats_a = 64 if is_vs else (136 if n_textures >= 10 else 86)
    stats_b = 0 if is_vs else (26 if n_textures >= 10 else 18)
    n_res = 5 if is_vs else (11 if n_textures >= 10 else 7)
    out += struct.pack("<IIIIII", 0x0C0A75BA, gpu_type, stats_a, stats_b, 0, n_res)
    out += struct.pack("<I", len(keywords))
    for kw in keywords:
        out += pack_str(kw)
    out += struct.pack("<I", len(code_block))
    out += code_block
    # Align to 4 bytes before trailer
    rem = len(out) % 4
    if rem:
        out.extend(b"\x00" * (4 - rem))
    if is_vs:
        # (channelsMask, count, (shaderChannel, vertexComp)...)
        mask = 0
        for ch, _ in vs_channels:
            mask |= 1 << ch
        out += struct.pack("<II", mask, len(vs_channels))
        for ch, comp in vs_channels:
            out += struct.pack("<II", ch, comp)
    else:
        out += struct.pack("<II", 0, 0)
    return bytes(out)


def build_shader_blob(vs_dxbc: bytes, ps_clouds: bytes, ps_noclouds: bytes) -> tuple:
    # Entry 0: VS CB table (matches SolidPlanet.hlsl register slots)
    vs_params = pack_subprog_params([
        ("$Globals", 288, []),
        ("UnityPerCamera", 144, []),
        ("UnityPerDraw", 176, []),
        ("UnityPerFrame", 368, []),
    ], [])
    # Entry 5: PS CLOUDS_ON extra params + textures
    ps_clouds_params = pack_subprog_params([
        ("$Globals", 288, [
            ("_ColorClouds", 0, 1, 4, 0, 128),
            ("_CloudOpacity", 0, 1, 1, 0, 208),
            ("_TilingClouds", 1, 1, 1, 0, 52),
            ("_TilingCloudsFar", 1, 1, 1, 0, 56),
            ("_LerpCloudsDistance", 1, 1, 1, 0, 60),
            ("_FallOff", 1, 1, 1, 0, 64),
            ("_CloudShadow", 0, 1, 1, 0, 220),
            ("_CloudSpeed", 0, 1, 1, 0, 216),
            ("_CloudHeight", 0, 1, 1, 0, 212),
        ]),
        ("UnityPerCamera", 144, [
            ("_Time", 0, 1, 4, 0, 0),
        ]),
    ], [
        ("_TexIceDiffuse", 0, 9, 5, 4),
        ("_TexLookupLiquid", 0, 1, 8, 4),
        ("_TexLookupPolar", 0, 2, 9, 4),
        ("_TexClouds", 0, 3, 6, 4),
        ("_TexCloudsFar", 0, 4, 7, 4),
        ("_TexBiome1DiffSpec", 0, 5, 1, 4),
        ("_TexBiome2DiffSpec", 0, 6, 3, 4),
        ("_TexBiome1Normal", 0, 7, 2, 4),
        ("_TexBiome2Normal", 0, 8, 4, 4),
    ])
    # Entry 6: PS CLOUDS_OFF extra params + textures
    ps_noclouds_params = pack_subprog_params([
        ("$Globals", 288, []),
        ("UnityPerCamera", 144, []),
    ], [
        ("_TexIceDiffuse", 0, 7, 5, 4),
        ("_TexLookupLiquid", 0, 1, 6, 4),
        ("_TexLookupPolar", 0, 2, 7, 4),
        ("_TexBiome1DiffSpec", 0, 3, 1, 4),
        ("_TexBiome2DiffSpec", 0, 4, 3, 4),
        ("_TexBiome1Normal", 0, 5, 2, 4),
        ("_TexBiome2Normal", 0, 6, 4, 4),
    ])

    vs_ch = [(0, 0), (4, 5), (5, 6), (1, 1), (2, 2)]
    entries = [
        vs_params,
        pack_dxbc_entry(15, ["CLOUDS_ON", "LAVA_ON"], vs_dxbc, 0, 0, vs_ch),
        pack_dxbc_entry(15, ["CLOUDS_ON", "LAVA_OFF"], vs_dxbc, 0, 0, vs_ch),
        pack_dxbc_entry(15, ["CLOUDS_OFF", "LAVA_ON"], vs_dxbc, 0, 0, vs_ch),
        pack_dxbc_entry(15, ["CLOUDS_OFF", "LAVA_OFF"], vs_dxbc, 0, 0, vs_ch),
        ps_clouds_params,
        ps_noclouds_params,
        pack_dxbc_entry(17, ["CLOUDS_ON", "LAVA_ON"], ps_clouds, 10, 10),
        pack_dxbc_entry(17, ["CLOUDS_ON", "LAVA_OFF"], ps_clouds, 10, 10),
        pack_dxbc_entry(17, ["CLOUDS_OFF", "LAVA_ON"], ps_noclouds, 8, 8),
        pack_dxbc_entry(17, ["CLOUDS_OFF", "LAVA_OFF"], ps_noclouds, 8, 8),
    ]

    # Assemble entry table: uint32 count, count * (offset, length, segment=0)
    header_size = 4 + 12 * len(entries)
    raw = bytearray(header_size)
    struct.pack_into("<I", raw, 0, len(entries))
    for i, e in enumerate(entries):
        off = len(raw)
        raw.extend(e)
        struct.pack_into("<III", raw, 4 + 12 * i, off, len(e), 0)

    comp = lz4.block.compress(bytes(raw), store_size=False)
    return bytes(comp), len(raw)


def sval(v: float, name: str = "<noninit>") -> dict:
    return {"val": float(v), "name": name}


def scolor(r=0.0, g=0.0, b=0.0, a=0.0) -> dict:
    return {"x": sval(r), "y": sval(g), "z": sval(b), "w": sval(a), "name": "<noninit>"}


def build_shader_dict(name: str, zwrite: float, comp_blob: bytes, decomp_len: int) -> dict:
    props = []
    for pname, ptype, defs, extra in PROPS:
        tex_def = {"m_DefaultName": extra[0] if extra else "", "m_TexDim": extra[1] if extra else 0}
        props.append({
            "m_Name": pname,
            "m_Description": pname,
            "m_Attributes": [],
            "m_Type": ptype,
            "m_Flags": 0,
            "m_DefValue[0]": float(defs[0]),
            "m_DefValue[1]": float(defs[1]),
            "m_DefValue[2]": float(defs[2]),
            "m_DefValue[3]": float(defs[3]),
            "m_DefTexture": tex_def,
        })

    rt_blend_zero = {
        "srcBlend": sval(1.0), "destBlend": sval(0.0),
        "srcBlendAlpha": sval(1.0), "destBlendAlpha": sval(0.0),
        "blendOp": sval(0.0), "blendOpAlpha": sval(0.0),
        "colMask": sval(15.0),
    }
    rt_blend0 = {
        "srcBlend": sval(5.0), "destBlend": sval(10.0),    # SrcAlpha, OneMinusSrcAlpha
        "srcBlendAlpha": sval(5.0), "destBlendAlpha": sval(10.0),
        "blendOp": sval(0.0), "blendOpAlpha": sval(0.0),
        "colMask": sval(15.0),
    }
    stencil_op = {"pass": sval(0.0), "fail": sval(0.0), "zFail": sval(0.0), "comp": sval(8.0)}
    state = {
        "m_Name": "",
        "rtBlend0": rt_blend0,
        "rtBlend1": rt_blend_zero, "rtBlend2": rt_blend_zero, "rtBlend3": rt_blend_zero,
        "rtBlend4": rt_blend_zero, "rtBlend5": rt_blend_zero, "rtBlend6": rt_blend_zero,
        "rtBlend7": rt_blend_zero,
        "rtSeparateBlend": False,
        "zClip": sval(1.0),
        "zTest": sval(4.0),       # LEqual (reversed-Z aware in Unity)
        "zWrite": sval(zwrite),   # 1.0 opaque, 0.0 cross-fade
        "culling": sval(2.0),     # Back
        "conservative": sval(0.0),
        "offsetFactor": sval(0.0),
        "offsetUnits": sval(0.0),
        "alphaToMask": sval(0.0),
        "stencilOp": stencil_op, "stencilOpFront": stencil_op, "stencilOpBack": stencil_op,
        "stencilReadMask": sval(255.0), "stencilWriteMask": sval(255.0), "stencilRef": sval(0.0),
        "fogStart": sval(0.0), "fogEnd": sval(0.0), "fogDensity": sval(0.0), "fogColor": scolor(),
        "fogMode": 0,
        "gpuProgramID": 0,
        "m_Tags": {"tags": []},
        "m_LOD": 0,
        "lighting": False,
    }

    def vec_p(nm, off, ty=0, dim=1):
        return {"m_NameIndex": NAME_IDX[nm], "m_Index": off, "m_ArraySize": 0, "m_Type": ty, "m_Dim": dim}

    def mat_p(nm, off, rows=4):
        return {"m_NameIndex": NAME_IDX[nm], "m_Index": off, "m_ArraySize": 0, "m_Type": 0, "m_RowCount": rows}

    def cb_bind(idx, nm):
        return {"m_NameIndex": NAME_IDX[nm], "m_Index": idx, "m_ArraySize": 1}

    vs_common = {
        "m_VectorParams": [],
        "m_MatrixParams": [],
        "m_TextureParams": [],
        "m_BufferParams": [],
        "m_ConstantBuffers": [
            {"m_NameIndex": NAME_IDX["$Globals"], "m_MatrixParams": [], "m_VectorParams": [
                vec_p("_TilingHeightBase", 32, 1, 1),
                vec_p("_TilingHeightDetail", 36, 1, 1),
                vec_p("_TilingBiome", 40, 1, 1),
                vec_p("_TilingSurface", 72, 1, 1),
                vec_p("_AtmosphereFalloff", 228, 0, 1),
            ], "m_StructParams": [], "m_Size": 288, "m_IsPartialCB": True},
            {"m_NameIndex": NAME_IDX["UnityPerCamera"], "m_MatrixParams": [], "m_VectorParams": [
                vec_p("_WorldSpaceCameraPos", 64, 0, 3),
            ], "m_StructParams": [], "m_Size": 144, "m_IsPartialCB": True},
            {"m_NameIndex": NAME_IDX["UnityPerDraw"], "m_MatrixParams": [
                mat_p("unity_ObjectToWorld", 0),
                mat_p("unity_WorldToObject", 64),
            ], "m_VectorParams": [], "m_StructParams": [], "m_Size": 176, "m_IsPartialCB": True},
            {"m_NameIndex": NAME_IDX["UnityPerFrame"], "m_MatrixParams": [
                mat_p("unity_MatrixVP", 272),
            ], "m_VectorParams": [], "m_StructParams": [], "m_Size": 368, "m_IsPartialCB": True},
        ],
        "m_ConstantBufferBindings": [
            cb_bind(0, "$Globals"), cb_bind(1, "UnityPerCamera"),
            cb_bind(2, "UnityPerDraw"), cb_bind(3, "UnityPerFrame"),
        ],
        "m_UAVParams": [],
        "m_Samplers": [],
    }
    fs_common = {
        "m_VectorParams": [],
        "m_MatrixParams": [],
        "m_TextureParams": [
            {"m_NameIndex": NAME_IDX["_TexMaps"], "m_Index": 0, "m_SamplerIndex": 0, "m_MultiSampled": False, "m_Dim": 2},
        ],
        "m_BufferParams": [],
        "m_ConstantBuffers": [
            {"m_NameIndex": NAME_IDX["$Globals"], "m_MatrixParams": [], "m_VectorParams": [
                vec_p("_TilingBiome1", 44, 1, 1),
                vec_p("_TilingBiome2", 48, 1, 1),
                vec_p("_DetailHeight", 76, 0, 1),
                vec_p("_SurfaceRoughness", 80, 0, 1),
                vec_p("_LiquidOpacity", 84, 0, 1),
                vec_p("_ColorLiquid", 96, 0, 4),
                vec_p("_ColorIce", 112, 0, 4),
                vec_p("_ColorTwilight", 160, 0, 4),
                vec_p("_ColorAtmosphere", 176, 0, 4),
                vec_p("_ColorSpecular", 192, 0, 4),
                vec_p("_SpecularPowerLiquid", 224, 0, 1),
                vec_p("_LocalStarPosition", 240, 0, 4),
                vec_p("_LocalStarColor", 256, 0, 4),
                vec_p("_LocalStarIntensity", 272, 0, 1),
                vec_p("_LocalStarAmbientIntensity", 276, 0, 1),
                vec_p("_Alpha", 280, 0, 1),
            ], "m_StructParams": [], "m_Size": 288, "m_IsPartialCB": True},
            {"m_NameIndex": NAME_IDX["UnityPerCamera"], "m_MatrixParams": [], "m_VectorParams": [
                vec_p("_WorldSpaceCameraPos", 64, 0, 3),
            ], "m_StructParams": [], "m_Size": 144, "m_IsPartialCB": True},
        ],
        "m_ConstantBufferBindings": [
            cb_bind(0, "$Globals"), cb_bind(1, "UnityPerCamera"),
        ],
        "m_UAVParams": [],
        "m_Samplers": [],
    }

    def subp(blob_idx, gtype, kw_ids):
        return {
            "m_BlobIndex": blob_idx,
            "m_KeywordIndices": kw_ids,
            "m_ShaderRequirements": 227,
            "m_GpuProgramType": gtype,
        }

    empty_prog = {
        "m_SubPrograms": [],
        "m_PlayerSubPrograms": [],
        "m_ParameterBlobIndices": [],
        "m_CommonParameters": {
            "m_VectorParams": [], "m_MatrixParams": [], "m_TextureParams": [],
            "m_BufferParams": [], "m_ConstantBuffers": [], "m_ConstantBufferBindings": [],
            "m_UAVParams": [], "m_Samplers": [],
        },
        "m_SerializedKeywordStateMask": [],
    }
    prog_vs = {
        "m_SubPrograms": [],
        "m_PlayerSubPrograms": [[], [], [], [
            subp(1, 15, [4, 6]), subp(2, 15, [4, 7]), subp(3, 15, [5, 6]), subp(4, 15, [5, 7]),
        ]],
        "m_ParameterBlobIndices": [[], [], [], [0, 0, 0, 0]],
        "m_CommonParameters": vs_common,
        "m_SerializedKeywordStateMask": [0, 1, 2, 3, 4, 5, 6, 7],
    }
    prog_fs = {
        "m_SubPrograms": [],
        "m_PlayerSubPrograms": [[], [], [], [
            subp(7, 17, [4, 6]), subp(8, 17, [4, 7]), subp(9, 17, [5, 6]), subp(10, 17, [5, 7]),
        ]],
        "m_ParameterBlobIndices": [[], [], [], [5, 5, 6, 6]],
        "m_CommonParameters": fs_common,
        "m_SerializedKeywordStateMask": [0, 1, 2, 3, 4, 5, 6, 7],
    }

    # Include only the name indices referenced by VS/FS common parameters.
    used_names = [
        "$Globals", "UnityPerCamera", "UnityPerDraw", "UnityPerFrame",
        "_Alpha", "_AtmosphereFalloff", "_ColorAtmosphere", "_ColorIce",
        "_ColorLiquid", "_ColorSpecular", "_ColorTwilight", "_DetailHeight",
        "_LiquidOpacity", "_LocalStarAmbientIntensity", "_LocalStarColor",
        "_LocalStarIntensity", "_LocalStarPosition", "_SpecularPowerLiquid",
        "_SurfaceRoughness", "_TexMaps", "_TilingBiome", "_TilingBiome1",
        "_TilingBiome2", "_TilingHeightBase", "_TilingHeightDetail",
        "_TilingSurface", "_WorldSpaceCameraPos", "unity_MatrixVP",
        "unity_ObjectToWorld", "unity_WorldToObject",
    ]
    pass_dict = {
        "m_NameIndices": [(k, NAME_IDX[k]) for k in used_names],
        "m_Type": 0,
        "m_State": state,
        "m_ProgramMask": 6,
        "progVertex": prog_vs,
        "progFragment": prog_fs,
        "progGeometry": empty_prog,
        "progHull": empty_prog,
        "progDomain": empty_prog,
        "progRayTracing": empty_prog,
        "m_HasInstancingVariant": False,
        "m_HasProceduralInstancingVariant": False,
        "m_UseName": "",
        "m_Name": "",
        "m_TextureName": "",
        "m_Tags": {"tags": []},
        "m_SerializedKeywordStateMask": [],
    }
    return {
        "m_Name": name,
        "m_ParsedForm": {
            "m_PropInfo": {"m_Props": props},
            "m_SubShaders": [{"m_Passes": [pass_dict], "m_Tags": {"tags": []}, "m_LOD": 0}],
            "m_KeywordNames": KEYWORDS,
            "m_KeywordFlags": [0] * len(KEYWORDS),
            "m_Name": name,
            "m_CustomEditorName": "",
            "m_FallbackName": "",
            "m_Dependencies": [],
            "m_CustomEditorForRenderPipelines": [],
            "m_DisableNoSubshadersMessage": False,
        },
        "platforms": [4],  # D3D11
        "offsets": [[0]],
        "compressedLengths": [[len(comp_blob)]],
        "decompressedLengths": [[decomp_len]],
        "compressedBlob": list(comp_blob),
        "stageCounts": [2],
        "m_Dependencies": [],
        "m_NonModifiableTextures": [],
        "m_ShaderIsBaked": True,
        "m_AssetGUID": {"data[0]": 0, "data[1]": 0, "data[2]": 0, "data[3]": 0},
    }


def write_typetree_node(w: EndianBinaryWriter, root):
    """Write Unity SerializedFile TypeTree blob format (version >= 12)."""
    nodes = []
    str_buf = bytearray()
    str_offsets = {}

    def add_str(s: str) -> int:
        if s in str_offsets:
            return str_offsets[s]
        off = len(str_buf)
        str_buf.extend(s.encode("utf-8") + b"\x00")
        str_offsets[s] = off
        return off

    def collect(node, level=0):
        idx = len(nodes)
        nodes.append((
            int(node.m_Version or 0),
            level,
            int(node.m_TypeFlags or 0),
            add_str(node.m_Type),
            add_str(node.m_Name),
            int(node.m_ByteSize if node.m_ByteSize is not None else -1),
            idx,
            int(node.m_MetaFlag or 0),
            int(node.m_RefTypeHash or 0),
        ))
        for ch in node.m_Children:
            collect(ch, level + 1)

    collect(root, 0)
    w.write_int(len(nodes))
    w.write_int(len(str_buf))
    for ver, lvl, tfl, t_off, n_off, bsz, idx, mfl, rth in nodes:
        w.write_short(ver)
        w.write_u_byte(lvl)
        w.write_u_byte(tfl)
        w.write_u_int(t_off)
        w.write_u_int(n_off)
        w.write_int(bsz)
        w.write_int(idx)
        w.write_int(mfl)
        w.write_u_long(rth)
    w.write_bytes(bytes(str_buf))


def build_serialized_file(objects: list) -> bytes:
    """Build a Unity 6000.2.15f1 SerializedFile (format v22) with embedded TypeTrees."""
    # objects: [(path_id, class_id, type_index, raw_bytes), ...]
    types_seen = {}
    types_order = []
    for _, cid, tidx, _ in objects:
        if cid not in types_seen:
            types_seen[cid] = tidx
            types_order.append(cid)

    # Metadata section (little-endian)
    meta = EndianBinaryWriter(endian="<")
    meta.write_string_to_null(UNITY_VER)
    meta.write_u_int(PLATFORM_WIN64)
    meta.write_boolean(True)  # enable_type_tree
    meta.write_int(len(types_order))
    for cid in types_order:
        meta.write_int(cid)
        meta.write_boolean(False)  # is_stripped_type
        meta.write_short(-1)       # script_type_index
        meta.write_bytes(b"\x00" * 16)  # old_type_hash (ignored when enable_type_tree=True)
        tt = Tpk.get_typetree_node(cid, UNITY_TUPLE)
        write_typetree_node(meta, tt)
        meta.write_int(0)  # type_dependencies count

    # Object table + object data (8-byte aligned inside data block)
    data = bytearray()
    meta.write_int(len(objects))
    for path_id, cid, tidx, raw in objects:
        while len(data) % 8:
            data.append(0)
        byte_start = len(data)
        data.extend(raw)
        # v22: align to 4, int64 path_id, int64 byte_start, uint32 byte_size, int32 type_id
        meta.align_stream(4)
        meta.write_long(path_id)
        meta.write_long(byte_start)
        meta.write_u_int(len(raw))
        meta.write_int(tidx)

    meta.write_int(0)  # script_types count
    meta.write_int(0)  # externals count
    meta.write_int(0)  # ref_types count
    meta.write_string_to_null("")  # user_information

    meta_bytes = meta.bytes
    header_size = 48  # v22 header (big-endian)
    data_offset = (header_size + len(meta_bytes) + 15) & ~15
    file_size = data_offset + len(data)

    hdr = EndianBinaryWriter(endian=">")
    hdr.write_u_int(0)              # old metadataSize
    hdr.write_u_int(0)              # old fileSize
    hdr.write_u_int(SF_VERSION)     # version = 22
    hdr.write_u_int(0)              # old dataOffset
    hdr.write_boolean(False)        # bigEndian = false
    hdr.write_bytes(b"\x00\x00\x00")
    hdr.write_u_int(len(meta_bytes))
    hdr.write_long(file_size)
    hdr.write_long(data_offset)
    hdr.write_long(0)               # unknown
    assert len(hdr.bytes) == header_size

    out = bytearray(hdr.bytes)
    out.extend(meta_bytes)
    while len(out) < data_offset:
        out.append(0)
    out.extend(data)
    return bytes(out)


def build_unityfs(cab_name: str, sf_bytes: bytes) -> bytes:
    """Wrap a SerializedFile in an uncompressed UnityFS v7 AssetBundle."""
    # BlocksInfo: 16-byte hash (0), 1 block, 1 directory node
    bi = EndianBinaryWriter(endian=">")
    bi.write_bytes(b"\x00" * 16)
    bi.write_int(1)  # block count
    bi.write_u_int(len(sf_bytes))   # uncompressed
    bi.write_u_int(len(sf_bytes))   # compressed
    bi.write_u_short(0)             # flags = uncompressed
    bi.write_int(1)  # node count
    bi.write_long(0)                # offset
    bi.write_long(len(sf_bytes))    # size
    bi.write_u_int(4)               # flags = serialized file
    bi.write_string_to_null(cab_name)
    bi_bytes = bi.bytes

    # Bundle header
    flags = 0x40  # uncompressed blocks info, inline before data
    hdr = EndianBinaryWriter(endian=">")
    hdr.write_string_to_null("UnityFS")
    hdr.write_u_int(7)
    hdr.write_string_to_null("5.x.x")
    hdr.write_string_to_null(UNITY_VER)
    size_pos = len(hdr.bytes)
    hdr.write_long(0)               # placeholder total size
    hdr.write_u_int(len(bi_bytes))  # compressed blocksInfo size
    hdr.write_u_int(len(bi_bytes))  # uncompressed blocksInfo size
    hdr.write_u_int(flags)
    # UnityFS v7 aligns blocksInfo to 16 bytes
    pad = (16 - (len(hdr.bytes) % 16)) % 16
    hdr.write_bytes(b"\x00" * pad)

    out = bytearray(hdr.bytes)
    out.extend(bi_bytes)
    out.extend(sf_bytes)
    struct.pack_into(">Q", out, size_pos, len(out))
    return bytes(out)


def compile_hlsl(work: Path) -> tuple:
    for fn in ("compile_planet.c", "SolidPlanet.hlsl"):
        shutil.copy2(SHADERS / fn, work / fn)
    cc = [
        "clang", "-target", "x86_64-pc-windows-msvc", "-O2", "-ffreestanding",
        "-fno-stack-protector", "-isystem", "/usr/include/wine/windows",
        "-isystem", "/usr/include/wine/msvcrt",
        "-c", str(work / "compile_planet.c"), "-o", str(work / "compile_planet.o"),
    ]
    ld = [
        "lld-link", "/nodefaultlib", "/libpath:/usr/lib/wine/x86_64-windows",
        "/subsystem:console", "/entry:mainCRTStartup",
        f"/out:{work / 'compile_planet.exe'}", str(work / "compile_planet.o"),
        "libkernel32.a", "libucrtbase.a", "libd3dcompiler.a",
    ]
    subprocess.run(cc, check=True)
    subprocess.run(ld, check=True)
    env = dict(os.environ, WINEDEBUG="-all")
    env.setdefault("WINEPREFIX", "/tmp/fo-atm/prefix" if Path("/tmp/fo-atm/prefix").is_dir()
                   else str(Path.home() / ".cache/radiance-compiler"))
    res = subprocess.run(["wine", "compile_planet.exe"], cwd=work, env=env,
                         capture_output=True, text=True, timeout=90)
    if res.returncode != 0:
        sys.stderr.write(res.stdout + res.stderr)
        raise subprocess.CalledProcessError(res.returncode, res.args)
    return (
        (work / "sp_vs.dxbc").read_bytes(),
        (work / "sp_ps_clouds.dxbc").read_bytes(),
        (work / "sp_ps_noclouds.dxbc").read_bytes(),
    )


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("-o", "--output", type=Path, required=True)
    args = ap.parse_args()

    with tempfile.TemporaryDirectory() as td:
        vs, ps_c, ps_nc = compile_hlsl(Path(td))
    print(f"Compiled SolidPlanet.hlsl: vs={len(vs)}B psClouds={len(ps_c)}B psNoClouds={len(ps_nc)}B")

    comp_blob, decomp_len = build_shader_blob(vs, ps_c, ps_nc)
    tt_sh = Tpk.get_typetree_node(48, UNITY_TUPLE)
    tt_ab = Tpk.get_typetree_node(142, UNITY_TUPLE)

    def encode(tree, tt):
        w = EndianBinaryWriter(endian="<")
        TypeTreeHelper.write_typetree(tree, tt, w)
        return w.bytes

    sh_opaque = encode(build_shader_dict("Radiance/SolidPlanet", 1.0, comp_blob, decomp_len), tt_sh)
    sh_fade = encode(build_shader_dict("Radiance/SolidPlanetFade", 0.0, comp_blob, decomp_len), tt_sh)

    ab_dict = {
        "m_Name": "radiance_solidplanet",
        "m_PreloadTable": [],
        "m_Container": [
            ("assets/radiance/solidplanet.shader", {"preloadIndex": 0, "preloadSize": 0, "asset": {"m_FileID": 0, "m_PathID": 2}}),
            ("assets/radiance/solidplanetfade.shader", {"preloadIndex": 0, "preloadSize": 0, "asset": {"m_FileID": 0, "m_PathID": 3}}),
        ],
        "m_MainAsset": {"preloadIndex": 0, "preloadSize": 0, "asset": {"m_FileID": 0, "m_PathID": 0}},
        "m_RuntimeCompatibility": 1,
        "m_AssetBundleName": "radiance_solidplanet",
        "m_Dependencies": [],
        "m_IsStreamedSceneAssetBundle": False,
        "m_ExplicitDataLayout": 1,
        "m_PathFlags": 0,
        "m_SceneHashes": [],
    }
    ab_bytes = encode(ab_dict, tt_ab)

    sf = build_serialized_file([
        (1, 142, 0, ab_bytes),
        (2, 48, 1, sh_opaque),
        (3, 48, 1, sh_fade),
    ])
    bundle = build_unityfs("CAB-radiancesolidplanet0000000000", sf)

    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_bytes(bundle)

    # Round-trip verify with UnityPy
    check = UnityPy.load(bundle)
    found = {}
    for o in check.objects:
        if o.type.name == "Shader":
            t = o.read_typetree()
            zw = t["m_ParsedForm"]["m_SubShaders"][0]["m_Passes"][0]["m_State"]["zWrite"]["val"]
            found[t["m_Name"]] = zw
    assert found == {"Radiance/SolidPlanet": 1.0, "Radiance/SolidPlanetFade": 0.0}, found
    print(f"Wrote {args.output} ({len(bundle)} bytes) verified={found}")


if __name__ == "__main__":
    main()
