using System;
using UnityEngine;

namespace Radiance
{
    // Positions in receiver radii. The render proxies have unrelated scales.
    internal struct ReflectedSource
    {
        public string Code;
        public Vector3 Center, Flux;
        public override string ToString() => Radius>0
            ? $"{Code}:{Center.x:G4},{Center.y:G4},{Center.z:G4}/{Radius:G4}/{Flux.x:G4},{Flux.y:G4},{Flux.z:G4}" : "-";
        public float Radius;

        public static float Phase(float cosine)
        {
            double c=Math.Max(-1,Math.Min(1,cosine));
            return (float)((Math.Sqrt(1-c*c)+Math.Acos(-c)*c)/Math.PI);
        }

        // Same projected area and horizon as reflected() in Bloom.hlsl.
        public Vector3 At(Vector3 normal)
        {
            if (Radius<=0) return Vector3.zero;
            Vector3 delta=Center-normal;
            float d=delta.magnitude;
            float projected=Radius/d;
            return Flux*(projected*projected*Mathf.Max(0,Vector3.Dot(normal,delta)/d));
        }

        public void Write(float[] data,int i)
        {
            data[i]=Center.x; data[i+1]=Center.y; data[i+2]=Center.z; data[i+3]=Radius;
            data[i+4]=Flux.x; data[i+5]=Flux.y; data[i+6]=Flux.z;
        }
    }

    internal struct BodyShine
    {
        public ReflectedSource A,B;
        public float Local;
        public bool Known;
        public override string ToString() => $"{A}|{B}|local:{Local:G4}";
        public bool Active => A.Radius>0 || B.Radius>0;
    }

    internal sealed partial class SceneModel
    {
        public BodyShine ForBody(GameBinding game,string code,float gain,bool colour,string sourceFilter)
        {
            BodyShine result=default;
            if (gain<=0) return result;
            Candidate target=default;
            foreach(var c in _candidates)
                if (_info[c.Index].Code==code) { target=c; break; }
            if (target.Radius<=0) return result;
            result.Known=true;
            foreach(var c in _candidates)
            {
                string id=_info[c.Index].Code;
                if (sourceFilter!="all" && sourceFilter!=id) continue;
                if (c.IsStar || c.Index==target.Index || (id!="N31" && id!="ASH" && id!="TOS")) continue;
                Vector3 offset=c.Position-target.Position;
                float d=offset.magnitude;
                if (d<=target.Radius+c.Radius) continue;
                // Lambert sphere with Bond albedo A has geometric albedo 2A/3.
                // Phase is measured at the reflector, independent of the camera.
                float cosine=Vector3.Dot(-offset/d,StarDir);
                float phase=ReflectedSource.Phase(cosine);
                Color tint=colour ? ReflectedColour.BodyGround(id,game.BodyTint(c.Index,1)) : Color.white;
                // A distant receiver sees the integrated disk at this phase.
                if (colour && id=="N31") tint=ReflectedColour.N31(tint,d-c.Radius,ReflectedColour.PhaseIndex(cosine));
                Vector3 rgb=new Vector3(tint.r,tint.g,tint.b);
                float y=ReflectedColour.Luminance(tint);
                var source=new ReflectedSource {
                    Code=id, Center=offset/target.Radius, Radius=c.Radius/target.Radius,
                    Flux=(y>1e-5f ? rgb/y : Vector3.one)*(gain*BodyAlbedo(id,0)*phase*(2f/3f))
                };
                if (result.A.Radius==0) result.A=source;
                else result.B=source;
            }
            if (target.Index==game.ActiveIndex) {
                Vector3 up=(CameraPos-target.Position).normalized;
                Vector3 light=result.A.At(up)+result.B.At(up);
                result.Local=.2126f*light.x+.7152f*light.y+.0722f*light.z;
            }
            return result;
        }
    }

    public partial class RadiancePlugin
    {
        private string _shineSource="all";
        private float _n31Ambient,_ashAmbient,_tosAmbient;
        private BodyShine _n31Shine,_ashShine,_tosShine;
        private const int FrameFloats=40;
        private static readonly int SurfaceAmbient=Shader.PropertyToID("_LocalStarAmbientIntensity");
        private MaterialPropertyBlock _shineBlock;

        private void UpdateBodyShine()
        {
            float gain=ShineEnabled ? Mathf.Max(0,_gain.Value)*Mathf.Max(0,_shineOnTerrain.Value)
                *Probe.Scale(Probe.Channel.Planetshine) : 0;
            bool colour=_useColourTables.Value;
            _n31Shine=_model.ForBody(_binding,"N31",gain,colour,_shineSource);
            _ashShine=_model.ForBody(_binding,"ASH",gain,colour,_shineSource);
            _tosShine=_model.ForBody(_binding,"TOS",gain,colour,_shineSource);
        }

        private void WriteShine(float[] data,BodyShine shine,Renderer body,string bodyCode=null)
        {
            Array.Clear(data,20,FrameFloats-20);
            if (!shine.Active || !body || !body.sharedMaterial || !body.sharedMaterial.HasProperty(SurfaceAmbient)) return;
            if (_shineBlock==null) _shineBlock=new MaterialPropertyBlock();
            body.GetPropertyBlock(_shineBlock);
            float ambient=_shineBlock.HasFloat(SurfaceAmbient) ? _shineBlock.GetFloat(SurfaceAmbient)
                : body.sharedMaterial.GetFloat(SurfaceAmbient);
            if (bodyCode=="N31" || data==_airData) _n31Ambient=ambient;
            else if (bodyCode=="TOS") _tosAmbient=ambient;
            else if (data[3]==-1) _ashAmbient=ambient;
            else _tosAmbient=ambient;
            shine.A.Write(data,20);
            shine.B.Write(data,28);
            data[36]=ambient;
            data[37]=body==_planetLighting.FullScaleSurface ? _planetLighting.AppliedShine : 0;
        }
    }
}
