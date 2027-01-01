#define COBJMACROS
#include <d3dcompiler.h>
#include <stdio.h>
static char src[65536];
int main(void) {
    FILE *f = fopen("SolidPlanet.hlsl", "rb");
    if (!f) { printf("Cannot open SolidPlanet.hlsl\n"); return 2; }
    unsigned len = fread(src, 1, sizeof src, f);
    fclose(f);
    if (len == sizeof src) { printf("SolidPlanet.hlsl too large\n"); return 4; }
    const D3D_SHADER_MACRO noClouds[] = {{"NO_CLOUDS", "1"}, {NULL, NULL}};
    const char *entries[] = {"vsMain", "psClouds", "psNoClouds"};
    const char *targets[] = {"vs_4_0", "ps_4_0", "ps_4_0"};
    const char *outs[]    = {"sp_vs.dxbc", "sp_ps_clouds.dxbc", "sp_ps_noclouds.dxbc"};
    const D3D_SHADER_MACRO *defs[] = {NULL, NULL, noClouds};
    for (int i = 0; i < 3; i++) {
        ID3DBlob *code = NULL, *err = NULL;
        HRESULT hr = D3DCompile(src, len, "SolidPlanet.hlsl", defs[i], NULL,
                                entries[i], targets[i], D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &err);
        if (err) printf("%s: %s\n", entries[i], (char*)ID3D10Blob_GetBufferPointer(err));
        if (FAILED(hr)) return 1;
        FILE *o = fopen(outs[i], "wb");
        if (!o) return 3;
        fwrite(ID3D10Blob_GetBufferPointer(code), 1, ID3D10Blob_GetBufferSize(code), o);
        fclose(o);
        ID3D10Blob_Release(code);
    }
    return 0;
}
