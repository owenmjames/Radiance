using System;
using System.Runtime.InteropServices;

namespace Radiance
{
    // Weighted histogram in exposure stops. Keeping the sum in each bin
    // avoids quantization of uniform skies as they cross bin boundaries.
    internal sealed class AdaptiveMeter
    {
        const int Bins=320;
        readonly double[] weights=new double[Bins], sums=new double[Bins];
        double weight,dark;
        float[] spatial=Array.Empty<float>();
        [StructLayout(LayoutKind.Explicit)]
        struct Bits
        {
            [FieldOffset(0)] public float value;
            [FieldOffset(0)] public int raw;
        }
        public void Begin(int side)
        {
            Array.Clear(weights,0,Bins);
            Array.Clear(sums,0,Bins);
            weight=dark=0;
            if (spatial.Length==side*side) return;
            spatial=new float[side*side];
            for(int i=0;i<spatial.Length;i++)
            {
                float x=(2*(i%side)+1f)/side-1, y=(2*(i/side)+1f)/side-1;
                float center=Math.Max(0,1-x*x-y*y);
                spatial[i]=0.35f+0.65f*center*center;
            }
        }
        public void Add(int i,float lum)
        {
            double w=spatial[i];
            // Eight subdivisions per octave, with overflow bins at both ends.
            int index=Math.Max(0,Math.Min(Bins-1,((new Bits{value=lum}).raw>>20)-107*8));
            weights[index]+=w;
            sums[index]+=lum*w;
            weight+=w;
            dark+=w*Math.Max(0,Math.Min(1,(0.035f-lum)/0.03f));
        }
        public float DarkFraction => (float)(dark/Math.Max(1e-9,weight));
        public float Read(float highlight, float daylight=0)
        {
            // Average across a band instead of jumping between two ranks.
            // Winsorize the hottest 0.25% for the mean as well.
            double lo=weight*.975,hi=weight*.9975,seen=0,sum=0,band=0,last=0;
            // A sunlit hull can occupy the entire highlight band. Use a wider
            // band below it to estimate what the surrounding scene can support.
            double start=weight*.70, end=weight*.90, surround=0;
            for(int i=0;i<Bins && seen<hi;i++)
            {
                if(weights[i]==0) continue;
                double stop=Math.Min(hi,seen+weights[i]);
                last=sums[i]/weights[i];
                sum+=last*(stop-seen);
                band+=last*Math.Max(0,stop-Math.Max(lo,seen));
                surround+=last*Math.Max(0,Math.Min(stop,end)-Math.Max(start,seen));
                seen=stop;
            }
            if(weight<=0) return 0;
            double mean=(sum+last*(weight-hi))/weight;
            if(daylight>0 && surround>0)
            {
                // Preserve midtones and compress only the bright tail for the
                // meter. No changes to the pixels sent to the tone mapper.
                double knee=surround/(end-start)*1.25;
                double blend=Math.Min(1,daylight);
                seen=0;
                for(int i=0;i<Bins && seen<hi;i++)
                {
                    if(weights[i]==0) continue;
                    double stop=Math.Min(hi,seen+weights[i]);
                    double excess=sums[i]/weights[i]-knee;
                    if(excess>0)
                    {
                        double trim=blend*excess*excess/(.5*knee+excess);
                        mean-=trim*((stop==hi ? weight : stop)-seen)/weight;
                        band-=trim*Math.Max(0,stop-Math.Max(lo,seen));
                    }
                    seen=stop;
                }
            }
            return (float)(mean+Math.Max(0,band/(hi-lo)-mean)*Math.Max(0,Math.Min(1,highlight)));
        }
    }

    // A mission can replace the view without replacing the Unity scene,
    // camera, or active planet. Track the game's load cycle independently.
    internal sealed class SceneArrival
    {
        bool initialized;
        float started, finished, waiting;
        public bool Loading { get; private set; }
        public bool Pending { get; private set; }
        public bool Settling { get; private set; }

        public bool Update(bool loading, float start, float finish)
        {
            bool changed = !initialized || Loading != loading ||
                           start != started || finish != finished;
            initialized = true;
            Loading = loading;
            started = start;
            finished = finish;
            if (changed) { Pending = true; Settling = false; waiting = 0; }
            return changed;
        }

        public bool Accept(float light)
        {
            return !Loading && light > 0 && !float.IsInfinity(light);
        }

        // Track prediction until the first fresh measurement. Never wait
        // indefinitely for a readback if metering is disabled or unsupported.
        public bool Seed(bool measured, bool expectReadback, float dt)
        {
            if (Settling)
            {
                waiting += Math.Min(.1f, Math.Max(0, dt));
                if (!measured || waiting >= .65f) Settling = false;
            }
            if (!Pending) return false;
            if (!Loading)
            {
                // Bound prediction-only tracking if callbacks stop arriving.
                waiting += Math.Min(.1f, Math.Max(0, dt));
                if (measured || !expectReadback || waiting >= 1f) Pending = false;
                // The first positive histogram can precede the illuminated globe.
                if (measured && expectReadback) { Settling = true; waiting = 0; }
            }
            return true;
        }

        public static float DaylightFloor(float irradiance, float sunUp, float eclipse)
        {
            // At 200 units and the default key this gives ~0.015x before EV bias.
            return Math.Max(0, irradiance) * .11f * sunUp * eclipse;
        }
    }

    internal sealed class StopFilter
    {
        bool seeded;
        double accepted,filtered,pending;
        int direction;
        public void Reset() { seeded=false; pending=0; direction=0; }
        public float Step(float light,float dt,float smoothing,float deadband,bool settling=false)
        {
            double raw=Math.Log(Math.Max(1e-6,light),2);
            if(!seeded) { seeded=true; accepted=filtered=raw; }
            double diff=raw-accepted;
            double threshold=Math.Log(1+Math.Max(0,deadband),2);
            double step=Math.Min(.1,Math.Max(0,dt));
            if(Math.Abs(diff)<=threshold) { pending=0; direction=0; }
            else
            {
                int sign=Math.Sign(diff);
                if(sign!=direction) { pending=0; direction=sign; }
                pending+=step;
                // Bright surfaces need a faster response than dark intervals.
                if(settling || pending>=(sign>0?.065:.16))
                {
                    accepted=raw;
                    pending=0;
                }
            }
            filtered+=(accepted-filtered)*(1-Math.Exp(-step/Math.Max(.01,smoothing)));
            return (float)Math.Pow(2,filtered);
        }
    }

    internal sealed class SkyAdaptation
    {
        // Limit scene gain, including render reference,
        // manual EV and optional starfield adaptation.
        public static float LimitedGain(float render, float ceiling, float boost=1f)
        {
            float adapted=Math.Max(render,Math.Min(1f,render*boost));
            return Math.Min(adapted,ceiling);
        }

        double time,amount;
        public void Reset() { time=amount=0; }
        public float Step(float dark,float clearance,float sun,float dt,float stops)
        {
            double step=Math.Min(.1,Math.Max(0,dt));
            double target=Math.Max(0,Math.Min(1,(dark-.55)/.32))*clearance*(1-sun);
            if(target>.05) time+=step; else time=0;
            if(time<.65) target=0;
            amount+=(target-amount)*(1-Math.Exp(-step/(target>amount?3.0:.32)));
            return (float)Math.Pow(2,amount*Math.Max(0,Math.Min(5,stops)));
        }
    }
}
