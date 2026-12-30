int _fltused;
#define COBJMACROS
#include <d3d11.h>
#include <stdio.h>
#include "bytecode.h"
__declspec(dllimport) void SetWhiteBalance(float,float,float);
__declspec(dllimport) HRESULT OrbitReload(void*,const unsigned char*,int);
__declspec(dllimport) HRESULT OrbitSetMiePhase(void*,const float*,int);
__declspec(dllimport) HRESULT OrbitSetAtmo(void*,const float*);
__declspec(dllimport) void *SceneQueue(ID3D11Texture2D*,ID3D11Texture2D*,const float*);
__declspec(dllimport) void *SolarQueue(ID3D11Texture2D*,const float*);
__declspec(dllimport) void RetainBloom(ID3D11Texture2D*);
__declspec(dllimport) LONG BloomStatus(void);
__declspec(dllimport) void *BloomCallback(void);
#define CHECK(call) do { HRESULT h=(call); if(FAILED(h)) {printf("FAIL %d %lx\n",__LINE__,h);fflush(NULL);ExitProcess(1);} }while(0)
typedef unsigned short Half;
static unsigned char lut[8519680+8192];
__declspec(dllimport) HRESULT MoonNew(ID3D11Texture2D*,ID3D11Texture2D*,ID3D11Texture2D*,void**);
__declspec(dllimport) HRESULT OrbitNewDepth(ID3D11Texture2D*,ID3D11Texture2D*,unsigned char*,int,void**);
__declspec(dllimport) void *OrbitQueue40(void*,float*);
__declspec(dllimport) void *OrbitCallback(void);
__declspec(dllimport) LONG OrbitStatus(void*);
__declspec(dllimport) void OrbitRelease(void*);
__declspec(dllimport) UINT_PTR AirReserve40(void*,float*);
__declspec(dllimport) void AirDiscard(UINT_PTR);
__declspec(dllimport) void *AirOnceCallback(void);
static Half pixels[512][512][4];
#define SAMPLE(x,y,ch) ((Half*)((char*)m.pData+(y)*m.RowPitch))[4*(x)+(ch)]
// Compare every channel against the original in-place composite.
static void compareHDR(ID3D11DeviceContext *dc, ID3D11Texture2D *input,
    ID3D11Texture2D *output, ID3D11Texture2D *a, ID3D11Texture2D *b, int flags, float *sun) {
    void (*render)(int,void*)=BloomCallback();
    void *packet=SceneQueue(input,output,sun);
    if(!packet) ExitProcess(96);
    // Queue a second draw to exercise reuse and change the global WB before
    // either packet is consumed. Both must retain their original gains.
    void *second=SceneQueue(input,output,sun);
    if(!second) ExitProcess(96);
    SetWhiteBalance(.5f,.25f,1.f);
    render(flags|(1<<29),packet);
    render(flags|(1<<29),second);
    SetWhiteBalance(1.f,1.f,1.f);
    if(sun) render(flags|(1<<29),SolarQueue(input,sun));
    else { RetainBloom(input); render(flags,input); }
    if(BloomStatus()!=1) ExitProcess(97);
    ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)a,(ID3D11Resource*)input);
    ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)b,(ID3D11Resource*)output);
    D3D11_MAPPED_SUBRESOURCE m,n;
    CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)a,0,D3D11_MAP_READ,0,&m));
    CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)b,0,D3D11_MAP_READ,0,&n));
    for(int y=0;y<512;y++) for(int x=0;x<4096;x++)
        if(((char*)m.pData)[y*m.RowPitch+x]!=((char*)n.pData)[y*n.RowPitch+x]) ExitProcess(98);
    ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)a,0);
    ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)b,0);
}
void mainCRTStartup(void) {
    ID3D11Device *device=NULL;
    ID3D11DeviceContext *dc=NULL;
    CHECK(D3D11CreateDevice(NULL,D3D_DRIVER_TYPE_HARDWARE,NULL,0,NULL,0,D3D11_SDK_VERSION,&device,NULL,&dc));
    D3D11_TEXTURE2D_DESC td={.Width=512,.Height=512,.MipLevels=1,.ArraySize=1,.Format=DXGI_FORMAT_R16G16B16A16_TYPELESS,
        .SampleDesc={1,0},.Usage=D3D11_USAGE_DEFAULT,.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET};
    ID3D11Texture2D *tex,*staging;
    CHECK(ID3D11Device_CreateTexture2D(device,&td,NULL,&tex));
    ID3D11Texture2D *direct,*readback;
    CHECK(ID3D11Device_CreateTexture2D(device,&td,NULL,&direct));
    td.Format=DXGI_FORMAT_R16G16B16A16_FLOAT; td.BindFlags=0;td.Usage=D3D11_USAGE_STAGING;td.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    CHECK(ID3D11Device_CreateTexture2D(device,&td,NULL,&staging));
    CHECK(ID3D11Device_CreateTexture2D(device,&td,NULL,&readback));
    void (*render)(int,ID3D11Texture2D*)=BloomCallback();
    FILE *file=fopen("motion.bin","wb");
    if (!file) ExitProcess(9);
    for (int k=0;k<72;k++) {
        for(int y=0;y<512;y++)for(int x=0;x<512;x++){
            for(int c=0;c<3;c++) pixels[y][x][c]=(k!=1 && x>=56 && x<72 && y>=56 && y<72)?0x3c00:0x3000;
            if (k>=5) for(int c=0;c<3;c++) pixels[y][x][c]=x<64?0x3c00:0;
            if(k>=7) {
                int dx=x-(224+k-7),dy=y-256;
                for(int c=0;c<3;c++) pixels[y][x][c]=dx*dx+dy*dy<=52*52?0x3c00:0;
            }
            pixels[y][x][3]=0x3800;
        }
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
        ID3D11DeviceContext_IASetPrimitiveTopology(dc,D3D11_PRIMITIVE_TOPOLOGY_LINELIST);
        RetainBloom(tex);
        if(k>=7) render(184|(46<<8)|(140<<16)|(1<<24)|(3<<26),tex);
        else if(k>=5) render(184|(46<<8)|(140<<16)|(1<<24)|((k-3)<<26),tex);
        else render(184|(46<<8)|((k==2?0:70)<<16)|((k==3)<<24)|((k==4)<<25)|(1<<26),tex);
        if (BloomStatus()!=1) ExitProcess(6);
        D3D11_PRIMITIVE_TOPOLOGY topology;
        ID3D11DeviceContext_IAGetPrimitiveTopology(dc,&topology);
        if(topology!=D3D11_PRIMITIVE_TOPOLOGY_LINELIST) ExitProcess(4);
        ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
        D3D11_MAPPED_SUBRESOURCE m;
        CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
        if(k>=7) {
            Half row[321];
            for(int y=96;y<=416;y++) {
                for(int x=0;x<=320;x++) row[x]=SAMPLE((x+64+k-7),y,0);
                if(fwrite(row,2,321,file)!=321) ExitProcess(10);
            }
            ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
            continue;
        }
        int corner=SAMPLE(0,0,0),edge=SAMPLE(72,64,0),center=SAMPLE(64,64,0);
        printf("test %d: corner=%x edge=%x center=%x alpha=%x\n",k,corner,edge,center,SAMPLE(64,64,3));fflush(NULL);
        if(k>=5) {
            printf("white edge on black at 1, 8, 24, 48 px: %x %x %x %x\n", SAMPLE(64,64,0),SAMPLE(71,64,0),SAMPLE(87,64,0),SAMPLE(111,64,0));fflush(NULL);
            if (SAMPLE(64,64,3)!=0x3800 || SAMPLE(71,64,0)<=SAMPLE(87,64,0)) ExitProcess(7);
        }
        else if (SAMPLE(64,64,3)!=0x3800 || corner>0x3010 || (k==1||k==2 ? corner!=0x3000 || edge!=0x3000 : edge<=corner || center<=0x3c00)) ExitProcess(3);
        ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
    }
    fclose(file);
    for(int glow=0;glow<2;glow++) {
        Half values[]={0x3800,0x3c00,0x4000,0x4400};
        for(int y=0;y<512;y++) for(int x=0;x<512;x++)
            for(int c=0;c<3;c++) pixels[y][x][c]=values[x/128];
        // Missing red, green=0.09375 and blue=0.125. Expect red=0.03125.
        pixels[32][32][0]=0x7e00;
        pixels[32][32][1]=0x2e00;
        pixels[32][32][2]=0x3000;
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
        compareHDR(dc,tex,direct,staging,readback,184|(46<<8)|((glow*140)<<16)|(1<<24)|(3<<26)|(1<<28),NULL);
        ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
        D3D11_MAPPED_SUBRESOURCE m;
        CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
        int a=SAMPLE(64,64,0),b=SAMPLE(192,64,0),c=SAMPLE(320,64,0),d=SAMPLE(448,64,0);
        printf("HDR glow=%d %x %x %x %x\n",glow,a,b,c,d);fflush(NULL);
        if(BloomStatus()!=1 || SAMPLE(64,64,3)!=0x3800 || (!glow && a!=0x3800) ||
           (glow && SAMPLE(126,64,0)<=0x3800) || !(a<b && b<c && c<d && d==0x3c00)) ExitProcess(11);
        printf("limb %x %x %x\n",SAMPLE(32,32,0),SAMPLE(32,32,1),SAMPLE(32,32,2)); fflush(NULL);
        // Gamma round trips can differ by one half-float ULP under DXVK.
        if ((!glow && (SAMPLE(32,32,0)!=0x2800 || SAMPLE(32,32,1)<0x2dff || SAMPLE(32,32,1)>0x2e01 ||
                       SAMPLE(32,32,2)<0x2fff || SAMPLE(32,32,2)>0x3001)) ||
            SAMPLE(32,32,0)>=SAMPLE(32,32,1)) ExitProcess(12);
        ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
    }
    // An equally bright foreground object must not drive solar optics.
    int partial=0;
    for(int k=0;k<4;k++) {
        for(int y=0;y<512;y++) for(int x=0;x<512;x++) {
            int dx=x-256,dy=y-256,inside=dx*dx+dy*dy<=24*24;
            for(int c=0;c<3;c++) pixels[y][x][c]=!inside?0:k!=3?0x4900:c==0?0x4500:c==1?0x4000:0x3c00;
            pixels[y][x][3]=inside && (k>=2 || (k==1 && x<256))?0xbc00:0x3c00;
        }
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
        float params[8]={0,0,24.f/512,10,1,1,1,1};
        compareHDR(dc,tex,direct,staging,readback,(1<<28)|(1<<24)|(1<<26),params);
        ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
        D3D11_MAPPED_SUBRESOURCE m;
        CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
        int red=SAMPLE(320,256,0),green=SAMPLE(320,256,1),blue=SAMPLE(320,256,2);
        printf("solar %d %x %x %x alpha %x\n",k,red,green,blue,SAMPLE(256,256,3)); fflush(NULL);
        if(SAMPLE(256,256,3)!=0x3c00 || (!k && red) || (k==1 && !red) ||
           (k==2 && red<=partial) || (k==3 && !(red>green && green>blue))) ExitProcess(92);
        if(k==1) partial=red;
        ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
    }
    ID3D11Texture2D_Release(direct);
    ID3D11Texture2D_Release(readback);
    printf("Direct HDR matched all six reference buffers byte for byte\n");
    D3D11_TEXTURE2D_DESC dz={.Width=512,.Height=512,.MipLevels=1,.ArraySize=1,
        .Format=DXGI_FORMAT_R24G8_TYPELESS,.SampleDesc={1,0},.Usage=D3D11_USAGE_DEFAULT,
        .BindFlags=D3D11_BIND_DEPTH_STENCIL};
    ID3D11Texture2D *depth;
    static UINT depthData[512][512];
    // Reversed Z. A vertical strip representing a station at ~3km
    // crosses the limb. The remaining pixels contain sky or distant ground.
    for(int y=0;y<512;y++)for(int x=0;x<512;x++)
        depthData[y][x]=(x>=300 && x<320)?0x7fffff:0;
    D3D11_SUBRESOURCE_DATA initial={depthData,2048,0};
    CHECK(ID3D11Device_CreateTexture2D(device,&dz,&initial,&depth));
    {
        void *body=NULL;
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
        CHECK(MoonNew(tex,depth,NULL,&body));
        float disk[40]={0,0,1,.125f, 10,2,1,0, 1,1};
        disk[19]=204;
        void (*drawDisk)(int,void*)=OrbitCallback();
        drawDisk(0,OrbitQueue40(body,disk));
        ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
        D3D11_MAPPED_SUBRESOURCE m;
        CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
        // Clear sky, foreground strip across the star, and outside the disk.
        printf("solar depth %x %x %x %x %x status %d\n",SAMPLE(295,256,0),SAMPLE(295,256,3),SAMPLE(310,256,0),SAMPLE(310,256,3),SAMPLE(330,256,3),(int)OrbitStatus(body)); fflush(NULL);
        if(SAMPLE(295,256,0)!=0x4900 || SAMPLE(295,256,3)!=0xbc00 ||
           SAMPLE(310,256,0)!=0 || SAMPLE(310,256,3)!=0x3c00 ||
           SAMPLE(330,256,3)!=0x3c00 || OrbitStatus(body)!=1) ExitProcess(93);
        ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
        // Looking upward puts Noren below centre. Unity displays smaller
        // texture row numbers lower on the screen in the desktop HDR stack.
        disk[1]=-.24253563f; disk[2]=.9701425f; disk[3]=.04f;
        for(int y=0;y<512;y++) for(int x=0;x<512;x++)
            for(int c=0;c<4;c++) pixels[y][x][c]=c==3 ? 0x3c00 : 0;
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
        drawDisk(0,OrbitQueue40(body,disk));
        float optics[8]={0,-.25f,.04f,10,1,0,0,1};
        void *frame=SolarQueue(tex,optics);
        if(!frame) ExitProcess(94);
        render((1<<28)|(1<<29)|(1<<24)|(1<<26),(ID3D11Texture2D*)frame);
        ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
        CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
        if(SAMPLE(256,128,0)<0x3b00 || SAMPLE(290,128,0)<=SAMPLE(290,384,0) ||
           SAMPLE(290,128,0)==0 || SAMPLE(256,384,0)>=0x3800) ExitProcess(95);
        ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
        OrbitRelease(body);
        printf("solar off-centre tracking passed\n");
        printf("solar sphere and foreground depth passed\n");fflush(NULL);
    }
    if(GetEnvironmentVariableA("RADIANCE_OPTICS_ONLY",NULL,0)) ExitProcess(0);
    int telios=GetEnvironmentVariableA("RADIANCE_TELIOS_ONLY",NULL,0)!=0;
    FILE *tables=fopen(telios?"Telios.bin":"N31.bin","rb");
    if(!tables || fread(lut,1,8519680,tables)!=8519680) ExitProcess(13);
    fclose(tables);
    // Coupled dust lives in RGB. Check the vertical Beer-Lambert
    // transmission for N31 and its much stronger grazing extinction.
    const Half *tr=(Half*)lut;
    const int zenith[]={0x3ae4,0x3a60,0x399e};
    int mieTest=GetEnvironmentVariableA("RADIANCE_MIE_ONLY",NULL,0)!=0;
    if(!telios) for(int c=0;c<3;c++)
        if(tr[c]<zenith[c]-2 || tr[c]>zenith[c]+2) ExitProcess(67);
    if(!telios && (tr[255*4]<0x1500 || tr[255*4]>0x1508 ||
       tr[255*4+1]>=tr[255*4] || tr[255*4+2]>=tr[255*4+1])) ExitProcess(67);
    tables=fopen(telios?"TeliosSky.bin":"N31Sky.bin","rb");
    if(!tables || fread(lut+8519680,1,8192,tables)!=8192) ExitProcess(47);
    fclose(tables);
    void *orbit=NULL;
    if(SUCCEEDED(OrbitNewDepth(tex,depth,lut,64,&orbit))) ExitProcess(14);
    CHECK(OrbitNewDepth(tex,depth,lut,sizeof lut,&orbit));
    if(SUCCEEDED(OrbitReload(orbit,unifiedPS,sizeof unifiedPS-1)))ExitProcess(66);
    CHECK(OrbitReload(orbit,unifiedPS,sizeof unifiedPS));
    void (*sky)(int,void*)=OrbitCallback();
    if(mieTest) {
        float phase[256*4];
        tables=fopen(telios?"TeliosMie.bin":"N31Mie.bin","rb");
        if(!tables || fread(phase,1,sizeof phase,tables)!=sizeof phase) ExitProcess(112);
        fclose(tables);
        CHECK(OrbitSetMiePhase(orbit,phase,256));
        float r=telios?2703.1f:6360.f;
        float air[12]={r,r+100,100,200*r+10000,telios?.7415f:.7397f,
            telios?.406517f:.396235f,telios?.156297f:.144028f,0,0,.01380535f,1,0};
        CHECK(OrbitSetAtmo(orbit,air));
        // Scatter-only diagnostic. Parallel rays toward the star, one
        // blocked by the 1.5 km depth strip, one continuing into open sky.
        float data[40]={0,0,r+1,-1, 0,0,1,1, 0,0,1,.75f, 0,0,0,0, 0,0,0,25};
        int rgb[2][3];
        for(int mid=0;mid<=1;mid++) {
            data[19]=25+mid;
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
            sky(0,OrbitQueue40(orbit,data));
            ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
            D3D11_MAPPED_SUBRESOURCE m;
            CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
            for(int c=0;c<3;c++) {
                int blocked=SAMPLE(310,256,c), clear=SAMPLE(256,256,c);
                printf("Mie mid=%d channel=%d blocked=%x open=%x\n",mid,c,blocked,clear);
                fflush(NULL);
                rgb[mid][c]=blocked;
                if(!blocked || blocked>=0x3500 || (!mid && clear<=0x3400) ||
                   (mid && rgb[0][c]!=blocked)) ExitProcess(113);
            }
            ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
        }
        ExitProcess(0);
    }
    if(telios || GetEnvironmentVariableA("RADIANCE_N31_TWILIGHT",NULL,0)) {
        float air[12]={2703.1f,2803.1f,100,550620,.7415f,.406517f,.156297f,0,.025f,.01380535f,0,0};
        if(!telios) {
            air[0]=6360; air[1]=6460; air[3]=1282000;
            air[4]=.7397f; air[5]=.396235f; air[6]=.144028f;
            air[7]=air[8]=1;
        }
        CHECK(OrbitSetAtmo(orbit,air));
        // Both worlds can have terrain below the reference sphere.
        // Sample open sky and an empty pixel 1 degree below the tangent.
        // The station strip must still occlude the horizon haze.
        const float heights[]={.003f,4.f,16.914f,31.3f};
        for(int i=0;i<4;i++) {
            float r=air[0], h=heights[i];
            float ray[40]={0,0,r+h,-1, 0,0,1,1, 1,0,0,.75f, 0,0,0,0, 0,0,0,25};
            if(i==3) ray[19]+=.1142f; // Far can carry a globe offset before handoff.
            int green[2], blocked=0;
            for(int j=0;j<2;j++) {
                ray[10]=-__builtin_sqrtf(h*(2*r+h))/r+(j?-.017f:.0002f);
                ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
                sky(0,OrbitQueue40(orbit,ray));
                ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
                D3D11_MAPPED_SUBRESOURCE m;
                CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
                green[j]=SAMPLE(256,256,1);
                blocked=SAMPLE(310,256,1);
                ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
            }
            printf("%s h=%f tangent=%x gap=%x station=%x\n",telios?"Telios":"N31",h,green[0],green[1],blocked);
            fflush(NULL);
            if(!green[0] || abs(green[0]-green[1])>128 || blocked>=green[1]) ExitProcess(114);
        }
        // The station strip at x=310 gives the same 1.5 km path in both passes.
        // Feed identical pre-lit RGB. Only the old Far path should attenuate twice.
        float data[40]={0,0,air[0]+1.5f,-1, 1,0,0,1, 0,0,-1,.75f, 0,0,0,0, 0,0,0,1};
        for(int j=-10;j<=11;j++) {
            data[6]=j==11?.866025f:j*.01745f; // Include high daylight (60 degrees).
            data[4]=__builtin_sqrtf(1-data[6]*data[6]);
            int rgb[3][3];
            for(int i=0;i<3;i++) {
                data[19]=i==2?2:1;
                data[38]=i==1?1:0;
                for(int c=0;c<4;c++) pixels[256][310][c]=0x3400;
                ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
                sky(0,OrbitQueue40(orbit,data));
                ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
                D3D11_MAPPED_SUBRESOURCE m;
                CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
                for(int c=0;c<3;c++) rgb[i][c]=SAMPLE(310,256,c);
                ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
            }
            printf("%s mu=%f original Far=%x shared Far=%x Mid=%x\n",telios?"Telios":"N31",data[6],rgb[0][0],rgb[1][0],rgb[2][0]);
            fflush(NULL);
            for(int c=0;c<3;c++)
                if(!rgb[2][c] || rgb[1][c]!=rgb[2][c] || (j==0 && rgb[0][c]==rgb[1][c])) ExitProcess(111);
        }
        ExitProcess(0);
    }
    // Direct-only view, nadir at 760 km. At half a radius below the
    // horizon Bruneton's smoothstep gives 5/32 of grazing transmission.
    // The old 0.004675 rad disk gave zero here. Also test the native
    // fallback and a different packet radius to catch a hardcoded width.
    {
        float air[12]={6360,6460,100,1282000,.72f,.451432f,.18905f,1,1,0,0,0};
        float nadir[40]={0,0,7120,-1, 1,0,0,1, 0,0,-1,1, 0,0,0,0, 0,0,0,12};
        for(int i=0;i<3;i++) {
            if(i) {
                air[9]=i==1 ? .004675f : .0138053485f;
                CHECK(OrbitSetAtmo(orbit,air));
            }
            nadir[6]=-.0138053485f*.5f;
            nadir[4]=__builtin_sqrtf(1-nadir[6]*nadir[6]);
            sky(0,OrbitQueue40(orbit,nadir));
            ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
            D3D11_MAPPED_SUBRESOURCE m;
            CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
            int red=SAMPLE(256,256,0);
            ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
            printf("Far sunset packet %d red=%x\n",i,red);fflush(NULL);
            if(i==1 ? red!=0 : (red<0x1908 || red>0x1918)) ExitProcess(99);
        }
    }
    Half reference[2];
    // Grazing lunar ray. A silhouette outside the sphere must survive on
    // both sides. Never borrow a colour from terrain twelve pixels away.
    {
        float rim[40]={1,0,-1,-1, -1,0,0,1, 0,0,1,.1f, .001f,0,0,0, 0,0,0,61};
        UINT saved[6];
        for(int x=0;x<3;x++) for(int i=0;i<=12;i+=12) {
            saved[x+i/4]=depthData[0][x+i];
            depthData[0][x+i]=(i && x==2)?8388608:1677722;
            for(int c=0;c<4;c++) pixels[0][x+i][c]=i && c==(x==1 ? 2 : 0) ? 0x4000 : 0x3000;
        }
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,depthData,2048,0);
        for(int day=0;day<2;day++) {
            rim[4]=day ? 1 : -1;
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
            sky(0,OrbitQueue40(orbit,rim));
            ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
            D3D11_MAPPED_SUBRESOURCE m;
            CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
            for(int x=12;x<=14;x++)for(int c=0;c<4;c++)
                if(SAMPLE(x,0,c)!=pixels[0][x][c]) ExitProcess(88);
            ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
        }
        for(int x=0;x<3;x++) {
            depthData[0][x]=saved[x];
            depthData[0][x+12]=saved[x+3];
        }
    }
    for(int body=1;body<=2;body++) for(int scale=1;scale<=1000;scale*=1000) {
        // Synthetic moon regolith under unifiedPS: only depth 1/14 should brighten.
        float moon[40]={0,0,-15,-1, 0,0,-1,1, 0,0,1,1, 0,0,0,0, 0,0,0,61};
        moon[3]=-(float)body;
        // Same apparent size, fixed camera near plane, 1000x larger mesh.
        moon[11]=1.f/scale;
        float nearD24=16777215.f/scale;
        const UINT depths[4]={(UINT)(nearD24/14),(UINT)(nearD24/5),(UINT)(nearD24/24),0};
        UINT saved[4];
        for(int x=0;x<4;x++){
            saved[x]=depthData[0][x];
            depthData[0][x]=depths[x];
            for(int c=0;c<4;c++) pixels[0][x][c]=0x3800;
        }
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,depthData,2048,0);
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
        sky(0,OrbitQueue40(orbit,moon));
        if(OrbitStatus(orbit)!=1) ExitProcess(68);
        ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
        D3D11_MAPPED_SUBRESOURCE m;
        CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
        for(int x=0;x<4;x++)
            printf("moon %d %x %x %x\n",x,SAMPLE(x,0,0),SAMPLE(x,0,1),SAMPLE(x,0,2));
        if(scale==1) reference[body-1]=SAMPLE(0,0,0);
        else if(SAMPLE(0,0,0)!=reference[body-1]) ExitProcess(72);
        if(SAMPLE(0,0,3)!=0x3800) ExitProcess(71);
        for(int c=0;c<3;c++){
            if(body==1 ? (SAMPLE(0,0,c)>=0x3800 || SAMPLE(0,0,c)<0x3700) : SAMPLE(0,0,c)<=0x3800) ExitProcess(69);
            for(int x=1;x<4;x++) if(SAMPLE(x,0,c)!=0x3800) ExitProcess(70);
        }
        ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
        // Night disk: reflector A is above the horizon, B is below it.
        // Swap them, then hide both. Depth mismatches must remain unchanged.
        moon[6]=1;
        moon[23]=moon[31]=1;
        moon[24]=moon[34]=.1f;
        moon[36]=.001f;
        // Fourth case puts a lit reflector over a pixel on the solar terminator.
        // Sunlit relief must never be amplified by the inverse ambient floor.
        for(int side=0;side<4;side++) {
            if(side==3) { moon[4]=1; moon[6]=0; }
            moon[22]=side==0 || side==3 ? -11 : 11;
            moon[30]=side==1 ? -11 : 11;
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
            sky(0,OrbitQueue40(orbit,moon));
            ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
            CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
            for(int c=0;c<4;c++) {
                int lit=(side==0 && c==0)||(side==1 && c==2);
                int value=SAMPLE(0,0,c);
                if(lit ? (value<0x3bfe || value>0x3c01) : value!=0x3800) ExitProcess(80);
                for(int x=1;x<4;x++) if(SAMPLE(x,0,c)!=0x3800) ExitProcess(81);
            }
            ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
        }
        for(int x=0;x<4;x++) depthData[0][x]=saved[x];
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,depthData,2048,0);
    }
    // Synthetic terrain at 180 m. Compare both moon profiles with their
    // globe equivalents, including an occluder, unlit tile and missing tile.
    {
        ID3D11Texture2D *tiles;
        static UINT terrain[512][512];
        for(int x=0;x<5;x++) terrain[0][x]=depthData[0][x]=0x200000;
        depthData[0][1]=0x400000;
        terrain[0][3]=0;
        D3D11_SUBRESOURCE_DATA tilesInit={terrain,2048,0};
        CHECK(ID3D11Device_CreateTexture2D(device,&dz,&tilesInit,&tiles));
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,depthData,2048,0);
        void *surface=NULL;
        CHECK(MoonNew(tex,depth,tiles,&surface));
        for(int body=1;body<=2;body++) for(int surge=0;surge<=1;surge++){
            float local[40]={0,0,-1.0001f,-2-body, 0,0,-1,surge, 0,0,1,.0000125f, 0,0,0,0, 0,0,0,65};
            for(int x=0;x<5;x++)for(int c=0;c<4;c++)pixels[0][x][c]=x==2?0x2000:0x3800;
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
            sky(0,OrbitQueue40(surface,local));
            ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
            D3D11_MAPPED_SUBRESOURCE m;
            CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
            int actual=SAMPLE(0,0,0);
            printf("tile body=%d surge=%d %x globe=%x\n",body,surge,actual,reference[body-1]);fflush(NULL);
            if(surge ? actual!=reference[body-1] : actual>=reference[body-1]) ExitProcess(73);
            if(SAMPLE(1,0,0)!=0x3800 || SAMPLE(2,0,0)!=0x2000 ||
                SAMPLE(3,0,0)!=0x3800 || SAMPLE(0,0,3)!=0x3800) ExitProcess(74);
            ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
        }
        // Same night source and reference ambient as the globe test. The
        // overlapping ship and missing terrain must retain their original RGB.
        float nightTile[40]={0,0,-1.0001f,-3, 0,0,1,1, 0,0,1,.0000125f, 0,0,0,0, 0,0,0,65};
        nightTile[22]=-11; nightTile[23]=1; nightTile[24]=.1f; nightTile[38]=.001f;
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
        sky(0,OrbitQueue40(surface,nightTile));
        ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
        D3D11_MAPPED_SUBRESOURCE m;
        CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
        if(SAMPLE(0,0,0)<0x3bfe || SAMPLE(0,0,0)>0x3c01 || SAMPLE(0,0,1)!=0x3800 ||
           SAMPLE(1,0,0)!=0x3800 || SAMPLE(3,0,0)!=0x3800) ExitProcess(83);
        ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
        OrbitRelease(surface);
        // Unity OpenXR uses independent gamma targets. Move the asymmetric
        // frustum across a plane and check that the peak follows -sun.
        for(int eye=0;eye<2;eye++){
            D3D11_TEXTURE2D_DESC ed=td;
            ed.Format=eye?DXGI_FORMAT_B8G8R8A8_UNORM:DXGI_FORMAT_R8G8B8A8_UNORM;
            ed.Usage=D3D11_USAGE_DEFAULT; ed.CPUAccessFlags=0;
            ed.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET;
            ID3D11Texture2D *eyeTex,*readEye;
            CHECK(ID3D11Device_CreateTexture2D(device,&ed,NULL,&eyeTex));
            ed.Usage=D3D11_USAGE_STAGING; ed.CPUAccessFlags=D3D11_CPU_ACCESS_READ; ed.BindFlags=0;
            CHECK(ID3D11Device_CreateTexture2D(device,&ed,NULL,&readEye));
            static UINT plane[512][512],gray[512][512];
            int peak=eye?320:192;
            for(int x=0;x<512;x++){
                plane[0][x]=0x200000;
                gray[0][x]=0xff808080;
            }
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)eyeTex,0,NULL,gray,2048,0);
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,plane,2048,0);
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tiles,0,NULL,plane,2048,0);
            CHECK(MoonNew(eyeTex,depth,tiles,&surface));
            float rays[40]={0,0,-1.0001f,-3,0,0,-1,1,-(peak+.5f)/512,0,1,.0000125f,1,0,0,0,0,0,0,65};
            sky(0,OrbitQueue40(surface,rays));
            ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)readEye,(ID3D11Resource*)eyeTex);
            D3D11_MAPPED_SUBRESOURCE m;
            CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)readEye,0,D3D11_MAP_READ,0,&m));
            unsigned char *p=m.pData;
            int center=p[peak*4],inner=p[(peak+8)*4],outer=p[(peak+70)*4];
            printf("eye %d opposition %d %d %d\n",eye,center,inner,outer);fflush(NULL);
            if(!(center>inner && inner>outer && outer==p[(peak-70)*4])) ExitProcess(75);
            ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)readEye,0);
            OrbitRelease(surface);
            ID3D11Texture2D_Release(readEye);
            ID3D11Texture2D_Release(eyeTex);
        }
        ID3D11Texture2D_Release(tiles);
        for(int x=0;x<5;x++) depthData[0][x]=0;
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,depthData,2048,0);
    }
    // N31 from above its night hemisphere. Two moons on opposite sides.
    Half dark=0;
    for(int side=0;side<3;side++) {
        float night[40]={0,0,7120,-1, 0,0,-1,1, 0,0,-1,1, 0,0,0,0, 0,0,0,0};
        night[22]=side==1 ? 11 : -11;
        night[30]=side==2 ? 11 : -11;
        night[23]=night[31]=1;
        night[24]=night[32]=.1f;
        night[36]=.001f;
        for(int c=0;c<4;c++) pixels[0][0][c]=0x3000;
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
        sky(0,OrbitQueue40(orbit,night));
        ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
        D3D11_MAPPED_SUBRESOURCE m;
        CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
        if(!side) dark=SAMPLE(0,0,0);
        else if(SAMPLE(0,0,0)<=dark) ExitProcess(82);
        ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
    }
    // Orbit at 760 km, looking down, sun overhead. Off-disk corners.
    float params[40]={0,0,7120,1, 0,0,1,1, -3,-3,-1,1.5f, 6,0,0,-.00008333f, 0,6,0,0};
    int boundary=0, prior[3]={0};
    for(int k=0;k<70;k++) {
        for(int y=0;y<512;y++)for(int x=0;x<512;x++)for(int c=0;c<3;c++)
            pixels[y][x][c]=k==3?0x3800:0;
        params[6]=k==1?-1:1;
        params[3]=k==2?0:1;
        if (k>=4) {
            // Looking along +X, with up along +Z. Looking high must miss
            // the shell. Looking down must see a lit surface or atmosphere.
            params[2]=k==4?6470:k==5?6490:k==6?6510:7120;
            params[3]=k==5?.5f:1;
            params[8]=1; params[9]=-1; params[10]=-1;
            params[12]=0; params[13]=2; params[14]=0;
            params[16]=0; params[17]=0; params[18]=2;
        }
        if(k==8) {
            // Sunlit desert and pale cloud on the ground-facing side.
            params[2]=6540; params[7]=1.9f;
            // Continue warm sand up to the geometric horizon.
            for(int y=100;y<195;y++){
                pixels[y][256][0]=0x3a00;
                pixels[y][256][1]=0x3880;
                pixels[y][256][2]=0x3600;
            }
            for(int y=0;y<100;y++)for(int x=100;x<280;x++){
                pixels[y][x][0]=0x3a00;
                pixels[y][x][1]=x<200?0x3880:0x3a00;
                pixels[y][x][2]=x<200?0x3600:0x3a00;
            }
        }
        if(k==9 || k==10){
            // 180 km, star about two degrees below the limb, high exposure.
            params[2]=6540; params[4]=.9628603f; params[6]=-.27f; params[7]=19.f;
            if(k==10) for(int y=0;y<195;y++){
                pixels[y][256][0]=0x4200; pixels[y][256][1]=0x4000; pixels[y][256][2]=0x3c00;
            }
        }
        if(k>=11 && k<=13){
            // Same sand in deep shadow, distant daylight and local daylight.
            params[2]=k==12?75300:7120;
            params[4]=0; params[6]=k==11?-1:1; params[7]=k==11?800:2;
            params[8]=-3; params[9]=-3; params[10]=-1;
            params[13]=0; params[12]=6; params[17]=6; params[18]=0;
            pixels[256][256][0]=k==11?0x3800:0x3a00;
            pixels[256][256][1]=k==11?0x3400:0x3880;
            pixels[256][256][2]=k==11?0x3000:0x3600;
        }
        if(k>=14 && k<=21) {
            static const float alt[]={100.01f,99.99f,60,20,1,.003f,.003f,.003f};
            params[2]=6360+alt[k-14]; params[7]=2;
            params[19]=k==14?0:k==20?2:1;
            if(k==21) params[6]=-1;
            if(k==20){
                params[11]=.00035f; params[15]=-.0002334f;
                for(int y=0;y<512;y++){
                    depthData[y][250]=19574; // 250 m
                    depthData[y][251]=1958;  // 1 km
                }
                ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,depthData,2048,0);
            }
        }
        if(k>=22 && k<=26){
            // Warm terrain at 3.2 km altitude, horizon rays end at 3/15/60 km.
            // Then compare the same terrain either side of shell entry.
            params[2]=k==22?6363.2f:k==23?6459.99f:k==24?6460.01f:k==25?6479.99f:6480.01f;
            params[11]=1.5f; params[15]=-.00008333f;
            params[19]=1; params[7]=1.2f;
            for(int x=253;x<=255;x++){
                float dist=x==253?3:x==254?15:60;
                int y=k==22?256:100;
                if(k!=22) dist=180;
                depthData[y][x]=(UINT)((1.5f/dist+params[15])*16777215);
                pixels[y][x][0]=0x3a00; pixels[y][x][1]=0x3600; pixels[y][x][2]=0x3400;
            }
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,depthData,2048,0);
        }
        if(k==27 || k==28){
            // Look across the tangent from base N107 at a fixed-distance wall.
            params[2]=6363.225f; params[7]=.71f;
            params[9]=-.01f; params[13]=.02f;
            params[10]=-.052f; params[18]=.04f;
            params[11]=k==27?.00035f:1.5f;
            params[15]=k==27?-.0002334f:-.00008333f;
            params[19]=k==27?2:1;
            for(int y=0;y<512;y++)for(int x=0;x<512;x++){
                float dist=k==27?1:(x<256?6:25);
                depthData[y][x]=(UINT)((params[11]/dist+params[15])*16777215);
                pixels[y][x][0]=0x3600; pixels[y][x][1]=0x3200; pixels[y][x][2]=0x3000;
            }
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,depthData,2048,0);
        }
        if(k==29) {
            // Oblique view from the 5980 m HUD altitude. The two halves
            // represent adjacent lit and shadowed slopes at equal depth.
            params[2]=6365.98f; params[7]=1.1f; params[19]=1;
            for(int y=0;y<512;y++)for(int x=0;x<512;x++){
                depthData[y][x]=(UINT)((1.5f/8+params[15])*16777215);
                pixels[y][x][0]=x<256?0x3900:0x3000;
                pixels[y][x][1]=x<256?0x3600:0x2e00;
                pixels[y][x][2]=x<256?0x3400:0x2c00;
            }
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,depthData,2048,0);
        }
        if(k>=30 && k<=33){
            // Far pass either side of the stock globe toggle. At 25 km
            // the mesh sits 16 km below the camera. Use the same color,
            // with and without the transparent globe's depth.
            params[2]=k<32?6385:6366;
            params[7]=.7f;
            params[19]=k==33?1:1.09f;
            for(int y=0;y<512;y++)for(int x=0;x<512;x++){
                float slope=(y+.5f)/256-1, side=(x+.5f)/256-1;
                float a=1+side*side+slope*slope, p=6376*slope;
                float d=p*p-a*16*(6376+6360);
                depthData[y][x]=0;
                if(k==31 && p<0 && d>=0){
                    float dist=(-p-__builtin_sqrtf(d))/a;
                    depthData[y][x]=(UINT)((1.5f/dist+params[15])*16777215);
                }
                pixels[y][x][0]=0x3900; pixels[y][x][1]=0x3600; pixels[y][x][2]=0x3400;
            }
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,depthData,2048,0);
        }
        if(k>=34 && k<=37){
            // Daylight ascent. Sample the sky near the tangent and a
            // warm slope below it, including the calibrated orbital view.
            const float heights[]={37,75,115,180};
            params[2]=6360+heights[k-34]; params[7]=1;
            params[19]=0;
            for(int y=0;y<160;y++)for(int x=0;x<512;x++){
                pixels[y][x][0]=0x3900; pixels[y][x][1]=0x3600; pixels[y][x][2]=0x3400;
            }
        }
        if(k>=38 && k<=40){
            // Resolve the horizon across a narrow vertical field of view.
            float h=k==38?15:k==39?115:180;
            float slope=__builtin_sqrtf(h*(12720+h))/6360;
            params[2]=6360+h; params[7]=k==38?.72f:1.22f;
            params[19]=k==38?1.09f:0;
            params[10]=-slope-.08f; params[18]=.16f;
            params[9]=-.01f; params[13]=.02f;
            for(int y=0;y<512;y++)for(int x=0;x<512;x++){
                depthData[y][x]=0;
                if(y<256){
                    pixels[y][x][0]=0x3900; pixels[y][x][1]=0x3600; pixels[y][x][2]=0x3400;
                }
            }
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,depthData,2048,0);
        }
        if(k>=41 && k<=55){
            // Unified scene. Includes the old globe threshold, top of
            // atmosphere, a distant disk and matching exposure pairs.
            static const float h[]={3,15,24.99f,25.01f,99.99f,100.01f,180,3000,180,3,3,15,15,3,180};
            float height=h[k-41];
            params[2]=6360+height; params[3]=k==53?-2:-1;
            params[7]=-params[3]; params[19]=k==48?0:k==50 || k==51?2:1;
            if(k==49) params[6]=-1;
            if(k==48){
                params[8]=1; params[10]=-2; params[18]=3;
            }
            for(int y=0;y<512;y++)for(int x=0;x<512;x++){
                depthData[y][x]=0;
                if(k==50 || k==51 || k==54){
                    float dist=k==51?30:3;
                    if(x!=257) depthData[y][x]=(UINT)((1.5f/dist+params[15])*16777215);
                }
                if(k==55){
                    depthData[y][x]=(UINT)((1.5f/5+params[15])*16777215);
                    pixels[y][x][0]=0x3900;
                } else if(y<180 && k!=48 && k!=50 && k!=51 && k!=54){
                    int extra=k==53?1024:0;
                    pixels[y][x][0]=0x3900+extra; pixels[y][x][1]=0x3600+extra;
                    pixels[y][x][2]=0x3400+extra;
                }
            }
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,depthData,2048,0);
        }
        if(k>=56 && k<=60){
            // Native globe Z at 25km, Telios half disk, and warm terrain
            // endpoints in local and orbital views.
            params[2]=k<=57?6385:k==58?73000:k==59?6363.5f:6540;
            params[3]=-1; params[7]=1; params[19]=k==57?1.09f:k==58?0:1;
            if(k==58){
                params[4]=1; params[6]=0;
                params[8]=-.12f; params[9]=-.12f; params[10]=-1;
                params[12]=.24f; params[13]=0; params[17]=.24f; params[18]=0;
            }
            for(int y=0;y<512;y++)for(int x=0;x<512;x++){
                depthData[y][x]=0;
                if(k==57){
                    float slope=(y+.5f)/256-1, side=(x+.5f)/256-1;
                    float a=1+side*side+slope*slope, p=6385*slope;
                    float d=p*p-a*16*(6385+6369);
                    if(p<0 && d>=0){
                        float dist=(-p-__builtin_sqrtf(d))/a;
                        depthData[y][x]=(UINT)((1.5f/dist+params[15])*16777215);
                    }
                }
                if(k==59) depthData[y][x]=(UINT)((1.5f/24+params[15])*16777215);
                pixels[y][x][0]=0x3a00; pixels[y][x][1]=0x3700; pixels[y][x][2]=0x3400;
            }
            ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)depth,0,NULL,depthData,2048,0);
        }
        if(k>=61){
            // Fixed 760 km orbit, terminator at screen center. Same pre-lit
            // patch across the disk to isolate the atmospheric contribution.
            params[2]=7120; params[3]=-1; params[4]=1; params[6]=0; params[7]=1;
            params[8]=-2.5f; params[9]=-2.5f; params[10]=-1;
            params[12]=5; params[13]=0; params[17]=5; params[18]=0;
            params[19]=4*(k-61)+1;
            for(int y=0;y<512;y++)for(int x=0;x<512;x++){
                pixels[y][x][0]=0x3a00; pixels[y][x][1]=0x3700; pixels[y][x][2]=0x3400;
            }
        }
        ID3D11DeviceContext_UpdateSubresource(dc,(ID3D11Resource*)tex,0,NULL,pixels,4096,0);
        if(k==12 || k>=20){
            void (*once)(int,UINT_PTR)=AirOnceCallback();
            UINT_PTR ticket=AirReserve40(orbit,params);
            if(!ticket)ExitProcess(32);
            if(k==61) CHECK(OrbitReload(orbit,orbitPS,sizeof orbitPS));

            if(k==69) OrbitRelease(orbit);
            once(0,ticket); once(0,ticket); AirDiscard(ticket);
            if(k==61) CHECK(OrbitReload(orbit,NULL,0));
        } else sky(0,OrbitQueue40(orbit,params));
        if(k<69 && OrbitStatus(orbit)!=1)ExitProcess(15);
        ID3D11DeviceContext_CopyResource(dc,(ID3D11Resource*)staging,(ID3D11Resource*)tex);
        D3D11_MAPPED_SUBRESOURCE m;
        CHECK(ID3D11DeviceContext_Map(dc,(ID3D11Resource*)staging,0,D3D11_MAP_READ,0,&m));
        int r=SAMPLE(256,256,0),b=SAMPLE(256,256,2);
        printf("orbit %d center=%x/%x limb=%x corner=%x\n",k,r,b,SAMPLE(426,256,2),SAMPLE(0,511,2));fflush(NULL);
        if((k<14 && SAMPLE(0,511,2)!=pixels[511][0][2]) || SAMPLE(256,256,3)!=pixels[256][256][3] ||
           (!k && (r<=b || !b || SAMPLE(426,256,2)<=r)) || (k==1 && b>0x2400) ||
           (k==2 && b!=0) || (k==3 && b==0x3800)) ExitProcess(16);
        if(k>=8 && k<=10) {
            FILE *profile=fopen(k==8?"profile.bin":k==9?"shadow.bin":"sunset.bin","wb");
            if(!profile)ExitProcess(22);
            for(int y=0;y<512;y++) if(fwrite((char*)m.pData+y*m.RowPitch,1,4096,profile)!=4096) ExitProcess(23);
            fclose(profile);
        }
        if(k==8){
            if(!(SAMPLE(150,50,0)>SAMPLE(150,50,1) && SAMPLE(150,50,1)>SAMPLE(150,50,2))) ExitProcess(24);
            for(int y=175;y<=194;y++) {
                if(SAMPLE(256,y,1)<SAMPLE(256,y,0) && SAMPLE(256,y,1)<SAMPLE(256,y,2)) ExitProcess(25);
            }
            if(!(SAMPLE(256,195,0)<SAMPLE(256,195,1) && SAMPLE(256,195,1)<SAMPLE(256,195,2) &&
                 SAMPLE(256,195,2)>SAMPLE(256,199,2) && SAMPLE(256,199,1)>0x3300)) ExitProcess(26);
        }
        if(k>=11 && k<=13) {
            int green=SAMPLE(256,256,1);
            printf("sand %d %x %x %x\n",k,r,green,b); fflush(NULL);
            if(k==11 && (r-green>160 || green-b>160 || green<0x3000 || green>0x3400)) ExitProcess(29);
            if(k==12 && !(r>green && green>b && r-green<200)) ExitProcess(30);
            if(k==13 && !(r>green && green>b && r-green>=200)) ExitProcess(31);
        }
        if(k==9 && (!SAMPLE(256,195,0) || SAMPLE(256,194,0)>=0x3400)) ExitProcess(27);
        if(k==10 && (SAMPLE(256,185,0)>=0x3800 || SAMPLE(256,185,0)<=0x3000)) ExitProcess(28);
        if(k==0 && (!SAMPLE(299,256,2) || !SAMPLE(320,256,2))) ExitProcess(19);
        if(k>=14){
            int ground=SAMPLE(256,150,2), high=SAMPLE(256,480,2);
            printf("descent %d ground=%x high=%x depth=%x/%x\n",k,ground,high,SAMPLE(250,256,2),SAMPLE(251,256,2));fflush(NULL);
            if(k==14) boundary=ground;
            if(k==15 && (ground<boundary-15 || ground>boundary+15 || !ground))ExitProcess(33);
            if(k>=17 && k<=19 && (!high || b<=r)) ExitProcess(34);
            if(k==20 && (b || !SAMPLE(250,256,2) || SAMPLE(250,256,2)>=SAMPLE(251,256,2)))ExitProcess(35);
            if(k==21 && high>0x2400)ExitProcess(36);
        }
        if(k>=22 && k<=26){
            int y=k==22?256:100;
            for(int x=253;x<=256;x++)
                printf("terrain %d %d %x %x %x\n",k,x,SAMPLE(x,y,0),SAMPLE(x,y,1),SAMPLE(x,y,2));
            printf("zenith %x %x %x\n",SAMPLE(256,480,0),SAMPLE(256,480,1),SAMPLE(256,480,2));fflush(NULL);
        }
        if(k==22){
            // Warm foreground, progressive cooling through 15 km to a cool
            // distant ridge, blue zenith, and a brighter paler horizon.
            // Re-baselined for the M3.2V 3350 K + mineral-dust N31 bake.
            if(SAMPLE(253,256,0)<=SAMPLE(253,256,2) ||
               SAMPLE(255,256,0)>=SAMPLE(255,256,1) ||
               SAMPLE(255,256,1)>=SAMPLE(255,256,2) ||
               SAMPLE(254,256,2)<=SAMPLE(253,256,2) ||
               SAMPLE(255,256,2)<=SAMPLE(254,256,2) ||
               SAMPLE(256,480,2)<0x3600 ||
               SAMPLE(256,480,2)<=SAMPLE(256,480,0) ||
               b<=SAMPLE(256,480,2) ||
               r<0x3800) ExitProcess(37);
        }
        if(k>=23 && k<=26) for(int channel=0;channel<3;channel++){
            int level=SAMPLE(255,100,channel);
            if(k%2==0 && (level>prior[channel]+8 || level<prior[channel]-8)) ExitProcess(38);
            prior[channel]=level;
        }
        if(k==27 || k==28){
            for(int x=128;x<=384;x+=256){
                int low=65535, high=0;
                for(int y=0;y<512;y++){
                    int level=SAMPLE(x,y,2);
                    if(level<low)low=level;
                    if(level>high)high=level;
                }
                printf("tangent %d %d range %x %x\n",k,x,low,high);fflush(NULL);
                if(high-low>64) ExitProcess(39);
            }
        }
        if(k==29){
            printf("5980m lit/shade %x/%x %x/%x %x/%x\n",SAMPLE(255,135,0),SAMPLE(256,135,0),
                   SAMPLE(255,135,1),SAMPLE(256,135,1),SAMPLE(255,135,2),SAMPLE(256,135,2));fflush(NULL);
            if(SAMPLE(255,135,0)<=SAMPLE(256,135,0) || SAMPLE(256,135,2)<=SAMPLE(256,135,0))ExitProcess(40);
        }
        if(k>=30 && k<=33){
            static Half before[512][3];
            int worst=0;
            for(int y=0;y<512;y++)for(int c=0;c<3;c++){
                int sample=SAMPLE(256,y,c);
                if(!(k&1)) before[y][c]=sample;
                else {
                    int diff=sample-before[y][c];
                    if(diff<0) diff=-diff;
                    if(diff>worst) worst=diff;
                }
            }
            printf("ascent %d max half steps %d\n",k,worst);fflush(NULL);
            if(worst>(k==31?12:0))ExitProcess(41);
        }
        if(k>=34 && k<=37){
            int y=k==34?229:k==35?217:k==36?207:195;
            // Allow half-float rounding differences across drivers.
            int blue=SAMPLE(256,148,2);
            if(k==34 && SAMPLE(256,y,0)+320>=SAMPLE(256,y,2)) ExitProcess(42);
            if((k==35 || k==36) && (blue<0x3580 || blue>=SAMPLE(256,148,0))) ExitProcess(43);
            if(k==37 && (blue<0x34a0 || blue>0x3520 || blue>=SAMPLE(256,148,0))) ExitProcess(44);
            printf("palette %d sky %x %x %x terrain %x %x %x\n",k,
                SAMPLE(256,y,0),SAMPLE(256,y,1),SAMPLE(256,y,2),
                SAMPLE(256,148,0),SAMPLE(256,148,1),SAMPLE(256,148,2));fflush(NULL);
        }
        if(k>=38 && k<=40){
            if(k==38){
                // Blue should stay distinct from red through the hazy arc.
                for(int y=285;y<=400;y++)
                    if(SAMPLE(256,y,2)-SAMPLE(256,y,0)<310) ExitProcess(45);
            } else {
                // Beyond the crest, reject any second blue band.
                int minimum=SAMPLE(256,275,2);
                for(int y=276;y<365;y++){
                    int value=SAMPLE(256,y,2);
                    if(value>minimum+12) ExitProcess(46);
                    if(value<minimum) minimum=value;
                }
            }
        }
        if(k>=41 && k<=55){
            static int pair[3],nearBlue,dayBlue;
            int land=SAMPLE(256,110,2);
            printf("unified %d terrain=%x/%x/%x sky=%x/%x\n",k,SAMPLE(256,110,0),
                SAMPLE(256,110,1),land,r,b);fflush(NULL);
            // Under the M3.2V 3350 K + mineral-dust bake, k=41/42 inherit
            // k=40's low view angle; the 3 km dusty ray is warm and cools
            // toward the top of frame and at 15 km altitude.
            if(k==41 && (!(r>b && b>0) ||
                SAMPLE(256,430,2)<=0 ||
                SAMPLE(256,430,0)-SAMPLE(256,430,2)>=r-b)) ExitProcess(48);
            if(k==42 && (!(r>0 && b>0) || r-b>=180)) ExitProcess(48);
            for(int c=0;c<3;c++){
                int v=SAMPLE(256,110,c);
                if(k==43 || k==45 || k==52) pair[c]=v;
                if(k==44 || k==46 || k==53){
                    int diff=v-pair[c]-(k==53?1024:0);
                    if(!v || diff>12 || diff< -12) ExitProcess(49);
                }
            }
            if(k==47) dayBlue=land;
            if(k==48 && (!land || b)) ExitProcess(50);
            if(k==49 && land>=dayBlue) ExitProcess(51);
            if(k==50) nearBlue=b;
            if(k==51 && (!nearBlue || b<=nearBlue || SAMPLE(257,256,2))) ExitProcess(52);
            if(k==54 && b!=nearBlue) ExitProcess(53);
            if(k==55 && (SAMPLE(256,110,0)!=0x3900 || land)) ExitProcess(54);
        }
        if(k>=56 && k<=60){
            static Half clearDepth[512][3];
            int x=k==58?380:256, y=k==59?245: k==58?256:156;
            printf("native %d rgb %x %x %x\n",k,SAMPLE(x,y,0),SAMPLE(x,y,1),SAMPLE(x,y,2));fflush(NULL);
            // The lit desert should remain warm without a magenta trough.
            if(k>=58 && !(SAMPLE(x,y,0)>SAMPLE(x,y,1) && SAMPLE(x,y,1)>=SAMPLE(x,y,2)))
                ExitProcess(56);
            if(k==58) {
                // Bound drift from the M3.2V 3350 K + mineral-dust bake in
                // each channel (updated from the pre-dust G2V baseline).
                const int desert[]={0x3a1b,0x36f1,0x33e8};
                for(int c=0;c<3;c++) {
                    int delta=(int)SAMPLE(x,y,c)-desert[c];
                    if(delta < -64 || delta > 64) ExitProcess(57);
                }
                if(SAMPLE(132,y,0)>=SAMPLE(x,y,0)) ExitProcess(57);
            }
            if(k<=57)for(int j=0;j<512;j++) for(int c=0;c<3;c++){
                int v=SAMPLE(256,j,c);
                if(k==56)clearDepth[j][c]=v;
                else if(v!=clearDepth[j][c]) ExitProcess(55);
            }
        }
        if(k>=61){
            static int normal[512][3],surfaceBlue;
            int x=350;
            printf("view %d day %x/%x/%x dusk %x/%x/%x night %x/%x/%x\n",k-61,
                SAMPLE(x,256,0),SAMPLE(x,256,1),SAMPLE(x,256,2),r,SAMPLE(256,256,1),b,
                SAMPLE(162,256,0),SAMPLE(162,256,1),SAMPLE(162,256,2));fflush(NULL);
            for(int j=0;j<512;j++)for(int c=0;c<3;c++){
                int v=SAMPLE(j,256,c);
                if(k==61) normal[j][c]=v;
                if(k==62 && v!=pixels[256][j][c]) ExitProcess(58);
                if(k==69 && v!=normal[j][c]) ExitProcess(59);
            }
            if(k==63 && !(r>b && r<0x3c00)) ExitProcess(60);
            if(k==64 && (!SAMPLE(x,256,0) || SAMPLE(162,256,0))) ExitProcess(61);
            // Under M3.2V 3350 K, desert sky irradiance and in-scattering
            // over the lit disk are warm (R > B) and brighter than night.
            if(k==65 && !(SAMPLE(x,256,0)>SAMPLE(x,256,2) && SAMPLE(x,256,2)>0 &&
                SAMPLE(x,256,0)>SAMPLE(162,256,0))) ExitProcess(62);
            if(k==66){ surfaceBlue=SAMPLE(x,256,2); if(!surfaceBlue) ExitProcess(65); }
            if(k==67 && !(SAMPLE(x,256,0)>SAMPLE(x,256,2) && SAMPLE(x,256,2)>0 &&
                SAMPLE(x,256,0)>SAMPLE(162,256,0))) ExitProcess(63);
            if(k==68 && !(surfaceBlue<SAMPLE(x,256,2) && SAMPLE(x,256,2)<normal[x][2])) ExitProcess(64);
        }
        if(k<14 || k==20) for(int y=0;y<512;y++)for(int x=300;x<320;x++)
            for(int c=0;c<4;c++) if(SAMPLE(x,y,c)!=pixels[y][x][c])ExitProcess(20);
        if(k>=4 && k<=8 && (SAMPLE(256,498,2)!=0 || !SAMPLE(256,5,2) || b)) ExitProcess(18);
        for(int y=0;y<512;y++)for(int x=0;x<512;x++)for(int c=0;c<3;c++)
            if(SAMPLE(x,y,c)>=0x7c00)ExitProcess(17);
        ID3D11DeviceContext_Unmap(dc,(ID3D11Resource*)staging,0);
    }
    render(0,NULL);ExitProcess(BloomStatus()!=0);
}
