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
        private Mesh _photosphere;
        private Material _emission;
        private CommandBuffer _sunDraw;
        private readonly Renderer[] _stockSolar = new Renderer[3];
        private readonly bool[] _solarHidden = new bool[3];
        private bool _replacingSun, _solarFailed, _solarReported;
        private float _solarScan;
        private float _solarRatio;
        private Vector4 _solarScreen, _solarGain;
        private const CameraEvent SolarEvent=CameraEvent.AfterSkybox;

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
                _stockSolar[0].gameObject.activeInHierarchy) return true;
            if(Time.unscaledTime<_solarScan) return false;
            _solarScan=Time.unscaledTime+2;
            var type=_binding.ResolveComponent("solar sprites","sunFlareSprite_big","sunFlareSprite_small");
            var holder=type!=null ? GameBinding.FindLive(type) as Component : null;
            if(!holder) return false;
            var big=type.GetField("sunFlareSprite_big").GetValue(holder) as GameObject;
            var small=type.GetField("sunFlareSprite_small").GetValue(holder) as GameObject;
            if(!big || !small || !big.transform.parent || big.transform.parent!=small.transform.parent) return false;
            var disk=big.transform.parent.Find("SunQuad");
            if(!disk || !disk.gameObject.activeInHierarchy) return false;
            _stockSolar[0]=disk.GetComponent<MeshRenderer>();
            _stockSolar[1]=big.GetComponent<Renderer>();
            _stockSolar[2]=small.GetComponent<Renderer>();
            return _stockSolar[0] && _stockSolar[1] && _stockSolar[2];
        }

        private static Mesh MakeStarSphere()
        {
            const int rings=64, sides=128;
            var v=new Vector3[(rings+1)*sides];
            var colors=new Color32[v.Length];
            var indices=new int[6*rings*sides];
            for(int j=0;j<=rings;j++) for(int i=0;i<sides;i++) {
                float a=i*(2*Mathf.PI/sides), b=j*(Mathf.PI/rings);
                int k=j*sides+i;
                v[k]=new Vector3(Mathf.Cos(a)*Mathf.Sin(b),Mathf.Cos(b),Mathf.Sin(a)*Mathf.Sin(b));
                colors[k]=new Color32(255,255,255,255);
                if(j==rings) continue;
                int next=j*sides+(i+1)%sides;
                indices[k*6]=k;indices[k*6+1]=next;indices[k*6+2]=k+sides;
                indices[k*6+3]=next;indices[k*6+4]=next+sides;indices[k*6+5]=k+sides;
            }
            var m=new Mesh{name="Radiance Noren",vertices=v,colors32=colors,triangles=indices};
            m.UploadMeshData(true);
            return m;
        }

        private void PrepareSolar()
        {
            if(!_solarOptics.Value || !_norenStar.Active || _stockOverride || _solarFailed ||
               !_armed || _airView!=0 || !SystemInfo.usesReversedZBuffer ||
               QualitySettings.activeColorSpace!=ColorSpace.Gamma) return;
            try {
                if(!LocateSolar() || !_stockSolar[0].enabled ||
                   (_far.cullingMask & (1<<_stockSolar[0].gameObject.layer))==0) return;
                // Scale centre and radius together for the far camera. This
                // preserves the real star's direction and exact angular size.
                var delta=_model.StarPosition-_far.transform.position;
                double radius=StellarDisk.Radius(_norenStar.EffectiveTempK);
                if(!(radius>0 && _model.StarDistance>0 && delta.magnitude>radius)) return;
                float ratio=(float)(radius/delta.magnitude);
                if(!_emission) {
                    var shader=Shader.Find("Hidden/Internal-Colored");
                    if(!shader || !shader.isSupported) return;
                    _emission=new Material(shader){hideFlags=HideFlags.HideAndDontSave};
                    _emission.SetInt("_SrcBlend",(int)BlendMode.One);
                    _emission.SetInt("_DstBlend",(int)BlendMode.Zero);
                    _emission.SetInt("_ZWrite",0);
                    _emission.SetInt("_ZTest",(int)CompareFunction.LessEqual);
                    _emission.SetInt("_Cull",(int)CullMode.Off);
                    _photosphere=MakeStarSphere();
                    _sunDraw=new CommandBuffer{name="Radiance blackbody photosphere"};
                }
                // Uniform radiance L gives E=pi L sin²(theta) on axis.
                float power=Mathf.Max(0,_starIrradianceNow*_renderScale);
                float peak=Mathf.Pow(power/(Mathf.PI*ratio*ratio),1f/2.2f);
                var tint=_norenStar.StarTintGamma;
                // Negative alpha identifies surviving sphere pixels in the
                // signed HDR stack. Atmospheric transmission preserves alpha.
                _emission.SetVector("_Color",new Vector4(tint.r*peak,tint.g*peak,tint.b*peak,-1));
                float distance=Mathf.Min(delta.magnitude,_far.farClipPlane*.98f/(1+ratio));
                var pos=_far.transform.position+delta.normalized*distance;
                _sunDraw.Clear();
                _sunDraw.DrawMesh(_photosphere,Matrix4x4.TRS(pos,Quaternion.identity,Vector3.one*(distance*ratio)),_emission,0,0);
                _far.AddCommandBuffer(SolarEvent,_sunDraw);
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
                var uv=_far.WorldToViewportPoint(pos);
                if(uv.z<=0 || peak<=0) return;
                float focal=.5f*_far.projectionMatrix.m11;
                _solarScreen=new Vector4((uv.x-.5f)*_far.aspect,uv.y-.5f,focal*ratio,peak);
                _solarGain=new Vector4(Mathf.Clamp(_solarGlare.Value,0,3),Mathf.Clamp(_solarGhosts.Value,0,3),
                    Mathf.Clamp(_solarRays.Value,0,3),focal);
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
            if(_far) _far.RemoveCommandBuffer(SolarEvent,_sunDraw);
            for(int i=0;i<3;i++) if(_stockSolar[i]) _stockSolar[i].forceRenderingOff=_solarHidden[i];
            _replacingSun=false;
        }

        private void ReleaseSolar()
        {
            RestoreSolar();
            _sunDraw?.Release();_sunDraw=null;
            if(_photosphere) Destroy(_photosphere);
            if(_emission) Destroy(_emission);
        }
    }
}
