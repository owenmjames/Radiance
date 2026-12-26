#include <epoxy/egl.h>
#include <epoxy/gl.h>
#include <cstdio>
#include <cmath>
#include <cstdlib>
#include "atmosphere/model.h"
using namespace atmosphere;
int main(){
 auto d=eglGetDisplay(EGL_DEFAULT_DISPLAY);
 if(!eglInitialize(d,nullptr,nullptr)||!eglBindAPI(EGL_OPENGL_API)) return 1;
 EGLint config[]={EGL_RENDERABLE_TYPE,EGL_OPENGL_BIT,EGL_SURFACE_TYPE,EGL_PBUFFER_BIT,EGL_NONE};
 EGLConfig cfg; EGLint count;
 if(!eglChooseConfig(d,config,&cfg,1,&count)||!count) return 2;
 EGLint attrs[]={EGL_CONTEXT_MAJOR_VERSION,4,EGL_CONTEXT_MINOR_VERSION,1,EGL_NONE};
 auto context=eglCreateContext(d,cfg,EGL_NO_CONTEXT,attrs);
 if(!eglMakeCurrent(d,EGL_NO_SURFACE,EGL_NO_SURFACE,context)) return 3;
 fprintf(stderr,"Precomputing on %s\n",glGetString(GL_RENDERER));
 std::vector<double> wavelengths,flux,ray,mie,ext,absorption,ground;
 // RGB spectral samples from Bruneton's Earth demo (see license).
 // Use its 300 DU absorption profile and normalize the incoming spectrum
 // at green. Reference wavelengths are 680, 550 and 440 nm.
 const int samples[]={440,550,680};
 const double sunlight[]={1.91198,1.8504,1.474};
 const double ozone[]={1.582e-26,3.5e-25,1.209e-25};
 for(int i=0;i<3;i++){
    int w=samples[i];
    wavelengths.push_back(w); flux.push_back(sunlight[i]/sunlight[1]);
    ray.push_back(1.24062e-6*pow(w*.001,-4));
    ext.push_back(.005328/1200); mie.push_back(ext.back()*.9);
    absorption.push_back(ozone[i]*(300.0*2.687e20/15000.0)); ground.push_back(.24);
 }
 Model m(wavelengths,flux,.004675,6360000,6460000,
   {{0,1,-1./8000,0,0}},ray,{{0,1,-1./1200,0,0}},mie,ext,.8,
   {{25000,0,0,1./15000,-2./3},{0,0,0,-1./15000,8./3}},absorption,ground,120*M_PI/180,1000,3,true,false);
 m.Init(4);
 FILE *out=fopen("N31.bin","wb"); if(!out)return 4;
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
 out=fopen("N31Sky.bin","wb"); if(!out)return 9;
 write(GL_TEXTURE_2D,m.irradiance_texture_,64*16);
 return fclose(out)!=0;
}
