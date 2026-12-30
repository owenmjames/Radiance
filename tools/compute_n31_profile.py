#!/usr/bin/env python3
"""Analytically compute ReflectedColour.Profile from Bruneton N31.bin + N31Sky.bin.

Integrates the sunlit N31 sphere (transmitted desert albedo + 4-order scattering)
over viewing cosine annuli and phase knots (0, 45, 90, 125 deg), matching the
format of tools/n31_colour.py without requiring manual in-game screenshots.
"""
import math
import sys
from pathlib import Path
import numpy as np

R = 6360.0
T = 6460.0
H2 = (T - R) * (T + R)
H = math.sqrt(H2)
MU_S_MIN = -0.5  # cos(120 deg), as in generate.cpp and Bloom.hlsl


def load_tables(directory: Path):
    n31 = np.fromfile(directory / "N31.bin", dtype=np.float16).astype(np.float64)
    tr = n31[: 256 * 64 * 4].reshape(64, 256, 4)
    sc = n31[256 * 64 * 4 :].reshape(32, 128, 256, 4)
    sky = np.fromfile(directory / "N31Sky.bin", dtype=np.float16).astype(np.float64).reshape(16, 64, 4)
    return tr, sc, sky


def bilerp2d(tex, u, v):
    h, w, _ = tex.shape
    x = np.clip(u, 0.0, 1.0) * (w - 1)
    y = np.clip(v, 0.0, 1.0) * (h - 1)
    x0 = np.floor(x).astype(int)
    y0 = np.floor(y).astype(int)
    x1 = np.minimum(x0 + 1, w - 1)
    y1 = np.minimum(y0 + 1, h - 1)
    fx = (x - x0)[..., None]
    fy = (y - y0)[..., None]
    return (
        tex[y0, x0] * (1 - fx) * (1 - fy)
        + tex[y0, x1] * fx * (1 - fy)
        + tex[y1, x0] * (1 - fx) * fy
        + tex[y1, x1] * fx * fy
    )


def trilerp3d(tex, u, v, wcoord):
    d, h, w, _ = tex.shape
    x = np.clip(u, 0.0, 1.0) * (w - 1)
    y = np.clip(v, 0.0, 1.0) * (h - 1)
    z = np.clip(wcoord, 0.0, 1.0) * (d - 1)
    x0, y0, z0 = np.floor(x).astype(int), np.floor(y).astype(int), np.floor(z).astype(int)
    x1, y1, z1 = np.minimum(x0 + 1, w - 1), np.minimum(y0 + 1, h - 1), np.minimum(z0 + 1, d - 1)
    fx, fy, fz = (x - x0)[..., None], (y - y0)[..., None], (z - z0)[..., None]
    c00 = tex[z0, y0, x0] * (1 - fx) + tex[z0, y0, x1] * fx
    c01 = tex[z0, y1, x0] * (1 - fx) + tex[z0, y1, x1] * fx
    c10 = tex[z1, y0, x0] * (1 - fx) + tex[z1, y0, x1] * fx
    c11 = tex[z1, y1, x0] * (1 - fx) + tex[z1, y1, x1] * fx
    c0 = c00 * (1 - fy) + c01 * fy
    c1 = c10 * (1 - fy) + c11 * fy
    return c0 * (1 - fz) + c1 * fz


def transmittance_to_space(tr, r, mu):
    rho = np.sqrt(np.maximum(0.0, (r - R) * (r + R)))
    d = np.sqrt(np.maximum(0.0, r * r * (mu * mu - 1.0) + T * T)) - r * mu
    d_min = T - r
    d_max = rho + H
    x_mu = (d - d_min) / np.maximum(d_max - d_min, 1e-6)
    x_r = rho / H
    return bilerp2d(tr, x_mu, x_r)[..., :3]


def scattering_top(sc, mu_view, mu_s, nu, ground=True):
    # Camera at top of atmosphere r = T (rho = H, u_r = 1.0)
    r = T
    p = r * mu_view
    rho = H
    if ground:
        d = -p - np.sqrt(np.maximum(0.0, p * p - H2))
        d_min = T - R
        d_max = H
        # The two halves of the 128-row axis each have 64 sample centres.
        u_mu = (63 - 63 * (d - d_min) / (d_max - d_min)) / 127
    else:
        d = -p + np.abs(p)
        u_mu = (64 + 63 * d / (2 * H)) / 127
    # Bruneton u_mu_s mapping
    d_s = np.sqrt(np.maximum(0.0, R * R * (mu_s * mu_s - 1.0) + T * T)) - R * mu_s
    d_s_min = T - R
    d_s_max = H
    a = (d_s - d_s_min) / np.maximum(d_s_max - d_s_min, 1e-6)
    D = np.sqrt(np.maximum(0.0, R * R * (MU_S_MIN * MU_S_MIN - 1.0) + T * T)) - R * MU_S_MIN
    A = (D - d_s_min) / np.maximum(d_s_max - d_s_min, 1e-6)
    u_ms = np.maximum(1.0 - a / A, 0.0) / (1.0 + a)
    u_nu = 0.5 * (nu + 1.0)
    # Each nu slice has exactly 32 texels. trilerp3d scales by 255.
    tx = np.clip(u_nu, 0, 1) * 7
    idx = np.floor(tx).astype(int)
    frac = (tx - idx)[..., None]
    column = 31 * np.clip(u_ms, 0, 1)
    u0 = (32 * idx + column) / 255
    u1 = (32 * np.minimum(idx + 1, 7) + column) / 255
    s0 = trilerp3d(sc, u0, u_mu, 1.0)
    s1 = trilerp3d(sc, u1, u_mu, 1.0)
    return s0 * (1 - frac) + s1 * frac


