#!/usr/bin/env python3
"""Generate finite-disk Lorenz-Mie phase tables for Telios and N31.

Retains the Telios particle size prior (Wolff et al. 2009; Tomasko et al. 1999;
Ockert-Bell et al. 1997) with a modified-gamma size distribution:
  r_eff = 1.5 um, v_eff = 0.3, spherical grains (Babinet diffraction peak
  is preserved for irregular grains; the sharp spherical 180 deg glory is
  slightly stronger than real irregular dust).

Outputs a 256 x 4 float32 binary table (R=680nm, G=550nm, B=440nm, A=0)
parameterized uniformly in u = sin(theta / 2) = sqrt(0.5 * (1 - cos(theta)))
so the narrow forward diffraction lobe gets high angular resolution.
Above 120 deg, coherent spherical rainbow/glory interference peaks are
replaced smoothly by a gentle rough-grain backscatter rise (1.35x relative
to 120 deg), approximating randomly oriented irregular mineral dust
(Pollack & Cuzzi 1980; Volten et al. 2001) before averaging over Noren’s disk.
Each channel is normalized so integral P(theta) dOmega = 1 (units: sr^-1),
matching Bruneton's phase function convention in Shaders/Bloom.hlsl.
"""
import math
import pathlib
import struct
import sys

SAMPLES = 256
PROFILES = {
    "telios": {
        # Grey silicate analogue. SCIENCE.md separates this optical prior
        # from the measured biome texture means used for ground reflection.
        "out": "TeliosMie.bin",
        "r_eff": 1.5,
        "v_eff": 0.3,
        "dr": 0.08,
        "r_max": 8.0,
        "bands": (
            ("R", 0.680, complex(1.52, 0.0020)),
            ("G", 0.550, complex(1.52, 0.0022)),
            ("B", 0.440, complex(1.52, 0.0025)),
        ),
    },
    # Saharan-like mineral dust (Dubovik et al. 2002 AERONET; Di Biagio et al. 2019).
    "n31": {
        "out": "N31Mie.bin",
        "r_eff": 1.5,
        "v_eff": 0.4,
        "dr": 0.04,
        "r_max": 14.0,
        "bands": (
            ("R", 0.680, complex(1.52, 0.0010)),
            ("G", 0.550, complex(1.52, 0.0025)),
            ("B", 0.440, complex(1.52, 0.0050)),
        ),
    },
}
BANDS = PROFILES["telios"]["bands"]
R_EFF = PROFILES["telios"]["r_eff"]
V_EFF = PROFILES["telios"]["v_eff"]


def mie_ab(nmax, m, x):
    nmx = int(max(nmax, abs(m * x)) + 16)
    d = [0j] * (nmx + 1)
    mx = m * x
    for n in range(nmx - 1, 0, -1):
        d[n] = (n + 1) / mx - 1.0 / (d[n + 1] + (n + 1) / mx)
    psi0, psi1 = math.cos(x), math.sin(x)
    chi0, chi1 = -math.sin(x), math.cos(x)
    a, b = [], []
    for n in range(1, nmax + 1):
        psi = (2 * n - 1) / x * psi1 - psi0
        chi = (2 * n - 1) / x * chi1 - chi0
        xi = complex(psi, -chi)
        dn = d[n]
        a.append(((dn / m + n / x) * psi - psi1) / ((dn / m + n / x) * xi - complex(psi1, -chi1)))
        b.append(((m * dn + n / x) * psi - psi1) / ((m * dn + n / x) * xi - complex(psi1, -chi1)))
        psi0, psi1 = psi1, psi
        chi0, chi1 = chi1, chi
    return a, b


