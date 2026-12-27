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
        private Renderer _groundSky;
        private bool _hidGround, _insideAir, _terrainDepth, _savedFog;
        private readonly List<(Material material,int queue)> _earlyMaterials =
            new List<(Material,int)>(16);
        private Vector3 _toGlobe;

        private void QueueBeforeAir(Material material, int queue)
        {
            if (!material || material.renderQueue<=2500) return;
            _earlyMaterials.Add((material,material.renderQueue));
            material.renderQueue=queue;
        }

        private void QueueBackgroundBodies()
        {
            // Compare each proxy center with the N31 tangent in the Far
            // camera's scaled coordinates. Comparing centers would put a
            // nearby moon on the wrong side of a large planet's horizon.
            float d2=_toGlobe.sqrMagnitude;
            float limb2=Mathf.Max(0,d2-_airRadius*_airRadius);
            Vector3 eye=_far.transform.position;
            foreach (var layer in _planetLighting.ProxyLayers) {
                if (!Drawable(layer)) continue;
                var bounds=layer.bounds;
                Vector3 toBody=bounds.center-eye;
                float radius=bounds.extents.magnitude;
                float b2=toBody.sqrMagnitude;
                // Conservative angular overlap, including the outer air.
                if (b2<=limb2 || Vector3.Dot(toBody,_toGlobe)<=0) continue;
                float span=_airRadius*1.02f*Mathf.Sqrt(b2)+radius*Mathf.Sqrt(d2);
                if (Vector3.Cross(toBody,_toGlobe).sqrMagnitude>span*span) continue;
                var material=layer.sharedMaterial;
                if (!material || material.renderQueue<=2500) continue;
                // Preserve globe-before-shell ordering. Foreground bodies
                // stay transparent so their shell cannot mask N31's haze.
                QueueBeforeAir(material,material.renderQueue>3000 ? 2452 : 2451);
            }
        }
        private Camera _earlyCamera;
        private CommandBuffer _earlyCommands;
        private readonly IntPtr[] _tickets=new IntPtr[16];
        private int _nextTicket;
        private IntPtr _once;
        private Light _filteredStar;
        private Color _originalStar, _sunFilter;
        private CloudLighting _clouds;
        private float _cloudMu = 1f;
        private byte[] _transmit, _skyLight;
        private Color _indirect;
        private float _meterDaylight;
        private bool _probeChanged;
        private SphericalHarmonicsL2 _beforeSky;
        private ConfigEntry<float> _airGain, _globeGlint;
        private bool _stockOverride, _orbitFailed, _skyQueued, _confirmedOrbit;
        private IntPtr _orbitState, _orbitCallback;
        private CommandBuffer _airCommands;
        private readonly float[] _airData=new float[FrameFloats];
        private float _airNotice;
        private int _airView;
        private static readonly string[] AirViews={
            "Normal", "Input", "Transmittance", "Direct factor", "Sky factor",
            "Transmitted scene", "In-scattering", "Composite without pi", "Composite"
        };
        private int _airFrame=-1;
        private Renderer _spaceSky, _shell, _airOwner;
        private readonly Vector3[] _viewCorners = new Vector3[4];
        private MaterialPropertyBlock _oldSky, _fadeSky;
        private bool _changedSky, _hidSky, _hidShell;
        private float _airRadius, _lastAirLog, _globeOffsetKm;
        private GameObject _skyObject;
        private Shader _legacyShader;

        private void SetAirVector(int i,Vector3 v,float w=0, float[] packet=null)
        {
            var data=packet ?? _airData;
            data[i]=v.x; data[i+1]=v.y; data[i+2]=v.z; data[i+3]=w;
        }
        private bool _proxyAir, _earlyFarAir;
        private MeshFilter _airMesh;
        private readonly Plane[] _orbitPlanes = new Plane[6];

        private void EnsureOrbit()
        {
            if (_orbitState!=IntPtr.Zero) return;
            _orbitCallback=OrbitCallback();
            if (_orbitCallback==IntPtr.Zero) throw new InvalidOperationException("Missing orbit callback");
            byte[] lut=File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(Info.Location),"RadianceBloom","N31.bin"));
            if (!SystemInfo.usesReversedZBuffer) throw new NotSupportedException("Requires reversed depth.");
            _skyLight=File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(Info.Location),"RadianceBloom","N31Sky.bin"));
            if (_skyLight.Length!=8192 || lut.Length!=8519680) throw new InvalidDataException("Invalid N31 scattering tables.");
            _transmit=new byte[256*64*8];
            Buffer.BlockCopy(lut,0,_transmit,0,_transmit.Length);
            _once=AirOnceCallback();
            _earlyCommands=new CommandBuffer {name="Radiance before local transparency"};
            Array.Resize(ref lut,lut.Length+_skyLight.Length);
            Buffer.BlockCopy(_skyLight,0,lut,lut.Length-_skyLight.Length,_skyLight.Length);
            var depth=_world.GetNativeDepthBufferPtr();
            int hr=OrbitNewDepth(_world.GetNativeTexturePtr(),depth,lut,lut.Length,out _orbitState);
            if(hr<0 || _orbitState==IntPtr.Zero) throw new InvalidOperationException($"Orbit setup failed 0x{hr:X8}");
            if (_liveProgram!=null) {
                try { LoadProgram(_liveProgram); }
                catch(Exception e) { _liveProgram=null; Logger.LogWarning(e.Message); }
            }
            _airCommands=new CommandBuffer {name="Radiance N31 scattering"};
        }

        private void PrepareAir(float globeOpacity, bool distant)
        {
            if (!_useBruneton.Value || _stockOverride || _orbitFailed ||
                (!distant && !_continuousAir.Value && _binding.Altitude<=110000) ||
                QualitySettings.activeColorSpace!=ColorSpace.Gamma) return;
            try
            {
                // A distant body is a scaled mesh near the camera. Use its
                // rendered position and radius together, never Telios's radius
                // or its sky. The model-km conversion also scales reversed Z.
                var sky=distant ? null : _binding.SpaceSky;
                bool continuous=!distant && _continuousAir.Value;
                if (!distant && !sky && !continuous) return;
                var ground=continuous ? _binding.GroundSky : null;
                if (!ground) _groundSky=null;
                else if (!_groundSky || _groundSky.gameObject!=ground) _groundSky=ground.GetComponent<MeshRenderer>();
                if (continuous && _binding.Altitude<100000 && !_groundSky) return;
                if (_airOwner!=_checkedSurface || _proxyAir!=distant || _skyObject!=sky || (sky && !_spaceSky))
                {
                    _proxyAir=distant;
                    _airOwner=_checkedSurface;
                    _skyObject=sky;
                    _spaceSky=sky ? sky.GetComponent<MeshRenderer>() : null;
                    _legacyShader=_spaceSky && _spaceSky.sharedMaterial ? _spaceSky.sharedMaterial.shader : null;
                    if (_legacyShader && _legacyShader.name!="Atmosphere/SkyFromSpace") _legacyShader=null;
                    _shell=null;
                    if (_airOwner) foreach(var r in _airOwner.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        var m=r.sharedMaterial;
                        if (r!=_airOwner && m && m.shader && m.shader.name=="ProceduralPlanets/AtmosphereExternal")
                        { _shell=r; break; }
                    }
                    _airMesh=_airOwner ? _airOwner.GetComponent<MeshFilter>() : null;
                    Logger.LogInfo($"N31 Bruneton proxy={distant} globe={_airOwner} sky={_spaceSky} shell={_shell}");
                }
                if (!distant && !continuous && (!_spaceSky || !_spaceSky.enabled || !_spaceSky.gameObject.activeInHierarchy ||
                    !_legacyShader || !_spaceSky.sharedMaterial || _spaceSky.sharedMaterial.shader!=_legacyShader)) return;
                _unifiedFrame=UnifiedAir;
                var reference=_airOwner ? _airOwner.gameObject : _binding.Planet;
                if (!reference) return;
                var center=reference.transform.position;
                _airRadius=distant ? 0f : _binding.Bodies[_checkedBody].radius;
                if (_airMesh && _airMesh.sharedMesh)
                {
                    var bounds=_airMesh.sharedMesh.bounds;
                    var e=Vector3.Scale(bounds.extents,_airOwner.transform.lossyScale);
                    float meshRadius=(Mathf.Abs(e.x)+Mathf.Abs(e.y)+Mathf.Abs(e.z))/3;
                    if (distant || Mathf.Abs(meshRadius-_airRadius)<.015f*_airRadius) _airRadius=meshRadius;
                    if (distant) center=_airOwner.transform.TransformPoint(bounds.center);
                }
                if (!(_airRadius>0)) return;
                // Follow the native terrain/globe crossfade in optical
                // coordinates only. Moving the globe exposes the outer
                // terrain tiles and changes the silhouette of its children.
                float meshRadiusM=_airRadius;
                if (_unifiedFrame && continuous) {
                    float flightRadius=_binding.Bodies[_checkedBody].radius;
                    if (!(flightRadius>0) || !_binding.Planet) return;
                    _airRadius=Mathf.Lerp(flightRadius,meshRadiusM,globeOpacity);
                    if (_airMesh && _airMesh.sharedMesh)
                        center=_airOwner.transform.TransformPoint(_airMesh.sharedMesh.bounds.center);
                    center=Vector3.Lerp(_binding.Planet.transform.position,center,globeOpacity);
                }
                if (_liveHeight>=0) LiveAltitude(center);
                Vector3 rel=_far.transform.position-center;
                _toGlobe=-rel;
                Vector3 star=_binding.StarDirection;
                float height=rel.magnitude-_airRadius;
                // The transparent full-scale globe starts writing Far depth at
                // 25 km. Measure its offset before switching to the flight datum.
                _globeOffsetKm=!_unifiedFrame && continuous && _airMesh && _binding.Altitude<45000
                    ? Mathf.Clamp((_binding.Altitude-height)*6360f/_airRadius,0,14) : 0;
                if (_unifiedFrame && continuous && _airOwner && _airOwner.enabled && _airOwner.gameObject.activeInHierarchy && !_airOwner.forceRenderingOff)
                    _globeOffsetKm=Mathf.Max(0,(meshRadiusM-_airRadius)*6360f/_airRadius);
                if (!(star.sqrMagnitude>.9f)) return;
                if (_unifiedFrame && continuous && height<3) {
                    if (rel.sqrMagnitude<1) return;
                    height=3;
                    rel=rel.normalized*(_airRadius+height);
                }
                if (!_unifiedFrame && continuous && _binding.Altitude<150000) {
                    // The full-scale globe has an approximately 9 km radius
                    // offset. Transition to the flight datum before entry.
                    float alt=_binding.Altitude;
                    float t=Mathf.SmoothStep(0,1,Mathf.InverseLerp(50000,150000,alt));
                    if (_binding.Planet) {
                        var local=_far.transform.position-_binding.Planet.transform.position;
                        if (local.sqrMagnitude>1) rel=Vector3.Lerp(local.normalized,rel.normalized,t);
                    }
                    height=Mathf.Max(3,Mathf.Lerp(alt,height,t));
                    rel=rel.normalized*(_airRadius+height);
                }
                if ((!continuous && !(height>_airRadius*(100f/6360f))) || !(rel.sqrMagnitude>1)) return;
                _terrainDepth=continuous && (_unifiedFrame || height<_airRadius*(146f/6360f));
                _insideAir=continuous && height<_airRadius*(100f/6360f);
                if (distant)
                {
                    if ((_far.cullingMask & (1<<_airOwner.gameObject.layer))==0) return;
                    GeometryUtility.CalculateFrustumPlanes(_far,_orbitPlanes);
                    if (!GeometryUtility.TestPlanesAABB(_orbitPlanes,new Bounds(center,Vector3.one*(2.04f*_airRadius)))) return;
                    // Skip subpixel bodies, keeping their native shell.
                    if (_airRadius*_world.height*_far.projectionMatrix.m11 < rel.magnitude*2) return;
                }
                float fade=(continuous || distant) ? 1f : Mathf.SmoothStep(0f,1f,Mathf.InverseLerp(110000,150000,Mathf.Min(height,_binding.Altitude)));
                if (fade<=0) return;
                EnsureOrbit();
                int status=OrbitStatus(_orbitState);
                if(status<0) throw new InvalidOperationException($"Orbit draw failed 0x{status:X8}");
                if(status==1 && !_confirmedOrbit)
                {
                    _confirmedOrbit=true;
                    Logger.LogInfo("Bruneton orbital draw confirmed on the D3D11 render thread.");
                }
                // Unity flips projection when rendering into this D3D11 target.
                // Native row zero corresponds to the bottom of the Unity viewport.
                float scale=Mathf.Clamp(AirScale,0,8)*_starIrradianceNow*_renderScale*Probe.Scale(Probe.Channel.Atmosphere);
                float units=6360f/_airRadius;
                // Positive W is the legacy fade. Negative W carries the
                // common light multiplier already applied by Gamma materials.
                float gain=Mathf.Clamp(_starIrradianceNow*_renderScale,1e-6f,10000f);
                SetAirVector(0,rel*units,_unifiedFrame ? -gain : fade);
                SetAirVector(4,star.normalized,Mathf.Clamp(scale,0,10000));
                SetRays(_far,units,_terrainDepth ? 1 : 0);
                _meterDaylight=0;
                _cloudMu=1f;
                if (_insideAir || UnifiedLocal) {
                    float mu=Vector3.Dot(rel.normalized,star.normalized);
                    _sunFilter=SunFilter(height*units,mu);
                    if (UnifiedLocal && _insideAir) {
                        _cloudMu=mu;
                        _meterDaylight=Mathf.SmoothStep(0,1,Mathf.InverseLerp(0,.15f,mu)) *
                            Mathf.SmoothStep(1,0,Mathf.InverseLerp(12,45,height*units));
                    }
                    _indirect=!_insideAir ? Color.black : LookupRGB(_skyLight,64,16,.5f+.5f*mu,height*units*.01f);
                    if (_unifiedFrame) _indirect=_indirect.gamma*gain;
                    else _indirect*=Mathf.Min(10000f,scale);
                    _indirect*=Probe.Scale(Probe.Channel.SkyAmbient);
                }
                if (_captureHdr || Time.unscaledTime>=_lastAirLog+30 || (!_confirmedOrbit && _lastAirLog==0))
                {
                    Logger.LogInfo($"Bruneton N31 frame {Time.frameCount} proxy={distant} unified={_unifiedFrame} globeAlpha={globeOpacity:G4} globeOffsetKm={_globeOffsetKm:G4} inside={_insideAir} depth={_terrainDepth} ground={_groundSky} meshRadius={_airRadius:G6} meshHeight={height:G6} m game={_binding.Altitude:F0} m weight={fade:F3} light={scale:G4}");
                    _lastAirLog=Time.unscaledTime;
                }
                // Far writes first. Mid clears depth, keeping Far color.
                // Run Mid haze before transparent windows and HUD sprites.
                // Composite an opaque orbital globe before transparent moon
                // shells write Far depth. Otherwise the shell masks N31 beyond
                // the solid limb, leaving an unscattered ring. Keep the late
                // pass for terrain blends and the separate in-air Mid pass.
                _earlyFarAir=distant || (UnifiedLocal && !_insideAir &&
                    globeOpacity>=1f && Drawable(_airOwner) && _airOwner.sharedMaterial);
                WriteShine(_airData,_earlyFarAir && _unifiedFrame ? _n31Shine : default,_airOwner);
                _skyQueued=true;
                Camera.onPreCull+=HideLegacySky;
                Camera.onPostRender+=CompositeAir;
            }
            catch(Exception e) { AirError(e); }
        }

        private void SetRays(Camera c,float units,float mode,float[] packet=null)
        {
            float near=c.nearClipPlane, far=c.farClipPlane;
            c.CalculateFrustumCorners(new Rect(0,0,1,1),near,Camera.MonoOrStereoscopicEye.Mono,_viewCorners);
            var rot=c.transform.rotation;
            SetAirVector(8,rot*(_viewCorners[0]/near),units*near*far/(far-near),packet);
            SetAirVector(12,rot*((_viewCorners[3]-_viewCorners[0])/near),-near/(far-near),packet);
            // Fractional part of Far mode carries the globe offset in 100 km units.
            if (mode==1) mode+=_globeOffsetKm*.01f;
            if (packet==null && _unifiedFrame) mode+=4*_airView;
            SetAirVector(16,rot*((_viewCorners[1]-_viewCorners[0])/near),mode,packet);
        }
        private void IssueOnce(CommandBuffer commands,float[] packet,IntPtr state=default)
        {
            int slot=_nextTicket++ & 15;
            if (_tickets[slot]!=IntPtr.Zero) AirDiscard(_tickets[slot]);
            IntPtr id=_tickets[slot]=AirReserve40(state==IntPtr.Zero?_orbitState:state,packet);
            if (id==IntPtr.Zero) throw new OutOfMemoryException();
            commands.IssuePluginEventAndData(_once,0,id);
        }
        private void BeforeAlpha(Camera c)
        {
            _earlyCommands.Clear();
            IssueOnce(_earlyCommands,_airData);
            _earlyCamera=c;
            c.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,_earlyCommands);
        }
        private static Color ReadRGB(byte[] table,int column,int row,int width)
        {
            int i=8*(width*row+column);
            return new Color(Mathf.HalfToFloat(BitConverter.ToUInt16(table,i)),
                             Mathf.HalfToFloat(BitConverter.ToUInt16(table,i+2)),
                             Mathf.HalfToFloat(BitConverter.ToUInt16(table,i+4)),1);
        }
        private static Color LookupRGB(byte[] data,int w,int h,float u,float v)
        {
            u=(w-1)*Mathf.Clamp01(u); v=(h-1)*Mathf.Clamp01(v);
            int x=Mathf.Min(w-2,(int)u), y=Mathf.Min(h-2,(int)v);
            return Color.Lerp(Color.Lerp(ReadRGB(data,x,y,w),ReadRGB(data,x+1,y,w),u-x),
                              Color.Lerp(ReadRGB(data,x,y+1,w),ReadRGB(data,x+1,y+1,w),u-x),v-y);
        }
        private Color SunFilter(float h,float mu)
        {
            // Same transmittance mapping as the GPU. Keep the existing
            // eclipse calculation responsible for disk visibility.
            const float R=6360, T=6460;
            float H=Mathf.Sqrt((T-R)*(T+R)), r=R+h;
            if (_unifiedFrame && r>=T) {
                // A spacecraft outside the atmosphere can still see the
                // star through the limb. Start that ray at shell entry.
                if (mu>=0) return Color.white;
                float b2=r*r*Mathf.Max(0,1-mu*mu);
                if (b2>=T*T) return Color.white;
                mu=-Mathf.Sqrt(T*T-b2)/T;
                h=T-R;
                r=T;
            }
            float rho=Mathf.Sqrt(h*(R+r));
            float p=Mathf.Max(-rho,r*mu);
            float d=Mathf.Sqrt(Mathf.Max(0,p*p+(T-r)*(T+r)))-p;
            Color tr=LookupRGB(_transmit,256,64,(d-(T-r))/(rho+H-(T-r)),rho/H);
            if (_unifiedFrame) return tr.gamma;
            return Color.Lerp(tr.gamma,Color.white,Mathf.SmoothStep(0,1,Mathf.InverseLerp(85,100,h)));
        }

        private void HideLegacySky(Camera c)
        {
            if (!_skyQueued) return;
            if (c==_mid && UnifiedLocal && !_probeChanged) {
                try { ApplyLocalAirLight(); } catch(Exception e) { AirError(e); }
                return;
            }
            if(c!=_far) return;
            try
            {
                // Sole-owner guard: when _skyQueued is true, NorenStar skips
                // ApplyLightPreCull so apply StarTintGamma right here on Far
                // (including when N31 is a distant proxy in Ashir/Telios's sky!).
                if (_binding.StarLight && !_filteredStar) {
                    _filteredStar=_binding.StarLight;
                    _originalStar=_filteredStar.color;
                    _filteredStar.color=_originalStar*_norenStar.StarTintGamma;
                }
                if (_earlyFarAir) {
                    var m=_airOwner.sharedMaterial;
                    if (!m) { RestoreAir(); return; }
                    QueueBeforeAir(m,2450);
                    if (_unifiedFrame) QueueBackgroundBodies();
                    BeforeAlpha(_far);
                }
                // Keep Unity fog out of the Far pass on both sides of
                // the shell. The model already integrates that path.
                if (!_proxyAir && _continuousAir.Value) {
                    _savedFog=RenderSettings.fog;
                    if (_savedFog) RenderSettings.fog=false;
                }
                if (_insideAir) {
                    if (UnifiedLocal) {
                        if (_clouds == null) _clouds = new CloudLighting(Logger);
                        _clouds.Apply(_binding, _cloudMu);
                    }
                    SetRays(_mid,6360f/_airRadius,2);
                    BeforeAlpha(_mid);
                    SetRays(_far,6360f/_airRadius,1);

                    // Unified Far terrain is lit at each ray endpoint.
                    if (!_unifiedFrame) ApplyLocalAirLight();
                }
                if (_groundSky && !_groundSky.forceRenderingOff) {
                    _hidGround=true; _groundSky.forceRenderingOff=true;
                }
                if (!_proxyAir && !_unifiedFrame && _airData[3]<1)
                {
                    if (_oldSky==null) { _oldSky=new MaterialPropertyBlock(); _fadeSky=new MaterialPropertyBlock(); }
                    _spaceSky.GetPropertyBlock(_oldSky);
                    _spaceSky.GetPropertyBlock(_fadeSky);
                    float alpha=_oldSky.HasFloat(SurfaceAlpha)?_oldSky.GetFloat(SurfaceAlpha):_spaceSky.sharedMaterial.GetFloat(SurfaceAlpha);
                    _fadeSky.SetFloat(SurfaceAlpha,Mathf.Clamp01(alpha)*(1-_airData[3]));
                    _changedSky=true;
                    _spaceSky.SetPropertyBlock(_fadeSky);
                }
                else if (!_proxyAir && _spaceSky && !_spaceSky.forceRenderingOff)
                {
                    _hidSky=true;
                    _spaceSky.forceRenderingOff=true;
                }
                if (_shell && !_shell.forceRenderingOff)
                {
                    _hidShell=true;
                    _shell.forceRenderingOff=true;
                }
            }
            catch(Exception e) { AirError(e); }
        }

        private void ApplyLocalAirLight()
        {
            if (_driveAmbient && !_planetshineOnly.Value && RenderSettings.ambientMode==AmbientMode.Custom) {
                _beforeSky=RenderSettings.ambientProbe;
                var probe=_beforeSky;
                if (_unifiedFrame) {
                    // Replace the captured ambient sky while retaining planetshine.
                    probe=ReflectedLight();
                    probe*=_renderScale;
                }
                // Hemispheric sky irradiance approximated with a
                // constant and a cosine lobe aligned to local up.
                if (!_unifiedFrame || _liveSkyFill) {
                    Color fill=_unifiedFrame ? _indirect*_skyStrength : _indirect;
                    probe.AddAmbientLight(fill*.45f);
                    var up=new Vector3(_airData[0],_airData[1],_airData[2]).normalized;
                    probe.AddDirectionalLight(up,fill,.55f);
                }
                if (_unifiedFrame) _skyProbeFrame=Time.frameCount;
                _probeChanged=true;
                RenderSettings.ambientProbe=probe;
            }
            if (_binding.StarLight) {
                if (!_filteredStar) {
                    _filteredStar=_binding.StarLight;
                    _originalStar=_filteredStar.color;
                }
                _filteredStar.color=_originalStar*_sunFilter*_norenStar.StarTintGamma;
            }
        }
        private void CompositeAir(Camera c)
        {
            if (!_skyQueued) return;
            // The ship and cockpit share the local incident light. Near
            // has no air pass of its own and keeps the HUD untouched.
            if (c==(UnifiedLocal ? _near : _mid)) { RestoreAir(); return; }
            if (c!=_far) return;
            if (!_insideAir && !UnifiedLocal) RestoreAir();
            if (_earlyFarAir) { _airFrame=Time.frameCount; return; }
            try
            {
                _airCommands.Clear();
                var packet=OrbitQueue40(_orbitState,_airData);
                if(packet==IntPtr.Zero) throw new OutOfMemoryException();
                try
                {
                    _airCommands.IssuePluginEventAndData(_orbitCallback,0,packet);
                    Graphics.ExecuteCommandBuffer(_airCommands);
                }
                catch { OrbitCancel(packet); throw; }
                _airFrame=Time.frameCount;
            }
            catch(Exception e) { AirError(e); }
        }
        private void RestoreAir()
        {
            if (!_skyQueued) return;
            _skyQueued=false;
            Camera.onPreCull-=HideLegacySky;
            Camera.onPostRender-=CompositeAir;
            if (_earlyCamera) _earlyCamera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,_earlyCommands);
            _earlyCamera=null;
            foreach (var entry in _earlyMaterials)
                if (entry.material) entry.material.renderQueue=entry.queue;
            _earlyMaterials.Clear();
            if (_probeChanged) RenderSettings.ambientProbe=_beforeSky;
            _probeChanged=false;
            if (_filteredStar) _filteredStar.color=_originalStar;
            _filteredStar=null;
            if (_savedFog) RenderSettings.fog=true;
            _savedFog=false;
            if (_hidGround && _groundSky) _groundSky.forceRenderingOff=false;
            _hidGround=false;
            if (_hidSky && _spaceSky) _spaceSky.forceRenderingOff=false;
            if (_hidShell && _shell) _shell.forceRenderingOff=false;
            if (_changedSky && _spaceSky) _spaceSky.SetPropertyBlock(_oldSky.isEmpty?null:_oldSky);
            _clouds?.Restore();
            _changedSky=_hidSky=_hidShell=false;
        }
        private void StopAir()
        {
            RestoreAir();
            _earlyCommands?.Release();
            _earlyCommands=null;
            for(int i=0;i<_tickets.Length;i++) if (_tickets[i]!=IntPtr.Zero) {
                AirDiscard(_tickets[i]); _tickets[i]=IntPtr.Zero;
            }
            _airCommands?.Release();
            _airCommands=null;
            if(_orbitState!=IntPtr.Zero) OrbitRelease(_orbitState);
            _orbitState=IntPtr.Zero;
            _confirmedOrbit=false;
        }
        private void AirError(Exception e)
        {
            _orbitFailed=true;
            StopAir();
            Logger.LogWarning("Bruneton unavailable. Restoring the game sky. "+e);
        }
        private void DrawAirNotice()
        {
            string message=(!_useBruneton.Value || _stockOverride) ? "Stock atmosphere" :
                _orbitFailed ? "Bruneton unavailable" :
                _airFrame==Time.frameCount ? (_unifiedFrame ? "N31 unified" : "N31 baseline 0.42.5") +
                    (_proxyAir ? " (distant)" : "") : "Bruneton standby";
            if (_airView!=0) message+=" | "+AirViews[_airView]+" | EV held";
            GUI.Box(new Rect(16,_showOverlay.Value?362:55,_airView==0?230:420,28),message);
        }
    }
}
