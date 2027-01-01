using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.Rendering;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        [DllImport("RadianceBloom")] private static extern int OrbitNewDepth(IntPtr tex,IntPtr depth,byte[] lut,int size,out IntPtr state);
        [DllImport("RadianceBloom")] private static extern int OrbitSetAtmo(IntPtr state,float[] vals);
        [DllImport("RadianceBloom")] private static extern int OrbitSetMiePhase(IntPtr state,float[] rgba,int count);
        [DllImport("RadianceBloom")] private static extern IntPtr OrbitCallback();
        [DllImport("RadianceBloom")] private static extern IntPtr OrbitQueue40(IntPtr state,float[] values);
        [DllImport("RadianceBloom")] private static extern void OrbitCancel(IntPtr frame);
        [DllImport("RadianceBloom")] private static extern void OrbitRelease(IntPtr state);
        [DllImport("RadianceBloom")] private static extern int OrbitStatus(IntPtr state);

        [DllImport("RadianceBloom")] private static extern IntPtr AirReserve40(IntPtr state,float[] values);
        [DllImport("RadianceBloom")] private static extern void AirDiscard(IntPtr ticket);
        [DllImport("RadianceBloom")] private static extern IntPtr AirOnceCallback();

        private ConfigEntry<bool> _useBruneton, _continuousAir, _physicalAir;
        private bool _compareAir, _unifiedFrame;
        private bool UnifiedLocal => _unifiedFrame && !_proxyAir;
        private bool UnifiedAir => _continuousAir.Value && (_physicalAir.Value != _compareAir);

        private sealed class AirState
        {
            public readonly AtmosphereProfile Profile;
            public readonly float[] AirData = new float[FrameFloats];
            public readonly IntPtr[] Tickets = new IntPtr[16];
            public readonly List<(Material material, int queue)> EarlyMaterials = new List<(Material, int)>(16);
            public IntPtr OrbitState;
            public CommandBuffer AirCommands, EarlyCommands;
            public Camera EarlyCamera;
            public int NextTicket;
            public float SharedLighting;
            public byte[] Transmit, SkyLight;
            public Renderer GroundSky, SpaceSky, Shell, Owner, OverrideOwner;
            public MeshFilter AirMesh;
            public GameObject SkyObject;
            public Shader LegacyShader;
            public MaterialPropertyBlock OldSky, FadeSky, OldOverride, DrawOverride;
            public readonly List<Renderer> HiddenForgeSky = new List<Renderer>(4);
            public bool ChangedSky, HidSky, HidShell, HidGround, HidGlobe;
            public bool ProxyAir, EarlyFarAir, InsideAir, TerrainDepth, UnifiedFrame;
            public bool ConfirmedOrbit, Failed, MissingLogged, Queued;
            public bool UseGroundLight, FarGroundLight;
            public float AirRadius, LastAirLog, GlobeOffsetKm, GlobeOpacity;
            public Vector3 ToGlobe;
            public int AirFrame = -1;
            public Color Indirect, SunFilter, GroundFilter;
            public float MeterDaylight, CloudMu = 1f, CloudWeight = 1f;
            public bool HasMiePhase;
            public float LastNightScale = -1f;
            public AirState(AtmosphereProfile profile) { Profile = profile; }
        }

        private int _targetSlot;
        private bool _vrManualAir;
        private readonly Dictionary<string, AirState>[] _airStateSlots = {
            new Dictionary<string, AirState>(),
            new Dictionary<string, AirState>(),
            new Dictionary<string, AirState>()
        };
        private Dictionary<string, AirState> _airStates => _airStateSlots[_targetSlot];
        private readonly List<Renderer> _forgeSkyRenderers = new List<Renderer>(8);
        private readonly List<AirState> _queuedAir = new List<AirState>(4);
        private AirState _localAir;

        private bool _savedFog, _insideAir, _skyQueued, _proxyAir;
        private Light _filteredStar;
        private Color _originalStar;
        private float? _beforeDiskLight;
        private CloudLighting _clouds;
        private float _cloudMu = 1f, _meterDaylight, _twilightWeight, _lastTwilightSun;
        private bool _probeChanged;
        private SphericalHarmonicsL2 _beforeSky;
        private ConfigEntry<float> _airGain, _globeGlint, _teliosGlobeGlint;
        private bool _stockOverride, _orbitFailed;
        private IntPtr _orbitCallback, _once;
        private IntPtr _orbitState;
        private readonly float[] _airData = new float[FrameFloats];
        private float _airNotice, _airRadius;
        private int _airView, _airFrame = -1;
        private static readonly string[] AirViews = {
            "Normal", "Input", "Transmittance", "Direct factor", "Sky factor",
            "Transmitted scene", "In-scattering", "Composite without pi", "Composite"
        };
        private readonly Vector3[] _viewCorners = new Vector3[4];
        private readonly Plane[] _orbitPlanes = new Plane[6];

        private AirState GetAirState(AtmosphereProfile profile)
        {
            if (!_airStates.TryGetValue(profile.Code, out var state))
            {
                state = new AirState(profile);
                _airStates[profile.Code] = state;
            }
            return state;
        }

        private void SetAirVector(int i, Vector3 v, float w = 0, float[] packet = null)
        {
            var data = packet ?? _airData;
            data[i] = v.x; data[i + 1] = v.y; data[i + 2] = v.z; data[i + 3] = w;
        }

        private void QueueBeforeAir(AirState s, Material material, int queue)
        {
            if (!material || material.renderQueue <= 2500) return;
            s.EarlyMaterials.Add((material, material.renderQueue));
            material.renderQueue = queue;
        }

        private void QueueBackgroundBodies(AirState s)
        {
            float d2 = s.ToGlobe.sqrMagnitude;
            float limb2 = Mathf.Max(0, d2 - s.AirRadius * s.AirRadius);
            Vector3 eye = _far.transform.position;
            foreach (var layer in _planetLighting.ProxyLayers)
            {
                if (!Drawable(layer) || layer == s.Owner) continue;
                var bounds = layer.bounds;
                Vector3 toBody = bounds.center - eye;
                float radius = bounds.extents.magnitude;
                float b2 = toBody.sqrMagnitude;
                if (b2 <= limb2 || Vector3.Dot(toBody, s.ToGlobe) <= 0) continue;
                float span = s.AirRadius * 1.02f * Mathf.Sqrt(b2) + radius * Mathf.Sqrt(d2);
                if (Vector3.Cross(toBody, s.ToGlobe).sqrMagnitude > span * span) continue;
                var material = layer.sharedMaterial;
                if (!material || material.renderQueue <= 2500) continue;
                QueueBeforeAir(s, material, material.renderQueue > 3000 ? 2452 : 2451);
            }
        }

        private bool EnsureOrbit(AirState s)
        {
            if (s.OrbitState != IntPtr.Zero) return true;
            if (s.Failed) return false;
            if (_orbitCallback == IntPtr.Zero) _orbitCallback = OrbitCallback();
            if (_orbitCallback == IntPtr.Zero) throw new InvalidOperationException("Missing orbit callback");
            if (!SystemInfo.usesReversedZBuffer) throw new NotSupportedException("Requires reversed depth.");

            string dir = Path.Combine(Path.GetDirectoryName(Info.Location), "RadianceBloom");
            string lutPath = Path.Combine(dir, s.Profile.LutFile);
            string skyPath = Path.Combine(dir, s.Profile.SkyFile);
            if (!File.Exists(lutPath) || !File.Exists(skyPath))
            {
                if (!s.MissingLogged)
                {
                    s.MissingLogged = true;
                    Logger.LogWarning($"Bruneton {s.Profile.DisplayName}: missing {s.Profile.LutFile} or {s.Profile.SkyFile} in RadianceBloom/; keeping stock sky.");
                }
                s.Failed = true;
                return false;
            }
            byte[] lut = File.ReadAllBytes(lutPath);
            s.SkyLight = File.ReadAllBytes(skyPath);
            if (s.SkyLight.Length != 8192 || lut.Length != 8519680)
                throw new InvalidDataException($"Invalid {s.Profile.DisplayName} scattering tables.");
            s.Transmit = new byte[256 * 64 * 8];
            Buffer.BlockCopy(lut, 0, s.Transmit, 0, s.Transmit.Length);
            if (_once == IntPtr.Zero) _once = AirOnceCallback();
            s.EarlyCommands = new CommandBuffer { name = $"Radiance before {s.Profile.Code} transparency" };
            Array.Resize(ref lut, lut.Length + s.SkyLight.Length);
            Buffer.BlockCopy(s.SkyLight, 0, lut, lut.Length - s.SkyLight.Length, s.SkyLight.Length);
            var depth = _world.GetNativeDepthBufferPtr();
            int hr = OrbitNewDepth(_world.GetNativeTexturePtr(), depth, lut, lut.Length, out s.OrbitState);
            if (hr < 0 || s.OrbitState == IntPtr.Zero)
                throw new InvalidOperationException($"{s.Profile.DisplayName} orbit setup failed 0x{hr:X8}");
            bool hasMiePhase = false;
            if (!string.IsNullOrEmpty(s.Profile.MiePhaseFile))
            {
                string miePath = Path.Combine(dir, s.Profile.MiePhaseFile);
                if (File.Exists(miePath))
                {
                    byte[] mieBytes = File.ReadAllBytes(miePath);
                    if (mieBytes.Length > 0 && (mieBytes.Length % 16) == 0)
                    {
                        float[] mieData = new float[mieBytes.Length / 4];
                        Buffer.BlockCopy(mieBytes, 0, mieData, 0, mieBytes.Length);
                        int hrMie = OrbitSetMiePhase(s.OrbitState, mieData, mieData.Length / 4);
                        if (hrMie >= 0) hasMiePhase = true;
                        else Logger.LogWarning($"Bruneton {s.Profile.DisplayName}: Mie phase LUT upload failed 0x{hrMie:X8}; using scalar HG.");
                    }
                    else
                    {
                        Logger.LogWarning($"Bruneton {s.Profile.DisplayName}: invalid {s.Profile.MiePhaseFile} size ({mieBytes.Length}); using scalar HG.");
                    }
                }
                else
                {
                    Logger.LogWarning($"Bruneton {s.Profile.DisplayName}: missing {s.Profile.MiePhaseFile}; using scalar HG.");
                }
            }
            s.HasMiePhase = hasMiePhase;
            float nightFactor = Mathf.Max(0f, _distantAmbient.Value / 0.008f);
            int hrAtmo = OrbitSetAtmo(s.OrbitState, s.Profile.ToConstantBuffer(hasMiePhase, nightFactor));
            if (hrAtmo < 0)
                throw new InvalidOperationException($"{s.Profile.DisplayName} atmo setup failed 0x{hrAtmo:X8}");
            s.LastNightScale = nightFactor;
            if (_liveProgram != null)
            {
                int hrLive = OrbitReload(s.OrbitState, _liveProgram, _liveProgram.Length);
                if (hrLive < 0)
                {
                    _liveProgram = null;
                    Logger.LogWarning($"Live shader rejected for {s.Profile.DisplayName} 0x{hrLive:X8}");
                }
            }
            s.AirCommands = new CommandBuffer { name = $"Radiance {s.Profile.Code} scattering" };
            return true;
        }

        // Backward-compatible helper used by Opposition.cs when _moonTarget is null.
        private void EnsureOrbit()
        {
            var s = GetAirState(AtmosphereProfile.N31);
            if (!EnsureOrbit(s)) throw new InvalidOperationException("N31 orbit renderer unavailable");
            _orbitState = s.OrbitState;
        }

        private bool PrepareAir(AtmosphereProfile profile, Renderer target, float globeOpacity, bool distant)
        {
            if (!_useBruneton.Value || _stockOverride || profile == null ||
                (!distant && !_continuousAir.Value && _binding.Altitude <= profile.LegacyMinKm * 1000f) ||
                QualitySettings.activeColorSpace != ColorSpace.Gamma) return false;
            var s = GetAirState(profile);
            if (s.Failed || s.Queued) return false;
            try
            {
                var sky = distant ? null : _binding.SpaceSky;
                bool continuous = !distant && _continuousAir.Value;
                if (!distant && !sky && !continuous) return false;
                var ground = continuous ? _binding.GroundSky : null;
                if (!ground) s.GroundSky = null;
                else if (!s.GroundSky || s.GroundSky.gameObject != ground) s.GroundSky = ground.GetComponent<MeshRenderer>();
                if (continuous && _binding.Altitude < 100000f && !s.GroundSky) return false;

                if (s.Owner != target || s.ProxyAir != distant || s.SkyObject != sky || (sky && !s.SpaceSky))
                {
                    s.ProxyAir = distant;
                    s.Owner = target;
                    s.SkyObject = sky;
                    s.SpaceSky = sky ? sky.GetComponent<MeshRenderer>() : null;
                    s.LegacyShader = s.SpaceSky && s.SpaceSky.sharedMaterial ? s.SpaceSky.sharedMaterial.shader : null;
                    if (s.LegacyShader && s.LegacyShader.name != "Atmosphere/SkyFromSpace") s.LegacyShader = null;
                    s.Shell = null;
                    if (s.Owner)
                    {
                        foreach (var r in s.Owner.GetComponentsInChildren<MeshRenderer>(true))
                        {
                            var m = r.sharedMaterial;
                            if (r != s.Owner && m && m.shader && m.shader.name == "ProceduralPlanets/AtmosphereExternal")
                            { s.Shell = r; break; }
                        }
                    }
                    s.AirMesh = s.Owner ? s.Owner.GetComponent<MeshFilter>() : null;
                    Logger.LogInfo($"{profile.DisplayName} Bruneton proxy={distant} globe={s.Owner} sky={s.SpaceSky} shell={s.Shell}");
                }
                if (!distant && !continuous && (!s.SpaceSky || !s.SpaceSky.enabled || !s.SpaceSky.gameObject.activeInHierarchy ||
                    !s.LegacyShader || !s.SpaceSky.sharedMaterial || s.SpaceSky.sharedMaterial.shader != s.LegacyShader))
                    return false;

                s.UnifiedFrame = UnifiedAir;
                var reference = s.Owner ? s.Owner.gameObject : _binding.Planet;
                if (!reference) return false;
                var center = reference.transform.position;
                s.AirRadius = distant ? 0f : _binding.Bodies[_checkedBody].radius;
                if (s.AirMesh && s.AirMesh.sharedMesh)
                {
                    var bounds = s.AirMesh.sharedMesh.bounds;
                    var e = Vector3.Scale(bounds.extents, s.Owner.transform.lossyScale);
                    float meshRadius = (Mathf.Abs(e.x) + Mathf.Abs(e.y) + Mathf.Abs(e.z)) / 3f;
                    if (distant || Mathf.Abs(meshRadius - s.AirRadius) < .015f * s.AirRadius) s.AirRadius = meshRadius;
                    if (distant) center = s.Owner.transform.TransformPoint(bounds.center);
                }
                if (!(s.AirRadius > 0)) return false;

                float meshRadiusM = s.AirRadius;
                bool customFade = s.Owner && UsingCustomPlanetShader(s.Owner.sharedMaterial) && globeOpacity < 1f;
                if (s.UnifiedFrame && continuous)
                {
                    float flightRadius = _binding.Bodies[_checkedBody].radius;
                    if (!(flightRadius > 0) || !_binding.Planet) return false;
                    // Hold the optical bottom sphere at terrain radius while SolidPlanetFade
                    // is still mostly transparent so oversized meshes don't float the limb.
                    float radWeight = customFade
                        ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.75f, 1f, globeOpacity))
                        : globeOpacity;
                    s.AirRadius = Mathf.Lerp(flightRadius, meshRadiusM, radWeight);
                    if (s.AirMesh && s.AirMesh.sharedMesh)
                        center = s.Owner.transform.TransformPoint(s.AirMesh.sharedMesh.bounds.center);
                    center = Vector3.Lerp(_binding.Planet.transform.position, center, radWeight);
                }
                if (!distant && _liveHeight >= 0) LiveAltitude(center, s.AirRadius);
                Vector3 rel = _far.transform.position - center;
                s.ToGlobe = -rel;
                Vector3 star = _binding.StarDirection;
                float height = rel.magnitude - s.AirRadius;
                float units = profile.BottomKm / s.AirRadius;
                float shellKm = profile.ShellKm;
                float topFrac = shellKm / profile.BottomKm;
                float depthFrac = (shellKm + 46f) / profile.BottomKm;

                s.GlobeOffsetKm = !s.UnifiedFrame && continuous && s.AirMesh && _binding.Altitude < 45000f
                    ? Mathf.Clamp((_binding.Altitude - height) * units, 0, profile.GlobeMaxOffsetKm) : 0f;
                s.GlobeOpacity = globeOpacity;
                if (!customFade && s.UnifiedFrame && continuous && globeOpacity > 0f && s.Owner && s.Owner.enabled && s.Owner.gameObject.activeInHierarchy && !s.Owner.forceRenderingOff)
                    s.GlobeOffsetKm = Mathf.Max(0, (meshRadiusM - s.AirRadius) * units);
                if (!(star.sqrMagnitude > .9f)) return false;
                if (s.UnifiedFrame && continuous && height < 3f)
                {
                    if (rel.sqrMagnitude < 1f) return false;
                    height = 3f;
                    rel = rel.normalized * (s.AirRadius + height);
                }
                if (!s.UnifiedFrame && continuous && _binding.Altitude < profile.OrbitFadeKm * 1000f)
                {
                    float alt = _binding.Altitude;
                    float t = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(50000f, profile.OrbitFadeKm * 1000f, alt));
                    if (_binding.Planet)
                    {
                        var local = _far.transform.position - _binding.Planet.transform.position;
                        if (local.sqrMagnitude > 1f) rel = Vector3.Lerp(local.normalized, rel.normalized, t);
                    }
                    height = Mathf.Max(3f, Mathf.Lerp(alt, height, t));
                    rel = rel.normalized * (s.AirRadius + height);
                }
                if ((!continuous && !(height > s.AirRadius * topFrac)) || !(rel.sqrMagnitude > 1f)) return false;
                s.TerrainDepth = continuous && (s.UnifiedFrame || height < s.AirRadius * depthFrac);
                s.InsideAir = continuous && height < s.AirRadius * topFrac;
                if (distant)
                {
                    if ((_far.cullingMask & (1 << s.Owner.gameObject.layer)) == 0) return false;
                    GeometryUtility.CalculateFrustumPlanes(_far, _orbitPlanes);
                    if (!GeometryUtility.TestPlanesAABB(_orbitPlanes, new Bounds(center, Vector3.one * (2.04f * s.AirRadius)))) return false;
                    if (s.AirRadius * _world.height * _far.projectionMatrix.m11 < rel.magnitude * 2f) return false;
                }
                float fade = (continuous || distant) ? 1f
                    : Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(profile.LegacyMinKm * 1000f, profile.OrbitFadeKm * 1000f, Mathf.Min(height, _binding.Altitude)));
                if (fade <= 0) return false;
                if (!EnsureOrbit(s)) return false;
                int status = OrbitStatus(s.OrbitState);
                if (status < 0) throw new InvalidOperationException($"{profile.DisplayName} orbit draw failed 0x{status:X8}");
                if (status == 1 && !s.ConfirmedOrbit)
                {
                    s.ConfirmedOrbit = true;
                    Logger.LogInfo($"Bruneton {profile.DisplayName} orbital draw confirmed on the D3D11 render thread.");
                }

                float scale = Mathf.Clamp(AirScale, 0, 8) * _starIrradianceNow * _renderScale * Probe.Scale(Probe.Channel.Atmosphere);
                float gain = Mathf.Clamp(_starIrradianceNow * _renderScale, 1e-6f, 10000f);
                SetAirVector(0, rel * units, s.UnifiedFrame ? -gain : fade, s.AirData);
                SetAirVector(4, star.normalized, Mathf.Clamp(scale, 0, 10000), s.AirData);
                SetRays(_far, units, s.TerrainDepth ? 1 : 0, s.AirData, s.GlobeOffsetKm / shellKm, !distant && s.UnifiedFrame);
                s.MeterDaylight = 0;
                s.CloudMu = 1f;
                s.SharedLighting = 0f;
                s.UseGroundLight = false;
                s.FarGroundLight = false;
                if (!distant && (s.InsideAir || s.UnifiedFrame))
                {
                    float mu = Vector3.Dot(rel.normalized, star.normalized);
                    s.SunFilter = SunFilter(s, height * units, mu);
                    if (s.UnifiedFrame)
                    {
                        s.CloudMu = mu;
                        // Keep local cloud sheets dark across the 100-165 km ascent, then
                        // hand back smoothly by 240 km so night-side orbit views don't dim
                        // sunlit equatorial clouds across the terminator.
                        s.CloudWeight = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(165000f, 240000f, _binding.Altitude));
                        float farAlt = Mathf.Lerp(height * units, 0f,
                            Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(3f, 5f, height * units)));
                        s.GroundFilter = SunFilter(s, farAlt, mu);
                        s.UseGroundLight = globeOpacity < 1f && _replacingSun && _directWithoutLocalShadow.HasValue;
                    }
                    if (s.UnifiedFrame && s.InsideAir)
                    {
                        // Changing the terrain camera must not change the illuminant.
                        // Keep the local approximation through daylight too.
                        if (_shareTwilight)
                            s.SharedLighting = (1f - globeOpacity)
                                * Mathf.SmoothStep(1, 0, Mathf.InverseLerp(5, 15, height * units));
                        s.MeterDaylight = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0, .15f, mu)) *
                            Mathf.SmoothStep(1, 0, Mathf.InverseLerp(12, 45, height * units));
                    }
                    // Taper sky irradiance smoothly over the top 15 km of the shell so
                    // exiting InsideAir at 100 km produces no ambient-probe step on the ship.
                    float shellFade = Mathf.SmoothStep(1f, 0f,
                        Mathf.InverseLerp(shellKm - 15f, shellKm, height * units));
                    s.Indirect = !s.InsideAir ? Color.black
                        : LookupRGB(s.SkyLight, 64, 16, .5f + .5f * mu, height * units / shellKm) * shellFade;
                    if (s.UnifiedFrame) s.Indirect = (s.Profile.LinearSkyProbe ? s.Indirect : s.Indirect.gamma) * gain;
                    else s.Indirect *= Mathf.Min(10000f, scale);
                    s.Indirect *= Probe.Scale(Probe.Channel.SkyAmbient);
                }
                if (_captureHdr || Time.unscaledTime >= s.LastAirLog + 30 || (!s.ConfirmedOrbit && s.LastAirLog == 0))
                {
                    Logger.LogInfo($"Bruneton {profile.DisplayName} frame {Time.frameCount} proxy={distant} unified={s.UnifiedFrame} globeAlpha={globeOpacity:G4} globeOffsetKm={s.GlobeOffsetKm:G4} inside={s.InsideAir} depth={s.TerrainDepth} ground={s.GroundSky} meshRadius={s.AirRadius:G6} meshHeight={height:G6} m game={_binding.Altitude:F0} m weight={fade:F3} light={scale:G4}");
                    s.LastAirLog = Time.unscaledTime;
                }

                s.EarlyFarAir = distant || (!distant && s.UnifiedFrame && !s.InsideAir &&
                    globeOpacity >= 1f && Drawable(s.Owner) && s.Owner.sharedMaterial);
                BodyShine bodyShine = profile == AtmosphereProfile.N31 ? _n31Shine :
                    profile == AtmosphereProfile.Telios ? _tosShine : default;
                WriteShine(s.AirData, s.EarlyFarAir && s.UnifiedFrame ? bodyShine : default, s.Owner, profile.Code);

                // In an atmosphere packet ambient.z is the amount already lit
                // by Unity. Regolith uses a separate packet for tile ambient.
                s.AirData[38] = s.SharedLighting;
                float nightFactor = Mathf.Max(0f, _distantAmbient.Value / 0.008f);
                if (s.OrbitState != IntPtr.Zero && Mathf.Abs(nightFactor - s.LastNightScale) > 1e-4f)
                {
                    if (OrbitSetAtmo(s.OrbitState, s.Profile.ToConstantBuffer(s.HasMiePhase, nightFactor)) >= 0)
                        s.LastNightScale = nightFactor;
                }
                s.Queued = true;
                _queuedAir.Add(s);
                if (!distant)
                {
                    _localAir = s;
                    _unifiedFrame = s.UnifiedFrame;
                    _insideAir = s.InsideAir;
                    _proxyAir = false;
                    _airRadius = s.AirRadius;
                    _orbitState = s.OrbitState;
                    _cloudMu = s.CloudMu;
                    _twilightWeight = s.SharedLighting;
                    _lastTwilightSun = s.SunFilter.r;
                    _meterDaylight = s.MeterDaylight;
                    Array.Copy(s.AirData, _airData, FrameFloats);
                }
                else if (_localAir == null)
                {
                    _unifiedFrame = s.UnifiedFrame;
                    _insideAir = false;
                    _proxyAir = true;
                    _airRadius = s.AirRadius;
                    _orbitState = s.OrbitState;
                    Array.Copy(s.AirData, _airData, FrameFloats);
                }
                if (!_skyQueued)
                {
                    _skyQueued = true;
                    _vrManualAir = _vrRenderingEye >= 0;
                    if (!_vrManualAir)
                    {
                        Camera.onPreCull += HideLegacySky;
                        Camera.onPostRender += CompositeAir;
                    }
                }
                return true;
            }
            catch (Exception e) { AirError(s, e); return false; }
        }

        private void SetRays(Camera c, float units, float mode, float[] packet = null, float modeOffsetFrac = 0f, bool applyView = true)
        {
            float near = c.nearClipPlane, far = c.farClipPlane;
            c.CalculateFrustumCorners(new Rect(0, 0, 1, 1), near, Camera.MonoOrStereoscopicEye.Mono, _viewCorners);
            var rot = c.transform.rotation;
            SetAirVector(8, rot * (_viewCorners[0] / near), units * near * far / (far - near), packet);
            SetAirVector(12, rot * ((_viewCorners[3] - _viewCorners[0]) / near), -near / (far - near), packet);
            if (mode == 1) mode += modeOffsetFrac;
            if (applyView && _unifiedFrame) mode += 4 * _airView;
            SetAirVector(16, rot * ((_viewCorners[1] - _viewCorners[0]) / near), mode, packet);
        }

        private void IssueOnce(AirState s, CommandBuffer commands, float[] packet)
        {
            int slot = s.NextTicket++ & 15;
            if (s.Tickets[slot] != IntPtr.Zero) AirDiscard(s.Tickets[slot]);
            IntPtr id = s.Tickets[slot] = AirReserve40(s.OrbitState, packet);
            if (id == IntPtr.Zero) throw new OutOfMemoryException();
            commands.IssuePluginEventAndData(_once, 0, id);
        }

        // Legacy signature used by Opposition.cs for moon targets.
        private readonly IntPtr[] _moonTickets = new IntPtr[16];
        private int _nextMoonTicket;
        private void IssueOnce(CommandBuffer commands, float[] packet, IntPtr state = default)
        {
            int slot = _nextMoonTicket++ & 15;
            if (_moonTickets[slot] != IntPtr.Zero) AirDiscard(_moonTickets[slot]);
            IntPtr id = _moonTickets[slot] = AirReserve40(state == IntPtr.Zero ? _orbitState : state, packet);
            if (id == IntPtr.Zero) throw new OutOfMemoryException();
            commands.IssuePluginEventAndData(_once, 0, id);
        }

        private void BeforeAlpha(AirState s, Camera c)
        {
            s.EarlyCommands.Clear();
            IssueOnce(s, s.EarlyCommands, s.AirData);
            s.EarlyCamera = c;
            c.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, s.EarlyCommands);
        }

        private static Color ReadRGB(byte[] table, int column, int row, int width)
        {
            int i = 8 * (width * row + column);
            return new Color(Mathf.HalfToFloat(BitConverter.ToUInt16(table, i)),
                             Mathf.HalfToFloat(BitConverter.ToUInt16(table, i + 2)),
                             Mathf.HalfToFloat(BitConverter.ToUInt16(table, i + 4)), 1);
        }

        private static Color LookupRGB(byte[] data, int w, int h, float u, float v)
        {
            u = (w - 1) * Mathf.Clamp01(u); v = (h - 1) * Mathf.Clamp01(v);
            int x = Mathf.Min(w - 2, (int)u), y = Mathf.Min(h - 2, (int)v);
            return Color.Lerp(Color.Lerp(ReadRGB(data, x, y, w), ReadRGB(data, x + 1, y, w), u - x),
                              Color.Lerp(ReadRGB(data, x, y + 1, w), ReadRGB(data, x + 1, y + 1, w), u - x), v - y);
        }

        private Color SunFilter(AirState s, float h, float mu)
        {
            if (!_replacingSun || !s.UnifiedFrame || !(_solarRatio>0))
            {
                Color legacy=SunTransmission(s,h,mu).gamma;
                if(s.UnifiedFrame) return legacy;
                return Color.Lerp(legacy,Color.white,Mathf.SmoothStep(0,1,
                    Mathf.InverseLerp(s.Profile.ShellKm-15f,s.Profile.ShellKm,h)));
            }
            // A spherically stratified atmosphere depends only on elevation.
            // Integrate horizontal strips in linear RGB. The solid horizon
            // clips each strip before the transfer lookup. Do not apply the
            // old local eclipse ramp a second time to this light.
            float R=s.Profile.BottomKm, r=R+h;
            float horizon=-Mathf.Sqrt(Mathf.Max(0,h*(r+R)))/r;
            float tangent=Mathf.Sqrt(Mathf.Max(0,1-mu*mu));
            if(mu+_solarRatio<horizon) return Color.black;
            if(mu>0.35f) return SunTransmission(s,h,mu).gamma;
            const int count=48;
            Color sum=Color.clear;
            float total=0;
            for(int i=0;i<count;i++) {
                float y=(2*i+1f)/count-1;
                float w=Mathf.Sqrt(1-y*y);
                float offset=y*_solarRatio;
                float cosine=mu*Mathf.Sqrt(1-offset*offset)+tangent*offset;
                float coverage=Mathf.Clamp01(.5f+(cosine-horizon)*count/(2*_solarRatio*Mathf.Max(tangent,1e-5f)));
                if(coverage>0) sum+=SunTransmission(s,h,Mathf.Max(horizon,cosine))*(coverage*w);
                total+=w;
            }
            sum/=total;
            sum.a=1;
            return sum.gamma;
        }

        private Color SunTransmission(AirState s, float h, float mu)
        {
            float R = s.Profile.BottomKm, T = s.Profile.TopKm, shell = s.Profile.ShellKm;
            float H = Mathf.Sqrt(s.Profile.H2), r = R + h;
            if (s.UnifiedFrame && r >= T)
            {
                if (mu >= 0) return Color.white;
                float b2 = r * r * Mathf.Max(0, 1 - mu * mu);
                if (b2 >= T * T) return Color.white;
                mu = -Mathf.Sqrt(T * T - b2) / T;
                h = shell;
                r = T;
            }
            float rho = Mathf.Sqrt(Mathf.Max(0, h * (R + r)));
            float p = Mathf.Max(-rho, r * mu);
            float d = Mathf.Sqrt(Mathf.Max(0, p * p + (T - r) * (T + r))) - p;
            Color tr = LookupRGB(s.Transmit, 256, 64, (d - (T - r)) / Mathf.Max(1e-5f, rho + H - (T - r)), rho / H);
            return tr;
        }

        private void HideLegacySky(Camera c)
        {
            if (!_skyQueued) return;
            if (c == _mid && _localAir != null && _localAir.UnifiedFrame &&
                (!_probeChanged || _localAir.SharedLighting > 0f || _localAir.FarGroundLight))
            {
                try { ApplyLocalAirLight(_localAir); } catch (Exception e) { AirError(_localAir, e); }
                return;
            }
            if (c != _far) return;

            // Sole-owner guard: when _skyQueued is true, NorenStar skips
            // ApplyLightPreCull so apply the blackbody tint right here on Far.
            if (_binding.StarLight && !_filteredStar)
            {
                _filteredStar = _binding.StarLight;
                _originalStar = _filteredStar.color;
                _filteredStar.color = _norenStar.ApplyStarTint(_originalStar);
            }

            // _queuedAir is ordered with distant proxies FIRST and local body LAST.
            for (int i = 0; i < _queuedAir.Count; i++)
            {
                var s = _queuedAir[i];
                if (!s.Queued) continue;
                if(s.ProxyAir && s.Owner && _pointHidden.Contains(s.Owner)) { RestoreAirState(s); continue; }
                try
                {
                    if (s.EarlyFarAir)
                    {
                        var m = s.Owner.sharedMaterial;
                        if (!m) { RestoreAirState(s); continue; }
                        QueueBeforeAir(s, m, 2450);
                        if (s.UnifiedFrame) QueueBackgroundBodies(s);
                        BeforeAlpha(s, _far);
                    }
                    // Suppress SolidPlanetGamma_III's fake _ColorTwilight, unclamped back-side
                    // Phong _ColorSpecular, and _AtmosphereFalloff rim on distant proxy globes
                    // (e.g. N31 viewed from Telios/Ashir). DesktopHdr owns local globes, and
                    // Opposition.cs owns TeliosDisk's MaterialPropertyBlock on Far.
                    if (s.Owner && s.ProxyAir && s.Profile != AtmosphereProfile.Telios)
                    {
                        ApplyPlanetShader(s.Owner, false);
                        ApplyGlobeOverrides(s);
                    }
                    if (!s.ProxyAir && _continuousAir.Value)
                    {
                        _savedFog = RenderSettings.fog;
                        if (_savedFog) RenderSettings.fog = false;
                    }
                    // Keep local cloud sheets (zl) matched to the camera's solar elevation
                    // across the 100 km shell boundary as well, so night clouds don't snap
                    // back to bright daytime white around 100-115 km.
                    if (!s.ProxyAir && s.UnifiedFrame && s.Profile.HasClouds && s.CloudWeight > 0.001f)
                    {
                        if (_clouds == null) _clouds = new CloudLighting(Logger);
                        _clouds.Apply(_binding, s.CloudMu, s.CloudWeight);
                    }
                    if (s.InsideAir)
                    {
                        float units = s.Profile.BottomKm / s.AirRadius;
                        SetRays(_mid, units, 2, s.AirData, 0f, true);
                        BeforeAlpha(s, _mid);
                        SetRays(_far, units, 1, s.AirData, s.GlobeOffsetKm / s.Profile.ShellKm, true);
                        if (!s.UnifiedFrame) ApplyLocalAirLight(s);
                        else if (s.SharedLighting > 0f)
                            ApplyLocalAirLight(s, s.SharedLighting, s.UseGroundLight ? s.GroundFilter : (Color?)null);
                        else if (s.UseGroundLight) ApplyFarGroundLight(s);
                    }
                    else if (!s.ProxyAir && s.UnifiedFrame && s.UseGroundLight)
                    {
                        ApplyFarGroundLight(s);
                    }
                    if (!s.ProxyAir && s.UnifiedFrame && s.GlobeOpacity <= 0f && s.Owner && !s.Owner.forceRenderingOff)
                    {
                        // An alpha-zero SolidPlanet_FullScale still has ZWrite On and
                        // overwrites Camera Far's terrain depth at R+offset (25 km datum
                        // on N31), erasing distant mountain silhouettes.
                        s.HidGlobe = true; s.Owner.forceRenderingOff = true;
                    }
                    if (s.GroundSky && !s.GroundSky.forceRenderingOff)
                    {
                        s.HidGround = true; s.GroundSky.forceRenderingOff = true;
                    }
                    // On PlanetForge worlds (e.g. Telios), SgtSkyModel draws the stock
                    // olive-green sky dome independently of hc.atmoFromGround/Space.
                    var forgeSky = s.ProxyAir ? null : _binding.ForgeSky;
                    if (forgeSky)
                    {
                        forgeSky.GetComponentsInChildren(true, _forgeSkyRenderers);
                        foreach (var r in _forgeSkyRenderers)
                        {
                            if (r && !r.forceRenderingOff)
                            {
                                r.forceRenderingOff = true;
                                s.HiddenForgeSky.Add(r);
                            }
                        }
                    }
                    if (!s.ProxyAir && !s.UnifiedFrame && s.AirData[3] < 1f)
                    {
                        if (s.OldSky == null) { s.OldSky = new MaterialPropertyBlock(); s.FadeSky = new MaterialPropertyBlock(); }
                        s.SpaceSky.GetPropertyBlock(s.OldSky);
                        s.SpaceSky.GetPropertyBlock(s.FadeSky);
                        float alpha = s.OldSky.HasFloat(SurfaceAlpha) ? s.OldSky.GetFloat(SurfaceAlpha) : s.SpaceSky.sharedMaterial.GetFloat(SurfaceAlpha);
                        s.FadeSky.SetFloat(SurfaceAlpha, Mathf.Clamp01(alpha) * (1 - s.AirData[3]));
                        s.ChangedSky = true;
                        s.SpaceSky.SetPropertyBlock(s.FadeSky);
                    }
                    else if (!s.ProxyAir && s.SpaceSky && !s.SpaceSky.forceRenderingOff)
                    {
                        s.HidSky = true; s.SpaceSky.forceRenderingOff = true;
                    }
                    if (s.Shell && !s.Shell.forceRenderingOff)
                    {
                        s.HidShell = true; s.Shell.forceRenderingOff = true;
                    }
                }
                catch (Exception e) { AirError(s, e); }
            }
        }

        private void ApplyFarGroundLight(AirState s)
        {
            if (!_binding.StarLight || !_replacingSun || !_directWithoutLocalShadow.HasValue) return;
            if (!_filteredStar)
            {
                _filteredStar = _binding.StarLight;
                _originalStar = _filteredStar.color;
            }
            if (!_beforeDiskLight.HasValue) _beforeDiskLight = _filteredStar.intensity;
            Color star = _norenStar.ApplyStarTint(_originalStar);
            float i1 = _directWithoutLocalShadow.Value;
            Color gf = s.GroundFilter;
            Color locRgb = new Color(star.r * gf.r * i1, star.g * gf.g * i1, star.b * gf.b * i1, star.a);
            float peak = Mathf.Max(locRgb.r, Mathf.Max(locRgb.g, locRgb.b));
            _filteredStar.intensity = peak;
            _filteredStar.color = peak > 1e-6f
                ? new Color(locRgb.r / peak, locRgb.g / peak, locRgb.b / peak, star.a)
                : new Color(0f, 0f, 0f, star.a);
            s.FarGroundLight = true;
        }

        private void ApplyLocalAirLight(AirState s, float blend = 1f, Color? filterOverride = null)
        {
            // The first headset draw can arrive after LateUpdate handed Legacy
            // terrain back to the stock skybox. Acquire only for a confirmed
            // local stack. The shared Mid/Near override is restored in RestoreAir.
            if (s.UnifiedFrame && _driveAmbient && !_planetshineOnly.Value &&
                (_ambientHandedBack || RenderSettings.ambientMode != AmbientMode.Custom))
                ApplyProbe();
            if (_driveAmbient && !_planetshineOnly.Value && RenderSettings.ambientMode == AmbientMode.Custom)
            {
                if (!_probeChanged) _beforeSky = RenderSettings.ambientProbe;
                var probe = _beforeSky;
                if (s.UnifiedFrame)
                {
                    probe = ReflectedLight();
                    probe *= _renderScale;
                }
                // Keep Telios's extra sky fill confined to twilight even though
                // both cameras now share the direct light throughout the day.
                float twilight = Mathf.SmoothStep(1, 0, Mathf.InverseLerp(.04f, .14f, s.CloudMu));
                float skyScale = Mathf.Max(s.Profile.SkyFillScale, s.SharedLighting * twilight);
                if ((!s.UnifiedFrame || _liveSkyFill) && skyScale > 0f)
                {
                    Color fill = s.UnifiedFrame ? s.Indirect * (_skyStrength * skyScale) : s.Indirect;
                    probe.AddAmbientLight(fill * .45f);
                    var up = new Vector3(s.AirData[0], s.AirData[1], s.AirData[2]).normalized;
                    probe.AddDirectionalLight(up, fill, .55f);
                }
                if (s.UnifiedFrame) _skyProbeFrame = Time.frameCount;
                _probeChanged = true;
                RenderSettings.ambientProbe = blend >= 1f ? probe :
                    _beforeSky * (1f - blend) + probe * blend;
            }
            if (_binding.StarLight)
            {
                if (!_filteredStar)
                {
                    _filteredStar = _binding.StarLight;
                    _originalStar = _filteredStar.color;
                }
                Color star = _norenStar.ApplyStarTint(_originalStar);
                Color filter = filterOverride ?? s.SunFilter;
                if (filterOverride.HasValue) s.FarGroundLight = true;
                if (_replacingSun && s.UnifiedFrame && _directWithoutLocalShadow.HasValue)
                {
                    if (!_beforeDiskLight.HasValue) _beforeDiskLight = _filteredStar.intensity;
                    // Blend effective RGB irradiance (intensity * color) linearly so
                    // mixing Far (i0 * star) and local (i1 * star * filter) never
                    // creates a phantom blend*(1-blend) sunlight flare on the night side.
                    float i0 = _beforeDiskLight.Value;
                    float i1 = _directWithoutLocalShadow.Value;
                    Color farRgb = new Color(star.r * i0, star.g * i0, star.b * i0, star.a);
                    Color locRgb = new Color(star.r * filter.r * i1, star.g * filter.g * i1, star.b * filter.b * i1, star.a);
                    Color mixed = Color.Lerp(farRgb, locRgb, blend);
                    float peak = Mathf.Max(mixed.r, Mathf.Max(mixed.g, mixed.b));
                    _filteredStar.intensity = peak;
                    _filteredStar.color = peak > 1e-6f
                        ? new Color(mixed.r / peak, mixed.g / peak, mixed.b / peak, star.a)
                        : new Color(0f, 0f, 0f, star.a);
                }
                else
                {
                    if (!_beforeDiskLight.HasValue) _beforeDiskLight = _filteredStar.intensity;
                    float i0 = _beforeDiskLight.Value;
                    Color farRgb = new Color(star.r * i0, star.g * i0, star.b * i0, star.a);
                    Color locRgb = new Color(star.r * filter.r * i0, star.g * filter.g * i0, star.b * filter.b * i0, star.a);
                    Color mixed = Color.Lerp(farRgb, locRgb, blend);
                    float peak = Mathf.Max(mixed.r, Mathf.Max(mixed.g, mixed.b));
                    _filteredStar.intensity = peak;
                    _filteredStar.color = peak > 1e-6f
                        ? new Color(mixed.r / peak, mixed.g / peak, mixed.b / peak, star.a)
                        : new Color(0f, 0f, 0f, star.a);
                }
            }
        }

        private void CompositeAir(Camera c)
        {
            if (!_skyQueued) return;
            if (_localAir != null && c == (_localAir.UnifiedFrame ? _near : _mid))
            {
                RestoreAir();
                return;
            }
            if (c != _far) return;

            bool keepLocal = _localAir != null && _localAir.Queued && (_localAir.InsideAir || _localAir.UnifiedFrame);
            for (int i = 0; i < _queuedAir.Count; i++)
            {
                var s = _queuedAir[i];
                if (!s.Queued) continue;
                if (s.EarlyFarAir)
                {
                    s.AirFrame = Time.frameCount;
                    if (s == _localAir) _airFrame = s.AirFrame;
                    else if (_localAir == null) _airFrame = s.AirFrame;
                    if (s.ProxyAir) RestoreAirState(s);
                    continue;
                }
                try
                {
                    s.AirCommands.Clear();
                    var packet = OrbitQueue40(s.OrbitState, s.AirData);
                    if (packet == IntPtr.Zero) throw new OutOfMemoryException();
                    try
                    {
                        s.AirCommands.IssuePluginEventAndData(_orbitCallback, 0, packet);
                        Graphics.ExecuteCommandBuffer(s.AirCommands);
                    }
                    catch { OrbitCancel(packet); throw; }
                    s.AirFrame = Time.frameCount;
                    if (s == _localAir || _localAir == null) _airFrame = s.AirFrame;
                }
                catch (Exception e) { AirError(s, e); }
                if (s.ProxyAir) RestoreAirState(s);
            }
            if (!keepLocal) RestoreAir();
        }

        private void ApplyGlobeOverrides(AirState s)
        {
            var r = s.Owner;
            var m = r ? r.sharedMaterial : null;
            if (!m || !m.HasProperty(SurfaceAlpha)) return;
            if (s.OldOverride == null)
            {
                s.OldOverride = new MaterialPropertyBlock();
                s.DrawOverride = new MaterialPropertyBlock();
            }
            r.GetPropertyBlock(s.OldOverride);
            float raw = s.OldOverride.HasFloat(SurfaceAlpha) ? s.OldOverride.GetFloat(SurfaceAlpha) : m.GetFloat(SurfaceAlpha);
            bool invalid = !(raw >= 0f && raw <= 1f);
            float opacity = float.IsNaN(raw) ? 1f : Mathf.Clamp01(raw);
            float specScale = s.Profile == AtmosphereProfile.Telios ? TeliosGlobeGlint : GlobeGlint;
            bool customShader = UsingCustomPlanetShader(m);
            bool suppressRim = !customShader && m.HasProperty(RimFalloff);
            bool dryGlobe = s.UnifiedFrame && specScale < 1f && m.HasProperty(GlobeSpecular);
            bool suppressTwilight = !customShader && s.UnifiedFrame && m.HasProperty(TwilightColor);
            if (!invalid && !suppressRim && !dryGlobe && !suppressTwilight) return;
            r.GetPropertyBlock(s.DrawOverride);
            if (dryGlobe)
            {
                var spec = s.OldOverride.HasColor(GlobeSpecular) ? s.OldOverride.GetColor(GlobeSpecular) : m.GetColor(GlobeSpecular);
                s.DrawOverride.SetColor(GlobeSpecular, new Color(spec.r * specScale, spec.g * specScale, spec.b * specScale, spec.a));
            }
            if (suppressTwilight) s.DrawOverride.SetColor(TwilightColor, Color.black);
            if (invalid) s.DrawOverride.SetFloat(SurfaceAlpha, opacity);
            if (suppressRim)
            {
                float from = s.OldOverride.HasFloat(RimFalloff) ? s.OldOverride.GetFloat(RimFalloff) : m.GetFloat(RimFalloff);
                float weight = s.UnifiedFrame ? 1f : s.AirData[3];
                s.DrawOverride.SetFloat(RimFalloff, from / Mathf.Max(.001f, 1f - weight));
            }
            s.OverrideOwner = r;
            r.SetPropertyBlock(s.DrawOverride);
        }

        private void RestoreAirState(AirState s)
        {
            if (!s.Queued) return;
            s.Queued = false;
            if (s.OverrideOwner) s.OverrideOwner.SetPropertyBlock(s.OldOverride.isEmpty ? null : s.OldOverride);
            s.OverrideOwner = null;
            if (s.EarlyCamera) s.EarlyCamera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, s.EarlyCommands);
            s.EarlyCamera = null;
            for (int i = 0; i < s.EarlyMaterials.Count; i++)
            {
                var entry = s.EarlyMaterials[i];
                if (entry.material) entry.material.renderQueue = entry.queue;
            }
            s.EarlyMaterials.Clear();
            if (s.HidGlobe && s.Owner) s.Owner.forceRenderingOff = false;
            s.HidGlobe = false;
            if (s.HidGround && s.GroundSky) s.GroundSky.forceRenderingOff = false;
            s.HidGround = false;
            for (int i = 0; i < s.HiddenForgeSky.Count; i++)
            {
                var r = s.HiddenForgeSky[i];
                if (r) r.forceRenderingOff = false;
            }
            s.HiddenForgeSky.Clear();
            if (s.HidSky && s.SpaceSky) s.SpaceSky.forceRenderingOff = false;
            if (s.HidShell && s.Shell) s.Shell.forceRenderingOff = false;
            if (s.ChangedSky && s.SpaceSky) s.SpaceSky.SetPropertyBlock(s.OldSky.isEmpty ? null : s.OldSky);
            s.ChangedSky = s.HidSky = s.HidShell = false;
            if (s.Profile.HasClouds) _clouds?.Restore();
        }

        private void RestoreAir()
        {
            if (!_skyQueued) return;
            _skyQueued = false;
            if (!_vrManualAir)
            {
                Camera.onPreCull -= HideLegacySky;
                Camera.onPostRender -= CompositeAir;
            }
            _vrManualAir = false;
            for (int i = 0; i < _queuedAir.Count; i++)
                RestoreAirState(_queuedAir[i]);
            _queuedAir.Clear();
            _localAir = null;
            if (_probeChanged) RenderSettings.ambientProbe = _beforeSky;
            _probeChanged = false;
            if (_filteredStar) {
                _filteredStar.color = _originalStar;
                if(_beforeDiskLight.HasValue) _filteredStar.intensity=_beforeDiskLight.Value;
            }
            _beforeDiskLight=null;
            _filteredStar = null;
            if (_savedFog) RenderSettings.fog = true;
            _savedFog = false;
        }

        private void ReleaseAirSlot(int slot)
        {
            var map = _airStateSlots[slot];
            foreach (var kv in map)
            {
                var s = kv.Value;
                s.EarlyCommands?.Release(); s.EarlyCommands = null;
                for (int i = 0; i < s.Tickets.Length; i++)
                {
                    if (s.Tickets[i] != IntPtr.Zero) { AirDiscard(s.Tickets[i]); s.Tickets[i] = IntPtr.Zero; }
                }
                s.AirCommands?.Release(); s.AirCommands = null;
                if (s.OrbitState != IntPtr.Zero) OrbitRelease(s.OrbitState);
                s.OrbitState = IntPtr.Zero;
                s.ConfirmedOrbit = false;
            }
            map.Clear();
        }

        private void StopAir()
        {
            RestoreAir();
            for (int i = 0; i < _moonTickets.Length; i++)
            {
                if (_moonTickets[i] != IntPtr.Zero) { AirDiscard(_moonTickets[i]); _moonTickets[i] = IntPtr.Zero; }
            }
            for (int slot = 0; slot < _airStateSlots.Length; slot++)
                ReleaseAirSlot(slot);
            _orbitState = IntPtr.Zero;
        }

        private void AirError(AirState s, Exception e)
        {
            s.Failed = true;
            RestoreAirState(s);
            if (s == _localAir)
            {
                _orbitFailed = true;
                RestoreAir();
            }
            Logger.LogWarning($"Bruneton {s.Profile.DisplayName} unavailable. Restoring stock sky for this body. {e}");
        }

        private void DrawAirNotice()
        {
            string who = _localAir != null ? _localAir.Profile.DisplayName
                : (_queuedAir.Count > 0 ? _queuedAir[0].Profile.DisplayName : "Bruneton");
            string message = (!_useBruneton.Value || _stockOverride) ? "Stock atmosphere" :
                _orbitFailed ? "Bruneton unavailable" :
                _airFrame == Time.frameCount ? ($"{who} " + (_unifiedFrame ? "unified" : "baseline 0.42.5")) +
                    (_proxyAir ? " (distant)" : "") : "Bruneton standby";
            if (_airView != 0) message += " | " + AirViews[_airView] + " | EV held";
            GUI.Box(new Rect(16, _showOverlay.Value ? 362 : 55, _airView == 0 ? 230 : 420, 28), message);
        }
    }
}
