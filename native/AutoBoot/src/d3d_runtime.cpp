// d3dcompiler_47.dll is loaded only when the overlay first draws, so dscboot.dll itself does not
// depend on it: a plain boot must load even on a system without it. The ImGui DX11 backend calls
// D3DCompile; this definition takes the place of the import library's.
#include <windows.h>
#include <d3dcompiler.h>

HRESULT WINAPI D3DCompile(const void* data, SIZE_T size, const char* name, const D3D_SHADER_MACRO* defines,
                          ID3DInclude* include, const char* entry, const char* target, UINT flags1, UINT flags2,
                          ID3DBlob** code, ID3DBlob** errors) {
    static pD3DCompile real = [] {
        HMODULE dll = LoadLibraryW(L"d3dcompiler_47.dll");
        return dll ? reinterpret_cast<pD3DCompile>(GetProcAddress(dll, "D3DCompile")) : nullptr;
    }();
    if (!real) return E_NOTIMPL;
    return real(data, size, name, defines, include, entry, target, flags1, flags2, code, errors);
}
