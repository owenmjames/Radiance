using System;
using System.IO;
using System.Runtime.InteropServices;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.Rendering;

namespace Radiance
{
    internal sealed class Bloom : IDisposable
    {
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        static extern IntPtr LoadLibraryW(string path);
        [DllImport("RadianceBloom")] static extern IntPtr BloomCallback();
        [DllImport("RadianceBloom")] static extern int BloomStatus();
        [DllImport("RadianceBloom")] static extern void RetainBloom(IntPtr texture);
        [DllImport("RadianceBloom")] static extern void ReleaseBloom(IntPtr texture);
        [DllImport("RadianceBloom")] static extern void SetWhiteBalance(float r, float g, float b);
        internal void WhiteBalance(Color gain) { if (callback != IntPtr.Zero) SetWhiteBalance(gain.r, gain.g, gain.b); }

        internal sealed class Slot
        {
            internal RenderTexture image, input;
            internal IntPtr pointer, inputPointer;
            internal long last;
        }
        internal struct Pass
        {
            internal Slot slot;
            internal RenderTexture destination, original;
        }

        readonly ManualLogSource log;
        readonly string path;
        readonly Slot[] slots = {new Slot(), new Slot(), new Slot()};
        long serial;
        IntPtr callback;
        CommandBuffer commands;
        bool failed, confirmed;
        int waiting;
        internal string State => confirmed ? "submitted" : serial==0 ? "waiting for grader" : "queued";
        internal bool Available => !failed && commands != null;
        internal Bloom(ManualLogSource logger, string location)
        {
            log=logger;
            path=Path.Combine(Path.GetDirectoryName(location),"RadianceBloom","RadianceBloom.dll");
        }
        void Disable(Exception e)
        {
            if (!failed) log.LogWarning("Bloom disabled. " + e.Message);
            failed=true;
        }
        internal bool Resolve()
        {
            if (failed) return false;
            try
            {
                if (commands==null)
                {
                    if (SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D11 ||
                        !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf))
                        throw new NotSupportedException("Requires D3D11 and ARGBHalf.");
                    if (LoadLibraryW(path)==IntPtr.Zero)
                        throw new InvalidOperationException("Cannot load RadianceBloom.dll, error "+Marshal.GetLastWin32Error());
                    callback=BloomCallback();
                    if (callback==IntPtr.Zero) throw new InvalidOperationException("Missing render callback.");
                    commands=new CommandBuffer {name="Radiance bloom"};
                    log.LogInfo("D3D11 Dual Kawase bloom shader ready.");
                }
                int status=BloomStatus();
                if (status<0) throw new InvalidOperationException($"Bloom draw failed 0x{status:X8}");
                if (!confirmed && status==1)
                {
                    confirmed=true;
                    log.LogInfo("D3D11 bloom composite submitted by render thread.");
                }
                if (!confirmed && ++waiting==300)
                    log.LogWarning("Bloom pending after 300 frames, " + State);
                return true;
            }
            catch(Exception e) { Disable(e); return false; }
        }

