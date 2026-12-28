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
            public float pixels,flux,phase,starGm,x,y;
        }

        private readonly PointBody[] _testPoints=new PointBody[10];
        private readonly PointBody[] _points=new PointBody[10];
        private readonly List<Renderer> _pointHidden=new List<Renderer>();
        private readonly List<Vector3> _vertices=new List<Vector3>();
        private readonly List<Color> _colours=new List<Color>();
        private readonly List<int> _indices=new List<int>();
        private readonly float[] _wx=new float[20],_wy=new float[20];
        private readonly CelestialBodyProperties[] _bodyCache=new CelestialBodyProperties[10];
        private readonly string[] _bodyCodes=new string[10];
        private string BodyCode(CelestialBodyProperties[] bodies,int i)
        {
            var body=bodies[i];
            if(!body) return "";
            if(i<0 || i>=_bodyCache.Length) return body.bodyName.ToString();
            if(_bodyCache[i]!=body) { _bodyCache[i]=body; _bodyCodes[i]=body.bodyName.ToString(); }
            return _bodyCodes[i];
        }
        private bool _stablePoints=true,_pointsFailed;
        // Aggregate coincident samples before the Gamma HDR conversion.
        private struct PointSample { public Color light; public float z; }
        private readonly Dictionary<int,PointSample> _pointSamples=new Dictionary<int,PointSample>();
        private float _testRangeGm;
        private Camera _pointCam;
        private Mesh _splats;
        private CommandBuffer _pointCommands;
        private const CameraEvent PointEvent=CameraEvent.AfterSkybox;
        private static readonly int DirectId=Shader.PropertyToID("_LocalStarIntensity");

        // Restore after opposition and atmosphere callbacks have unwound
        // their own temporary overrides of the same property blocks.
        private void SchedulePointRestore(Camera cam)
        {
            if(cam==_pointCam)Camera.onPostRender+=RestorePoints;
        }

        private void RestorePoints(Camera cam)
        {
            if(cam!=_pointCam)return;
            Camera.onPostRender-=RestorePoints;
            if(cam && _pointCommands!=null)cam.RemoveCommandBuffer(PointEvent,_pointCommands);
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
                _pointSamples.Clear();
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
                    if(i==NorenStar.StarIndex)continue;
                    // Diagnostic only. Place a virtual observer at 45 degrees
                    // from the N31 sunward axis and project the real moon offsets together.
                    if(_testRangeGm>0 && (i==0 || i==4 || i==5)) {
                        if(i>=bodies.Length || !bodies[i] || i>=real.Length || !real[i] || !real[0])continue;
                        var origin=_binding.ActiveIndex==0 && _binding.Planet ? _binding.Planet.transform.position : real[0].transform.position;
                        var pos=i==0?origin:real[i].transform.position;
                        var axis=Quaternion.AngleAxis(45,Vector3.up)*(_model.StarPosition-origin).normalized;
                        var virtualEye=origin+axis*(_testRangeGm*1e9f);
                        var ray=Quaternion.Inverse(Quaternion.LookRotation(-axis,Vector3.up))*(pos-virtualEye).normalized;
                        var mock=_testPoints[i];
                        if(mock==null)mock=_testPoints[i]=new PointBody{code=BodyCode(bodies,i)};
                        mock.pixels=0;
                        if(mock.code!=_omitDisk)
                            DrawPlanet(cam,mock,virtualEye,pos,bodies[i].radius,ray);
                        continue;
                    }
                    if(i==_binding.ActiveIndex || i>=real.Length || i>=holders.Length || i>=bodies.Length ||
                       !real[i] || !holders[i] || !bodies[i])continue;
                    var b=_points[i];
                    if(b==null || b.holder!=holders[i] || !b.disk) {
                        var globe=PlanetLighting.FindPlanetObject(holders[i]);
                        if(!globe)continue;
                        string code=BodyCode(bodies,i);
                        if(code!="N31" && code!="ASH" && code!="TOS" && code!="ARG" && code!="KAL" && code!="PL6" && code!="PL7" && code!="PL8" && code!="PL9")continue;
                        b=_points[i]=new PointBody {holder=holders[i],code=code,disk=globe.GetComponent<Renderer>(),
                            layers=holders[i].GetComponentsInChildren<Renderer>(true),mesh=globe.GetComponent<MeshFilter>(),
                            saved=new MaterialPropertyBlock(),fade=new MaterialPropertyBlock()};
                    }
                    if(b.code==_omitDisk || !b.disk || !b.mesh || !b.mesh.sharedMesh || !b.disk.enabled || !b.disk.gameObject.activeInHierarchy ||
                       b.disk.forceRenderingOff || (cam.cullingMask & (1<<b.disk.gameObject.layer))==0)continue;
                    DrawPlanet(cam,b,eye,real[i].transform.position,bodies[i].radius);
                }
                EmitSamples(cam);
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

        private void DrawPlanet(Camera cam,PointBody b,Vector3 eye,Vector3 planet,float radius,Vector3? testRay=null)
        {
            Vector3 center=testRay.HasValue
                ? cam.transform.TransformPoint(testRay.Value*Mathf.Lerp(cam.nearClipPlane,cam.farClipPlane,.5f))
                : b.disk.transform.TransformPoint(b.mesh.sharedMesh.bounds.center);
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
            if(b.code=="N31" || b.code=="ASH" || b.code=="TOS") {
                var locations=_binding.Locations;
                var bodies=_binding.Bodies;
                for(int j=0;j<locations.Length && j<bodies.Length;j++) {
                    if((j!=0 && j!=4 && j!=5) || !locations[j] || !bodies[j] || BodyCode(bodies,j)==b.code)continue;
                    if(!testRay.HasValue && j==_binding.ActiveIndex)continue; // covered by scene depth
                    var other=(j==_binding.ActiveIndex && _binding.Planet ?
                        _binding.Planet.transform.position : locations[j].transform.position)-eye;
                    float depth=other.magnitude;
                    if(depth>=d || depth<=bodies[j].radius || Vector3.Dot(other,observer)>=0)continue;
                    float gap=(other/depth+observer/d).magnitude;
                    signal*=(float)PlanetFlux.Visible(radius/d,bodies[j].radius/depth,gap);
                }
            }
            b.x=x; b.y=cam.pixelHeight-y; b.pixels=r; b.flux=signal; b.phase=Mathf.Acos(cosine)*Mathf.Rad2Deg; b.starGm=ds/1e9f;
            // Fully replace unresolved meshes, including their atmosphere shells.
            // A resolved globe gradually regains its original direct light.
            if(testRay.HasValue)weight=1;
            else if(weight<1 && b.disk.sharedMaterial && b.disk.sharedMaterial.HasProperty(DirectId)) {
                b.disk.GetPropertyBlock(b.saved);
                b.disk.GetPropertyBlock(b.fade);
                float light=b.saved.HasFloat(DirectId) ? b.saved.GetFloat(DirectId) : b.disk.sharedMaterial.GetFloat(DirectId);
                b.fade.SetFloat(DirectId,light*(1-weight)); b.changed=true;
                b.disk.SetPropertyBlock(b.fade);
            } else weight=1;
            if(!testRay.HasValue)foreach(var layer in b.layers) {
                if(!layer || layer.forceRenderingOff || (b.changed && layer==b.disk))continue;
                _pointHidden.Add(layer); layer.forceRenderingOff=true;
            }

            Color flux=PlanetColour(b.code,cosine)*(signal*weight*Mathf.Max(0,_starIntensity.Value)*
                (_preExposeDistant.Value?_renderScale:1)*Probe.Scale(Probe.Channel.TerrainStar));
            float sigma=Mathf.Sqrt(.55f*.55f+r*r*.25f);
            int n=2*Mathf.CeilToInt(4*sigma+1);
            int ix=Mathf.FloorToInt(x),iy=Mathf.FloorToInt(y);
            PlanetFlux.Weights(_wx,n,x-ix,sigma); PlanetFlux.Weights(_wy,n,y-iy,sigma);
            for(int j=0;j<n;j++)for(int i=0;i<n;i++) {
                int px=ix+i-n/2,py=iy+j-n/2;
                if(px<0 || py<0 || px>=cam.pixelWidth || py>=cam.pixelHeight)continue;
                int key=py*cam.pixelWidth+px;
                if(!_pointSamples.TryGetValue(key,out var sample))sample.z=z;
                sample.z=Mathf.Min(z,sample.z);
                sample.light+=flux*(_wx[i]*_wy[j]);
                _pointSamples[key]=sample;
            }
        }

        private Color PlanetColour(string code,float cosine)
        {
            Color star=_norenStar.StarTintLinear;
            float bond=SceneModel.BodyAlbedo(code,0);
            if(bond<=0) {
                Color diffuse=code=="ARG"?new Color(.25333f,.18655f,.10389f):new Color(.22171f,.10887f,.04749f);
                return star*diffuse/Mathf.Max(.0001f,ReflectedColour.Luminance(star));
            }
            // These data already contain Noren's tint. Reweight relative
            // to their calibration spectrum instead of tinting them twice.
            Color hue=code=="N31"
                ? ReflectedColour.N31(Color.white,100000,ReflectedColour.PhaseIndex(cosine))
                : ReflectedColour.BodyGround(code,Color.white).linear;
            Color reference=new Color(1f,.763f,.510f).linear;
            hue*=new Color(star.r/reference.r,star.g/reference.g,star.b/reference.b);
            return hue*(bond/Mathf.Max(.0001f,ReflectedColour.Luminance(hue)));
        }

        private void EmitSamples(Camera cam)
        {
            bool gamma=QualitySettings.activeColorSpace==ColorSpace.Gamma;
            var proj=cam.projectionMatrix;
            float f=cam.pixelHeight*.5f*proj.m11;
            float cx=(1-proj.m02)*cam.pixelWidth*.5f,cy=(1-proj.m12)*cam.pixelHeight*.5f;
            foreach(var pair in _pointSamples) {
                Color value=pair.Value.light;
                if(gamma)value=value.gamma;
                value.a=0;
                int k=_vertices.Count;
                float z=pair.Value.z,unit=z/f;
                float left=(pair.Key%cam.pixelWidth-cx)*unit,bottom=(pair.Key/cam.pixelWidth-cy)*unit;
                _vertices.Add(new Vector3(left,bottom,-z)); _vertices.Add(new Vector3(left+unit,bottom,-z));
                _vertices.Add(new Vector3(left+unit,bottom+unit,-z)); _vertices.Add(new Vector3(left,bottom+unit,-z));
                for(int l=0;l<4;l++)_colours.Add(value);
                _indices.Add(k); _indices.Add(k+1); _indices.Add(k+2);
                _indices.Add(k); _indices.Add(k+2); _indices.Add(k+3);
            }
        }
    }
}
