using System;
using System.Reflection;
using System.Runtime.InteropServices;
using SpaceGraphicsToolkit.Landscape;
using UnityEngine;
using UnityEngine.Rendering;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        private static readonly int LocalSunId=Shader.PropertyToID("_LocalStarIntensity");
        private float _surgeStrength=1;
        private readonly MoonLight _ashirLight=new MoonLight(true);
        private readonly MoonLight _teliosLight=new MoonLight(false);

        private bool _regolith=true, _twoPassMoon=true;
        private const float MoonProbeAmbient=0.25f;
        private CommandBuffer _moonCommands, _clearFar;
        private Camera _clearFarCam;
        private readonly float[] _moonData=new float[FrameFloats];

        // Telemetry only. Disk average of 1/(1+(angle/width)^2) on the tangent plane.
        // Narrow features dilute as the apparent disk grows. This is a
        // disk photometry approximation, not a local terrain BRDF.
        private static double Lobe(double phase,double radius,double width)
        {
            double x=radius*radius/(width*width), y=phase*phase/(width*width);
            if(x<1e-6) return 1/(1+y);
            double t=1+y-x;
            return System.Math.Log(1+2*x/(System.Math.Sqrt(t*t+4*x)+t))/x;
        }

        private sealed class MoonLight
        {
            private readonly bool lunar;
            private Renderer owner;
            private Material queued;
            private int oldQueue;
            private MaterialPropertyBlock saved,draw,probeBlock;
            private bool reportedAlpha;
            public bool MovedQueue => queued;
            public float phase, radius, gain=1;
            public bool lastTwoPass;
            public float lastSavedAmb=-1;
            // Only format the diagnostic string when the live console requests it.
            Mesh probeMesh;
            RenderTexture probeImage;
            int probeQueue, probePasses;
            public string lastProbeInfo => lastTwoPass && probeMesh && probeImage
                ? $"mesh={probeMesh.name},q={probeQueue},pass={probePasses},alb={probeImage.width}x{probeImage.height}/{probeImage.format}" : "off";
            public MoonLight(bool ash) { lunar=ash; }
            public void Apply(RadiancePlugin plugin,Renderer body,Vector3 eye,Vector3 sun,float strength)
            {
                gain=1; phase=radius=-1;
                if(!plugin.MoonVisible(body)) return;
                var mat=body.sharedMaterial;
                if(!mat || !mat.HasProperty(LocalSunId)) return;
                var filter=body.GetComponent<MeshFilter>();
                if(!filter || !filter.sharedMesh) return;
                var bounds=filter.sharedMesh.bounds;
                var tr=body.transform;
                float size=Mathf.Abs(bounds.extents.x*tr.lossyScale.x);
                Vector3 view=eye-tr.TransformPoint(bounds.center);
                float d=view.magnitude;
                if(d<=size || size<=0) return;
                radius=Mathf.Asin(size/d)*Mathf.Rad2Deg;
                phase=Mathf.Atan2(Vector3.Cross(view,sun).magnitude,Vector3.Dot(view,sun))*Mathf.Rad2Deg;
                if(!plugin._regolith || !GeometryUtility.TestPlanesAABB(plugin._orbitPlanes,body.bounds)) return;
                // Starting linear-light amplitudes and angular half widths
                // in degrees. Broad shadow hiding and narrow backscatter.
                double boost=lunar ? .36*Lobe(phase,radius,4)+.33*Lobe(phase,radius,.65)
                                   : .17*Lobe(phase,radius,5)+.08*Lobe(phase,radius,1.1);
                float taper=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(15,30,phase-radius));
                gain=1+strength*taper*(float)boost;
                bool isFull=body==plugin._planetLighting.FullScaleSurface;
                BodyShine shine=lunar ? plugin._ashShine : plugin._tosShine;
                bool hasAmbient=mat.HasProperty(SurfaceAmbient);
                bool twoPass=plugin._twoPassMoon && shine.Active && hasAmbient && plugin._moonTarget!=null;
                if(saved==null) { saved=new MaterialPropertyBlock(); draw=new MaterialPropertyBlock(); }
                body.GetPropertyBlock(saved);
                bool hasAlpha=mat.HasProperty(SurfaceAlpha);
                float rawAlpha=saved.HasFloat(SurfaceAlpha)?saved.GetFloat(SurfaceAlpha):
                    hasAlpha?mat.GetFloat(SurfaceAlpha):1;
                bool invalidAlpha=hasAlpha && !(rawAlpha>=0f && rawAlpha<=1f);
                float alpha=float.IsNaN(rawAlpha)?1f:Mathf.Clamp01(rawAlpha);
                if(alpha<=0) return;
                // Draw solids before applying the disk response. Keep the
                // transparent atmosphere out of the reflectance correction.
                if(mat.renderQueue>2500) {
                    queued=mat;
                    oldQueue=mat.renderQueue;
                    mat.renderQueue=2445;
                }
                bool customShader = plugin.ApplyPlanetShader(body, alpha > 0f && alpha < 1f);
                bool hasSpec=mat.HasProperty(GlobeSpecular);
                bool stripTwilight=!customShader && lunar && mat.HasProperty(TwilightColor);
                bool stripRim=!customShader && lunar && mat.HasProperty(RimFalloff);
                float oldRim=stripRim
                    ? (saved.HasFloat(RimFalloff)?saved.GetFloat(RimFalloff):mat.GetFloat(RimFalloff)) : 0f;
                float newRim=stripRim ? Mathf.Min(Mathf.Max(oldRim,1f)/0.001f,1e6f) : 0f;
                float currentAmbient=hasAmbient
                    ? (saved.HasFloat(SurfaceAmbient)?saved.GetFloat(SurfaceAmbient):mat.GetFloat(SurfaceAmbient)) : 0;
                if(twoPass) {
                    // Build Pass 2 probe block per moon so simultaneous Ashir+Telios draws never clobber each other.
                    if(probeBlock==null) probeBlock=new MaterialPropertyBlock();
                    body.GetPropertyBlock(probeBlock);
                    if(invalidAlpha) probeBlock.SetFloat(SurfaceAlpha,alpha);
                    if(hasSpec) {
                        Color spec=saved.HasColor(GlobeSpecular)?saved.GetColor(GlobeSpecular):mat.GetColor(GlobeSpecular);
                        float scale=lunar ? 0 : plugin.TeliosGlobeGlint;
                        probeBlock.SetColor(GlobeSpecular,new Color(spec.r*scale,spec.g*scale,spec.b*scale,spec.a));
                    }
                    if(stripTwilight) probeBlock.SetColor(TwilightColor,Color.black);
                    if(stripRim) probeBlock.SetFloat(RimFalloff,newRim);
                    probeBlock.SetFloat(SurfaceAmbient,MoonProbeAmbient);
                }
                lastTwoPass=twoPass;
                lastSavedAmb=currentAmbient;
                plugin.QueueMoon(view/size,1/size,sun,lunar,isFull,false,twoPass?body:null,twoPass?filter.sharedMesh:null,currentAmbient,twoPass?probeBlock:null);
                probeMesh=twoPass ? filter.sharedMesh : null;
                probeImage=twoPass ? plugin._moonTarget.albedo : null;
                if(twoPass) { probeQueue=mat.renderQueue; probePasses=mat.passCount; }
                if(!hasSpec && !stripTwilight && !stripRim && !invalidAlpha && !twoPass) return;
                body.GetPropertyBlock(draw);
                if(invalidAlpha) {
                    draw.SetFloat(SurfaceAlpha,alpha);
                    if(!reportedAlpha) {
                        reportedAlpha=true;
                        plugin.Logger.LogInfo($"{(lunar?"Ashir":"Telios")} HDR surface {body.name} ({mat.name}) _Alpha={rawAlpha:G7} corrected to {alpha} at {plugin._binding.Altitude:F0} m (queue {oldQueue}->{mat.renderQueue}).");
                    }
                }
                if(hasSpec) {
                    Color spec=saved.HasColor(GlobeSpecular)?saved.GetColor(GlobeSpecular):mat.GetColor(GlobeSpecular);
                    float scale=lunar ? 0 : plugin.TeliosGlobeGlint;
                    draw.SetColor(GlobeSpecular,new Color(spec.r*scale,spec.g*scale,spec.b*scale,spec.a));
                }
                if(stripTwilight) draw.SetColor(TwilightColor,Color.black);
                if(stripRim) draw.SetFloat(RimFalloff,newRim);
                if(twoPass) draw.SetFloat(SurfaceAmbient,0f);
                owner=body;
                body.SetPropertyBlock(draw);
            }
            public void Restore()
            {
                if(owner) owner.SetPropertyBlock(saved.isEmpty?null:saved);
                owner=null;
                if(queued) queued.renderQueue=oldQueue;
                queued=null;
            }
        }

        [DllImport("RadianceBloom")]
        private static extern int MoonNewAlbedo(IntPtr color,IntPtr depth,IntPtr mask,IntPtr albedo,out IntPtr state);

        private sealed class MoonTarget
        {
            public RenderTexture color,mask,albedo;
            public IntPtr state;
            public void Release()
            {
                if(state!=IntPtr.Zero) OrbitRelease(state);
                state=IntPtr.Zero;
                if(mask) UnityEngine.Object.Destroy(mask);
                if(albedo) UnityEngine.Object.Destroy(albedo);
                mask=albedo=color=null;
            }
            public void Prepare(RenderTexture target,bool terrain,bool needAlbedo)
            {
                if(color==target && state!=IntPtr.Zero && (!terrain || mask) && (!needAlbedo || albedo)) return;
                Release();
                color=target;
                if(terrain) {
                    mask=new RenderTexture(target.width,target.height,24,RenderTextureFormat.Depth)
                        {name="Radiance terrain depth"};
                    if(!mask.Create()) throw new InvalidOperationException("Terrain depth allocation failed");
                }
                if(needAlbedo) {
                    var fmt=target.format==RenderTextureFormat.ARGBHalf ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32;
                    albedo=new RenderTexture(target.width,target.height,24,fmt,RenderTextureReadWrite.Linear)
                        {name="Radiance moon albedo",antiAliasing=1};
                    if(!albedo.Create()) throw new InvalidOperationException("Moon albedo target allocation failed");
                }
                int hr=MoonNewAlbedo(target.GetNativeTexturePtr(),target.GetNativeDepthBufferPtr(),
                    mask ? mask.GetNativeDepthBufferPtr() : IntPtr.Zero,
                    albedo ? albedo.GetNativeTexturePtr() : IntPtr.Zero,out state);
                if(hr<0) throw new InvalidOperationException($"Moon target failed 0x{hr:X8}");
            }
        }

        private readonly MoonTarget[] _moonTargets={new MoonTarget(),new MoonTarget(),new MoonTarget()};
        private RenderTexture[] _moonEyes;
        private Camera _moonCamera;
        private MoonTarget _moonTarget;
        private SgtSphereLandscape _landscape;
        private Func<SgtLandscape, Material> _landscapeMaterial;
        private FieldInfo _batchCountField, _batchBlockField;
        private HarmonyLib.AccessTools.FieldRef<object,int> _readBatchCount;
        private HarmonyLib.AccessTools.FieldRef<object,MaterialPropertyBlock> _readBatchBlock;
        private bool _landscapeBindingResolved, _landscapeBindingOk;
        private bool _tilePass, _tileQueued;
        private float _findLandscapeAt;
        private bool MoonVisible(Renderer r) => r && r.enabled && r.gameObject.activeInHierarchy &&
            !r.forceRenderingOff && (_moonCamera.cullingMask & (1<<r.gameObject.layer))!=0;

        // Resolve obfuscated SpaceGraphicsToolkit members by type so minor
        // game updates that shuffle obfuscated names do not break compilation.
        private bool ResolveLandscapeBinding()
        {
            if(_landscapeBindingResolved) return _landscapeBindingOk;
            _landscapeBindingResolved=true;
            const BindingFlags pub=BindingFlags.Public|BindingFlags.Instance;
            PropertyInfo matProp=null;
            foreach(var p in typeof(SgtLandscape).GetProperties(pub))
                if(p.PropertyType==typeof(Material) && p.CanRead && p.GetIndexParameters().Length==0)
                { matProp=matProp==null ? p : null; if(matProp==null) break; }
            var batchesField=typeof(SgtLandscape).GetField("batches",pub);
            var batchType=batchesField!=null && batchesField.FieldType.IsGenericType
                ? batchesField.FieldType.GetGenericArguments()[0] : null;
            FieldInfo countField=null, blockField=null;
            if(batchType!=null) {
                int ints=0, blocks=0;
                foreach(var f in batchType.GetFields(pub)) {
                    if(f.FieldType==typeof(int)) { countField=f; ints++; }
                    else if(f.FieldType==typeof(MaterialPropertyBlock)) { blockField=f; blocks++; }
                }
                if(ints!=1) countField=null;
                if(blocks!=1) blockField=null;
            }
            if(matProp==null || countField==null || blockField==null) {
                Logger.LogWarning($"SgtLandscape binding incomplete (mat={matProp?.Name}, count={countField?.Name}, block={blockField?.Name}); terrain opposition depth replay disabled.");
                return false;
            }
            _landscapeMaterial=(Func<SgtLandscape,Material>)Delegate.CreateDelegate(
                typeof(Func<SgtLandscape,Material>),matProp.GetGetMethod());
            _batchCountField=countField;
            _batchBlockField=blockField;
            _readBatchCount=GameBinding.Fast<int>(countField);
            _readBatchBlock=GameBinding.Fast<MaterialPropertyBlock>(blockField);
            _landscapeBindingOk=true;
            Logger.LogInfo($"Resolved SgtLandscape members semantically: mat={matProp.Name}, count={countField.Name}, block={blockField.Name}");
            return true;
        }

        // Reuse PlanetForge's instanced, displaced mesh and per-batch data.
        // Matching its depth against the scene excludes ships and structures.
        private bool TerrainReady(Camera c)
        {
            if(_binding.Altitude>200000 || !ResolveLandscapeBinding()) return false;
            if(!_landscape && Time.unscaledTime>=_findLandscapeAt) {
                _findLandscapeAt=Time.unscaledTime+1;
                _landscape=UnityEngine.Object.FindAnyObjectByType<SgtSphereLandscape>();
            }
            return _landscape && _landscape.isActiveAndEnabled && _landscapeMaterial(_landscape) &&
                (c.cullingMask & (1<<_landscape.gameObject.layer))!=0 &&
                SgtLandscape.batchMeshes!=null && SgtLandscape.batchMeshes.Length>0 &&
                SgtLandscape.batchMeshes[0] && _landscape.batches.Count>0;
        }

        private float _lastTileAmbient;
        private int _tileFrame=-100;

        private void QueueMoon(Vector3 observer,float units,Vector3 sun,bool lunar,bool local,bool tilesOnly=false,
            Renderer probeBody=null,Mesh probeMesh=null,float savedAmbient=0,MaterialPropertyBlock probeBlock=null)
        {
            bool tiles=local && _tilePass;
            bool probe=probeBody && probeMesh && probeBlock!=null && !tilesOnly && _moonTarget!=null;
            var c=_moonCamera;
            var cmd=_moonCommands;
            if(_moonTarget!=null) _moonTarget.Prepare(c.targetTexture,tiles,probe);
            else EnsureOrbit();
            if(tiles) {
                var material=_landscapeMaterial(_landscape);
                cmd.SetRenderTarget(_moonTarget.mask);
                cmd.ClearRenderTarget(true,false,Color.clear);
                foreach(var batch in _landscape.batches) {
                    int count=_readBatchCount!=null ? _readBatchCount(batch) : (int)_batchCountField.GetValue(batch);
                    if(count>0)
                        cmd.DrawMeshInstancedProcedural(SgtLandscape.batchMeshes[0],0,material,
                            0,count,_readBatchBlock!=null ? _readBatchBlock(batch) : (MaterialPropertyBlock)_batchBlockField.GetValue(batch));
                }
                cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                _tileQueued=true;
            }
            if(probe) {
                cmd.SetRenderTarget(_moonTarget.albedo);
                cmd.ClearRenderTarget(true,true,Color.clear);
                cmd.DrawMesh(probeMesh,probeBody.transform.localToWorldMatrix,probeBody.sharedMaterial,0,0,probeBlock);
                cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            }
            SetAirVector(0,observer,(lunar ? -1 : -2)-(tilesOnly ? 2 : 0),_moonData);
            SetAirVector(4,sun,_surgeStrength,_moonData);
            int mode=(tiles ? 65 : 61)+(probe ? 128 : 0);
            SetRays(c,units,mode,_moonData);
            BodyShine shine=lunar ? _ashShine : _tosShine;
            WriteShine(_moonData,tilesOnly ? default : shine,
                local ? _planetLighting.FullScaleSurface : (lunar ? _planetLighting.AshirDisk : _planetLighting.TeliosDisk));
            if(probe) {
                float applied=local ? _planetLighting.AppliedShine : 0;
                float floorAmb=Mathf.Max(0,savedAmbient-applied);
                _moonData[36]=floorAmb;
                _moonData[37]=MoonProbeAmbient;
                if(lunar) _ashAmbient=savedAmbient;
                else _tosAmbient=savedAmbient;
            }
            if(tiles && shine.Active) {
                Material terrain=_landscapeMaterial(_landscape);
                if(lunar) _tileFrame=Time.frameCount;
                float tileAmb=terrain.HasProperty(SurfaceAmbient) ? terrain.GetFloat(SurfaceAmbient) : 0;
                if(lunar) _lastTileAmbient=tileAmb;
                if (tileAmb>0) {
                    shine.A.Write(_moonData,20);
                    shine.B.Write(_moonData,28);
                    _moonData[38]=tileAmb;
                    _moonData[39]=_planetLighting.AppliedShine;
                }
            }
            if(_once==IntPtr.Zero) _once=AirOnceCallback();
            IssueOnce(cmd,_moonData,_moonTarget?.state ?? IntPtr.Zero);
        }

        private void ApplyOpposition(Camera c)
        {
            if (_stockPhoto) return;
            if(!_armed || !_enabled.Value) return;
            // Sole-owner guard: when BrunetonOrbit owns the frame (_skyQueued),
            // BrunetonOrbit applies NorenStar tint on both Far and Mid itself.
            _norenStar.ApplyLightPreCull(c, _binding.StarLight, _skyQueued || _filteredStar);
            if(!_regolith || _planetLighting==null || _binding.ActiveIndex<0 ||
               !c.targetTexture || _moonCamera || !SystemInfo.usesReversedZBuffer ||
               QualitySettings.activeColorSpace!=ColorSpace.Gamma) return;
            var rt=c.targetTexture;
            bool desktop=_desktop==this && rt==_world;
            int eye=_vrRenderingEye>=0 ? _vrRenderingEye+1 :
                desktop ? 0 : _moonEyes!=null && rt==_moonEyes[0] ? 1 :
                _moonEyes!=null && rt==_moonEyes[1] ? 2 : -1;
            if(eye<0) return;
            bool far=desktop ? c==_far : c.name=="Camera Far";
            if(!far && !(desktop ? c==_mid : c.name=="Camera Mid")) return;
            string code=_binding.ActiveBodyName;
            bool local=code=="ASH" || code=="TOS";
            if(!far && !local) return;
            Vector3 sun=_binding.StarDirection.normalized,eyePos=c.transform.position;
            if(sun.sqrMagnitude<.9f) return;
            _moonCamera=c;
            Camera.onPostRender+=FinishOpposition;
            try {
                _tileQueued=false;
                _tilePass=local && TerrainReady(c);
                bool needMoonTarget=!desktop || _tilePass || (_twoPassMoon && (_ashShine.Active || _tosShine.Active));
                _moonTarget=needMoonTarget ? _moonTargets[eye] : null;
                if(_moonCommands==null) _moonCommands=new CommandBuffer {name="Radiance moon reflectance"};
                if(far) {
                    GeometryUtility.CalculateFrustumPlanes(c,_orbitPlanes);
                    var full=_planetLighting.FullScaleSurface;
                    bool active=MoonVisible(full);
                    _ashirLight.Apply(this,active && code=="ASH" ? full : _planetLighting.AshirDisk,eyePos,sun,_surgeStrength);
                    _teliosLight.Apply(this,active && code=="TOS" ? full : _planetLighting.TeliosDisk,eyePos,sun,_surgeStrength);
                }
                if(_tilePass && !_tileQueued && _binding.Planet) {
                    float radius=_binding.Bodies[_binding.ActiveIndex].radius;
                    QueueMoon((eyePos-_binding.Planet.transform.position)/radius,1/radius,sun,code=="ASH",true,true);
                }
                if(_moonCommands.sizeInBytes>0) {
                    // CameraClearFlags.Skybox clears depth only and draws the skybox after
                    // queue 2500. Moving a ZWrite+SrcAlpha SolidPlanet mesh down to 2445
                    // depth-culls the skybox along its silhouette and blends over stale
                    // pixels from the previous frame. Clear color before opaque draws.
                    if(far && c.clearFlags==CameraClearFlags.Skybox &&
                       (_ashirLight.MovedQueue || _teliosLight.MovedQueue)) {
                        if(_clearFar==null) {
                            _clearFar=new CommandBuffer {name="Radiance clear stale color"};
                            _clearFar.ClearRenderTarget(false,true,Color.black);
                        }
                        _clearFarCam=c;
                        c.AddCommandBuffer(CameraEvent.BeforeForwardOpaque,_clearFar);
                    }
                    c.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,_moonCommands);
                }
            }
            catch(Exception e) {
                FinishOpposition(c);
                _regolith=false;
                Logger.LogWarning("Moon shading disabled. "+e);
            }
        }
        private void FinishOpposition(Camera camera)
        {
            _norenStar.RestoreLightPostRender(camera);
            if(camera!=_moonCamera) return;
            Camera.onPostRender-=FinishOpposition;
            if(_moonCommands!=null && _moonCommands.sizeInBytes>0) {
                if(camera) camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,_moonCommands);
                _moonCommands.Clear();
            }
            if(_clearFarCam && _clearFar!=null) _clearFarCam.RemoveCommandBuffer(CameraEvent.BeforeForwardOpaque,_clearFar);
            _clearFarCam=null;
            _ashirLight.Restore();
            _teliosLight.Restore();
            _moonCamera=null;
        }
        private void StopMoons()
        {
            Camera.onPreCull-=ApplyOpposition;
            _norenStar.RestoreLightPostRender();
            FinishOpposition(_moonCamera);
            foreach(var target in _moonTargets) target.Release();
            _moonCommands?.Release();
            _moonCommands=null;
            _clearFar?.Release();
            _clearFar=null;
        }
    }
}
