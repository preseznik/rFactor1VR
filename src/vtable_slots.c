/* COM vtable slot numbers taken from the SDK's C declarations, so the proxy never hard-codes
   them. Compiled as C with CINTERFACE; the values are read by d3d9_trace.cpp. */
#define CINTERFACE
#include <windows.h>
#include <d3d9.h>
#include <stddef.h>

#define SLOT(type, method) (unsigned)(offsetof(type##Vtbl, method) / sizeof(void*))

const unsigned rf1vr_slot_d3d9_CreateDevice = SLOT(IDirect3D9, CreateDevice);
const unsigned rf1vr_slot_dev_Reset = SLOT(IDirect3DDevice9, Reset);
const unsigned rf1vr_slot_dev_Present = SLOT(IDirect3DDevice9, Present);
const unsigned rf1vr_slot_dev_BeginScene = SLOT(IDirect3DDevice9, BeginScene);
const unsigned rf1vr_slot_dev_EndScene = SLOT(IDirect3DDevice9, EndScene);
const unsigned rf1vr_slot_dev_UpdateTexture = SLOT(IDirect3DDevice9, UpdateTexture);
const unsigned rf1vr_slot_dev_StretchRect = SLOT(IDirect3DDevice9, StretchRect);
const unsigned rf1vr_slot_dev_GetRenderTargetData = SLOT(IDirect3DDevice9, GetRenderTargetData);
const unsigned rf1vr_slot_dev_Clear = SLOT(IDirect3DDevice9, Clear);
const unsigned rf1vr_slot_dev_SetTransform = SLOT(IDirect3DDevice9, SetTransform);
const unsigned rf1vr_slot_dev_SetViewport = SLOT(IDirect3DDevice9, SetViewport);
const unsigned rf1vr_slot_dev_SetRenderTarget = SLOT(IDirect3DDevice9, SetRenderTarget);
const unsigned rf1vr_slot_dev_SetDepthStencilSurface = SLOT(IDirect3DDevice9, SetDepthStencilSurface);
const unsigned rf1vr_slot_dev_SetVertexShader = SLOT(IDirect3DDevice9, SetVertexShader);
const unsigned rf1vr_slot_dev_SetVertexShaderConstantF = SLOT(IDirect3DDevice9, SetVertexShaderConstantF);
const unsigned rf1vr_slot_dev_SetPixelShader = SLOT(IDirect3DDevice9, SetPixelShader);
const unsigned rf1vr_slot_dev_DrawPrimitive = SLOT(IDirect3DDevice9, DrawPrimitive);
const unsigned rf1vr_slot_dev_DrawIndexedPrimitive = SLOT(IDirect3DDevice9, DrawIndexedPrimitive);
const unsigned rf1vr_slot_dev_DrawPrimitiveUP = SLOT(IDirect3DDevice9, DrawPrimitiveUP);
const unsigned rf1vr_slot_dev_DrawIndexedPrimitiveUP = SLOT(IDirect3DDevice9, DrawIndexedPrimitiveUP);
const unsigned rf1vr_slot_dev_SetClipPlane = SLOT(IDirect3DDevice9, SetClipPlane);
const unsigned rf1vr_slot_dev_SetTexture = SLOT(IDirect3DDevice9, SetTexture);
const unsigned rf1vr_slot_dev_SetSamplerState = SLOT(IDirect3DDevice9, SetSamplerState);
const unsigned rf1vr_slot_dev_BeginStateBlock = SLOT(IDirect3DDevice9, BeginStateBlock);
const unsigned rf1vr_slot_dev_EndStateBlock = SLOT(IDirect3DDevice9, EndStateBlock);

/* resource_watch.cpp */
const unsigned rf1vr_slot_d3d9_CheckDeviceFormat = SLOT(IDirect3D9, CheckDeviceFormat);
const unsigned rf1vr_slot_dev_CreateTexture = SLOT(IDirect3DDevice9, CreateTexture);
const unsigned rf1vr_slot_dev_CreateVolumeTexture = SLOT(IDirect3DDevice9, CreateVolumeTexture);
const unsigned rf1vr_slot_dev_CreateCubeTexture = SLOT(IDirect3DDevice9, CreateCubeTexture);
const unsigned rf1vr_slot_dev_CreateVertexBuffer = SLOT(IDirect3DDevice9, CreateVertexBuffer);
const unsigned rf1vr_slot_dev_CreateIndexBuffer = SLOT(IDirect3DDevice9, CreateIndexBuffer);
const unsigned rf1vr_slot_dev_CreateRenderTarget = SLOT(IDirect3DDevice9, CreateRenderTarget);
const unsigned rf1vr_slot_dev_CreateDepthStencilSurface = SLOT(IDirect3DDevice9, CreateDepthStencilSurface);
const unsigned rf1vr_slot_dev_CreateOffscreenPlainSurface = SLOT(IDirect3DDevice9, CreateOffscreenPlainSurface);
const unsigned rf1vr_slot_dev_CreateVertexShader = SLOT(IDirect3DDevice9, CreateVertexShader);
const unsigned rf1vr_slot_dev_CreatePixelShader = SLOT(IDirect3DDevice9, CreatePixelShader);
const unsigned rf1vr_slot_dev_CreateVertexDeclaration = SLOT(IDirect3DDevice9, CreateVertexDeclaration);
const unsigned rf1vr_slot_dev_CreateQuery = SLOT(IDirect3DDevice9, CreateQuery);
const unsigned rf1vr_slot_dev_CreateStateBlock = SLOT(IDirect3DDevice9, CreateStateBlock);
