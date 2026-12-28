using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        private sealed class PointBody
        {
            public GameObject holder;
            public Renderer disk;
            public MeshFilter mesh;
            public Renderer[] layers;
            public string code;
            public MaterialPropertyBlock saved,fade;
            public bool changed;
            public float pixels,flux,phase,starGm;
        }

        private readonly PointBody[] _points=new PointBody[10];
        private readonly List<Renderer> _pointHidden=new List<Renderer>();
        private readonly List<Vector3> _vertices=new List<Vector3>();
        private readonly List<Color> _colours=new List<Color>();
        private readonly List<int> _indices=new List<int>();
        private readonly float[] _wx=new float[20],_wy=new float[20];
        private bool _stablePoints=true,_pointsFailed;
        private Camera _pointCam;
        private Mesh _splats;
        private CommandBuffer _pointCommands;
        private const CameraEvent PointEvent=CameraEvent.AfterSkybox;
        private static readonly int DirectId=Shader.PropertyToID("_LocalStarIntensity");

        private void RestorePoints(Camera cam)
        {
            if(!_pointCam || cam!=_pointCam)return;
            if(_pointCommands!=null)cam.RemoveCommandBuffer(PointEvent,_pointCommands);
            _pointCam=null;
            foreach(var r in _pointHidden)if(r)r.forceRenderingOff=false;
            _pointHidden.Clear();
            foreach(var b in _points)if(b!=null && b.changed) {
                if(b.disk)b.disk.SetPropertyBlock(b.saved.isEmpty?null:b.saved);
                b.changed=false;
            }
        }

        private void StopPoints()
        {
            RestorePoints(_pointCam);
            _pointCommands?.Release(); _pointCommands=null;
            if(_splats)Destroy(_splats);
        }

        private void PreparePoints(Camera cam)
        {
            if(cam!=_far || !_armed || !_enabled.Value || !_stablePoints || _pointsFailed ||
               cam.stereoEnabled || cam.orthographic || !cam.targetTexture || cam.targetTexture!=_world)return;
            try {
                RestorePoints(cam);
                var holders=_binding.LocalBodies;
                var bodies=_binding.Bodies;
                var real=_binding.Locations;
                if(holders==null || bodies==null || real==null || _model.StarDistance<=0)return;
                EnsurePointMaterial();
                _vertices.Clear(); _colours.Clear(); _indices.Clear();
                _pointCam=cam;
                Vector3 eye=cam.transform.position;
                if(_survey.HasValue && _posed && _survey.Value.body!=_binding.ActiveIndex) {
                    var v=_survey.Value;
                    if(v.body>=real.Length || !real[v.body])return;
                    eye=real[v.body].transform.position+v.offset;
                }
                for(int i=0;i<_points.Length;i++) {
                    if(_points[i]!=null)_points[i].pixels=0;
                    if(i!=1 && i!=2 && i<6)continue;
                    if(i==_binding.ActiveIndex || i>=real.Length || i>=holders.Length || i>=bodies.Length ||
                       !real[i] || !holders[i] || !bodies[i])continue;
                    var b=_points[i];
                    if(b==null || b.holder!=holders[i] || !b.disk) {
                        var globe=PlanetLighting.FindPlanetObject(holders[i]);
                        if(!globe)continue;
                        string code=bodies[i].bodyName.ToString();
                        if(code!="ARG" && code!="KAL" && code!="PL6" && code!="PL7" && code!="PL8" && code!="PL9")continue;
                        b=_points[i]=new PointBody {holder=holders[i],code=code,disk=globe.GetComponent<Renderer>(),
                            layers=holders[i].GetComponentsInChildren<Renderer>(true),mesh=globe.GetComponent<MeshFilter>(),
                            saved=new MaterialPropertyBlock(),fade=new MaterialPropertyBlock()};
                    }
                    if(b.code==_omitDisk || !b.disk || !b.mesh || !b.mesh.sharedMesh || !b.disk.enabled || !b.disk.gameObject.activeInHierarchy ||
                       b.disk.forceRenderingOff || (cam.cullingMask & (1<<b.disk.gameObject.layer))==0)continue;
                    DrawPlanet(cam,b,eye,real[i].transform.position,bodies[i].radius);
                }
                if(_vertices.Count==0)return;
                if(!_splats) {
                    _splats=new Mesh {name="Radiance planets",hideFlags=HideFlags.HideAndDontSave};
                    _splats.MarkDynamic();
                    _pointCommands=new CommandBuffer {name="Radiance distant planets"};
                }
                _splats.Clear();
                _splats.SetVertices(_vertices); _splats.SetColors(_colours);
                _splats.SetTriangles(_indices,0);
                _pointCommands.Clear();
                _pointCommands.DrawMesh(_splats,cam.cameraToWorldMatrix,_pointMaterial,0,0);
                cam.AddCommandBuffer(PointEvent,_pointCommands);
            } catch(Exception e) {
                RestorePoints(cam); _pointsFailed=true;
                Logger.LogWarning("Distant points disabled: "+e);
            }
        }

        private void DrawPlanet(Camera cam,PointBody b,Vector3 eye,Vector3 planet,float radius)
        {
            Vector3 center=b.disk.transform.TransformPoint(b.mesh.sharedMesh.bounds.center);
            Vector3 p=cam.worldToCameraMatrix.MultiplyPoint3x4(center);
            float z=-p.z;
            if(z<=cam.nearClipPlane || z>=cam.farClipPlane)return;
            float f=cam.pixelHeight*.5f*cam.projectionMatrix.m11;
            var uv=cam.WorldToViewportPoint(center);
            float x=uv.x*cam.pixelWidth,y=uv.y*cam.pixelHeight;
            if(x< -10 || y< -10 || x>cam.pixelWidth+10 || y>cam.pixelHeight+10)return;
            var sun=_model.StarPosition-planet;
            var observer=eye-planet;
            float ds=sun.magnitude,d=observer.magnitude;
            if(!(ds>radius && d>radius && radius>0))return;
            float forward=z/p.magnitude;
            float r=f*(radius/d)/Mathf.Pow(forward,1.5f);
            if(!(r>0 && r<3.25f))return;
            float weight=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(1.25f,3.25f,r));
            float cosine=Mathf.Clamp(Vector3.Dot(sun/ds,observer/d),-1,1);
            float signal=(float)PlanetFlux.Signal(cosine,ds,d,radius,f,forward);
            b.pixels=r; b.flux=signal; b.phase=Mathf.Acos(cosine)*Mathf.Rad2Deg; b.starGm=ds/1e9f;
            // Fully replace unresolved meshes, including their atmosphere shells.
            // A resolved globe gradually regains its original direct light.
            if(weight<1 && b.disk.sharedMaterial && b.disk.sharedMaterial.HasProperty(DirectId)) {
                b.disk.GetPropertyBlock(b.saved);
                b.disk.GetPropertyBlock(b.fade);
                float light=b.saved.isEmpty ? b.disk.sharedMaterial.GetFloat(DirectId) : b.saved.GetFloat(DirectId);
                b.fade.SetFloat(DirectId,light*(1-weight)); b.changed=true;
                b.disk.SetPropertyBlock(b.fade);
            } else weight=1;
            foreach(var layer in b.layers) {
                if(!layer || layer.forceRenderingOff || (b.changed && layer==b.disk))continue;
                _pointHidden.Add(layer); layer.forceRenderingOff=true;
            }

            // Linear diffuse RGB from the two biome maps, equal area prior.
            Color albedo=b.code=="ARG"?new Color(.25333f,.18655f,.10389f):new Color(.22171f,.10887f,.04749f);
            Color star=_norenStar.StarTintLinear;
            float lum=.2126f*star.r+.7152f*star.g+.0722f*star.b;
            float gain=_preExposeDistant.Value?_renderScale:1;
            Color flux=star*albedo*(signal*weight*Mathf.Max(0,_starIntensity.Value)*gain*
                Probe.Scale(Probe.Channel.TerrainStar)/Mathf.Max(.0001f,lum));
            float sigma=Mathf.Sqrt(.55f*.55f+r*r*.25f);
            int n=2*Mathf.CeilToInt(4*sigma+1);
            int ix=Mathf.FloorToInt(x),iy=Mathf.FloorToInt(y);
            PlanetFlux.Weights(_wx,n,x-ix,sigma); PlanetFlux.Weights(_wy,n,y-iy,sigma);
            bool gamma=QualitySettings.activeColorSpace==ColorSpace.Gamma;
            float unit=z/f;
            for(int j=0;j<n;j++)for(int i=0;i<n;i++) {
                float w=_wx[i]*_wy[j];
                Color value=flux*w;
                if(gamma)value=value.gamma;
                value.a=0;
                int k=_vertices.Count;
                float left=p.x+(ix+i-n/2-x)*unit,bottom=p.y+(iy+j-n/2-y)*unit;
                _vertices.Add(new Vector3(left,bottom,-z)); _vertices.Add(new Vector3(left+unit,bottom,-z));
                _vertices.Add(new Vector3(left+unit,bottom+unit,-z)); _vertices.Add(new Vector3(left,bottom+unit,-z));
                for(int l=0;l<4;l++)_colours.Add(value);
                _indices.Add(k); _indices.Add(k+1); _indices.Add(k+2);
                _indices.Add(k); _indices.Add(k+2); _indices.Add(k+3);
            }
        }
    }
}
