// Source is the graded, uncluttered camera image. Preserve destination alpha.
// All sampling is clamped at the edges, with a separate target per eye draw.
cbuffer Settings : register(b0) {
    float2 pixel;
    float threshold;
    float knee;
    float intensity;
    float gammaSpace;
    float2 padding;
};
Texture2D<float4> source : register(t0);

SamplerState linearClamp : register(s0);

struct Varying { float4 position : SV_Position; float2 uv : TEXCOORD0; };
Varying vertex(uint id : SV_VertexID) {
    Varying v;
    v.uv = float2((id << 1) & 2, id & 2);
    v.position = float4(v.uv * float2(2,-2) + float2(-1,1),0,1);
    return v;
}
float3 bright(float2 uv) {
    float3 c = clamp(source.Sample(linearClamp,uv).rgb,0.0,4.0);
    c=lerp(c,c*c,gammaSpace);
    float l = dot(c,float3(0.2126,0.7152,0.0722));
    float q = clamp(l-threshold+knee,0.0,2.0*knee);
    float excess = max(l-threshold,q*q/(4.0*knee));
    // Give clipped white enough energy to survive spatial averaging.
    // Limit very hot HDR samples so single pixels cannot flood the lens.
    float energy = min(excess * 2.4, 1.25);
    return c * (energy/max(l,0.0001));
}
float4 extract(Varying v) : SV_Target {
    float2 p = pixel*0.5;
    float2 n = float2(p.x,-p.y);
    return float4(0.25*(bright(v.uv+p)+bright(v.uv-p)+bright(v.uv+n)+bright(v.uv-n)),0);
}
float4 reduce(Varying v) : SV_Target {
    float2 p=pixel;
    float2 n=float2(p.x,-p.y);
    float3 a=source.Sample(linearClamp,v.uv).rgb*0.5;
    a+=(source.Sample(linearClamp,v.uv+p).rgb+source.Sample(linearClamp,v.uv-p).rgb+
        source.Sample(linearClamp,v.uv+n).rgb+source.Sample(linearClamp,v.uv-n).rgb)*0.125;
    return float4(a,0);
}
// Dual Kawase reconstruction. Offsets are in the coarser source grid.
// The four diagonal taps carry twice the weight of the four axial taps.
float4 reconstruct(Varying v) : SV_Target {
    float2 x=float2(pixel.x,0);
    float2 y=float2(0,pixel.y);
    float2 d=(x+y)*0.5;
    float2 e=(x-y)*0.5;
    float3 axes=source.Sample(linearClamp,v.uv+x).rgb+source.Sample(linearClamp,v.uv-x).rgb+
                source.Sample(linearClamp,v.uv+y).rgb+source.Sample(linearClamp,v.uv-y).rgb;
    float3 diag=source.Sample(linearClamp,v.uv+d).rgb+source.Sample(linearClamp,v.uv-d).rgb+
                source.Sample(linearClamp,v.uv+e).rgb+source.Sample(linearClamp,v.uv-e).rgb;
    return float4((axes+2.0*diag)/12.0,0);
}
float4 combine(Varying v) : SV_Target {
    // Only the finest reconstructed level reaches the full-resolution pass.
    float3 flux=source.Sample(linearClamp,v.uv).rgb;
    float3 linearGlow=flux/(1.0+flux);
    float3 gammaGlow=sqrt(linearGlow+0.0004)-0.02;
    float3 glow=lerp(linearGlow,max(gammaGlow,0.0),gammaSpace)*intensity;
    return float4(glow,0);
}

// Desktop scene before the bounded color LUT. Preserve authored midtones,
// roll channels independently into white so a hot highlight can desaturate.
Texture2D<float4> scene : register(t1);
float4 shoulder(Varying v) : SV_Target {
    float4 c=scene.Load(int3(v.position.xy,0));
    // SkyFromSpace can emit NaN in red at the limb. min(NaN, knee)
    // otherwise paints the knee value. Use the observed LDR limb ratio
    // only for missing red. Test bits so fast-math cannot drop the check.
    if ((asuint(c.r) & 0x7fffffffU) > 0x7f800000U)
        c.r = saturate(c.g) / 3.0;
    c.rgb+=combine(v).rgb;
    float3 x=max(c.rgb-0.75,0.0);
    float3 mapped=min(c.rgb,0.75)+x/(1.0+x*(4.0-1.0/2.25));
    return float4(saturate(mapped),c.a);
}

// Eric Bruneton's lookup mapping (2017). See Bruneton-LICENSE.txt.
// Start at the camera inside the atmosphere or the entry point outside.
// Distances in model km. rowStep.w selects orbital, Far or Mid depth.
cbuffer Orbit : register(b1) {
    float4 observer; // center to camera, w = baseline fade or negative scene light scale
    float4 sun;      // direction, w = exposed radiance scale
    float4 firstRay;
    float4 across;
    float4 rowStep;
    float4 sourceA, fluxA, sourceB, fluxB; // receiver radii and phase-weighted diffuse ratios
    float4 ambient; // xy globe, zw terrain (total material ambient, applied scalar bounce)

};
// Projected solid angle / pi of a disk above the local horizon.
// Positions are relative to the receiving world's centre, never its impostor.
float3 reflected(float3 n, float4 body, float3 flux) {
    float3 delta=body.xyz-n;
    float invD=rsqrt(max(dot(delta,delta),1e-8));
    float radius=body.w*invD;
    return flux*(radius*radius*saturate(dot(n,delta)*invD));
}