        // Unity can pass a null backbuffer destination. Grade to an explicit
        // target so both screen and eye draws can be sampled identically.
        internal Pass Begin(RenderTexture source, ref RenderTexture destination)
        {
            if (!Available || !source) return default;
            try
            {
                int w=source.width,h=source.height;
                Slot chosen=null;
                foreach (var s in slots)
                {
                    if (s.image && (s.image==source || s.image==destination)) continue;
                    if (s.image && s.image.width==w && s.image.height==h && s.image.IsCreated())
                    { chosen=s; break; }
                    if (chosen==null || s.last<chosen.last) chosen=s;
                }
                if (chosen==null) return default;
                if (!chosen.image || chosen.image.width!=w || chosen.image.height!=h || !chosen.image.IsCreated())
                {
                    if (chosen.image) UnityEngine.Object.Destroy(chosen.image);
                    if (chosen.input) UnityEngine.Object.Destroy(chosen.input);
                    chosen.input=null;
                    chosen.inputPointer=chosen.pointer=IntPtr.Zero;
                    chosen.image=new RenderTexture(w,h,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
                    {
                        hideFlags=HideFlags.HideAndDontSave, name="Radiance graded frame",
                        useMipMap=false, autoGenerateMips=false, antiAliasing=1
                    };
                    if (!chosen.image.Create()) throw new InvalidOperationException("Failed to create graded target.");
                }
                chosen.last=++serial;
                var pass=new Pass {slot=chosen,destination=destination};
                destination=chosen.image;
                return pass;
            }
            catch(Exception e) { Disable(e); return default; }
        }
        static int Pack(float value) => Mathf.RoundToInt(Mathf.Clamp01(value)*255f);
        internal void Finish(Pass pass,float intensity,float threshold,float knee,int downsample,int blur)
        {
            try { Submit(pass,intensity,threshold,knee,downsample,blur,false); }
            finally { if(pass.slot!=null) Graphics.Blit(pass.slot.image,pass.destination); }
        }
        [DllImport("RadianceBloom")] static extern IntPtr SceneQueue(IntPtr input,IntPtr output,float[] parameters);
        [DllImport("RadianceBloom")] static extern void SolarCancel(IntPtr packet);
        internal Pass PrepareScene(ref RenderTexture source, RenderTexture destination,
            float intensity,float threshold,float knee,int downsample,int blur,float[] solar)
        {
            var pass=Begin(source,ref destination);
            if(pass.slot==null) return default;
            var saved=RenderTexture.active;
            try {
                // Stable input avoids a native texture lookup on Unity's rotating
                // temporary buffers. Composite straight into the grader's target.
                var slot=pass.slot;
                if (!slot.input || !slot.input.IsCreated())
                {
                    if (slot.input) UnityEngine.Object.Destroy(slot.input);
                    slot.input=new RenderTexture(destination.descriptor) {
                        hideFlags=HideFlags.HideAndDontSave, name="Radiance HDR input"
                    };
                    if (!slot.input.Create()) throw new InvalidOperationException("HDR input unavailable");
                    slot.inputPointer=slot.input.GetNativeTexturePtr();
                }
                Graphics.Blit(source,slot.input);
                Submit(pass,intensity,threshold,knee,downsample,blur,true,solar);
                if(failed) return default;
                pass.original=source;
                source=destination;
                return pass;
            }
            catch(Exception e) { Disable(e); return default; }
            finally { RenderTexture.active=saved; }
        }
        void Submit(Pass pass,float intensity,float threshold,float knee,int downsample,int blur,bool hdr,float[] solar=null)
        {
            var s=pass.slot;
            if (s==null) return;
            try
            {
                if (s.pointer==IntPtr.Zero) s.pointer=s.image.GetNativeTexturePtr();
                if (s.pointer==IntPtr.Zero) throw new InvalidOperationException("No native texture.");
                int options=Pack(threshold) | Pack(knee)<<8 | Pack(intensity)<<16 |
                    (QualitySettings.activeColorSpace==ColorSpace.Gamma ? 1<<24 : 0) |
                    (Mathf.Clamp(downsample,1,2)-1)<<25 | (Mathf.Clamp(blur,3,6)-3)<<26;
                commands.Clear();
                if(hdr) {
                    var packet=SceneQueue(s.inputPointer,s.pointer,solar);
                    if(packet==IntPtr.Zero) throw new OutOfMemoryException();
                    try {
                        commands.IssuePluginEventAndData(callback,options | (1<<28) | (1<<29),packet);
                        Graphics.ExecuteCommandBuffer(commands);
                    } catch { SolarCancel(packet); throw; }
                    return;
                }
                commands.IssuePluginEventAndData(callback,options,s.pointer);
                RetainBloom(s.pointer);
                try { Graphics.ExecuteCommandBuffer(commands); }
                catch { ReleaseBloom(s.pointer); throw; }
            }
            catch(Exception e) { Disable(e); }

        }
        public void Dispose()
        {
            if (commands!=null)
            {
                try
                {
                    commands.Clear();
                    commands.IssuePluginEventAndData(callback,0,IntPtr.Zero);
                    Graphics.ExecuteCommandBuffer(commands);
                }
                catch(Exception e) { Disable(e); }
                commands.Release();
                commands=null;
            }
            foreach (var s in slots)
            {
                if (s.image) UnityEngine.Object.Destroy(s.image);
                if (s.input) UnityEngine.Object.Destroy(s.input);
            }
        }
    }
}
