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
MU_S_MIN = -0.2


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
        u_mu = 0.5 - 0.5 * (d_max - d) / np.maximum(d_max - d_min, 1e-6)
    else:
        d = -p + np.sqrt(np.maximum(0.0, p * p))
        u_mu = 0.5 + 0.5 * d / (2.0 * H)
    # Bruneton u_mu_s mapping
    d_s = np.sqrt(np.maximum(0.0, R * R * (mu_s * mu_s - 1.0) + T * T)) - R * mu_s
    d_s_min = T - R
    d_s_max = H
    a = (d_s - d_s_min) / np.maximum(d_s_max - d_s_min, 1e-6)
    D = np.sqrt(np.maximum(0.0, R * R * (MU_S_MIN * MU_S_MIN - 1.0) + T * T)) - R * MU_S_MIN
    A = (D - d_s_min) / np.maximum(d_s_max - d_s_min, 1e-6)
    u_ms = np.maximum(1.0 - a / A, 0.0) / (1.0 + a)
    u_nu = 0.5 * (nu + 1.0)
    # Texture layout: (nu_slices*8 = 32? -> 32=nu_r? Actually Bruneton packs u_nu*8 + u_mu_s in x=256!)
    n_nu = 8
    tx = u_nu * (n_nu - 1)
    idx = np.floor(tx).astype(int)
    frac = (tx - idx)[..., None]
    u0 = (idx + np.clip(u_ms, 0.0, 1.0)) / n_nu
    u1 = (np.minimum(idx + 1, n_nu - 1) + np.clip(u_ms, 0.0, 1.0)) / n_nu
    s0 = trilerp3d(sc, u0, u_mu, 1.0)
    s1 = trilerp3d(sc, u1, u_mu, 1.0)
    return s0 * (1 - frac) + s1 * frac


def to_gamma_norm(lin_rgb):
    avg = np.maximum(lin_rgb, 0.0)
    g = np.where(avg <= 0.0031308, 12.92 * avg, 1.055 * (avg ** (1.0 / 2.4)) - 0.055)
    y = g @ np.array([0.2126, 0.7152, 0.0722])
    return g / max(y, 1e-9)


def compute_profile(directory: Path, albedo_rgb=(0.345, 0.156, 0.072), g_mie=0.72, star_rgb=(1.542, 1.000, 0.433)):
    tr, sc, sky = load_tables(directory)
    # All arrays are in (R=680nm, G=550nm, B=440nm) order matching N31.bin.
    albedo = np.array(albedo_rgb, dtype=np.float64)
    star = np.array(star_rgb, dtype=np.float64)

    # Sample the unit sphere facing observer at distance 20400 km (same geometry as n31_colour.py)
    dist = 20400.0
    n_grid = 240
    ys, xs = np.mgrid[-1:1:n_grid*1j, -1:1:n_grid*1j]
    rho = np.hypot(xs, ys)
    mask = rho < 0.995
    # Sphere normal toward observer (+Z)
    nx = xs[mask]
    ny = ys[mask]
    nz = np.sqrt(np.maximum(0.0, 1.0 - nx * nx - ny * ny))
    mu_view = nz  # outgoing cosine at surface

    # Ray direction from observer (0,0,dist) to surface point (R*nx, R*ny, R*nz)
    dx = R * nx
    dy = R * ny
    dz = R * nz - dist
    dlen = np.sqrt(dx * dx + dy * dy + dz * dz)
    dx, dy, dz = dx / dlen, dy / dlen, dz / dlen

    # Viewing angle at top of atmosphere along ray
    mu_top = dz * nz + dx * nx + dy * ny  # approx -dot(dir, n) at sphere
    mu_top = -np.clip(dx * nx + dy * ny + dz * nz, 0.01, 1.0)

    # Ground transmittance toward observer
    tr_view = transmittance_to_space(tr, R, mu_view)

    # Ratio for Mie extrapolation matching Bloom.hlsl aerosols(s)
    # Using exact spectral ratio from v5/M3.2V generate.cpp: (1, 0.451432, 0.18905)
    mie_ratio = np.array([1.0, 0.451432, 0.18905])

    rows = []
    for phase_deg in (0, 45, 90, 125):
        ph = math.radians(phase_deg)
        sx, sy, sz = math.sin(ph), 0.0, math.cos(ph)
        mu_s = np.clip(nx * sx + ny * sy + nz * sz, -1.0, 1.0)
        nu = np.clip(dx * sx + dy * sy + dz * sz, -1.0, 1.0)

        # Direct sunlight at surface (transmittance * max(0, mu_s))
        tr_sun = transmittance_to_space(tr, R, np.maximum(mu_s, 0.0))
        direct = tr_sun * np.maximum(mu_s, 0.0)[..., None] * star

        # Indirect sky irradiance from N31Sky.bin (row 0 = ground, u = 0.5 + 0.5*mu_s)
        indirect = bilerp2d(sky, 0.5 + 0.5 * mu_s, np.zeros_like(mu_s))[..., :3]

        # Reflected desert surface radiance (Lambertian albedo / pi * (direct + indirect))
        ground_rad = (albedo / math.pi) * (direct + indirect)

        # Atmospheric in-scattering from TOA to surface
        s_raw = scattering_top(sc, -mu_view, mu_s, nu, ground=True)
        ray_phase = 0.0596831037 * (1.0 + nu * nu)
        mie_phase = ray_phase * 2.0 * (1.0 - g_mie * g_mie) / (
            (2.0 + g_mie * g_mie) * np.maximum(1.0 + g_mie * g_mie - 2.0 * g_mie * nu, 0.04) ** 1.5
        )
        mie = s_raw[..., :3] * (s_raw[..., 3:4] / np.maximum(s_raw[..., 0:1], 1e-6)) * mie_ratio
        scat = np.maximum(0.0, s_raw[..., :3] * ray_phase[..., None] + mie * mie_phase[..., None])

        radiance = ground_rad * tr_view + scat
        # Keep lit pixels in weighted mean (same as orbital disk integration)
        weights = np.ones_like(mu_view)
        row = []
        for lo, hi in [(0, 1), (0, 0.2), (0.2, 0.4), (0.4, 0.6), (0.6, 0.8), (0.8, 1.0)]:
            m = (mu_view >= lo) & (mu_view < hi)
            if not np.any(m):
                row.append(row[-1] if row else np.array([1.0, 1.0, 1.0]))
            else:
                avg = np.average(radiance[m], axis=0, weights=weights[m])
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
