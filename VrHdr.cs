using System;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.Rendering;

namespace Radiance
{
    // Stereo HDR bridge for Flight of Nova Cockpit VR (OpenXR).
    // Redirects each eye's Camera Far + Camera Mid into a dedicated FP16 target
    // (_vrWorld[eye]) with its own Bruneton/SolarOptics/Opposition slots, then
    // blits into Camera Near before grading so both eyes receive the full
    // desktop feature set (Bruneton N31 & Telios, night airglow, solar optics,
    // pre-UI white balance, HDR bloom/shoulder, night outposts, and stable
    // distant planets) using each eye's exact asymmetric frustum.
    public partial class RadiancePlugin
    {
        private ConfigEntry<bool> _vrEnableHdr;
        private readonly RenderTexture[] _vrWorld = new RenderTexture[2];
        private readonly CommandBuffer[] _vrTransfer = new CommandBuffer[2];
        private int _vrRenderingEye = -1;
        private int _vrActiveEye = -1;
        private bool _vrEyePropSearched, _vrHdrFault;
        private PropertyInfo _vrEyeProp;

        private Camera _vrRigParentFar, _vrMid, _vrNear;
        private Behaviour _vrNearGrade;
        private RenderTexture _vrEyeTarget, _vrSavedFarTarget, _vrSavedMidTarget;
        private bool _vrSavedFarHdr, _vrSavedMidHdr, _vrSavedNearHdr, _vrNearAttached;
        private bool _vrSkyLogged;

        private RadiancePlugin _vrSavedDesktop;
        private Camera _vrSavedFar, _vrSavedMid, _vrSavedNear;
        private RenderTexture _vrSavedWorld;
        private Behaviour _vrSavedSceneGrade;
        private int _vrSavedArmedFrame, _vrSavedTargetSlot;

        private void BindVrHdrConfig()
        {
            _vrEnableHdr = Config.Bind("VR", "EnableHDR", true,
                "Enable the full per-eye FP16 HDR stack in cockpit VR (Bruneton N31 & Telios, " +
                "airglow, solar optics, pre-UI white balance, outposts, and distant planets). " +
                "Disable to fall back to the legacy LDR VR path.");
        }

        private int VrEyeIndex()
        {
            if (!_vrEyePropSearched)
            {
                _vrEyePropSearched = true;
                if (Chainloader.PluginInfos.TryGetValue("soymonster.flightofnova.cockpitvr", out var info)
                    && info?.Instance != null)
                {
                    _vrEyeProp = info.Instance.GetType().GetProperty(
                        "RenderingEye", BindingFlags.Public | BindingFlags.Static);
                }
            }
            if (_vrEyeProp == null) return -1;
            object v = _vrEyeProp.GetValue(null, null);
            return v is int eye && (eye == 0 || eye == 1) ? eye : -1;
        }

        private bool ResolveVrRig(Camera far)
        {
            if (_vrRigParentFar == far && _vrMid && _vrNear && _vrNearGrade) return true;
            _vrRigParentFar = far;
            _vrMid = _vrNear = null;
            _vrNearGrade = null;
            Transform parent = far.transform.parent;
            if (!parent) return false;
            foreach (var c in parent.GetComponentsInChildren<Camera>(true))
            {
                if (!c) continue;
                if (c.name == "Camera Mid") _vrMid = c;
                else if (c.name == "Camera Near") _vrNear = c;
            }
            _vrNearGrade = _vrNear && _graderType != null ? _vrNear.GetComponent(_graderType) as Behaviour : null;
            return _vrMid && _vrNear && _vrNearGrade;
        }

        private bool EnsureVrTarget(int eye, int w, int h)
        {
            var rt = _vrWorld[eye];
            if (rt && rt.IsCreated() && rt.width == w && rt.height == h) return true;
            ReleaseAirSlot(eye + 1);
            ReleaseSolarSlot(eye + 1);
            if (_vrTransfer[eye] != null) { _vrTransfer[eye].Release(); _vrTransfer[eye] = null; }
            if (rt) { rt.Release(); Destroy(rt); _vrWorld[eye] = null; }
            rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                name = eye == 0 ? "Radiance VR Left" : "Radiance VR Right",
                hideFlags = HideFlags.HideAndDontSave,
                antiAliasing = 1
            };
            if (!rt.Create() || rt.format != RenderTextureFormat.ARGBHalf)
            {
                Destroy(rt);
                throw new InvalidOperationException("VR FP16 target unavailable");
            }
            _vrWorld[eye] = rt;
            _vrTransfer[eye] = new CommandBuffer { name = eye == 0 ? "Radiance VR Left to Near" : "Radiance VR Right to Near" };
            _vrTransfer[eye].Blit(rt, BuiltinRenderTextureType.CameraTarget);
            Logger.LogInfo($"VR HDR eye {eye} target ready: {rt.graphicsFormat} {w}x{h}");
            return true;
        }