// SolidPlanetGamma multiplies its textured surface by (N.L + ambient).
// Replace only the scalar bounce already applied to the active globe.
// Preserve the texture and the common exposure without adding another light pass.
float3 globeShine(float3 rgb, float3 n, float mu) {
    // The analytic sphere and the textured mesh disagree at grazing light.
    // Never divide sunlit relief or twilight by the tiny night floor.
    // Restore the stock response smoothly before the geometric terminator.
    if (sourceA.w+sourceB.w<=0 || mu>=-.02) return rgb;
    float3 bounce=reflected(n,sourceA,fluxA.rgb)+reflected(n,sourceB,fluxB.rgb);
    float denom=ambient.x;
    float3 change=(bounce-ambient.y)*(1-smoothstep(-.105,-.02,mu));
    return rgb*max(0,1+change/max(denom,1e-6));
}

Texture2D<float4> transmission : register(t2);
Texture3D<float4> scattering : register(t3);
float texel(float x,float size) { return (0.5+saturate(x)*(size-1.0))/size; }
Texture2D<float> airDepth : register(t4);
static const float bottom=6360, top=6460, shell2=1282000;
float4 toSpace(float r,float p) {
    float rho=sqrt(max(0,(r-bottom)*(r+bottom)));
    float d=sqrt(max(0,p*p+(top-r)*(top+r)))-p;
    float h=sqrt(shell2);
    float x=(d-(top-r))/(rho+h-(top-r));
    return transmission.SampleLevel(linearClamp,float2(texel(x,256),texel(rho/h,64)),0);
}
// p is the signed projection of the sample position onto the viewing ray.
// Both endpoints must use the same half of the scattering table.
float4 inscatter(float r,float p,float ms,float nu,bool down) {
    float h=sqrt(shell2);
    float rho=sqrt(max(0,(r-bottom)*(r+bottom)));
    float d=down ? -p-sqrt(max(0,p*p-rho*rho)) : -p+sqrt(max(0,p*p+(top-r)*(top+r)));
    float low=down ? r-bottom : top-r;
    float high=down ? rho : rho+h;
    float u=texel((d-low)/max(.00001,high-low),64);
    float um=down ? .5-.5*u : .5+.5*u;
    float a=(sqrt(bottom*bottom*ms*ms+shell2)-bottom*ms-100)/(h-100);
    float A=(sqrt(bottom*bottom*.25+shell2)+bottom*.5-100)/(h-100);
    float us=texel((1-a/A)/(1+a),32);
    float n=(nu+1)*3.5;
    float3 uvw=float3((floor(n)+us)/8,um,texel(rho/h,32));
    return lerp(scattering.SampleLevel(linearClamp,uvw,0),
                scattering.SampleLevel(linearClamp,uvw+float3(.125,0,0),0),frac(n));
}
float3 aerosols(float4 s) {
    return s.rgb*(s.a/max(s.r,1e-6))*float3(1,.427979,.175292);
}
Texture2D<float4> skyIrradiance : register(t5);

// Unity's Gamma HDR target can exceed display white. Extend the sRGB
// transfer curve without clamping highlights before the final grade.
float3 decodeScene(float3 x) {
    return lerp(x/12.92,pow((x+.055)/1.055,2.4),step(.04045,x));
}
float3 encodeScene(float3 x) {
    return lerp(x*12.92,1.055*pow(x,1/2.4)-.055,step(.0031308,x));
}

// Far has lit color, not material albedo. Approximate the change to a
// diffuse surface under unit illumination, preserving authored shadows.
// The sky table already integrates indirect light over the hemisphere.
void surfaceIllumination(float3 pointKm,float3 star,out float3 direct,out float3 sky) {
    float radius=max(bottom,length(pointKm));
    float mu=clamp(dot(pointKm,star)/radius,-1,1);
    float rho=sqrt(max(0,(radius-bottom)*(radius+bottom)));
    float horizon=-rho/radius;
    float disk=smoothstep(horizon-.004675,horizon+.004675,mu);
    direct=toSpace(radius,max(-rho,radius*mu)).rgb*disk;
    sky=skyIrradiance.SampleLevel(linearClamp,
        float2(texel(.5+.5*mu,64),texel((radius-bottom)/100,16)),0).rgb;

}

