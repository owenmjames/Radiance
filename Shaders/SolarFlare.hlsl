// Sensor coordinates relative to the optical axis, in image heights.
// incident is the exposed linear RGB integral over the *visible* solar disk,
// normalized by the area of the whole disk. Keep occultation ahead of glare.
// Shared with tools/flare. Use the common HLSL / GLSL subset here.
float ghostStop(float2 q, float size, float edge) {
    float2 a=abs(q);
    float d=max(max(a.x,a.y),0.70710678*(a.x+a.y))/size;
    return (1.0-smoothstep(1.0-edge,1.0,d))*(0.42+0.58*d*d);
}
float3 solarFlare(float2 p, float2 star, float radius, float3 incident,
                  float glareGain, float ghostGain, float raysGain) {
    float2 q=p-star;
    float r=length(q);
    float t=r/max(radius,0.0001);
    float u=dot(star,star);
    float falloff=1.0/(1.0+1.6*u);
    // Finite disk core and veiling glare. No extra opaque disk.
    float veil=1.45/(1.0+0.58*t*t)+0.067/(1.0+33.0*r*r);
    float beams=0.0;
    // Four opposed pairs from the aperture. Broaden at the base.
    float2 axis=float2(0.975897,0.218230);
    for(int i=0;i<4;++i) {
        float d=dot(q,axis)/(0.0021+0.014*r+0.095*radius);
        beams+=1.0/(1.0+d*d);
        axis=0.70710678*float2(axis.x-axis.y,axis.x+axis.y);
    }
    beams*=0.15/(1.0+0.055*t*t)*exp(-4.0*r);
    float3 glare=incident*(glareGain*veil+raysGain*beams);
    // Defocused internal reflections. Suppress ghosts near axial alignment.
    float3 ghosts=float3(0.33,0.68,0.88)*ghostStop(p+star*0.69,0.058,0.32);
    ghosts+=float3(0.35,0.85,0.59)*ghostStop(p+star*0.32,0.013,0.53);
    ghosts+=float3(0.74,0.34,0.15)*ghostStop(p-star*0.43,0.032,0.62);
    float ring=length(p+star*1.19);
    float3 shift=(ring-float3(0.108,0.113,0.117))*140.0;
    ghosts+=0.38*exp(-shift*shift)*(1.0-smoothstep(0.0,0.21,abs(ring-0.11)));
    return falloff*(glare+incident*ghosts*(0.046*ghostGain*smoothstep(0.002,0.08,u)));
}