def to_gamma_norm(lin_rgb):
    avg = np.maximum(lin_rgb, 0.0)
    g = np.where(avg <= 0.0031308, 12.92 * avg, 1.055 * (avg ** (1.0 / 2.4)) - 0.055)
    y = g @ np.array([0.2126, 0.7152, 0.0722])
    return g / max(y, 1e-9)


def compute_profile(directory: Path, albedo_rgb=(0.345, 0.156, 0.072), g_mie=0.7397, star_rgb=(1.542, 1.000, 0.433)):
    tr, sc, sky = load_tables(directory)
    mie_lut_path = directory / "N31Mie.bin"
    mie_lut = np.fromfile(mie_lut_path, dtype=np.float32).reshape(256, 4)[:, :3] if mie_lut_path.exists() else None
    # All arrays are in (R=680nm, G=550nm, B=440nm) order matching N31.bin.
    albedo = np.array(albedo_rgb, dtype=np.float64)
    star = np.array(star_rgb, dtype=np.float64)

    # Midpoint quadrature in solid angle at the observer. Intersect
    # the same ray with each sphere, using its own normal for each LUT.
    dist = 20400.0
    radial, azimuth = np.mgrid[0:240, 0:240].reshape(2, -1)
    cap = 1 - math.sqrt(1 - (R / dist) ** 2)
    dz = -1 + (radial + 0.5) * cap / 240
    phi = (azimuth + 0.5) * (2 * math.pi / 240)
    sin_theta = np.sqrt(1 - dz * dz)
    dx = sin_theta * np.cos(phi)
    impact = dist * sin_theta
    def intersect(radius):
        chord = np.sqrt(radius * radius - impact * impact)
        distance = -dist * dz - chord
        # The star lies in the xz plane, so no y component is needed.
        return dx * distance / radius, (dist + dz * distance) / radius, chord / radius

    nx, nz, mu_view = intersect(R)
    top_x, top_z, mu_top = intersect(T)

    # Ground transmittance toward observer
    tr_view = transmittance_to_space(tr, R, mu_view)

    # Ratio for Mie extrapolation matching Bloom.hlsl aerosols(s)
    # Using exact spectral ratio from N31 Mie generate.cpp: (1, 0.396235, 0.144028)
    mie_ratio = np.array([1.0, 0.396235, 0.144028])

    rows = []
    for phase_deg in (0, 45, 90, 125):
        ph = math.radians(phase_deg)
        sx, sz = math.sin(ph), math.cos(ph)
        mu_s = np.clip(nx * sx + nz * sz, -1.0, 1.0)
        nu = np.clip(dx * sx + dz * sz, -1.0, 1.0)

        # Direct sunlight at surface (transmittance * max(0, mu_s))
        tr_sun = transmittance_to_space(tr, R, np.maximum(mu_s, 0.0))
        direct = tr_sun * np.maximum(mu_s, 0.0)[..., None] * star

        # Indirect sky irradiance from N31Sky.bin (row 0 = ground, u = 0.5 + 0.5*mu_s)
        indirect = bilerp2d(sky, 0.5 + 0.5 * mu_s, np.zeros_like(mu_s))[..., :3]

        # Reflected desert surface radiance (Lambertian albedo / pi * (direct + indirect))
        ground_rad = (albedo / math.pi) * (direct + indirect)

        # Atmospheric in-scattering from TOA to surface
        ms_top = np.clip(top_x * sx + top_z * sz, -1.0, 1.0)
        s_raw = scattering_top(sc, -mu_top, ms_top, nu)
        ray_phase = 0.0596831037 * (1.0 + nu * nu)
        if mie_lut is not None:
            u = np.sqrt(np.clip(0.5 * (1.0 - nu), 0.0, 1.0)) * 255.0
            i0 = np.minimum(254, np.floor(u).astype(int))
            frac = (u - i0)[..., None]
            mie_phase = mie_lut[i0] * (1.0 - frac) + mie_lut[i0 + 1] * frac
        else:
            mie_phase = (ray_phase * 2.0 * (1.0 - g_mie * g_mie) / (
                (2.0 + g_mie * g_mie) * np.maximum(1.0 + g_mie * g_mie - 2.0 * g_mie * nu, 0.04) ** 1.5
            ))[..., None]
        mie = s_raw[..., :3] * (s_raw[..., 3:4] / np.maximum(s_raw[..., 0:1], 1e-6)) * mie_ratio
        scat = np.maximum(0.0, s_raw[..., :3] * ray_phase[..., None] + mie * mie_phase)

        radiance = ground_rad * tr_view + scat
        row = []
        for lo, hi in [(0, 1), (0, 0.2), (0.2, 0.4), (0.4, 0.6), (0.6, 0.8), (0.8, 1.0)]:
            m = (mu_view >= lo) & (mu_view < hi)
            if not np.any(m):
                row.append(row[-1] if row else np.array([1.0, 1.0, 1.0]))
            else:
                avg = radiance[m].mean(axis=0)
                row.append(to_gamma_norm(avg))
        rows.append((phase_deg, row))
    return rows


if __name__ == "__main__":
    folder = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).resolve().parent.parent / "Bruneton"
    star = tuple(float(x) for x in sys.argv[2:5]) if len(sys.argv) >= 5 else (1.542, 1.000, 0.433)
    rows = compute_profile(folder, star_rgb=star)
    print(f"# Analytical N31 Profile from {folder} (star_rgb={star})")
    for deg, row in rows:
        s = " | ".join(" ".join(f"{v:.3f}" for v in c) for c in row)
        print(f"p{deg:3d} {s}")