// Stratified night-side airglow for an Earth-analog N2/O2 desert world
// (amber Na 589 nm / weak OH, muted OI 557.7 nm green, faint outer OI 630 nm red).
float airglowLayer(float r0,float p0,float dist,float h0,float sig,float secPeak) {
    float R=6360.0, R0=R+h0, W=2.506628*sig;
    float inv=1.702/sig;
    float b2=max(0,r0*r0-p0*p0);
    float tc=clamp(-p0,0,dist);
    float hs=r0-R, he=sqrt(max(0,r0*r0+dist*(2*p0+dist)))-R;
    float hm=sqrt(max(0,r0*r0+tc*(2*p0+tc)))-R;
    float cs=rcp(1+exp(-clamp((hs-h0)*inv,-16,16)));
    float ce=rcp(1+exp(-clamp((he-h0)*inv,-16,16)));
    float cm=rcp(1+exp(-clamp((hm-h0)*inv,-16,16)));
    float sec=rsqrt(max(0,1-b2/(R0*R0))+rcp(secPeak*secPeak));
    return W*(abs(cs-cm)+abs(ce-cm))*sec*smoothstep(100.0,91.0,hm);
}
float3 nightAirglow(float3 entry,float3 dir,float r0,float p0,float dist,float3 star,float3 tr) {
    float tc=clamp(-p0,0,dist);
    float mu=dot(normalize(entry+tc*dir),star);
    float night=1-smoothstep(-0.16,0.04,mu);
    float na=airglowLayer(r0,p0,dist,74.0,4.2,48.0);
    float og=airglowLayer(r0,p0,dist,84.0,3.8,48.0);
    float or_=airglowLayer(r0,p0,dist,90.5,4.8,42.0);
    float3 col=float3(0.95,0.56,0.22)*(na*0.42)
              +float3(0.48,0.85,0.42)*(og*0.72)
              +float3(0.88,0.24,0.18)*(or_*0.20);
    float3 filt=lerp(1,tr,saturate((6428.0-r0)*0.025));
    return col*(5.5e-8*night)*filt;
}

