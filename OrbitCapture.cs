using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using UnityEngine;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        private int _orbitFrame = -1;
        private string _orbitFolder;
        private const int TestWidth = 480;
        private static readonly string[] InspectProperties = {
            "_Alpha", "_AtmosphereFalloff", "_AlphaOveride", "_LocalStarIntensity", "_LocalStarAmbientIntensity",
            "_Transparency", "_CloudOpacity", "_Exposure", "fExposure", "fKrESun", "fKmESun"
        };

        // Explicit model dump only. Render one view repeatedly without advancing
        // physics or adaptation. No image effects, UI, or scripts on this camera.
        private void CaptureOrbit()
        {
            if (_desktop != this || !_far || !DesktopOnly()) return;
            var saved = RenderTexture.active;
            GameObject go = null;
            try
            {
                _orbitFolder = Path.Combine(Paths.BepInExRootPath, "RadianceCaptures",
                    DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Time.frameCount);
                Directory.CreateDirectory(_orbitFolder);
                go = new GameObject("Radiance orbital diagnostic") { hideFlags=HideFlags.HideAndDontSave };
                go.SetActive(false);
                var cam = go.AddComponent<Camera>();
                cam.CopyFrom(_far);
                cam.enabled = false;
                cam.targetTexture = null;
                cam.transform.SetPositionAndRotation(_far.transform.position,_far.transform.rotation);
                cam.worldToCameraMatrix = _far.worldToCameraMatrix;
                cam.projectionMatrix = _far.projectionMatrix;
                var groups = new Dictionary<string,List<Renderer>>();
                var info = new StringBuilder();
                info.AppendLine($"frame={Time.frameCount} body={_binding.ActiveBodyName} altitude={_binding.Altitude} gain={_renderScale:G7} bloom={_bloomWanted} camera={_far.name}");
                info.AppendLine($"N31View={AirViews[_airView]} unified={UnifiedAir && !_stockOverride} star={_starIrradianceNow:G7} scatteringGain={AirScale:G7}");
                var planes = GeometryUtility.CalculateFrustumPlanes(_far);
                foreach(var r in UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
                {
                    if (!r.enabled || r.forceRenderingOff || (_far.cullingMask & (1 << r.gameObject.layer))==0 ||
                        !GeometryUtility.TestPlanesAABB(planes,r.bounds)) continue;
                    foreach(var m in r.sharedMaterials)
                    {
                        if (!m || !m.shader) continue;
                        string shader = m.shader.name;
                        string group = LayerGroup(shader);
                        if (group==null) continue;
                        if (!groups.TryGetValue(group,out var list)) groups[group]=list=new List<Renderer>();
                        if (!list.Contains(r)) list.Add(r);
                        info.Append($"{group} {r.name} {m.name} {shader} queue={m.renderQueue}");
                        var block=new MaterialPropertyBlock();
                        r.GetPropertyBlock(block);
                        foreach(string key in InspectProperties)
                        {
                            if (m.HasProperty(key)) info.Append($" {key}={m.GetFloat(key):G6}");
                            if (block.HasFloat(key)) info.Append($" block.{key}={block.GetFloat(key):G6}");
                        }
                        info.AppendLine();
                    }
                }
                File.WriteAllText(Path.Combine(_orbitFolder,"scene.txt"),info.ToString());
                go.SetActive(true);
                RenderLayer(cam,"far-ldr",false,null);
                RenderLayer(cam,"far-hdr",true,null);
                RenderLayer(cam,"half-flag-off",false,null,true);
                foreach(var pair in groups) RenderLayer(cam,"without-"+pair.Key,true,pair.Value);
                _orbitFrame=Time.frameCount;
                if (!_captureHdr) Camera.onPostRender+=CheckLayer;
                _captureHdr=true;
                Logger.LogInfo("Orbital comparison saved in "+_orbitFolder);
            }
            catch(Exception e) { Logger.LogWarning("Orbital comparison skipped. "+e); }
            finally
            {
                RenderTexture.active=saved;
                if(go) { go.SetActive(false); Destroy(go); }
            }
        }

        private static string LayerGroup(string shader)
        {
            switch(shader)
            {
                case "Atmosphere/SkyFromSpace": return "space-sky";
                case "Atmosphere/SkyFromAtmosphere": return "ground-sky";
                case "ProceduralPlanets/AtmosphereExternal": return "outer-shell";
                case "SpaceUnity/PlanetAtmosphere": return "additive-shell";
                case "PlanetaryTerrain/Atmosphere": return "terrain-haze";
                case "ProceduralPlanets/SolidPlanetGamma":
                case "ProceduralPlanets/SolidPlanetGamma_III":
                case CustomPlanetOpaqueName:
                case CustomPlanetFadeName: return "solid";
                case "Shader Forge/Cloud_alpha_blend_lod":
                case "Shader Forge/Cloud_alpha_blend_lod_pole_uvs":
                case "Custom/CloudShader": return "clouds";
                default: return null;
            }
        }

        private int TestHeight => Mathf.Clamp(Mathf.RoundToInt(TestWidth*_world.height/(float)_world.width),64,960);
        private void RenderLayer(Camera cam,string label,bool hdr,List<Renderer> hidden,bool forceHalf=false)
        {
            var target=RenderTexture.GetTemporary(TestWidth,TestHeight,24,
                hdr || forceHalf ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
            try
            {
                cam.targetTexture=target;
                cam.allowHDR=hdr;
                if(hidden!=null) foreach(var r in hidden) if(r) r.forceRenderingOff=true;
                cam.Render();
                WriteOrbit(target,label);
            }
            finally
            {
                if(hidden!=null) foreach(var r in hidden) if(r) r.forceRenderingOff=false;
                cam.targetTexture=null;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        // PFM retains signed values, infinities and above-white samples.
        private void WriteOrbit(RenderTexture image,string label)
        {
            var saved=RenderTexture.active;
            Texture2D data=null;
            RenderTexture temp=null;
            try
            {
                if(image.width!=TestWidth || image.height!=TestHeight || image.format!=RenderTextureFormat.ARGBHalf)
                {
                    temp=RenderTexture.GetTemporary(TestWidth,TestHeight,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
                    Graphics.Blit(image,temp);
                    image=temp;
                }
                RenderTexture.active=image;
                data=new Texture2D(image.width,image.height,TextureFormat.RGBAHalf,false,true);
                data.ReadPixels(new Rect(0,0,image.width,image.height),0,0,false);
                var colors=data.GetPixels();
                using(var writer=new BinaryWriter(File.Create(Path.Combine(_orbitFolder,label+".pfm"))))
                {
                    writer.Write(Encoding.ASCII.GetBytes($"PF\n{image.width} {image.height}\n-1.0\n"));
                    foreach(var c in colors) { writer.Write(c.r); writer.Write(c.g); writer.Write(c.b); }
                }
            }
            finally
            {
                RenderTexture.active=saved;
                if(temp) RenderTexture.ReleaseTemporary(temp);
                if(data) Destroy(data);
            }
        }
        private void CaptureGrade(Bloom.Pass pass)
        {
            if(_orbitFrame!=Time.frameCount || !pass.original) return;
            _orbitFrame=-1;
            try
            {
                WriteOrbit(pass.original,"live-input");
                WriteOrbit(pass.slot.image,"live-shoulder");
                if(pass.destination) WriteOrbit(pass.destination,"live-graded");
            }
            catch(Exception e) { Logger.LogWarning("Orbital grade readback skipped. "+e.Message); }
        }
    }
}
