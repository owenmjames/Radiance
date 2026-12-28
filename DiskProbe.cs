using System;
using System.Collections.Generic;
using UnityEngine;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        // Sample the actual scaled globe meshes while the Far camera pose is
        // installed. Real orbital positions need not match the render proxies.
        private string _diskReport, _omitDisk;
        private int _diskFrame;
        private readonly List<Renderer> _hiddenDisk = new List<Renderer>();

        private void RestoreDisk(Camera cam)
        {
            if(cam!=_far && cam!=null)return;
            foreach(var r in _hiddenDisk) if(r)r.forceRenderingOff=false;
            _hiddenDisk.Clear();
        }

        private void ProbeDisks(Camera cam)
        {
            if(cam!=_far || _diskFrame==Time.frameCount)return;
            _diskFrame=Time.frameCount;
            try {
                var items=new List<string>();
                var bodies=_binding.Bodies;
                var local=_binding.LocalBodies;
                bool hidden=false;
                for(int i=0;i<bodies.Length;i++) {
                    if(!bodies[i])continue;
                    string code=bodies[i].bodyName.ToString();
                    bool home=i==_binding.ActiveIndex;
                    if(home) {
                        if(!RenderOrigin(i,out var center,out float scale))continue;
                        items.Add(DiskPosition(cam,code,center,bodies[i].radius*scale));
                        continue;
                    }
                    if(local==null || i>=local.Length || !local[i])continue;
                    var globe=PlanetLighting.FindPlanetObject(local[i]);
                    if(!globe || !globe.activeInHierarchy)continue;
                    var mesh=globe.GetComponent<MeshFilter>();
                    var renderer=globe.GetComponent<Renderer>();
                    if(!mesh || !mesh.sharedMesh || !renderer || !renderer.enabled || (renderer.forceRenderingOff && !_pointHidden.Contains(renderer)))continue;
                    var bounds=mesh.sharedMesh.bounds;
                    var t=globe.transform;
                    items.Add(DiskPosition(cam,code,t.TransformPoint(bounds.center),
                        bounds.extents.x*Mathf.Abs(t.lossyScale.x)));
                    if(code!=_omitDisk)continue;
                    foreach(var r in globe.GetComponentsInChildren<Renderer>())
                        if(r.enabled && !r.forceRenderingOff) {
                            _hiddenDisk.Add(r);
                            r.forceRenderingOff=true;
                            hidden=true;
                        }
                }
                _diskReport=(_omitDisk!="" && !hidden) ? null :
                    " omitted="+(hidden?_omitDisk:"none")+" "+string.Join(" ",items);
            } catch(Exception e) { RestoreDisk(cam); Logger.LogWarning(e); }
        }

        private static string DiskPosition(Camera cam,string code,Vector3 center,float radius)
        {
            Vector3 v=cam.WorldToViewportPoint(center);
            if(v.z<=0)return "disk_"+code+"=behind";
            // Top-left PNG origin. Radius is the small-angle vertical estimate.
            float r=.5f*Screen.height*cam.projectionMatrix.m11*radius/v.z;
            return FormattableString.Invariant($"disk_{code}={v.x*Screen.width:F2},{(1-v.y)*Screen.height:F2},{r:F3}");
        }

        private void EndDiskProbe()
        {
            _omitDisk=null; Camera.onPreCull-=ProbeDisks;
            Camera.onPostRender-=RestoreDisk;
            RestoreDisk(null);
        }
    }
}
