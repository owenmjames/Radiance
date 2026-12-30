#include <epoxy/egl.h>
#include <epoxy/gl.h>
#include <cstdio>
#include <cmath>
#include <cstdlib>
#include <cstring>
#include "atmosphere/model.h"
using namespace atmosphere;
struct Profile {
  const char *name;
  const char *base_out;
  const char *sky_out;
  double bottom_m;
  double top_m;
  double ray_scale_m;
  double ray_factor;
  double ozone_du;
  double dust_scale_m;
  double dust_tau_550;
  double dust_angstrom;
  double dust_ssa[3];
  double mie_g;
  double ground_albedo[3];
  double sunlight[3];
};
int main(int argc, char **argv){
 const char *which = argc > 1 ? argv[1] : "n31";
 // Reference wavelengths are 440, 550 and 680 nm.
 // NOREN_STAR main-sequence M3.2V Planck blackbody (3350 K, L=0.01124 L_sun,
 // M~0.34 M_sun, giving 1.00 S_earth at N31's 0.10602 AU orbit).
 // Saharan-like mineral dust from tools/mie_phase.py n31
 // (r_eff=1.5 um, v_eff=0.4, n=1.52, k=0.0050/0.0025/0.0010; H=3.5 km, tau_550=0.09).
 const Profile n31 = {
   "N31", "N31.bin", "N31Sky.bin",
   6360000.0, 6460000.0,
   8000.0, 1.0, 300.0,
   3500.0, 0.09, -0.1361,
   {0.8471, 0.9260, 0.9717}, 0.7397,
   {0.16, 0.21, 0.26},
   {0.433, 1.00, 1.542}
 };
 // Telios thin CO2/dust atmosphere matching TeliosAtmoFix rebalance:
 //   atmo_airDensity_Divisor = 60 -> rho0 = 1.196/60 = 0.01993 kg/m^3 (Mars-like)
 //   atmo_airDensity_PowDivisor = 60000 -> H = 60000 / |ln(0.00055)| = 7994 m ~ 8.0 km
 //   CO2 Rayleigh scattering cross-section/mass ~ 1.51x air -> 0.0252x Earth beta_R
 //   Zero O2/O3 ozone; grey mineral dust from tools/mie_phase.py
 //   (r_eff=1.5 um, v_eff=0.3, n=1.52, k=0.0025/0.0022/0.0020; H=6 km, tau_550=0.045).
 //   Under the same M3.2V 3350 K NOREN_STAR spectrum.
 const Profile telios = {
   "Telios", "Telios.bin", "TeliosSky.bin",
   2703100.0, 2803100.0,
   8000.0, 0.0252, 0.0,
   6000.0, 0.045, -0.1741,
   {0.9092, 0.9317, 0.9453}, 0.7415,
   {0.135, 0.152, 0.124},
   {0.433, 1.00, 1.542}
 };
 const Profile *p = nullptr;
 if (strcmp(which, "n31") == 0) p = &n31;
 else if (strcmp(which, "telios") == 0) p = &telios;
 else { fprintf(stderr, "Unknown profile '%s' (expected 'n31' or 'telios')\n", which); return 10; }

 auto d=eglGetDisplay(EGL_DEFAULT_DISPLAY);
 if(!eglInitialize(d,nullptr,nullptr)||!eglBindAPI(EGL_OPENGL_API)) return 1;
 EGLint config[]={EGL_RENDERABLE_TYPE,EGL_OPENGL_BIT,EGL_SURFACE_TYPE,EGL_PBUFFER_BIT,EGL_NONE};
 EGLConfig cfg; EGLint count;
 if(!eglChooseConfig(d,config,&cfg,1,&count)||!count) return 2;
 EGLint attrs[]={EGL_CONTEXT_MAJOR_VERSION,4,EGL_CONTEXT_MINOR_VERSION,1,EGL_NONE};
 auto context=eglCreateContext(d,cfg,EGL_NO_CONTEXT,attrs);
 if(!eglMakeCurrent(d,EGL_NO_SURFACE,EGL_NO_SURFACE,context)) return 3;
 fprintf(stderr,"Precomputing %s on %s\n", p->name, glGetString(GL_RENDERER));
 std::vector<double> wavelengths,flux,ray,mie,ext,absorption,ground;
 // RGB spectral samples from Bruneton's Earth demo (see license).
 const int samples[]={440,550,680};
 const double ozone[]={1.582e-26,3.5e-25,1.209e-25};
 for(int i=0;i<3;i++){
    int w=samples[i];
    wavelengths.push_back(w); flux.push_back(p->sunlight[i]/p->sunlight[1]);
    ray.push_back(p->ray_factor*1.24062e-6*pow(w*.001,-4));
    double b_ext=(p->dust_tau_550/p->dust_scale_m)*pow(w/550.0,-p->dust_angstrom);
    ext.push_back(b_ext);
    mie.push_back(b_ext*p->dust_ssa[i]);
    absorption.push_back(ozone[i]*(p->ozone_du*2.687e20/15000.0));
    ground.push_back(p->ground_albedo[i]);
 }
 // Use the same 3-band Rayleigh/Mie extrapolation in the shader (logged below).
 fprintf(stderr,"%s R=%.1fkm T=%.1fkm H_ray=%.1fkm rayScale=%.4f O3=%.0fDU H_dust=%.1fkm tau550=%.3f g=%.2f\n",
   p->name, p->bottom_m*0.001, p->top_m*0.001, p->ray_scale_m*0.001, p->ray_factor,
   p->ozone_du, p->dust_scale_m*0.001, p->dust_tau_550, p->mie_g);
 // Same reference geometry as StellarDisk.Radius(T) / ReferenceDistance.
 // Both worlds orbit Noren at approximately the N31 reference distance.
 constexpr double temperature = 3350.0, sigma = 5.670374419e-8;
 const double angular_radius = std::asin(std::sqrt(1361.0 / sigma) / (temperature * temperature));
 fprintf(stderr, "Noren angular radius %.10f rad (diameter %.6f deg)\n",
         angular_radius, 360.0 * angular_radius / M_PI);
 Model m(wavelengths,flux,angular_radius,p->bottom_m,p->top_m,
   {{0,1,-1./p->ray_scale_m,0,0}},ray,{{0,1,-1./p->dust_scale_m,0,0}},mie,ext,p->mie_g,
   {{25000,0,0,1./15000,-2./3},{0,0,0,-1./15000,8./3}},absorption,ground,120*M_PI/180,1000,3,true,false);
 m.Init(4);
 FILE *out=fopen(p->base_out,"wb"); if(!out)return 4;
 auto write=[&](GLenum t,GLuint id,int n){
   glBindTexture(t,id);
   std::vector<unsigned short> data(n*4);
   glGetTexImage(t,0,GL_RGBA,GL_HALF_FLOAT,data.data());
   if(glGetError()!=GL_NO_ERROR)exit(5);
   for(auto v:data)if((v&0x7c00)==0x7c00)exit(6);
   if(fwrite(data.data(),2,data.size(),out)!=data.size())exit(7);
 };
 write(GL_TEXTURE_2D,m.transmittance_texture_,256*64);
 write(GL_TEXTURE_3D,m.scattering_texture_,256*128*32);
 if(fclose(out))return 8;
 out=fopen(p->sky_out,"wb"); if(!out)return 9;
 write(GL_TEXTURE_2D,m.irradiance_texture_,64*16);
 return fclose(out)!=0;
}
