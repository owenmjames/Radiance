using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.Rendering;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        private struct Site { public Vector3 normal; public float radius; public string code; }
        private struct OutpostBodyCache
        {
            public CelestialBodyProperties body;
            public string code;
            public Renderer disk;
            public MeshFilter mesh;
            public Renderer full;
            public MeshFilter fullMesh;
        }
        private static readonly Vector3[] Ring = BuildRing();
        private static Vector3[] BuildRing()
        {
            var r = new Vector3[13];
            for (int i = 0; i <= 12; i++)
            {
                float a = i * Mathf.PI / 6f;
                r[i] = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f) * 1.65f;
            }
            return r;
        }
        private readonly List<Site> _sites=new List<Site>();
        private OutpostBodyCache[] _outpostCache=Array.Empty<OutpostBodyCache>();
        private ConfigEntry<float> _outpostGain;
        private float? _liveOutposts;
        private float OutpostGain => Mathf.Clamp(_liveOutposts??_outpostGain.Value,0,3);
        private Material _pointMaterial;
        private int _submittedLights;
        private bool _pointFailed;

        private void LoadOutposts()
        {
            try {
                using(var stream=typeof(RadiancePlugin).Assembly.GetManifestResourceStream("Radiance.Outposts"))
                using(var data=new BinaryReader(stream)) {
                    while(stream.Position<stream.Length) {
                        string code=new string(data.ReadChars(3));
                        float radius=data.ReadSingle(),lon=data.ReadSingle(),lat=data.ReadSingle();
                        _sites.Add(new Site {code=code,normal=Radial(lat,lon),radius=radius});
                    }
                }
                Logger.LogInfo($"Loaded {_sites.Count} outposts");
            } catch(Exception e) {
                _sites.Clear();
                Logger.LogWarning("Outpost data unavailable: "+e);
            }
        }

        private void EnsurePointMaterial()
        {
            if(!_pointMaterial) {
                var shader=Shader.Find("Hidden/Internal-Colored");
                if(!shader || !shader.isSupported) throw new Exception("Missing Internal-Colored shader");
                _pointMaterial=new Material(shader){hideFlags=HideFlags.HideAndDontSave};
                _pointMaterial.SetInt("_SrcBlend",(int)BlendMode.One);
                _pointMaterial.SetInt("_DstBlend",(int)BlendMode.One);
                _pointMaterial.SetInt("_Cull",(int)CullMode.Off);
                _pointMaterial.SetInt("_ZWrite",0);
                _pointMaterial.SetInt("_ZTest",(int)CompareFunction.LessEqual);
            }
        }

        // Draw into Far before Mid/Near and scene grading. Keep depth testing
        // so another globe or a foreground ridge can hide a site.
        private void DrawOutposts(Camera cam)
        {
            if (_stockPhoto) return;
            if(cam!=_far || _planetLighting==null || !_armed || !_enabled.Value || _pointFailed) return;
            _submittedLights=0;
            if(OutpostGain<=0 || _renderScale<=0f || _sites.Count==0 || _model.StarDir.sqrMagnitude<.5f) return;
            try {
                EnsurePointMaterial();
                if(!_pointMaterial.SetPass(0)) throw new Exception("Point pass unavailable");
                GL.PushMatrix();
                try {
                    GL.LoadIdentity();
                    GL.LoadProjectionMatrix(cam.projectionMatrix);
                    var bodies=_binding.Bodies;
                    if(bodies==null)return;
                    if(_outpostCache.Length<bodies.Length) Array.Resize(ref _outpostCache,bodies.Length);
                    GL.Begin(GL.TRIANGLES);
                    try {
                        for(int i=0;i<bodies.Length;i++){
                            var body=bodies[i];
                            if(!body)continue;
                            if(_outpostCache[i].body!=body) {
                                _outpostCache[i]=new OutpostBodyCache { body=body, code=body.bodyName.ToString() };
                            }
                            string code=_outpostCache[i].code;
                            if(code=="ASH" || code=="TOS" || code=="N31")
                                DrawWorld(cam,i,code,body.radius);
                        }
                    } finally { GL.End(); }
                } finally { GL.PopMatrix(); }
            } catch(Exception e) {
                _pointFailed=true;
                Logger.LogWarning("Outpost drawing disabled: "+e);
            }
        }

        private void DrawWorld(Camera cam,int id,string code,float radius)
        {
            bool remote=id!=_binding.ActiveIndex;
            Vector3 center;
            float scale=1;
            Quaternion rotation=Quaternion.identity;
            if(remote) {
                var disk=_planetLighting.DistantBody(code);
                if(!disk || !disk.enabled || !disk.gameObject.activeInHierarchy || disk.forceRenderingOff) return;
                MeshFilter mf;
                if(_outpostCache[id].disk==disk && _outpostCache[id].mesh) mf=_outpostCache[id].mesh;
                else {
                    mf=disk.GetComponent<MeshFilter>();
                    _outpostCache[id].disk=disk;
                    _outpostCache[id].mesh=mf;
                }
                if(!mf || !mf.sharedMesh)return;
                var bounds=mf.sharedMesh.bounds;
                center=disk.transform.TransformPoint(bounds.center);
                scale=Mathf.Abs(bounds.extents.x*disk.transform.lossyScale.x)/radius;
                rotation=disk.transform.rotation;
            } else if(!RenderOrigin(id,out center,out scale)) return;
            if(scale<=0)return;
            Vector3 eye=cam.transform.position;
            Vector3 offset=(center-eye)/scale;
            float altitude=(offset.magnitude-radius)*.001f;
            var projection=cam.projectionMatrix;
            float focal=.5f*cam.pixelHeight*projection.m11;
            float pixels=focal*radius/Mathf.Max(radius,offset.magnitude);
            float gain=OutpostGain*Mathf.InverseLerp(8,60,pixels);
            if(gain<=0)return;
            // Scale additive lights by the active camera exposure so base lights
            // track F1/F2 and auto-exposure alongside terrain and stars.
            float exposure=Mathf.Max(0f,_renderScale);
            float drawRadius=0f;
            float depthBias=80f;
            if(remote) {
                drawRadius=radius;
                depthBias=radius*.003f;
            } else {
                // SolidPlanet_FullScale sits 8-11 km above datum on all three worlds
                // and hardcodes ZWrite On, depth-culling local outposts biased by 80 m.
                var full=_planetLighting.FullScaleSurface;
                if(full && full.enabled && full.gameObject.activeInHierarchy && !full.forceRenderingOff && !IsPlanetFading(full)) {
                    MeshFilter fmf;
                    if(_outpostCache[id].full==full && _outpostCache[id].fullMesh) fmf=_outpostCache[id].fullMesh;
                    else {
                        fmf=full.GetComponent<MeshFilter>();
                        _outpostCache[id].full=full;
                        _outpostCache[id].fullMesh=fmf;
                    }
                    if(fmf && fmf.sharedMesh) {
                        drawRadius=Mathf.Abs(fmf.sharedMesh.bounds.extents.x*full.transform.lossyScale.x);
                        depthBias=Mathf.Max(80f,radius*.0003f);
                    }
                }
            }
            float air=code=="N31"?.14f:code=="TOS"?.044f:0;
            float column=air*(1-Mathf.Exp(-Mathf.Max(0,altitude)/7));
            // A remote disk also passes through the observer's air column.
            // Approximate the path to its centre for these unresolved lights.
            if(remote && _binding.Planet) {
                string home=_binding.ActiveBodyName;
                float tau=home=="N31"?.14f:home=="TOS"?.044f:0;
                if(tau>0) {
                    Vector3 up=(eye-_binding.Planet.transform.position).normalized;
                    float elevation=Vector3.Dot(up,offset.normalized);
                    gain*=Mathf.Exp(-tau*Mathf.Exp(-Mathf.Max(0,_binding.Altitude)/7000)/Mathf.Max(.04f,elevation));
                }
            }
            var view=cam.worldToCameraMatrix;
            float near=cam.nearClipPlane,far=cam.farClipPlane;
            var starDir=_model.StarDir;
            foreach(var site in _sites) {
                if(site.code!=code) continue;
                Vector3 n=rotation*site.normal;
                float night=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.01745f,-.15643f,Vector3.Dot(n,starDir)));
                if(night<=0)continue;
                Vector3 delta=offset+n*(remote?radius:(drawRadius>site.radius?drawRadius:site.radius));
                float km=delta.magnitude*.001f;
                if(km<=3)continue;
                float mu=-Vector3.Dot(n,delta)/(km*1000);
                if(mu<=0)continue;
                float energy=gain*night*Mathf.Exp(-column/Mathf.Max(.04f,mu))*Mathf.InverseLerp(3,15,km);
                // Retain a faint artistic floor for unresolved lights on a
                // visible moon. Use the same curve through the proxy handoff.
                float q=km/325;
                energy*=.12f+.88f/(1+q*q);
                energy*=Mathf.InverseLerp(0,.16f,mu);
                if(energy<.001f)continue;
                Vector3 p=view.MultiplyVector(delta*scale);
                // Small depth bias toward the eye, preserving screen position.
                p*=1-Mathf.Min(.008f,depthBias/(km*1000));
                if(-p.z<=near || -p.z>=far)continue;
                Vector4 clip=projection*new Vector4(p.x,p.y,p.z,1f);
                if(clip.w<=0f || Mathf.Abs(clip.x)>clip.w || Mathf.Abs(clip.y)>clip.w)continue;
                Point(p,-p.z/focal,energy*exposure);
                _submittedLights++;
            }
        }

        private static void Point(Vector3 p,float pixel,float energy)
        {
            // Amber tint normalized to the original linear Rec. 709 luminance.
            Color col=new Color(.87937544f*energy,.14070007f*energy,.01055251f*energy,0);
            for(int i=0;i<12;i++){
                GL.Color(col);
                GL.Vertex(p);
                GL.Color(Color.clear);
                GL.Vertex(p+Ring[i]*pixel); GL.Vertex(p+Ring[i+1]*pixel);
            }
        }
    }
}
