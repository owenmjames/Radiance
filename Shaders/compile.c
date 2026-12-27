#define COBJMACROS
#include <d3dcompiler.h>
#include <stdio.h>
static char src[65536];
void mainCRTStartup(void) {
    FILE *f=fopen("SolarFlare.hlsl","rb");
    if(!f) ExitProcess(2);
    unsigned prefix=fread(src,1,sizeof src,f);
    fclose(f);
    f=fopen("Bloom.hlsl","rb");
    if (!f) ExitProcess(2);
    unsigned len=prefix+fread(src+prefix,1,sizeof src-prefix,f);
    if(len==sizeof src) ExitProcess(4);
    fclose(f);
    const char *names[]={"vertex","extract","reduce","reconstruct","combine","shoulder","orbitPS","unifiedPS","solarMeter"};
    f=fopen("bytecode.h","w");
    if(!f) ExitProcess(3);
    for(int i=0;i<sizeof names/sizeof names[0];i++) {
        ID3DBlob *code=NULL,*error=NULL;
        HRESULT r=D3DCompile(src,len,"Bloom.hlsl",NULL,NULL,names[i],i?"ps_5_0":"vs_5_0",D3DCOMPILE_OPTIMIZATION_LEVEL3,0,&code,&error);
        if(error) printf("%s\n",(char*)ID3D10Blob_GetBufferPointer(error));
        if(FAILED(r)) {fflush(NULL);ExitProcess(1);}
        fprintf(f,"static const unsigned char %s[]={\n",names[i]);
        const unsigned char *d=ID3D10Blob_GetBufferPointer(code);
        for(int j=0;j<ID3D10Blob_GetBufferSize(code);j++) fprintf(f,"%u,%s",d[j],(j%32==31)?"\n":"");
        fprintf(f,"};\n");
    }
    fclose(f);
    ExitProcess(0);
}
