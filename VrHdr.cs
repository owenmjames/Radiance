using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Collections.Generic;
using HarmonyLib;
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
        private Func<int> _readEye;
        private Func<bool> _hasCockpit;
        private bool _previewActive, _previewReported;
        private ConfigEntry<bool> _gradePreview, _overlapMirror, _hideThrusterPreview;

        private Camera _vrRigParentFar, _vrMid, _vrNear;
        private Behaviour _vrNearGrade;
        private RenderTexture _vrEyeTarget, _vrSavedFarTarget, _vrSavedMidTarget;
        private bool _vrSavedFarHdr, _vrSavedMidHdr, _vrSavedNearHdr, _vrNearAttached;
        private bool _vrSkyLogged, _vrDiagDone;
        private int _gradedEyes;
        private bool _uiMaskReported;
        private void ReportEyeGrade(RenderTexture source, bool submitted)
        {
            if (_vrActiveEye < 0 || (_gradedEyes & (1 << _vrActiveEye)) != 0) return;
            _gradedEyes |= 1 << _vrActiveEye;
            Logger.LogInfo($"VR grade eye={_vrActiveEye} HDR={submitted} source={source?.format} WB={_norenStar.EffectiveAdaptation:F2} EV={_bias:F2}");
        }

        private RadiancePlugin _vrSavedDesktop;
        private Camera _vrSavedFar, _vrSavedMid, _vrSavedNear;
        private RenderTexture _vrSavedWorld;
        private Behaviour _vrSavedSceneGrade;
        private int _vrSavedArmedFrame, _vrSavedTargetSlot;

        private void BindVrHdrConfig()
        {
            _overlapMirror = Config.Bind("VR", "OverlapMirrorDecision", true,
                "Allow CockpitVR 0.5.12 or 0.5.13 to skip an unused desktop draw while the prior submission completes. Requires SkipMirroredDesktop or HalfRateOrbitPanel.");
            _hideThrusterPreview = Config.Bind("VR", "HideThrusterPreview", true,
                "Keep the cockpit visible during VTOL/cruise changes. F5 still opens a manual preview.");
            _gradePreview = Config.Bind("VR", "GradeExternalPreview", true,
                "Use desktop HDR and white balance for the external view panel in VR.");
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
                    var getter = info.Instance.GetType().GetProperty(
                        "RenderingEye", BindingFlags.Public | BindingFlags.Static)?.GetGetMethod();
                    if (getter?.ReturnType == typeof(int))
                        _readEye = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), getter);
                }
            }
            int eye = _readEye?.Invoke() ?? -1;
            return eye == 0 || eye == 1 ? eye : -1;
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

        // CockpitVR sets the asymmetric frustum and target immediately before
        // Render(). Scope changes to that call, including OnRenderImage, which
        // Unity runs AFTER onPostRender. Never intercept ordinary desktop draws.
        private void InstallEyeBridge()
        {
            if (_vrPlugin == null || _harmony == null) return;
            try
            {
                var render = AccessTools.Method(_vrPlugin.GetType(), "RenderCamera");
                if (render == null) throw new MissingMethodException("CockpitVR.RenderCamera");
                _harmony.Patch(render, transpiler: new HarmonyMethod(typeof(RadiancePlugin), nameof(WrapEyeDraw)));
                Logger.LogInfo("Radiance stereo render bridge installed.");
            }
            catch (Exception e) { Logger.LogWarning("Cockpit VR using stock targets: " + e.Message); return; }

            try
            {
                var type = _vrPlugin.GetType();
                _hasCockpit = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), _vrPlugin,
                    AccessTools.Method(type, "HasCockpit"));
                try
                {
                    if (AccessTools.Field(type, "menus")?.FieldType == typeof(ko))
                        _harmony.Patch(AccessTools.Method(type, "GameMenuOpen"),
                            postfix: new HarmonyMethod(typeof(RadiancePlugin), nameof(FilterThrusterPreview)));
                }
                catch (Exception e) { Logger.LogWarning("VR thruster preview filter unavailable: " + e.Message); }
                _harmony.Patch(AccessTools.Method(type, "StartFrame"),
                    prefix: new HarmonyMethod(typeof(RadiancePlugin), nameof(EndPreview)));
                _harmony.Patch(AccessTools.Method(type, "PrepareMirror"),
                    postfix: new HarmonyMethod(typeof(RadiancePlugin), nameof(BeginPreview)));
                Logger.LogInfo("VR external preview bridge installed.");
                if (_overlapMirror.Value && _vrPlugin is BepInEx.BaseUnityPlugin vr &&
                    (vr.Info.Metadata.Version.ToString() == "0.5.12" || vr.Info.Metadata.Version.ToString() == "0.5.13"))
                {
                    try
                    {
                        _harmony.Patch(AccessTools.Method(type, "PrepareMirror"),
                            transpiler: new HarmonyMethod(typeof(RadiancePlugin), nameof(OverlapMirrorDecision)));
                        Logger.LogInfo("VR mirror planning overlaps the previous submission.");
                    }
                    catch (Exception e) { Logger.LogWarning("Keeping stock mirror scheduling: " + e.Message); }
                }
            }
            catch (Exception e) { Logger.LogWarning("VR preview unavailable: " + e.Message); }
        }

        // Only change the automatic menu signal seen by CockpitVR. ScreenPolicy
        // still owns manual F5 and external cameras. The game owns input/audio.
        private static void FilterThrusterPreview(ko ___menus, ref bool __result)
        {
            if (!__result || !___menus || ___menus.currentMenu != ko.Menu.VesselThrusters ||
                ___menus.currentPanel != ko.Panel.None) return;
            var p = _instance;
            if (p && p.isActiveAndEnabled && p._enabled.Value && p._hideThrusterPreview.Value &&
                p._hasCockpit()) __result = false;
        }

        // PrepareMirror only parks Unity cameras. The previous GPU submission
        // can still be pending at LateUpdate. StartFrame keeps its Busy check
        // after the wait, and RenderLoop restores cameras before that check.
        private static IEnumerable<CodeInstruction> OverlapMirrorDecision(
            IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var busy = AccessTools.Method(original.DeclaringType, "Busy", Type.EmptyTypes);
            if (busy == null || !busy.IsStatic || busy.ReturnType != typeof(int))
                throw new InvalidOperationException("Unknown CockpitVR busy flag");
            int matches = 0;
            foreach (var op in instructions)
            {
                yield return op;
                if (!op.Calls(busy)) continue;
                matches++;
                yield return new CodeInstruction(OpCodes.Call,
                    AccessTools.Method(typeof(RadiancePlugin), nameof(MirrorBusy)));
            }
            if (matches != 1) throw new InvalidOperationException("Unexpected mirror decision");
        }

        private static int MirrorBusy(int pending)
        {
            var p = _instance;
            return pending != 0 && p && p.isActiveAndEnabled && p._enabled.Value &&
                p._vrEnableHdr.Value && p._overlapMirror.Value && !p._vrHdrFault ? 0 : pending;
        }

        // MirrorPass decides whether to park the desktop cameras at the end of
        // LateUpdate. Redirecting them earlier prevents the skip optimization.
        private static void BeginPreview(bool ___running, bool ___repeatPanel)
        {
            var p = _instance;
            if (!___running || ___repeatPanel || !p || !p.isActiveAndEnabled || !p._armed ||
                !p._enabled.Value || !p._vrEnableHdr.Value || !p._gradePreview.Value ||
                p._vrHdrFault || p._hasCockpit() || p._vrActiveEye >= 0) return;
            p.ApplyHDR(true);
            p._previewActive = _desktop == p;
        }

        // Release the shared camera stack before CockpitVR collects its layers.
        private static void EndPreview()
        {
            var p = _instance;
            if (!p || !p._previewActive) return;
            p._previewActive = false;
            if (!p._previewReported && p._hdrSubmittedFrame == Time.frameCount)
            {
                p.Logger.LogInfo($"VR external preview HDR submitted WB={p._norenStar.EffectiveAdaptation:F2}");
                p._previewReported = true;
            }
            p.DetachStack();
        }

        private static IEnumerable<CodeInstruction> WrapEyeDraw(IEnumerable<CodeInstruction> instructions)
        {
            var draw = AccessTools.Method(typeof(Camera), nameof(Camera.Render), Type.EmptyTypes);
            int count = 0;
            foreach (var op in instructions)
            {
                if (op.Calls(draw))
                {
                    op.opcode = OpCodes.Call;
                    op.operand = AccessTools.Method(typeof(RadiancePlugin), nameof(RenderEyeLayer));
                    count++;
                }
                yield return op;
            }
            if (count != 1) throw new InvalidOperationException("Unexpected CockpitVR render loop");
        }

        private static void RenderEyeLayer(Camera camera)
        {
            var plugin = _instance;
            if (!plugin || !plugin.isActiveAndEnabled) { camera.Render(); return; }
            bool completed = false;
            try
            {
                plugin.BeginEyeLayer(camera);
                camera.Render();
                completed = true;
                plugin.EndEyeLayer(camera);
            }
            finally
            {
                if (!completed || camera == plugin._vrNear) plugin.VrCleanupEye();
            }
        }

        private void BeginEyeLayer(Camera c)
        {
            if (!c || !_armed || !_enabled.Value || _vrHdrFault || _vrEnableHdr == null || !_vrEnableHdr.Value || !_gradeLive)
                return;

            int eye = VrEyeIndex();
            if (eye < 0) return;

            // Camera.name marshals a new string. Only inspect unknown cameras.
            if (c == _vrRigParentFar || (c != _vrMid && c != _vrNear && c.name == "Camera Far"))
            {
                if (!c.targetTexture || c.orthographic) return;
                if (c.cullingMask == 32)
                {
                    if (!_uiMaskReported)
                        Logger.LogInfo("VR Far has only the UI layer enabled. Waiting for flight masks.");
                    _uiMaskReported = true;
                    return;
                }
                _uiMaskReported = false;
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
                        Logger.LogInfo($"VR HDR active (eye={eye}, {w}x{h}, solar={_solarStatus}, sky={_skyQueued}, far={c.clearFlags}/{c.nearClipPlane:G3}..{c.farClipPlane:G3}, mid={_vrMid.clearFlags}, near={_vrNear.clearFlags}).");
                    }
                    if (!_vrDiagDone && eye == 0)
                        Logger.LogInfo($"VR DIAG Begin Far: tt={c.targetTexture?.name} depth={c.depth} mask={c.cullingMask} sky={_skyQueued} unified={_unifiedFrame} local={_localAir?.Profile.Code}");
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
            if (eye != _vrActiveEye || c.targetTexture != _vrEyeTarget || _armedFrame != Time.frameCount)
            {
                VrCleanupEye();
                return;
            }
            if (c == _vrMid)
            {
                _vrSavedMidTarget = c.targetTexture;
                _vrSavedMidHdr = c.allowHDR;
                c.allowHDR = true;
                c.targetTexture = _vrWorld[_vrActiveEye];
                if (_skyQueued) HideLegacySky(c);
                if (!_vrDiagDone && _vrActiveEye == 0)
                    Logger.LogInfo($"VR DIAG Begin Mid: tt={c.targetTexture?.name} depth={c.depth} mask={c.cullingMask} sky={_skyQueued}");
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
                if (!_vrDiagDone && _vrActiveEye == 0)
                    Logger.LogInfo($"VR DIAG Begin Near: tt={c.targetTexture?.name} depth={c.depth} mask={c.cullingMask} attached={_vrNearAttached} solar={_solarScreen}");
            }
        }

        private void EndEyeLayer(Camera c)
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
                if (!_vrDiagDone && _vrActiveEye == 0)
                {
                    _vrDiagDone = true;
                    Logger.LogInfo($"VR DIAG Render Near complete (slot={_targetSlot}, sky={_skyQueued}).");
                }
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
            _vrDiagDone = false;
            _gradedEyes = 0;
        }
    }
}
