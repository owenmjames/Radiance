using System;
using System.Collections.Generic;
using UnityEngine;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        // Positions are stored in physical metres relative to a body. Re-evaluate
        // the body's origin and proxy scale after each floating origin shift.
        private struct Viewpoint
        {
            public int body;
            public Vector3 offset;
            public Quaternion rotation;
        }
        private Viewpoint? _survey;
        private readonly Dictionary<string,Viewpoint> _views=new Dictionary<string,Viewpoint>();
        private bool _clean, _paused;
        private float _beforePause, _oldFarClip;
        private readonly List<Canvas> _hiddenCanvases=new List<Canvas>();
        private readonly List<Renderer> _hiddenRenderers=new List<Renderer>();
        private float _refreshClean;

        private int BodyId(string name)
        {
            var bodies=_binding.Bodies;
            for(int i=0;bodies!=null && i<bodies.Length;i++) {
                var b=bodies[i];
                if(!b || b.radius<=0 || b.bodyName.ToString()=="NOR") continue;
                if((name=="here" && i==_binding.ActiveIndex) ||
                    string.Equals(name,b.bodyName.ToString(),StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name,b.fullBodyName.ToString(),StringComparison.OrdinalIgnoreCase)) return i;
            }
            throw new ArgumentException("Unknown body. Try bodies");
        }
        private static Vector3 Radial(float lat,float lon)
        {
            float p=lat*Mathf.Deg2Rad,l=lon*Mathf.Deg2Rad;
            return new Vector3(Mathf.Cos(p)*Mathf.Sin(l),Mathf.Sin(p),-Mathf.Cos(p)*Mathf.Cos(l));
        }
        private static Quaternion Attitude(float lat,float lon,float heading,float elevation,float roll)
        {
            Vector3 up=Radial(lat,lon),east=Radial(0,lon+90);
            Vector3 north=Vector3.Cross(east,up).normalized;
            float h=heading*Mathf.Deg2Rad;
            return Quaternion.LookRotation(north*Mathf.Cos(h)+east*Mathf.Sin(h),up)
                *Quaternion.Euler(-elevation,0,roll);
        }
        private float Longitude(string arg,float lat)
        {
            Vector3 sun=_binding.StarDirection.normalized;
            float noon=Mathf.Atan2(sun.x,-sun.z)*Mathf.Rad2Deg;
            switch(arg) {
                case "noon": return noon;
                case "midnight": return noon+180;
                case "sunrise": case "sunset":
                    float cos=-Mathf.Tan(lat*Mathf.Deg2Rad)*sun.y/Mathf.Max(1e-6f,new Vector2(sun.x,sun.z).magnitude);
                    if(Mathf.Abs(cos)>1) throw new ArgumentException("No terminator at this latitude");
                    return noon+(arg=="sunrise"?-1:1)*Mathf.Acos(cos)*Mathf.Rad2Deg;
                default: return Number(arg,-360,360);
            }
        }

        private bool RenderOrigin(int id,out Vector3 center,out float scale)
        {
            center=Vector3.zero; scale=1;
            if(id==_binding.ActiveIndex) {
                if(!_binding.Planet) return false;
                center=_binding.Planet.transform.position;
                var full=_planetLighting.FullScaleSurface;
                var localProfile=AtmosphereProfile.Find(_binding.ActiveBodyName);
                float orbitFadeM=localProfile!=null ? localProfile.OrbitFadeKm*1000f : 165000f;
                if(full && full.enabled && full.gameObject.activeInHierarchy && _binding.Altitude>orbitFadeM) {
                    var mesh=full.GetComponent<MeshFilter>();
                    if(mesh && mesh.sharedMesh) {
                        var bounds=mesh.sharedMesh.bounds;
                        float radius=Mathf.Abs(bounds.extents.x*full.transform.lossyScale.x);
                        float r=_binding.Bodies[id].radius;
                        if(Mathf.Abs(radius-r)<.015f*r) {
                            center=full.transform.TransformPoint(bounds.center);
                            scale=radius/r;
                        }
                    }
                }
                return true;
            }
            var local=_binding.LocalBodies;
            if(local==null || id>=local.Length || !local[id]) return false;
            var globe=PlanetLighting.FindPlanetObject(local[id]);
            if(!globe || !globe.activeInHierarchy) return false;
            var mf=globe.GetComponent<MeshFilter>();
            var renderer=globe.GetComponent<Renderer>();
            if(!mf || !mf.sharedMesh || !renderer || !renderer.enabled) return false;
            var b=mf.sharedMesh.bounds;
            center=globe.transform.TransformPoint(b.center);
            scale=Mathf.Abs(b.extents.x*globe.transform.lossyScale.x)/_binding.Bodies[id].radius;
            return scale>0;
        }
        private Viewpoint CurrentView()
        {
            if(_survey.HasValue) return _survey.Value;
            int id=_binding.ActiveIndex;
            if(!_far || !RenderOrigin(id,out var center,out float scale))
                throw new InvalidOperationException("No planet camera");
            var view=new Viewpoint {body=id,offset=(_far.transform.position-center)/scale,
                                    rotation=_locked?_lockedRotation:_far.transform.rotation};
            if(_liveHeight>=0 && _poseFrame>=Time.frameCount-1) return _lastAltitude;
            return view;
        }
        private Viewpoint _lastAltitude;
        private void UseView(Viewpoint v)
        {
            if(!_far || !RenderOrigin(v.body,out _,out _)) throw new InvalidOperationException("Body mesh unavailable");
            if(v.offset.magnitude<_binding.Bodies[v.body].radius-1)
                throw new ArgumentException("Pose inside reference sphere");
            _locked=false; _liveHeight=-1; _survey=v; _poseBody=_binding.ActiveIndex;
        }
        private void ReleaseView() { _locked=false; _liveHeight=-1; _survey=null; }
        private void ApplySurvey()
        {
            if(_poseBody!=_binding.ActiveIndex) ReleaseView();
            if(_survey.HasValue) {
                var v=_survey.Value;
                if(RenderOrigin(v.body,out var center,out float scale))
                    SetLiveCamera(center+v.offset*scale,v.rotation);
            } else if(_locked) SetLiveCamera(_far.transform.position,_lockedRotation);
        }
        private void PauseFlight(bool pause)
        {
            if(pause==_paused) return;
            if(pause) {
                if(Time.timeScale<=0) throw new InvalidOperationException("Game already paused");
                _beforePause=Time.timeScale;
                Time.timeScale=0;
            } else if(Time.timeScale==0) Time.timeScale=_beforePause;
            _paused=pause;
        }
        private void RestoreClean()
        {
            foreach(var c in _hiddenCanvases) if(c) c.enabled=true;
            foreach(var r in _hiddenRenderers) if(r) r.forceRenderingOff=false;
            _hiddenCanvases.Clear(); _hiddenRenderers.Clear();
        }
        private void RefreshClean()
        {
            if(!_clean || Time.realtimeSinceStartup<_refreshClean) return;
            _refreshClean=Time.realtimeSinceStartup+.5f;
            foreach(var c in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
                if(c.enabled && c.isRootCanvas && c.renderMode!=RenderMode.WorldSpace) {
                    _hiddenCanvases.Add(c); c.enabled=false;
                }
            var ship=Player();
#if SCREENSHOT_BUILD
            if (_keepShip) ship = null;
#endif
            if(ship) HideMeshes(ship);
            if(_mid) for(var t=_mid.transform.parent;t;t=t.parent) {
                var panel=t.Find("Canvas External Cam View");
                if(panel) { HideMeshes(panel.gameObject); break; }
            }
        }
        private void HideMeshes(GameObject root)
        {
            foreach(var r in root.GetComponentsInChildren<Renderer>(true))
                if(!r.forceRenderingOff) { _hiddenRenderers.Add(r); r.forceRenderingOff=true; }
        }
        private void EndSurvey()
        {
#if SCREENSHOT_BUILD
            _keepShip = false;
            if (_stockPhoto) SetStockPhoto(false);
#endif
            ReleaseView(); _clean=false; RestoreClean(); RestoreLiveCamera(); PauseFlight(false);
        }
        private void SurveyUpdate()
        {
            if(_paused && Time.timeScale!=0) _paused=false;
            if(Input.GetKeyDown(KeyCode.F10) && Input.GetKey(KeyCode.LeftControl)) {
                ResetLive();
                Logger.LogInfo("Live controls released");
            }
            if(!DesktopOnly() || !_enabled.Value) { EndSurvey(); return; }
            RefreshClean();
        }
        private string SurveyCommand(string[] a)
        {
            string arg=a.Length>3?a[3]:"";
            switch(a[2]) {
                case "pause": PauseFlight(Number(arg,0,1)>0); break;
                case "clean":
#if SCREENSHOT_BUILD
                    _keepShip = false;
#endif
                    _clean=Number(arg,0,1)>0; _refreshClean=0;
                    if(!_clean) RestoreClean(); else RefreshClean();
                    break;
                case "phase": {
                    int id=BodyId(arg);
                    if(_binding.Bodies[id].bodyName.ToString()!="ASH" && _binding.Bodies[id].bodyName.ToString()!="TOS")
                        throw new ArgumentException("Expected ASH or TOS");
                    float angle=Number(a[4],-180,180);
                    float range=Number(a[5],2,300)*_binding.Bodies[id].radius;
                    var star=_binding.StarDirection.normalized;
                    if(star.sqrMagnitude<.9f) throw new InvalidOperationException("No star direction");
                    Vector3 axis=Mathf.Abs(star.y)<.98f ? Vector3.up : Vector3.right;
                    Vector3 radial=Quaternion.AngleAxis(angle,axis)*star;
                    UseView(new Viewpoint {body=id,offset=radial*range,rotation=Quaternion.LookRotation(-radial,axis)});
                    break;
                }
                case "goto": {
                    int id=BodyId(arg);
                    float lat=Number(a[4],-90,90),lon=Longitude(a[5],lat);
                    float km=Number(a[6],0,100000);
                    UseView(new Viewpoint {body=id,offset=Radial(lat,lon)*(_binding.Bodies[id].radius+km*1000),
                        rotation=Attitude(lat,lon,Number(a[7],-360,360),Number(a[8],-90,90),
                            a.Length>9?Number(a[9],-360,360):0)});
                    break;
                }
                case "move": case "turn": {
                    var v=CurrentView();
                    var d=new Vector3(Number(arg,-1e7f,1e7f),Number(a[4],-1e7f,1e7f),Number(a[5],-1e7f,1e7f));
                    if(a[2]=="move") v.offset+=v.rotation*d; else v.rotation*=Quaternion.Euler(d);
                    UseView(v); break;
                }
                case "mark":
                    if(arg.Length==0 || arg.Length>32 || (_views.Count>=64 && !_views.ContainsKey(arg)))
                        throw new ArgumentException("Use up to 64 named bookmarks");
                    _views[arg]=CurrentView(); break;
                case "recall": UseView(_views[arg]); break;
                case "bodies": {
                    var ids=new List<string>();
                    var bodies=_binding.Bodies;
                    for(int i=0;i<bodies.Length;i++) if(bodies[i] && bodies[i].radius>0)
                        ids.Add(bodies[i].bodyName+"="+bodies[i].fullBodyName+
                            (RenderOrigin(i,out _,out _)?"(visible)":""));
                    return string.Join(" ",ids);
                }
                case "where": {
                    var v=CurrentView();
                    var p=v.offset.normalized;
                    return FormattableString.Invariant($"body={_binding.Bodies[v.body].bodyName} lat={Mathf.Asin(p.y)*Mathf.Rad2Deg:F5} lon={Mathf.Atan2(p.x,-p.z)*Mathf.Rad2Deg:F5} height_km={(v.offset.magnitude-_binding.Bodies[v.body].radius)*.001f:F4} euler={v.rotation.eulerAngles}");
                }
                default: return FlightCommand(a);
            }
            return a[2];
        }
    }
}
