// The Unity texture is retained for this handle's lifetime. Queued frames
// keep their own reference so a resize or shutdown cannot free a pending draw.
typedef struct Orbit {
    struct Orbit *terrain;
    LONG refs,error;
    ID3D11Texture2D *world,*copy,*depthSource,*depthCopy;
    ID3D11DeviceContext *dc,*immediate;
    ID3D11VertexShader *vs;
    ID3D11PixelShader *ps,*unified;
    ID3D11Buffer *params, *bodyAtmo;
    ID3D11SamplerState *sampler;
    ID3D11ShaderResourceView *view,*tr,*scatter,*sky,*depthView,*albedoView,*miePhase;
    ID3D11Texture2D *albedoSource,*albedoCopy;
    ID3D11RenderTargetView *target;
    ID3D11DepthStencilView *depth;
    ID3D11DepthStencilState *test;
    UINT width,height;
} Orbit;
// Only Unity's main thread queues frames and replaces programs. Each queued
// draw owns the selected shader until its render callback or cancellation.
typedef struct { Orbit *o; ID3D11PixelShader *program; float data[40]; } OrbitFrame;
API HRESULT OrbitReload(Orbit *o, const unsigned char *code, int bytes) {
    if (!o) return E_INVALIDARG;
    if (!code && !bytes) { code=unifiedPS; bytes=sizeof unifiedPS; }
    if (!code || bytes<32 || bytes>262144 || code[0]!='D' || code[1]!='X' ||
        code[2]!='B' || code[3]!='C' || ((const UINT*)code)[6]!=(UINT)bytes) return E_INVALIDARG;
    ID3D11Device *dev=NULL;
    ID3D11Texture2D_GetDevice(o->world,&dev);
    ID3D11PixelShader *next=NULL;
    HRESULT hr=ID3D11Device_CreatePixelShader(dev,code,bytes,NULL,&next);
    DROP(dev);
    if (FAILED(hr)) return hr;
    DROP(o->unified);
    o->unified=next;
    return S_OK;
}
API void OrbitRelease(Orbit *o) {
    if(!o || InterlockedDecrement(&o->refs)) return;
    OrbitRelease(o->terrain);
    DROP(o->world); DROP(o->copy); DROP(o->vs); DROP(o->ps); DROP(o->unified); DROP(o->params); DROP(o->bodyAtmo);
    DROP(o->sampler); DROP(o->view); DROP(o->tr); DROP(o->sky); DROP(o->scatter); DROP(o->target);
    DROP(o->depthSource); DROP(o->depthCopy); DROP(o->depthView);
    DROP(o->albedoSource); DROP(o->albedoCopy); DROP(o->albedoView);
    DROP(o->miePhase);
    DROP(o->test); DROP(o->depth);
    DROP(o->dc); DROP(o->immediate);
    HeapFree(GetProcessHeap(),0,o);
}
static HRESULT orbitDepth(Orbit *o, ID3D11Device *dev, IUnknown *resource) {
    static const GUID textureId={0x6f15aaf2,0xd208,0x4e89,{0x9a,0xb4,0x48,0x95,0x35,0xd3,0x4f,0x9c}};
    static const GUID viewId={0x9fdac92a,0x1876,0x48c3,{0xaf,0xad,0x25,0xb9,0x4f,0x84,0xa9,0xb6}};
    ID3D11Texture2D *tex=NULL;
    if(FAILED(IUnknown_QueryInterface(resource,&textureId,(void**)&tex))) {
        ID3D11DepthStencilView *view=NULL;
        TRY(IUnknown_QueryInterface(resource,&viewId,(void**)&view));
        ID3D11Resource *res=NULL;
        ID3D11DepthStencilView_GetResource(view,&res);
        DROP(view);
        HRESULT q=ID3D11Resource_QueryInterface(res,&textureId,(void**)&tex);
        DROP(res); TRY(q);
    }
    D3D11_TEXTURE2D_DESC td;
    ID3D11Texture2D_GetDesc(tex,&td);
    D3D11_DEPTH_STENCIL_VIEW_DESC desc={.ViewDimension=D3D11_DSV_DIMENSION_TEXTURE2D};
    switch(td.Format){
        case DXGI_FORMAT_R24G8_TYPELESS: case DXGI_FORMAT_D24_UNORM_S8_UINT: desc.Format=DXGI_FORMAT_D24_UNORM_S8_UINT; break;
        case DXGI_FORMAT_R32_TYPELESS: case DXGI_FORMAT_D32_FLOAT: desc.Format=DXGI_FORMAT_D32_FLOAT; break;
        case DXGI_FORMAT_R32G8X24_TYPELESS: case DXGI_FORMAT_D32_FLOAT_S8X24_UINT: desc.Format=DXGI_FORMAT_D32_FLOAT_S8X24_UINT; break;
        case DXGI_FORMAT_R16_TYPELESS: case DXGI_FORMAT_D16_UNORM: desc.Format=DXGI_FORMAT_D16_UNORM; break;
        default: DROP(tex); return E_INVALIDARG;
    }
    if(td.Width!=o->width || td.Height!=o->height || td.SampleDesc.Count!=1 || td.ArraySize!=1 ||
        !(td.BindFlags&D3D11_BIND_DEPTH_STENCIL)) { DROP(tex); return E_INVALIDARG; }
    HRESULT result=ID3D11Device_CreateDepthStencilView(dev,(ID3D11Resource*)tex,&desc,&o->depth);
    if(FAILED(result)){ DROP(tex); return result; }
    o->depthSource=tex;
    D3D11_SHADER_RESOURCE_VIEW_DESC sr={.ViewDimension=D3D11_SRV_DIMENSION_TEXTURE2D};
    sr.Texture2D.MipLevels=1;
    switch(desc.Format){
        case DXGI_FORMAT_D24_UNORM_S8_UINT: td.Format=DXGI_FORMAT_R24G8_TYPELESS; sr.Format=DXGI_FORMAT_R24_UNORM_X8_TYPELESS; break;
        case DXGI_FORMAT_D32_FLOAT: td.Format=DXGI_FORMAT_R32_TYPELESS; sr.Format=DXGI_FORMAT_R32_FLOAT; break;
        case DXGI_FORMAT_D32_FLOAT_S8X24_UINT: td.Format=DXGI_FORMAT_R32G8X24_TYPELESS; sr.Format=DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS; break;
        default: td.Format=DXGI_FORMAT_R16_TYPELESS; sr.Format=DXGI_FORMAT_R16_UNORM;
    }
    td.BindFlags=D3D11_BIND_SHADER_RESOURCE;
    td.Usage=D3D11_USAGE_DEFAULT; td.MiscFlags=0; td.CPUAccessFlags=0;
    TRY(ID3D11Device_CreateTexture2D(dev,&td,NULL,&o->depthCopy));
    TRY(ID3D11Device_CreateShaderResourceView(dev,(ID3D11Resource*)o->depthCopy,&sr,&o->depthView));
    D3D11_DEPTH_STENCIL_DESC test={.DepthEnable=TRUE,.DepthWriteMask=D3D11_DEPTH_WRITE_MASK_ZERO,
        .DepthFunc=D3D11_COMPARISON_GREATER_EQUAL};
    return ID3D11Device_CreateDepthStencilState(dev,&test,&o->test);
}
static HRESULT orbitSetup(Orbit *o, ID3D11Device *dev, const unsigned char *tables) {
    D3D11_TEXTURE2D_DESC td;
    ID3D11Texture2D_GetDesc(o->world,&td);
    if(td.SampleDesc.Count!=1 || td.ArraySize!=1 || td.MipLevels!=1) return E_INVALIDARG;
    DXGI_FORMAT format=DXGI_FORMAT_R16G16B16A16_FLOAT;
    if(!tables && (td.Format==DXGI_FORMAT_R8G8B8A8_UNORM || td.Format==DXGI_FORMAT_R8G8B8A8_TYPELESS))
        format=DXGI_FORMAT_R8G8B8A8_UNORM;
    else if(!tables && (td.Format==DXGI_FORMAT_B8G8R8A8_UNORM || td.Format==DXGI_FORMAT_B8G8R8A8_TYPELESS))
        format=DXGI_FORMAT_B8G8R8A8_UNORM;
    else if(td.Format!=format && td.Format!=DXGI_FORMAT_R16G16B16A16_TYPELESS) return E_INVALIDARG;
    o->width=td.Width; o->height=td.Height;
    ID3D11Device_GetImmediateContext(dev,&o->immediate);
    TRY(ID3D11Device_CreateDeferredContext(dev,0,&o->dc));
    TRY(ID3D11Device_CreateVertexShader(dev,vertex,sizeof vertex,NULL,&o->vs));
    TRY(ID3D11Device_CreatePixelShader(dev,orbitPS,sizeof orbitPS,NULL,&o->ps));
    TRY(ID3D11Device_CreatePixelShader(dev,unifiedPS,sizeof unifiedPS,NULL,&o->unified));
    D3D11_BUFFER_DESC bd={.ByteWidth=160,.Usage=D3D11_USAGE_DEFAULT,.BindFlags=D3D11_BIND_CONSTANT_BUFFER};
    TRY(ID3D11Device_CreateBuffer(dev,&bd,NULL,&o->params));
    const float defaultAtmo[12]={6360.f,6460.f,100.f,1282000.f, 0.72f,0.451432f,0.18905f,1.f, 1.f,0.f,0.f,0.f};
    D3D11_BUFFER_DESC ab={.ByteWidth=48,.Usage=D3D11_USAGE_DEFAULT,.BindFlags=D3D11_BIND_CONSTANT_BUFFER};
    D3D11_SUBRESOURCE_DATA atmoInit={defaultAtmo,0,0};
    TRY(ID3D11Device_CreateBuffer(dev,&ab,&atmoInit,&o->bodyAtmo));
    D3D11_SAMPLER_DESC sd={.Filter=D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT,
        .AddressU=D3D11_TEXTURE_ADDRESS_CLAMP,.AddressV=D3D11_TEXTURE_ADDRESS_CLAMP,
        .AddressW=D3D11_TEXTURE_ADDRESS_CLAMP,.ComparisonFunc=D3D11_COMPARISON_NEVER,.MaxAnisotropy=1};
    TRY(ID3D11Device_CreateSamplerState(dev,&sd,&o->sampler));
    D3D11_RENDER_TARGET_VIEW_DESC rd={.Format=format,.ViewDimension=D3D11_RTV_DIMENSION_TEXTURE2D};
    TRY(ID3D11Device_CreateRenderTargetView(dev,(ID3D11Resource*)o->world,&rd,&o->target));
    td.Format=rd.Format; td.Usage=D3D11_USAGE_DEFAULT; td.MiscFlags=0; td.CPUAccessFlags=0;
    td.BindFlags=D3D11_BIND_SHADER_RESOURCE;
    TRY(ID3D11Device_CreateTexture2D(dev,&td,NULL,&o->copy));
    TRY(ID3D11Device_CreateShaderResourceView(dev,(ID3D11Resource*)o->copy,NULL,&o->view));
    if(!tables) return S_OK;
    td.Width=256; td.Height=64; td.Usage=D3D11_USAGE_IMMUTABLE;
    D3D11_SUBRESOURCE_DATA initData={tables,256*8,0};
    ID3D11Texture2D *tr=NULL;
    TRY(ID3D11Device_CreateTexture2D(dev,&td,&initData,&tr));
    HRESULT result=ID3D11Device_CreateShaderResourceView(dev,(ID3D11Resource*)tr,NULL,&o->tr);
    DROP(tr); TRY(result);
    D3D11_TEXTURE3D_DESC vol={256,128,32,1,td.Format,D3D11_USAGE_IMMUTABLE,D3D11_BIND_SHADER_RESOURCE,0,0};
    initData.pSysMem=tables+256*64*8; initData.SysMemSlicePitch=256*128*8;
    ID3D11Texture3D *sc=NULL;
    TRY(ID3D11Device_CreateTexture3D(dev,&vol,&initData,&sc));
    result=ID3D11Device_CreateShaderResourceView(dev,(ID3D11Resource*)sc,NULL,&o->scatter);
    DROP(sc); TRY(result);
    td.Width=64; td.Height=16;
    initData.pSysMem=tables+8519680; initData.SysMemPitch=64*8; initData.SysMemSlicePitch=0;
    ID3D11Texture2D *sky=NULL;
    TRY(ID3D11Device_CreateTexture2D(dev,&td,&initData,&sky));
    result=ID3D11Device_CreateShaderResourceView(dev,(ID3D11Resource*)sky,NULL,&o->sky);
    DROP(sky); return result;
}
API HRESULT OrbitNewDepth(ID3D11Texture2D *tex,IUnknown *depth,const unsigned char *tables,int bytes,Orbit **out) {
    if(!tex || !depth || !tables || bytes!=8519680+8192 || !out) return E_INVALIDARG;
    *out=NULL;
    Orbit *o=HeapAlloc(GetProcessHeap(),HEAP_ZERO_MEMORY,sizeof *o);
    if(!o) return E_OUTOFMEMORY;
    o->refs=1; o->world=tex; RetainBloom(tex);
    ID3D11Device *dev=NULL;
    ID3D11Texture2D_GetDevice(tex,&dev);
    HRESULT result=orbitSetup(o,dev,tables);
    if(SUCCEEDED(result)) result=orbitDepth(o,dev,depth);
    DROP(dev);
    if(FAILED(result)) OrbitRelease(o); else *out=o;
    return result;
}
static HRESULT orbitAlbedo(Orbit *o, ID3D11Device *dev, ID3D11Texture2D *albedo) {
    D3D11_TEXTURE2D_DESC td;
    ID3D11Texture2D_GetDesc(albedo,&td);
    DXGI_FORMAT fmt=td.Format;
    if(fmt==DXGI_FORMAT_R16G16B16A16_TYPELESS) fmt=DXGI_FORMAT_R16G16B16A16_FLOAT;
    else if(fmt==DXGI_FORMAT_R8G8B8A8_TYPELESS) fmt=DXGI_FORMAT_R8G8B8A8_UNORM;
    else if(fmt==DXGI_FORMAT_B8G8R8A8_TYPELESS) fmt=DXGI_FORMAT_B8G8R8A8_UNORM;
    if(fmt!=DXGI_FORMAT_R16G16B16A16_FLOAT && fmt!=DXGI_FORMAT_R8G8B8A8_UNORM && fmt!=DXGI_FORMAT_B8G8R8A8_UNORM)
        return E_INVALIDARG;
    if(td.Width!=o->width || td.Height!=o->height || td.SampleDesc.Count!=1 || td.ArraySize!=1)
        return E_INVALIDARG;
    o->albedoSource=albedo;
    RetainBloom(albedo);
    td.Format=fmt; td.Usage=D3D11_USAGE_DEFAULT; td.MiscFlags=0; td.CPUAccessFlags=0;
    td.BindFlags=D3D11_BIND_SHADER_RESOURCE;
    TRY(ID3D11Device_CreateTexture2D(dev,&td,NULL,&o->albedoCopy));
    return ID3D11Device_CreateShaderResourceView(dev,(ID3D11Resource*)o->albedoCopy,NULL,&o->albedoView);
}
// Moon-only targets include separate LDR eye textures. No N31 LUTs needed.
API HRESULT MoonNew(ID3D11Texture2D *tex,IUnknown *depth,IUnknown *terrain,Orbit **out) {
    if(!tex || !depth || !out) return E_INVALIDARG;
    *out=NULL;
    Orbit *o=HeapAlloc(GetProcessHeap(),HEAP_ZERO_MEMORY,sizeof *o);
    if(!o) return E_OUTOFMEMORY;
    o->refs=1; o->world=tex; RetainBloom(tex);
    ID3D11Device *dev=NULL;
    ID3D11Texture2D_GetDevice(tex,&dev);
    HRESULT hr=orbitSetup(o,dev,NULL);
    if(SUCCEEDED(hr)) hr=orbitDepth(o,dev,depth);
    if(SUCCEEDED(hr) && terrain){
        Orbit *m=o->terrain=HeapAlloc(GetProcessHeap(),HEAP_ZERO_MEMORY,sizeof *m);
        if(!m) hr=E_OUTOFMEMORY;
        else {
            m->refs=1; m->width=o->width; m->height=o->height;
            hr=orbitDepth(m,dev,terrain);
        }
    }
    DROP(dev);
    if(FAILED(hr)) OrbitRelease(o); else *out=o;
    return hr;
}
API HRESULT MoonNewAlbedo(ID3D11Texture2D *tex,IUnknown *depth,IUnknown *terrain,ID3D11Texture2D *albedo,Orbit **out) {
    HRESULT hr=MoonNew(tex,depth,terrain,out);
    if(SUCCEEDED(hr) && albedo) {
        ID3D11Device *dev=NULL;
        ID3D11Texture2D_GetDevice(tex,&dev);
        hr=orbitAlbedo(*out,dev,albedo);
        DROP(dev);
        if(FAILED(hr)) { OrbitRelease(*out); *out=NULL; }
    }
    return hr;
}
API HRESULT OrbitSetAtmo(Orbit *o,const float *vals) {
    if(!o || !vals) return E_INVALIDARG;
    ID3D11Device *dev=NULL;
    ID3D11Texture2D_GetDevice(o->world,&dev);
    D3D11_BUFFER_DESC ab={.ByteWidth=48,.Usage=D3D11_USAGE_IMMUTABLE,.BindFlags=D3D11_BIND_CONSTANT_BUFFER};
    D3D11_SUBRESOURCE_DATA init={vals,0,0};
    ID3D11Buffer *next=NULL;
    HRESULT hr=ID3D11Device_CreateBuffer(dev,&ab,&init,&next);
    DROP(dev);
    if(FAILED(hr)) return hr;
    DROP(o->bodyAtmo);
    o->bodyAtmo=next;
    return S_OK;
}
API HRESULT OrbitSetMiePhase(Orbit *o,const float *rgba,int count) {
    if(!o || !rgba || count<=0 || count>1024) return E_INVALIDARG;
    ID3D11Device *dev=NULL;
    ID3D11Texture2D_GetDevice(o->world,&dev);
    D3D11_TEXTURE2D_DESC td={.Width=(UINT)count,.Height=1,.MipLevels=1,.ArraySize=1,
        .Format=DXGI_FORMAT_R32G32B32A32_FLOAT,.SampleDesc={1,0},
        .Usage=D3D11_USAGE_IMMUTABLE,.BindFlags=D3D11_BIND_SHADER_RESOURCE};
    D3D11_SUBRESOURCE_DATA init={rgba,(UINT)(count*16),0};
    ID3D11Texture2D *tex=NULL;
    HRESULT hr=ID3D11Device_CreateTexture2D(dev,&td,&init,&tex);
    ID3D11ShaderResourceView *srv=NULL;
    if(SUCCEEDED(hr)) {
        D3D11_SHADER_RESOURCE_VIEW_DESC sr={.Format=td.Format,.ViewDimension=D3D11_SRV_DIMENSION_TEXTURE2D};
        sr.Texture2D.MipLevels=1;
        hr=ID3D11Device_CreateShaderResourceView(dev,(ID3D11Resource*)tex,&sr,&srv);
    }
    DROP(tex); DROP(dev);
    if(FAILED(hr)) return hr;
    DROP(o->miePhase);
    o->miePhase=srv;
    return S_OK;
}
API LONG OrbitStatus(Orbit *o) {return __atomic_load_n(&o->error,__ATOMIC_ACQUIRE);}
API OrbitFrame *OrbitQueue40(Orbit *o,const float *data) {
    OrbitFrame *f=HeapAlloc(GetProcessHeap(),0,sizeof *f);
    if(!f) return NULL;
    InterlockedIncrement(&o->refs);
    f->o=o;
    f->program=data[3]<0 ? o->unified : o->ps;
    ID3D11PixelShader_AddRef(f->program);
    for(int i=0;i<40;i++) f->data[i]=data[i];
    return f;
}
API void OrbitCancel(OrbitFrame *f) {
    DROP(f->program); OrbitRelease(f->o); HeapFree(GetProcessHeap(),0,f);
}
static void orbitDraw(int unused,OrbitFrame *f) {
    Orbit *o=f->o;
    ID3D11DeviceContext *dc=o->dc;
    if(f->data[19]!=204) ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)o->copy,(ID3D11Resource*)o->world);
    if(f->data[19]-4*(int)(f->data[19]*.25f)>.5f)
        ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)o->depthCopy,(ID3D11Resource*)o->depthSource);
    ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)o->params,0,NULL,f->data,0,0);
    ID3D11DeviceContext_IASetPrimitiveTopology(dc,D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    ID3D11DeviceContext_VSSetShader(dc,o->vs,NULL,0);
    ID3D11DeviceContext_PSSetShader(dc,f->program,NULL,0);
    ID3D11Buffer *cbs[]={o->params, o->bodyAtmo};
    ID3D11DeviceContext_PSSetConstantBuffers(dc,1,2,cbs);
    ID3D11DeviceContext_PSSetSamplers(dc,0,1,&o->sampler);
    int mode=(int)(f->data[19]+.5f);
    Orbit *mask=(mode==65 || mode==193) ? o->terrain : NULL;
    if(mask) ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)mask->depthCopy,(ID3D11Resource*)mask->depthSource);
    ID3D11ShaderResourceView *albedo=(mode==189 || mode==193) ? o->albedoView : NULL;
    if(albedo) ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)o->albedoCopy,(ID3D11Resource*)o->albedoSource);
    ID3D11ShaderResourceView *views[]={o->view,NULL,o->tr,o->scatter,o->depthView,o->sky,mask?mask->depthView:NULL,albedo,o->miePhase};
    ID3D11DeviceContext_PSSetShaderResources(dc,0,9,views);
    ID3D11DeviceContext_OMSetRenderTargets(dc,1,&o->target,o->depth);
    ID3D11DeviceContext_OMSetDepthStencilState(dc,o->test,0);
    D3D11_VIEWPORT vp={0,0,(float)o->width,(float)o->height,0,1};
    ID3D11DeviceContext_RSSetViewports(dc,1,&vp);
    ID3D11DeviceContext_Draw(dc,3,0);
    ID3D11CommandList *list=NULL;
    HRESULT hr=ID3D11DeviceContext_FinishCommandList(dc,FALSE,&list);
    if(SUCCEEDED(hr)) ID3D11DeviceContext_ExecuteCommandList(o->immediate,list,TRUE);
    DROP(list);
    __atomic_store_n(&o->error,FAILED(hr)?hr:1,__ATOMIC_RELEASE);
    OrbitCancel(f);
}
API void *OrbitCallback(void) { return (void*)orbitDraw; }

