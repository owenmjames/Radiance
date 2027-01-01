using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        private static RadiancePlugin _desktop;
        private object _vrPlugin;
        private FieldInfo _vrRunning;
        private HarmonyLib.AccessTools.FieldRef<object,bool> _readVrRunning;
        private bool _holdGain, _hdrBypass, _hdrFault, _captureHdr;
        private float _nextSample, _nextScan;
        private Camera _far, _mid, _near;
        private Behaviour _sceneGrade;
        private RenderTexture _world;
        private CommandBuffer _transfer, _beforeAlpha;
        private bool _farHdr, _midHdr, _nearHdr;
        private int _armedFrame;
        private const CameraEvent TransferEvent=CameraEvent.BeforeForwardOpaque;

        private float _hdrNoticeUntil;
        private int _hdrSubmittedFrame = -1;
        private GUIStyle _hdrLabel;

        // Use the main grader's submission for this frame so a skipped
        // camera stack never reports HDR on just because it was requested.
        private void DrawHdrNotice()
        {
            bool active = _hdrSubmittedFrame == Time.frameCount && _desktop == this;
            string message = !_enableHDR.Value ? "HDR OFF (config)" :
                _hdrBypass ? "HDR OFF" : active ? "HDR ON" :
                _hdrFault ? "HDR unavailable" : "HDR inactive";
            if (_hdrLabel == null)
            {
                _hdrLabel = new GUIStyle(GUI.skin.label) {
                    fontSize = 15, fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter, wordWrap = false
                };
                _hdrLabel.normal.textColor = Color.white;
            }
            var box = new Rect(16f, _showOverlay.Value ? 326f : 22f, message.Length > 8 ? 170f : 100f, 28f);
            Color saved = GUI.color;
            try
            {
                GUI.color = new Color(0f, 0f, 0f, 0.8f);
                GUI.DrawTexture(box, Texture2D.whiteTexture);
                GUI.color = active ? new Color(0.45f, 1f, 0.8f) : Color.white;
                GUI.Label(box, message, _hdrLabel);
            }
            finally { GUI.color = saved; }
        }

        private bool DesktopOnly() => !_inHeadset && (_vrPlugin==null ||
            (_readVrRunning!=null ? !_readVrRunning(_vrPlugin) :
             _vrRunning!=null && !(bool)_vrRunning.GetValue(_vrPlugin)));

        private bool IsScene(object grade) => _armedFrame==Time.frameCount &&
            ReferenceEquals(grade,_sceneGrade) && _near &&
            (_vrRenderingEye >= 0 ? _near.targetTexture == _vrEyeTarget : !_near.targetTexture);

        // Leave the game's cameras alone outside of rendering, including when
        // the VR plugin builds its camera list in the next update.
        private void Update()
        {
            DetachStack();
            PollLive();
            SurveyUpdate();
        }
        // N31 can leave an extrapolated fade on the full-scale globe (7.95294
        // at 760 km). FP16 SrcAlpha blending then subtracts the background.
        // Override only the draw, retaining the game's fade and all lighting
        // properties. Restore after Far, or on detach if Far never rendered.
        private Renderer _alphaOwner, _checkedSurface;
        private MaterialPropertyBlock _oldSurface, _drawSurface;
        private int _checkedBody = int.MinValue;
        private bool _isN31, _reportedAlpha, _reportedSurface;
        private static readonly int SurfaceAlpha = Shader.PropertyToID("_Alpha");

        private static readonly int RimFalloff = Shader.PropertyToID("_AtmosphereFalloff");
        private static readonly int GlobeSpecular = Shader.PropertyToID("_ColorSpecular");
        private static readonly int TwilightColor = Shader.PropertyToID("_ColorTwilight");
        private bool Drawable(Renderer r) => r && r.enabled && r.gameObject.activeInHierarchy &&
            !r.forceRenderingOff && (_far.cullingMask & (1 << r.gameObject.layer)) != 0;
        private void PrepareSurface()
        {
            if (_planetLighting==null || _binding.ActiveIndex<0) return;
            var localProfile = AtmosphereProfile.Find(_binding.ActiveBodyName);
            if (_checkedBody != _binding.ActiveIndex || !_checkedSurface)
            {
                _checkedBody = _binding.ActiveIndex;
                _isN31 = localProfile != null;
                _reportedAlpha = false;
                _reportedSurface = false;
            }
            // Queue distant atmosphere proxies FIRST so their opaque globes and
            // scattering run before any local atmosphere composites on top.
            for (int i = 0; i < AtmosphereProfile.All.Length; i++)
            {
                var p = AtmosphereProfile.All[i];
                if (p == localProfile) continue;
                var proxyR = _planetLighting.DistantBody(p.Code);
                if (Drawable(proxyR))
                {
                    ApplyPlanetShader(proxyR, false);
                    PrepareAir(p, proxyR, 1f, true);
                }
            }
            if (localProfile == null) return;
            // The game can retire the full globe long before gravity switches
            // to another body. Keep local terrain and sky at low altitudes.
            var full = _planetLighting.FullScaleSurface;
            bool localTerrain = _continuousAir.Value && _binding.Altitude<=localProfile.OrbitFadeKm*1000f;
            bool proxy = !localTerrain && !Drawable(full);
            var r = proxy ? _planetLighting.DistantBody(localProfile.Code) : full;
            bool visible = Drawable(r);
            if (!visible && !localTerrain) return;
            _checkedSurface=r;
            var m = visible ? r.sharedMaterial : null;
            if (!m || !m.HasProperty(SurfaceAlpha)) {
                PrepareAir(localProfile, r, visible ? 1f : 0f, proxy);
                return;
            }
            if (_oldSurface == null)
            {
                _oldSurface = new MaterialPropertyBlock();
                _drawSurface = new MaterialPropertyBlock();
            }
            r.GetPropertyBlock(_oldSurface);
            float raw = _oldSurface.HasFloat(SurfaceAlpha) ? _oldSurface.GetFloat(SurfaceAlpha) : m.GetFloat(SurfaceAlpha);
            bool invalid = !(raw >= 0f && raw <= 1f);
            float opacity = float.IsNaN(raw) ? 1f : Mathf.Clamp01(raw);
            bool customShader = ApplyPlanetShader(r, !proxy && opacity > 0f && opacity < 1f);
            bool localQueued = PrepareAir(localProfile, r, opacity, proxy);
            if (proxy && !localQueued) return;
            float specScale = localProfile == AtmosphereProfile.Telios ? TeliosGlobeGlint : GlobeGlint;
            bool suppressRim = !customShader && localQueued && m.HasProperty(RimFalloff);
            bool dryGlobe = localQueued && _unifiedFrame && specScale < 1f && m.HasProperty(GlobeSpecular);
            bool suppressTwilight = !customShader && localQueued && _unifiedFrame && m.HasProperty(TwilightColor);
            if (!invalid && !suppressRim && !dryGlobe && !suppressTwilight) return;
            r.GetPropertyBlock(_drawSurface);
            if (dryGlobe) {
                // Scale only the direct highlight, leaving albedo and clouds intact.
                var spec = _oldSurface.HasColor(GlobeSpecular) ? _oldSurface.GetColor(GlobeSpecular)
                    : m.GetColor(GlobeSpecular);
                _drawSurface.SetColor(GlobeSpecular,new Color(spec.r*specScale,spec.g*specScale,spec.b*specScale,spec.a));
            }
            if (suppressTwilight) _drawSurface.SetColor(TwilightColor, Color.black);
            if (invalid) _drawSurface.SetFloat(SurfaceAlpha, opacity);
            if (suppressRim)
            {
                // SolidPlanetGamma_III adds pow(1-saturate(N.V),falloff)
                // to the globe itself. Narrow that term as scattering fades in.
                float from = _oldSurface.HasFloat(RimFalloff) ? _oldSurface.GetFloat(RimFalloff) : m.GetFloat(RimFalloff);
                float weight = _unifiedFrame ? 1f : _airData[3];
                _drawSurface.SetFloat(RimFalloff, from / Mathf.Max(.001f,1f-weight));
            }
            _alphaOwner = r;
            r.SetPropertyBlock(_drawSurface);
            Camera.onPostRender += RestoreAfterFar;
            if (!_reportedSurface)
            {
                _reportedSurface = true;
                Color tw = m.HasProperty(TwilightColor) ? (_oldSurface.HasColor(TwilightColor) ? _oldSurface.GetColor(TwilightColor) : m.GetColor(TwilightColor)) : Color.clear;
                float rf = m.HasProperty(RimFalloff) ? (_oldSurface.HasFloat(RimFalloff) ? _oldSurface.GetFloat(RimFalloff) : m.GetFloat(RimFalloff)) : -1f;
                Logger.LogInfo($"{localProfile.DisplayName} surface diag: r={r.name} mat={m.name} shader={m.shader?.name} proxy={proxy} queued={localQueued} unified={_unifiedFrame} suppressTwilight={suppressTwilight} oldTwilight={tw} oldRim={rf:F3} alt={_binding.Altitude:F0} m children={r.GetComponentsInChildren<MeshRenderer>(true).Length}");
            }
            if (invalid && !_reportedAlpha)
            {
                _reportedAlpha = true;
                Logger.LogInfo($"{localProfile.DisplayName} HDR surface {r.name} _Alpha={raw:G7} corrected to {opacity} at {_binding.Altitude:F0} m.");
            }
        }

        private void RestoreAfterFar(Camera camera)
        {
            if (camera == _far) RestoreSurface();
        }

        private void RestoreSurface()
        {
            if (ReferenceEquals(_alphaOwner, null)) return;
            Camera.onPostRender -= RestoreAfterFar;
            if (_alphaOwner) _alphaOwner.SetPropertyBlock(_oldSurface.isEmpty ? null : _oldSurface);
            _alphaOwner = null;
        }

        private void DetachStack()
        {
            RestoreLiveCamera();
            if (_desktop!=this) return;
            RestoreSolar();
            _desktop=null;
            FinishOpposition(_moonCamera);
            RestoreAir();
            RestoreSurface();
            if (_captureHdr)
            {
                Camera.onPostRender-=CheckLayer;
                if (_far && _beforeAlpha!=null) _far.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,_beforeAlpha);
                _beforeAlpha?.Release();
                _beforeAlpha=null;
            }
            if (_near) { _near.RemoveCommandBuffer(TransferEvent,_transfer); _near.allowHDR=_nearHdr; }
            if (_mid) { if (_mid.targetTexture==_world) _mid.targetTexture=null; _mid.allowHDR=_midHdr; }
            if (_far) { if (_far.targetTexture==_world) _far.targetTexture=null; _far.allowHDR=_farHdr; }
        }
        // Tear down ONLY desktop HDR resources (slot 0) without disturbing active VR eye targets.
        private void DetachDesktopResources()
        {
            DetachStack();
            if (_vrActiveEye < 0)
            {
                ReleaseAirSlot(0);
                ReleaseSolarSlot(0);
            }
            _transfer?.Release();
            _transfer = null;
            if (_world && _vrActiveEye < 0) { Destroy(_world); _world = null; }
        }
        private void StopDesktop()
        {
            StopVrHdr();
            DetachStack();
            StopAir();
            ReleaseSolar();
            _transfer?.Release();
            _transfer=null;
            if (_world) Destroy(_world);
            _world=null;
        }
        private static bool ScreenCamera(Camera c) => c && c.isActiveAndEnabled && !c.orthographic &&
            !c.targetTexture && c.targetDisplay==0 && c.rect==new Rect(0,0,1,1);
        private bool ValidStack() => ScreenCamera(_far) && ScreenCamera(_mid) && ScreenCamera(_near) &&
            _far.transform.parent==_near.transform.parent && _mid.transform.parent==_near.transform.parent &&
            _far.depth<_mid.depth && _mid.depth<_near.depth &&
            (_far.clearFlags==CameraClearFlags.Skybox || _far.clearFlags==CameraClearFlags.Color) &&
            _mid.clearFlags==CameraClearFlags.Depth && _near.clearFlags==CameraClearFlags.Depth &&
            _sceneGrade && _sceneGrade.isActiveAndEnabled;
        private void ApplyHDR(bool preview = false)
        {
            // Keep the panel targets warm across skipped frames and camera switches.
            if (!preview && !DesktopOnly()) { DetachStack(); _captureHdr=false; return; }
            if (!_enableHDR.Value || _hdrBypass || _hdrFault || !_gradeLive ||
                _bloom==null || (!_bloom.Available && !_bloom.Resolve()))
            { DetachDesktopResources(); return; }
            try
            {
                if (!ValidStack())
                {
                    DetachDesktopResources();
                    if (Time.unscaledTime<_nextScan) return;
                    // The Near grader can appear after its camera. A one-second
                    // retry here exposed the stock stack during startup.
                    _nextScan=Time.unscaledTime+(_arrival.Loading ? .05f :
                        (_arrival.Pending || _arrival.Settling ? 0f : 1f));
                    _far=_mid=_near=null;
                    int count=Camera.allCamerasCount;
                    if (_cameraBuffer.Length<count) _cameraBuffer=new Camera[count+4];
                    count=Camera.GetAllCameras(_cameraBuffer);
                    for(int i=0;i<count;i++)
                    {
                        Camera c=_cameraBuffer[i];
                        if (!ScreenCamera(c)) continue;
                        switch(c.name) {
                            case "Camera Far": _far=c; break;
                            case "Camera Mid": _mid=c; break;
                            case "Camera Near": _near=c; break;
                        }
                    }
                    _sceneGrade=_near ? _near.GetComponent(_graderType) as Behaviour : null;
                    if (!ValidStack())
                    {
                        if (_near && Time.unscaledTime>=_nextSample) {
                            Logger.LogWarning($"HDR skipped incompatible stack Far={_far} Mid={_mid} Near={_near} grade={_sceneGrade}");
                            _nextSample=Time.unscaledTime+15;
                        }
                        return;
                    }
                }
                if (!_bloomWanted && !_bloom.Resolve()) { StopDesktop(); return; }
                int w=_near.pixelWidth,h=_near.pixelHeight;
                if(w<64 || h<64) return;
                if (!_world || !_world.IsCreated() || _world.width!=w || _world.height!=h)
                {
                    DetachDesktopResources();
                    _world=new RenderTexture(w,h,24,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
                        {name="Radiance Far + Mid",hideFlags=HideFlags.HideAndDontSave,antiAliasing=1};
                    if (!_world.Create() || _world.format!=RenderTextureFormat.ARGBHalf)
                        throw new InvalidOperationException("FP16 target unavailable");
                    _transfer=new CommandBuffer {name="Radiance world to Near"};
                    _transfer.Blit(_world,BuiltinRenderTextureType.CameraTarget);
                    Logger.LogInfo($"Desktop HDR Far + Mid {_world.graphicsFormat} {w}x{h}, Near grade {_sceneGrade.GetType().Name}");
                    _nextSample=0;
                }
                _captureHdr=!preview && (_showOverlay.Value || _holdGain) && Time.unscaledTime>=_nextSample;
                if(_captureHdr) _nextSample=Time.unscaledTime+12;
                _farHdr=_far.allowHDR; _midHdr=_mid.allowHDR; _nearHdr=_near.allowHDR;
                _desktop=this;
                _armedFrame=Time.frameCount;
                _far.allowHDR=_mid.allowHDR=_near.allowHDR=true;
                _far.targetTexture=_mid.targetTexture=_world;
                _near.AddCommandBuffer(TransferEvent,_transfer);
                if (!preview) ApplySurvey();
                PrepareSolar();
                PrepareSurface();
                if (_captureHdr)
                {
                    Camera.onPostRender+=CheckLayer;
                    if (SystemInfo.supportsAsyncGPUReadback)
                    {
                        _beforeAlpha=new CommandBuffer {name="Radiance Far diagnostic"};
                        Sample(_world,"Far before transparent",_beforeAlpha);
                        _far.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,_beforeAlpha);
                    }
                }
            }
            catch(Exception e)
            {
                _hdrFault=true;
                StopDesktop();
                Logger.LogWarning("Desktop HDR reverted. "+e.Message);
            }
        }
        private void CheckLayer(Camera c)
        {
            if(c!=_far && c!=_mid) return;
            Sample(_world,c==_far?"Far":"Mid");
            if (_orbitFrame==Time.frameCount)
            {
                try { WriteOrbit(_world,c==_far?"live-far":"live-mid"); }
                catch(Exception e) { Logger.LogWarning("Orbital layer readback skipped. "+e.Message); }
            }
        }
        private void Sample(RenderTexture image,string stage,CommandBuffer commands=null)
        {
            if (!_captureHdr || !image || !SystemInfo.supportsAsyncGPUReadback ||
                image.width<64 || image.height<64) return;
            string tag=$"HDR frame {_armedFrame} {stage} {image.graphicsFormat} gain={_renderScale:G4}";
            try {
                Action<AsyncGPUReadbackRequest> read=r=>{
                        if (!this) return;
                        if(r.hasError) { Logger.LogWarning(tag+" readback failed"); return; }
                        var data=r.GetData<Color>();
                        float peak=0;
                        int hot=0;
                        for(int i=0;i<data.Length;i++) {
                            float p=data[i].maxColorComponent;
                            if(p>peak) peak=p;
                            if(p>1) hot++;
                        }
                        Logger.LogInfo($"{tag} center64 peak={peak:F4} aboveWhite={hot}");
                    };
                int x=image.width/2-32,y=image.height/2-32;
                if (commands!=null)
                    commands.RequestAsyncReadback(image,0,x,64,y,64,0,1,TextureFormat.RGBAFloat,read);
                else AsyncGPUReadback.Request(image,0,x,64,y,64,0,1,TextureFormat.RGBAFloat,read);
            } catch(Exception e) { Logger.LogWarning(tag+" "+e.Message); }
        }
    }
}