def mie_single(m, x, mus):
    nmax = int(x + 4.0 * (x ** (1.0 / 3.0)) + 2.0)
    a, b = mie_ab(nmax, m, x)
    qext = qsca = gsum = 0.0
    for n in range(1, nmax + 1):
        an, bn = a[n - 1], b[n - 1]
        qext += (2 * n + 1) * (an.real + bn.real)
        qsca += (2 * n + 1) * (abs(an) ** 2 + abs(bn) ** 2)
        if n < nmax:
            an1, bn1 = a[n], b[n]
            gsum += n * (n + 2) / (n + 1) * (an * an1.conjugate() + bn * bn1.conjugate()).real
        gsum += (2 * n + 1) / (n * (n + 1)) * (an * bn.conjugate()).real
    qext *= 2.0 / (x * x)
    qsca *= 2.0 / (x * x)
    g = 4.0 / (x * x * qsca) * gsum
    norm = math.pi * x * x * qsca
    p = []
    for mu in mus:
        pi0, pi1 = 0.0, 1.0
        s1 = s2 = 0j
        for n in range(1, nmax + 1):
            t = (2 * n + 1) / (n * (n + 1))
            tau = n * mu * pi1 - (n + 1) * pi0
            an, bn = a[n - 1], b[n - 1]
            s1 += t * (an * pi1 + bn * tau)
            s2 += t * (an * tau + bn * pi1)
            pi_new = ((2 * n + 1) * mu * pi1 - (n + 1) * pi0) / n
            pi0, pi1 = pi1, pi_new
        p.append(0.5 * (abs(s1) ** 2 + abs(s2) ** 2) / norm)
    return qext, qsca, g, p


def integrate_size_dist(lam_um, m, mus, r_eff=None, v_eff=None, dr=0.08, r_max=8.0):
    if r_eff is None:
        r_eff = R_EFF
    if v_eff is None:
        v_eff = V_EFF
    alpha = (1.0 - 3.0 * v_eff) / v_eff
    b = r_eff * v_eff
    cext = csca = cg = 0.0
    p_acc = [0.0] * len(mus)
    r = 0.06
    while r <= r_max:
        w = (r ** alpha) * math.exp(-r / b) * dr
        area = math.pi * r * r
        qe, qs, g, p = mie_single(m, 2.0 * math.pi * r / lam_um, mus)
        cext += w * area * qe
        csca += w * area * qs
        cg += w * area * qs * g
        for i in range(len(mus)):
            p_acc[i] += w * area * qs * p[i]
        r += dr
    p_norm = [v / csca for v in p_acc]
    # Check exact solid-angle normalization: dOmega = 2*pi*sin(theta)*dtheta = 8*pi*u*du
    du = 1.0 / (len(mus) - 1)
    integral = 0.0
    for i in range(len(mus) - 1):
        u0 = i * du
        u1 = (i + 1) * du
        integral += 0.5 * (p_norm[i] * u0 + p_norm[i + 1] * u1) * 8.0 * math.pi * du
    return cext, csca, csca / cext, cg / csca, p_norm, integral


def suppress_spherical_glory(p_norm, mus, theta_start=120.0, back_ratio=1.35, blend_deg=15.0):
    """Replace coherent spherical rainbow/glory peaks (>120 deg) with a gentle
    irregular-dust backscatter rise (Volten et al. 2001; Pollack & Cuzzi 1980)."""
    thetas = [math.degrees(math.acos(max(-1.0, min(1.0, mu)))) for mu in mus]
    i_ref = min(range(len(thetas)), key=lambda i: abs(thetas[i] - theta_start))
    th0 = thetas[i_ref]
    p_ref = p_norm[i_ref]
    out = list(p_norm)
    for i in range(i_ref + 1, len(thetas)):
        t = (thetas[i] - th0) / (180.0 - th0)
        target = p_ref * (1.0 + (back_ratio - 1.0) * (math.sin(0.5 * math.pi * t) ** 2))
        w = min(1.0, (thetas[i] - th0) / blend_deg)
        w = w * w * (3.0 - 2.0 * w)
        out[i] = p_norm[i] * (1.0 - w) + target * w
    # Exact solid-angle normalization and updated asymmetry parameter g.
    du = 1.0 / (len(mus) - 1)
    integral = g_new = 0.0
    for i in range(len(mus) - 1):
        u0, u1 = i * du, (i + 1) * du
        ds = 8.0 * math.pi * du
        integral += 0.5 * (out[i] * u0 + out[i + 1] * u1) * ds
        g_new += 0.5 * (out[i] * mus[i] * u0 + out[i + 1] * mus[i + 1] * u1) * ds
    return [v / integral for v in out], integral, g_new / integral


# Match StellarDisk.BakedAngularRadius and Bruneton/generate.cpp.
NOREN_RADIUS = math.asin(math.sqrt(1361.0 / 5.670374419e-8) / 3350**2)


