#define COBJMACROS
#include <d3d11.h>
#include "bytecode.h"
#define API __declspec(dllexport)
#define DROP(p) do { if(p) { IUnknown_Release((IUnknown*)(p)); (p)=NULL; } } while(0)
#define TRY(x) do { HRESULT hr=(x); if(FAILED(hr)) return hr; } while(0)
int _fltused;
typedef struct {
    UINT w,h;
    ID3D11Texture2D *texture;
    ID3D11ShaderResourceView *srv;
    ID3D11RenderTargetView *rtv;
} Image;
typedef struct {
    Image levels[6],scratch;
    // Render thread only. The views retain the resources used as identity keys.
    ID3D11Texture2D *inputKey,*outputKey;
    ID3D11ShaderResourceView *inputView;
    ID3D11RenderTargetView *outputView;
    UINT w,h,shift,count;
    unsigned last;
} Chain;
typedef struct {
    ID3D11Device *device;
    ID3D11DeviceContext *dc,*immediate;
    ID3D11VertexShader *vs;
    Image flux;
    ID3D11PixelShader *meter,*prefilter,*down,*up,*mix,*hdr;
    ID3D11Buffer *constants;
    ID3D11SamplerState *sampler;
    ID3D11BlendState *add,*merge;
    Chain chains[3];
    unsigned frame;
} Context;
static Context ctx;
static float pendingWb[4] = {1.f, 1.f, 1.f, 0.f};
static LONG failure;
API void SetWhiteBalance(float r, float g, float b) {
    pendingWb[0] = r; pendingWb[1] = g; pendingWb[2] = b; pendingWb[3] = 0.f;
}
static void releaseChain(Chain *chain) {
    for(int i=0;i<6;i++) {
        Image *p=&chain->levels[i];
        DROP(p->srv); DROP(p->rtv); DROP(p->texture);
    }
    DROP(chain->inputView); DROP(chain->outputView);
    DROP(chain->scratch.texture); DROP(chain->scratch.rtv);
    *chain=(Chain){0};
}
static void cleanup(void) {
    for(int i=0;i<3;i++) releaseChain(&ctx.chains[i]);
    DROP(ctx.meter); DROP(ctx.flux.texture); DROP(ctx.flux.srv); DROP(ctx.flux.rtv);
    DROP(ctx.constants); DROP(ctx.add); DROP(ctx.merge); DROP(ctx.up); DROP(ctx.sampler);
    DROP(ctx.vs); DROP(ctx.prefilter); DROP(ctx.down); DROP(ctx.mix); DROP(ctx.hdr);
    DROP(ctx.dc); DROP(ctx.immediate); DROP(ctx.device);
    ctx=(Context){0};
}
static HRESULT init(ID3D11Device *d) {
    ctx.device=d;
    ID3D11Device_AddRef(d);
    ID3D11Device_GetImmediateContext(d,&ctx.immediate);
    TRY(ID3D11Device_CreateDeferredContext(d,0,&ctx.dc));
    TRY(ID3D11Device_CreateVertexShader(d,vertex,sizeof vertex,NULL,&ctx.vs));
    TRY(ID3D11Device_CreatePixelShader(d,extract,sizeof extract,NULL,&ctx.prefilter));
    TRY(ID3D11Device_CreatePixelShader(d,reduce,sizeof reduce,NULL,&ctx.down));
    TRY(ID3D11Device_CreatePixelShader(d,reconstruct,sizeof reconstruct,NULL,&ctx.up));
    TRY(ID3D11Device_CreatePixelShader(d,combine,sizeof combine,NULL,&ctx.mix));
    TRY(ID3D11Device_CreatePixelShader(d,shoulder,sizeof shoulder,NULL,&ctx.hdr));
    TRY(ID3D11Device_CreatePixelShader(d,solarMeter,sizeof solarMeter,NULL,&ctx.meter));
    D3D11_TEXTURE2D_DESC ft={.Width=1,.Height=1,.MipLevels=1,.ArraySize=1,.SampleDesc={1,0},
        .Format=DXGI_FORMAT_R16G16B16A16_FLOAT,.BindFlags=D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE};
    TRY(ID3D11Device_CreateTexture2D(d,&ft,NULL,&ctx.flux.texture));
    TRY(ID3D11Device_CreateRenderTargetView(d,(ID3D11Resource*)ctx.flux.texture,NULL,&ctx.flux.rtv));
    TRY(ID3D11Device_CreateShaderResourceView(d,(ID3D11Resource*)ctx.flux.texture,NULL,&ctx.flux.srv));
    D3D11_BUFFER_DESC bd={.ByteWidth=80,.Usage=D3D11_USAGE_DEFAULT,.BindFlags=D3D11_BIND_CONSTANT_BUFFER};
    TRY(ID3D11Device_CreateBuffer(d,&bd,NULL,&ctx.constants));
    D3D11_SAMPLER_DESC sd={.Filter=D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT,
        .AddressU=D3D11_TEXTURE_ADDRESS_CLAMP,.AddressV=D3D11_TEXTURE_ADDRESS_CLAMP,
        .AddressW=D3D11_TEXTURE_ADDRESS_CLAMP,.ComparisonFunc=D3D11_COMPARISON_NEVER,.MaxAnisotropy=1};
    TRY(ID3D11Device_CreateSamplerState(d,&sd,&ctx.sampler));
    D3D11_BLEND_DESC blend={0};
    blend.RenderTarget[0]=(D3D11_RENDER_TARGET_BLEND_DESC){TRUE,D3D11_BLEND_ONE,D3D11_BLEND_ONE,D3D11_BLEND_OP_ADD,
        D3D11_BLEND_ZERO,D3D11_BLEND_ONE,D3D11_BLEND_OP_ADD,7};
    TRY(ID3D11Device_CreateBlendState(d,&blend,&ctx.add));
    blend.RenderTarget[0].SrcBlend=D3D11_BLEND_BLEND_FACTOR;
    blend.RenderTarget[0].DestBlend=D3D11_BLEND_INV_BLEND_FACTOR;
    TRY(ID3D11Device_CreateBlendState(d,&blend,&ctx.merge));
    return S_OK;
}
static HRESULT pyramid(UINT w,UINT h,UINT shift,UINT count,Chain **out) {
    Chain *c=&ctx.chains[0];
    for(int i=0;i<3;i++) {
        Chain *p=&ctx.chains[i];
        if(p->w==w && p->h==h && p->shift==shift && p->count==count) {
            p->last=++ctx.frame; *out=p; return S_OK;
        }
        if(p->last<c->last) c=p;
    }
    releaseChain(c);
    D3D11_TEXTURE2D_DESC td={.MipLevels=1,.ArraySize=1,.Format=DXGI_FORMAT_R16G16B16A16_FLOAT,
        .SampleDesc={1,0},.Usage=D3D11_USAGE_DEFAULT,.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET};
    for(UINT i=0;i<count;i++) {
        Image *p=&c->levels[i];
        td.Width=p->w=max(1u,w>>(shift+i)); td.Height=p->h=max(1u,h>>(shift+i));
        TRY(ID3D11Device_CreateTexture2D(ctx.device,&td,NULL,&p->texture));
        TRY(ID3D11Device_CreateShaderResourceView(ctx.device,(ID3D11Resource*)p->texture,NULL,&p->srv));
        TRY(ID3D11Device_CreateRenderTargetView(ctx.device,(ID3D11Resource*)p->texture,NULL,&p->rtv));
    }
    c->w=w;c->h=h;c->count=count;c->shift=shift;c->last=++ctx.frame;
    *out=c;
    return S_OK;
}
static HRESULT draw(ID3D11Texture2D *tex,ID3D11Texture2D *output,ID3D11Device *device,UINT options,const float *sun,const float *wb) {
    if(ctx.device!=device) { cleanup(); TRY(init(device)); }
    D3D11_TEXTURE2D_DESC td;
    ID3D11Texture2D_GetDesc(tex,&td);
    if((td.Format!=DXGI_FORMAT_R16G16B16A16_FLOAT && td.Format!=DXGI_FORMAT_R16G16B16A16_TYPELESS)
         || td.SampleDesc.Count!=1 || td.ArraySize!=1) return E_INVALIDARG;
    UINT count=3+((options>>26)&3), shift=1+((options>>25)&1);
    Chain *chain=NULL;
    TRY(pyramid(td.Width,td.Height,shift,count,&chain));
    D3D11_SHADER_RESOURCE_VIEW_DESC sd={.Format=DXGI_FORMAT_R16G16B16A16_FLOAT,.ViewDimension=D3D11_SRV_DIMENSION_TEXTURE2D};
    sd.Texture2D.MipLevels=1;
    D3D11_RENDER_TARGET_VIEW_DESC rd={.Format=sd.Format,.ViewDimension=D3D11_RTV_DIMENSION_TEXTURE2D};

    if(output) {
        D3D11_TEXTURE2D_DESC out;
        ID3D11Texture2D_GetDesc(output,&out);
        if(output==tex || out.Width!=td.Width || out.Height!=td.Height ||
           out.SampleDesc.Count!=1 || out.ArraySize!=1 || !(options&(1<<28))) return E_INVALIDARG;
    }
    if(chain->inputKey!=tex) {
        DROP(chain->inputView);
        TRY(ID3D11Device_CreateShaderResourceView(device,(ID3D11Resource*)tex,&sd,&chain->inputView));
        chain->inputKey=tex;
    }
    ID3D11Texture2D *result=output?output:tex;
    if(chain->outputKey!=result) {
        DROP(chain->outputView);
        TRY(ID3D11Device_CreateRenderTargetView(device,(ID3D11Resource*)result,&rd,&chain->outputView));
        chain->outputKey=result;
    }
    ID3D11ShaderResourceView **src=&chain->inputView;
    ID3D11RenderTargetView **dst=&chain->outputView;
    int hdr=options&(1<<28);
    Image *scratch=&chain->scratch;
    if(hdr && !output && !scratch->texture) {
        D3D11_TEXTURE2D_DESC work={.Width=td.Width,.Height=td.Height,.MipLevels=1,.ArraySize=1,
            .Format=sd.Format,.SampleDesc={1,0},.Usage=D3D11_USAGE_DEFAULT,.BindFlags=D3D11_BIND_RENDER_TARGET};
        TRY(ID3D11Device_CreateTexture2D(device,&work,NULL,&scratch->texture));
        TRY(ID3D11Device_CreateRenderTargetView(device,(ID3D11Resource*)scratch->texture,NULL,&scratch->rtv));
    }
    ID3D11DeviceContext *dc=ctx.dc;
    ID3D11DeviceContext_IASetPrimitiveTopology(dc,D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    ID3D11DeviceContext_VSSetShader(dc,ctx.vs,NULL,0);
    ID3D11DeviceContext_PSSetConstantBuffers(dc,0,1,&ctx.constants);
    ID3D11DeviceContext_PSSetSamplers(dc,0,1,&ctx.sampler);
    float settings[20]={0,0,(options&255)/255.f,((options>>8)&255)/255.f,((options>>16)&255)/255.f,(float)((options>>24)&1),0,0,
        0,0,0,0,0,0,0,0,wb[0],wb[1],wb[2],0};
    settings[3]=max(0.005f,settings[3]);
    if(hdr && sun) {
        for(int j=0;j<8;j++) settings[8+j]=sun[j];
        D3D11_VIEWPORT one={0,0,1,1,0,1};
        ID3D11DeviceContext_RSSetViewports(dc,1,&one);
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)ctx.constants,0,NULL,settings,0,0);
        ID3D11DeviceContext_PSSetShaderResources(dc,1,1,src);
        ID3D11DeviceContext_OMSetRenderTargets(dc,1,&ctx.flux.rtv,NULL);
        ID3D11DeviceContext_PSSetShader(dc,ctx.meter,NULL,0);
        ID3D11DeviceContext_Draw(dc,3,0);
    }
    // Reuse each finer target as the destination of a weighted merge.
    // Normalize the weights for every configured pyramid depth.
    const float weights[6]={.04f,.14f,.17f,.22f,.23f,.20f};
    float total=weights[count-1];
    for(UINT i=0;i<2*count;i++) {
        int final=i==2*count-1, up=i>=count;
        UINT level=up?2*count-1-i:i;
        Image *input=up?&chain->levels[level]:(i?&chain->levels[i-1]:NULL);
        Image *p=final?NULL:&chain->levels[up?level-1:level];
        ID3D11RenderTargetView *target=p?p->rtv:(hdr && !output)?scratch->rtv:*dst;
        D3D11_VIEWPORT vp={0,0,(float)(p?p->w:td.Width),(float)(p?p->h:td.Height),0,1};
        ID3D11DeviceContext_RSSetViewports(dc,1,&vp);
        // The first ascent writes the texture sampled on the last descent.
        if(i==count) {
            ID3D11ShaderResourceView *empty=NULL;
            ID3D11DeviceContext_PSSetShaderResources(dc,0,1,&empty);
        }
        ID3D11DeviceContext_OMSetRenderTargets(dc,1,&target,NULL);
        if (!final) {
            settings[0]=1.f/(input?input->w:td.Width);
            settings[1]=1.f/(input?input->h:td.Height);
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)ctx.constants,0,NULL,settings,0,0);
        } else if (hdr) {
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)ctx.constants,0,NULL,settings,0,0);
        }
        ID3D11DeviceContext_PSSetShaderResources(dc,0,1,input?&input->srv:src);
        ID3D11DeviceContext_PSSetShader(dc,final?(hdr?ctx.hdr:ctx.mix):up?ctx.up:i?ctx.down:ctx.prefilter,NULL,0);
        if(final && hdr) {
            if(sun) ID3D11DeviceContext_PSSetShaderResources(dc,2,1,&ctx.flux.srv);
            ID3D11DeviceContext_PSSetShaderResources(dc,1,1,src);
            ID3D11DeviceContext_OMSetBlendState(dc,NULL,NULL,~0u);
        }
        else if(final) ID3D11DeviceContext_OMSetBlendState(dc,ctx.add,NULL,~0u);
        else if(up) {
            float f=total/(total+weights[level-1]);
            float blend[4]={f,f,f,f};
            total+=weights[level-1];
            ID3D11DeviceContext_OMSetBlendState(dc,ctx.merge,blend,~0u);
        }
        ID3D11DeviceContext_Draw(dc,3,0);
    }
    if(hdr && !output) {
        ID3D11ShaderResourceView *nullView=NULL;
        ID3D11DeviceContext_PSSetShaderResources(dc,1,1,&nullView);
        ID3D11DeviceContext_OMSetRenderTargets(dc,0,NULL,NULL);
        ID3D11DeviceContext_CopySubresourceRegion(dc,(ID3D11Resource*)tex,0,0,0,0,(ID3D11Resource*)scratch->texture,0,NULL);
    }
    ID3D11CommandList *list=NULL;
    TRY(ID3D11DeviceContext_FinishCommandList(dc,FALSE,&list));
    ID3D11DeviceContext_ExecuteCommandList(ctx.immediate,list,TRUE);
    DROP(list);
    return S_OK;
}
// Unity queues this directly between the stock grade and the output blit.
// A retained texture reference lives until the render thread consumes it.
API void RetainBloom(ID3D11Texture2D *tex) { ID3D11Texture2D_AddRef(tex); }
API void ReleaseBloom(ID3D11Texture2D *tex) { ID3D11Texture2D_Release(tex); }
API LONG BloomStatus(void) {return __atomic_load_n(&failure,__ATOMIC_ACQUIRE);}
// Packet lifetime follows the queued Unity render event, including the
// texture reference. Never read sun coordinates from a later game frame.
typedef struct { ID3D11Texture2D *image,*output; int hasSun; float sun[8],wb[3]; } SolarFrame;
// Both Unity targets remain alive until the render thread finishes the packet.
API SolarFrame *SceneQueue(ID3D11Texture2D *tex,ID3D11Texture2D *output,const float *sun) {
    if(!tex || tex==output) return NULL;
    SolarFrame *p=HeapAlloc(GetProcessHeap(),0,sizeof *p);
    if(p) {
        RetainBloom(tex); p->image=tex;
        if(output) RetainBloom(output);
        p->output=output;
        // Snapshot the gain alongside the disk so a later eye/frame cannot overwrite it.
        for(int i=0;i<3;i++) p->wb[i]=pendingWb[i];
        p->hasSun=sun!=NULL;
        if(sun) for(int i=0;i<8;i++) p->sun[i]=sun[i];
    }
    return p;
}
API SolarFrame *SolarQueue(ID3D11Texture2D *tex,const float *sun) {
    return SceneQueue(tex,NULL,sun);
}
API void SolarCancel(SolarFrame *p) {
    if(p->output) ReleaseBloom(p->output);
    ReleaseBloom(p->image);
    HeapFree(GetProcessHeap(),0,p);
}
static void render(int options,ID3D11Texture2D *tex) {
    SolarFrame *packet=(options&(1<<29)) ? (SolarFrame*)tex : NULL;
    if(packet) tex=packet->image;
    if (!tex) {cleanup();__atomic_store_n(&failure,0,__ATOMIC_RELEASE);return;}
    if (BloomStatus()>=0) {
        ID3D11Device *device=NULL;
        const float neutral[3]={1,1,1};
        ID3D11Texture2D_GetDevice(tex,&device);
        HRESULT hr=draw(tex,packet?packet->output:NULL,device,options,packet && packet->hasSun?packet->sun:NULL,packet?packet->wb:neutral);
        DROP(device);
        if(FAILED(hr)) {cleanup();__atomic_store_n(&failure,hr,__ATOMIC_RELEASE);}
        else if (!BloomStatus()) __atomic_store_n(&failure,1,__ATOMIC_RELEASE);
    }
    if(packet) SolarCancel(packet); else ReleaseBloom(tex);
}
API void *BloomCallback(void) {return (void*)render;}
#include "Orbit.h"
