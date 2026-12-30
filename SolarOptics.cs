using System;
using UnityEngine;
using UnityEngine.Rendering;
using BepInEx.Configuration;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        private ConfigEntry<bool> _solarOptics;
        private ConfigEntry<float> _solarGlare, _solarGhosts, _solarRays;
        private readonly IntPtr[] _solarStates = new IntPtr[3];
        private readonly float[] _diskParams=new float[40];
        private string _solarStatus="waiting", _solarSource;
        private double _solarDistance;
        private int _lastSolarFrame=-10;
        private Vector4 _lastSolarScreen;
        private readonly CommandBuffer[] _sunDraws = new CommandBuffer[3];
        private Camera _solarCamera;
        private int _solarSlot;
        private readonly Renderer[] _stockSolar = new Renderer[3];
        private readonly bool[] _solarHidden = new bool[3];
        private bool _diskQueued, _replacingSun, _solarFailed, _solarReported;
        private float _solarScan;
        private float _solarRatio;
        private Vector4 _solarScreen, _solarGain;
        private const CameraEvent SolarEvent=CameraEvent.BeforeForwardAlpha;

        private void BindSolar()
        {
            _solarOptics=Config.Bind("SolarOptics","Enabled",true,
                "Render physical Noren sphere and lens response in desktop HDR.");
            _solarGlare=Config.Bind("SolarOptics","Glare",1f,"Veiling glare, 0 to 3.");
            _solarGhosts=Config.Bind("SolarOptics","Reflections",1f,"Internal lens reflections, 0 to 3.");
            _solarRays=Config.Bind("SolarOptics","Rays",1f,"Aperture diffraction, 0 to 3.");
        }

        // Keep the stock simulator body, transform and physics intact. The
        // game renders its visual stand-in on a separate far-camera layer.
        private bool LocateSolar()
        {
            if(_stockSolar[0] && _stockSolar[1] && _stockSolar[2] &&
                _stockSolar[0].transform.parent && _stockSolar[0].transform.parent.gameObject.activeInHierarchy) return true;
            if(Time.unscaledTime<_solarScan) return false;
            _solarScan=Time.unscaledTime+2;
            var type=_binding.ResolveComponent("solar sprites","sunFlareSprite_big","sunFlareSprite_small");
            if(type==null) return false;
            foreach(var instance in Resources.FindObjectsOfTypeAll(type)) {
                var holder=instance as Component;
                if(!holder || !holder.gameObject.activeInHierarchy) continue;
                var root=holder.transform;
                var disk=root.Find("SunQuad");
                if(!disk) continue;
                var big=type.GetField("sunFlareSprite_big")?.GetValue(holder) as GameObject;
                var small=type.GetField("sunFlareSprite_small")?.GetValue(holder) as GameObject;
                var first=big ? big.transform : root.Find("SunFlareSprite");
                var second=small ? small.transform : root.Find("SunFlareSprite (1)");
                if(!first || !second || first==second) continue;
                _stockSolar[0]=disk.GetComponent<Renderer>();
                _stockSolar[1]=first.GetComponent<Renderer>();
                _stockSolar[2]=second.GetComponent<Renderer>();
                if(_stockSolar[0] && _stockSolar[1] && _stockSolar[2]) return true;
            }
            return false;
        }

        private void SolarFallback(string reason)
        {
            if (_solarStatus==reason) return;
            _solarStatus=reason;
            Logger.LogWarning("Stock solar fallback: "+reason);
        }

        private void PrepareSolar()
        {
            if(!_solarOptics.Value || !_norenStar.Active || _stockOverride || _solarFailed ||
               !_armed || _airView!=0) return;
            try {
                if(!SystemInfo.usesReversedZBuffer || QualitySettings.activeColorSpace!=ColorSpace.Gamma) {
                    SolarFallback("incompatible depth or colour space"); return;
                }
                if(!LocateSolar()) { SolarFallback("stock solar hierarchy unavailable"); return; }
                // Use the same direction as the atmosphere and direct light.
                // Only the physical distance determines the angular radius.
                var direction=_binding.StarDirection.normalized;
                double radius=StellarDisk.Radius(_norenStar.EffectiveTempK);
                Vector3 eye=_far.transform.position;
                int body=_binding.ActiveIndex;
                if(_survey.HasValue && _posed) {
                    var pose=_survey.Value;
                    body=pose.body;
                    var locations=_binding.Locations;
                    if(locations!=null && body>=0 && body<locations.Length && locations[body])
                        eye=locations[body].transform.position+pose.offset;
                }
                double distance=_model.StarDistance>0 ? (_model.StarPosition-eye).magnitude : 0;
                _solarSource="transform";
                if(!(distance>radius) && body==NorenStar.StarIndex && _binding.Planet) {
                    distance=(_binding.Planet.transform.position-eye).magnitude;
                    _solarSource="root";
                }
                if(!(distance>radius)) {
                    distance=_norenStar.OrbitDistance(_binding,body);
                    _solarSource="orbit";
                }
                _solarDistance=distance;
                if(!(radius>0 && distance>radius) || direction.sqrMagnitude<.9f) {
                    SolarFallback("invalid stellar geometry"); return;
                }
                float ratio=(float)(radius/distance);
                int slot = _targetSlot;
                if(_solarStates[slot]==IntPtr.Zero) {
                    int hr=MoonNewAlbedo(_world.GetNativeTexturePtr(),_world.GetNativeDepthBufferPtr(),
                        IntPtr.Zero,IntPtr.Zero,out _solarStates[slot]);
                    if(hr<0 || _solarStates[slot]==IntPtr.Zero) throw new InvalidOperationException($"solar target 0x{hr:X8}");
                    _sunDraws[slot]=new CommandBuffer{name="Radiance blackbody photosphere"};
                    if(_once==IntPtr.Zero) _once=AirOnceCallback();
                }
                int status=OrbitStatus(_solarStates[slot]);
                if(status<0) throw new InvalidOperationException($"solar draw 0x{status:X8}");
                var local=_far.transform.InverseTransformDirection(direction);
                var proj=_far.projectionMatrix;
                // OpenXR's angular frustum and the eye texture can have different
                // aspect ratios. Reconstruct rays with the former, address the
                // post-process in image heights with the latter.
                bool stereo=_vrRenderingEye>=0;
                float aspect=stereo ? (float)_world.width/_world.height : _far.aspect;
                float rayAspect=stereo ? proj.m11/proj.m00 : aspect;
                float focal=.5f*proj.m11;
                float focalX=stereo ? .5f*proj.m00*aspect : focal;
                float sx=local.x*focalX/Mathf.Max(1e-6f,local.z)-.5f*proj.m02*aspect;
                float sy=local.y*focal/Mathf.Max(1e-6f,local.z)-.5f*proj.m12;
                float power=Mathf.Max(0,_starIrradianceNow*_renderScale);
                float peak=Mathf.Pow(power/(Mathf.PI*ratio*ratio),1f/2.2f);
                var tint=_norenStar.StarTintGamma;
                var cmd=_sunDraws[slot];
                cmd.Clear();
                if(local.z>0 && peak>0 && Mathf.Abs(sx)<.5f*aspect+ratio*(focalX+aspect)
                    && Mathf.Abs(sy)<.5f+ratio*(focal+1)) {
                    _diskParams[0]=local.x; _diskParams[1]=local.y; _diskParams[2]=local.z; _diskParams[3]=ratio;
                    _diskParams[4]=tint.r*peak; _diskParams[5]=tint.g*peak; _diskParams[6]=tint.b*peak;
                    _diskParams[8]=rayAspect; _diskParams[9]=focal; _diskParams[10]=proj.m02; _diskParams[11]=proj.m12; _diskParams[19]=204;
                    IssueOnce(cmd,_diskParams,_solarStates[slot]);
                    _far.AddCommandBuffer(SolarEvent,cmd);
                    _solarCamera=_far;
                    _solarSlot=slot;
                    _diskQueued=true;
                    _solarScreen=new Vector4(sx,sy,focal*ratio,peak);
                    _solarGain=new Vector4(Mathf.Clamp(_liveSolarGlare ?? _solarGlare.Value,0,3),Mathf.Clamp(_solarGhosts.Value,0,3),
                        Mathf.Clamp(_solarRays.Value,0,3),focal);
                }
                _solarStatus=status==1 ? "drawn" : "ready";
                _lastSolarScreen=_solarScreen;
                _lastSolarFrame=Time.frameCount;
                _solarRatio=ratio;
                if (!_solarReported) {
                    Logger.LogInfo($"Noren solar optics active at {_norenStar.EffectiveTempK:F0} K, diameter {2*Mathf.Asin(ratio)*Mathf.Rad2Deg:F3} degrees.");
                    _solarReported=true;
                }
                _replacingSun=true;
                for(int i=0;i<3;i++) {
                    _solarHidden[i]=_stockSolar[i].forceRenderingOff;
                    _stockSolar[i].forceRenderingOff=true;
                }
            } catch(Exception e) {
                RestoreSolar(); _solarFailed=true;
                Logger.LogWarning("Solar optics disabled. "+e.Message);
            }
        }

        private readonly float[] _solarData=new float[8];
        private float[] SolarFrame()
        {
            if(!_replacingSun || _solarScreen.z<=0) return null;
            for(int i=0;i<4;i++) {
                _solarData[i]=_solarScreen[i];
                _solarData[i+4]=_solarGain[i];
            }
            return _solarData;
        }

        private void DetachSolarCommand()
        {
            if (!_diskQueued) return;
            if (_solarCamera && _sunDraws[_solarSlot] != null)
                _solarCamera.RemoveCommandBuffer(SolarEvent, _sunDraws[_solarSlot]);
            _solarCamera = null;
            _diskQueued = false;
        }

        private void RestoreSolar()
        {
            _solarRatio=0;
            _solarScreen=_solarGain=Vector4.zero;
            if(!_replacingSun) return;
            DetachSolarCommand();
            for(int i=0;i<3;i++) if(_stockSolar[i]) _stockSolar[i].forceRenderingOff=_solarHidden[i];
            _replacingSun=false;
        }

        private void ReleaseSolarSlot(int slot)
        {
            if (_diskQueued && _solarSlot == slot) DetachSolarCommand();
            _sunDraws[slot]?.Release(); _sunDraws[slot] = null;
            if (_solarStates[slot] != IntPtr.Zero) OrbitRelease(_solarStates[slot]);
            _solarStates[slot] = IntPtr.Zero;
        }

        private void ReleaseSolar()
        {
            RestoreSolar();
            for (int i = 0; i < _solarStates.Length; i++) ReleaseSolarSlot(i);
        }
    }
}