// Camera command buffers can be skipped or replayed. Redeem each numeric
// ticket once. Cancelling a skipped ticket is safe after submission.
static SRWLOCK airLock=SRWLOCK_INIT;
static struct { UINT_PTR key; OrbitFrame *frame; } pendingAir[32];
static UINT_PTR airSeq;
static OrbitFrame *takeAir(UINT_PTR id) {
    unsigned i=id%32;
    OrbitFrame *f=NULL;
    AcquireSRWLockExclusive(&airLock);
    if(pendingAir[i].key==id){
        f=pendingAir[i].frame;
        pendingAir[i].frame=NULL;
    }
    ReleaseSRWLockExclusive(&airLock);
    return f;
}
API UINT_PTR AirReserve40(Orbit *o,const float *data){
    OrbitFrame *f=OrbitQueue40(o,data);
    if(!f) return 0;
    AcquireSRWLockExclusive(&airLock);
    UINT_PTR key=++airSeq;
    unsigned i=key%32;
    OrbitFrame *old=pendingAir[i].frame;
    pendingAir[i].key=key;
    pendingAir[i].frame=f;
    ReleaseSRWLockExclusive(&airLock);
    if(old) OrbitCancel(old);
    return key;
}
API void AirDiscard(UINT_PTR key){
    OrbitFrame *f=takeAir(key);
    if(f) OrbitCancel(f);
}
static void drawAirOnce(int event,UINT_PTR key){
    OrbitFrame *f=takeAir(key);
    if(f) orbitDraw(event,f);
}
API void *AirOnceCallback(void){return (void*)drawAirOnce;}