float4 atmosphere(Varying v, out float z, bool unified) {
    float4 base=source.Load(int3(v.position.xy,0));
    z=0;
    float3 ray=firstRay.xyz+v.uv.x*across.xyz+v.uv.y*rowStep.xyz;
    float invLength=rsqrt(dot(ray,ray));
    float3 dir=ray*invLength;
    const float R=6360.0, T=6460.0, H2=(T-R)*(T+R), H=sqrt(H2);
    float proj=dot(observer.xyz,dir);
    float3 closest=observer.xyz-proj*dir;
    float disc=T*T-dot(closest,closest);
    float radius=length(observer.xyz);
    bool inside=radius<T;
    // High bits select a session-only diagnostic. Preserve fractional Far offset.
    int view=unified ? (int)(rowStep.w*.25) : 0;
    float mode=rowStep.w-4*view;
    bool mid=mode>1.5;
    if ((!inside && proj>=0) || disc<=0) return base;
    float chord=sqrt(max(0,disc));
    float start=max(0,-proj-chord);
    z=inside ? 1 : saturate(firstRay.w/max(start*invLength,1e-5)+across.w);
    float3 entry=inside ? observer.xyz : closest-chord*dir;
    float r=clamp(radius,R,T);
    float p=inside ? proj : -chord;
    float ms=clamp(dot(entry,sun.xyz)/r,-1,1);
    float nu=clamp(dot(dir,sun.xyz),-1,1);
    float delta=inside ? proj*proj-(r-R)*(r+R) : disc-H2;
    bool ground=p<0 && delta>=0;
    float rise=sqrt(max(delta,0));
    float segment=ground ? -p-rise : -p+chord;
    float distance=segment;
    bool clipped=false;
    bool hasDepth=false;
    if(mode>.5) {
        float depth=airDepth.Load(int3(v.position.xy,0));
        if(mid && depth<=0) return base;
        if(depth>0) {
            hasDepth=true;
            float limit=firstRay.w/(max(depth-across.w,1e-10)*invLength)-start;
            if(limit<=(unified ? 0 : .035)) return base;
            // Carry terrain depth through the outer boundary. Ease back
            // to the calibrated sphere only for distant terrain in orbit.
            float orbitFade=smoothstep(102,145,radius-R)*smoothstep(5,40,limit);
            if (!unified) limit=lerp(limit,segment,orbitFade);
            if (unified && !mid && mode>1 && limit<segment) {
                // The transparent globe writes depth before it contributes
                // color. A hit on this outer shell belongs at the optical
                // surface. Keep closer peaks, aircraft and stations intact.
                float offset=(mode-1)*100;
                float above=length(entry+limit*dir)-R;
                float shell=1-smoothstep(.25,1.0,abs(above-offset));
                limit=lerp(limit,segment,shell*smoothstep(0,1,offset));
            }
            clipped=limit<segment;
            distance=min(segment,limit);
        }
    }
    // An alpha-zero globe still writes Z when the game enables it.
    // Bring its depth in gradually, preserving closer terrain and aircraft.
    // Extend the tangent softly into clear sky to avoid a second hard rim.
    float altitude=r-R;
    if (!unified && !mid && mode>1 && altitude>8 && altitude<44 && p<0) {
        float offset=(mode-1)*100*smoothstep(8,24,altitude);
        float gap=max(altitude-offset,1);
        float d=p*p-gap*(2*r-gap);
        float hit=-p-sqrt(max(0,d));
        float coverage=smoothstep(8,13,altitude)*smoothstep(-2*r,0,d)*(1-smoothstep(29,44,altitude));
        distance=lerp(distance,min(distance,hit),coverage);
        clipped=distance<segment;
    }
    float4 s=inscatter(r,p,ms,nu,ground);
    float3 mie=aerosols(s);
    float3 tr;
    float dustTau;
    if (clipped || inside) {
        float endR=clamp(sqrt(max(0,r*r+distance*(2*p+distance))),R,T);
        float endP=p+distance;
        // A shallow descending ray can miss the sphere yet travel through
        // hundreds of km of dense air beyond the visible object. Look up
        // the reciprocal segment toward space to avoid two near-zero values.
        bool reverse=ground || (clipped && p+endP<0);
        float4 initial=toSpace(r,reverse ? -p : p);
        float4 finalT=toSpace(endR,reverse ? -endP : endP);
        // Alpha stores optical depth, so subtract columns instead of
        // dividing near-zero transmissions on grazing paths.
        if(ground && !clipped) finalT=toSpace(R,rise);
        float4 whole=reverse ? finalT : initial;
        float4 beyond=reverse ? initial : finalT;
        tr=saturate(whole.rgb/max(beyond.rgb,1e-6));
        dustTau=max(0,whole.a-beyond.a);
        if(!ground && !clipped) { tr=initial.rgb; dustTau=initial.a; }
        if(clipped) {
            float4 tail=inscatter(endR,endP,clamp((r*ms+distance*nu)/endR,-1,1),nu,ground);
            mie=max(0,mie-tr*aerosols(tail));
            s.rgb=max(0,s.rgb-tr*tail.rgb);
        }
    } else {
        float tx=ground ? (segment-(T-R))/(H-(T-R)) : chord/H;
        float4 path=transmission.SampleLevel(linearClamp,float2(texel(tx,256),texel(ground?0:1,64)),0);
        tr=path.rgb;
        dustTau=path.a;
    }
    float g=0.8;
    float phase=0.0596831037*(1+nu*nu);
    float miePhase=phase*2*(1-g*g)/((2+g*g)*pow(max(1+g*g-2*g*nu,.04),1.5));
    if (unified) {
        // The game multiplies Gamma materials by the exposed light.
        // Factor that out, composite in linear relative radiance, then
        // return to the same units for the existing HDR camera stack.
        float gain=-observer.w;
        if(view==1) return base;
        // Green-channel optical depth before any globe lighting adjustments.
        float airTau = -log(max(tr.g, 1e-6));
        float3 surface=decodeScene(max(base.rgb,0)/gain);
        float3 direct=0, sky=0;
        // A unit-reflectance Lambertian under unit normal irradiance
        // returns 1/pi. Unity's diffuse reference white is one.
        float3 scatter=max(0,s.rgb*phase+mie*miePhase)*(3.14159265*sun.w/gain);
        if (ground || clipped) {
            float3 hit=entry+distance*dir;
            // Match the pre-lit globe on descending paths. Use the height
            // lost along the actual segment, so sky, nearby objects and
            // shallow ground views retain their original scattering.
            float drop=max(0,r-length(hit));
            float column=1-exp2(-drop/8.0);
            float visible=column*column*smoothstep(.015,.64,tr.g);
            float daylight=smoothstep(0,.65,dot(hit,sun.xyz)/R);
            scatter*=lerp(1,lerp(.14,.35,daylight),visible);
            tr=lerp(tr,sqrt(tr),visible);
            if (!mid) {
                // The globe already has a day/night falloff. Soften the
                // second attenuation without lighting the shadow side.
                if (ground && sourceA.w+sourceB.w>0 && abs(length(hit)-R)<2) {
                    float3 n=normalize(hit);
                    surface=decodeScene(globeShine(max(base.rgb,0)/gain,n,dot(n,sun.xyz)));
                }
                surfaceIllumination(hit,sun.xyz,direct,sky);
                float3 lighting=direct+sky;
                float3 factor=lerp(lighting,sqrt(max(0,lighting))*1.14,visible);
                // Night terrain in Far already contains the game's ambient
                // and planetshine, just like Mid. Solar extinction must not
                // multiply those terms away all the way to orbit. Retain
                // view-path attenuation.
                float night=1-smoothstep(-.14,0,dot(hit,sun.xyz)/R);
                surface*=lerp(factor,1,night);
            }
        }
        float dustT=exp(-dustTau);
        tr*=dustT;
        if(view==2) return float4(encodeScene(tr),base.a);
        float3 transmitted=surface*tr;
        // Show the actual Far illumination factors, then both additive terms.
        // Mid has already received its lighting from Unity.
        if(view==3 || view==4) return float4(encodeScene(view==3 ? direct : sky),base.a);
        if(view==5 || view==6)
            return float4(min(encodeScene(view==5 ? transmitted : scatter)*gain,65504),base.a);
        if(view==7) scatter/=3.14159265;
        // Keep low, sunlit horizon haze pale blue. Narrow the red-green
        // gap in scattered light at constant luminance, leaving the
        // transmitted surface, warm sunsets and orbital limb alone.
        float horizon=1-smoothstep(.018,.155,abs(p/r));
        float lowSunlit=smoothstep(.04,.32,ms)*(1-smoothstep(5,22,radius-R));
        float3 combined=transmitted+scatter;
        float cyan=min(scatter.g,scatter.b)-scatter.r;
        // Warm clouds can already neutralize the haze. Limit the shift
        // to the remaining cyan in the visible pixel.
        float visibleCyan=min(combined.g,combined.b)-combined.r;
        float shift=.68*max(0,min(cyan,visibleCyan))*horizon*lowSunlit;
        scatter.rg+=float2(.7152,-.2126)*shift/(.7152+.2126);
        // Exponential mineral aerosol column from Bruneton transmittance
        // alpha. Use the same finite segment for objects, ground and sky.
        // Estimate sunlight at the densest point, even for orbital cameras.
        float tDense=clamp(-p,0,distance);
        float3 dense=entry+tDense*dir;
        float dustDay=smoothstep(.015,.32,dot(dense,sun.xyz)/R);
        // Blue air in front of the dust screens long, descending views.
        float descent=max(0,r-length(dense));
        float slant=(1-exp(-descent/8))/max(.055,-p/r);
        float screen=exp(-.12*slant);
        float3 lum=float3(.2126,.7152,.0722);
        float3 sand=float3(1.26,.956,.67);
        float3 dustLight=dot(scatter,lum)*sand;
        // Approximate tint, not extra extinction. Use the fraction of
        // interactions due to dust to soften the response in thin air.
        // Normalize the share to the reference vertical column.
        float dustShare=dustTau/max(1e-5,dustTau+airTau);
        float tint=1-exp(-16*dustTau);
        float above=.64*tint*lerp(.82,1,smoothstep(0,.15,dustShare));
        // Retain the established terrain and orbital grade on descending
        // paths. Blend across one aerosol tangent angle, sqrt(2H/R).
        float muDense=abs((p+tDense)/R);
        float below=.64*(1-exp(-22*dustTau))*smoothstep(.008,.072,dustTau)
            *(1-.95*smoothstep(.02,.26,muDense));
        float fraction=lerp(below,above,
            smoothstep(-.0332,0,p/r))*dustDay*screen;
        scatter=lerp(scatter,dustLight,fraction);
        // Warm cloud streaks arrive through the Far sky. Neutralize
        // their transmitted tint before adding the dusty air back in.
        if (!mid && !ground && !clipped) {
            float cloudBand=1-smoothstep(.14,.44,abs(p/r));
            float warmCloud=smoothstep(0,.24,(transmitted.r-transmitted.g)/max(transmitted.r,1e-6));
            float3 ivory=float3(1.06,.992,.902);
            transmitted=lerp(transmitted,dot(transmitted,lum)*ivory,
                .86*warmCloud*cloudBand*lowSunlit);
        }
        float3 light=transmitted+scatter;
        if (!mid && (view==0 || view==7 || view==8)) {
            light+=nightAirglow(entry,dir,r,p,distance,sun.xyz,tr);
            // Faint night scatter from terrain ambient & starlight so the lower
            // limb bridges smoothly from lit night terrain into the airglow shell.
            float muMid=dot(normalize(entry+clamp(-p,0,distance)*dir),sun.xyz);
            float ambNight=1-smoothstep(-0.16,0.04,muMid);
            float dustFrac=saturate((1-dustT)/max(1e-4,1-tr.g));
            float3 nightTint=lerp(float3(0.56,0.64,0.78),float3(0.95,0.62,0.36),dustFrac*0.75);
            light+=(1-tr)*nightTint*(ambNight*9.5e-6);
        }
        // Gently desaturate warm terrain through blue haze at constant
        // luminance, without biasing the mixture toward green.
        if (!mid && (ground || clipped) && surface.r>surface.b) {
            float3 Y=float3(.2126,.7152,.0722);
            float y=dot(light,Y);
            float warm=saturate((surface.r-surface.b)/max(surface.r,1e-6));
            float veil=saturate(1-tr.b);
            float blueAir=saturate((scatter.b-scatter.r)/max(light.b,1e-6));
            float neutral=warm*veil*blueAir;
            // Reduce residual desert chroma without changing the sky or opaque haze.
            // Soften sunlit desert close to the surface. Fade with both
            // camera altitude and path length, retaining the orbital grade.
            float localDay=smoothstep(0,.35,ms)*(1-smoothstep(4,18,radius-R));
            float nearby=1-smoothstep(5,25,distance);
            float terrainChroma=(.16+.085*localDay*nearby)*warm*smoothstep(0,.35,tr.g);
            light=lerp(light,y,neutral+(1-neutral)*terrainChroma);
        }
        float3 result=encodeScene(max(0,light))*gain;
        // Compress bright opaque Mid surfaces before bloom and metering.
        // A common RGB multiplier keeps painted panels and trim in proportion.
        // Far terrain, sky, diagnostics and the later transparent pass bypass it.
        if (mid && view==0) {
            float local=smoothstep(0,.15,ms)*(1-smoothstep(12,45,radius-R));
            float peak=max(result.r,max(result.g,result.b));
            float excess=max(0,peak-.62);
            float trim=excess*excess/(.48+excess);
            result*=1-local*trim/max(peak,1e-5);
        }
        return float4(min(result,65504),base.a);
    }
    // The original globe is already graded for a warm star. Give molecular
    // scattering more weight in daylight, leaving the low-sun spectrum and
    // forward aerosol glow alone. Use a continuous weight on both sides
    // of the horizon to avoid a boundary at the planet silhouette.
    float day=smoothstep(-0.08,0.28,ms);
    float limb=1-smoothstep(0.0,0.50,rise/R);
    float3 response=lerp(float3(1.18,1.46,1.25),float3(1.65,2.48,2.42),limb);
    float3 skyResponse=lerp(float3(1,1,1),response,day);
    float3 air=max(0,s.rgb*phase*skyResponse+mie*miePhase)*sun.w;
    // Shift the daylight limb toward sky blue, fading to a pale haze
    // in the denser lower layers. Keep the forward solar lobe intact.
    float daylight=day*(1-smoothstep(0.88,0.99,nu));
    float haze=daylight*limb;
    float3 hue=lerp(float3(.45,.70,1),float3(.74,.86,1),smoothstep(.88,1.0,chord/H));
    air=lerp(air,air.b*hue*hue,haze*.82);
    // Restrict the calibrated orbital palette to long sight lines.
    float weight=smoothstep(0,90,r-R);
    float pathWeight=clipped ? smoothstep(.035,.25,distance) : 1;
    air=lerp(max(0,s.rgb*phase+mie*miePhase)*sun.w,air,weight)*pathWeight;
    tr=lerp(float3(1,1,1),tr,pathWeight);
    // Low-altitude daylight. The gamma terrain is much brighter than
    // the sky LUT in this game. Rebalance the scattered component before
    // composition, using optical depth to select the horizon color.
    // The LUT starts at shell entry above 100 km. Use camera height
    // for the display correction so it stays continuous through entry.
    float height=radius-R;
    float lower=day*(1-smoothstep(12,85,height));
    float veil=saturate(1-tr.b);
    float grazing=smoothstep(.62,.995,veil);
    // Keep the bright ground-level horizon. As the air above the
    // observer thins, let the same optical path retain more blue.
    float thin=smoothstep(6,19,height);
    // Blue transmittance saturates across a broad arc near the
    // horizon. Retain the density gradient through that arc using
    // the elevation of each ray relative to the local horizontal.
    float elevationFade=smoothstep(-.065,.065,p/r);
    float pale=lerp(grazing,veil*veil*veil*(.40-.30*elevationFade),thin);
    // Long paths over terrain retain a small diffuse contribution
    // through shell entry. Fade continuously into the orbital response.
    float column=smoothstep(.04,.48,veil)*(1-smoothstep(.80,1,veil));
    // Fade toward zero at the geometric tangent. A transmittance
    // window alone also selects a second arc in the open sky.
    float terrainView=smoothstep(0,.14,rise/R);
    float residual=(day-lower)*.17*column*terrainView*(1-smoothstep(95,170,height));
    float scatterWeight=lower+residual;
    float diffuse=scatterWeight*(1-.9*smoothstep(.86,.999,nu));
    float3 tintAir=lerp(float3(.20,.53,1),float3(.80,.93,1),pale);
    float energy=air.b*lerp(10,9-thin*(2+elevationFade),grazing)*lerp(.6,1,smoothstep(1,15,distance));
    // Gentle shoulder for forward scattering. Never darken a solar glint.
    float skyEnergy=energy/(1+.36*energy);
    air=lerp(air,max(air,skyEnergy*tintAir),diffuse);
    // The game already warms distant terrain. Reduce the red light
    // remaining on long paths while retaining contrast close to the ship.
    float aerial=scatterWeight*smoothstep(.01,.75,veil);
    tr=lerp(tr,tr.bbb*.85,aerial);
    // Preserve more contrast in nearer relief. Keep the open sky and
    // optically thick horizon at the calibrated daylight intensity.
    float relief=lower*(1-smoothstep(.48,.94,veil))*smoothstep(.2,3,distance);
    if(ground || clipped) {
        air*=1-.16*relief;
        tr=lerp(tr,float3(1,1,1),.08*relief);
    }
    // Terrain tiles can sit slightly above the reference sphere. Avoid
    // flipping the surface grade at the exact intersection depth.
    if (clipped) weight*=smoothstep(.60,.96,distance/max(segment,.001));
    bool globe=ground && weight>0;
    float3 rgb=max(base.rgb,0);
    if (globe) {
        // Balance warm, sunlit terrain toward light sand. Preserve neutral
        // highlights and sky objects, and fade the correction at dusk.
        float warm=saturate((rgb.r-rgb.b)/max(rgb.r,0.001)*2.5);
        float tint=weight*day*warm*smoothstep(0.03,0.22,rgb.r);
        rgb.g+=tint*max(0,rgb.r-rgb.g)*0.34;
        rgb.r-=tint*max(0,rgb.r-rgb.b)*0.035;
        rgb.b+=tint*max(0,rgb.r-rgb.b)*0.28;
        // Lift high-albedo areas without replacing their surface texture.
        rgb*=1+0.012*tint+float3(0.04,0.07,0.15)*weight*day*smoothstep(0.42,0.85,min(rgb.r,min(rgb.g,rgb.b)));
    }
    float rock=lower*smoothstep(.8,10,distance)*saturate((rgb.r-rgb.b)/max(.001,rgb.r)*2);
    float luma=dot(rgb,float3(.24,.65,.11));
    rgb=lerp(rgb,luma*float3(1.04,1,.97),rock*.48);
    float3 surface=rgb*rgb*tr;
    if (globe) {
        // The stock globe can carry HDR highlights well into shadow.
        // Use solar elevation at the surface hit, not at shell entry.
        // Roll off bright terrain only, preserving dim night detail and
        // the independent twilight radiance above the surface.
        float elevation=dot(closest-rise*dir,sun.xyz)/R;
        float shadow=1-smoothstep(-.080,.065,elevation);
        float peak=max(surface.r,max(surface.g,surface.b));
        float excess=max(0,peak-.0225);
        surface*=rcp(1+weight*shadow*shadow*excess*12);

        // Balance only transmitted terrain. The ambient desert texture
        // remains orange at high gain even after direct light has gone.
        // Leave the twilight interval and additive sky radiance alone.
        float night=1-smoothstep(-.24,-.055,elevation);
        float remote=smoothstep(2.0,7.0,length(observer.xyz)/R);
        float sunlit=remote*smoothstep(.035,.32,elevation);
        float warmth=saturate((surface.r-surface.b)/max(surface.r,.000001)*2);
        float Y=dot(surface,float3(.2126,.7152,.0722));
        // Equal luminance, with just a little extra blue in deep shadow.
        float3 neutral=Y*float3(.96,1.01,1.019);
        surface=lerp(surface,neutral,weight*warmth*(.92*night+.32*sunlit));
    }
    float3 light=surface+air;
    float3 lit=sqrt(max(light,0));
    // Keep intermediate ranges from mixing red rock and blue air into purple.
    float valley=max(0,lerp(lit.r,lit.b,.54)-lit.g);
    lit.g+=scatterWeight*smoothstep(.07,.28,veil)*valley;
    if (globe) {
        // Warm globe textures can leave a magenta trough where blue
        // in-scattering replaces transmitted terrain near the horizon.
        float fill=max(0,lerp(lit.r,lit.b,.55)-lit.g);
        lit.g+=fill*weight*daylight*saturate(limb*1.16);
        lit=lerp(lit,dot(lit,float3(.24,.63,.13)),.32*haze*weight);
    }
    return float4(lerp(base.rgb,lit,observer.w),base.a);
}

