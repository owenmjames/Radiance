using System;
using HarmonyLib;
using UnityEngine;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        private GameObject Player() => (_binding.BodySource as xo)?.GetComponent<bh>()?.playerVessel;
        private struct FlightPoint {
            public GameObject vessel;
            public int id;
            public Vector3 relative,velocity,spin;
            public Quaternion rotation;
        }
        private FlightPoint? _previousFlight;
        private static Vector3d DoubleVector(Vector3 v) => new Vector3d(v.x,v.y,v.z);

        // Match this build's world axes and gravity constant (bfo.npn and bfo.npq).
        private string FlightCommand(string[] a)
        {
            if(a[2]!="ship" && a[2]!="return" && a[2]!="flight")
                throw new ArgumentException("Unknown command");
            var system=_binding.BodySource as xo;
            var v=Player();
            if(!system || !v || !v.activeInHierarchy) throw new InvalidOperationException("No active player");
            var motion=v.GetComponent<bho>();
            var elements=v.GetComponent<bfo>();
            var solver=v.GetComponent<un>();
            var rb=v.GetComponent<Rigidbody>();
            var controller=system.GetComponent<bh>().floatingOrigin.GetComponent<ut>();
            var frame=controller.GetComponent<bhq>();
            bool docked=v.GetComponent<bdo>().docked || v.GetComponent<bgt>().vesselDockedToPlatform ||
                v.GetComponent<bgl>().vesselDockedToPlatform;
            var old=new FlightPoint { vessel=v,id=system.activeIndex,relative=v.transform.position-elements.planet.transform.position,
                velocity=motion.movementMode==bho.MovementMode.RigidbodyMode?rb.linearVelocity:motion.velocity,
                rotation=v.transform.rotation,spin=rb.angularVelocity };
            if(a[2]=="flight") return FormattableString.Invariant(
                $"body={_binding.ActiveBodyName} mode={motion.movementMode} docked={docked} lat={elements.latitude:F4} lon={elements.longitude:F4} radius_m={old.relative.magnitude:F1} speed={old.velocity.magnitude:F2} ecc={elements.oe_ecc:G5} menu={system.GetComponent<ko>().currentMenu} paused={_paused}");
            if(docked || rb.isKinematic || v.GetComponent<bbx>().noPlayerInsideAircraft || v.GetComponent<bcb>().gameOver ||
               system.GetComponent<ko>().currentMenu!=ko.Menu.None || system.GetComponent<bq>().missionLoadingInProgress ||
               !controller.floatingOriginEnabled || !frame || solver.suspendLoopDuringPlanetChange ||
               solver.suspendLoopWhenManualSetOfVelocity || Time.timeScale>1 || (Time.timeScale==0 && !_paused))
                throw new InvalidOperationException("Requires undocked flight, normal time or survey pause, outside menus and transitions");
            FlightPoint next;
            bool rest=false;
            if(a[2]=="return") {
                if(!_previousFlight.HasValue || _previousFlight.Value.vessel!=v) throw new InvalidOperationException("No previous point for this vessel");
                next=_previousFlight.Value;
            } else {
                int id=BodyId(a[3]);
                float lat=Number(a[4],-90,90),lon=Longitude(a[5],lat);
                float height=1000*Number(a[6],.1f,20000);
                float heading=Number(a[7],-360,360);
                rest=a[8]=="rest";
                if(!rest && a[8]!="orbit") throw new ArgumentException("Specify orbit or rest");
                var body=_binding.Bodies[id];
                if(!(body.mass>0)) throw new InvalidOperationException("Missing body mass");
                float r=body.radius+height;
                var attitude=Attitude(lat,lon,heading,0,0);
                next=new FlightPoint {vessel=v,id=id,relative=Radial(lat,lon)*r,rotation=attitude,
                    velocity=rest?Vector3.zero:attitude*Vector3.forward*Mathf.Sqrt(6.67384e-11f*body.mass/r)};
            }
            bool change=next.id!=old.id;
            if(change && (!system.localBodies[next.id] || !system.realPlanetLocations[next.id]))
                throw new InvalidOperationException("Destination not loaded");
            var shift=AccessTools.Method(typeof(ut),"jwz");
            var leave=AccessTools.Method(typeof(bhq),"ole");
            var toBody=AccessTools.Method(typeof(bhq),"old");
            var toOrbit=AccessTools.Method(typeof(bhq),"olc");
            var changed=AccessTools.Field(typeof(xo),"bbsc")?.GetValue(system) as Action;
            if(shift==null || leave==null || toBody==null || toOrbit==null || (change && changed==null))
                throw new InvalidOperationException("Unsupported flight controller version");
            if(motion.movementMode==bho.MovementMode.StationProximityMode && !frame.currentOrbitalStation)
                throw new InvalidOperationException("Station transition in progress");
            _previousFlight=old;
            ReleaseView();
            if(rest) PauseFlight(true);
            if(motion.movementMode==bho.MovementMode.StationProximityMode) leave.Invoke(frame,null);
            if(motion.movementMode==bho.MovementMode.ZeroDisplaceMode) toBody.Invoke(frame,null);
            solver.run=false;
            // Shift all world roots once, just as the game's origin reset does.
            // Keep the ship near zero to preserve precision at interplanetary distances.
            Vector3 center=change?system.realPlanetLocations[next.id].transform.position:elements.planet.transform.position;
            controller.fromOriginVector=center+next.relative;
            shift.Invoke(controller,null);
            controller.fromOriginVector=Vector3.zero;
            if(change) {
                system.activeIndex=system.closestIndex=next.id;
                system.GetComponent<ki>().planetIndex=next.id;
                system.GetComponent<xz>().planetRoot.transform.position=system.realPlanetLocations[next.id].transform.position;
                changed();
            }
            var target=elements.planet.transform.position+next.relative;
            v.transform.SetPositionAndRotation(target,next.rotation);
            rb.position=target; rb.rotation=next.rotation;
            rb.angularVelocity=next.spin;
            rb.linearVelocity=motion.velocity=solver.lastConsistentVelocity=next.velocity;
            motion.velocityMag=next.velocity.magnitude;
            var air=_binding.Bodies[next.id];
            float alt=next.relative.magnitude-air.radius;
            elements.coreVector2=next.relative; elements.coreVector=-next.relative;
            elements.radiusFromCore=next.relative.magnitude;
            elements.distanceToSurface=elements.distanceToSurface_accurate=alt;
            elements.distanceToSurface_km=alt/1000;
            elements.mass=air.mass;
            elements.radiusDouble=DoubleVector(next.relative);
            elements.velocityDouble=DoubleVector(next.velocity);
            for(int i=0;i<3;i++) { solver.r_new[i]=next.relative[i]; solver.v_new[i]=next.velocity[i]; }
            if(next.velocity.sqrMagnitude>0) elements.npq(elements.radiusDouble,elements.velocityDouble);
            var radar=v.GetComponent<uf>();
            if(radar.orbitalReference) radar.distanceToOrbitalObject=Vector3.Distance(target,radar.orbitalReference.transform.position);
            if(alt>motion.zdm_altitudeThreshold && next.velocity.sqrMagnitude>0) toOrbit.Invoke(frame,null);
            Physics.SyncTransforms();
            return FormattableString.Invariant($"body={_binding.ActiveBodyName} altitude_m={alt:F1} speed={next.velocity.magnitude:F2} paused={_paused}");
        }
    }
}
