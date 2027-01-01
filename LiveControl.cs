using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using BepInEx;
using UnityEngine;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        [DllImport("RadianceBloom")] private static extern int OrbitReload(IntPtr state,byte[] code,int bytes);
        private string _liveDir, _session, _pending;
        private float _pollAt, _liveEV, _liveHeight=-1, _bearing, _pitch;
        private float? _liveScatter, _liveGlint, _liveTosGlint;
        private bool? _liveBloom;
        private float? _liveBloomIntensity, _liveBloomThreshold, _liveSolarGlare;
        private float GlobeGlint => Mathf.Clamp01(_liveGlint ?? _globeGlint.Value);
        private float TeliosGlobeGlint => Mathf.Clamp01(_liveTosGlint ?? _teliosGlobeGlint.Value);
        private byte[] _liveProgram;
        private bool _liveHold, _locked, _posed;
        private Quaternion _lockedRotation;
        private readonly Vector3[] _positions=new Vector3[3];
        private readonly Quaternion[] _rotations=new Quaternion[3];
        private int _poseBody, _poseFrame=-1;
        private float AirScale => _liveScatter ?? _airGain.Value;
        private Camera StackCamera(int i) => i==0 ? _far : i==1 ? _mid : _near;

        private void SetLiveCamera(Vector3 origin,Quaternion rotation)
        {
            if (_posed) return;
            _oldFarClip=_far.farClipPlane;
            if(_survey.HasValue) _far.farClipPlane=Mathf.Max(_oldFarClip,_survey.Value.offset.magnitude*1.5f);
            Vector3 delta=origin-_far.transform.position;
            Quaternion turn=rotation*Quaternion.Inverse(_far.transform.rotation);
            for(int i=0;i<3;i++) {
                var t=StackCamera(i).transform;
                _positions[i]=t.position;
                _rotations[i]=t.rotation;
                t.SetPositionAndRotation(t.position+delta,turn*t.rotation);
            }
            _posed=true;
            _poseFrame=Time.frameCount;
            Camera.onPostRender+=LiveRendered;
        }
        private void LiveRendered(Camera c) { if(c==_near) RestoreLiveCamera(); }
        private void RestoreLiveCamera()
        {
            if(!_posed) return;
            Camera.onPostRender-=LiveRendered;
            for(int i=0;i<3;i++) {
                var c=StackCamera(i);
                if(c) c.transform.SetPositionAndRotation(_positions[i],_rotations[i]);
            }
            if(_far) _far.farClipPlane=_oldFarClip;
            _posed=false;
        }
        // Reposition only the rendering cameras, leaving the vessel and save alone.
        private void LiveAltitude(Vector3 center, float bodyRadius)
        {
            if(_liveHeight<0 || !_isN31 || _poseBody!=_checkedBody) return;
            Vector3 up=(_far.transform.position-center).normalized;
            Vector3 north=Vector3.ProjectOnPlane(Vector3.up,up);
            if(north.sqrMagnitude<1e-5f) north=Vector3.ProjectOnPlane(Vector3.forward,up);
            var look=Quaternion.LookRotation(north,up)*Quaternion.Euler(-_pitch,_bearing,0);
            _lastAltitude=new Viewpoint{body=_checkedBody,offset=up*(bodyRadius+_liveHeight*1000),rotation=look};
            SetLiveCamera(center+up*(bodyRadius+_liveHeight*1000),look);
        }
        private void LoadProgram(byte[] data)
        {
            int count = 0;
            for (int slot = 0; slot < _airStateSlots.Length; slot++)
            {
                foreach (var st in _airStateSlots[slot].Values)
                {
                    if (st.OrbitState == IntPtr.Zero) continue;
                    int hr = OrbitReload(st.OrbitState, data, data?.Length ?? 0);
                    if (hr < 0) throw new InvalidDataException($"Shader rejected on {st.Profile.DisplayName} 0x{hr:X8}");
                    count++;
                }
            }
            if (count == 0) throw new InvalidOperationException("No active atmosphere renderer");
            _liveProgram = data;
        }
        private const float DefaultSkyStrength=.35f;
        private float? _liveGainCap;
        private float _skyStrength=DefaultSkyStrength, _dayMeter=1f;
        private bool _shareTwilight=true, _liveSkyFill=true, _liveShine=true;
        private int _skyProbeFrame=-2;
        private void ResetLive()
        {
            _liveGainCap=null; _skyStrength=DefaultSkyStrength; _dayMeter=1f;
            _liveBloom=null; _liveBloomIntensity=_liveBloomThreshold=_liveSolarGlare=null;
            _shareTwilight=_liveSkyFill=_liveShine=_liveRemoveAirRush=true; _shineSource="all";
            _testRangeGm=0; _stablePoints=true; _liveOutposts=null; _norenStar.ResetLive(); _liveSkyExp=null;
            EndSurvey(); _holdGain=_liveHold=false; _liveEV=0; _liveScatter=_liveGlint=_liveTosGlint=null; _surgeStrength=1; _regolith=true;
            _airView=0; _compareAir=_stockOverride=false;
            if(_liveProgram!=null) {
                bool any=false;
                for(int slot=0;slot<_airStateSlots.Length && !any;slot++)
                    foreach(var st in _airStateSlots[slot].Values)
                        if(st.OrbitState!=IntPtr.Zero) { any=true; break; }
                if(any) LoadProgram(null);
            }
            _liveProgram=null;
        }
        private static float Number(string s,float lo,float hi)
        {
            if(!float.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out float n) ||
               !(n>=lo && n<=hi)) throw new ArgumentException("Number out of range");
            return n;
        }
        private static void Publish(string path,string value)
        {
            File.WriteAllText(path+".tmp",value);
            if(File.Exists(path)) File.Delete(path);
            File.Move(path+".tmp",path);
        }
        private void Reply(string value)
        {
            string id=_pending;
            _pending=null;
            try { Publish(Path.Combine(_liveDir,id+".reply"),value); }
            catch(Exception e) { Logger.LogWarning("Live reply failed "+e.Message); }
        }
        private void PollLive()
        {
            if(_pending!=null || Time.realtimeSinceStartup<_pollAt) return;
            _pollAt=Time.realtimeSinceStartup+.15f;
            try {
                if(_session==null) {
                    _liveDir=Path.Combine(Paths.BepInExRootPath,"RadianceLive");
                    Directory.CreateDirectory(_liveDir);
                    string token=System.Guid.NewGuid().ToString("N");
                    Publish(Path.Combine(_liveDir,"session"),token);
                    _session=token;
                    Logger.LogInfo("Desktop controls ready in "+_liveDir);
                }
                string path=Path.Combine(_liveDir,"command");
                if(!File.Exists(path)) return;
                var file=new FileInfo(path);
                if(file.Length>512 || Math.Abs((DateTime.UtcNow-file.LastWriteTimeUtc).TotalSeconds)>10) {
                    File.Delete(path); return;
                }
                string[] a=File.ReadAllText(path).Trim().Split(' ');
                File.Delete(path);
                if(a.Length<3 || a[0]!=_session || !System.Guid.TryParseExact(a[1],"N",out var id)) return;
                _pending=id.ToString("N");
                if(!DesktopOnly()) throw new InvalidOperationException("Desktop only");
                if(a[2]=="status") { Reply("OK "+LiveStatus()); return; }
                if(a[2]=="reset") { ResetLive(); Reply("OK reset"); return; }
                if(!_armed || !_enabled.Value) throw new InvalidOperationException("Renderer not armed");
                string arg=a.Length>3 ? a[3] : "";
                switch(a[2]) {
                    case "capture": StartCoroutine(LiveCapture()); return;
                    case "pointview":
                        _testRangeGm=arg=="off"?0:Number(arg,5,1000);
                        Reply("OK rangeGm="+_testRangeGm); return;
                    case "points": {
                        if(arg!="") _stablePoints=Number(arg,0,1)>0;
                        string state=$"OK points={_stablePoints} failed={_pointsFailed}";
                        foreach(var b in (_testRangeGm>0?_testPoints:_points))if(b!=null && b.pixels>0)state+=FormattableString.Invariant($" {b.code}={b.pixels:F3}px,{b.phase:F2}deg,{b.starGm:F2}Gm,{b.flux:G5},{b.x:F2},{b.y:F2}");
                        Reply(state); return;
                    }
                    case "disks": StartCoroutine(LiveCapture(arg.ToUpperInvariant())); return;
                    case "perf": StartCoroutine(LivePerf((int)Number(arg,10,600))); return;
                    case "hold":
                        _liveHold=Number(arg,0,1)>0;
                        if(!_liveHold) _holdGain=false;
                        break;
                    case "ev": _liveEV=Number(arg,-5,5); break;
                    case "gaincap": _liveGainCap=Number(arg,.01f,16); break;
                    case "skystrength": _skyStrength=Number(arg,0,1); break;
                    case "daymeter": _dayMeter=Number(arg,0,1); break;
                    case "twilight": _shareTwilight=Number(arg,0,1)>.5f; break;
                    case "skyfill": _liveSkyFill=Number(arg,0,1)>.5f; break;
                    case "bounce":
                        if (arg=="") {
                            Reply($"OK source={_shineSource} N31={_n31Shine} ASH={_ashShine} TOS={_tosShine} tiles={_tileFrame>=Time.frameCount-1} tileAmbient={_lastTileAmbient:G5} applied={_planetLighting.AppliedShine:G5} lastAmbient={_n31Ambient:G5}/{_ashAmbient:G5}/{_tosAmbient:G5}");
                            return;
                        }
                        if (arg!="all" && arg!="off" && arg!="N31" && arg!="ASH" && arg!="TOS")
                            throw new ArgumentException("bounce all/off/N31/ASH/TOS");
                        _shineSource=arg; break;
                    case "shine": _liveShine=Number(arg,0,1)>.5f; break;
                    case "planetshader":
                        _usePlanetShader=Number(arg,0,1)>.5f;
                        if(!_usePlanetShader) RestorePlanetShaders();
                        Reply($"OK planetshader={(_usePlanetShader?1:0)} loaded={(_planetOpaque && _planetFade)} swaps={_stockPlanetShaders.Count}");
                        return;
                    case "airrush": _liveRemoveAirRush=Number(arg,0,1)<.5f; break;
                    case "surfinfo": {
                        var parts=new System.Collections.Generic.List<string>();
                        if(_landscape) {
                            var lm=_landscapeMaterial?.Invoke(_landscape);
                            if(lm) {
                                var props=new System.Collections.Generic.List<string>();
                                var sh=lm.shader;
                                if(sh) {
                                    int n=sh.GetPropertyCount();
                                    for(int i=0;i<n;i++) {
                                        var t=sh.GetPropertyType(i);
                                        string nm=sh.GetPropertyName(i);
                                        bool match=nm.IndexOf("Ambient",StringComparison.OrdinalIgnoreCase)>=0 ||
                                                   nm.IndexOf("Star",StringComparison.OrdinalIgnoreCase)>=0 ||
                                                   nm.IndexOf("Sun",StringComparison.OrdinalIgnoreCase)>=0 ||
                                                   nm.IndexOf("Light",StringComparison.OrdinalIgnoreCase)>=0 ||
                                                   nm.IndexOf("Color",StringComparison.OrdinalIgnoreCase)>=0;
                                        if(!match) continue;
                                        if(t==UnityEngine.Rendering.ShaderPropertyType.Float||t==UnityEngine.Rendering.ShaderPropertyType.Range)
                                            props.Add($"{nm}={lm.GetFloat(nm):G4}");
                                        else if(t==UnityEngine.Rendering.ShaderPropertyType.Color)
                                            props.Add($"{nm}={lm.GetColor(nm)}");
                                    }
                                }
                                parts.Add($"tile={lm.name}({sh?.name}):[{string.Join(",",props)}]");
                            }
                        } else parts.Add("tile=<none>");
                        var mpb=new MaterialPropertyBlock();
                        foreach(var pair in new[]{("full",_planetLighting?.FullScaleSurface),("ash",_planetLighting?.AshirDisk),("tos",_planetLighting?.TeliosDisk),("n31",_planetLighting?.DistantN31)}) {
                            var r=pair.Item2;
                            if(!r||!r.sharedMaterial) { parts.Add($"{pair.Item1}=<none>"); continue; }
                            r.GetPropertyBlock(mpb);
                            var m=r.sharedMaterial;
                            float amb=mpb.HasFloat(SurfaceAmbient)?mpb.GetFloat(SurfaceAmbient):(m.HasProperty(SurfaceAmbient)?m.GetFloat(SurfaceAmbient):-1);
                            float star=mpb.HasFloat(LocalSunId)?mpb.GetFloat(LocalSunId):(m.HasProperty(LocalSunId)?m.GetFloat(LocalSunId):-1);
                            parts.Add($"{pair.Item1}={r.name}/{m.name}({m.shader?.name}):amb={amb:G5},star={star:G5}");
                        }
                        parts.Add($"tp_ash={_ashirLight.lastTwoPass}(amb={_ashirLight.lastSavedAmb:G4},{_ashirLight.lastProbeInfo})");
                        parts.Add($"tp_tos={_teliosLight.lastTwoPass}(amb={_teliosLight.lastSavedAmb:G4},{_teliosLight.lastProbeInfo})");
                        Reply("OK "+string.Join(" | ",parts));
                        return;
                    }
                    case "skyinfo": {
                        var parts = new System.Collections.Generic.List<string>();
                        parts.Add($"fog={RenderSettings.fog} fogCol={RenderSettings.fogColor} skybox={(RenderSettings.skybox ? RenderSettings.skybox.name + "(" + RenderSettings.skybox.shader?.name + ")" : "<none>")}");
                        foreach (var cam in new[] { _far, _mid, _near })
                            if (cam) parts.Add($"{cam.name}:clip={cam.nearClipPlane:G4}..{cam.farClipPlane:G4},clear={cam.clearFlags},bg={cam.backgroundColor}");
                        foreach (var r in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None)) {
                            if (!r || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy) continue;
                            string sh = r.sharedMaterial && r.sharedMaterial.shader ? r.sharedMaterial.shader.name : "";
                            string nm = r.name;
                            if (nm.IndexOf("Atmo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                nm.IndexOf("Sky", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                nm.IndexOf("Horizon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                sh.IndexOf("Atmo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                sh.IndexOf("Sky", StringComparison.OrdinalIgnoreCase) >= 0) {
                                parts.Add($"R:{nm}({sh},q={r.sharedMaterial?.renderQueue},L={r.gameObject.layer},p={r.transform.parent?.name})");
                            }
                        }
                        Reply("OK " + string.Join(" | ", parts));
                        return;
                    }
                    case "solar":
                        Reply($"OK solar={_solarStatus} active={Time.frameCount-_lastSolarFrame<=1} source={_solarSource} distanceM={_solarDistance:G7} screen={_lastSolarScreen}");
                        return;
                    case "meter": {
                        var cams = new System.Collections.Generic.List<string>();
                        foreach (var cam in Camera.allCameras) {
                            if (!cam) continue;
                            bool hasG = _graderType != null && cam.GetComponent(_graderType) != null;
                            if (hasG || cam == _near || cam == _mid || cam == _far) {
                                var tt = cam.targetTexture;
                                string tinfo = tt ? $"{tt.name}({tt.width}x{tt.height}/{tt.format})" : "screen";
                                cams.Add($"{cam.name}[d={cam.depth:F0},g={(hasG?1:0)},tt={tinfo},hdr={(cam.allowHDR?1:0)}]");
                            }
                        }
                        string sl = _binding.StarLight ? $"({_binding.StarLight.color.r:F3},{_binding.StarLight.color.g:F3},{_binding.StarLight.color.b:F3})/i={_binding.StarLight.intensity:G4}" : "none";
                        string os = $"({_originalStar.r:F3},{_originalStar.g:F3},{_originalStar.b:F3})";
                        Color st = _norenStar.StarTintGamma;
                        string ts = $"({st.r:F3},{st.g:F3},{st.b:F3})";
                        Reply(FormattableString.Invariant(
                            $"OK gain={_exposure.Gain:G5} scale={_renderScale:G5} mscale={_measuredScale:G5} used={_exposure.UsingMeasured} atMin={_exposure.GainAtMin} atMax={_exposure.GainAtMax} dom={_exposure.Dominant} hist={_histLight:G5} mLum={_measuredLuminance:G5} mMax={_measuredMax:G5} p99={_measuredP99:G5} clip={_measuredClipped:F3} over={_measuredOverOne:F3} dark={_darkFraction:F3} pred={_exposure.PredictedLuminance:G5} valid={_lastMeterValid}/{_lastMeterTotal} nan={_lastMeterNaN} src={_sourceW}x{_sourceH}/{_sourceFormat} skipSec={_skippedSecondaryMeters} sec={_lastSecondaryCamName}({_lastSecondaryCamW}x{_lastSecondaryCamH}) starLight={sl} origStar={os} filtered={(_filteredStar!=null)} tint={ts} cams={string.Join(";", cams)}"));
                        return;
                    }
                    case "outposts":
                        if(arg=="reset") _liveOutposts=null;
                        else if(arg!="") _liveOutposts=Number(arg,0,3);
                        Reply($"OK gain={OutpostGain} sites={_sites.Count} submitted={_submittedLights}");
                        return;
                    case "star":
                        Reply("OK "+_norenStar.Summary(_binding));
                        return;
                    case "starmass":
                        _norenStar.LiveMassSolar=Number(arg,0.05f,10f);
                        _norenStar.UpdateOrbits(_binding,Logger);
                        break;
                    case "startemp":
                        _norenStar.LiveTemperatureK=Number(arg,0f,15000f);
                        break;
                    case "starspec":
                        _norenStar.LiveSpectrumStrength=Number(arg,0f,1f);
                        break;
                    case "adapt":
                        _norenStar.LiveAdaptation=Number(arg,0f,1f);
                        break;
                    case "tint": {
                        var bodies=_binding.Bodies;
                        var parts=new System.Collections.Generic.List<string>();
                        if(bodies!=null) {
                            for(int i=0;i<bodies.Length;i++) {
                                if(!bodies[i]) continue;
                                string code=bodies[i].bodyName.ToString();
                                if(code!="N31" && code!="ASH" && code!="TOS") continue;
                                Color d=_binding.BodyTint(i,1), n=_binding.BodyTint(i,0);
                                parts.Add($"{code}:day=({d.r:F3},{d.g:F3},{d.b:F3})/night=({n.r:F3},{n.g:F3},{n.b:F3})");
                            }
                        }
                        Reply($"OK sunUp={_model.SunUp:F3} alt={_binding.Altitude:F0} " + string.Join(" ", parts));
                        return;
                    }
                    case "surge": _surgeStrength=Number(arg,0,1); break;
                    case "regolith": _regolith=Number(arg,0,1)>.5f; break;
                    case "twopass": _twoPassMoon=Number(arg,0,1)>.5f; break;
                    case "glint": _liveGlint=Number(arg,0,1); break;
                    case "tosglint": _liveTosGlint=Number(arg,0,1); break;
                    case "skyexp": _liveSkyExp=Number(arg,1,6); break;
                    case "scatter": _liveScatter=Number(arg,0,8); break;
                    case "bloom":
                        if(arg=="reset") _liveBloom=null;
                        else if(arg!="") _liveBloom=Number(arg,0,1)>.5f;
                        Reply(FormattableString.Invariant($"OK bloom={(_liveBloom ?? _bloomOn.Value)} intensity={_bloomIntensity:G4} threshold={_threshold:G4} glare={(_liveSolarGlare ?? _solarGlare.Value):G4}"));
                        return;
                    case "bloomintensity":
                        if(arg=="reset") _liveBloomIntensity=null;
                        else if(arg!="") _liveBloomIntensity=Number(arg,0,2);
                        Reply(FormattableString.Invariant($"OK bloom={(_liveBloom ?? _bloomOn.Value)} intensity={(_liveBloomIntensity ?? _bloomIntensityCfg.Value):G4} threshold={_threshold:G4}"));
                        return;
                    case "bloomthreshold":
                        if(arg=="reset") _liveBloomThreshold=null;
                        else if(arg!="") _liveBloomThreshold=Number(arg,0,4);
                        Reply(FormattableString.Invariant($"OK bloom={(_liveBloom ?? _bloomOn.Value)} intensity={_bloomIntensity:G4} threshold={(_liveBloomThreshold ?? _thresholdCfg.Value):G4}"));
                        return;
                    case "glare":
                        if(arg=="reset") _liveSolarGlare=null;
                        else if(arg!="") _liveSolarGlare=Number(arg,0,3);
                        Reply(FormattableString.Invariant($"OK glare={(_liveSolarGlare ?? _solarGlare.Value):G4}"));
                        return;
                    case "view":
                        if(!UnifiedAir || _stockOverride || _airFrame<Time.frameCount-1)
                            throw new InvalidOperationException("Unified N31 not visible");
                        _airView=(int)Number(arg,0,AirViews.Length-1); break;
                    case "mode":
                        if(arg!="stock" && arg!="unified" && arg!="baseline") throw new ArgumentException("Unknown mode");
                        _airView=0; _stockOverride=arg=="stock";
                        _compareAir=(arg=="unified")!=_physicalAir.Value; break;
                    case "camera":
                        if(arg=="off") { ReleaseView(); break; }
                        if(!_far || _armedFrame<Time.frameCount-1) throw new InvalidOperationException("No desktop stack");
                        _lockedRotation=arg=="lock" ? _far.transform.rotation :
                            Quaternion.Euler(Number(arg,-90,90),Number(a[4],-360,360),Number(a[5],-360,360));
                        _survey=null; _liveHeight=-1; _locked=true; _poseBody=_binding.ActiveIndex; break;
                    case "altitude":
                        if(!_isN31 || !_unifiedFrame || _airFrame<Time.frameCount-1)
                            throw new InvalidOperationException("Requires local unified N31");
                        var height=Number(arg,0,5000);
                        var bearing=Number(a[4],-360,360);
                        _pitch=Number(a[5],-90,90); _bearing=bearing;
                        _survey=null; _liveHeight=height; _locked=false; _poseBody=_binding.ActiveIndex; break;
                    case "reload":
                        string shader=Path.Combine(_liveDir,_pending+".dxbc");
                        if(new FileInfo(shader).Length>262144) throw new InvalidDataException("Oversized shader");
                        LoadProgram(File.ReadAllBytes(shader)); break;
                    case "revert": LoadProgram(null); break;
                    default: Reply("OK "+SurveyCommand(a)); return;
                }
                Reply("OK "+a[2]);
            } catch(Exception e) {
                if(_pending!=null) Reply("ERROR "+e.Message);
                else { _pollAt+=5; Logger.LogWarning("Live control "+e.Message); }
            }
        }
        private string LiveStatus() => FormattableString.Invariant(
            $"frame={Time.frameCount} armed={_armed} body={_binding?.ActiveBodyName} altitude_m={_binding?.Altitude:F0} air={_airFrame>=Time.frameCount-1} unified={_unifiedFrame && !_stockOverride} view={_airView} scale={_renderScale:G6} held={_liveHold || _holdGain || _airView!=0} manualHold={_holdGain} liveHold={_liveHold} ev={_liveEV} scatter={AirScale} bloom={(_bloomWanted?1:0)} bloomi={_bloomIntensity:G4} bloomt={_threshold:G4} glare={(_liveSolarGlare ?? _solarGlare.Value):G4} gaincap={SceneCeiling:G4} twilight={_shareTwilight} weight={_twilightWeight:F3} sunEl={Mathf.Asin(Mathf.Clamp(_cloudMu,-1f,1f))*Mathf.Rad2Deg:F3} sunFilter={_lastTwilightSun:F4} skystrength={_skyStrength} daymeter={_dayMeter} daylight={_captureDaylight:F3} skyprobe={_skyProbeFrame>=Time.frameCount-1} skyfill={(_liveSkyFill?1:0)} shine={(_liveShine?1:0)} shineActive={ShineEnabled} regolith={_regolith} twopass={(_twoPassMoon?1:0)} surge={_surgeStrength} ash={_ashirLight.phase:F3}/{_ashirLight.radius:F3}/{_ashirLight.gain:F4} tos={_teliosLight.phase:F3}/{_teliosLight.radius:F3}/{_teliosLight.gain:F4} glint={GlobeGlint} tosglint={TeliosGlobeGlint} proxy={_proxyAir} custom={_liveProgram!=null} camera_km={_liveHeight} posed={_poseFrame>=Time.frameCount-1} survey=1 paused={_paused} clean={_clean} size={Screen.width}x{Screen.height}");
        private IEnumerator LiveCapture(string omit=null)
        {
            yield return null;
            if(omit!=null) {
                _diskReport=null; _omitDisk=omit; _diskFrame=-1;
                Camera.onPreCull+=ProbeDisks;
                Camera.onPostRender+=RestoreDisk;
            }
            try { yield return new WaitForEndOfFrame(); }
            finally { if(omit!=null) EndDiskProbe(); }
            if(omit!=null && (_diskFrame!=Time.frameCount || _diskReport==null)) {
                Reply("ERROR Missing Far camera or requested remote disk");
                yield break;
            }
            Texture2D image=null;
            var saved=RenderTexture.active;
            try {
                if(!DesktopOnly() || _armedFrame!=Time.frameCount) throw new InvalidOperationException("No desktop HDR frame");
                if((_survey.HasValue || _locked || _liveHeight>=0) && _poseFrame!=Time.frameCount) throw new InvalidOperationException("Camera override unavailable");
                RenderTexture.active=null;
                image=new Texture2D(Screen.width,Screen.height,TextureFormat.RGB24,false);
                image.ReadPixels(new Rect(0,0,image.width,image.height),0,0,false);
                File.WriteAllBytes(Path.Combine(_liveDir,_pending+".png"),image.EncodeToPNG());
                Reply("OK "+LiveStatus()+(omit==null?"":_diskReport));
            } catch(Exception e) { Reply("ERROR "+e.Message); }
            finally { RenderTexture.active=saved; if(image) Destroy(image); }
        }
        private IEnumerator LivePerf(int count)
        {
            var samples=new float[count];
            // Sample after all camera controllers have run, without altering
            // physics, input or the camera transforms.
            var end=new WaitForEndOfFrame();
            yield return end;
            var cam=_near;
            var pos=cam ? cam.transform.position : Vector3.zero;
            var rot=cam ? cam.transform.rotation : Quaternion.identity;
            int moves=0, turns=0, fixedFrames=0, turnsBetweenTicks=0;
            float tick=Time.fixedTime;
            for(int i=0;i<count;i++)
            {
                yield return end;
                samples[i]=Time.unscaledDeltaTime*1000;
                bool advanced=Time.fixedTime!=tick;
                tick=Time.fixedTime;
                if(advanced) fixedFrames++;
                if(!cam || cam!=_near || !DesktopOnly()) { cam=null; continue; }
                var t=cam.transform;
                var next=t.rotation;
                if(!pos.Equals(t.position)) moves++;
                if(!rot.Equals(next))
                {
                    turns++;
                    if(!advanced) turnsBetweenTicks++;
                }
                pos=t.position;
                rot=next;
            }
            Array.Sort(samples);
            float sum=0; foreach(float v in samples) sum+=v;
            Reply(FormattableString.Invariant($"OK frames={count} mean_ms={sum/count:F3} median_ms={samples[count/2]:F3} p95_ms={samples[(count*95-1)/100]:F3} fixed_ms={Time.fixedDeltaTime*1000:F3} physics_frames={fixedFrames} cameraValid={cam!=null} moved={moves} rotated={turns} rotated_between_ticks={turnsBetweenTicks}"));
        }
    }
}