// Compile independent programs so the baseline carries no extra LUT
// reads and the unified path contains no altitude-dependent grading.
float4 orbitPS(Varying v, out float z : SV_Depth) : SV_Target {
    return atmosphere(v,z,false);
}

Texture2D<float> terrainDepth : register(t6);
float opposition(float3 dir, bool isLunar) {
    // Opposition surge multiplier with 15..30 deg taper
    float phaseDeg = 114.59156 * asin(saturate(0.5 * length(sun.xyz + dir)));
    float taper = 1.0 - smoothstep(15.0, 30.0, phaseDeg);
    float4 p = isLunar ? float4(0.36, 4.0, 0.33, 0.65) : float4(0.17, 5.0, 0.08, 1.1);
    float pw = phaseDeg / p.y;
    float pu = phaseDeg / p.w;
    float opp = 1.0 + saturate(sun.w) * taper * (p.x / (1.0 + pw * pw) + p.z / (1.0 + pu * pu));

    return opp;
}

// At the lunar terminator the analytic sphere cannot distinguish lit relief
// from ambient-only albedo. Bound the additive bounce by a nearby night
// sample, reprojected into this eye. Reject sky and unrelated depth layers.
float3 lunarShine(float3 rgb,float3 n,float mu0,float t) {
    if (sourceA.w+sourceB.w<=0 || mu0>=.025 || ambient.x<=0) return rgb;
    float3 albedo=rgb;
    if (mu0>-.055) {
        float3 x=across.xyz, y=rowStep.xyz;
        float3 axis=cross(x,y);
        float det=dot(firstRay.xyz,axis);
        if (abs(det)<1e-8) return globeShine(rgb,n,mu0);
        uint w,h;
        source.GetDimensions(w,h);
        float footprint=t*max(length(x)/w,length(y)/h);
        float offset=clamp(.025+2*footprint,.025,.15);
        float3 refN=normalize(n-(mu0+offset)*sun.xyz);
        float3 p=refN-observer.xyz;
        float z=dot(p,axis)/det;
        if (z<=0 || dot(refN,p)>=0) return globeShine(rgb,n,mu0);
        float3 diff=p/z-firstRay.xyz;
        float2 q=float2(dot(diff,x)/dot(x,x),dot(diff,y)/dot(y,y));
        if (any(q<0) || any(q>=1)) return globeShine(rgb,n,mu0);
        int3 samplePx=int3(q*float2(w,h),0);
        float depth=airDepth.Load(samplePx);
        float expected=firstRay.w/z;
        if (depth<=0 || abs(depth-across.w-expected)>expected*(.012+3*footprint)/z+6e-8)
            return globeShine(rgb,n,mu0);
        float3 night=max(0,source.Load(samplePx).rgb);
        albedo=lerp(rgb,min(rgb,night),smoothstep(-.055,-.015,mu0));
    }
    float3 bounce=reflected(n,sourceA,fluxA.rgb)+reflected(n,sourceB,fluxB.rgb);
    return max(0,rgb+albedo*((bounce-ambient.y)/ambient.x)*(1-smoothstep(0,.025,mu0)));
}