        private void VrPreCull(Camera c)
        {
            if (!c || !_armed || !_enabled.Value || _vrHdrFault || _vrEnableHdr == null || !_vrEnableHdr.Value || !_gradeLive)
                return;

            int eye = VrEyeIndex();
            if (eye < 0) return;

            if (c.name == "Camera Far")
            {
                if (!c.targetTexture || c.orthographic) return;
                if (_vrActiveEye >= 0) VrCleanupEye();
                if (_bloom == null || (!_bloom.Available && !_bloom.Resolve())) return;
                if (!ResolveVrRig(c)) return;

                try
                {
                    int w = c.targetTexture.width, h = c.targetTexture.height;
                    if (w < 64 || h < 64) return;
                    EnsureVrTarget(eye, w, h);

                    _vrSavedDesktop = _desktop;
                    _vrSavedFar = _far;
                    _vrSavedMid = _mid;
                    _vrSavedNear = _near;
                    _vrSavedWorld = _world;
                    _vrSavedSceneGrade = _sceneGrade;
                    _vrSavedArmedFrame = _armedFrame;
                    _vrSavedTargetSlot = _targetSlot;

                    _vrActiveEye = eye;
                    _vrRenderingEye = eye;
                    _vrEyeTarget = c.targetTexture;
                    _vrSavedFarTarget = c.targetTexture;
                    _vrSavedFarHdr = c.allowHDR;

                    _targetSlot = eye + 1;
                    _far = c;
                    _mid = _vrMid;
                    _near = _vrNear;
                    _world = _vrWorld[eye];
                    _sceneGrade = _vrNearGrade;
                    _desktop = this;
                    _armedFrame = Time.frameCount;

                    c.allowHDR = true;
                    c.targetTexture = _world;

                    PrepareSolar();
                    PrepareSurface();
                    if (_skyQueued) HideLegacySky(c);
                    if (!_vrSkyLogged)
                    {
                        _vrSkyLogged = true;
                        Logger.LogInfo($"VR HDR active (eye={eye}, {w}x{h}, solar={_solarStatus}, sky={_skyQueued}).");
                    }
                }
                catch (Exception e)
                {
                    _vrHdrFault = true;
                    VrCleanupEye();
                    Logger.LogWarning("VR HDR disabled, falling back to LDR VR: " + e.Message);
                }
                return;
            }

            if (_vrActiveEye < 0) return;
            if (c == _vrMid)
            {
                _vrSavedMidTarget = c.targetTexture;
                _vrSavedMidHdr = c.allowHDR;
                c.allowHDR = true;
                c.targetTexture = _vrWorld[_vrActiveEye];
                if (_skyQueued) HideLegacySky(c);
                return;
            }
            if (c == _vrNear)
            {
                _vrSavedNearHdr = c.allowHDR;
                c.allowHDR = true;
                if (_vrTransfer[_vrActiveEye] != null)
                {
                    c.AddCommandBuffer(TransferEvent, _vrTransfer[_vrActiveEye]);
                    _vrNearAttached = true;
                }
            }
        }

        private void VrPostRender(Camera c)
        {
            if (_vrActiveEye < 0 || !c) return;
            if (c == _far)
            {
                if (_skyQueued) CompositeAir(c);
                DetachSolarCommand();
                RestoreSurface();
                c.targetTexture = _vrSavedFarTarget;
                c.allowHDR = _vrSavedFarHdr;
                return;
            }
            if (c == _vrMid)
            {
                if (_skyQueued) CompositeAir(c);
                c.targetTexture = _vrSavedMidTarget;
                c.allowHDR = _vrSavedMidHdr;
                return;
            }
            if (c == _vrNear)
            {
                VrCleanupEye();
            }
        }

        private void VrCleanupEye()
        {
            if (_vrActiveEye < 0) return;
            int eye = _vrActiveEye;
            if (_vrNear && _vrNearAttached && _vrTransfer[eye] != null)
            {
                _vrNear.RemoveCommandBuffer(TransferEvent, _vrTransfer[eye]);
                _vrNear.allowHDR = _vrSavedNearHdr;
            }
            _vrNearAttached = false;
            if (_vrMid && _vrMid.targetTexture == _vrWorld[eye])
            {
                _vrMid.targetTexture = _vrSavedMidTarget;
                _vrMid.allowHDR = _vrSavedMidHdr;
            }
            if (_far && _far.targetTexture == _vrWorld[eye])
            {
                _far.targetTexture = _vrSavedFarTarget;
                _far.allowHDR = _vrSavedFarHdr;
            }
            if (_skyQueued) RestoreAir();
            RestoreSolar();
            RestoreSurface();

            _desktop = _vrSavedDesktop;
            _far = _vrSavedFar;
            _mid = _vrSavedMid;
            _near = _vrSavedNear;
            _world = _vrSavedWorld;
            _sceneGrade = _vrSavedSceneGrade;
            _armedFrame = _vrSavedArmedFrame;
            _targetSlot = _vrSavedTargetSlot;

            _vrEyeTarget = null;
            _vrSavedFarTarget = _vrSavedMidTarget = null;
            _vrSavedDesktop = null;
            _vrSavedFar = _vrSavedMid = _vrSavedNear = null;
            _vrSavedWorld = null;
            _vrSavedSceneGrade = null;
            _vrActiveEye = -1;
            _vrRenderingEye = -1;
        }

        private void StopVrHdr()
        {
            VrCleanupEye();
            for (int i = 0; i < 2; i++)
            {
                ReleaseAirSlot(i + 1);
                ReleaseSolarSlot(i + 1);
                if (_vrTransfer[i] != null) { _vrTransfer[i].Release(); _vrTransfer[i] = null; }
                if (_vrWorld[i]) { _vrWorld[i].Release(); Destroy(_vrWorld[i]); _vrWorld[i] = null; }
            }
            _vrRigParentFar = _vrMid = _vrNear = null;
            _vrNearGrade = null;
            _vrSkyLogged = false;
        }
    }
}