def disk_average(phase, radius=NOREN_RADIUS, rings=16, spokes=32):
    """Average a uniform stellar disk in solid angle, using axial symmetry."""
    # Equal intervals of cos(rho) give equal-area rings. Only half of each
    # ring is needed since the scattering angle depends on cos(azimuth).
    offsets = []
    for j in range(rings):
        c = 1 - (1 - math.cos(radius)) * (j + 0.5) / rings
        s = math.sqrt(1 - c*c)
        for k in range(spokes):
            offsets.append((c, s * math.cos(math.pi * (k + 0.5) / spokes)))

    last = len(phase) - 1
    out = []
    for i in range(SAMPLES):
        mu = 1 - 2 * (i / (SAMPLES - 1))**2
        sine = math.sqrt(1 - mu*mu)
        total = 0.0
        for c, x in offsets:
            cos_angle = mu*c + sine*x
            index = last * math.sqrt(max(0, min(1, (1 - cos_angle)*0.5)))
            lo = min(int(index), last - 1)
            total += phase[lo] + (index - lo) * (phase[lo+1] - phase[lo])
        out.append(total / len(offsets))
    return out


def solid_angle_integral(p):
    # Integrate the shader's piecewise linear interpolant times 8*pi*u.
    return 8 * math.pi / (6 * (len(p)-1)**2) * sum(
        (3*i+1)*a + (3*i+2)*b for i, (a, b) in enumerate(zip(p, p[1:])))


def main():
    args = sys.argv[1:]
    profile_name = "telios"
    if args and args[0] in PROFILES:
        profile_name = args.pop(0)
    cfg = PROFILES[profile_name]
    out_path = pathlib.Path(args[0]) if args else (
        pathlib.Path(__file__).resolve().parent.parent / "Bruneton" / cfg["out"]
    )
    print(f"Profile '{profile_name}': r_eff={cfg['r_eff']} um, v_eff={cfg['v_eff']}, "
          f"dr={cfg['dr']} um, r_max={cfg['r_max']} um")
    # Resolve sub-texel changes across the disk before downsampling.
    intervals = 4 * (SAMPLES - 1)
    mus = []
    for i in range(intervals + 1):
        u = i / intervals
        mus.append(1.0 - 2.0 * u * u)

    results = {}
    for name, lam, m in cfg["bands"]:
        ce, cs, w0, g, p, norm = integrate_size_dist(
            lam, m, mus, r_eff=cfg["r_eff"], v_eff=cfg["v_eff"],
            dr=cfg["dr"], r_max=cfg["r_max"])
        if abs(norm - 1.0) > 0.01:
            raise ValueError(f"Channel {name} failed spherical normalization: {norm}")
        p_irr, irr_norm, g_irr = suppress_spherical_glory(p, mus)
        averaged = disk_average(p_irr)
        energy = solid_angle_integral(averaged)
        if not 0.99 < energy < 1.01:
            raise ValueError(f"Unexpected disk integral {energy}")
        results[name] = (ce, cs, w0, g_irr, averaged, energy)
        print(f"{name} ({int(lam*1000)}nm): Cext={ce:.4e} omega0={w0:.4f} "
              f"g={g:.4f}->{g_irr:.4f} disk P(0)={averaged[0]/energy:.3f} P(180)={averaged[-1]/energy:.4f} "
              f"sph_int={norm:.5f} irr_int={irr_norm:.5f}")

    angstrom = -math.log(results["B"][0] / results["R"][0]) / math.log(0.440 / 0.680)
    print(f"Angstrom (440-680 nm) = {angstrom:.4f}")
    print(f"Cext ratios (B,G,R vs 550): "
          f"{results['B'][0]/results['G'][0]:.4f}, 1.0000, {results['R'][0]/results['G'][0]:.4f}")

    # Re-normalize each channel precisely to 1.0 to remove tiny quadrature residual.
    buf = bytearray()
    for i in range(SAMPLES):
        r = results["R"][4][i] / results["R"][5]
        g = results["G"][4][i] / results["G"][5]
        b = results["B"][4][i] / results["B"][5]
        buf += struct.pack("<4f", r, g, b, 0.0)
    out_path.write_bytes(buf)
    print(f"Wrote {out_path} ({len(buf)} bytes)")


if __name__ == "__main__":
    main()