float4 regolith(Varying v, out float z)
{
    z = 1.0;

    int3 px = int3(v.position.xy, 0);
    float4 src = source.Load(px);

    // Reconstruct ray and normalized direction
    float3 ray = firstRay.xyz + v.uv.x * across.xyz + v.uv.y * rowStep.xyz;
    float rayLen = length(ray);
    float3 dir = ray / max(rayLen, 1e-6);

    float depth=airDepth.Load(px);
    if (depth<=0) return src;
    bool isLunar = observer.w == -1 || observer.w == -3;
    // Same linear-light diffuse scale for the tiles and both globe meshes.
    float reflectance = isLunar ? .62 : 1;
    float opp=opposition(dir,isLunar);
    if(rowStep.w==65) {
        float tile=terrainDepth.Load(px);
        if(tile>0 && abs(tile-depth)<=max(1.3e-7,depth*2e-6)) {
            float d=firstRay.w*rayLen/max(depth-across.w,1e-10);
            float3 up=normalize(observer.xyz+d*dir);
            float incidence=dot(up,sun.xyz);
            // Match the globe on night terrain, using the tile material's own floor.
            if (isLunar && ambient.z>0 && incidence<0) {
                float3 bounce=reflected(up,sourceA,fluxA.rgb)+reflected(up,sourceB,fluxB.rgb);
                float night=1-smoothstep(-.055,0,incidence);
                src.rgb*=max(0,1+night*(bounce-ambient.w)/ambient.z);
            }
            // Keep the existing tile relief and cast shadows. Only lit
            // material receives the backscatter term. No additive glow.
            float lit=smoothstep(.015,.12,max(src.r,max(src.g,src.b)));
            float ls=clamp(1.35/max(.1,incidence-dot(up,dir)),.675,2.5);
            float response=lerp(1,ls,isLunar ? .65 : .35)*opp;
            float gain=lerp(1,reflectance*response,lit*smoothstep(0,.04,incidence));
            return float4(src.rgb*pow(gain,1.0/2.2),src.a);
        }
        if(observer.w<=-3) return src; // terrain only, no globe in this camera
    }
    // Robust ray-sphere intersection (unit sphere at origin, 1..200 radii)
    float3 o = observer.xyz;
    float b = dot(o, dir);
    float3 h = o - b * dir;
    float disc = 1.0 - dot(h, h);
    // The active Ashir mesh can already contain HDR spikes at its dark
    // silhouette before the bounce pass. Check the actual surface depth,
    // including mesh relief just outside the mathematical sphere.
    if (isLunar && dot(o,o)<4 && b<0 && abs(disc)<.06 && dot(h,sun.xyz)<-.03 &&
        max(src.r,max(src.g,src.b))>.01) {
        float distance=firstRay.w*rayLen/max(depth-across.w,1e-10);
        float3 surface=o+dir*distance;
        if (abs(length(surface)-1)<.006 && dot(surface,sun.xyz)<-.03) {
            uint w,hgt;
            source.GetDimensions(w,hgt);
            float2 inward=-float2(dot(h,across.xyz)/w,dot(h,rowStep.xyz)/hgt);
            int2 q=px.xy+int2(round(inward*(12/max(length(inward),1e-9))));
            if (all(q>=0) && all(q<int2(w,hgt))) {
                float nearDepth=airDepth.Load(int3(q,0));
                float3 nearby=max(0,source.Load(int3(q,0)).rgb);
                if (nearDepth>=depth*.95 && nearDepth<depth*1.5 &&
                    any(src.rgb>max(.01,1.6*nearby)) && max(src.r,src.b)>1.5*src.g)
                    src.rgb=nearby;
            }
        }
    }
    if (disc <= 0.0)
        return src;

    float t = -b - sqrt(disc);
    if (t <= 0.0)
        return src;

    // Match the front surface only. Allow mesh sag near the limb
    // and one D24 quantization step, independent of world scale.

    float mu = sqrt(disc);
    float tol = 0.004 / max(mu, 0.08);
    float expected = firstRay.w * rayLen / t;
    if (depth <= 0 || abs(depth - across.w - expected) > expected * tol / t + 6e-8)
        return src;

    float3 n = h - mu * dir;
    float mu0 = dot(n, sun.xyz);
    float3 prior=src.rgb;
    src.rgb=isLunar ? lunarShine(src.rgb,n,mu0,t) : globeShine(src.rgb,n,mu0);
    // On the full-scale mesh the depth tolerance at grazing incidence can
    // include the limb fringe. Retain its local scalar, fading the RGB
    // correction as the reconstructed normal becomes unreliable.
    if(isLunar && ambient.y>0) src.rgb=lerp(prior,src.rgb,smoothstep(.015,.13,mu));
    if (mu0 <= 0.0) return src;

    // Bounded Lommel-Seeliger correction relative to Lambert (stronger lunar)
    float lsRatio = clamp(1.35 / (mu0 + mu), 0.675, 2.5);
    float lsFactor = lerp(1.0, lsRatio, isLunar ? 0.65 : 0.35);

    // Gamma target. Fade the correction at the unlit boundary.
    float gain = lerp(1.0, reflectance * lsFactor * opp, smoothstep(0, 0.04, mu0));
    return float4(src.rgb * pow(gain, 1.0 / 2.2), src.a);
}
float4 unifiedPS(Varying v, out float z : SV_Depth) : SV_Target {
    // Mode 61 uses Far depth and the same ray packet in body radii.
    if (rowStep.w == 61 || rowStep.w == 65) return regolith(v,z);
    return atmosphere(v,z,true);
}
