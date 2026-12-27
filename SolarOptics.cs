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
        private IntPtr _solarState;
        private readonly float[] _diskParams=new float[40];
        private string _solarStatus="waiting", _solarSource;
        private double _solarDistance;
        private int _lastSolarFrame=-10;
        private Vector4 _lastSolarScreen;
        private CommandBuffer _sunDraw;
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
                if(_solarState==IntPtr.Zero) {
                    int hr=MoonNewAlbedo(_world.GetNativeTexturePtr(),_world.GetNativeDepthBufferPtr(),
                        IntPtr.Zero,IntPtr.Zero,out _solarState);
                    if(hr<0 || _solarState==IntPtr.Zero) throw new InvalidOperationException($"solar target 0x{hr:X8}");
                    _sunDraw=new CommandBuffer{name="Radiance blackbody photosphere"};
                    if(_once==IntPtr.Zero) _once=AirOnceCallback();
                }
                int status=OrbitStatus(_solarState);
                if(status<0) throw new InvalidOperationException($"solar draw 0x{status:X8}");
                var local=_far.transform.InverseTransformDirection(direction);
                float focal=.5f*_far.projectionMatrix.m11;
                float power=Mathf.Max(0,_starIrradianceNow*_renderScale);
                float peak=Mathf.Pow(power/(Mathf.PI*ratio*ratio),1f/2.2f);
                var tint=_norenStar.StarTintGamma;
                _sunDraw.Clear();
                if(local.z>0 && peak>0 && Mathf.Abs(local.x)*focal<.5f*_far.aspect*local.z+ratio*(focal+_far.aspect)
                    && Mathf.Abs(local.y)*focal<.5f*local.z+ratio*(focal+1)) {
                    _diskParams[0]=local.x; _diskParams[1]=local.y; _diskParams[2]=local.z; _diskParams[3]=ratio;
                    _diskParams[4]=tint.r*peak; _diskParams[5]=tint.g*peak; _diskParams[6]=tint.b*peak;
                    _diskParams[8]=_far.aspect; _diskParams[9]=focal; _diskParams[19]=204;
                    IssueOnce(_sunDraw,_diskParams,_solarState);
                    _far.AddCommandBuffer(SolarEvent,_sunDraw);
                    _diskQueued=true;
                    _solarScreen=new Vector4(local.x*focal/local.z,local.y*focal/local.z,focal*ratio,peak);
                    _solarGain=new Vector4(Mathf.Clamp(_solarGlare.Value,0,3),Mathf.Clamp(_solarGhosts.Value,0,3),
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

        private void RestoreSolar()
        {
            _solarRatio=0;
            _solarScreen=_solarGain=Vector4.zero;
            if(!_replacingSun) return;
            if(_far && _diskQueued) _far.RemoveCommandBuffer(SolarEvent,_sunDraw);
            _diskQueued=false;
            for(int i=0;i<3;i++) if(_stockSolar[i]) _stockSolar[i].forceRenderingOff=_solarHidden[i];
            _replacingSun=false;
        }

        private void ReleaseSolar()
        {
            RestoreSolar();
            _sunDraw?.Release();_sunDraw=null;
            if(_solarState!=IntPtr.Zero) OrbitRelease(_solarState);
            _solarState=IntPtr.Zero;
        }
    }
}
