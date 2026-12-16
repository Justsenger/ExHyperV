#define COBJMACROS
#define CINTERFACE
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include "console_internal.h"
#include "gfx_d3d11_shaders.h"

#include <d3d11.h>
#include <d3d11_1.h>
#include <dxgi1_2.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mftransform.h>
#include <mferror.h>
#include <ks.h>
#include <codecapi.h>
#include <strmif.h>
#include <freerdp/codec/color.h>
#include <freerdp/codec/clear.h>
#include <freerdp/codec/progressive.h>
#include <freerdp/codec/planar.h>
#include <freerdp/codec/rfx.h>
#include <freerdp/codec/h264.h>
#include <freerdp/codec/hevc.h>
#include <freerdp/codec/region.h>
#include <winpr/stream.h>
#include <stdlib.h>
#include <string.h>

#define GFX_GPU_POOL_SLOTS 4u
#define GFX_MAX_SURFACE_DIM 8192u
#define GFX_FRAME_DIRTY_CAP 64u
#define GFX_MAX_SURFACES 64u
#define GFX_TEXTURE_BUDGET (512u * 1024u * 1024u)
#define GFX_CACHE_SLOT_MAX 40960u

static const GUID kIID_ID3D10Multithread = {0x9b7e4e00,0x342c,0x4106,{0xa1,0x9f,0x4f,0x27,0x04,0xf6,0x89,0xf0}};
static const GUID kIID_ID3D11Device1     = {0xa04bfb29,0x08ef,0x43d6,{0xa4,0x9c,0xa9,0xbd,0xbd,0xcb,0xe6,0x86}};
static const GUID kIID_ID3D11VideoDevice = {0x10ec4d5b,0x975a,0x4689,{0xb9,0xe4,0xd0,0xaa,0xc3,0x0f,0xe3,0x33}};
static const GUID kIID_ID3D11Texture2D   = {0x6f15aaf2,0xd208,0x4e89,{0x9a,0xb4,0x48,0x95,0x35,0xd3,0x4f,0x9c}};
static const GUID kD3D11_DECODER_PROFILE_HEVC_VLD_MAIN = {0x5b11d51b,0x2f4c,0x4452,{0xbc,0xc3,0x09,0xf2,0xa1,0x16,0x0c,0xc0}};
static const GUID kIID_IDXGIDevice       = {0x54ec77fa,0x1377,0x44e6,{0x8c,0x32,0x88,0xfd,0x5f,0x44,0xc8,0x4c}};
static const GUID kIID_IDXGIFactory1     = {0x770aae78,0xf26f,0x4dba,{0xa8,0x29,0x25,0x3c,0x83,0xd1,0xb3,0x87}};
static const GUID kIID_IDXGIFactory2     = {0x50c83a1c,0xe072,0x4c48,{0x87,0xb0,0x36,0x30,0xfa,0x36,0xa6,0xd0}};
static const GUID kIID_IDCompositionDevice = {0xC37EA93A,0xE7AA,0x450D,{0xB1,0x6F,0x97,0x46,0xCB,0x04,0x07,0xF3}};
static const GUID kIID_IDXGIResource1    = {0x30961379,0x4609,0x4a41,{0x99,0x8e,0x54,0xfe,0x56,0x7e,0xe0,0xc1}};
static const GUID kIID_IDXGIKeyedMutex   = {0x9d8e1289,0xd7b3,0x465f,{0x81,0x26,0x25,0x0e,0x34,0x9a,0xf8,0x5d}};
static const GUID kIID_IMFDXGIBuffer     = {0xe7174cfa,0x1c9e,0x48b1,{0x88,0x66,0x62,0x62,0x26,0xbf,0xc2,0x58}};
static const GUID kIID_IMFTransform      = {0xbf94c121,0x5b05,0x4e6f,{0x80,0x00,0xba,0x59,0x89,0x61,0x41,0x4d}};
static const GUID kIID_ICodecAPI         = {0x901db4c7,0x31ce,0x41a2,{0x85,0xdc,0x8f,0xa0,0xbf,0x41,0xb8,0xda}};
static const GUID kCLSID_CMSH264DecoderMFT = {0x62CE7E72,0x4C71,0x4d20,{0xB1,0x5D,0x45,0x28,0x31,0xA8,0x7D,0x9D}};
static const GUID kMFT_CATEGORY_VIDEO_DECODER = {0xd6c02d4b,0x6833,0x45b4,{0x97,0x1a,0x05,0xa4,0xb0,0x4b,0xab,0x91}};
static const GUID kMF_MT_MAJOR_TYPE      = {0x48eba18e,0xf8c9,0x4687,{0xbf,0x11,0x0a,0x74,0xc9,0xf9,0x6a,0x8f}};
static const GUID kMF_MT_SUBTYPE         = {0xf7e34c9a,0x42e8,0x4714,{0xb7,0x4b,0xcb,0x29,0xd7,0x2c,0x35,0xe5}};
static const GUID kMF_MT_FRAME_SIZE      = {0x1652c33d,0xd6b2,0x4012,{0xb8,0x34,0x72,0x03,0x08,0x49,0xa3,0x7d}};
static const GUID kMF_MT_INTERLACE_MODE  = {0xe2724bb8,0xe676,0x4806,{0xb4,0xb2,0xa8,0xd6,0xef,0xb4,0x4c,0xcd}};
static const GUID kMFMediaType_Video     = {0x73646976,0x0000,0x0010,{0x80,0x00,0x00,0xAA,0x00,0x38,0x9B,0x71}};
static const GUID kMFVideoFormat_H264    = {0x34363248,0x0000,0x0010,{0x80,0x00,0x00,0xAA,0x00,0x38,0x9B,0x71}};
static const GUID kMFVideoFormat_HEVC    = {0x43564548,0x0000,0x0010,{0x80,0x00,0x00,0xAA,0x00,0x38,0x9B,0x71}};
static const GUID kMFVideoFormat_NV12    = {0x3231564E,0x0000,0x0010,{0x80,0x00,0x00,0xAA,0x00,0x38,0x9B,0x71}};
static const GUID kCODECAPI_AVLowLatencyMode = {0x9c27891a,0xed7a,0x40e1,{0x88,0xe8,0xb2,0x27,0x27,0xa0,0x24,0xee}};

typedef HRESULT (WINAPI *PFN_D3D11CreateDevice)(
    IDXGIAdapter*, D3D_DRIVER_TYPE, HMODULE, UINT, const D3D_FEATURE_LEVEL*,
    UINT, UINT, ID3D11Device**, D3D_FEATURE_LEVEL*, ID3D11DeviceContext**);
typedef HRESULT (WINAPI *PFN_CreateDXGIFactory1)(REFIID, void**);
typedef HRESULT (WINAPI *PFN_MFStartup)(ULONG, DWORD);
typedef HRESULT (WINAPI *PFN_MFShutdown)(void);
typedef HRESULT (WINAPI *PFN_MFCreateDXGIDeviceManager)(UINT*, IMFDXGIDeviceManager**);
typedef HRESULT (WINAPI *PFN_MFCreateSample)(IMFSample**);
typedef HRESULT (WINAPI *PFN_MFCreateMemoryBuffer)(DWORD, IMFMediaBuffer**);
typedef HRESULT (WINAPI *PFN_MFCreateMediaType)(IMFMediaType**);
typedef HRESULT (WINAPI *PFN_MFTEnumEx)(
    GUID, UINT32, const MFT_REGISTER_TYPE_INFO*, const MFT_REGISTER_TYPE_INFO*,
    IMFActivate***, UINT32*);
typedef HRESULT (WINAPI *PFN_DCompositionCreateDevice)(
    IDXGIDevice*, REFIID, void**);
typedef BOOL (WINAPI *PFN_IsIconic)(HWND);

typedef struct {
    PFN_D3D11CreateDevice pD3D11CreateDevice;
    PFN_CreateDXGIFactory1 pCreateDXGIFactory1;
    PFN_MFStartup pMFStartup;
    PFN_MFShutdown pMFShutdown;
    PFN_MFCreateDXGIDeviceManager pMFCreateDXGIDeviceManager;
    PFN_MFCreateSample pMFCreateSample;
    PFN_MFCreateMemoryBuffer pMFCreateMemoryBuffer;
    PFN_MFCreateMediaType pMFCreateMediaType;
    PFN_MFTEnumEx pMFTEnumEx;
    PFN_DCompositionCreateDevice pDCompositionCreateDevice;
    PFN_IsIconic pIsIconic;
    BOOL loaded;
} GfxApis;

static INIT_ONCE g_apisOnce = INIT_ONCE_STATIC_INIT;
static GfxApis g_apis;

static BOOL CALLBACK load_apis_once(PINIT_ONCE once, PVOID param, PVOID* ctx) {
    (void)once; (void)param; (void)ctx;
    HMODULE d3d = LoadLibraryExW(L"d3d11.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!d3d) return TRUE;
    g_apis.pD3D11CreateDevice = (PFN_D3D11CreateDevice)(void*)GetProcAddress(d3d, "D3D11CreateDevice");
    HMODULE dxgi = LoadLibraryExW(L"dxgi.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (dxgi) {
        g_apis.pCreateDXGIFactory1 = (PFN_CreateDXGIFactory1)(void*)GetProcAddress(dxgi, "CreateDXGIFactory1");
    }
    HMODULE dcomp = LoadLibraryExW(L"dcomp.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (dcomp) {
        g_apis.pDCompositionCreateDevice = (PFN_DCompositionCreateDevice)(void*)GetProcAddress(dcomp, "DCompositionCreateDevice");
    }
    HMODULE u32 = LoadLibraryExW(L"user32.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (u32) {
        g_apis.pIsIconic = (PFN_IsIconic)(void*)GetProcAddress(u32, "IsIconic");
    }
    HMODULE mfplat = LoadLibraryExW(L"mfplat.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (mfplat) {
        g_apis.pMFStartup = (PFN_MFStartup)(void*)GetProcAddress(mfplat, "MFStartup");
        g_apis.pMFShutdown = (PFN_MFShutdown)(void*)GetProcAddress(mfplat, "MFShutdown");
        g_apis.pMFCreateDXGIDeviceManager = (PFN_MFCreateDXGIDeviceManager)(void*)GetProcAddress(mfplat, "MFCreateDXGIDeviceManager");
        g_apis.pMFCreateSample = (PFN_MFCreateSample)(void*)GetProcAddress(mfplat, "MFCreateSample");
        g_apis.pMFCreateMemoryBuffer = (PFN_MFCreateMemoryBuffer)(void*)GetProcAddress(mfplat, "MFCreateMemoryBuffer");
        g_apis.pMFCreateMediaType = (PFN_MFCreateMediaType)(void*)GetProcAddress(mfplat, "MFCreateMediaType");
        g_apis.pMFTEnumEx = (PFN_MFTEnumEx)(void*)GetProcAddress(mfplat, "MFTEnumEx");
    }
    g_apis.loaded = (g_apis.pD3D11CreateDevice != NULL);
    return TRUE;
}

static inline INT32 i32_min(INT32 a, INT32 b) { return a < b ? a : b; }
static inline INT32 i32_max(INT32 a, INT32 b) { return a > b ? a : b; }
static inline UINT32 u32_min(UINT32 a, UINT32 b) { return a < b ? a : b; }
static inline UINT32 u32_max(UINT32 a, UINT32 b) { return a > b ? a : b; }

static inline void safe_release(void* obj) {
    if (obj) ((IUnknown*)obj)->lpVtbl->Release((IUnknown*)obj);
}

/* Minimal pure-C COM vtable helpers for frozen Win8 DirectComposition ABI (dcomp.h). */
typedef HRESULT (STDMETHODCALLTYPE *PFN_DCompCommit)(void*);
typedef HRESULT (STDMETHODCALLTYPE *PFN_DCompCreateTargetForHwnd)(void*, HWND, BOOL, void**);
typedef HRESULT (STDMETHODCALLTYPE *PFN_DCompCreateVisual)(void*, void**);
typedef HRESULT (STDMETHODCALLTYPE *PFN_DCompTargetSetRoot)(void*, void*);
typedef HRESULT (STDMETHODCALLTYPE *PFN_DCompVisualSetContent)(void*, IUnknown*);

static inline HRESULT dcomp_Commit(void* dev) {
    void** vt = *(void***)dev;
    return ((PFN_DCompCommit)vt[3])(dev);
}
static inline HRESULT dcomp_CreateTargetForHwnd(void* dev, HWND hwnd, BOOL topmost, void** target) {
    void** vt = *(void***)dev;
    return ((PFN_DCompCreateTargetForHwnd)vt[6])(dev, hwnd, topmost, target);
}
static inline HRESULT dcomp_CreateVisual(void* dev, void** visual) {
    void** vt = *(void***)dev;
    return ((PFN_DCompCreateVisual)vt[7])(dev, visual);
}
static inline HRESULT dcomp_Target_SetRoot(void* target, void* visual) {
    void** vt = *(void***)target;
    return ((PFN_DCompTargetSetRoot)vt[3])(target, visual);
}
static inline HRESULT dcomp_Visual_SetContent(void* visual, IUnknown* content) {
    void** vt = *(void***)visual;
    return ((PFN_DCompVisualSetContent)vt[15])(visual, content);
}

typedef struct {
    uint32_t dstRect[4];
    uint32_t dims[4];
} GfxParamsCB;

typedef struct {
    ID3D11Texture2D* tex;
    ID3D11ShaderResourceView* srvY;
    ID3D11ShaderResourceView* srvUV;
    UINT32 width, height;
} GfxNv12Tex;

typedef struct {
    IMFTransform* mft;
    IMFSample* allocOutSample;
    BOOL initialized;
    BOOL failed;
    BOOL providerSuppliesSamples;
    BOOL hevcAudSent;
    UINT32 outWidth, outHeight;
    UINT64 ptsCounter;
    UINT64 outputCount;
} GfxH264Decoder;

typedef struct {
    UINT16 surfaceId;
    UINT16 width, height;
    UINT32 pixelFormat;
    ID3D11Texture2D* texBGRA;
    ID3D11RenderTargetView* rtvBGRA;
    ID3D11ShaderResourceView* srvBGRA;
    ID3D11Texture2D* texMoveScratch;
    ID3D11Texture2D *texY444, *texU444, *texV444;
    ID3D11RenderTargetView *rtvY444, *rtvU444, *rtvV444;
    ID3D11ShaderResourceView *srvY444, *srvU444, *srvV444;
    GfxH264Decoder mainDec, auxDec, hevcDec;
    GfxNv12Tex mainNv12, auxNv12, hevcNv12;
    H264_CONTEXT* cpuH264;
    BOOL cpuH264HasOutput;
    FREERDP_HEVC_CONTEXT* cpuHevc;
    BYTE* cpuMirror;
    UINT32 cpuStride;
    BOOL gpuAheadValid;
    ConsoleRect gpuAheadBox;
    ConsoleRect frameDirty[GFX_FRAME_DIRTY_CAP];
    UINT32 frameDirtyCount;
    BOOL frameDirtyFull;
    BOOL mappedToOutput;
    UINT32 originX, originY;
    UINT64 mappedWindowId;
    UINT32 mappedWidth, mappedHeight;
    UINT32 lastNotifiedGpuW, lastNotifiedGpuH;
    BOOL windowSurfaceDirty;
    BOOL hasContent;
    BOOL hasAlphaPlane;
    BOOL sourceHasAlpha;
    INT32 paintMinX, paintMinY, paintMaxX, paintMaxY;
} GfxSurface;

typedef struct {
    BOOL occupied;
    UINT64 cacheKey;
    UINT16 width, height;
    ID3D11Texture2D* tex;
} GfxCacheSlot;

typedef struct {
    ID3D11Texture2D* tex;
    IDXGIKeyedMutex* mutex;
    HANDLE sharedHandle;
    UINT64 readKey;
    UINT64 returnKey;
    UINT64 expectedAcquireKey;
    BOOL handedOut;
} GfxPoolSlot;

#define GFX_RAIL_PROBE_COLS 6u
#define GFX_RAIL_PROBE_ROWS 5u
#define GFX_RAIL_PROBE_COUNT (GFX_RAIL_PROBE_COLS * GFX_RAIL_PROBE_ROWS)

typedef struct {
    BOOL valid;
    BOOL uniform;
    BOOL perimeterUniform;
    UINT32 opaqueCount;
    UINT8 domB, domG, domR;
} GfxRailSignature;

typedef struct {
    UINT32 windowId;
    HWND hwnd;
    void* dcompTarget;
    void* dcompVisual;
    IDXGISwapChain1* swapChain;
    ID3D11RenderTargetView* backRtv;
    UINT32 width, height;
    UINT32 fullFramesRemaining;
    BOOL needCommit;
    BOOL hasPresentedFrame;
    BOOL guestMinimized;
    BOOL hostWasIconic;
    BOOL restoreGateActive;
    BOOL restoreDeferred;
    UINT64 restoreGateStartMs;
    UINT32 restoreGatedCount;
    GfxRailSignature preMinSig;
} GfxRailTarget;

typedef struct {
    UINT32 windowId;
    UINT32 width, height;
} GfxRailGpuNotify;

struct ConsoleGfx {
    ConsoleContext* c;
    RdpgfxClientContext* rdpgfx;
    CRITICAL_SECTION lock;
    /* When both are needed, acquire lock before poolLock. TakeLatest uses only poolLock. */
    CRITICAL_SECTION poolLock;
    ID3D11Device* dev;
    ID3D11DeviceContext* ctx;
    IMFDXGIDeviceManager* dxgiMgr;
    UINT32 resetToken;
    BOOL mfStarted;
    BOOL canDxgiMft;
    int64_t adapterLuid;

    ID3D11VertexShader* vsQuad;
    ID3D11PixelShader* psSolidFill;
    ID3D11PixelShader* psAvc420;
    ID3D11PixelShader* psAvc444Luma;
    ID3D11PixelShader* psAvc444ChromaV1;
    ID3D11PixelShader* psAvc444ChromaV2;
    ID3D11PixelShader* psAvc444ToBgra;
    ID3D11PixelShader* psRailPremult;
    ID3D11PixelShader* psRailAlpha;
    ID3D11PixelShader* psRailCopyRgb;
    ID3D11RasterizerState* rsNone;
    ID3D11BlendState* bsRgbOnly;
    ID3D11BlendState* bsAlphaOnly;
    ID3D11Buffer* paramsCb;

    IDXGIFactory2* dxgiFactory2;
    void* dcompDev;
    BOOL railGpuEnabled;
    GfxRailTarget railTargets[GFX_MAX_SURFACES];
    UINT32 railTargetCount;

    ID3D11Texture2D* stagingTex;
    UINT32 stagingW, stagingH;
    ID3D11Texture2D* probeTex;
    ID3D11Texture2D* railProbeTex;
    ID3D11Texture2D* uploadTex;
    ID3D11ShaderResourceView* uploadSrv;
    UINT32 uploadW, uploadH;
    ID3D11Texture2D* alphaTex;
    ID3D11ShaderResourceView* alphaSrv;
    UINT32 alphaW, alphaH;
    UINT32 readbackCount;

    rdpCodecs* codecs;
    UINT32 preparedCodecFlags;

    GfxSurface** surfaces;
    UINT32 surfaceCount, surfaceCap;
    UINT64 surfaceBytes, cacheBytes;
    GfxCacheSlot* cache;
    UINT32 cacheCap;

    UINT32 outputWidth, outputHeight;
    BOOL hasMappedSurface;
    UINT16 mappedSurfaceId;
    BOOL inFrame;
    UINT32 activeFrameId;
    volatile LONG seenCodecMask;
    UINT32 totalFramesDecoded;
    BOOL awaitingFullResizeFrame;
    UINT64 resizeGateStartMs;

    GfxPoolSlot pool[GFX_GPU_POOL_SLOTS];
    UINT32 poolW, poolH;
    UINT32 lastPublishedSlot;
    INT32 latestSlot;
    UINT64 epoch;
    UINT64 gpuSeq;
    UINT64 syncedCpuSeq;
    UINT64 nextMutexKey;
    BOOL gpuReadyForTake;

    UINT32 gpuOpenCount;
    BOOL cpuForced;
    exhv_gpu_callback gpuCallback;
    void* gpuCallbackUser;
};

static void nv12_tex_free(GfxNv12Tex* t) {
    safe_release(t->srvUV);
    safe_release(t->srvY);
    safe_release(t->tex);
    memset(t, 0, sizeof(*t));
}

static BOOL nv12_tex_ensure(ConsoleGfx* gfx, GfxNv12Tex* t, UINT32 w, UINT32 h) {
    if (t->tex && t->width == w && t->height == h) return TRUE;
    nv12_tex_free(t);
    D3D11_TEXTURE2D_DESC td = {
        .Width = w, .Height = h, .MipLevels = 1, .ArraySize = 1,
        .Format = DXGI_FORMAT_NV12, .SampleDesc = {1, 0},
        .Usage = D3D11_USAGE_DEFAULT, .BindFlags = D3D11_BIND_SHADER_RESOURCE,
        .CPUAccessFlags = 0, .MiscFlags = 0
    };
    if (FAILED(ID3D11Device_CreateTexture2D(gfx->dev, &td, NULL, &t->tex))) return FALSE;
    D3D11_SHADER_RESOURCE_VIEW_DESC srvd;
    memset(&srvd, 0, sizeof(srvd));
    srvd.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
    srvd.Texture2D.MipLevels = 1;
    srvd.Format = DXGI_FORMAT_R8_UNORM;
    if (FAILED(ID3D11Device_CreateShaderResourceView(gfx->dev, (ID3D11Resource*)t->tex, &srvd, &t->srvY))) {
        nv12_tex_free(t);
        return FALSE;
    }
    srvd.Format = DXGI_FORMAT_R8G8_UNORM;
    if (FAILED(ID3D11Device_CreateShaderResourceView(gfx->dev, (ID3D11Resource*)t->tex, &srvd, &t->srvUV))) {
        nv12_tex_free(t);
        return FALSE;
    }
    t->width = w;
    t->height = h;
    return TRUE;
}

static void h264_decoder_free(GfxH264Decoder* d) {
    safe_release(d->allocOutSample);
    if (d->mft) {
        (void)IMFTransform_ProcessMessage(d->mft, MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0);
        safe_release(d->mft);
    }
    memset(d, 0, sizeof(*d));
}

static void surface_free(GfxSurface* s) {
    if (!s) return;
    h264_decoder_free(&s->mainDec);
    h264_decoder_free(&s->auxDec);
    h264_decoder_free(&s->hevcDec);
    if (s->cpuH264) { h264_context_free(s->cpuH264); s->cpuH264 = NULL; }
    if (s->cpuHevc) { freerdp_hevc_context_free(s->cpuHevc); s->cpuHevc = NULL; }
    nv12_tex_free(&s->mainNv12);
    nv12_tex_free(&s->auxNv12);
    nv12_tex_free(&s->hevcNv12);
    safe_release(s->srvY444); safe_release(s->srvU444); safe_release(s->srvV444);
    safe_release(s->rtvY444); safe_release(s->rtvU444); safe_release(s->rtvV444);
    safe_release(s->texY444); safe_release(s->texU444); safe_release(s->texV444);
    safe_release(s->texMoveScratch);
    safe_release(s->srvBGRA);
    safe_release(s->rtvBGRA);
    safe_release(s->texBGRA);
    free(s->cpuMirror);
    free(s);
}

static GfxSurface* gfx_find_surface(ConsoleGfx* gfx, UINT16 surfaceId) {
    for (UINT32 i = 0; i < gfx->surfaceCount; i++) {
        if (gfx->surfaces[i] && gfx->surfaces[i]->surfaceId == surfaceId) return gfx->surfaces[i];
    }
    return NULL;
}

static void pool_release_slots(GfxPoolSlot* slots) {
    for (UINT32 i = 0; i < GFX_GPU_POOL_SLOTS; i++) {
        if (slots[i].sharedHandle) CloseHandle(slots[i].sharedHandle);
        safe_release(slots[i].mutex);
        safe_release(slots[i].tex);
    }
}

static BOOL pool_resize(ConsoleGfx* gfx, UINT32 w, UINT32 h) {
    GfxPoolSlot replacement[GFX_GPU_POOL_SLOTS] = {0};
    GfxPoolSlot retired[GFX_GPU_POOL_SLOTS];
    D3D11_TEXTURE2D_DESC td = {
        .Width = w, .Height = h, .MipLevels = 1, .ArraySize = 1,
        .Format = DXGI_FORMAT_B8G8R8A8_UNORM, .SampleDesc = {1, 0},
        .Usage = D3D11_USAGE_DEFAULT,
        .BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET,
        .CPUAccessFlags = 0,
        .MiscFlags = D3D11_RESOURCE_MISC_SHARED_NTHANDLE | D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX
    };
    for (UINT32 i = 0; i < GFX_GPU_POOL_SLOTS; i++) {
        GfxPoolSlot* s = &replacement[i];
        if (FAILED(ID3D11Device_CreateTexture2D(gfx->dev, &td, NULL, &s->tex))) {
            goto fail;
        }
        if (FAILED(ID3D11Texture2D_QueryInterface(s->tex, &kIID_IDXGIKeyedMutex, (void**)&s->mutex))) {
            goto fail;
        }
        IDXGIResource1* res1 = NULL;
        if (FAILED(ID3D11Texture2D_QueryInterface(s->tex, &kIID_IDXGIResource1, (void**)&res1))) {
            goto fail;
        }
        HRESULT hr = IDXGIResource1_CreateSharedHandle(res1, NULL, GENERIC_ALL, NULL, &s->sharedHandle);
        safe_release(res1);
        if (FAILED(hr) || !s->sharedHandle) {
            goto fail;
        }
    }
    EnterCriticalSection(&gfx->poolLock);
    memcpy(retired, gfx->pool, sizeof(retired));
    memcpy(gfx->pool, replacement, sizeof(replacement));
    gfx->poolW = w;
    gfx->poolH = h;
    gfx->latestSlot = -1;
    gfx->gpuReadyForTake = FALSE;
    gfx->epoch++;
    LeaveCriticalSection(&gfx->poolLock);
    pool_release_slots(retired);
    return TRUE;

fail:
    pool_release_slots(replacement);
    return FALSE;
}

/* The publisher holds gfx->lock, so the pool and its keys survive the wait. */
static INT32 pool_acquire_slot(ConsoleGfx* gfx) {
    INT32 waitSlot = -1;
    UINT64 returnKey = 0;
    EnterCriticalSection(&gfx->poolLock);
    for (UINT32 step = 0; step < GFX_GPU_POOL_SLOTS; step++) {
        UINT32 idx = (gfx->lastPublishedSlot + 1u + step) % GFX_GPU_POOL_SLOTS;
        GfxPoolSlot* slot = &gfx->pool[idx];
        UINT64 key = slot->handedOut ? slot->returnKey : slot->expectedAcquireKey;
        if (IDXGIKeyedMutex_AcquireSync(slot->mutex, key, 0) == S_OK) {
            /* Withdraw an untaken latest frame before overwriting its texture. */
            if ((INT32)idx == gfx->latestSlot) gfx->gpuReadyForTake = FALSE;
            LeaveCriticalSection(&gfx->poolLock);
            return (INT32)idx;
        }
        if (slot->handedOut && waitSlot < 0) {
            waitSlot = (INT32)idx;
            returnKey = slot->returnKey;
        }
    }
    LeaveCriticalSection(&gfx->poolLock);
    if (waitSlot >= 0 && IDXGIKeyedMutex_AcquireSync(gfx->pool[waitSlot].mutex, returnKey, 2) == S_OK)
        return waitSlot;
    return -1;
}

static BOOL ensure_staging(ConsoleGfx* gfx, UINT32 w, UINT32 h) {
    if (gfx->stagingTex && gfx->stagingW >= w && gfx->stagingH >= h) return TRUE;
    UINT32 nw = u32_max(gfx->stagingW, w);
    UINT32 nh = u32_max(gfx->stagingH, h);
    safe_release(gfx->stagingTex);
    gfx->stagingTex = NULL;
    gfx->stagingW = gfx->stagingH = 0;
    D3D11_TEXTURE2D_DESC td = {
        .Width = nw, .Height = nh, .MipLevels = 1, .ArraySize = 1,
        .Format = DXGI_FORMAT_B8G8R8A8_UNORM, .SampleDesc = {1, 0},
        .Usage = D3D11_USAGE_STAGING, .BindFlags = 0,
        .CPUAccessFlags = D3D11_CPU_ACCESS_READ, .MiscFlags = 0
    };
    if (FAILED(ID3D11Device_CreateTexture2D(gfx->dev, &td, NULL, &gfx->stagingTex))) return FALSE;
    gfx->stagingW = nw;
    gfx->stagingH = nh;
    return TRUE;
}

static BOOL ensure_alpha_upload(ConsoleGfx* gfx, UINT32 w, UINT32 h) {
    if (gfx->alphaTex && gfx->alphaSrv && gfx->alphaW >= w && gfx->alphaH >= h) return TRUE;
    UINT32 nw = u32_max(gfx->alphaW, w);
    UINT32 nh = u32_max(gfx->alphaH, h);
    safe_release(gfx->alphaSrv);
    safe_release(gfx->alphaTex);
    gfx->alphaSrv = NULL;
    gfx->alphaTex = NULL;
    gfx->alphaW = gfx->alphaH = 0;
    D3D11_TEXTURE2D_DESC td = {
        .Width = nw, .Height = nh, .MipLevels = 1, .ArraySize = 1,
        .Format = DXGI_FORMAT_R8_UNORM, .SampleDesc = {1, 0},
        .Usage = D3D11_USAGE_DEFAULT, .BindFlags = D3D11_BIND_SHADER_RESOURCE,
        .CPUAccessFlags = 0, .MiscFlags = 0
    };
    if (FAILED(ID3D11Device_CreateTexture2D(gfx->dev, &td, NULL, &gfx->alphaTex)) ||
        FAILED(ID3D11Device_CreateShaderResourceView(gfx->dev, (ID3D11Resource*)gfx->alphaTex, NULL, &gfx->alphaSrv))) {
        safe_release(gfx->alphaSrv);
        safe_release(gfx->alphaTex);
        gfx->alphaSrv = NULL;
        gfx->alphaTex = NULL;
        return FALSE;
    }
    gfx->alphaW = nw;
    gfx->alphaH = nh;
    return TRUE;
}

static BOOL ensure_bgra_upload(ConsoleGfx* gfx, UINT32 w, UINT32 h) {
    if (gfx->uploadTex && gfx->uploadSrv && gfx->uploadW >= w && gfx->uploadH >= h) return TRUE;
    UINT32 nw = u32_max(gfx->uploadW, w);
    UINT32 nh = u32_max(gfx->uploadH, h);
    safe_release(gfx->uploadSrv);
    safe_release(gfx->uploadTex);
    gfx->uploadSrv = NULL;
    gfx->uploadTex = NULL;
    gfx->uploadW = gfx->uploadH = 0;
    D3D11_TEXTURE2D_DESC td = {
        .Width = nw, .Height = nh, .MipLevels = 1, .ArraySize = 1,
        .Format = DXGI_FORMAT_B8G8R8A8_UNORM, .SampleDesc = {1, 0},
        .Usage = D3D11_USAGE_DEFAULT, .BindFlags = D3D11_BIND_SHADER_RESOURCE,
        .CPUAccessFlags = 0, .MiscFlags = 0
    };
    if (FAILED(ID3D11Device_CreateTexture2D(gfx->dev, &td, NULL, &gfx->uploadTex)) ||
        FAILED(ID3D11Device_CreateShaderResourceView(gfx->dev, (ID3D11Resource*)gfx->uploadTex, NULL, &gfx->uploadSrv))) {
        safe_release(gfx->uploadSrv);
        safe_release(gfx->uploadTex);
        gfx->uploadSrv = NULL;
        gfx->uploadTex = NULL;
        return FALSE;
    }
    gfx->uploadW = nw;
    gfx->uploadH = nh;
    return TRUE;
}

static BOOL ensure_surface_yuv444(ConsoleGfx* gfx, GfxSurface* s) {
    if (s->texY444 && s->texU444 && s->texV444) return TRUE;
    D3D11_TEXTURE2D_DESC td = {
        .Width = s->width, .Height = s->height, .MipLevels = 1, .ArraySize = 1,
        .Format = DXGI_FORMAT_R8_UNORM, .SampleDesc = {1, 0},
        .Usage = D3D11_USAGE_DEFAULT,
        .BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE,
        .CPUAccessFlags = 0, .MiscFlags = 0
    };
    if (FAILED(ID3D11Device_CreateTexture2D(gfx->dev, &td, NULL, &s->texY444)) ||
        FAILED(ID3D11Device_CreateTexture2D(gfx->dev, &td, NULL, &s->texU444)) ||
        FAILED(ID3D11Device_CreateTexture2D(gfx->dev, &td, NULL, &s->texV444)) ||
        FAILED(ID3D11Device_CreateRenderTargetView(gfx->dev, (ID3D11Resource*)s->texY444, NULL, &s->rtvY444)) ||
        FAILED(ID3D11Device_CreateRenderTargetView(gfx->dev, (ID3D11Resource*)s->texU444, NULL, &s->rtvU444)) ||
        FAILED(ID3D11Device_CreateRenderTargetView(gfx->dev, (ID3D11Resource*)s->texV444, NULL, &s->rtvV444)) ||
        FAILED(ID3D11Device_CreateShaderResourceView(gfx->dev, (ID3D11Resource*)s->texY444, NULL, &s->srvY444)) ||
        FAILED(ID3D11Device_CreateShaderResourceView(gfx->dev, (ID3D11Resource*)s->texU444, NULL, &s->srvU444)) ||
        FAILED(ID3D11Device_CreateShaderResourceView(gfx->dev, (ID3D11Resource*)s->texV444, NULL, &s->srvV444))) {
        return FALSE;
    }
    return TRUE;
}

static void surface_mark_gpu_ahead(GfxSurface* s, ConsoleRect r) {
    if (r.right <= r.left || r.bottom <= r.top) return;
    if (!s->gpuAheadValid) {
        s->gpuAheadBox = r;
        s->gpuAheadValid = TRUE;
    } else {
        s->gpuAheadBox.left = i32_min(s->gpuAheadBox.left, r.left);
        s->gpuAheadBox.top = i32_min(s->gpuAheadBox.top, r.top);
        s->gpuAheadBox.right = i32_max(s->gpuAheadBox.right, r.right);
        s->gpuAheadBox.bottom = i32_max(s->gpuAheadBox.bottom, r.bottom);
    }
}

static void surface_record_dirty(GfxSurface* s, ConsoleRect r) {
    r.left = i32_max(0, i32_min((INT32)s->width, r.left));
    r.top = i32_max(0, i32_min((INT32)s->height, r.top));
    r.right = i32_max(r.left, i32_min((INT32)s->width, r.right));
    r.bottom = i32_max(r.top, i32_min((INT32)s->height, r.bottom));
    if (r.right <= r.left || r.bottom <= r.top) return;
    s->hasContent = TRUE;
    if (r.left < s->paintMinX) s->paintMinX = r.left;
    if (r.top < s->paintMinY) s->paintMinY = r.top;
    if (r.right > s->paintMaxX) s->paintMaxX = r.right;
    if (r.bottom > s->paintMaxY) s->paintMaxY = r.bottom;
    if (s->frameDirtyFull) return;
    for (UINT32 i = 0; i < s->frameDirtyCount; i++) {
        ConsoleRect* e = &s->frameDirty[i];
        if (e->left <= r.left && e->top <= r.top && e->right >= r.right && e->bottom >= r.bottom) return;
        if (r.left <= e->left && r.top <= e->top && r.right >= e->right && r.bottom >= e->bottom) {
            *e = r;
            return;
        }
    }
    if (s->frameDirtyCount < GFX_FRAME_DIRTY_CAP) {
        s->frameDirty[s->frameDirtyCount++] = r;
    } else {
        s->frameDirtyFull = TRUE;
    }
}

static BOOL surface_readback_rect_to_cpu(ConsoleGfx* gfx, GfxSurface* s, ConsoleRect r, BYTE* dst, UINT32 dstStride) {
    INT32 l = i32_max(0, r.left), t = i32_max(0, r.top);
    INT32 ri = i32_min((INT32)s->width, r.right), b = i32_min((INT32)s->height, r.bottom);
    if (ri <= l || b <= t) return TRUE;
    UINT32 rw = (UINT32)(ri - l), rh = (UINT32)(b - t);
    if (!ensure_staging(gfx, rw, rh)) return FALSE;
    gfx->readbackCount++;
    D3D11_BOX box = { (UINT)l, (UINT)t, 0, (UINT)ri, (UINT)b, 1 };
    ID3D11DeviceContext_CopySubresourceRegion(gfx->ctx, (ID3D11Resource*)gfx->stagingTex, 0, 0, 0, 0,
                                              (ID3D11Resource*)s->texBGRA, 0, &box);
    D3D11_MAPPED_SUBRESOURCE map;
    if (FAILED(ID3D11DeviceContext_Map(gfx->ctx, (ID3D11Resource*)gfx->stagingTex, 0, D3D11_MAP_READ, 0, &map)))
        return FALSE;
    const BYTE* sp = (const BYTE*)map.pData;
    size_t rowBytes = (size_t)rw * 4u;
    for (UINT32 y = 0; y < rh; y++) {
        memcpy(dst + ((size_t)(t + (INT32)y) * dstStride + (size_t)l * 4u),
               sp + (size_t)y * map.RowPitch, rowBytes);
    }
    ID3D11DeviceContext_Unmap(gfx->ctx, (ID3D11Resource*)gfx->stagingTex, 0);
    return TRUE;
}

static BOOL surface_ensure_cpu_mirror(ConsoleGfx* gfx, GfxSurface* s, ConsoleRect needRect, BOOL syncExisting) {
    if (!s->cpuMirror) {
        s->cpuStride = s->width * 4u;
        s->cpuMirror = calloc((size_t)s->height, s->cpuStride);
        if (!s->cpuMirror) return FALSE;
    }
    if (!syncExisting || !s->gpuAheadValid) return TRUE;
    ConsoleRect ov = {
        i32_max(needRect.left, s->gpuAheadBox.left),
        i32_max(needRect.top, s->gpuAheadBox.top),
        i32_min(needRect.right, s->gpuAheadBox.right),
        i32_min(needRect.bottom, s->gpuAheadBox.bottom)
    };
    if (ov.right > ov.left && ov.bottom > ov.top) {
        if (!surface_readback_rect_to_cpu(gfx, s, ov, s->cpuMirror, s->cpuStride)) return FALSE;
        if (ov.left <= s->gpuAheadBox.left && ov.top <= s->gpuAheadBox.top &&
            ov.right >= s->gpuAheadBox.right && ov.bottom >= s->gpuAheadBox.bottom) {
            s->gpuAheadValid = FALSE;
        }
    }
    return TRUE;
}

static void draw_shader_begin(ConsoleGfx* gfx, ID3D11PixelShader* ps, UINT numRtv,
                              ID3D11RenderTargetView* const* rtvs, UINT numSrv,
                              ID3D11ShaderResourceView* const* srvs,
                              UINT32 surfW, UINT32 surfH);
static void draw_shader_set_rgb_only(ConsoleGfx* gfx, BOOL rgbOnly);
static void draw_shader_quad(ConsoleGfx* gfx, ConsoleRect rect, UINT32 surfW, UINT32 surfH,
                             UINT32 extraZ, UINT32 extraW);
static void draw_shader_end(ConsoleGfx* gfx);

static void surface_fill_cpu_alpha_opaque(GfxSurface* s, INT32 l, INT32 t, INT32 ri, INT32 b) {
    if (!s || !s->cpuMirror || ri <= l || b <= t) return;
    UINT32 count = (UINT32)(ri - l);
    for (INT32 y = t; y < b; y++) {
        uint32_t* p32 = (uint32_t*)(s->cpuMirror + (size_t)y * s->cpuStride + (size_t)l * 4u);
        UINT32 x = 0;
        if (((uintptr_t)p32 & 7u) != 0 && x < count) {
            p32[x++] |= 0xFF000000u;
        }
        uint64_t* p64 = (uint64_t*)(p32 + x);
        UINT32 pairs = (count - x) >> 1;
        for (UINT32 i = 0; i < pairs; i++) p64[i] |= 0xFF000000FF000000ULL;
        x += pairs << 1;
        if (x < count) p32[x] |= 0xFF000000u;
    }
}

static void surface_upload_cpu_rect(ConsoleGfx* gfx, GfxSurface* s, ConsoleRect r) {
    INT32 l = i32_max(0, r.left), t = i32_max(0, r.top);
    INT32 ri = i32_min((INT32)s->width, r.right), b = i32_min((INT32)s->height, r.bottom);
    if (ri <= l || b <= t || !s->cpuMirror) return;
    /* When a RAIL surface holds a GPU-resident alpha plane, upload CPU-decoded RGB
     * rects through a scratch SRV + RGB-only write mask so alpha stays on GPU with
     * zero GPU->CPU readback. */
    if (s->hasAlphaPlane && s->pixelFormat == PIXEL_FORMAT_BGRA32 &&
        gfx->psRailCopyRgb && gfx->bsRgbOnly) {
        UINT32 rw = (UINT32)(ri - l), rh = (UINT32)(b - t);
        if (ensure_bgra_upload(gfx, rw, rh)) {
            D3D11_BOX upBox = { 0, 0, 0, rw, rh, 1 };
            const BYTE* src = s->cpuMirror + (size_t)t * s->cpuStride + (size_t)l * 4u;
            ID3D11DeviceContext_UpdateSubresource(gfx->ctx, (ID3D11Resource*)gfx->uploadTex, 0, &upBox, src, s->cpuStride, 0);
            ConsoleRect dstRect = { l, t, ri, b };
            draw_shader_begin(gfx, gfx->psRailCopyRgb, 1, &s->rtvBGRA, 1, &gfx->uploadSrv, s->width, s->height);
            draw_shader_set_rgb_only(gfx, TRUE);
            draw_shader_quad(gfx, dstRect, s->width, s->height, 0, 0);
            draw_shader_end(gfx);
            surface_mark_gpu_ahead(s, dstRect);
            return;
        }
    }
    /* Set opaque alpha cleanly before upload for XRGB surfaces, including RAIL XRGB
     * surfaces promoted to BGRA32 before any separate ALPHA plane arrives (FreeRDP's
     * YUV->BGRX CPU decoders intentionally leave the destination alpha byte untouched). */
    if (s->pixelFormat == PIXEL_FORMAT_BGRX32 || (!s->sourceHasAlpha && !s->hasAlphaPlane)) {
        surface_fill_cpu_alpha_opaque(s, l, t, ri, b);
    }
    D3D11_BOX box = { (UINT)l, (UINT)t, 0, (UINT)ri, (UINT)b, 1 };
    const BYTE* src = s->cpuMirror + (size_t)t * s->cpuStride + (size_t)l * 4u;
    ID3D11DeviceContext_UpdateSubresource(gfx->ctx, (ID3D11Resource*)s->texBGRA, 0, &box, src, s->cpuStride, 0);
}

/* Upload a non-overlapping REGION16 without touching gap pixels: merges exact full-box coverage
 * and vertically adjacent identical-width runs into fewer UpdateSubresource driver calls. */
static void surface_upload_region16(ConsoleGfx* gfx, GfxSurface* s, const REGION16* region) {
    UINT32 nrects = 0;
    const RECTANGLE_16* rects = region16_rects(region, &nrects);
    if (!rects || nrects == 0) return;

    UINT64 sumArea = 0;
    ConsoleRect bbox = { (INT32)s->width, (INT32)s->height, 0, 0 };
    UINT32 valid = 0;
    for (UINT32 i = 0; i < nrects; i++) {
        INT32 l = i32_max(0, rects[i].left);
        INT32 t = i32_max(0, rects[i].top);
        INT32 ri = i32_min((INT32)s->width, rects[i].right);
        INT32 b = i32_min((INT32)s->height, rects[i].bottom);
        if (ri <= l || b <= t) continue;
        sumArea += (UINT64)(ri - l) * (UINT64)(b - t);
        if (l < bbox.left) bbox.left = l;
        if (t < bbox.top) bbox.top = t;
        if (ri > bbox.right) bbox.right = ri;
        if (b > bbox.bottom) bbox.bottom = b;
        valid++;
    }
    if (valid == 0) return;

    UINT64 bboxArea = (UINT64)(bbox.right - bbox.left) * (UINT64)(bbox.bottom - bbox.top);
    if (valid == 1 || sumArea == bboxArea) {
        surface_upload_cpu_rect(gfx, s, bbox);
        surface_record_dirty(s, bbox);
        return;
    }

    BOOL havePending = FALSE;
    ConsoleRect pending = { 0, 0, 0, 0 };
    for (UINT32 i = 0; i < nrects; i++) {
        ConsoleRect rr = {
            i32_max(0, rects[i].left), i32_max(0, rects[i].top),
            i32_min((INT32)s->width, rects[i].right), i32_min((INT32)s->height, rects[i].bottom)
        };
        if (rr.right <= rr.left || rr.bottom <= rr.top) continue;
        if (havePending && rr.left == pending.left && rr.right == pending.right && rr.top == pending.bottom) {
            pending.bottom = rr.bottom;
        } else if (havePending && rr.top == pending.top && rr.bottom == pending.bottom && rr.left == pending.right) {
            pending.right = rr.right;
        } else {
            if (havePending) {
                surface_upload_cpu_rect(gfx, s, pending);
                surface_record_dirty(s, pending);
            }
            pending = rr;
            havePending = TRUE;
        }
    }
    if (havePending) {
        surface_upload_cpu_rect(gfx, s, pending);
        surface_record_dirty(s, pending);
    }
}

static void draw_shader_begin(ConsoleGfx* gfx, ID3D11PixelShader* ps, UINT numRtv,
                              ID3D11RenderTargetView* const* rtvs, UINT numSrv,
                              ID3D11ShaderResourceView* const* srvs,
                              UINT32 surfW, UINT32 surfH) {
    ID3D11DeviceContext_RSSetState(gfx->ctx, gfx->rsNone);
    ID3D11DeviceContext_OMSetBlendState(gfx->ctx, NULL, NULL, 0xFFFFFFFFu);
    D3D11_VIEWPORT vp = { 0.0f, 0.0f, (float)surfW, (float)surfH, 0.0f, 1.0f };
    ID3D11DeviceContext_RSSetViewports(gfx->ctx, 1, &vp);
    ID3D11DeviceContext_OMSetRenderTargets(gfx->ctx, numRtv, rtvs, NULL);
    ID3D11DeviceContext_VSSetShader(gfx->ctx, gfx->vsQuad, NULL, 0);
    ID3D11DeviceContext_VSSetConstantBuffers(gfx->ctx, 0, 1, &gfx->paramsCb);
    ID3D11DeviceContext_PSSetShader(gfx->ctx, ps, NULL, 0);
    ID3D11DeviceContext_PSSetConstantBuffers(gfx->ctx, 0, 1, &gfx->paramsCb);
    if (numSrv > 0) ID3D11DeviceContext_PSSetShaderResources(gfx->ctx, 0, numSrv, srvs);
    ID3D11DeviceContext_IASetPrimitiveTopology(gfx->ctx, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
}

static void draw_shader_set_rgb_only(ConsoleGfx* gfx, BOOL rgbOnly) {
    ID3D11DeviceContext_OMSetBlendState(gfx->ctx, rgbOnly ? gfx->bsRgbOnly : NULL, NULL, 0xFFFFFFFFu);
}

static void draw_shader_quad(ConsoleGfx* gfx, ConsoleRect rect, UINT32 surfW, UINT32 surfH,
                             UINT32 extraZ, UINT32 extraW) {
    if (rect.right <= rect.left || rect.bottom <= rect.top) return;
    GfxParamsCB cb = {
        { (uint32_t)rect.left, (uint32_t)rect.top, (uint32_t)rect.right, (uint32_t)rect.bottom },
        { surfW, surfH, extraZ, extraW }
    };
    ID3D11DeviceContext_UpdateSubresource(gfx->ctx, (ID3D11Resource*)gfx->paramsCb, 0, NULL, &cb, 0, 0);
    ID3D11DeviceContext_Draw(gfx->ctx, 4, 0);
}

static void draw_shader_end(ConsoleGfx* gfx) {
    ID3D11ShaderResourceView* nullSrv[4] = { NULL, NULL, NULL, NULL };
    ID3D11RenderTargetView* nullRtv[4] = { NULL, NULL, NULL, NULL };
    ID3D11DeviceContext_OMSetBlendState(gfx->ctx, NULL, NULL, 0xFFFFFFFFu);
    ID3D11DeviceContext_PSSetShaderResources(gfx->ctx, 0, 4, nullSrv);
    ID3D11DeviceContext_OMSetRenderTargets(gfx->ctx, 4, nullRtv, NULL);
}

static void draw_shader_rect(ConsoleGfx* gfx, ID3D11PixelShader* ps, UINT numRtv,
                             ID3D11RenderTargetView* const* rtvs, UINT numSrv,
                             ID3D11ShaderResourceView* const* srvs,
                             ConsoleRect rect, UINT32 surfW, UINT32 surfH,
                             UINT32 extraZ, UINT32 extraW) {
    if (rect.right <= rect.left || rect.bottom <= rect.top) return;
    draw_shader_begin(gfx, ps, numRtv, rtvs, numSrv, srvs, surfW, surfH);
    draw_shader_quad(gfx, rect, surfW, surfH, extraZ, extraW);
    draw_shader_end(gfx);
}

static BOOL set_mft_nv12_output(IMFTransform* mft, UINT32* outW, UINT32* outH) {
    for (DWORD i = 0; ; i++) {
        IMFMediaType* ot = NULL;
        HRESULT hr = IMFTransform_GetOutputAvailableType(mft, 0, i, &ot);
        if (FAILED(hr) || !ot) break;
        GUID sub = {0};
        if (SUCCEEDED(IMFMediaType_GetGUID(ot, &kMF_MT_SUBTYPE, &sub)) &&
            memcmp(&sub, &kMFVideoFormat_NV12, sizeof(GUID)) == 0) {
            UINT64 fs = 0;
            if (SUCCEEDED(IMFMediaType_GetUINT64(ot, &kMF_MT_FRAME_SIZE, &fs))) {
                *outW = (UINT32)(fs >> 32);
                *outH = (UINT32)(fs & 0xFFFFFFFFu);
            }
            hr = IMFTransform_SetOutputType(mft, 0, ot, 0);
            safe_release(ot);
            return SUCCEEDED(hr);
        }
        safe_release(ot);
    }
    return FALSE;
}

static BOOL h264_decoder_init_dxgi(ConsoleGfx* gfx, GfxH264Decoder* d, UINT32 w, UINT32 h) {
    if (!gfx->canDxgiMft || !gfx->dxgiMgr || !g_apis.pMFCreateMediaType) return FALSE;
    HRESULT coHr = CoInitializeEx(NULL, COINIT_MULTITHREADED);
    BOOL didCo = (coHr == S_OK || coHr == S_FALSE);
    IMFTransform* mft = NULL;
    HRESULT hr = CoCreateInstance(&kCLSID_CMSH264DecoderMFT, NULL, CLSCTX_INPROC_SERVER,
                                  &kIID_IMFTransform, (void**)&mft);
    if (FAILED(hr) || !mft) {
        if (didCo) CoUninitialize();
        return FALSE;
    }

    ICodecAPI* capi = NULL;
    if (SUCCEEDED(IMFTransform_QueryInterface(mft, &kIID_ICodecAPI, (void**)&capi)) && capi) {
        VARIANT v;
        memset(&v, 0, sizeof(v));
        v.vt = VT_UI4;
        v.ulVal = 1;
        (void)ICodecAPI_SetValue(capi, &kCODECAPI_AVLowLatencyMode, &v);
        safe_release(capi);
    }

    hr = IMFTransform_ProcessMessage(mft, MFT_MESSAGE_SET_D3D_MANAGER, (ULONG_PTR)gfx->dxgiMgr);
    if (FAILED(hr)) {
        safe_release(mft);
        if (didCo) CoUninitialize();
        return FALSE;
    }

    IMFMediaType* inType = NULL;
    if (FAILED(g_apis.pMFCreateMediaType(&inType)) || !inType) {
        safe_release(mft);
        if (didCo) CoUninitialize();
        return FALSE;
    }
    UINT32 initW = w ? ((w + 15u) & ~15u) : 64u;
    UINT32 initH = h ? ((h + 15u) & ~15u) : 64u;
    (void)IMFMediaType_SetGUID(inType, &kMF_MT_MAJOR_TYPE, &kMFMediaType_Video);
    (void)IMFMediaType_SetGUID(inType, &kMF_MT_SUBTYPE, &kMFVideoFormat_H264);
    (void)IMFMediaType_SetUINT32(inType, &kMF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
    (void)IMFMediaType_SetUINT64(inType, &kMF_MT_FRAME_SIZE, ((UINT64)initW << 32) | initH);
    hr = IMFTransform_SetInputType(mft, 0, inType, 0);
    safe_release(inType);
    if (FAILED(hr)) {
        safe_release(mft);
        if (didCo) CoUninitialize();
        return FALSE;
    }

    UINT32 outW = initW, outH = initH;
    if (!set_mft_nv12_output(mft, &outW, &outH)) {
        safe_release(mft);
        if (didCo) CoUninitialize();
        return FALSE;
    }

    MFT_OUTPUT_STREAM_INFO osi;
    memset(&osi, 0, sizeof(osi));
    (void)IMFTransform_GetOutputStreamInfo(mft, 0, &osi);
    d->providerSuppliesSamples = ((osi.dwFlags & MFT_OUTPUT_STREAM_PROVIDES_SAMPLES) != 0);
    if (!d->providerSuppliesSamples && g_apis.pMFCreateSample) {
        if (FAILED(g_apis.pMFCreateSample(&d->allocOutSample))) {
            safe_release(mft);
            if (didCo) CoUninitialize();
            return FALSE;
        }
    }

    (void)IMFTransform_ProcessMessage(mft, MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
    (void)IMFTransform_ProcessMessage(mft, MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);
    d->mft = mft;
    d->outWidth = outW;
    d->outHeight = outH;
    d->initialized = TRUE;
    if (didCo) CoUninitialize();
    return TRUE;
}

static BOOL h264_feed_sample(IMFTransform* mft, const BYTE* data, UINT32 len, UINT64 pts) {
    IMFSample* samp = NULL;
    IMFMediaBuffer* buf = NULL;
    BYTE* ptr = NULL;
    if (FAILED(g_apis.pMFCreateSample(&samp)) || FAILED(g_apis.pMFCreateMemoryBuffer(len, &buf))) {
        safe_release(buf); safe_release(samp);
        return FALSE;
    }
    if (FAILED(IMFMediaBuffer_Lock(buf, &ptr, NULL, NULL))) {
        safe_release(buf); safe_release(samp);
        return FALSE;
    }
    memcpy(ptr, data, len);
    (void)IMFMediaBuffer_Unlock(buf);
    (void)IMFMediaBuffer_SetCurrentLength(buf, len);
    (void)IMFSample_AddBuffer(samp, buf);
    (void)IMFSample_SetSampleTime(samp, (LONGLONG)pts);
    (void)IMFSample_SetSampleDuration(samp, 166667);
    HRESULT hr = IMFTransform_ProcessInput(mft, 0, samp, 0);
    safe_release(buf);
    safe_release(samp);
    return SUCCEEDED(hr);
}

/* Skip optional leading Access Unit Delimiter (00 00 01 09 xx or 00 00 00 01 09 xx) so
 * Windows H264 MFT DXGI mode outputs each frame immediately with zero 1-frame buffering lag. */
static void strip_leading_aud(const BYTE** data, UINT32* len) {
    const BYTE* p = *data;
    UINT32 n = *len;
    if (n >= 6 && p[0] == 0 && p[1] == 0 && p[2] == 0 && p[3] == 1 && (p[4] & 0x1Fu) == 9u) {
        for (UINT32 i = 6; i + 3 < n; i++) {
            if (p[i] == 0 && p[i + 1] == 0 && (p[i + 2] == 1 || (p[i + 2] == 0 && p[i + 3] == 1))) {
                *data = p + i;
                *len = n - i;
                return;
            }
        }
    } else if (n >= 5 && p[0] == 0 && p[1] == 0 && p[2] == 1 && (p[3] & 0x1Fu) == 9u) {
        for (UINT32 i = 5; i + 3 < n; i++) {
            if (p[i] == 0 && p[i + 1] == 0 && (p[i + 2] == 1 || (p[i + 2] == 0 && p[i + 3] == 1))) {
                *data = p + i;
                *len = n - i;
                return;
            }
        }
    }
}

/* Returns: 1 = decoded frame copied into dstTex, 0 = need more input, -1 = DXGI MFT fatal / fallback needed */
static int h264_decode_to_nv12(ConsoleGfx* gfx, GfxH264Decoder* d, GfxNv12Tex* dstTex,
                               UINT32 surfW, UINT32 surfH, const BYTE* data, UINT32 len) {
    if (!data || !len) return 0;
    strip_leading_aud(&data, &len);
    if (!d->initialized && !d->failed) {
        if (!h264_decoder_init_dxgi(gfx, d, surfW, surfH)) d->failed = TRUE;
    }
    if (d->mft && !d->failed) {
        UINT64 pts = d->ptsCounter;
        d->ptsCounter += 166667;
        if (!h264_feed_sample(d->mft, data, len, pts)) {
            d->failed = TRUE;
        } else {
            BOOL sawStreamChange = FALSE;
            BOOL retriedInitial = FALSE;
            for (int iter = 0; iter < 12; iter++) {
                MFT_OUTPUT_DATA_BUFFER odb = { 0, d->providerSuppliesSamples ? NULL : d->allocOutSample, 0, NULL };
                DWORD status = 0;
                HRESULT hr = IMFTransform_ProcessOutput(d->mft, 0, 1, &odb, &status);
                safe_release(odb.pEvents);
                if (hr == MF_E_TRANSFORM_STREAM_CHANGE) {
                    UINT32 nw = d->outWidth, nh = d->outHeight;
                    if (!set_mft_nv12_output(d->mft, &nw, &nh)) { d->failed = TRUE; break; }
                    d->outWidth = nw; d->outHeight = nh;
                    sawStreamChange = TRUE;
                    continue;
                }
                if (hr == MF_E_TRANSFORM_NEED_MORE_INPUT) {
                    /* First IDR before DXGI STREAM_CHANGE texture setup often needs a 2nd kick after STREAM_CHANGE. */
                    if (d->outputCount == 0 && sawStreamChange && !retriedInitial) {
                        retriedInitial = TRUE;
                        if (h264_feed_sample(d->mft, data, len, d->ptsCounter)) {
                            d->ptsCounter += 166667;
                            continue;
                        }
                    }
                    return 0;
                }
                if (FAILED(hr) || !odb.pSample) {
                    if (d->providerSuppliesSamples && odb.pSample) safe_release(odb.pSample);
                    d->failed = TRUE;
                    break;
                }
                IMFMediaBuffer* obuf = NULL;
                IMFDXGIBuffer* dxgiBuf = NULL;
                ID3D11Texture2D* decTex = NULL;
                UINT subIdx = 0;
                BOOL copied = FALSE;
                if (SUCCEEDED(IMFSample_GetBufferByIndex(odb.pSample, 0, &obuf)) && obuf &&
                    SUCCEEDED(IMFMediaBuffer_QueryInterface(obuf, &kIID_IMFDXGIBuffer, (void**)&dxgiBuf)) && dxgiBuf &&
                    SUCCEEDED(IMFDXGIBuffer_GetResource(dxgiBuf, &kIID_ID3D11Texture2D, (void**)&decTex)) && decTex) {
                    (void)IMFDXGIBuffer_GetSubresourceIndex(dxgiBuf, &subIdx);
                    D3D11_TEXTURE2D_DESC decDesc;
                    ID3D11Texture2D_GetDesc(decTex, &decDesc);
                    if (decDesc.Format == DXGI_FORMAT_NV12 && nv12_tex_ensure(gfx, dstTex, decDesc.Width, decDesc.Height)) {
                        ID3D11DeviceContext_CopySubresourceRegion(gfx->ctx, (ID3D11Resource*)dstTex->tex, 0, 0, 0, 0,
                                                                  (ID3D11Resource*)decTex, subIdx, NULL);
                        copied = TRUE;
                    }
                }
                safe_release(decTex);
                safe_release(dxgiBuf);
                safe_release(obuf);
                if (d->providerSuppliesSamples) safe_release(odb.pSample);
                if (copied) {
                    d->outputCount++;
                    /* Drain any extra buffered sample? Standard low-latency 1-in 1-out succeeds immediately. */
                    return 1;
                }
                d->failed = TRUE;
                break;
            }
        }
        if (d->failed) {
            safe_release(d->allocOutSample);
            if (d->mft) { safe_release(d->mft); d->mft = NULL; }
        }
    }

    /* Caller falls back cleanly to CPU H264 if DXGI MFT is unavailable/failed. */
    return -1;
}

static BOOL surface_ensure_cpu_h264(GfxSurface* s) {
    if (!s->cpuH264) {
        s->cpuH264 = h264_context_new(FALSE);
        if (!s->cpuH264) return FALSE;
        if (!h264_context_reset(s->cpuH264, s->width, s->height)) return FALSE;
        s->cpuH264HasOutput = FALSE;
    }
    return TRUE;
}

typedef struct {
    BOOL active;
    BYTE* ptr;
    UINT32 count;
    BYTE saved[16];
    BYTE magic[16];
} CpuDecodeProbe;

static void cpu_probe_begin(GfxSurface* s, const RECTANGLE_16* rects, UINT32 numRects, CpuDecodeProbe* p) {
    memset(p, 0, sizeof(*p));
    if (!s || !s->cpuMirror || s->cpuH264HasOutput || !rects || numRects == 0) return;
    for (UINT32 i = 0; i < numRects; i++) {
        INT32 l = i32_max(0, rects[i].left), t = i32_max(0, rects[i].top);
        INT32 ri = i32_min((INT32)s->width, rects[i].right), b = i32_min((INT32)s->height, rects[i].bottom);
        if (ri > l && b > t) {
            UINT32 n = u32_min(4u, (UINT32)(ri - l));
            p->ptr = s->cpuMirror + (size_t)t * s->cpuStride + (size_t)l * 4u;
            p->count = n;
            memcpy(p->saved, p->ptr, (size_t)n * 4u);
            static const BYTE kMagic[16] = {
                0x5A, 0xA5, 0x3C, 0x00, 0xA5, 0x5A, 0xC3, 0x00,
                0x1E, 0xE1, 0x78, 0x00, 0xE1, 0x1E, 0x87, 0x00
            };
            memcpy(p->magic, kMagic, (size_t)n * 4u);
            for (UINT32 k = 0; k < n; k++) p->magic[k * 4u + 3u] = p->saved[k * 4u + 3u];
            memcpy(p->ptr, p->magic, (size_t)n * 4u);
            p->active = TRUE;
            return;
        }
    }
}

static BOOL cpu_probe_decoded(const CpuDecodeProbe* p) {
    if (!p->active) return TRUE;
    for (UINT32 k = 0; k < p->count; k++) {
        if (p->ptr[k * 4u + 0u] != p->magic[k * 4u + 0u] ||
            p->ptr[k * 4u + 1u] != p->magic[k * 4u + 1u] ||
            p->ptr[k * 4u + 2u] != p->magic[k * 4u + 2u])
            return TRUE;
    }
    return FALSE;
}

static void cpu_probe_restore(const CpuDecodeProbe* p) {
    if (p->active && p->ptr && p->count)
        memcpy(p->ptr, p->saved, (size_t)p->count * 4u);
}

static BOOL surface_ensure_cpu_hevc(GfxSurface* s) {
    if (!s->cpuHevc) {
        s->cpuHevc = freerdp_hevc_context_new(FALSE);
        if (!s->cpuHevc) return FALSE;
        if (!freerdp_hevc_context_reset(s->cpuHevc, s->width, s->height)) {
            freerdp_hevc_context_free(s->cpuHevc);
            s->cpuHevc = NULL;
            return FALSE;
        }
    }
    return TRUE;
}

static IMFTransform* activate_hevc_decoder_mft(void) {
    if (!g_apis.pMFTEnumEx) return NULL;
    const MFT_REGISTER_TYPE_INFO inInfo = { kMFMediaType_Video, kMFVideoFormat_HEVC };
    const MFT_REGISTER_TYPE_INFO outInfo = { kMFMediaType_Video, kMFVideoFormat_NV12 };
    IMFActivate** activates = NULL;
    UINT32 count = 0;
    HRESULT hr = g_apis.pMFTEnumEx(
        kMFT_CATEGORY_VIDEO_DECODER,
        MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG_SORTANDFILTER,
        &inInfo, &outInfo, &activates, &count);
    if (FAILED(hr) || !activates || count == 0) {
        if (activates) CoTaskMemFree(activates);
        return NULL;
    }
    IMFTransform* mft = NULL;
    for (UINT32 i = 0; i < count; i++) {
        if (!mft && activates[i]) {
            (void)IMFActivate_ActivateObject(activates[i], &kIID_IMFTransform, (void**)&mft);
        }
        safe_release(activates[i]);
    }
    CoTaskMemFree(activates);
    return mft;
}

static BOOL device_supports_hevc_vld_main(ID3D11Device* dev) {
    if (!dev) return FALSE;
    ID3D11VideoDevice* vdev = NULL;
    if (FAILED(ID3D11Device_QueryInterface(dev, &kIID_ID3D11VideoDevice, (void**)&vdev)) || !vdev)
        return FALSE;
    BOOL supported = FALSE;
    UINT count = ID3D11VideoDevice_GetVideoDecoderProfileCount(vdev);
    for (UINT i = 0; i < count; i++) {
        GUID profile = {0};
        if (SUCCEEDED(ID3D11VideoDevice_GetVideoDecoderProfile(vdev, i, &profile)) &&
            memcmp(&profile, &kD3D11_DECODER_PROFILE_HEVC_VLD_MAIN, sizeof(GUID)) == 0) {
            supported = TRUE;
            break;
        }
    }
    safe_release(vdev);
    return supported;
}

static INIT_ONCE g_hevcMftProbeOnce = INIT_ONCE_STATIC_INIT;
static volatile LONG g_hevcMftAvailable = 0;

static DWORD WINAPI hevc_mft_probe_thread(void* param) {
    BOOL* supported = (BOOL*)param;
    HRESULT coHr = CoInitializeEx(NULL, COINIT_MULTITHREADED);
    BOOL didCo = (coHr == S_OK || coHr == S_FALSE);
    BOOL didMf = (g_apis.pMFStartup && SUCCEEDED(g_apis.pMFStartup(MF_VERSION, MFSTARTUP_NOSOCKET)));
    if (didMf) {
        IMFTransform* mft = activate_hevc_decoder_mft();
        if (mft) {
            *supported = TRUE;
            safe_release(mft);
        }
        if (g_apis.pMFShutdown) (void)g_apis.pMFShutdown();
    }
    if (didCo) CoUninitialize();
    return 0;
}

static BOOL CALLBACK probe_hevc_mft_once(PINIT_ONCE once, PVOID param, PVOID* ctx) {
    (void)once; (void)param; (void)ctx;
    BOOL supported = FALSE;
    if (g_apis.pMFTEnumEx && g_apis.pMFStartup && g_apis.pMFShutdown) {
        HANDLE thread = CreateThread(NULL, 0, hevc_mft_probe_thread, &supported, 0, NULL);
        if (thread) {
            WaitForSingleObject(thread, INFINITE);
            CloseHandle(thread);
        }
    }
    InterlockedExchange(&g_hevcMftAvailable, supported ? 1 : 0);
    return TRUE;
}

static BOOL hevc_decoder_init_dxgi(ConsoleGfx* gfx, GfxH264Decoder* d, UINT32 w, UINT32 h) {
    if (!gfx->canDxgiMft || !gfx->dxgiMgr || !g_apis.pMFCreateMediaType || !g_apis.pMFTEnumEx)
        return FALSE;
    HRESULT coHr = CoInitializeEx(NULL, COINIT_MULTITHREADED);
    BOOL didCo = (coHr == S_OK || coHr == S_FALSE);
    IMFTransform* mft = activate_hevc_decoder_mft();
    if (!mft) {
        if (didCo) CoUninitialize();
        return FALSE;
    }

    /* Microsoft.HEVCVideoExtension does not expose ICodecAPI (E_NOINTERFACE); low-latency
     * 0-frame lag MUST be set via IMFTransform::GetAttributes BEFORE MFT_MESSAGE_SET_D3D_MANAGER. */
    IMFAttributes* attr = NULL;
    if (SUCCEEDED(IMFTransform_GetAttributes(mft, &attr)) && attr) {
        (void)IMFAttributes_SetUINT32(attr, &kCODECAPI_AVLowLatencyMode, 1u);
        safe_release(attr);
    }
    ICodecAPI* capi = NULL;
    if (SUCCEEDED(IMFTransform_QueryInterface(mft, &kIID_ICodecAPI, (void**)&capi)) && capi) {
        VARIANT v;
        memset(&v, 0, sizeof(v));
        v.vt = VT_UI4;
        v.ulVal = 1;
        (void)ICodecAPI_SetValue(capi, &kCODECAPI_AVLowLatencyMode, &v);
        safe_release(capi);
    }

    HRESULT hr = IMFTransform_ProcessMessage(mft, MFT_MESSAGE_SET_D3D_MANAGER, (ULONG_PTR)gfx->dxgiMgr);
    if (FAILED(hr)) {
        safe_release(mft);
        if (didCo) CoUninitialize();
        return FALSE;
    }

    IMFMediaType* inType = NULL;
    if (FAILED(g_apis.pMFCreateMediaType(&inType)) || !inType) {
        safe_release(mft);
        if (didCo) CoUninitialize();
        return FALSE;
    }
    UINT32 initW = w ? ((w + 7u) & ~7u) : 64u;
    UINT32 initH = h ? ((h + 7u) & ~7u) : 64u;
    (void)IMFMediaType_SetGUID(inType, &kMF_MT_MAJOR_TYPE, &kMFMediaType_Video);
    (void)IMFMediaType_SetGUID(inType, &kMF_MT_SUBTYPE, &kMFVideoFormat_HEVC);
    (void)IMFMediaType_SetUINT32(inType, &kMF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
    (void)IMFMediaType_SetUINT64(inType, &kMF_MT_FRAME_SIZE, ((UINT64)initW << 32) | initH);
    hr = IMFTransform_SetInputType(mft, 0, inType, 0);
    safe_release(inType);
    if (FAILED(hr)) {
        safe_release(mft);
        if (didCo) CoUninitialize();
        return FALSE;
    }

    UINT32 outW = initW, outH = initH;
    if (!set_mft_nv12_output(mft, &outW, &outH)) {
        safe_release(mft);
        if (didCo) CoUninitialize();
        return FALSE;
    }

    MFT_OUTPUT_STREAM_INFO osi;
    memset(&osi, 0, sizeof(osi));
    (void)IMFTransform_GetOutputStreamInfo(mft, 0, &osi);
    d->providerSuppliesSamples = ((osi.dwFlags & MFT_OUTPUT_STREAM_PROVIDES_SAMPLES) != 0);
    if (!d->providerSuppliesSamples && g_apis.pMFCreateSample) {
        if (FAILED(g_apis.pMFCreateSample(&d->allocOutSample))) {
            safe_release(mft);
            if (didCo) CoUninitialize();
            return FALSE;
        }
    }

    (void)IMFTransform_ProcessMessage(mft, MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
    (void)IMFTransform_ProcessMessage(mft, MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);
    d->mft = mft;
    d->outWidth = outW;
    d->outHeight = outH;
    d->initialized = TRUE;
    if (didCo) CoUninitialize();
    return TRUE;
}

/* HEVC access unit delimiter NAL (type 35 = 0x46 >> 1, pic_type 2). */
static const BYTE kHevcAud[7] = { 0x00, 0x00, 0x00, 0x01, 0x46, 0x01, 0x50 };

static UINT32 hevc_leading_aud_len(const BYTE* p, UINT32 n) {
    UINT32 sc = 0;
    if (n >= 4u && p[0] == 0 && p[1] == 0 && p[2] == 0 && p[3] == 1) sc = 4u;
    else if (n >= 3u && p[0] == 0 && p[1] == 0 && p[2] == 1) sc = 3u;
    if (!sc || n < sc + 3u || (((p[sc] >> 1) & 0x3Fu) != 35u)) return 0;
    return sc + 3u;
}

static BOOL hevc_feed_sample(IMFTransform* mft, const BYTE* data, UINT32 len, UINT64 pts, BOOL* audSent) {
    if (*audSent) {
        UINT32 skip = hevc_leading_aud_len(data, len);
        data += skip;
        len -= skip;
    }
    if (!len || len > UINT32_MAX - (UINT32)sizeof(kHevcAud)) return FALSE;
    UINT32 totalLen = len + (UINT32)sizeof(kHevcAud);
    IMFSample* samp = NULL;
    IMFMediaBuffer* buf = NULL;
    BYTE* ptr = NULL;
    if (FAILED(g_apis.pMFCreateSample(&samp)) || FAILED(g_apis.pMFCreateMemoryBuffer(totalLen, &buf))) {
        safe_release(buf); safe_release(samp);
        return FALSE;
    }
    if (FAILED(IMFMediaBuffer_Lock(buf, &ptr, NULL, NULL))) {
        safe_release(buf); safe_release(samp);
        return FALSE;
    }
    memcpy(ptr, data, len);
    memcpy(ptr + len, kHevcAud, sizeof(kHevcAud));
    (void)IMFMediaBuffer_Unlock(buf);
    (void)IMFMediaBuffer_SetCurrentLength(buf, totalLen);
    (void)IMFSample_AddBuffer(samp, buf);
    (void)IMFSample_SetSampleTime(samp, (LONGLONG)pts);
    (void)IMFSample_SetSampleDuration(samp, 166667);
    HRESULT hr = IMFTransform_ProcessInput(mft, 0, samp, 0);
    safe_release(buf);
    safe_release(samp);
    if (SUCCEEDED(hr)) {
        *audSent = TRUE;
        return TRUE;
    }
    return FALSE;
}

/* Returns: 1 = decoded frame copied into dstTex, 0 = need more input, -1 = DXGI MFT fatal / fallback needed */
static int hevc_decode_to_nv12(ConsoleGfx* gfx, GfxH264Decoder* d, GfxNv12Tex* dstTex,
                               UINT32 surfW, UINT32 surfH, const BYTE* data, UINT32 len) {
    if (!data || !len) return 0;
    /* Never run H.264 strip_leading_aud on HEVC: HEVC NAL type is (p[4] >> 1) & 0x3F (AUD = 35 / 0x46).
     * Append a trailing HEVC AUD (and skip the next frame's leading AUD) so Windows HEVC Video
     * Extensions flushes each RDP frame with strict 0-frame lag (1-in 1-out). */
    if (!d->initialized && !d->failed) {
        if (!hevc_decoder_init_dxgi(gfx, d, surfW, surfH)) d->failed = TRUE;
    }
    if (d->mft && !d->failed) {
        UINT64 pts = d->ptsCounter;
        d->ptsCounter += 166667;
        if (!hevc_feed_sample(d->mft, data, len, pts, &d->hevcAudSent)) {
            d->failed = TRUE;
        } else {
            BOOL sawStreamChange = FALSE;
            BOOL retriedInitial = FALSE;
            for (int iter = 0; iter < 12; iter++) {
                MFT_OUTPUT_DATA_BUFFER odb = { 0, d->providerSuppliesSamples ? NULL : d->allocOutSample, 0, NULL };
                DWORD status = 0;
                HRESULT hr = IMFTransform_ProcessOutput(d->mft, 0, 1, &odb, &status);
                safe_release(odb.pEvents);
                if (hr == MF_E_TRANSFORM_STREAM_CHANGE) {
                    UINT32 nw = d->outWidth, nh = d->outHeight;
                    if (!set_mft_nv12_output(d->mft, &nw, &nh)) { d->failed = TRUE; break; }
                    d->outWidth = nw; d->outHeight = nh;
                    sawStreamChange = TRUE;
                    continue;
                }
                if (hr == MF_E_TRANSFORM_NEED_MORE_INPUT) {
                    if (d->outputCount == 0 && sawStreamChange && !retriedInitial) {
                        retriedInitial = TRUE;
                        if (hevc_feed_sample(d->mft, data, len, d->ptsCounter, &d->hevcAudSent)) {
                            d->ptsCounter += 166667;
                            continue;
                        }
                    }
                    return 0;
                }
                if (FAILED(hr) || !odb.pSample) {
                    if (d->providerSuppliesSamples && odb.pSample) safe_release(odb.pSample);
                    d->failed = TRUE;
                    break;
                }
                IMFMediaBuffer* obuf = NULL;
                IMFDXGIBuffer* dxgiBuf = NULL;
                ID3D11Texture2D* decTex = NULL;
                UINT subIdx = 0;
                BOOL copied = FALSE;
                if (SUCCEEDED(IMFSample_GetBufferByIndex(odb.pSample, 0, &obuf)) && obuf &&
                    SUCCEEDED(IMFMediaBuffer_QueryInterface(obuf, &kIID_IMFDXGIBuffer, (void**)&dxgiBuf)) && dxgiBuf &&
                    SUCCEEDED(IMFDXGIBuffer_GetResource(dxgiBuf, &kIID_ID3D11Texture2D, (void**)&decTex)) && decTex) {
                    (void)IMFDXGIBuffer_GetSubresourceIndex(dxgiBuf, &subIdx);
                    D3D11_TEXTURE2D_DESC decDesc;
                    ID3D11Texture2D_GetDesc(decTex, &decDesc);
                    if (decDesc.Format == DXGI_FORMAT_NV12 && nv12_tex_ensure(gfx, dstTex, decDesc.Width, decDesc.Height)) {
                        ID3D11DeviceContext_CopySubresourceRegion(gfx->ctx, (ID3D11Resource*)dstTex->tex, 0, 0, 0, 0,
                                                                  (ID3D11Resource*)decTex, subIdx, NULL);
                        copied = TRUE;
                    }
                }
                safe_release(decTex);
                safe_release(dxgiBuf);
                safe_release(obuf);
                if (d->providerSuppliesSamples) safe_release(odb.pSample);
                if (copied) {
                    d->outputCount++;
                    return 1;
                }
                d->failed = TRUE;
                break;
            }
        }
        if (d->failed) {
            safe_release(d->allocOutSample);
            if (d->mft) { safe_release(d->mft); d->mft = NULL; }
        }
    }
    return -1;
}

static BOOL surface_looks_transitional_black(ConsoleGfx* gfx, GfxSurface* s) {
    if (!gfx || !gfx->dev || !gfx->ctx || !s || !s->texBGRA || s->width < 8u || s->height < 8u) return FALSE;
    if (!gfx->probeTex) {
        D3D11_TEXTURE2D_DESC td = { 0 };
        td.Width = 8u;
        td.Height = 1u;
        td.MipLevels = 1u;
        td.ArraySize = 1u;
        td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        td.SampleDesc.Count = 1u;
        td.Usage = D3D11_USAGE_STAGING;
        td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        if (FAILED(ID3D11Device_CreateTexture2D(gfx->dev, &td, NULL, &gfx->probeTex))) return FALSE;
    }
    // 2 points per quadrant: [0,1]=TL, [2,3]=TR, [4,5]=BL, [6,7]=BR
    const UINT32 xs[8] = {
        s->width / 6u, (s->width * 2u) / 6u,
        (s->width * 4u) / 6u, (s->width * 5u) / 6u,
        s->width / 6u, (s->width * 2u) / 6u,
        (s->width * 4u) / 6u, (s->width * 5u) / 6u
    };
    const UINT32 ys[8] = {
        s->height / 6u, (s->height * 2u) / 6u,
        s->height / 6u, (s->height * 2u) / 6u,
        (s->height * 4u) / 6u, (s->height * 5u) / 6u,
        (s->height * 4u) / 6u, (s->height * 5u) / 6u
    };
    for (UINT32 i = 0; i < 8u; i++) {
        D3D11_BOX box = { xs[i], ys[i], 0u, xs[i] + 1u, ys[i] + 1u, 1u };
        ID3D11DeviceContext_CopySubresourceRegion(gfx->ctx, (ID3D11Resource*)gfx->probeTex, 0, i, 0, 0,
            (ID3D11Resource*)s->texBGRA, 0, &box);
    }
    D3D11_MAPPED_SUBRESOURCE map;
    if (FAILED(ID3D11DeviceContext_Map(gfx->ctx, (ID3D11Resource*)gfx->probeTex, 0, D3D11_MAP_READ, 0, &map)))
        return FALSE;
    const BYTE* p = (const BYTE*)map.pData;
    BOOL qLit[4] = { FALSE, FALSE, FALSE, FALSE };
    for (UINT32 i = 0; i < 8u; i++) {
        const BYTE* px = p + i * 4u;
        if (px[0] > 4u || px[1] > 4u || px[2] > 4u)
            qLit[i / 2u] = TRUE;
    }
    ID3D11DeviceContext_Unmap(gfx->ctx, (ID3D11Resource*)gfx->probeTex, 0);
    // Reject full-black frames AND L-shaped transitional frames (old small desktop in TL, black in TR/BL/BR).
    if (!qLit[0] && !qLit[1] && !qLit[2] && !qLit[3]) return TRUE;
    if (qLit[0] && (!qLit[1] || !qLit[2] || !qLit[3])) return TRUE;
    return FALSE;
}

static void advance_cpu_sequence(ConsoleGfx* gfx) {
    EnterCriticalSection(&gfx->poolLock);
    gfx->syncedCpuSeq = ++gfx->gpuSeq;
    LeaveCriticalSection(&gfx->poolLock);
}

static void publish_output_locked(ConsoleGfx* gfx, exhv_gpu_callback* outCb, void** outUser) {
    *outCb = NULL;
    *outUser = NULL;
    if (!gfx->hasMappedSurface) return;
    GfxSurface* s = gfx_find_surface(gfx, gfx->mappedSurfaceId);
    if (!s || !s->hasContent) return;

    UINT32 outW = gfx->outputWidth ? gfx->outputWidth : s->width;
    UINT32 outH = gfx->outputHeight ? gfx->outputHeight : s->height;
    outW = u32_min(outW, GFX_MAX_SURFACE_DIM);
    outH = u32_min(outH, GFX_MAX_SURFACE_DIM);
    if (!outW || !outH) return;

    // After ResetGraphics changes resolution, hold back partial/undersized and solid-black
    // transitional frames so the host scales the previous complete frame without flashing black.
    if (gfx->awaitingFullResizeFrame) {
        UINT64 elapsed = GetTickCount64() - gfx->resizeGateStartMs;
        BOOL exactSurface = (s->originX == 0 && s->originY == 0 && s->width == outW && s->height == outH);
        INT32 tolX = (INT32)(outW / 10u);
        INT32 tolY = (INT32)(outH / 10u);
        BOOL covered = exactSurface &&
            s->paintMinX <= tolX && s->paintMaxX >= (INT32)outW - tolX &&
            s->paintMinY <= tolY && s->paintMaxY >= (INT32)outH - tolY;
        BOOL ready = covered && !surface_looks_transitional_black(gfx, s);
        if (!ready && elapsed < 800u) return;
        gfx->awaitingFullResizeFrame = FALSE;
        s->frameDirtyFull = TRUE;
    }

    EnterCriticalSection(&gfx->poolLock);
    BOOL useGpu = gfx->gpuOpenCount > 0 && !gfx->cpuForced;
    BOOL resizePool = gfx->poolW != outW || gfx->poolH != outH;
    LeaveCriticalSection(&gfx->poolLock);
    if (useGpu) {
        if (resizePool && !pool_resize(gfx, outW, outH)) return;
        INT32 chosen = pool_acquire_slot(gfx);
        if (chosen < 0) return;

        GfxPoolSlot* dst = &gfx->pool[chosen];
        if (s->originX == 0 && s->originY == 0 && s->width == outW && s->height == outH) {
            ID3D11DeviceContext_CopyResource(gfx->ctx, (ID3D11Resource*)dst->tex, (ID3D11Resource*)s->texBGRA);
        } else {
            INT32 dx = i32_max(0, (INT32)s->originX);
            INT32 dy = i32_max(0, (INT32)s->originY);
            INT32 maxW = i32_min((INT32)s->width, (INT32)outW - dx);
            INT32 maxH = i32_min((INT32)s->height, (INT32)outH - dy);
            if (maxW > 0 && maxH > 0) {
                D3D11_BOX srcBox = { 0, 0, 0, (UINT)maxW, (UINT)maxH, 1 };
                ID3D11DeviceContext_CopySubresourceRegion(gfx->ctx, (ID3D11Resource*)dst->tex, 0,
                                                          (UINT)dx, (UINT)dy, 0,
                                                          (ID3D11Resource*)s->texBGRA, 0, &srcBox);
            }
        }

        UINT64 rk = ++gfx->nextMutexKey;
        UINT64 retk = ++gfx->nextMutexKey;
        if (IDXGIKeyedMutex_ReleaseSync(dst->mutex, rk) != S_OK) return;
        EnterCriticalSection(&gfx->poolLock);
        dst->readKey = rk;
        dst->returnKey = retk;
        dst->expectedAcquireKey = rk;
        dst->handedOut = FALSE;

        gfx->lastPublishedSlot = (UINT32)chosen;
        gfx->latestSlot = chosen;
        gfx->gpuSeq++;
        gfx->gpuReadyForTake = TRUE;
        *outCb = gfx->gpuCallback;
        *outUser = gfx->gpuCallbackUser;
        LeaveCriticalSection(&gfx->poolLock);
        s->frameDirtyCount = 0;
        s->frameDirtyFull = FALSE;

        EnterCriticalSection(&gfx->c->outputGate);
        gfx->c->frameWidth = outW;
        gfx->c->frameHeight = outH;
        InterlockedExchange(&gfx->c->displayReady, TRUE);
        LeaveCriticalSection(&gfx->c->outputGate);

        return;
    }

    /* CPU path (no GPU consumer attached OR RequestCpu fallback active) */
    if (s->frameDirtyCount == 0 && !s->frameDirtyFull) return;
    ConsoleRect rects[GFX_FRAME_DIRTY_CAP];
    UINT32 rcCount = s->frameDirtyCount;
    BOOL full = s->frameDirtyFull || s->originX != 0 || s->originY != 0 || s->width != outW || s->height != outH;
    if (full) {
        ConsoleRect fullR = { 0, 0, (INT32)s->width, (INT32)s->height };
        if (surface_ensure_cpu_mirror(gfx, s, fullR, TRUE) &&
            surface_readback_rect_to_cpu(gfx, s, fullR, s->cpuMirror, s->cpuStride)) {
            s->gpuAheadValid = FALSE;
            s->frameDirtyCount = 0;
            s->frameDirtyFull = FALSE;
            advance_cpu_sequence(gfx);
            (void)console_frame(gfx->c, s->cpuMirror, s->width, s->height, s->cpuStride, FALSE);
        }
        return;
    }
    memcpy(rects, s->frameDirty, (size_t)rcCount * sizeof(ConsoleRect));
    ConsoleRect bounds = rects[0];
    for (UINT32 i = 1; i < rcCount; i++) {
        bounds.left = i32_min(bounds.left, rects[i].left);
        bounds.top = i32_min(bounds.top, rects[i].top);
        bounds.right = i32_max(bounds.right, rects[i].right);
        bounds.bottom = i32_max(bounds.bottom, rects[i].bottom);
    }
    if (surface_ensure_cpu_mirror(gfx, s, bounds, FALSE)) {
        BOOL readbackOk = TRUE;
        for (UINT32 i = 0; i < rcCount; i++) {
            if (!surface_readback_rect_to_cpu(gfx, s, rects[i], s->cpuMirror, s->cpuStride)) {
                readbackOk = FALSE;
                break;
            }
        }
        if (readbackOk) {
            s->gpuAheadValid = FALSE;
            s->frameDirtyCount = 0;
            s->frameDirtyFull = FALSE;
            advance_cpu_sequence(gfx);
            (void)console_frame_regions(gfx->c, s->cpuMirror, s->width, s->height, s->cpuStride, FALSE, rects, rcCount, FALSE);
        }
    }
}

/* ---- RdpgfxClientContext callbacks ---- */

static UINT64 bgra_bytes(UINT32 width, UINT32 height) {
    return (UINT64)width * height * 4u;
}

static BOOL valid_surface_size(UINT32 width, UINT32 height) {
    return width && height && width <= GFX_MAX_SURFACE_DIM && height <= GFX_MAX_SURFACE_DIM &&
           bgra_bytes(width, height) <= CONSOLE_LIMIT - 64u;
}

static UINT gfx_ResetGraphics(RdpgfxClientContext* context, const RDPGFX_RESET_GRAPHICS_PDU* pdu) {
    ConsoleGfx* gfx = context ? (ConsoleGfx*)context->custom : NULL;
    if (!gfx || !pdu || !valid_surface_size(pdu->width, pdu->height)) return ERROR_INVALID_PARAMETER;
    EnterCriticalSection(&gfx->lock);
    for (UINT32 i = 0; i < gfx->surfaceCount; i++) {
        if (gfx->codecs && gfx->codecs->progressive)
            (void)progressive_delete_surface_context(gfx->codecs->progressive, gfx->surfaces[i]->surfaceId);
        surface_free(gfx->surfaces[i]);
        gfx->surfaces[i] = NULL;
    }
    gfx->surfaceCount = 0;
    gfx->surfaceBytes = 0;
    EnterCriticalSection(&gfx->poolLock);
    BOOL sizeChanged = gfx->gpuSeq > 0 && (gfx->outputWidth != pdu->width || gfx->outputHeight != pdu->height);
    LeaveCriticalSection(&gfx->poolLock);
    gfx->hasMappedSurface = FALSE;
    gfx->mappedSurfaceId = 0;
    gfx->outputWidth = pdu->width;
    gfx->outputHeight = pdu->height;
    gfx->inFrame = FALSE;
    gfx->awaitingFullResizeFrame = sizeChanged;
    if (sizeChanged) gfx->resizeGateStartMs = GetTickCount64();
    if (gfx->codecs && gfx->preparedCodecFlags) {
        (void)freerdp_client_codecs_reset(gfx->codecs,
            gfx->preparedCodecFlags,
            u32_max(1u, pdu->width), u32_max(1u, pdu->height));
    }
    LeaveCriticalSection(&gfx->lock);
    return CHANNEL_RC_OK;
}

static UINT gfx_CreateSurface(RdpgfxClientContext* context, const RDPGFX_CREATE_SURFACE_PDU* pdu) {
    ConsoleGfx* gfx = context ? (ConsoleGfx*)context->custom : NULL;
    if (!gfx || !pdu || !valid_surface_size(pdu->width, pdu->height))
        return ERROR_INVALID_PARAMETER;

    EnterCriticalSection(&gfx->lock);
    GfxSurface* existing = gfx_find_surface(gfx, pdu->surfaceId);
    UINT64 bytes = bgra_bytes(pdu->width, pdu->height);
    UINT64 replaced = existing ? bgra_bytes(existing->width, existing->height) : 0;
    if ((!existing && gfx->surfaceCount >= GFX_MAX_SURFACES) ||
        gfx->surfaceBytes - replaced + gfx->cacheBytes + bytes > GFX_TEXTURE_BUDGET) {
        LeaveCriticalSection(&gfx->lock);
        return CHANNEL_RC_NO_MEMORY;
    }
    if (existing) {
        gfx->surfaceBytes -= replaced;
        if (gfx->codecs && gfx->codecs->progressive)
            (void)progressive_delete_surface_context(gfx->codecs->progressive, existing->surfaceId);
        for (UINT32 i = 0; i < gfx->surfaceCount; i++) {
            if (gfx->surfaces[i] == existing) {
                gfx->surfaces[i] = gfx->surfaces[--gfx->surfaceCount];
                break;
            }
        }
        surface_free(existing);
    }
    GfxSurface* s = calloc(1, sizeof(*s));
    if (!s) { LeaveCriticalSection(&gfx->lock); return CHANNEL_RC_NO_MEMORY; }
    s->surfaceId = pdu->surfaceId;
    s->width = pdu->width;
    s->height = pdu->height;
    // RemoteApp can paint RGB into an XRGB surface and deliver the window mask
    // later via the Alpha codec. Preserve a writable alpha channel from creation,
    // even when the window mapping arrives after its first drawing commands.
    BOOL railSurface = gfx->c && gfx->c->railMode;
    s->sourceHasAlpha = (pdu->pixelFormat == GFX_PIXEL_FORMAT_ARGB_8888);
    s->pixelFormat = (s->sourceHasAlpha || railSurface)
        ? PIXEL_FORMAT_BGRA32 : PIXEL_FORMAT_BGRX32;
    s->paintMinX = INT32_MAX;
    s->paintMinY = INT32_MAX;
    s->paintMaxX = 0;
    s->paintMaxY = 0;

    D3D11_TEXTURE2D_DESC td = {
        .Width = pdu->width, .Height = pdu->height, .MipLevels = 1, .ArraySize = 1,
        .Format = DXGI_FORMAT_B8G8R8A8_UNORM, .SampleDesc = {1, 0},
        .Usage = D3D11_USAGE_DEFAULT,
        .BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE,
        .CPUAccessFlags = 0, .MiscFlags = 0
    };
    if (FAILED(ID3D11Device_CreateTexture2D(gfx->dev, &td, NULL, &s->texBGRA)) ||
        FAILED(ID3D11Device_CreateRenderTargetView(gfx->dev, (ID3D11Resource*)s->texBGRA, NULL, &s->rtvBGRA))) {
        surface_free(s);
        LeaveCriticalSection(&gfx->lock);
        return CHANNEL_RC_NO_MEMORY;
    }
    const FLOAT clearClr[4] = { 0.0f, 0.0f, 0.0f, (s->pixelFormat == PIXEL_FORMAT_BGRA32) ? 0.0f : 1.0f };
    ID3D11DeviceContext_ClearRenderTargetView(gfx->ctx, s->rtvBGRA, clearClr);

    if (gfx->surfaceCount == gfx->surfaceCap) {
        UINT32 ncap = gfx->surfaceCap ? gfx->surfaceCap * 2u : 16u;
        GfxSurface** grown = realloc(gfx->surfaces, (size_t)ncap * sizeof(*grown));
        if (!grown) { surface_free(s); LeaveCriticalSection(&gfx->lock); return CHANNEL_RC_NO_MEMORY; }
        gfx->surfaces = grown;
        gfx->surfaceCap = ncap;
    }
    if (gfx->codecs && gfx->codecs->progressive) {
        (void)progressive_create_surface_context(gfx->codecs->progressive, pdu->surfaceId, pdu->width, pdu->height);
    }
    gfx->surfaceBytes += bytes;
    gfx->surfaces[gfx->surfaceCount++] = s;
    LeaveCriticalSection(&gfx->lock);
    return CHANNEL_RC_OK;
}

static UINT gfx_DeleteSurface(RdpgfxClientContext* context, const RDPGFX_DELETE_SURFACE_PDU* pdu) {
    ConsoleGfx* gfx = context ? (ConsoleGfx*)context->custom : NULL;
    if (!gfx || !pdu) return ERROR_INVALID_PARAMETER;
    EnterCriticalSection(&gfx->lock);
    if (gfx->codecs && gfx->codecs->progressive) {
        (void)progressive_delete_surface_context(gfx->codecs->progressive, pdu->surfaceId);
    }
    if (gfx->hasMappedSurface && gfx->mappedSurfaceId == pdu->surfaceId) {
        gfx->hasMappedSurface = FALSE;
    }
    for (UINT32 i = 0; i < gfx->surfaceCount; i++) {
        if (gfx->surfaces[i] && gfx->surfaces[i]->surfaceId == pdu->surfaceId) {
            gfx->surfaceBytes -= bgra_bytes(gfx->surfaces[i]->width, gfx->surfaces[i]->height);
            surface_free(gfx->surfaces[i]);
            gfx->surfaces[i] = gfx->surfaces[--gfx->surfaceCount];
            break;
        }
    }
    LeaveCriticalSection(&gfx->lock);
    return CHANNEL_RC_OK;
}

static UINT gfx_StartFrame(RdpgfxClientContext* context, const RDPGFX_START_FRAME_PDU* pdu) {
    ConsoleGfx* gfx = context ? (ConsoleGfx*)context->custom : NULL;
    if (!gfx || !pdu) return ERROR_INVALID_PARAMETER;
    EnterCriticalSection(&gfx->lock);
    gfx->inFrame = TRUE;
    gfx->activeFrameId = pdu->frameId;
    LeaveCriticalSection(&gfx->lock);
    return CHANNEL_RC_OK;
}

typedef struct {
    UINT32 windowId;
    UINT32 width, height;
    UINT32 byteLength;
    BYTE* pixels;
} GfxRailSnapshot;

static UINT32 collect_rail_windows_locked(ConsoleGfx* gfx, GfxSurface* only, GfxRailSnapshot* outList, UINT32 maxOut) {
    if (!gfx || !gfx->c || !gfx->c->railMode || !outList || !maxOut) return 0;
    UINT32 count = 0;
    for (UINT32 i = 0; i < gfx->surfaceCount && count < maxOut; i++) {
        GfxSurface* s = gfx->surfaces[i];
        if (!s || (only && s != only) || !s->mappedWindowId || !s->hasContent) continue;
        if (!s->windowSurfaceDirty && s->frameDirtyCount == 0 && !s->frameDirtyFull) continue;
        UINT32 w = s->mappedWidth ? u32_min(s->width, s->mappedWidth) : s->width;
        UINT32 h = s->mappedHeight ? u32_min(s->height, s->mappedHeight) : s->height;
        if (!w || !h || w > 8192u || h > 8192u) continue;
        if (!s->cpuMirror) {
            ConsoleRect fullR = { 0, 0, (INT32)s->width, (INT32)s->height };
            if (!surface_ensure_cpu_mirror(gfx, s, fullR, FALSE)) continue;
        }
        if (s->gpuAheadValid) {
            if (!surface_readback_rect_to_cpu(gfx, s, s->gpuAheadBox, s->cpuMirror, s->cpuStride)) {
                continue;
            }
            s->gpuAheadValid = FALSE;
        }
        UINT32 rowBytes = w * 4u;
        UINT32 totalBytes = rowBytes * h;
        BYTE* copy = malloc(totalBytes);
        if (!copy) continue;
        s->frameDirtyCount = 0;
        s->frameDirtyFull = FALSE;
        s->windowSurfaceDirty = FALSE;
        BOOL opaque = (s->pixelFormat != PIXEL_FORMAT_BGRA32);
        for (UINT32 y = 0; y < h; y++) {
            const BYTE* srcRow = s->cpuMirror + (size_t)y * s->cpuStride;
            BYTE* dstRow = copy + (size_t)y * rowBytes;
            memcpy(dstRow, srcRow, rowBytes);
            if (opaque) {
                for (UINT32 x = 3; x < rowBytes; x += 4u) dstRow[x] = 0xFFu;
            } else {
                for (UINT32 x = 0; x < rowBytes; x += 4u) {
                    BYTE a = dstRow[x + 3];
                    if (dstRow[x] > a) dstRow[x] = a;
                    if (dstRow[x + 1] > a) dstRow[x + 1] = a;
                    if (dstRow[x + 2] > a) dstRow[x + 2] = a;
                }
            }
        }
        outList[count++] = (GfxRailSnapshot){
            .windowId = (UINT32)s->mappedWindowId,
            .width = w,
            .height = h,
            .byteLength = totalBytes,
            .pixels = copy
        };
    }
    if (count > 0) {
        EnterCriticalSection(&gfx->c->outputGate);
        if (!gfx->c->frameWidth || !gfx->c->frameHeight) {
            gfx->c->frameWidth = gfx->outputWidth ? gfx->outputWidth : 1920u;
            gfx->c->frameHeight = gfx->outputHeight ? gfx->outputHeight : 1080u;
        }
        InterlockedExchange(&gfx->c->displayReady, TRUE);
        LeaveCriticalSection(&gfx->c->outputGate);
    }
    return count;
}

static void emit_rail_snapshots(ConsoleContext* c, GfxRailSnapshot* list, UINT32 count) {
    for (UINT32 i = 0; i < count; i++) {
        console_rail_emit_window_surface(c, list[i].windowId, list[i].width, list[i].height, list[i].pixels, list[i].byteLength);
        free(list[i].pixels);
    }
}

static void rail_target_free(GfxRailTarget* t) {
    if (!t) return;
    safe_release(t->backRtv);
    if (t->dcompVisual) (void)dcomp_Visual_SetContent(t->dcompVisual, NULL);
    if (t->dcompTarget) (void)dcomp_Target_SetRoot(t->dcompTarget, NULL);
    safe_release(t->swapChain);
    safe_release(t->dcompVisual);
    safe_release(t->dcompTarget);
    memset(t, 0, sizeof(*t));
}

static void rail_release_all_targets_locked(ConsoleGfx* gfx) {
    if (!gfx) return;
    BOOL any = (gfx->railTargetCount > 0);
    for (UINT32 i = 0; i < gfx->railTargetCount; i++) rail_target_free(&gfx->railTargets[i]);
    gfx->railTargetCount = 0;
    if (any && gfx->dcompDev) (void)dcomp_Commit(gfx->dcompDev);
}

static BOOL rail_ensure_dcomp_locked(ConsoleGfx* gfx) {
    if (!gfx || !gfx->dev || !gfx->psRailPremult || !g_apis.pDCompositionCreateDevice) return FALSE;
    if (gfx->dcompDev && gfx->dxgiFactory2) return TRUE;
    IDXGIDevice* dxgiDev = NULL;
    IDXGIAdapter* adapter = NULL;
    BOOL ok = FALSE;
    if (SUCCEEDED(ID3D11Device_QueryInterface(gfx->dev, &kIID_IDXGIDevice, (void**)&dxgiDev)) && dxgiDev) {
        if (!gfx->dxgiFactory2 &&
            SUCCEEDED(IDXGIDevice_GetAdapter(dxgiDev, &adapter)) && adapter) {
            (void)IDXGIAdapter_GetParent(adapter, &kIID_IDXGIFactory2, (void**)&gfx->dxgiFactory2);
            safe_release(adapter);
        }
        if (!gfx->dcompDev && gfx->dxgiFactory2) {
            (void)g_apis.pDCompositionCreateDevice(dxgiDev, &kIID_IDCompositionDevice, &gfx->dcompDev);
        }
        safe_release(dxgiDev);
        ok = (gfx->dxgiFactory2 != NULL && gfx->dcompDev != NULL);
    }
    return ok;
}

static GfxRailTarget* rail_find_target_locked(ConsoleGfx* gfx, UINT32 windowId) {
    if (!gfx || !windowId) return NULL;
    for (UINT32 i = 0; i < gfx->railTargetCount; i++) {
        if (gfx->railTargets[i].windowId == windowId) return &gfx->railTargets[i];
    }
    return NULL;
}

static GfxSurface* rail_find_mapped_surface_locked(ConsoleGfx* gfx, UINT32 windowId) {
    if (!gfx || !windowId) return NULL;
    for (UINT32 i = 0; i < gfx->surfaceCount; i++) {
        GfxSurface* s = gfx->surfaces[i];
        if (s && s->mappedWindowId == windowId && s->hasContent) return s;
    }
    return NULL;
}

static inline BOOL rail_hwnd_is_iconic(HWND hwnd) {
    return (hwnd != NULL && g_apis.pIsIconic != NULL && g_apis.pIsIconic(hwnd));
}

static BOOL rail_probe_surface_signature(ConsoleGfx* gfx, GfxSurface* s, UINT32 w, UINT32 h, GfxRailSignature* out) {
    if (!out) return FALSE;
    memset(out, 0, sizeof(*out));
    if (!gfx || !gfx->dev || !gfx->ctx || !s || !s->texBGRA) return FALSE;
    if (w > s->width) w = s->width;
    if (h > s->height) h = s->height;
    if (w < 32u || h < 32u) return FALSE;
    if (!gfx->railProbeTex) {
        D3D11_TEXTURE2D_DESC td = { 0 };
        td.Width = GFX_RAIL_PROBE_COUNT;
        td.Height = 1u;
        td.MipLevels = 1u;
        td.ArraySize = 1u;
        td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        td.SampleDesc.Count = 1u;
        td.Usage = D3D11_USAGE_STAGING;
        td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        if (FAILED(ID3D11Device_CreateTexture2D(gfx->dev, &td, NULL, &gfx->railProbeTex))) return FALSE;
    }
    static const UINT32 xPct[GFX_RAIL_PROBE_COLS] = { 10u, 26u, 42u, 58u, 74u, 90u };
    static const UINT32 yPct[GFX_RAIL_PROBE_ROWS] = { 20u, 38u, 55u, 73u, 91u };
    UINT32 idx = 0;
    for (UINT32 r = 0; r < GFX_RAIL_PROBE_ROWS; r++) {
        UINT32 py = (h * yPct[r]) / 100u;
        if (py >= h) py = h - 1u;
        for (UINT32 c = 0; c < GFX_RAIL_PROBE_COLS; c++) {
            UINT32 px = (w * xPct[c]) / 100u;
            if (px >= w) px = w - 1u;
            D3D11_BOX box = { px, py, 0u, px + 1u, py + 1u, 1u };
            ID3D11DeviceContext_CopySubresourceRegion(gfx->ctx, (ID3D11Resource*)gfx->railProbeTex, 0, idx, 0, 0,
                (ID3D11Resource*)s->texBGRA, 0, &box);
            idx++;
        }
    }
    D3D11_MAPPED_SUBRESOURCE map;
    if (FAILED(ID3D11DeviceContext_Map(gfx->ctx, (ID3D11Resource*)gfx->railProbeTex, 0, D3D11_MAP_READ, 0, &map)))
        return FALSE;
    BYTE samples[GFX_RAIL_PROBE_COUNT * 4u];
    memcpy(samples, map.pData, sizeof(samples));
    ID3D11DeviceContext_Unmap(gfx->ctx, (ID3D11Resource*)gfx->railProbeTex, 0);

    UINT32 opaqueCount = 0;
    UINT32 perimOpaque = 0;
    for (UINT32 i = 0; i < GFX_RAIL_PROBE_COUNT; i++) {
        if (samples[i * 4u + 3u] >= 200u) {
            opaqueCount++;
            UINT32 r = i / GFX_RAIL_PROBE_COLS;
            UINT32 c = i % GFX_RAIL_PROBE_COLS;
            if (r == 0u || r + 1u == GFX_RAIL_PROBE_ROWS || c == 0u || c + 1u == GFX_RAIL_PROBE_COLS)
                perimOpaque++;
        }
    }

    UINT32 bestAll = 0;
    UINT32 bestPerim = 0;
    UINT8 domB = 0, domG = 0, domR = 0;
    for (UINT32 i = 0; i < GFX_RAIL_PROBE_COUNT; i++) {
        const BYTE* ref = samples + i * 4u;
        if (ref[3] < 200u) continue;
        UINT32 matchAll = 0;
        UINT32 matchPerim = 0;
        for (UINT32 j = 0; j < GFX_RAIL_PROBE_COUNT; j++) {
            const BYTE* p = samples + j * 4u;
            if (p[3] < 200u) continue;
            if (abs((int)p[0] - (int)ref[0]) <= 10 &&
                abs((int)p[1] - (int)ref[1]) <= 10 &&
                abs((int)p[2] - (int)ref[2]) <= 10) {
                matchAll++;
                UINT32 r = j / GFX_RAIL_PROBE_COLS;
                UINT32 c = j % GFX_RAIL_PROBE_COLS;
                if (r == 0u || r + 1u == GFX_RAIL_PROBE_ROWS || c == 0u || c + 1u == GFX_RAIL_PROBE_COLS)
                    matchPerim++;
            }
        }
        if (matchAll > bestAll || (matchAll == bestAll && matchPerim > bestPerim)) {
            bestAll = matchAll;
            bestPerim = matchPerim;
            domB = ref[0];
            domG = ref[1];
            domR = ref[2];
        }
    }

    out->valid = TRUE;
    out->opaqueCount = opaqueCount;
    out->uniform = (opaqueCount >= 26u && bestAll >= 26u);
    out->perimeterUniform = (perimOpaque >= 16u && bestPerim == perimOpaque);
    out->domB = domB;
    out->domG = domG;
    out->domR = domR;
    return TRUE;
}

static BOOL rail_frame_is_transitional_restore(ConsoleGfx* gfx, GfxRailTarget* t, GfxSurface* s, UINT32 w, UINT32 h) {
    if (!t || !t->preMinSig.valid) return FALSE;
    GfxRailSignature cur;
    if (!rail_probe_surface_signature(gfx, s, w, h, &cur) || !cur.valid) return FALSE;

    if (t->preMinSig.opaqueCount >= 24u && cur.opaqueCount + 4u < t->preMinSig.opaqueCount)
        return TRUE;
    if (!t->preMinSig.uniform && cur.uniform)
        return TRUE;
    if (!t->preMinSig.perimeterUniform && cur.perimeterUniform)
        return TRUE;
    if (t->preMinSig.uniform && cur.uniform) {
        int dr = abs((int)cur.domR - (int)t->preMinSig.domR);
        int dg = abs((int)cur.domG - (int)t->preMinSig.domG);
        int db = abs((int)cur.domB - (int)t->preMinSig.domB);
        if (dr + dg + db > 90)
            return TRUE;
    }
    return FALSE;
}

static BOOL surface_ensure_srv(ConsoleGfx* gfx, GfxSurface* s) {
    if (!gfx || !s || !s->texBGRA) return FALSE;
    if (s->srvBGRA) return TRUE;
    return SUCCEEDED(ID3D11Device_CreateShaderResourceView(gfx->dev, (ID3D11Resource*)s->texBGRA, NULL, &s->srvBGRA));
}

static BOOL rail_target_create_swapchain_locked(ConsoleGfx* gfx, GfxRailTarget* t, UINT32 w, UINT32 h) {
    safe_release(t->backRtv);
    t->backRtv = NULL;
    safe_release(t->swapChain);
    t->swapChain = NULL;
    DXGI_SWAP_CHAIN_DESC1 scd;
    memset(&scd, 0, sizeof(scd));
    scd.Width = w;
    scd.Height = h;
    scd.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    scd.SampleDesc.Count = 1;
    scd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    scd.BufferCount = 3;
    scd.Scaling = DXGI_SCALING_STRETCH;
    scd.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
    scd.AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED;
    HRESULT hr = IDXGIFactory2_CreateSwapChainForComposition(
        gfx->dxgiFactory2, (IUnknown*)gfx->dev, &scd, NULL, &t->swapChain);
    if (FAILED(hr) || !t->swapChain) {
        t->swapChain = NULL;
        return FALSE;
    }
    hr = dcomp_Visual_SetContent(t->dcompVisual, (IUnknown*)t->swapChain);
    if (FAILED(hr)) {
        safe_release(t->swapChain);
        t->swapChain = NULL;
        return FALSE;
    }
    t->width = w;
    t->height = h;
    t->fullFramesRemaining = 3u;
    t->needCommit = TRUE;
    return TRUE;
}

static BOOL rail_target_present_locked(ConsoleGfx* gfx, GfxRailTarget* t, GfxSurface* s, UINT32 w, UINT32 h) {
    if (!gfx || !t || !s || !w || !h || w > 8192u || h > 8192u) return FALSE;
    if (!t->swapChain) {
        if (!rail_target_create_swapchain_locked(gfx, t, w, h)) return FALSE;
    } else if (t->width != w || t->height != h) {
        safe_release(t->backRtv);
        t->backRtv = NULL;
        HRESULT hr = IDXGISwapChain1_ResizeBuffers(t->swapChain, 3, w, h, DXGI_FORMAT_B8G8R8A8_UNORM, 0);
        if (FAILED(hr)) {
            if (!rail_target_create_swapchain_locked(gfx, t, w, h)) return FALSE;
        } else {
            t->width = w;
            t->height = h;
            t->fullFramesRemaining = 3u;
        }
    }
    if (!t->backRtv) {
        ID3D11Texture2D* backTex = NULL;
        HRESULT hr = IDXGISwapChain1_GetBuffer(t->swapChain, 0, &kIID_ID3D11Texture2D, (void**)&backTex);
        if (FAILED(hr) || !backTex) return FALSE;
        hr = ID3D11Device_CreateRenderTargetView(gfx->dev, (ID3D11Resource*)backTex, NULL, &t->backRtv);
        safe_release(backTex);
        if (FAILED(hr) || !t->backRtv) return FALSE;
    }
    if (!surface_ensure_srv(gfx, s)) return FALSE;
    ConsoleRect dstR = { 0, 0, (INT32)w, (INT32)h };
    UINT32 opaqueFlag = (s->pixelFormat != PIXEL_FORMAT_BGRA32) ? 1u : 0u;
    draw_shader_rect(gfx, gfx->psRailPremult, 1, &t->backRtv, 1, &s->srvBGRA, dstR, w, h, opaqueFlag, 0u);

    HRESULT hr;
    if (t->fullFramesRemaining == 0 && !t->needCommit && !s->frameDirtyFull && s->frameDirtyCount > 0) {
        RECT dirtyRects[GFX_FRAME_DIRTY_CAP];
        UINT nDirty = 0;
        for (UINT32 i = 0; i < s->frameDirtyCount && nDirty < GFX_FRAME_DIRTY_CAP; i++) {
            LONG dl = i32_max(0, s->frameDirty[i].left);
            LONG dt = i32_max(0, s->frameDirty[i].top);
            LONG dr = i32_min((INT32)w, s->frameDirty[i].right);
            LONG db = i32_min((INT32)h, s->frameDirty[i].bottom);
            if (dr > dl && db > dt) {
                dirtyRects[nDirty].left = dl;
                dirtyRects[nDirty].top = dt;
                dirtyRects[nDirty].right = dr;
                dirtyRects[nDirty].bottom = db;
                nDirty++;
            }
        }
        if (nDirty > 0) {
            DXGI_PRESENT_PARAMETERS pp;
            memset(&pp, 0, sizeof(pp));
            pp.DirtyRectsCount = nDirty;
            pp.pDirtyRects = dirtyRects;
            hr = IDXGISwapChain1_Present1(t->swapChain, 0, 0, &pp);
        } else {
            hr = IDXGISwapChain1_Present(t->swapChain, 0, 0);
        }
    } else {
        hr = IDXGISwapChain1_Present(t->swapChain, 0, 0);
        if (SUCCEEDED(hr) && t->fullFramesRemaining > 0)
            t->fullFramesRemaining--;
    }
    if (FAILED(hr)) return FALSE;
    if (t->needCommit) {
        if (FAILED(dcomp_Commit(gfx->dcompDev))) return FALSE;
        t->needCommit = FALSE;
    }
    return TRUE;
}

static UINT32 publish_rail_gpu_locked(ConsoleGfx* gfx, GfxSurface* only, GfxRailGpuNotify* outList, UINT32 maxOut) {
    if (!gfx || !gfx->c || !gfx->c->railMode || !gfx->railGpuEnabled) return 0;
    UINT32 notifyCount = 0;
    BOOL anyPublished = FALSE;
    for (UINT32 i = 0; i < gfx->surfaceCount; i++) {
        GfxSurface* s = gfx->surfaces[i];
        if (!s || (only && s != only) || !s->mappedWindowId || !s->hasContent) continue;
        if (!s->windowSurfaceDirty && s->frameDirtyCount == 0 && !s->frameDirtyFull) continue;
        UINT32 w = s->mappedWidth ? u32_min(s->width, s->mappedWidth) : s->width;
        UINT32 h = s->mappedHeight ? u32_min(s->height, s->mappedHeight) : s->height;
        if (!w || !h || w > 8192u || h > 8192u) continue;
        GfxRailTarget* t = rail_find_target_locked(gfx, (UINT32)s->mappedWindowId);
        if (t) {
            BOOL iconic = rail_hwnd_is_iconic(t->hwnd);
            if ((t->guestMinimized || iconic) && t->hasPresentedFrame) {
                if (iconic) t->hostWasIconic = TRUE;
                t->restoreDeferred = TRUE;
                t->fullFramesRemaining = 3u;
            } else {
                if (!iconic && t->hostWasIconic) {
                    t->hostWasIconic = FALSE;
                    t->fullFramesRemaining = 3u;
                }
                BOOL hold = FALSE;
                if (t->restoreGateActive) {
                    UINT64 elapsed = GetTickCount64() - t->restoreGateStartMs;
                    if (elapsed < 450u && rail_frame_is_transitional_restore(gfx, t, s, w, h)) {
                        hold = TRUE;
                        t->restoreDeferred = TRUE;
                        t->restoreGatedCount++;
                        t->fullFramesRemaining = 3u;
                    } else {
                        t->restoreGateActive = FALSE;
                        t->fullFramesRemaining = 3u;
                    }
                }
                if (!hold && rail_target_present_locked(gfx, t, s, w, h)) {
                    t->hasPresentedFrame = TRUE;
                    t->restoreDeferred = FALSE;
                }
            }
        }
        s->frameDirtyCount = 0;
        s->frameDirtyFull = FALSE;
        s->windowSurfaceDirty = FALSE;
        anyPublished = TRUE;
        if (s->lastNotifiedGpuW != w || s->lastNotifiedGpuH != h) {
            s->lastNotifiedGpuW = w;
            s->lastNotifiedGpuH = h;
            if (outList && notifyCount < maxOut) {
                outList[notifyCount++] = (GfxRailGpuNotify){
                    .windowId = (UINT32)s->mappedWindowId,
                    .width = w,
                    .height = h
                };
            }
        }
    }
    if (anyPublished) {
        EnterCriticalSection(&gfx->c->outputGate);
        if (!gfx->c->frameWidth || !gfx->c->frameHeight) {
            gfx->c->frameWidth = gfx->outputWidth ? gfx->outputWidth : 1920u;
            gfx->c->frameHeight = gfx->outputHeight ? gfx->outputHeight : 1080u;
        }
        InterlockedExchange(&gfx->c->displayReady, TRUE);
        LeaveCriticalSection(&gfx->c->outputGate);
    }
    return notifyCount;
}

static void emit_rail_gpu_notifies(ConsoleContext* c, const GfxRailGpuNotify* list, UINT32 count) {
    for (UINT32 i = 0; i < count; i++) {
        console_rail_emit_window_gpu_ready(c, list[i].windowId, list[i].width, list[i].height);
    }
}

static UINT gfx_EndFrame(RdpgfxClientContext* context, const RDPGFX_END_FRAME_PDU* pdu) {
    ConsoleGfx* gfx = context ? (ConsoleGfx*)context->custom : NULL;
    if (!gfx || !pdu) return ERROR_INVALID_PARAMETER;
    exhv_gpu_callback cb = NULL;
    void* cbUser = NULL;
    GfxRailSnapshot railSnaps[GFX_MAX_SURFACES];
    GfxRailGpuNotify railNotifies[GFX_MAX_SURFACES];
    UINT32 railCount = 0;
    UINT32 gpuNotifyCount = 0;
    EnterCriticalSection(&gfx->lock);
    gfx->inFrame = FALSE;
    gfx->totalFramesDecoded++;
    publish_output_locked(gfx, &cb, &cbUser);
    if (gfx->c && gfx->c->railMode) {
        if (gfx->railGpuEnabled)
            gpuNotifyCount = publish_rail_gpu_locked(gfx, NULL, railNotifies, GFX_MAX_SURFACES);
        else
            railCount = collect_rail_windows_locked(gfx, NULL, railSnaps, GFX_MAX_SURFACES);
    }
    LeaveCriticalSection(&gfx->lock);
    if (cb) cb(cbUser);
    if (gpuNotifyCount > 0) emit_rail_gpu_notifies(gfx->c, railNotifies, gpuNotifyCount);
    if (railCount > 0) emit_rail_snapshots(gfx->c, railSnaps, railCount);
    return CHANNEL_RC_OK;
}

static UINT gfx_SolidFill(RdpgfxClientContext* context, const RDPGFX_SOLID_FILL_PDU* pdu) {
    ConsoleGfx* gfx = context ? (ConsoleGfx*)context->custom : NULL;
    if (!gfx || !pdu) return ERROR_INVALID_PARAMETER;
    EnterCriticalSection(&gfx->lock);
    GfxSurface* s = gfx_find_surface(gfx, pdu->surfaceId);
    if (s && pdu->fillRectCount > 0) {
        uint32_t alpha = (s->pixelFormat == PIXEL_FORMAT_BGRA32) ? (uint32_t)pdu->fillPixel.XA : 0xFFu;
        uint32_t packed = (alpha << 24) | ((uint32_t)pdu->fillPixel.R << 16) | ((uint32_t)pdu->fillPixel.G << 8) | (uint32_t)pdu->fillPixel.B;
        draw_shader_begin(gfx, gfx->psSolidFill, 1, &s->rtvBGRA, 0, NULL, s->width, s->height);
        if (s->hasAlphaPlane && !s->sourceHasAlpha) draw_shader_set_rgb_only(gfx, TRUE);
        for (UINT16 i = 0; i < pdu->fillRectCount; i++) {
            RECTANGLE_16 rf = pdu->fillRects[i];
            ConsoleRect cr = {
                i32_max(0, rf.left), i32_max(0, rf.top),
                i32_min((INT32)s->width, rf.right), i32_min((INT32)s->height, rf.bottom)
            };
            if (cr.right > cr.left && cr.bottom > cr.top) {
                draw_shader_quad(gfx, cr, s->width, s->height, 0, packed);
                surface_mark_gpu_ahead(s, cr);
                surface_record_dirty(s, cr);
            }
        }
        draw_shader_end(gfx);
    }
    LeaveCriticalSection(&gfx->lock);
    return CHANNEL_RC_OK;
}

static UINT gfx_SurfaceToSurface(RdpgfxClientContext* context, const RDPGFX_SURFACE_TO_SURFACE_PDU* pdu) {
    ConsoleGfx* gfx = context ? (ConsoleGfx*)context->custom : NULL;
    if (!gfx || !pdu) return ERROR_INVALID_PARAMETER;
    EnterCriticalSection(&gfx->lock);
    GfxSurface* src = gfx_find_surface(gfx, pdu->surfaceIdSrc);
    GfxSurface* dst = gfx_find_surface(gfx, pdu->surfaceIdDest);
    if (src && dst && pdu->rectSrc.right > pdu->rectSrc.left && pdu->rectSrc.bottom > pdu->rectSrc.top) {
        INT32 sl = i32_max(0, pdu->rectSrc.left);
        INT32 st = i32_max(0, pdu->rectSrc.top);
        INT32 sr = i32_min((INT32)src->width, pdu->rectSrc.right);
        INT32 sb = i32_min((INT32)src->height, pdu->rectSrc.bottom);
        if (sr > sl && sb > st) {
            UINT32 copyW = (UINT32)(sr - sl), copyH = (UINT32)(sb - st);
            BOOL anyOverlap = FALSE;
            if (src == dst) {
                for (UINT16 i = 0; i < pdu->destPtsCount; i++) {
                    INT32 dx = pdu->destPts[i].x, dy = pdu->destPts[i].y;
                    if (dx >= (INT32)dst->width || dy >= (INT32)dst->height) continue;
                    UINT32 cw = u32_min(copyW, dst->width - (UINT32)i32_max(0, dx));
                    UINT32 ch = u32_min(copyH, dst->height - (UINT32)i32_max(0, dy));
                    if (cw && ch && dx < sr && (dx + (INT32)cw) > sl && dy < sb && (dy + (INT32)ch) > st) {
                        anyOverlap = TRUE;
                        break;
                    }
                }
            }
            if (anyOverlap && !dst->texMoveScratch) {
                D3D11_TEXTURE2D_DESC td = {
                    .Width = dst->width, .Height = dst->height, .MipLevels = 1, .ArraySize = 1,
                    .Format = DXGI_FORMAT_B8G8R8A8_UNORM, .SampleDesc = {1, 0},
                    .Usage = D3D11_USAGE_DEFAULT, .BindFlags = D3D11_BIND_SHADER_RESOURCE,
                    .CPUAccessFlags = 0, .MiscFlags = 0
                };
                (void)ID3D11Device_CreateTexture2D(gfx->dev, &td, NULL, &dst->texMoveScratch);
            }
            BOOL useScratch = anyOverlap && (dst->texMoveScratch != NULL);
            if (useScratch) {
                D3D11_BOX fullBox = { (UINT)sl, (UINT)st, 0, (UINT)sr, (UINT)sb, 1 };
                ID3D11DeviceContext_CopySubresourceRegion(gfx->ctx, (ID3D11Resource*)dst->texMoveScratch, 0,
                                                          0, 0, 0, (ID3D11Resource*)src->texBGRA, 0, &fullBox);
            }
            for (UINT16 i = 0; i < pdu->destPtsCount; i++) {
                INT32 dx = pdu->destPts[i].x, dy = pdu->destPts[i].y;
                if (dx >= (INT32)dst->width || dy >= (INT32)dst->height) continue;
                UINT32 cw = u32_min(copyW, dst->width - (UINT32)i32_max(0, dx));
                UINT32 ch = u32_min(copyH, dst->height - (UINT32)i32_max(0, dy));
                if (!cw || !ch) continue;
                if (useScratch) {
                    D3D11_BOX tbox = { 0, 0, 0, cw, ch, 1 };
                    ID3D11DeviceContext_CopySubresourceRegion(gfx->ctx, (ID3D11Resource*)dst->texBGRA, 0,
                                                              (UINT)dx, (UINT)dy, 0, (ID3D11Resource*)dst->texMoveScratch, 0, &tbox);
                } else {
                    D3D11_BOX sbox = { (UINT)sl, (UINT)st, 0, (UINT)sl + cw, (UINT)st + ch, 1 };
                    ID3D11DeviceContext_CopySubresourceRegion(gfx->ctx, (ID3D11Resource*)dst->texBGRA, 0,
                                                              (UINT)dx, (UINT)dy, 0, (ID3D11Resource*)src->texBGRA, 0, &sbox);
                }
                ConsoleRect drect = { dx, dy, dx + (INT32)cw, dy + (INT32)ch };
                surface_mark_gpu_ahead(dst, drect);
                surface_record_dirty(dst, drect);
            }
        }
    }
    LeaveCriticalSection(&gfx->lock);
    return CHANNEL_RC_OK;
}

static BOOL ensure_cache_slot(ConsoleGfx* gfx, UINT16 slot) {
    if ((UINT32)slot >= GFX_CACHE_SLOT_MAX) return FALSE;
    if ((UINT32)slot < gfx->cacheCap) return TRUE;
    UINT32 ncap = u32_max(64u, gfx->cacheCap);
    while (ncap <= (UINT32)slot) ncap *= 2u;
    GfxCacheSlot* grown = realloc(gfx->cache, (size_t)ncap * sizeof(*grown));
    if (!grown) return FALSE;
    memset(grown + gfx->cacheCap, 0, (size_t)(ncap - gfx->cacheCap) * sizeof(*grown));
    gfx->cache = grown;
    gfx->cacheCap = ncap;
    return TRUE;
}

static UINT gfx_SurfaceToCache(RdpgfxClientContext* context, const RDPGFX_SURFACE_TO_CACHE_PDU* pdu) {
    ConsoleGfx* gfx = context ? (ConsoleGfx*)context->custom : NULL;
    if (!gfx || !pdu) return ERROR_INVALID_PARAMETER;
    EnterCriticalSection(&gfx->lock);
    GfxSurface* s = gfx_find_surface(gfx, pdu->surfaceId);
    if (s) {
        INT32 width = i32_min((INT32)s->width, pdu->rectSrc.right) - (INT32)pdu->rectSrc.left;
        INT32 height = i32_min((INT32)s->height, pdu->rectSrc.bottom) - (INT32)pdu->rectSrc.top;
        if (width > 0 && height > 0 && ensure_cache_slot(gfx, pdu->cacheSlot)) {
            UINT32 w = (UINT32)width, h = (UINT32)height;
            GfxCacheSlot* cs = &gfx->cache[pdu->cacheSlot];
            if (!cs->tex || cs->width != w || cs->height != h) {
                UINT64 bytes = bgra_bytes(w, h);
                UINT64 replaced = bgra_bytes(cs->width, cs->height);
                UINT64 cacheLimit = (context->ConfirmedCaps.flags & RDPGFX_CAPS_FLAG_SMALL_CACHE)
                    ? 16u * 1024u * 1024u : 100u * 1024u * 1024u;
                if (gfx->cacheBytes - replaced + bytes > cacheLimit ||
                    gfx->surfaceBytes + gfx->cacheBytes - replaced + bytes > GFX_TEXTURE_BUDGET) {
                    LeaveCriticalSection(&gfx->lock);
                    return CHANNEL_RC_NO_MEMORY;
                }
                gfx->cacheBytes -= replaced;
                safe_release(cs->tex);
                memset(cs, 0, sizeof(*cs));
                D3D11_TEXTURE2D_DESC td = {
                    .Width = w, .Height = h, .MipLevels = 1, .ArraySize = 1,
                    .Format = DXGI_FORMAT_B8G8R8A8_UNORM, .SampleDesc = {1, 0},
                    .Usage = D3D11_USAGE_DEFAULT, .BindFlags = D3D11_BIND_SHADER_RESOURCE,
                    .CPUAccessFlags = 0, .MiscFlags = 0
                };
                if (SUCCEEDED(ID3D11Device_CreateTexture2D(gfx->dev, &td, NULL, &cs->tex))) {
                    gfx->cacheBytes += bytes;
                    cs->width = (UINT16)w;
                    cs->height = (UINT16)h;
                }
            }
            if (cs->tex) {
                D3D11_BOX sbox = { (UINT)pdu->rectSrc.left, (UINT)pdu->rectSrc.top, 0,
                                   (UINT)pdu->rectSrc.left + w, (UINT)pdu->rectSrc.top + h, 1 };
                ID3D11DeviceContext_CopySubresourceRegion(gfx->ctx, (ID3D11Resource*)cs->tex, 0, 0, 0, 0,
                                                          (ID3D11Resource*)s->texBGRA, 0, &sbox);
                cs->cacheKey = pdu->cacheKey;
                cs->occupied = TRUE;
            }
        }
    }
    LeaveCriticalSection(&gfx->lock);
    return CHANNEL_RC_OK;
}

static UINT gfx_CacheToSurface(RdpgfxClientContext* context, const RDPGFX_CACHE_TO_SURFACE_PDU* pdu) {
    ConsoleGfx* gfx = context ? (ConsoleGfx*)context->custom : NULL;
    if (!gfx || !pdu) return ERROR_INVALID_PARAMETER;
    EnterCriticalSection(&gfx->lock);
    GfxSurface* dst = gfx_find_surface(gfx, pdu->surfaceId);
    GfxCacheSlot* cs = (pdu->cacheSlot < gfx->cacheCap) ? &gfx->cache[pdu->cacheSlot] : NULL;
    if (dst && cs && cs->occupied && cs->tex) {
        for (UINT16 i = 0; i < pdu->destPtsCount; i++) {
            INT32 dx = pdu->destPts[i].x, dy = pdu->destPts[i].y;
            if (dx >= (INT32)dst->width || dy >= (INT32)dst->height) continue;
            UINT32 cw = u32_min(cs->width, dst->width - (UINT32)i32_max(0, dx));
            UINT32 ch = u32_min(cs->height, dst->height - (UINT32)i32_max(0, dy));
            if (!cw || !ch) continue;
            D3D11_BOX sbox = { 0, 0, 0, cw, ch, 1 };
            ID3D11DeviceContext_CopySubresourceRegion(gfx->ctx, (ID3D11Resource*)dst->texBGRA, 0,
                                                      (UINT)dx, (UINT)dy, 0, (ID3D11Resource*)cs->tex, 0, &sbox);
            ConsoleRect drect = { dx, dy, dx + (INT32)cw, dy + (INT32)ch };
            surface_mark_gpu_ahead(dst, drect);
            surface_record_dirty(dst, drect);
        }
    }
    LeaveCriticalSection(&gfx->lock);
    return CHANNEL_RC_OK;
}

static UINT gfx_EvictCacheEntry(RdpgfxClientContext* context, const RDPGFX_EVICT_CACHE_ENTRY_PDU* pdu) {
    ConsoleGfx* gfx = context ? (ConsoleGfx*)context->custom : NULL;
    if (!gfx || !pdu) return ERROR_INVALID_PARAMETER;
    EnterCriticalSection(&gfx->lock);
    if (pdu->cacheSlot < gfx->cacheCap) {
        gfx->cacheBytes -= bgra_bytes(gfx->cache[pdu->cacheSlot].width, gfx->cache[pdu->cacheSlot].height);
        safe_release(gfx->cache[pdu->cacheSlot].tex);
        memset(&gfx->cache[pdu->cacheSlot], 0, sizeof(gfx->cache[pdu->cacheSlot]));
    }
    LeaveCriticalSection(&gfx->lock);
    return CHANNEL_RC_OK;
}

static BOOL gfx_ensure_codec(ConsoleGfx* gfx, UINT32 codecFlag) {
    if (!gfx) return FALSE;
    if (!gfx->codecs) {
        gfx->codecs = freerdp_client_codecs_new(0);
        if (!gfx->codecs) return FALSE;
    }
    if ((gfx->preparedCodecFlags & codecFlag) == codecFlag) return TRUE;
    UINT32 w = u32_max(1920u, gfx->outputWidth);
    UINT32 h = u32_max(1080u, gfx->outputHeight);
    if (!freerdp_client_codecs_prepare(gfx->codecs, codecFlag, w, h)) return FALSE;
    gfx->preparedCodecFlags |= codecFlag;
    if (codecFlag == FREERDP_CODEC_PROGRESSIVE && gfx->codecs->progressive) {
        for (UINT32 i = 0; i < gfx->surfaceCount; i++) {
            GfxSurface* sf = gfx->surfaces[i];
            if (sf) (void)progressive_create_surface_context(gfx->codecs->progressive, sf->surfaceId, sf->width, sf->height);
        }
    }
    return TRUE;
}

static UINT gfx_MapSurfaceToOutput(RdpgfxClientContext* context, const RDPGFX_MAP_SURFACE_TO_OUTPUT_PDU* pdu) {
    ConsoleGfx* gfx = context ? (ConsoleGfx*)context->custom : NULL;
    if (!gfx || !pdu) return ERROR_INVALID_PARAMETER;
    exhv_gpu_callback cb = NULL;
    void* cbUser = NULL;
    EnterCriticalSection(&gfx->lock);
    GfxSurface* s = gfx_find_surface(gfx, pdu->surfaceId);
    if (s) {
        s->originX = pdu->outputOriginX;
        s->originY = pdu->outputOriginY;
        s->mappedWindowId = 0;
        s->mappedToOutput = TRUE;
        gfx->hasMappedSurface = TRUE;
        gfx->mappedSurfaceId = pdu->surfaceId;
        if (s->hasContent) {
            s->frameDirtyFull = TRUE;
            publish_output_locked(gfx, &cb, &cbUser);
        }
    }
    LeaveCriticalSection(&gfx->lock);
    if (cb) cb(cbUser);
    return CHANNEL_RC_OK;
}

/* RAIL sends separate alpha updates. Decode the complete plane before changing
 * the surface, then preserve RGB from earlier GPU copies or fills in this frame. */
static void rail_apply_alpha(ConsoleGfx* gfx, GfxSurface* s, const RDPGFX_SURFACE_COMMAND* cmd) {
    if (s->pixelFormat != PIXEL_FORMAT_BGRA32 || !cmd->data || cmd->length < 4 ||
        get16(cmd->data) != 0x414c || !cmd->width || !cmd->height ||
        cmd->left >= s->width || cmd->top >= s->height ||
        cmd->width > s->width - cmd->left || cmd->height > s->height - cmd->top) return;

    UINT32 total = cmd->width * cmd->height;
    const BYTE* plane = cmd->data + 4;
    UINT32 length = cmd->length - 4;
    BYTE* expanded = NULL;
    if (get16(cmd->data + 2) == 0) {
        if (length < total) return;
    } else {
        expanded = malloc(total);
        if (!expanded) return;
        UINT32 offset = 0, written = 0;
        while (written < total) {
            if (length - offset < 2) goto done;
            BYTE value = plane[offset++];
            UINT32 count = plane[offset++];
            if (count == 0xff) {
                if (length - offset < 2) goto done;
                count = get16(plane + offset);
                offset += 2;
                if (count == 0xffff) {
                    if (length - offset < 4) goto done;
                    count = get32(plane + offset);
                    offset += 4;
                }
            }
            if (!count || count > total - written) goto done;
            memset(expanded + written, value, count);
            written += count;
        }
        plane = expanded;
    }
    ConsoleRect rect = { (INT32)cmd->left, (INT32)cmd->top,
        (INT32)(cmd->left + cmd->width), (INT32)(cmd->top + cmd->height) };
    if (gfx->psRailAlpha && gfx->bsAlphaOnly && ensure_alpha_upload(gfx, cmd->width, cmd->height)) {
        D3D11_BOX upBox = { 0, 0, 0, cmd->width, cmd->height, 1 };
        ID3D11DeviceContext_UpdateSubresource(gfx->ctx, (ID3D11Resource*)gfx->alphaTex, 0, &upBox, plane, cmd->width, 0);
        draw_shader_begin(gfx, gfx->psRailAlpha, 1, &s->rtvBGRA, 1, &gfx->alphaSrv, s->width, s->height);
        ID3D11DeviceContext_OMSetBlendState(gfx->ctx, gfx->bsAlphaOnly, NULL, 0xFFFFFFFFu);
        draw_shader_quad(gfx, rect, s->width, s->height, 0, 0);
        draw_shader_end(gfx);
        s->hasAlphaPlane = TRUE;
        surface_mark_gpu_ahead(s, rect);
        surface_record_dirty(s, rect);
    }
done:
    free(expanded);
}

static UINT gfx_SurfaceCommand(RdpgfxClientContext* context, const RDPGFX_SURFACE_COMMAND* cmd) {
    ConsoleGfx* gfx = context ? (ConsoleGfx*)context->custom : NULL;
    if (!gfx || !cmd) return ERROR_INVALID_PARAMETER;
    EnterCriticalSection(&gfx->lock);
    GfxSurface* s = gfx_find_surface(gfx, (UINT16)cmd->surfaceId);
    if (!s) {
        LeaveCriticalSection(&gfx->lock);
        return CHANNEL_RC_OK;
    }

    switch (cmd->codecId) {
        case RDPGFX_CODECID_ALPHA:
            if (gfx->c && gfx->c->railMode) rail_apply_alpha(gfx, s, cmd);
            break;
        case RDPGFX_CODECID_AVC420: {
            InterlockedOr(&gfx->seenCodecMask, 0x20L);
            const RDPGFX_AVC420_BITMAP_STREAM* bs = (const RDPGFX_AVC420_BITMAP_STREAM*)cmd->extra;
            if (!bs || !bs->data || !bs->length) break;
            int dec = h264_decode_to_nv12(gfx, &s->mainDec, &s->mainNv12, s->width, s->height, bs->data, bs->length);
            if (dec > 0 && s->mainNv12.srvY && s->mainNv12.srvUV) {
                ID3D11ShaderResourceView* srvs[2] = { s->mainNv12.srvY, s->mainNv12.srvUV };
                UINT32 mw = u32_min(s->width, s->mainNv12.width);
                UINT32 mh = u32_min(s->height, s->mainNv12.height);
                if (bs->meta.numRegionRects > 0) {
                    draw_shader_begin(gfx, gfx->psAvc420, 1, &s->rtvBGRA, 2, srvs, s->width, s->height);
                    if (s->hasAlphaPlane) draw_shader_set_rgb_only(gfx, TRUE);
                    for (UINT32 i = 0; i < bs->meta.numRegionRects; i++) {
                        RECTANGLE_16 rr = bs->meta.regionRects[i];
                        ConsoleRect cr = { i32_max(0, rr.left), i32_max(0, rr.top), i32_min((INT32)mw, rr.right), i32_min((INT32)mh, rr.bottom) };
                        if (cr.right > cr.left && cr.bottom > cr.top) {
                            draw_shader_quad(gfx, cr, s->width, s->height, 0, 0);
                            surface_mark_gpu_ahead(s, cr);
                            surface_record_dirty(s, cr);
                        }
                    }
                    draw_shader_end(gfx);
                }
            } else if (dec < 0 && surface_ensure_cpu_h264(s)) {
                ConsoleRect fullR = { 0, 0, (INT32)s->width, (INT32)s->height };
                if (surface_ensure_cpu_mirror(gfx, s, fullR, FALSE)) {
                    CpuDecodeProbe probe;
                    cpu_probe_begin(s, bs->meta.regionRects, bs->meta.numRegionRects, &probe);
                    int rcDec = avc420_decompress(s->cpuH264, bs->data, bs->length, s->cpuMirror, s->pixelFormat,
                                                  s->cpuStride, s->width, s->height, bs->meta.regionRects, bs->meta.numRegionRects);
                    /* FreeRDP's MediaFoundation CPU decoder shares CMSH264DecoderMFT's initial
                     * STREAM_CHANGE -> MF_E_TRANSFORM_NEED_MORE_INPUT quirk and returns 1 without
                     * writing pixels; kick once with the same IDR to flush the first frame. */
                    if (rcDec >= 0 && probe.active && !cpu_probe_decoded(&probe)) {
                        rcDec = avc420_decompress(s->cpuH264, bs->data, bs->length, s->cpuMirror, s->pixelFormat,
                                                  s->cpuStride, s->width, s->height, bs->meta.regionRects, bs->meta.numRegionRects);
                    }
                    if (rcDec >= 0 && cpu_probe_decoded(&probe)) {
                        s->cpuH264HasOutput = TRUE;
                        for (UINT32 i = 0; i < bs->meta.numRegionRects; i++) {
                            RECTANGLE_16 rr = bs->meta.regionRects[i];
                            ConsoleRect cr = { i32_max(0, rr.left), i32_max(0, rr.top), i32_min((INT32)s->width, rr.right), i32_min((INT32)s->height, rr.bottom) };
                            if (s->sourceHasAlpha && !s->hasAlphaPlane) surface_fill_cpu_alpha_opaque(s, cr.left, cr.top, cr.right, cr.bottom);
                            surface_upload_cpu_rect(gfx, s, cr);
                            surface_record_dirty(s, cr);
                        }
                    } else {
                        cpu_probe_restore(&probe);
                    }
                }
            }
            break;
        }
#if defined(WITH_GFX_AZURE)
        case RDPGFX_CODECID_HEVC420: {
            InterlockedOr(&gfx->seenCodecMask, 0x80L);
            const RDPGFX_HEVC_BITMAP_STREAM* bs = (const RDPGFX_HEVC_BITMAP_STREAM*)cmd->extra;
            if (!bs || !bs->data || !bs->length) break;
            int dec = hevc_decode_to_nv12(gfx, &s->hevcDec, &s->hevcNv12, s->width, s->height, bs->data, bs->length);
            if (dec > 0 && s->hevcNv12.srvY && s->hevcNv12.srvUV) {
                ID3D11ShaderResourceView* srvs[2] = { s->hevcNv12.srvY, s->hevcNv12.srvUV };
                UINT32 mw = u32_min(s->width, s->hevcNv12.width);
                UINT32 mh = u32_min(s->height, s->hevcNv12.height);
                if (bs->meta.numRegionRects > 0) {
                    draw_shader_begin(gfx, gfx->psAvc420, 1, &s->rtvBGRA, 2, srvs, s->width, s->height);
                    if (s->hasAlphaPlane) draw_shader_set_rgb_only(gfx, TRUE);
                    for (UINT32 i = 0; i < bs->meta.numRegionRects; i++) {
                        RECTANGLE_16 rr = bs->meta.regionRects[i];
                        ConsoleRect cr = { i32_max(0, rr.left), i32_max(0, rr.top), i32_min((INT32)mw, rr.right), i32_min((INT32)mh, rr.bottom) };
                        if (cr.right > cr.left && cr.bottom > cr.top) {
                            draw_shader_quad(gfx, cr, s->width, s->height, 0, 0);
                            surface_mark_gpu_ahead(s, cr);
                            surface_record_dirty(s, cr);
                        }
                    }
                    draw_shader_end(gfx);
                }
            } else if (dec < 0 && surface_ensure_cpu_hevc(s)) {
                ConsoleRect fullR = { 0, 0, (INT32)s->width, (INT32)s->height };
                if (surface_ensure_cpu_mirror(gfx, s, fullR, FALSE)) {
                    if (freerdp_hevc_decompress(s->cpuHevc, bs->data, bs->length, s->cpuMirror, s->pixelFormat,
                                                s->cpuStride, s->width, s->height, bs->meta.regionRects, bs->meta.numRegionRects) >= 0) {
                        for (UINT32 i = 0; i < bs->meta.numRegionRects; i++) {
                            RECTANGLE_16 rr = bs->meta.regionRects[i];
                            ConsoleRect cr = { i32_max(0, rr.left), i32_max(0, rr.top), i32_min((INT32)s->width, rr.right), i32_min((INT32)s->height, rr.bottom) };
                            if (s->sourceHasAlpha && !s->hasAlphaPlane) surface_fill_cpu_alpha_opaque(s, cr.left, cr.top, cr.right, cr.bottom);
                            surface_upload_cpu_rect(gfx, s, cr);
                            surface_record_dirty(s, cr);
                        }
                    }
                }
            }
            break;
        }
#endif
        case RDPGFX_CODECID_AVC444:
        case RDPGFX_CODECID_AVC444v2: {
            InterlockedOr(&gfx->seenCodecMask, 0x40L);
            const RDPGFX_AVC444_BITMAP_STREAM* bs = (const RDPGFX_AVC444_BITMAP_STREAM*)cmd->extra;
            if (!bs || !ensure_surface_yuv444(gfx, s)) break;
            BOOL isV2 = (cmd->codecId == RDPGFX_CODECID_AVC444v2);
            int decMain = 0, decAux = 0;
            BOOL needCpuFallback = FALSE;
            if (bs->LC == 0 || bs->LC == 1) {
                const RDPGFX_AVC420_BITMAP_STREAM* m = &bs->bitstream[0];
                if (m->data && m->length) {
                    decMain = h264_decode_to_nv12(gfx, &s->mainDec, &s->mainNv12, s->width, s->height, m->data, m->length);
                    if (decMain < 0) needCpuFallback = TRUE;
                }
            }
            if (!needCpuFallback && (bs->LC == 0 || bs->LC == 2)) {
                const RDPGFX_AVC420_BITMAP_STREAM* a = (bs->LC == 0) ? &bs->bitstream[1] : &bs->bitstream[0];
                if (a->data && a->length) {
                    decAux = h264_decode_to_nv12(gfx, &s->auxDec, &s->auxNv12, s->width, s->height, a->data, a->length);
                    if (decAux < 0) needCpuFallback = TRUE;
                }
            }
            if (needCpuFallback) {
                if (surface_ensure_cpu_h264(s)) {
                    ConsoleRect fullR = { 0, 0, (INT32)s->width, (INT32)s->height };
                    if (surface_ensure_cpu_mirror(gfx, s, fullR, FALSE)) {
                        const RDPGFX_AVC420_BITMAP_STREAM* b0 = &bs->bitstream[0];
                        const RDPGFX_AVC420_BITMAP_STREAM* b1 = &bs->bitstream[1];
                        CpuDecodeProbe probe;
                        cpu_probe_begin(s, b0->meta.regionRects, b0->meta.numRegionRects, &probe);
                        int rcDec = avc444_decompress(s->cpuH264, bs->LC,
                                                      b0->meta.regionRects, b0->meta.numRegionRects, b0->data, b0->length,
                                                      b1->meta.regionRects, b1->meta.numRegionRects, b1->data, b1->length,
                                                      s->cpuMirror, s->pixelFormat, s->cpuStride, s->width, s->height,
                                                      cmd->codecId);
                        if (rcDec >= 0 && probe.active && !cpu_probe_decoded(&probe)) {
                            rcDec = avc444_decompress(s->cpuH264, bs->LC,
                                                      b0->meta.regionRects, b0->meta.numRegionRects, b0->data, b0->length,
                                                      b1->meta.regionRects, b1->meta.numRegionRects, b1->data, b1->length,
                                                      s->cpuMirror, s->pixelFormat, s->cpuStride, s->width, s->height,
                                                      cmd->codecId);
                        }
                        if (rcDec >= 0 && cpu_probe_decoded(&probe)) {
                            s->cpuH264HasOutput = TRUE;
                            const RDPGFX_AVC420_BITMAP_STREAM* d0 = &bs->bitstream[0];
                            for (UINT32 i = 0; i < d0->meta.numRegionRects; i++) {
                                RECTANGLE_16 rr = d0->meta.regionRects[i];
                                ConsoleRect cr = { i32_max(0, rr.left), i32_max(0, rr.top), i32_min((INT32)s->width, rr.right), i32_min((INT32)s->height, rr.bottom) };
                                if (s->sourceHasAlpha && !s->hasAlphaPlane) surface_fill_cpu_alpha_opaque(s, cr.left, cr.top, cr.right, cr.bottom);
                                surface_upload_cpu_rect(gfx, s, cr);
                                surface_record_dirty(s, cr);
                            }
                            if (bs->LC == 0) {
                                for (UINT32 i = 0; i < b1->meta.numRegionRects; i++) {
                                    RECTANGLE_16 rr = b1->meta.regionRects[i];
                                    ConsoleRect cr = { i32_max(0, rr.left), i32_max(0, rr.top), i32_min((INT32)s->width, rr.right), i32_min((INT32)s->height, rr.bottom) };
                                    if (s->sourceHasAlpha && !s->hasAlphaPlane) surface_fill_cpu_alpha_opaque(s, cr.left, cr.top, cr.right, cr.bottom);
                                    surface_upload_cpu_rect(gfx, s, cr);
                                    surface_record_dirty(s, cr);
                                }
                            }
                        } else {
                            cpu_probe_restore(&probe);
                        }
                    }
                }
                break;
            }
            BOOL haveMain = (decMain > 0 && s->mainNv12.srvY && s->mainNv12.srvUV);
            BOOL haveAux = (decAux > 0 && s->auxNv12.srvY && s->auxNv12.srvUV);
            if (haveMain) {
                const RDPGFX_AVC420_BITMAP_STREAM* m = &bs->bitstream[0];
                ID3D11RenderTargetView* rtvs[3] = { s->rtvY444, s->rtvU444, s->rtvV444 };
                ID3D11ShaderResourceView* srvs[2] = { s->mainNv12.srvY, s->mainNv12.srvUV };
                UINT32 mw = u32_min(s->width, s->mainNv12.width);
                UINT32 mh = u32_min(s->height, s->mainNv12.height);
                if (m->meta.numRegionRects > 0) {
                    draw_shader_begin(gfx, gfx->psAvc444Luma, 3, rtvs, 2, srvs, s->width, s->height);
                    for (UINT32 i = 0; i < m->meta.numRegionRects; i++) {
                        RECTANGLE_16 rr = m->meta.regionRects[i];
                        ConsoleRect cr = { i32_max(0, rr.left), i32_max(0, rr.top), i32_min((INT32)mw, rr.right), i32_min((INT32)mh, rr.bottom) };
                        draw_shader_quad(gfx, cr, s->width, s->height, 0, 0);
                    }
                    draw_shader_end(gfx);
                }
            }
            if (haveAux) {
                const RDPGFX_AVC420_BITMAP_STREAM* a = (bs->LC == 0) ? &bs->bitstream[1] : &bs->bitstream[0];
                ID3D11RenderTargetView* rtvs[2] = { s->rtvU444, s->rtvV444 };
                ID3D11ShaderResourceView* srvs[2] = { s->auxNv12.srvY, s->auxNv12.srvUV };
                UINT32 aw = u32_min(s->width, s->auxNv12.width);
                UINT32 ah = u32_min(s->height, s->auxNv12.height);
                UINT32 alignedW = s->width + ((s->width % 32u != 0u) ? (32u - s->width % 32u) : 0u);
                if (alignedW > s->auxNv12.width) alignedW = s->auxNv12.width;
                if (isV2) {
                    if (a->meta.numRegionRects > 0) {
                        draw_shader_begin(gfx, gfx->psAvc444ChromaV2, 2, rtvs, 2, srvs, s->width, s->height);
                        for (UINT32 i = 0; i < a->meta.numRegionRects; i++) {
                            RECTANGLE_16 rr = a->meta.regionRects[i];
                            ConsoleRect cr = { i32_max(0, rr.left), i32_max(0, rr.top), i32_min((INT32)aw, rr.right), i32_min((INT32)ah, rr.bottom) };
                            draw_shader_quad(gfx, cr, s->width, s->height, alignedW, 0);
                        }
                        draw_shader_end(gfx);
                    }
                } else {
                    for (UINT32 i = 0; i < a->meta.numRegionRects; i++) {
                        RECTANGLE_16 rr = a->meta.regionRects[i];
                        ConsoleRect cr = { i32_max(0, rr.left), i32_max(0, rr.top), i32_min((INT32)aw, rr.right), i32_min((INT32)ah, rr.bottom) };
                        draw_shader_rect(gfx, gfx->psAvc444ChromaV1, 2, rtvs, 2, srvs, cr, s->width, s->height, alignedW, 0);
                        if (((cr.bottom - cr.top) & 15) != 0) {
                            draw_shader_rect(gfx, gfx->psAvc444ChromaV1, 1, &s->rtvU444, 2, srvs, cr, s->width, s->height, alignedW, 1);
                        }
                    }
                }
            }
            if (haveMain || haveAux) {
                ID3D11ShaderResourceView* yuvSrvs[3] = { s->srvY444, s->srvU444, s->srvV444 };
                draw_shader_begin(gfx, gfx->psAvc444ToBgra, 1, &s->rtvBGRA, 3, yuvSrvs, s->width, s->height);
                if (s->hasAlphaPlane) draw_shader_set_rgb_only(gfx, TRUE);
                const RDPGFX_AVC420_BITMAP_STREAM* m = haveMain ? &bs->bitstream[0] : NULL;
                if (m) {
                    for (UINT32 i = 0; i < m->meta.numRegionRects; i++) {
                        RECTANGLE_16 rr = m->meta.regionRects[i];
                        ConsoleRect cr = { i32_max(0, rr.left), i32_max(0, rr.top), i32_min((INT32)s->width, rr.right), i32_min((INT32)s->height, rr.bottom) };
                        if (cr.right > cr.left && cr.bottom > cr.top) {
                            draw_shader_quad(gfx, cr, s->width, s->height, 0, 0);
                            surface_mark_gpu_ahead(s, cr);
                            surface_record_dirty(s, cr);
                        }
                    }
                }
                if (haveAux) {
                    const RDPGFX_AVC420_BITMAP_STREAM* a = (bs->LC == 0) ? &bs->bitstream[1] : &bs->bitstream[0];
                    UINT32 compareBudget = 256u;
                    for (UINT32 i = 0; i < a->meta.numRegionRects; i++) {
                        RECTANGLE_16 rr = a->meta.regionRects[i];
                        ConsoleRect cr = { i32_max(0, rr.left), i32_max(0, rr.top), i32_min((INT32)s->width, rr.right), i32_min((INT32)s->height, rr.bottom) };
                        if (cr.right <= cr.left || cr.bottom <= cr.top) continue;
                        BOOL covered = FALSE;
                        if (m && compareBudget > 0u) {
                            for (UINT32 j = 0; j < m->meta.numRegionRects; j++) {
                                if (compareBudget-- == 0u) break;
                                RECTANGLE_16 mr = m->meta.regionRects[j];
                                if (mr.left <= cr.left && mr.top <= cr.top && mr.right >= cr.right && mr.bottom >= cr.bottom) {
                                    covered = TRUE;
                                    break;
                                }
                            }
                        }
                        if (!covered) {
                            draw_shader_quad(gfx, cr, s->width, s->height, 0, 0);
                            surface_mark_gpu_ahead(s, cr);
                            surface_record_dirty(s, cr);
                        }
                    }
                }
                draw_shader_end(gfx);
            }
            break;
        }
        case RDPGFX_CODECID_UNCOMPRESSED: {
            InterlockedOr(&gfx->seenCodecMask, 0x01L);
            if (!cmd->data || cmd->right <= cmd->left || cmd->bottom <= cmd->top) break;
            ConsoleRect cr = { i32_max(0, (INT32)cmd->left), i32_max(0, (INT32)cmd->top),
                               i32_min((INT32)s->width, (INT32)cmd->right), i32_min((INT32)s->height, (INT32)cmd->bottom) };
            if (cr.right <= cr.left || cr.bottom <= cr.top) break;
            UINT32 w = (UINT32)(cr.right - cr.left), h = (UINT32)(cr.bottom - cr.top);
            UINT64 srcStride = (UINT64)cmd->width * 4u;
            if ((cmd->format != PIXEL_FORMAT_BGRX32 && cmd->format != PIXEL_FORMAT_BGRA32) ||
                cmd->width < w || cmd->height < h || srcStride > UINT32_MAX ||
                (UINT64)cmd->length < (UINT64)h * srcStride) break;
            if (!surface_ensure_cpu_mirror(gfx, s, cr, FALSE)) break;
            (void)freerdp_image_copy_no_overlap(s->cpuMirror, s->pixelFormat, s->cpuStride,
                                                (UINT32)cr.left, (UINT32)cr.top, w, h,
                                                cmd->data, cmd->format, (UINT32)srcStride, 0, 0, NULL, FREERDP_FLIP_NONE);
            surface_upload_cpu_rect(gfx, s, cr);
            surface_record_dirty(s, cr);
            break;
        }
        case RDPGFX_CODECID_CLEARCODEC: {
            InterlockedOr(&gfx->seenCodecMask, 0x02L);
            if (!gfx_ensure_codec(gfx, FREERDP_CODEC_CLEARCODEC) || !gfx->codecs->clear || !cmd->data || cmd->right <= cmd->left || cmd->bottom <= cmd->top) break;
            ConsoleRect cr = { i32_max(0, (INT32)cmd->left), i32_max(0, (INT32)cmd->top),
                               i32_min((INT32)s->width, (INT32)cmd->right), i32_min((INT32)s->height, (INT32)cmd->bottom) };
            if (cr.right <= cr.left || cr.bottom <= cr.top) break;
            if (!surface_ensure_cpu_mirror(gfx, s, cr, FALSE)) break;
            if (clear_decompress(gfx->codecs->clear, cmd->data, cmd->length, cmd->width, cmd->height,
                                 s->cpuMirror, s->pixelFormat, s->cpuStride,
                                 (UINT32)cr.left, (UINT32)cr.top, s->width, s->height, NULL) >= 0) {
                surface_upload_cpu_rect(gfx, s, cr);
                surface_record_dirty(s, cr);
            }
            break;
        }
        case RDPGFX_CODECID_CAPROGRESSIVE:
        case RDPGFX_CODECID_CAPROGRESSIVE_V2: {
            InterlockedOr(&gfx->seenCodecMask, 0x04L);
            if (cmd->left >= s->width || cmd->top >= s->height) break;
            if (!gfx_ensure_codec(gfx, FREERDP_CODEC_PROGRESSIVE) || !gfx->codecs->progressive || !cmd->data) break;
            ConsoleRect fullR = { 0, 0, (INT32)s->width, (INT32)s->height };
            if (!surface_ensure_cpu_mirror(gfx, s, fullR, FALSE)) break;
            REGION16 invalid;
            region16_init(&invalid);
            if (progressive_decompress(gfx->codecs->progressive, cmd->data, cmd->length,
                                       s->cpuMirror, s->pixelFormat, s->cpuStride,
                                       cmd->left, cmd->top, &invalid, (UINT16)cmd->surfaceId,
                                       gfx->activeFrameId) >= 0) {
                surface_upload_region16(gfx, s, &invalid);
            }
            region16_uninit(&invalid);
            break;
        }
        case RDPGFX_CODECID_PLANAR: {
            InterlockedOr(&gfx->seenCodecMask, 0x08L);
            if (!gfx_ensure_codec(gfx, FREERDP_CODEC_PLANAR) || !gfx->codecs->planar || !cmd->data) break;
            ConsoleRect cr = { i32_max(0, (INT32)cmd->left), i32_max(0, (INT32)cmd->top),
                               i32_min((INT32)s->width, (INT32)cmd->right), i32_min((INT32)s->height, (INT32)cmd->bottom) };
            if (cr.right <= cr.left || cr.bottom <= cr.top) break;
            if (!surface_ensure_cpu_mirror(gfx, s, cr, FALSE)) break;
            if (freerdp_bitmap_decompress_planar(gfx->codecs->planar, cmd->data, cmd->length,
                                                 cmd->width, cmd->height, s->cpuMirror, s->pixelFormat,
                                                 s->cpuStride, (UINT32)cr.left, (UINT32)cr.top,
                                                 (UINT32)(cr.right - cr.left), (UINT32)(cr.bottom - cr.top), FALSE)) {
                surface_upload_cpu_rect(gfx, s, cr);
                surface_record_dirty(s, cr);
            }
            break;
        }
        case RDPGFX_CODECID_CAVIDEO: {
            InterlockedOr(&gfx->seenCodecMask, 0x10L);
            if (!gfx_ensure_codec(gfx, FREERDP_CODEC_REMOTEFX) || !gfx->codecs->rfx || !cmd->data) break;
            ConsoleRect cr = { i32_max(0, (INT32)cmd->left), i32_max(0, (INT32)cmd->top),
                               i32_min((INT32)s->width, (INT32)cmd->right), i32_min((INT32)s->height, (INT32)cmd->bottom) };
            if (cr.right <= cr.left || cr.bottom <= cr.top) break;
            if (!surface_ensure_cpu_mirror(gfx, s, cr, FALSE)) break;
            REGION16 invalid;
            region16_init(&invalid);
            if (rfx_process_message(gfx->codecs->rfx, cmd->data, cmd->length, cmd->left, cmd->top,
                                    s->cpuMirror, s->pixelFormat, s->cpuStride, s->height, &invalid)) {
                surface_upload_region16(gfx, s, &invalid);
            }
            region16_uninit(&invalid);
            break;
        }
        default:
            break;
    }

    LeaveCriticalSection(&gfx->lock);
    return CHANNEL_RC_OK;
}

static UINT gfx_DeleteEncodingContext(RdpgfxClientContext* context, const RDPGFX_DELETE_ENCODING_CONTEXT_PDU* pdu) {
    (void)context; (void)pdu;
    return CHANNEL_RC_OK;
}
static UINT gfx_CacheImportReply(RdpgfxClientContext* context, const RDPGFX_CACHE_IMPORT_REPLY_PDU* pdu) {
    (void)context; (void)pdu;
    return CHANNEL_RC_OK;
}
static UINT gfx_MapSurfaceToScaledOutput(RdpgfxClientContext* context, const RDPGFX_MAP_SURFACE_TO_SCALED_OUTPUT_PDU* pdu) {
    if (!pdu) return ERROR_INVALID_PARAMETER;
    RDPGFX_MAP_SURFACE_TO_OUTPUT_PDU simple = { pdu->surfaceId, 0, pdu->outputOriginX, pdu->outputOriginY };
    return gfx_MapSurfaceToOutput(context, &simple);
}
static UINT gfx_MapSurfaceToWindow(RdpgfxClientContext* context, const RDPGFX_MAP_SURFACE_TO_WINDOW_PDU* pdu) {
    ConsoleGfx* gfx = context ? (ConsoleGfx*)context->custom : NULL;
    if (!gfx || !pdu) return ERROR_INVALID_PARAMETER;
    GfxRailSnapshot railSnaps[1];
    GfxRailGpuNotify railNotifies[1];
    UINT32 railCount = 0;
    UINT32 gpuNotifyCount = 0;
    EnterCriticalSection(&gfx->lock);
    GfxSurface* s = gfx_find_surface(gfx, pdu->surfaceId);
    if (s) {
        /* Old and replacement surfaces may overlap during resize. Only the
         * latest binding may publish to a window, even before DeleteSurface. */
        for (UINT32 i = 0; i < gfx->surfaceCount; i++) {
            GfxSurface* old = gfx->surfaces[i];
            if (old && old != s && old->mappedWindowId == pdu->windowId)
                old->mappedWindowId = 0;
        }
        if (gfx->hasMappedSurface && gfx->mappedSurfaceId == s->surfaceId)
            gfx->hasMappedSurface = FALSE;
        s->mappedToOutput = FALSE;
        s->mappedWindowId = pdu->windowId;
        s->mappedWidth = pdu->mappedWidth;
        s->mappedHeight = pdu->mappedHeight;
        s->lastNotifiedGpuW = 0;
        s->lastNotifiedGpuH = 0;
        s->windowSurfaceDirty = TRUE;
        if (!gfx->inFrame && s->hasContent && gfx->c && gfx->c->railMode) {
            if (gfx->railGpuEnabled)
                gpuNotifyCount = publish_rail_gpu_locked(gfx, s, railNotifies, 1);
            else
                railCount = collect_rail_windows_locked(gfx, s, railSnaps, 1);
        }
    }
    LeaveCriticalSection(&gfx->lock);
    if (gpuNotifyCount > 0) emit_rail_gpu_notifies(gfx->c, railNotifies, gpuNotifyCount);
    if (railCount > 0) emit_rail_snapshots(gfx->c, railSnaps, railCount);
    return CHANNEL_RC_OK;
}
static UINT gfx_MapSurfaceToScaledWindow(RdpgfxClientContext* context, const RDPGFX_MAP_SURFACE_TO_SCALED_WINDOW_PDU* pdu) {
    if (!pdu) return ERROR_INVALID_PARAMETER;
    RDPGFX_MAP_SURFACE_TO_WINDOW_PDU simple = {
        .surfaceId = pdu->surfaceId,
        .windowId = pdu->windowId,
        .mappedWidth = pdu->mappedWidth,
        .mappedHeight = pdu->mappedHeight
    };
    return gfx_MapSurfaceToWindow(context, &simple);
}
static UINT gfx_UpdateSurfaces(RdpgfxClientContext* context) {
    (void)context;
    return CHANNEL_RC_OK;
}

/* ---- Public internal lifecycle & exports ---- */

/* Prefer the hardware GPU driving the primary desktop monitor (or any attached display)
 * instead of blindly taking DXGI adapter 0, which on multi-GPU hosts may be a headless
 * secondary/eGPU adapter and force cross-PCIe DWM copies on every frame. */
static IDXGIAdapter1* pick_display_hardware_adapter(void) {
    if (!g_apis.pCreateDXGIFactory1) return NULL;
    IDXGIFactory1* factory = NULL;
    if (FAILED(g_apis.pCreateDXGIFactory1(&kIID_IDXGIFactory1, (void**)&factory)) || !factory)
        return NULL;
    IDXGIAdapter1* best = NULL;
    int bestTier = 0;
    for (UINT i = 0; ; i++) {
        IDXGIAdapter1* adapter = NULL;
        if (FAILED(IDXGIFactory1_EnumAdapters1(factory, i, &adapter)) || !adapter)
            break;
        DXGI_ADAPTER_DESC1 desc;
        memset(&desc, 0, sizeof(desc));
        if (FAILED(IDXGIAdapter1_GetDesc1(adapter, &desc)) || (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0) {
            safe_release(adapter);
            continue;
        }
        int tier = 1;
        for (UINT j = 0; ; j++) {
            IDXGIOutput* output = NULL;
            if (FAILED(IDXGIAdapter1_EnumOutputs(adapter, j, &output)) || !output)
                break;
            DXGI_OUTPUT_DESC odesc;
            memset(&odesc, 0, sizeof(odesc));
            if (SUCCEEDED(IDXGIOutput_GetDesc(output, &odesc)) && odesc.AttachedToDesktop) {
                if (odesc.DesktopCoordinates.left <= 0 && odesc.DesktopCoordinates.right > 0 &&
                    odesc.DesktopCoordinates.top <= 0 && odesc.DesktopCoordinates.bottom > 0) {
                    tier = 3;
                } else if (tier < 2) {
                    tier = 2;
                }
            }
            safe_release(output);
            if (tier == 3) break;
        }
        if (tier > bestTier) {
            safe_release(best);
            best = adapter;
            bestTier = tier;
        } else {
            safe_release(adapter);
        }
        if (bestTier == 3) break;
    }
    safe_release(factory);
    return best;
}

BOOL console_gfx_init(ConsoleContext* c) {
    if (!c || !c->enhanced || InterlockedCompareExchange(&c->gfxForceDisable, 0, 0) != 0) return FALSE;
    InitOnceExecuteOnce(&g_apisOnce, load_apis_once, NULL, NULL);
    if (!g_apis.loaded) return FALSE;

    ConsoleGfx* gfx = calloc(1, sizeof(*gfx));
    if (!gfx) return FALSE;
    gfx->c = c;
    gfx->epoch = 1;
    gfx->latestSlot = -1;
    InitializeCriticalSection(&gfx->lock);
    InitializeCriticalSection(&gfx->poolLock);

    D3D_FEATURE_LEVEL levels[] = { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0, D3D_FEATURE_LEVEL_10_0 };
    D3D_FEATURE_LEVEL outFl;
    UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT;
    HRESULT hr = E_FAIL;
    IDXGIAdapter1* preferred = pick_display_hardware_adapter();
    if (preferred) {
        hr = g_apis.pD3D11CreateDevice((IDXGIAdapter*)preferred, D3D_DRIVER_TYPE_UNKNOWN, NULL, flags, levels, 3,
                                       D3D11_SDK_VERSION, &gfx->dev, &outFl, &gfx->ctx);
        if (FAILED(hr)) {
            flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
            hr = g_apis.pD3D11CreateDevice((IDXGIAdapter*)preferred, D3D_DRIVER_TYPE_UNKNOWN, NULL, flags, levels, 3,
                                           D3D11_SDK_VERSION, &gfx->dev, &outFl, &gfx->ctx);
        }
        safe_release(preferred);
    }
    if (FAILED(hr)) {
        flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT;
        hr = g_apis.pD3D11CreateDevice(NULL, D3D_DRIVER_TYPE_HARDWARE, NULL, flags, levels, 3,
                                       D3D11_SDK_VERSION, &gfx->dev, &outFl, &gfx->ctx);
    }
    if (FAILED(hr)) {
        flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
        hr = g_apis.pD3D11CreateDevice(NULL, D3D_DRIVER_TYPE_HARDWARE, NULL, flags, levels, 3,
                                       D3D11_SDK_VERSION, &gfx->dev, &outFl, &gfx->ctx);
    }
    if (FAILED(hr)) {
        hr = g_apis.pD3D11CreateDevice(NULL, D3D_DRIVER_TYPE_WARP, NULL, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                                       levels, 3, D3D11_SDK_VERSION, &gfx->dev, &outFl, &gfx->ctx);
    }
    if (FAILED(hr) || !gfx->dev || !gfx->ctx) {
        c->gfx = gfx;
        console_gfx_free(c);
        return FALSE;
    }

    ID3D10Multithread* mt = NULL;
    if (SUCCEEDED(ID3D11Device_QueryInterface(gfx->dev, &kIID_ID3D10Multithread, (void**)&mt)) && mt) {
        (void)mt->lpVtbl->SetMultithreadProtected(mt, TRUE);
        safe_release(mt);
    }

    IDXGIDevice* dxgiDev = NULL;
    if (SUCCEEDED(ID3D11Device_QueryInterface(gfx->dev, &kIID_IDXGIDevice, (void**)&dxgiDev)) && dxgiDev) {
        IDXGIAdapter* adapter = NULL;
        if (SUCCEEDED(IDXGIDevice_GetAdapter(dxgiDev, &adapter)) && adapter) {
            DXGI_ADAPTER_DESC desc;
            if (SUCCEEDED(IDXGIAdapter_GetDesc(adapter, &desc))) {
                gfx->adapterLuid = ((int64_t)desc.AdapterLuid.HighPart << 32) | (uint32_t)desc.AdapterLuid.LowPart;
            }
            safe_release(adapter);
        }
        safe_release(dxgiDev);
    }

    hr = ID3D11Device_CreateVertexShader(gfx->dev, k_dxbc_vs_quad, sizeof(k_dxbc_vs_quad), NULL, &gfx->vsQuad);
    hr |= ID3D11Device_CreatePixelShader(gfx->dev, k_dxbc_ps_solid_fill, sizeof(k_dxbc_ps_solid_fill), NULL, &gfx->psSolidFill);
    hr |= ID3D11Device_CreatePixelShader(gfx->dev, k_dxbc_ps_avc420, sizeof(k_dxbc_ps_avc420), NULL, &gfx->psAvc420);
    hr |= ID3D11Device_CreatePixelShader(gfx->dev, k_dxbc_ps_avc444_luma, sizeof(k_dxbc_ps_avc444_luma), NULL, &gfx->psAvc444Luma);
    hr |= ID3D11Device_CreatePixelShader(gfx->dev, k_dxbc_ps_avc444_chroma_v1, sizeof(k_dxbc_ps_avc444_chroma_v1), NULL, &gfx->psAvc444ChromaV1);
    hr |= ID3D11Device_CreatePixelShader(gfx->dev, k_dxbc_ps_avc444_chroma_v2, sizeof(k_dxbc_ps_avc444_chroma_v2), NULL, &gfx->psAvc444ChromaV2);
    hr |= ID3D11Device_CreatePixelShader(gfx->dev, k_dxbc_ps_avc444_to_bgra, sizeof(k_dxbc_ps_avc444_to_bgra), NULL, &gfx->psAvc444ToBgra);
    hr |= ID3D11Device_CreatePixelShader(gfx->dev, k_dxbc_ps_rail_premult, sizeof(k_dxbc_ps_rail_premult), NULL, &gfx->psRailPremult);
    hr |= ID3D11Device_CreatePixelShader(gfx->dev, k_dxbc_ps_rail_alpha, sizeof(k_dxbc_ps_rail_alpha), NULL, &gfx->psRailAlpha);
    hr |= ID3D11Device_CreatePixelShader(gfx->dev, k_dxbc_ps_rail_copy_rgb, sizeof(k_dxbc_ps_rail_copy_rgb), NULL, &gfx->psRailCopyRgb);

    D3D11_RASTERIZER_DESC rd;
    memset(&rd, 0, sizeof(rd));
    rd.FillMode = D3D11_FILL_SOLID;
    rd.CullMode = D3D11_CULL_NONE;
    rd.DepthClipEnable = TRUE;
    hr |= ID3D11Device_CreateRasterizerState(gfx->dev, &rd, &gfx->rsNone);

    D3D11_BLEND_DESC bd;
    memset(&bd, 0, sizeof(bd));
    bd.RenderTarget[0].BlendEnable = FALSE;
    bd.RenderTarget[0].RenderTargetWriteMask =
        D3D11_COLOR_WRITE_ENABLE_RED | D3D11_COLOR_WRITE_ENABLE_GREEN | D3D11_COLOR_WRITE_ENABLE_BLUE;
    hr |= ID3D11Device_CreateBlendState(gfx->dev, &bd, &gfx->bsRgbOnly);

    bd.RenderTarget[0].RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALPHA;
    hr |= ID3D11Device_CreateBlendState(gfx->dev, &bd, &gfx->bsAlphaOnly);

    D3D11_BUFFER_DESC cbd = { sizeof(GfxParamsCB), D3D11_USAGE_DEFAULT, D3D11_BIND_CONSTANT_BUFFER, 0, 0, 0 };
    hr |= ID3D11Device_CreateBuffer(gfx->dev, &cbd, NULL, &gfx->paramsCb);

    if (FAILED(hr)) {
        c->gfx = gfx;
        console_gfx_free(c);
        return FALSE;
    }

    if (g_apis.pMFStartup && g_apis.pMFCreateDXGIDeviceManager) {
        if (SUCCEEDED(g_apis.pMFStartup(MF_VERSION, MFSTARTUP_NOSOCKET))) {
            gfx->mfStarted = TRUE;
            if (SUCCEEDED(g_apis.pMFCreateDXGIDeviceManager(&gfx->resetToken, &gfx->dxgiMgr)) && gfx->dxgiMgr &&
                SUCCEEDED(IMFDXGIDeviceManager_ResetDevice(gfx->dxgiMgr, (IUnknown*)gfx->dev, gfx->resetToken))) {
                gfx->canDxgiMft = TRUE;
            }
        }
    }

    c->gfx = gfx;
    InterlockedExchange(&c->gfxD3D11, 1);
    return TRUE;
}

BOOL console_gfx_supports_hevc(ConsoleContext* c) {
    if (!c || !c->gfx) return FALSE;
    ConsoleGfx* gfx = c->gfx;
    if (!gfx->canDxgiMft || !gfx->dev || !g_apis.pMFTEnumEx) return FALSE;
    if (!device_supports_hevc_vld_main(gfx->dev)) return FALSE;
    if (!InitOnceExecuteOnce(&g_hevcMftProbeOnce, probe_hevc_mft_once, NULL, NULL)) return FALSE;
    return InterlockedCompareExchange(&g_hevcMftAvailable, 0, 0) != 0;
}

static UINT gfx_confirm_caps(RdpgfxClientContext* rdpgfx,const RDPGFX_CAPS_CONFIRM_PDU* pdu) {
    ConsoleGfx* gfx = rdpgfx->custom;
    return console_confirm_gfx_caps(gfx ? gfx->c : NULL,rdpgfx,pdu);
}

static UINT gfx_advertise_caps(RdpgfxClientContext* rdpgfx,const RDPGFX_CAPS_ADVERTISE_PDU* pdu) {
    ConsoleGfx* gfx = rdpgfx->custom;
    return console_advertise_gfx_caps(gfx ? gfx->c : NULL,rdpgfx,pdu);
}

BOOL console_gfx_connect(ConsoleContext* c, RdpgfxClientContext* rdpgfx) {
    if (!c || !c->gfx || !rdpgfx) return FALSE;
    ConsoleGfx* gfx = c->gfx;
    EnterCriticalSection(&gfx->lock);
    gfx->rdpgfx = rdpgfx;
    rdpgfx->custom = gfx;
    c->sendGfxCaps = rdpgfx->CapsAdvertise;
    rdpgfx->CapsAdvertise = gfx_advertise_caps;
    c->confirmGfxCaps = rdpgfx->CapsConfirm;
    rdpgfx->CapsConfirm = gfx_confirm_caps;
    rdpgfx->ResetGraphics = gfx_ResetGraphics;
    rdpgfx->StartFrame = gfx_StartFrame;
    rdpgfx->EndFrame = gfx_EndFrame;
    rdpgfx->SurfaceCommand = gfx_SurfaceCommand;
    rdpgfx->DeleteEncodingContext = gfx_DeleteEncodingContext;
    rdpgfx->CreateSurface = gfx_CreateSurface;
    rdpgfx->DeleteSurface = gfx_DeleteSurface;
    rdpgfx->SolidFill = gfx_SolidFill;
    rdpgfx->SurfaceToSurface = gfx_SurfaceToSurface;
    rdpgfx->SurfaceToCache = gfx_SurfaceToCache;
    rdpgfx->CacheToSurface = gfx_CacheToSurface;
    rdpgfx->EvictCacheEntry = gfx_EvictCacheEntry;
    rdpgfx->CacheImportReply = gfx_CacheImportReply;
    rdpgfx->MapSurfaceToOutput = gfx_MapSurfaceToOutput;
    rdpgfx->MapSurfaceToScaledOutput = gfx_MapSurfaceToScaledOutput;
    rdpgfx->MapSurfaceToWindow = gfx_MapSurfaceToWindow;
    rdpgfx->MapSurfaceToScaledWindow = gfx_MapSurfaceToScaledWindow;
    rdpgfx->UpdateSurfaces = gfx_UpdateSurfaces;
    LeaveCriticalSection(&gfx->lock);
    return TRUE;
}

void console_gfx_disconnect(ConsoleContext* c, RdpgfxClientContext* rdpgfx) {
    if (!c || !c->gfx) return;
    ConsoleGfx* gfx = c->gfx;
    EnterCriticalSection(&gfx->lock);
    if (rdpgfx && rdpgfx->custom == gfx) {
        rdpgfx->CapsAdvertise = c->sendGfxCaps;
        rdpgfx->CapsConfirm = c->confirmGfxCaps;
        rdpgfx->custom = NULL;
    }
    if (gfx->rdpgfx == rdpgfx) gfx->rdpgfx = NULL;
    LeaveCriticalSection(&gfx->lock);
}

void console_gfx_free(ConsoleContext* c) {
    if (!c || !c->gfx) return;
    ConsoleGfx* gfx = c->gfx;
    c->gfx = NULL;
    InterlockedExchange(&c->gfxD3D11, 0);

    EnterCriticalSection(&gfx->lock);
    rail_release_all_targets_locked(gfx);
    safe_release(gfx->dcompDev);
    safe_release(gfx->dxgiFactory2);
    EnterCriticalSection(&gfx->poolLock);
    gfx->gpuReadyForTake = FALSE;
    pool_release_slots(gfx->pool);
    LeaveCriticalSection(&gfx->poolLock);
    for (UINT32 i = 0; i < gfx->surfaceCount; i++) surface_free(gfx->surfaces[i]);
    free(gfx->surfaces);
    for (UINT32 i = 0; i < gfx->cacheCap; i++) safe_release(gfx->cache[i].tex);
    free(gfx->cache);
    safe_release(gfx->stagingTex);
    safe_release(gfx->probeTex);
    safe_release(gfx->railProbeTex);
    safe_release(gfx->alphaSrv);
    safe_release(gfx->alphaTex);
    safe_release(gfx->uploadSrv);
    safe_release(gfx->uploadTex);
    safe_release(gfx->paramsCb);
    safe_release(gfx->bsAlphaOnly);
    safe_release(gfx->bsRgbOnly);
    safe_release(gfx->rsNone);
    safe_release(gfx->psRailCopyRgb);
    safe_release(gfx->psRailAlpha);
    safe_release(gfx->psRailPremult);
    safe_release(gfx->psAvc444ToBgra);
    safe_release(gfx->psAvc444ChromaV2);
    safe_release(gfx->psAvc444ChromaV1);
    safe_release(gfx->psAvc444Luma);
    safe_release(gfx->psAvc420);
    safe_release(gfx->psSolidFill);
    safe_release(gfx->vsQuad);
    if (gfx->codecs) freerdp_client_codecs_free(gfx->codecs);
    safe_release(gfx->dxgiMgr);
    if (gfx->mfStarted && g_apis.pMFShutdown) (void)g_apis.pMFShutdown();
    if (gfx->ctx) {
        ID3D11DeviceContext_ClearState(gfx->ctx);
        ID3D11DeviceContext_Flush(gfx->ctx);
    }
    safe_release(gfx->ctx);
    safe_release(gfx->dev);
    LeaveCriticalSection(&gfx->lock);
    DeleteCriticalSection(&gfx->poolLock);
    DeleteCriticalSection(&gfx->lock);
    free(gfx);
}

BOOL console_gfx_sync_cpu_if_needed(ConsoleContext* c) {
    if (!c || !c->gfx) return FALSE;
    ConsoleGfx* gfx = c->gfx;
    EnterCriticalSection(&gfx->lock);
    EnterCriticalSection(&gfx->poolLock);
    UINT64 sequence = gfx->gpuSeq;
    LeaveCriticalSection(&gfx->poolLock);
    if (!gfx->hasMappedSurface || gfx->syncedCpuSeq == sequence) {
        LeaveCriticalSection(&gfx->lock);
        return FALSE;
    }
    GfxSurface* s = gfx_find_surface(gfx, gfx->mappedSurfaceId);
    if (!s || !s->hasContent) {
        LeaveCriticalSection(&gfx->lock);
        return FALSE;
    }
    ConsoleRect fullR = { 0, 0, (INT32)s->width, (INT32)s->height };
    BOOL ok = surface_ensure_cpu_mirror(gfx, s, fullR, TRUE) &&
              surface_readback_rect_to_cpu(gfx, s, fullR, s->cpuMirror, s->cpuStride);
    if (!ok) {
        LeaveCriticalSection(&gfx->lock);
        return FALSE;
    }
    s->gpuAheadValid = FALSE;
    gfx->syncedCpuSeq = sequence;
    BOOL captured = console_frame(c, s->cpuMirror, s->width, s->height, s->cpuStride, FALSE);
    LeaveCriticalSection(&gfx->lock);

    if (captured) {
        (void)console_frame_promote_front(c);
        return TRUE;
    }
    return FALSE;
}

int EXHV_CALL exhv_is_gfx_d3d11(void* connection) {
    ConsoleContext* c = connection;
    return (c && InterlockedCompareExchange(&c->gfxD3D11, 0, 0) != 0) ? 1 : 0;
}

uint32_t EXHV_CALL exhv_gfx_codec_mask(void* connection) {
    ConsoleContext* c = connection;
    if (!c || !c->gfx) return 0u;
    return (uint32_t)InterlockedCompareExchange(&c->gfx->seenCodecMask, 0, 0);
}

int EXHV_CALL exhv_gpu_open(void* connection, exhv_gpu_callback callback, void* user) {
    ConsoleContext* c = connection;
    if (!c || !c->gfx) return 0;
    ConsoleGfx* gfx = c->gfx;
    BOOL notifyNow = FALSE;
    EnterCriticalSection(&gfx->lock);
    EnterCriticalSection(&gfx->poolLock);
    gfx->gpuOpenCount++;
    gfx->cpuForced = FALSE;
    gfx->gpuCallback = callback;
    gfx->gpuCallbackUser = user;
    LeaveCriticalSection(&gfx->poolLock);
    if (gfx->hasMappedSurface) {
        exhv_gpu_callback dummyCb = NULL;
        void* dummyUser = NULL;
        publish_output_locked(gfx, &dummyCb, &dummyUser);
        EnterCriticalSection(&gfx->poolLock);
        notifyNow = gfx->gpuReadyForTake && (callback != NULL);
        LeaveCriticalSection(&gfx->poolLock);
    }
    LeaveCriticalSection(&gfx->lock);
    if (notifyNow) callback(user);
    return 1;
}

void EXHV_CALL exhv_gpu_close(void* connection) {
    ConsoleContext* c = connection;
    if (!c || !c->gfx) return;
    ConsoleGfx* gfx = c->gfx;
    EnterCriticalSection(&gfx->lock);
    EnterCriticalSection(&gfx->poolLock);
    if (gfx->gpuOpenCount > 0) gfx->gpuOpenCount--;
    BOOL closedAll = (gfx->gpuOpenCount == 0);
    if (closedAll) {
        gfx->gpuReadyForTake = FALSE;
        gfx->gpuCallback = NULL;
        gfx->gpuCallbackUser = NULL;
    }
    LeaveCriticalSection(&gfx->poolLock);
    if (closedAll && gfx->hasMappedSurface) {
        GfxSurface* s = gfx_find_surface(gfx, gfx->mappedSurfaceId);
        if (s) {
            s->frameDirtyFull = TRUE;
            if (s->hasContent) {
                ConsoleRect fullR = { 0, 0, (INT32)s->width, (INT32)s->height };
                surface_mark_gpu_ahead(s, fullR);
            }
        }
    }
    LeaveCriticalSection(&gfx->lock);
}

int EXHV_CALL exhv_gpu_take_latest(void* connection, uint32_t version, uint32_t size, exhv_gpu_frame* descriptor) {
    ConsoleContext* c = connection;
    if (!c || !c->gfx || !descriptor || version != EXHV_GPU_FRAME_VERSION || size < sizeof(*descriptor)) return 0;
    ConsoleGfx* gfx = c->gfx;
    memset(descriptor, 0, sizeof(*descriptor));
    EnterCriticalSection(&gfx->poolLock);
    if (!gfx->gpuOpenCount || gfx->cpuForced || !gfx->gpuReadyForTake || gfx->latestSlot < 0 ||
        gfx->latestSlot >= (INT32)GFX_GPU_POOL_SLOTS) {
        LeaveCriticalSection(&gfx->poolLock);
        return 0;
    }
    GfxPoolSlot* slot = &gfx->pool[gfx->latestSlot];
    if (!slot->sharedHandle) {
        LeaveCriticalSection(&gfx->poolLock);
        return 0;
    }
    HANDLE dup = NULL;
    if (!DuplicateHandle(GetCurrentProcess(), slot->sharedHandle, GetCurrentProcess(), &dup, 0, FALSE, DUPLICATE_SAME_ACCESS)) {
        LeaveCriticalSection(&gfx->poolLock);
        return 0;
    }
    slot->handedOut = TRUE;
    gfx->gpuReadyForTake = FALSE;
    *descriptor = (exhv_gpu_frame){
        .size = sizeof(exhv_gpu_frame),
        .slot = (uint32_t)gfx->latestSlot,
        .adapterLuid = gfx->adapterLuid,
        .epoch = gfx->epoch,
        .sequence = gfx->gpuSeq,
        .width = gfx->poolW,
        .height = gfx->poolH,
        .flags = 0u,
        .reserved = 0u,
        .readKey = slot->readKey,
        .returnKey = slot->returnKey,
        .textureHandle = dup
    };
    LeaveCriticalSection(&gfx->poolLock);
    return 1;
}

uint64_t EXHV_CALL exhv_gpu_request_cpu(void* connection) {
    ConsoleContext* c = connection;
    if (!c || !c->gfx) return 0;
    ConsoleGfx* gfx = c->gfx;
    uint64_t retEpoch = 0;
    EnterCriticalSection(&gfx->lock);
    EnterCriticalSection(&gfx->poolLock);
    gfx->cpuForced = TRUE;
    gfx->gpuReadyForTake = FALSE;
    gfx->epoch++;
    retEpoch = gfx->epoch;
    UINT64 sequence = gfx->gpuSeq;
    LeaveCriticalSection(&gfx->poolLock);
    if (gfx->hasMappedSurface) {
        GfxSurface* s = gfx_find_surface(gfx, gfx->mappedSurfaceId);
        if (s && s->hasContent) {
            ConsoleRect fullR = { 0, 0, (INT32)s->width, (INT32)s->height };
            if (surface_ensure_cpu_mirror(gfx, s, fullR, TRUE) &&
                surface_readback_rect_to_cpu(gfx, s, fullR, s->cpuMirror, s->cpuStride)) {
                s->gpuAheadValid = FALSE;
                s->frameDirtyCount = 0;
                s->frameDirtyFull = FALSE;
                gfx->syncedCpuSeq = sequence;
                (void)console_frame(c, s->cpuMirror, s->width, s->height, s->cpuStride, FALSE);
            }
        }
    }
    LeaveCriticalSection(&gfx->lock);
    return retEpoch;
}

int EXHV_CALL exhv_rail_enable_gpu(void* connection, uint32_t enable) {
    ConsoleContext* c = connection;
    if (!c || !c->gfx || !c->railMode) return 0;
    ConsoleGfx* gfx = c->gfx;
    int ok = 0;
    EnterCriticalSection(&gfx->lock);
    if (enable) {
        if (rail_ensure_dcomp_locked(gfx)) {
            gfx->railGpuEnabled = TRUE;
            ok = 1;
        }
    } else {
        rail_release_all_targets_locked(gfx);
        gfx->railGpuEnabled = FALSE;
        ok = 1;
    }
    LeaveCriticalSection(&gfx->lock);
    return ok;
}

int EXHV_CALL exhv_rail_attach_hwnd(void* connection, uint32_t windowId, void* hwndPtr) {
    ConsoleContext* c = connection;
    if (!c || !c->gfx || !c->railMode || !windowId) return 0;
    ConsoleGfx* gfx = c->gfx;
    HWND hwnd = (HWND)hwndPtr;
    int ok = 0;
    EnterCriticalSection(&gfx->lock);
    if (!hwnd) {
        for (UINT32 i = 0; i < gfx->railTargetCount; i++) {
            if (gfx->railTargets[i].windowId == windowId) {
                rail_target_free(&gfx->railTargets[i]);
                gfx->railTargets[i] = gfx->railTargets[--gfx->railTargetCount];
                memset(&gfx->railTargets[gfx->railTargetCount], 0, sizeof(GfxRailTarget));
                if (gfx->dcompDev) (void)dcomp_Commit(gfx->dcompDev);
                break;
            }
        }
        ok = 1;
        LeaveCriticalSection(&gfx->lock);
        return ok;
    }

    if (!gfx->railGpuEnabled || !rail_ensure_dcomp_locked(gfx)) {
        LeaveCriticalSection(&gfx->lock);
        return 0;
    }

    GfxRailTarget* t = rail_find_target_locked(gfx, windowId);
    if (t && t->hwnd != hwnd) {
        rail_target_free(t);
        t->windowId = 0;
        t = NULL;
        for (UINT32 i = 0; i < gfx->railTargetCount; i++) {
            if (gfx->railTargets[i].windowId == 0) {
                gfx->railTargets[i] = gfx->railTargets[--gfx->railTargetCount];
                memset(&gfx->railTargets[gfx->railTargetCount], 0, sizeof(GfxRailTarget));
                break;
            }
        }
    }
    if (!t) {
        if (gfx->railTargetCount >= GFX_MAX_SURFACES) {
            LeaveCriticalSection(&gfx->lock);
            return 0;
        }
        GfxRailTarget created;
        memset(&created, 0, sizeof(created));
        created.windowId = windowId;
        created.hwnd = hwnd;
        created.needCommit = TRUE;
        if (FAILED(dcomp_CreateTargetForHwnd(gfx->dcompDev, hwnd, TRUE, &created.dcompTarget)) || !created.dcompTarget ||
            FAILED(dcomp_CreateVisual(gfx->dcompDev, &created.dcompVisual)) || !created.dcompVisual ||
            FAILED(dcomp_Target_SetRoot(created.dcompTarget, created.dcompVisual))) {
            rail_target_free(&created);
            LeaveCriticalSection(&gfx->lock);
            return 0;
        }
        gfx->railTargets[gfx->railTargetCount] = created;
        t = &gfx->railTargets[gfx->railTargetCount++];
    }

    /* Immediately present the latest decoded surface onto the SwapChain before HWND becomes visible. */
    GfxSurface* s = rail_find_mapped_surface_locked(gfx, windowId);
    if (s) {
        UINT32 w = s->mappedWidth ? u32_min(s->width, s->mappedWidth) : s->width;
        UINT32 h = s->mappedHeight ? u32_min(s->height, s->mappedHeight) : s->height;
        ok = rail_target_present_locked(gfx, t, s, w, h) ? 1 : 0;
        if (ok) {
            t->hasPresentedFrame = TRUE;
            t->restoreDeferred = FALSE;
        }
    } else {
        ok = 1;
    }
    LeaveCriticalSection(&gfx->lock);
    return ok;
}

void console_gfx_rail_window_show(ConsoleContext* c, UINT32 windowId, UINT32 showState) {
    if (!c || !c->gfx || !c->railMode || !windowId) return;
    ConsoleGfx* gfx = c->gfx;
    EnterCriticalSection(&gfx->lock);
    GfxRailTarget* t = rail_find_target_locked(gfx, windowId);
    if (t && t->hasPresentedFrame) {
        if (showState == 2u || showState == 0u) {
            if (!t->guestMinimized) {
                GfxSurface* s = rail_find_mapped_surface_locked(gfx, windowId);
                if (s) {
                    UINT32 w = s->mappedWidth ? u32_min(s->width, s->mappedWidth) : s->width;
                    UINT32 h = s->mappedHeight ? u32_min(s->height, s->mappedHeight) : s->height;
                    (void)rail_probe_surface_signature(gfx, s, w, h, &t->preMinSig);
                } else {
                    memset(&t->preMinSig, 0, sizeof(t->preMinSig));
                }
                t->guestMinimized = TRUE;
                t->restoreGateActive = FALSE;
                t->restoreDeferred = FALSE;
                t->restoreGatedCount = 0;
                t->fullFramesRemaining = 3u;
            }
        } else if (t->guestMinimized) {
            t->guestMinimized = FALSE;
            t->restoreGateActive = t->preMinSig.valid;
            t->restoreGateStartMs = GetTickCount64();
            t->restoreGatedCount = 0;
            t->fullFramesRemaining = 3u;
        }
    }
    LeaveCriticalSection(&gfx->lock);
}

int EXHV_CALL exhv_rail_flush_window(void* connection, uint32_t windowId, uint32_t forceOpen) {
    ConsoleContext* c = connection;
    if (!c || !c->gfx || !c->railMode || !windowId) return 0;
    ConsoleGfx* gfx = c->gfx;
    int result = 0;
    EnterCriticalSection(&gfx->lock);
    GfxRailTarget* t = rail_find_target_locked(gfx, windowId);
    if (t && !t->guestMinimized && !rail_hwnd_is_iconic(t->hwnd)) {
        UINT32 gated = t->restoreGatedCount > 0xFFu ? 0xFFu : t->restoreGatedCount;
        GfxSurface* s = rail_find_mapped_surface_locked(gfx, windowId);
        UINT32 w = s ? (s->mappedWidth ? u32_min(s->width, s->mappedWidth) : s->width) : 0u;
        UINT32 h = s ? (s->mappedHeight ? u32_min(s->height, s->mappedHeight) : s->height) : 0u;
        if (t->restoreGateActive) {
            if (forceOpen) {
                UINT64 elapsed = GetTickCount64() - t->restoreGateStartMs;
                if (elapsed < 380u) {
                    result = (int)(2u | (gated << 4));
                } else {
                    t->restoreGateActive = FALSE;
                    t->fullFramesRemaining = 3u;
                    if (t->restoreDeferred && s && w && h && rail_target_present_locked(gfx, t, s, w, h)) {
                        t->hasPresentedFrame = TRUE;
                        t->restoreDeferred = FALSE;
                        result = (int)(3u | (gated << 4));
                    } else {
                        t->restoreDeferred = FALSE;
                        result = (int)(gated << 4);
                    }
                }
            } else if (!t->restoreDeferred || !s || !w || !h) {
                result = (int)(2u | (gated << 4));
            } else if (rail_frame_is_transitional_restore(gfx, t, s, w, h)) {
                t->restoreGatedCount++;
                gated = t->restoreGatedCount > 0xFFu ? 0xFFu : t->restoreGatedCount;
                result = (int)(2u | (gated << 4));
            } else {
                t->restoreGateActive = FALSE;
                t->fullFramesRemaining = 3u;
                if (rail_target_present_locked(gfx, t, s, w, h)) {
                    t->hasPresentedFrame = TRUE;
                    t->restoreDeferred = FALSE;
                    result = (int)(1u | (gated << 4));
                }
            }
        } else if (t->restoreDeferred && s && w && h) {
            t->hostWasIconic = FALSE;
            t->fullFramesRemaining = 3u;
            if (rail_target_present_locked(gfx, t, s, w, h)) {
                t->hasPresentedFrame = TRUE;
                t->restoreDeferred = FALSE;
                result = (int)(1u | (gated << 4));
            }
        } else {
            result = (int)(gated << 4);
        }
    }
    LeaveCriticalSection(&gfx->lock);
    return result;
}

/* ---- Offline Selftest ---- */

_Static_assert(sizeof(exhv_gpu_frame) == 72 && offsetof(exhv_gpu_frame, textureHandle) == 64, "GPU frame descriptor ABI");

static void EXHV_CALL selftest_gpu_cb(void* user) {
    InterlockedIncrement((volatile LONG*)user);
}
static void EXHV_CALL selftest_cpu_cb(UINT32 kind, const BYTE* data, UINT32 length, UINT32 a, UINT32 b, void* user) {
    (void)kind; (void)data; (void)length; (void)a; (void)b; (void)user;
}

typedef struct {
    UINT32 count, windowId, dims, length;
    UINT32 gpuNotifyCount, gpuWindowId, gpuDims;
    BYTE pixels[64 * 64 * 4];
} RailFrameCheck;

static void EXHV_CALL check_rail_frame(UINT32 kind, const BYTE* data, UINT32 length, UINT32 a, UINT32 b, void* user) {
    RailFrameCheck* check = user;
    if (kind == 27) {
        check->gpuNotifyCount++;
        check->gpuWindowId = a;
        check->gpuDims = b;
        return;
    }
    if (kind != 22) return;
    check->count++;
    check->windowId = a;
    check->dims = b;
    check->length = length;
    if (length <= sizeof(check->pixels)) memcpy(check->pixels, data, length);
}

/* Exercise the real window mapping and readback callbacks without connecting to a guest. */
static int check_rail_mapping(RdpgfxClientContext* ctx, RailFrameCheck* check) {
    RDPGFX_CREATE_SURFACE_PDU cs = { .surfaceId = 1, .width = 8, .height = 4, .pixelFormat = GFX_PIXEL_FORMAT_ARGB_8888 };
    RDPGFX_MAP_SURFACE_TO_WINDOW_PDU map = { .surfaceId = 1, .windowId = 42, .mappedWidth = 4, .mappedHeight = 3 };
    RDPGFX_START_FRAME_PDU start = { .frameId = 1 };
    RDPGFX_END_FRAME_PDU end = { .frameId = 1 };
    RECTANGLE_16 rect = { 0, 0, 4, 3 };
    RDPGFX_SOLID_FILL_PDU fill = { .surfaceId = 1, .fillPixel = { .B = 0x31, .XA = 0xFF }, .fillRectCount = 1, .fillRects = &rect };
    if (ctx->CreateSurface(ctx, &cs) || ctx->MapSurfaceToWindow(ctx, &map) ||
        ctx->StartFrame(ctx, &start) || ctx->EndFrame(ctx, &end) || check->count) return 951;

    /* A new surface replaces the same window before the old surface is deleted. */
    cs.surfaceId = map.surfaceId = 2;
    if (ctx->CreateSurface(ctx, &cs) || ctx->StartFrame(ctx, &start) || ctx->SolidFill(ctx, &fill)) return 952;
    fill.surfaceId = 2;
    fill.fillPixel.B = 0x72;
    if (ctx->SolidFill(ctx, &fill) || ctx->MapSurfaceToWindow(ctx, &map) || check->count) return 953;
    BYTE runs[] = { 0x4c, 0x41, 1, 0, 0, 2, 0xff, 6 };
    RDPGFX_SURFACE_COMMAND alpha = { .surfaceId = 2, .codecId = RDPGFX_CODECID_ALPHA,
        .width = 4, .height = 2, .right = 4, .bottom = 2, .data = runs, .length = sizeof(runs) };
    if (ctx->SurfaceCommand(ctx, &alpha) || ctx->EndFrame(ctx, &end) || check->count != 1 ||
        check->windowId != 42 || check->dims != (4u | (3u << 16)) ||
        check->pixels[3] != 0 || check->pixels[7] != 0 || check->pixels[8] != 0x72 ||
        check->pixels[31] != 0xff || check->pixels[44] != 0x72) return 954;

    /* An update on the retired mapping must not overwrite the current window. */
    fill.surfaceId = 1;
    if (ctx->StartFrame(ctx, &start) || ctx->SolidFill(ctx, &fill) || ctx->EndFrame(ctx, &end) ||
        check->count != 1) return 955;
    BYTE raw[] = { 0x4c, 0x41, 0, 0, 0x90, 0xff };
    alpha.left = 1; alpha.top = 2; alpha.width = 2; alpha.height = 1;
    alpha.right = 3; alpha.bottom = 3; alpha.data = raw; alpha.length = sizeof(raw);
    if (ctx->StartFrame(ctx, &start) || ctx->SurfaceCommand(ctx, &alpha) || ctx->EndFrame(ctx, &end) ||
        check->count != 2 || check->pixels[39] != 0x90 || check->pixels[36] != 0x72 ||
        check->pixels[3] != 0 || check->pixels[47] != 0xff) return 956;
    /* The server may create an XRGB window and send its alpha plane separately.
     * Both transparent padding and opaque black text have zero RGB. */
    cs.surfaceId = map.surfaceId = fill.surfaceId = 3;
    cs.pixelFormat = GFX_PIXEL_FORMAT_XRGB_8888;
    map.windowId = 43;
    fill.fillPixel.B = 0;
    fill.fillPixel.XA = 0xff;
    BYTE mask[] = { 0x4c, 0x41, 1, 0, 0, 5, 0xff, 1, 0x60, 1, 0, 5 };
    alpha.surfaceId = 3; alpha.left = 0; alpha.top = 0;
    alpha.width = alpha.right = 4; alpha.height = alpha.bottom = 3;
    alpha.data = mask; alpha.length = sizeof(mask);
    if (ctx->CreateSurface(ctx, &cs) || ctx->MapSurfaceToWindow(ctx, &map) ||
        ctx->StartFrame(ctx, &start) || ctx->SolidFill(ctx, &fill) ||
        ctx->SurfaceCommand(ctx, &alpha) || ctx->EndFrame(ctx, &end) ||
        check->count != 3 || check->windowId != 43 || check->pixels[3] != 0 ||
        check->pixels[23] != 0xff || check->pixels[27] != 0x60 || check->pixels[47] != 0) return 957;
    return 0;
}

static int selftest_rail_mapping(void) {
    RailFrameCheck check = { 0 };
    ConsoleContext* c = exhv_create_rail("12345678-1234-1234-1234-123456789abc", EXHV_SESSION_ENHANCED,
        800, 600, 100, 2000, NULL, NULL, NULL, "explorer.exe", NULL, check_rail_frame, &check);
    if (!c) return 950;
    RdpgfxClientContext ctx = { 0 };
    int result = 950;
    if (console_gfx_connect(c, &ctx)) {
        result = check_rail_mapping(&ctx, &check);
        console_gfx_disconnect(c, &ctx);
    }
    exhv_destroy(c);
    return result;
}

int console_gfx_selftest(void) {
    ConsoleContext* c = exhv_create("12345678-1234-1234-1234-123456789abc", EXHV_SESSION_ENHANCED,
                                    350, 220, 100, 2000, selftest_cpu_cb, NULL);
    if (!c) return 901;
    if (!exhv_is_gfx_d3d11(c)) { exhv_destroy(c); return 902; }
    if (freerdp_settings_get_bool(c->common.context.settings, FreeRDP_SoftwareGdi)) {
        exhv_destroy(c);
        return 903;
    }

    RdpgfxClientContext rdpgfxBuf;
    memset(&rdpgfxBuf, 0, sizeof(rdpgfxBuf));
    RdpgfxClientContext* rdpgfx = &rdpgfxBuf;
    if (!console_gfx_connect(c, rdpgfx)) { exhv_destroy(c); return 905; }

    volatile LONG cbCount = 0;
    if (!exhv_gpu_open(c, selftest_gpu_cb, (void*)&cbCount)) {
        console_gfx_disconnect(c, rdpgfx);
        exhv_destroy(c);
        return 906;
    }

    RDPGFX_RESET_GRAPHICS_PDU rg = { .width = 350, .height = 220 };
    if (rdpgfx->ResetGraphics(rdpgfx, &rg)) { exhv_gpu_close(c); console_gfx_disconnect(c, rdpgfx); exhv_destroy(c); return 907; }

    RDPGFX_CREATE_SURFACE_PDU cs = { .surfaceId = 0, .width = 350, .height = 220, .pixelFormat = GFX_PIXEL_FORMAT_XRGB_8888 };
    if (rdpgfx->CreateSurface(rdpgfx, &cs)) { exhv_gpu_close(c); console_gfx_disconnect(c, rdpgfx); exhv_destroy(c); return 908; }

    RDPGFX_MAP_SURFACE_TO_OUTPUT_PDU mo = { .surfaceId = 0, .outputOriginX = 0, .outputOriginY = 0 };
    if (rdpgfx->MapSurfaceToOutput(rdpgfx, &mo)) { exhv_gpu_close(c); console_gfx_disconnect(c, rdpgfx); exhv_destroy(c); return 909; }

    RDPGFX_START_FRAME_PDU sf = { .timestamp = 1, .frameId = 1 };
    RDPGFX_END_FRAME_PDU ef = { .frameId = 1 };
    RECTANGLE_16 fillR = { 10, 12, 80, 60 };
    RECTANGLE_16 fillInner = { 20, 20, 40, 40 };
    RDPGFX_SOLID_FILL_PDU sfPdu = { .surfaceId = 0, .fillPixel = { .B = 0x33, .G = 0x22, .R = 0x11, .XA = 0xFF }, .fillRectCount = 1, .fillRects = &fillR };
    RDPGFX_SOLID_FILL_PDU sfPdu2 = { .surfaceId = 0, .fillPixel = { .B = 0x66, .G = 0x55, .R = 0x44, .XA = 0xFF }, .fillRectCount = 1, .fillRects = &fillInner };
    rdpgfx->StartFrame(rdpgfx, &sf);
    rdpgfx->SolidFill(rdpgfx, &sfPdu);
    rdpgfx->SolidFill(rdpgfx, &sfPdu2);

    /* Overlapping self copy ({10..40, 12..40} -> {20, 22}, putting inner (25,25)=445566 at (35,35)) */
    RDPGFX_POINT16 dstPt[2] = { { 20, 22 }, { 200, 20 } };
    RECTANGLE_16 copyR = { 10, 12, 40, 40 };
    RDPGFX_SURFACE_TO_SURFACE_PDU sts = { .surfaceIdSrc = 0, .surfaceIdDest = 0, .rectSrc = copyR, .destPtsCount = 2, .destPts = dstPt };
    rdpgfx->SurfaceToSurface(rdpgfx, &sts);

    /* Cache round-trip to (120, 100) */
    RECTANGLE_16 cSrc = { 10, 12, 30, 32 };
    RDPGFX_SURFACE_TO_CACHE_PDU stc = { .surfaceId = 0, .cacheKey = 0xCAFEBABEULL, .cacheSlot = 7, .rectSrc = cSrc };
    RDPGFX_POINT16 cDst = { 120, 100 };
    RDPGFX_CACHE_TO_SURFACE_PDU cts = { .cacheSlot = 7, .surfaceId = 0, .destPtsCount = 1, .destPts = &cDst };
    rdpgfx->SurfaceToCache(rdpgfx, &stc);
    rdpgfx->CacheToSurface(rdpgfx, &cts);
    rdpgfx->EndFrame(rdpgfx, &ef);

    if (InterlockedCompareExchange(&cbCount, 0, 0) < 1) {
        exhv_gpu_close(c); console_gfx_disconnect(c, rdpgfx); exhv_destroy(c); return 910;
    }

    exhv_gpu_frame gf;
    if (!exhv_gpu_take_latest(c, EXHV_GPU_FRAME_VERSION, sizeof(gf), &gf) || !gf.textureHandle || gf.width != 350 || gf.height != 220) {
        if (gf.textureHandle) CloseHandle(gf.textureHandle);
        exhv_gpu_close(c); console_gfx_disconnect(c, rdpgfx); exhv_destroy(c); return 911;
    }

    /* Cross-device verification using ID3D11Device1::OpenSharedResource1 + IDXGIKeyedMutex */
    ID3D11Device* cdev = NULL; ID3D11DeviceContext* cctx = NULL; D3D_FEATURE_LEVEL cfl;
    D3D_DRIVER_TYPE dt = D3D_DRIVER_TYPE_HARDWARE;
    if (FAILED(g_apis.pD3D11CreateDevice(NULL, dt, NULL, D3D11_CREATE_DEVICE_BGRA_SUPPORT, NULL, 0, D3D11_SDK_VERSION, &cdev, &cfl, &cctx))) {
        (void)g_apis.pD3D11CreateDevice(NULL, D3D_DRIVER_TYPE_WARP, NULL, D3D11_CREATE_DEVICE_BGRA_SUPPORT, NULL, 0, D3D11_SDK_VERSION, &cdev, &cfl, &cctx);
    }
    int verifyErr = 0;
    if (cdev && cctx) {
        ID3D11Device1* dev1 = NULL;
        ID3D11Texture2D* sharedTex = NULL;
        IDXGIKeyedMutex* mutex = NULL;
        if (SUCCEEDED(ID3D11Device_QueryInterface(cdev, &kIID_ID3D11Device1, (void**)&dev1)) &&
            SUCCEEDED(ID3D11Device1_OpenSharedResource1(dev1, gf.textureHandle, &kIID_ID3D11Texture2D, (void**)&sharedTex)) &&
            SUCCEEDED(ID3D11Texture2D_QueryInterface(sharedTex, &kIID_IDXGIKeyedMutex, (void**)&mutex))) {
            D3D11_TEXTURE2D_DESC sd;
            ID3D11Texture2D_GetDesc(sharedTex, &sd);
            if (sd.Format != DXGI_FORMAT_B8G8R8A8_UNORM || (sd.MiscFlags & (D3D11_RESOURCE_MISC_SHARED_NTHANDLE | D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX)) != 0x900u) {
                verifyErr = 912;
            } else if (SUCCEEDED(IDXGIKeyedMutex_AcquireSync(mutex, gf.readKey, 1000))) {
                ID3D11Texture2D* stg = NULL;
                D3D11_TEXTURE2D_DESC stgd = sd;
                stgd.Usage = D3D11_USAGE_STAGING; stgd.BindFlags = 0; stgd.CPUAccessFlags = D3D11_CPU_ACCESS_READ; stgd.MiscFlags = 0;
                if (SUCCEEDED(ID3D11Device_CreateTexture2D(cdev, &stgd, NULL, &stg))) {
                    ID3D11DeviceContext_CopyResource(cctx, (ID3D11Resource*)stg, (ID3D11Resource*)sharedTex);
                    D3D11_MAPPED_SUBRESOURCE map;
                    if (SUCCEEDED(ID3D11DeviceContext_Map(cctx, (ID3D11Resource*)stg, 0, D3D11_MAP_READ, 0, &map))) {
                        const BYTE* p1 = (const BYTE*)map.pData + 15u * map.RowPitch + 15u * 4u;
                        const BYTE* p2 = (const BYTE*)map.pData + 35u * map.RowPitch + 35u * 4u;
                        const BYTE* p3 = (const BYTE*)map.pData + 105u * map.RowPitch + 125u * 4u;
                        const BYTE* p4 = (const BYTE*)map.pData + 33u * map.RowPitch + 215u * 4u;
                        if (p1[0] != 0x33 || p1[1] != 0x22 || p1[2] != 0x11 || p1[3] != 0xFF) verifyErr = 913;
                        else if (p2[0] != 0x66 || p2[1] != 0x55 || p2[2] != 0x44 || p2[3] != 0xFF) verifyErr = 914;
                        else if (p3[0] != 0x33 || p3[1] != 0x22 || p3[2] != 0x11 || p3[3] != 0xFF) verifyErr = 915;
                        else if (p4[0] != 0x66 || p4[1] != 0x55 || p4[2] != 0x44 || p4[3] != 0xFF) verifyErr = 924;
                        ID3D11DeviceContext_Unmap(cctx, (ID3D11Resource*)stg, 0);
                    } else verifyErr = 916;
                    safe_release(stg);
                } else verifyErr = 917;
                IDXGIKeyedMutex_ReleaseSync(mutex, gf.returnKey);
            } else verifyErr = 918;
        } else verifyErr = 919;
        safe_release(mutex); safe_release(sharedTex); safe_release(dev1);
    } else verifyErr = 920;
    safe_release(cctx); safe_release(cdev);
    CloseHandle(gf.textureHandle);
    if (verifyErr) { exhv_gpu_close(c); console_gfx_disconnect(c, rdpgfx); exhv_destroy(c); return verifyErr; }

    /* Verify exhv_capture_frame works ON-DEMAND even while GPU delivery is active (no prior CPU emission) */
    InterlockedExchange(&c->connectedNotified, 1);
    exhv_frame* cap = exhv_capture_frame(c);
    InterlockedExchange(&c->connectedNotified, 0);
    if (!cap || cap->width != 350 || cap->height != 220 || !cap->pixels) {
        if (cap) exhv_frame_release(cap);
        exhv_gpu_close(c); console_gfx_disconnect(c, rdpgfx); exhv_destroy(c);
        return 922;
    }
    const BYTE* cp = cap->pixels + 105u * cap->stride + 125u * 4u;
    int capOk = (cp[0] == 0x33 && cp[1] == 0x22 && cp[2] == 0x11 && cp[3] == 0xFF);
    exhv_frame_release(cap);
    if (!capOk) { exhv_gpu_close(c); console_gfx_disconnect(c, rdpgfx); exhv_destroy(c); return 923; }

    /* Verify RequestCpu switches cleanly to CPU frame emission and bumps epoch */
    uint64_t cpuEpoch = exhv_gpu_request_cpu(c);
    if (cpuEpoch <= gf.epoch) { exhv_gpu_close(c); console_gfx_disconnect(c, rdpgfx); exhv_destroy(c); return 921; }
    const exhv_frame* cpuOut = console_frame_next(c);
    if (!cpuOut || !cpuOut->flags || cpuOut->width != 350 || cpuOut->height != 220) {
        exhv_frame_release((void*)cpuOut);
        exhv_gpu_close(c); console_gfx_disconnect(c, rdpgfx); exhv_destroy(c); return 925;
    }
    exhv_frame_release((void*)cpuOut);

    /* Verify exhv_gpu_close marks mapped surface dirty-full so subsequent CPU fallback
     * publishes a coherent full baseline instead of a stale partial delta. */
    if (!exhv_gpu_open(c, NULL, NULL)) { console_gfx_disconnect(c, rdpgfx); exhv_destroy(c); return 926; }
    RECTANGLE_16 gpuOnlyR = { 250, 150, 270, 170 };
    RDPGFX_SOLID_FILL_PDU gpuOnlyFill = { .surfaceId = 0, .fillPixel = { .B = 0xAA, .G = 0xBB, .R = 0xCC, .XA = 0xFF }, .fillRectCount = 1, .fillRects = &gpuOnlyR };
    sf.frameId = 2; ef.frameId = 2;
    rdpgfx->StartFrame(rdpgfx, &sf); rdpgfx->SolidFill(rdpgfx, &gpuOnlyFill); rdpgfx->EndFrame(rdpgfx, &ef);
    exhv_gpu_close(c);
    exhv_gpu_close(c);
    RECTANGLE_16 partialAfterCloseR = { 0, 0, 8, 8 };
    RDPGFX_SOLID_FILL_PDU partialAfterClose = { .surfaceId = 0, .fillPixel = { .B = 0x10, .G = 0x20, .R = 0x30, .XA = 0xFF }, .fillRectCount = 1, .fillRects = &partialAfterCloseR };
    sf.frameId = 3; ef.frameId = 3;
    rdpgfx->StartFrame(rdpgfx, &sf); rdpgfx->SolidFill(rdpgfx, &partialAfterClose); rdpgfx->EndFrame(rdpgfx, &ef);
    const exhv_frame* afterCloseOut = console_frame_next(c);
    if (!afterCloseOut || !afterCloseOut->flags) {
        exhv_frame_release((void*)afterCloseOut);
        console_gfx_disconnect(c, rdpgfx); exhv_destroy(c); return 927;
    }
    const BYTE* gpuOnlyPx = afterCloseOut->pixels + 160u * afterCloseOut->stride + 260u * 4u;
    const BYTE* partialPx = afterCloseOut->pixels + 4u * afterCloseOut->stride + 4u * 4u;
    int closeBaselineOk = (gpuOnlyPx[0] == 0xAA && gpuOnlyPx[1] == 0xBB && gpuOnlyPx[2] == 0xCC && gpuOnlyPx[3] == 0xFF) &&
                          (partialPx[0] == 0x10 && partialPx[1] == 0x20 && partialPx[2] == 0x30 && partialPx[3] == 0xFF);
    exhv_frame_release((void*)afterCloseOut);
    if (!closeBaselineOk) { console_gfx_disconnect(c, rdpgfx); exhv_destroy(c); return 928; }

    console_gfx_disconnect(c, rdpgfx);
    exhv_destroy(c);

    /* Second isolated test: real 64x64 Annex-B IDR decode via AVC420 + AVC444v2 (CMSH264DecoderMFT DXGI + pixel shaders) */
    static const uint8_t kIdr1[] = {
        0x00,0x00,0x00,0x01,0x67,0x42,0xC0,0x0D,0x95,0xB1,0x09,0xA1,0x00,0x00,0x03,0x00,0x01,0x00,0x00,0x03,0x00,0x3C,0x0D,0xA0,0x88,0x46,0xE0,
        0x00,0x00,0x00,0x01,0x68,0xCA,0x8F,0x20,0x00,0x00,0x00,0x01,0x09,0x10,0x00,0x00,0x00,0x01,0x67,0x42,0xC0,0x0D,0x95,0xB1,0x09,0xA1,
        0x00,0x00,0x03,0x00,0x01,0x00,0x00,0x03,0x00,0x3C,0x0D,0xA0,0x88,0x46,0xE0,0x00,0x00,0x00,0x01,0x68,0xCA,0x8F,0x20,0x00,0x00,0x00,0x01,
        0x06,0x05,0x2F,0x02,0xF8,0x61,0x50,0xFC,0x70,0x41,0x72,0xB7,0x32,0x48,0xF3,0xA7,0x2A,0x3D,0x34,0x4D,0x69,0x63,0x72,0x6F,0x73,0x6F,0x66,0x74,
        0x20,0x48,0x2E,0x32,0x36,0x34,0x20,0x45,0x6E,0x63,0x6F,0x64,0x65,0x72,0x20,0x56,0x31,0x2E,0x35,0x2E,0x33,0x00,0x80,0x00,0x00,0x00,0x01,
        0x06,0x05,0xE8,0xCB,0xB2,0x13,0x92,0x98,0x73,0x43,0xDA,0xA8,0xA6,0xC7,0x42,0x98,0x35,0x6C,0xF5,0x73,0x72,0x63,0x3A,0x33,0x20,0x68,0x3A,0x36,
        0x34,0x20,0x77,0x3A,0x36,0x34,0x20,0x66,0x70,0x73,0x3A,0x33,0x30,0x2E,0x30,0x30,0x30,0x20,0x70,0x66,0x3A,0x36,0x36,0x20,0x6C,0x76,0x6C,0x3A,
        0x34,0x20,0x62,0x3A,0x30,0x20,0x62,0x71,0x70,0x3A,0x33,0x20,0x67,0x6F,0x70,0x3A,0x39,0x30,0x20,0x69,0x64,0x72,0x3A,0x39,0x30,0x20,0x73,0x6C,
        0x63,0x3A,0x31,0x20,0x63,0x6D,0x70,0x3A,0x30,0x20,0x72,0x63,0x3A,0x31,0x20,0x71,0x70,0x3A,0x32,0x36,0x20,0x72,0x61,0x74,0x65,0x3A,0x35,0x30,
        0x30,0x30,0x30,0x30,0x20,0x70,0x65,0x61,0x6B,0x3A,0x30,0x20,0x62,0x75,0x66,0x66,0x3A,0x31,0x38,0x37,0x35,0x30,0x30,0x20,0x72,0x65,0x66,0x3A,
        0x32,0x20,0x73,0x72,0x63,0x68,0x3A,0x33,0x32,0x20,0x61,0x73,0x72,0x63,0x68,0x3A,0x31,0x20,0x73,0x75,0x62,0x70,0x3A,0x31,0x20,0x70,0x61,0x72,
        0x3A,0x36,0x20,0x33,0x20,0x33,0x20,0x72,0x6E,0x64,0x3A,0x30,0x20,0x63,0x61,0x62,0x61,0x63,0x3A,0x30,0x20,0x6C,0x70,0x3A,0x32,0x20,0x63,0x74,
        0x6E,0x74,0x3A,0x30,0x20,0x61,0x75,0x64,0x3A,0x31,0x20,0x6C,0x61,0x74,0x3A,0x30,0x20,0x77,0x72,0x6B,0x3A,0x31,0x32,0x20,0x76,0x75,0x69,0x3A,
        0x31,0x20,0x6C,0x79,0x72,0x3A,0x31,0x20,0x3C,0x3C,0x00,0x80,0x00,0x00,0x00,0x01,0x65,0x88,0x80,0x4B,0xFF,0xFF,0xF0,0x45,0x14,0x00,0x0F,0x78,
        0xE0,0x00,0x20,0x6D,0x1C,0x00,0x04,0x0C,0xEF,0xBE,0xFA,0xEB,0xAE,0xBA,0xEB,0xAE,0xBA,0xEB,0xAE,0xBC
    };
    static const uint8_t kIdr2[] = {
        0x00,0x00,0x00,0x01,0x67,0x42,0xC0,0x0D,0x95,0xB1,0x09,0xA1,0x00,0x00,0x03,0x00,0x01,0x00,0x00,0x03,0x00,0x3C,0x0D,0xA0,0x88,0x46,0xE0,
        0x00,0x00,0x00,0x01,0x68,0xCA,0x8F,0x20,0x00,0x00,0x00,0x01,0x09,0x10,0x00,0x00,0x00,0x01,0x67,0x42,0xC0,0x0D,0x95,0xB1,0x09,0xA1,
        0x00,0x00,0x03,0x00,0x01,0x00,0x00,0x03,0x00,0x3C,0x0D,0xA0,0x88,0x46,0xE0,0x00,0x00,0x00,0x01,0x68,0xCA,0x8F,0x20,0x00,0x00,0x00,0x01,
        0x06,0x05,0x2F,0x02,0xF8,0x61,0x50,0xFC,0x70,0x41,0x72,0xB7,0x32,0x48,0xF3,0xA7,0x2A,0x3D,0x34,0x4D,0x69,0x63,0x72,0x6F,0x73,0x6F,0x66,0x74,
        0x20,0x48,0x2E,0x32,0x36,0x34,0x20,0x45,0x6E,0x63,0x6F,0x64,0x65,0x72,0x20,0x56,0x31,0x2E,0x35,0x2E,0x33,0x00,0x80,0x00,0x00,0x00,0x01,
        0x06,0x05,0xE8,0xCB,0xB2,0x13,0x92,0x98,0x73,0x43,0xDA,0xA8,0xA6,0xC7,0x42,0x98,0x35,0x6C,0xF5,0x73,0x72,0x63,0x3A,0x33,0x20,0x68,0x3A,0x36,
        0x34,0x20,0x77,0x3A,0x36,0x34,0x20,0x66,0x70,0x73,0x3A,0x33,0x30,0x2E,0x30,0x30,0x30,0x20,0x70,0x66,0x3A,0x36,0x36,0x20,0x6C,0x76,0x6C,0x3A,
        0x34,0x20,0x62,0x3A,0x30,0x20,0x62,0x71,0x70,0x3A,0x33,0x20,0x67,0x6F,0x70,0x3A,0x39,0x30,0x20,0x69,0x64,0x72,0x3A,0x39,0x30,0x20,0x73,0x6C,
        0x63,0x3A,0x31,0x20,0x63,0x6D,0x70,0x3A,0x30,0x20,0x72,0x63,0x3A,0x31,0x20,0x71,0x70,0x3A,0x32,0x36,0x20,0x72,0x61,0x74,0x65,0x3A,0x35,0x30,
        0x30,0x30,0x30,0x30,0x20,0x70,0x65,0x61,0x6B,0x3A,0x30,0x20,0x62,0x75,0x66,0x66,0x3A,0x31,0x38,0x37,0x35,0x30,0x30,0x20,0x72,0x65,0x66,0x3A,
        0x32,0x20,0x73,0x72,0x63,0x68,0x3A,0x33,0x32,0x20,0x61,0x73,0x72,0x63,0x68,0x3A,0x31,0x20,0x73,0x75,0x62,0x70,0x3A,0x31,0x20,0x70,0x61,0x72,
        0x3A,0x36,0x20,0x33,0x20,0x33,0x20,0x72,0x6E,0x64,0x3A,0x30,0x20,0x63,0x61,0x62,0x61,0x63,0x3A,0x30,0x20,0x6C,0x70,0x3A,0x32,0x20,0x63,0x74,
        0x6E,0x74,0x3A,0x30,0x20,0x61,0x75,0x64,0x3A,0x31,0x20,0x6C,0x61,0x74,0x3A,0x30,0x20,0x77,0x72,0x6B,0x3A,0x31,0x32,0x20,0x76,0x75,0x69,0x3A,
        0x31,0x20,0x6C,0x79,0x72,0x3A,0x31,0x20,0x3C,0x3C,0x00,0x80,0x00,0x00,0x00,0x01,0x65,0x88,0x80,0x4B,0xFF,0xFF,0xF0,0x45,0x14,0x3E,0x38,0x00,
        0x08,0x0C,0xC7,0x00,0x01,0x04,0x2B,0xDD,0xF7,0xD6,0xEB,0xAE,0xBA,0xEB,0xAE,0xBA,0xEB,0xAE,0xBC
    };
    ConsoleContext* c2 = exhv_create("12345678-1234-1234-1234-123456789abc", EXHV_SESSION_ENHANCED,
                                     256, 256, 100, 2000, selftest_cpu_cb, NULL);
    if (!c2 || !exhv_is_gfx_d3d11(c2)) { if (c2) exhv_destroy(c2); return 930; }
    RdpgfxClientContext r2; memset(&r2, 0, sizeof(r2));
    if (!console_gfx_connect(c2, &r2) || !exhv_gpu_open(c2, NULL, NULL)) { console_gfx_disconnect(c2, &r2); exhv_destroy(c2); return 931; }
    RDPGFX_RESET_GRAPHICS_PDU rg2 = { .width = 64, .height = 64 };
    RDPGFX_CREATE_SURFACE_PDU cs2 = { .surfaceId = 0, .width = 64, .height = 64, .pixelFormat = GFX_PIXEL_FORMAT_XRGB_8888 };
    RDPGFX_MAP_SURFACE_TO_OUTPUT_PDU mo2 = { .surfaceId = 0, .outputOriginX = 0, .outputOriginY = 0 };
    r2.ResetGraphics(&r2, &rg2); r2.CreateSurface(&r2, &cs2); r2.MapSurfaceToOutput(&r2, &mo2);

    RECTANGLE_16 full64 = { 0, 0, 64, 64 };
    RDPGFX_H264_QUANT_QUALITY q64 = { 26, 100, 26, 0, 0 };
    RDPGFX_AVC420_BITMAP_STREAM avc420 = {
        .meta = { .numRegionRects = 1, .regionRects = &full64, .quantQualityVals = &q64 },
        .length = (UINT32)sizeof(kIdr1), .data = (BYTE*)kIdr1
    };
    RDPGFX_SURFACE_COMMAND cmd420 = {
        .surfaceId = 0, .codecId = RDPGFX_CODECID_AVC420, .format = PIXEL_FORMAT_BGRX32,
        .left = 0, .top = 0, .right = 64, .bottom = 64, .width = 64, .height = 64, .extra = &avc420
    };
    RDPGFX_START_FRAME_PDU sf2 = { .timestamp = 1, .frameId = 1 };
    RDPGFX_END_FRAME_PDU ef2 = { .frameId = 1 };
    r2.StartFrame(&r2, &sf2); r2.SurfaceCommand(&r2, &cmd420); r2.EndFrame(&r2, &ef2);

    InterlockedExchange(&c2->connectedNotified, 1);
    exhv_frame* cap420 = exhv_capture_frame(c2);
    InterlockedExchange(&c2->connectedNotified, 0);
    if (!cap420 || cap420->width != 64 || cap420->height != 64) {
        if (cap420) exhv_frame_release(cap420);
        exhv_gpu_close(c2); console_gfx_disconnect(c2, &r2); exhv_destroy(c2);
        return 932;
    }
    const BYTE* p420 = cap420->pixels + 32u * cap420->stride + 32u * 4u;
    int ok420 = (p420[0] > 210 && p420[1] > 165 && p420[2] < 110 && p420[3] == 255);
    exhv_frame_release(cap420);
    if (!ok420) { exhv_gpu_close(c2); console_gfx_disconnect(c2, &r2); exhv_destroy(c2); return 933; }

    /* AVC444v2 LC=0 then LC=2 update */
    RDPGFX_AVC444_BITMAP_STREAM avc444 = {
        .LC = 0,
        .bitstream = {
            { .meta = { .numRegionRects = 1, .regionRects = &full64, .quantQualityVals = &q64 }, .length = (UINT32)sizeof(kIdr1), .data = (BYTE*)kIdr1 },
            { .meta = { .numRegionRects = 1, .regionRects = &full64, .quantQualityVals = &q64 }, .length = (UINT32)sizeof(kIdr2), .data = (BYTE*)kIdr2 }
        }
    };
    RDPGFX_SURFACE_COMMAND cmd444 = {
        .surfaceId = 0, .codecId = RDPGFX_CODECID_AVC444v2, .format = PIXEL_FORMAT_BGRX32,
        .left = 0, .top = 0, .right = 64, .bottom = 64, .width = 64, .height = 64, .extra = &avc444
    };
    sf2.frameId = 2; ef2.frameId = 2;
    r2.StartFrame(&r2, &sf2); r2.SurfaceCommand(&r2, &cmd444); r2.EndFrame(&r2, &ef2);

    exhv_gpu_frame gf444;
    if (!exhv_gpu_take_latest(c2, EXHV_GPU_FRAME_VERSION, sizeof(gf444), &gf444) || !gf444.textureHandle) {
        if (gf444.textureHandle) CloseHandle(gf444.textureHandle);
        exhv_gpu_close(c2); console_gfx_disconnect(c2, &r2); exhv_destroy(c2);
        return 934;
    }
    CloseHandle(gf444.textureHandle);

    InterlockedExchange(&c2->connectedNotified, 1);
    exhv_frame* cap444 = exhv_capture_frame(c2);
    InterlockedExchange(&c2->connectedNotified, 0);
    if (!cap444) { exhv_gpu_close(c2); console_gfx_disconnect(c2, &r2); exhv_destroy(c2); return 935; }
    const BYTE* p444 = cap444->pixels + 32u * cap444->stride + 33u * 4u; /* odd column receives aux chroma -> red shifted */
    int ok444 = (p444[2] > 100 && p444[3] == 255);
    exhv_frame_release(cap444);
    if (!ok444) { exhv_gpu_close(c2); console_gfx_disconnect(c2, &r2); exhv_destroy(c2); return 936; }

    exhv_gpu_close(c2);
    console_gfx_disconnect(c2, &r2);
    exhv_destroy(c2);

#if defined(WITH_GFX_AZURE)
    /* Third isolated test: real 64x64 Annex-B HEVC420 2-frame zero-lag decode when host has HEVC extension */
    {
        static const uint8_t kHevcIdr1[] = {
            0x00,0x00,0x00,0x01,0x46,0x01,0x10,0x00,0x00,0x00,0x01,0x40,0x01,0x0C,0x01,0xFF,0xFF,0x04,0x08,0x00,0x00,0x03,
            0x00,0x9F,0xA8,0x00,0x00,0x03,0x00,0x00,0x1E,0xBA,0x02,0x40,0x00,0x00,0x00,0x01,0x42,0x01,0x01,0x04,0x08,0x00,
            0x00,0x03,0x00,0x9F,0xA8,0x00,0x00,0x03,0x00,0x00,0x1E,0xA0,0x20,0x81,0x05,0x96,0xEA,0x49,0x32,0xBC,0x05,0xA0,
            0x20,0x00,0x00,0x03,0x00,0x20,0x00,0x00,0x03,0x03,0xC1,0x00,0x00,0x00,0x01,0x44,0x01,0xC1,0x72,0xB0,0x22,0x40,
            0x00,0x00,0x01,0x28,0x01,0xAF,0x78,0xEB,0x02,0x01,0x85,0x8C,0x7E,0x83,0x92,0xD0,0xFF,0x7C,0xA5,0x51,0x51,0xE7
        };
        static const uint8_t kHevcIdr2[] = {
            0x00,0x00,0x00,0x01,0x46,0x01,0x10,0x00,0x00,0x00,0x01,0x40,0x01,0x0C,0x01,0xFF,0xFF,0x04,0x08,0x00,0x00,0x03,
            0x00,0x9F,0xA8,0x00,0x00,0x03,0x00,0x00,0x1E,0xBA,0x02,0x40,0x00,0x00,0x00,0x01,0x42,0x01,0x01,0x04,0x08,0x00,
            0x00,0x03,0x00,0x9F,0xA8,0x00,0x00,0x03,0x00,0x00,0x1E,0xA0,0x20,0x81,0x05,0x96,0xEA,0x49,0x32,0xBC,0x05,0xA0,
            0x20,0x00,0x00,0x03,0x00,0x20,0x00,0x00,0x03,0x03,0xC1,0x00,0x00,0x00,0x01,0x44,0x01,0xC1,0x72,0xB0,0x22,0x40,
            0x00,0x00,0x01,0x28,0x01,0xAF,0x78,0xEB,0x02,0x01,0xFF,0xCF,0x95,0xFF,0xDA,0x4F,0xA5,0xE1,0x1D,0xD4,0x54,0x79,
            0xC0
        };
        ConsoleContext* c3 = exhv_create("12345678-1234-1234-1234-123456789abc", EXHV_SESSION_ENHANCED,
                                         256, 256, 100, 2000, selftest_cpu_cb, NULL);
        if (!c3 || !exhv_is_gfx_d3d11(c3)) { if (c3) exhv_destroy(c3); return 940; }
        if (console_gfx_supports_hevc(c3)) {
            RdpgfxClientContext r3; memset(&r3, 0, sizeof(r3));
            if (!console_gfx_connect(c3, &r3) || !exhv_gpu_open(c3, NULL, NULL)) {
                console_gfx_disconnect(c3, &r3); exhv_destroy(c3); return 941;
            }
            r3.ResetGraphics(&r3, &rg2); r3.CreateSurface(&r3, &cs2); r3.MapSurfaceToOutput(&r3, &mo2);

            RDPGFX_HEVC_BITMAP_STREAM hevc1 = {
                .meta = { .numRegionRects = 1, .regionRects = &full64, .quantQualityVals = &q64 },
                .frameAttributes = 1,
                .length = (UINT32)sizeof(kHevcIdr1),
                .data = (BYTE*)kHevcIdr1
            };
            RDPGFX_SURFACE_COMMAND cmdHevc1 = {
                .surfaceId = 0, .codecId = RDPGFX_CODECID_HEVC420, .format = PIXEL_FORMAT_BGRX32,
                .left = 0, .top = 0, .right = 64, .bottom = 64, .width = 64, .height = 64, .extra = &hevc1
            };
            sf2.frameId = 1; ef2.frameId = 1;
            r3.StartFrame(&r3, &sf2); r3.SurfaceCommand(&r3, &cmdHevc1); r3.EndFrame(&r3, &ef2);

            InterlockedExchange(&c3->connectedNotified, 1);
            exhv_frame* capH1 = exhv_capture_frame(c3);
            InterlockedExchange(&c3->connectedNotified, 0);
            if (!capH1 || capH1->width != 64 || capH1->height != 64) {
                if (capH1) exhv_frame_release(capH1);
                exhv_gpu_close(c3); console_gfx_disconnect(c3, &r3); exhv_destroy(c3);
                return 942;
            }
            const BYTE* ph1 = capH1->pixels + 32u * capH1->stride + 32u * 4u;
            int okH1 = (ph1[0] > 190 && ph1[1] > 140 && ph1[2] < 95 && ph1[3] == 255);
            exhv_frame_release(capH1);
            if (!okH1) { exhv_gpu_close(c3); console_gfx_disconnect(c3, &r3); exhv_destroy(c3); return 943; }

            /* Second frame (#E04020 -> red dominant): verifies strict 0-frame lag 1-in 1-out. */
            RDPGFX_HEVC_BITMAP_STREAM hevc2 = {
                .meta = { .numRegionRects = 1, .regionRects = &full64, .quantQualityVals = &q64 },
                .frameAttributes = 1,
                .length = (UINT32)sizeof(kHevcIdr2),
                .data = (BYTE*)kHevcIdr2
            };
            RDPGFX_SURFACE_COMMAND cmdHevc2 = {
                .surfaceId = 0, .codecId = RDPGFX_CODECID_HEVC420, .format = PIXEL_FORMAT_BGRX32,
                .left = 0, .top = 0, .right = 64, .bottom = 64, .width = 64, .height = 64, .extra = &hevc2
            };
            sf2.frameId = 2; ef2.frameId = 2;
            r3.StartFrame(&r3, &sf2); r3.SurfaceCommand(&r3, &cmdHevc2); r3.EndFrame(&r3, &ef2);

            InterlockedExchange(&c3->connectedNotified, 1);
            exhv_frame* capH2 = exhv_capture_frame(c3);
            InterlockedExchange(&c3->connectedNotified, 0);
            if (!capH2) { exhv_gpu_close(c3); console_gfx_disconnect(c3, &r3); exhv_destroy(c3); return 944; }
            const BYTE* ph2 = capH2->pixels + 32u * capH2->stride + 32u * 4u;
            int okH2 = (ph2[2] > 180 && ph2[1] < 105 && ph2[0] < 95 && ph2[3] == 255);
            exhv_frame_release(capH2);
            if (!okH2) { exhv_gpu_close(c3); console_gfx_disconnect(c3, &r3); exhv_destroy(c3); return 945; }

            exhv_gpu_close(c3);
            console_gfx_disconnect(c3, &r3);
        }
        exhv_destroy(c3);
    }
#endif
    /* Fourth isolated test: RAIL AVC420 / AVC444v2 / HEVC420 RGB-only write mask preserves alpha plane */
    {
        RailFrameCheck rc = { 0 };
        ConsoleContext* cr = exhv_create_rail("12345678-1234-1234-1234-123456789abc", EXHV_SESSION_ENHANCED,
            256, 256, 100, 2000, NULL, NULL, NULL, "explorer.exe", NULL, check_rail_frame, &rc);
        if (!cr || !exhv_is_gfx_d3d11(cr)) { if (cr) exhv_destroy(cr); return 960; }
        RdpgfxClientContext rr; memset(&rr, 0, sizeof(rr));
        if (!console_gfx_connect(cr, &rr)) { exhv_destroy(cr); return 961; }
        RDPGFX_CREATE_SURFACE_PDU csr = { .surfaceId = 10, .width = 64, .height = 64, .pixelFormat = GFX_PIXEL_FORMAT_XRGB_8888 };
        RDPGFX_MAP_SURFACE_TO_WINDOW_PDU mr = { .surfaceId = 10, .windowId = 99, .mappedWidth = 64, .mappedHeight = 64 };
        if (rr.CreateSurface(&rr, &csr) || rr.MapSurfaceToWindow(&rr, &mr)) {
            console_gfx_disconnect(cr, &rr); exhv_destroy(cr); return 962;
        }
        /* Frame 1: AVC420 before any ALPHA packet must produce opaque A=0xFF */
        RDPGFX_SURFACE_COMMAND rCmd420 = cmd420;
        rCmd420.surfaceId = 10;
        sf2.frameId = 1; ef2.frameId = 1;
        rr.StartFrame(&rr, &sf2); rr.SurfaceCommand(&rr, &rCmd420); rr.EndFrame(&rr, &ef2);
        const BYTE* rp1 = rc.pixels + (32u * 64u + 32u) * 4u;
        if (rc.count != 1 || rc.windowId != 99 || rc.length != 64u * 64u * 4u ||
            !(rp1[0] > 210 && rp1[1] > 165 && rp1[2] < 110 && rp1[3] == 0xFF)) {
            console_gfx_disconnect(cr, &rr); exhv_destroy(cr); return 963;
        }
        /* Frame 2: ALPHA plane sets row 0 transparent (0x00), row 1 translucent (0x60), rows 2..63 opaque (0xFF) */
        BYTE alphaRuns[] = {
            0x4c, 0x41, 1, 0,
            0x00, 64,
            0x60, 64,
            0xFF, 0xFF, (BYTE)((62u * 64u) & 0xFFu), (BYTE)((62u * 64u) >> 8)
        };
        RDPGFX_SURFACE_COMMAND rAlpha = {
            .surfaceId = 10, .codecId = RDPGFX_CODECID_ALPHA,
            .left = 0, .top = 0, .right = 64, .bottom = 64, .width = 64, .height = 64,
            .data = alphaRuns, .length = sizeof(alphaRuns)
        };
        sf2.frameId = 2; ef2.frameId = 2;
        rr.StartFrame(&rr, &sf2); rr.SurfaceCommand(&rr, &rAlpha); rr.EndFrame(&rr, &ef2);
        const BYTE* r0 = rc.pixels;
        const BYTE* r1 = rc.pixels + (1u * 64u + 33u) * 4u;
        const BYTE* r2p = rc.pixels + (32u * 64u + 33u) * 4u;
        if (rc.count != 2 || r0[3] != 0x00 || r1[3] != 0x60 || r2p[3] != 0xFF) {
            console_gfx_disconnect(cr, &rr); exhv_destroy(cr); return 964;
        }
        /* Frame 3: AVC444v2 updates RGB (odd col red-shifted) while preserving exact alpha plane */
        RDPGFX_SURFACE_COMMAND rCmd444 = cmd444;
        rCmd444.surfaceId = 10;
        sf2.frameId = 3; ef2.frameId = 3;
        rr.StartFrame(&rr, &sf2); rr.SurfaceCommand(&rr, &rCmd444); rr.EndFrame(&rr, &ef2);
        if (rc.count != 3 || r0[3] != 0x00 || r0[0] != 0x00 || r0[1] != 0x00 || r0[2] != 0x00 ||
            r1[3] != 0x60 || r2p[3] != 0xFF || r2p[2] <= 100) {
            console_gfx_disconnect(cr, &rr); exhv_destroy(cr); return 965;
        }
        /* Frame 4: subsequent AVC420 restores blue-dominant RGB while still preserving alpha plane */
        sf2.frameId = 4; ef2.frameId = 4;
        rr.StartFrame(&rr, &sf2); rr.SurfaceCommand(&rr, &rCmd420); rr.EndFrame(&rr, &ef2);
        if (rc.count != 4 || r0[3] != 0x00 || r1[3] != 0x60 ||
            !(rp1[0] > 210 && rp1[1] > 165 && rp1[2] < 110 && rp1[3] == 0xFF)) {
            console_gfx_disconnect(cr, &rr); exhv_destroy(cr); return 966;
        }
#if defined(WITH_GFX_AZURE)
        if (console_gfx_supports_hevc(cr)) {
            static const uint8_t kRailHevcRed[] = {
                0x00,0x00,0x00,0x01,0x46,0x01,0x10,0x00,0x00,0x00,0x01,0x40,0x01,0x0C,0x01,0xFF,0xFF,0x04,0x08,0x00,0x00,0x03,
                0x00,0x9F,0xA8,0x00,0x00,0x03,0x00,0x00,0x1E,0xBA,0x02,0x40,0x00,0x00,0x00,0x01,0x42,0x01,0x01,0x04,0x08,0x00,
                0x00,0x03,0x00,0x9F,0xA8,0x00,0x00,0x03,0x00,0x00,0x1E,0xA0,0x20,0x81,0x05,0x96,0xEA,0x49,0x32,0xBC,0x05,0xA0,
                0x20,0x00,0x00,0x03,0x00,0x20,0x00,0x00,0x03,0x03,0xC1,0x00,0x00,0x00,0x01,0x44,0x01,0xC1,0x72,0xB0,0x22,0x40,
                0x00,0x00,0x01,0x28,0x01,0xAF,0x78,0xEB,0x02,0x01,0xFF,0xCF,0x95,0xFF,0xDA,0x4F,0xA5,0xE1,0x1D,0xD4,0x54,0x79,
                0xC0
            };
            RDPGFX_HEVC_BITMAP_STREAM rHevc = {
                .meta = { .numRegionRects = 1, .regionRects = &full64, .quantQualityVals = &q64 },
                .frameAttributes = 1, .length = (UINT32)sizeof(kRailHevcRed), .data = (BYTE*)kRailHevcRed
            };
            RDPGFX_SURFACE_COMMAND rCmdHevc = {
                .surfaceId = 10, .codecId = RDPGFX_CODECID_HEVC420, .format = PIXEL_FORMAT_BGRX32,
                .left = 0, .top = 0, .right = 64, .bottom = 64, .width = 64, .height = 64, .extra = &rHevc
            };
            sf2.frameId = 5; ef2.frameId = 5;
            rr.StartFrame(&rr, &sf2); rr.SurfaceCommand(&rr, &rCmdHevc); rr.EndFrame(&rr, &ef2);
            if (rc.count != 5 || r0[3] != 0x00 || r1[3] != 0x60 ||
                !(rp1[2] > 180 && rp1[1] < 105 && rp1[0] < 95 && rp1[3] == 0xFF)) {
                console_gfx_disconnect(cr, &rr); exhv_destroy(cr); return 967;
            }
        }
#endif
        /* Frame 6: CPU-decoded UNCOMPRESSED RGB update after ALPHA must preserve exact GPU alpha plane */
        {
            BYTE greenRect[4u * 4u * 4u];
            for (UINT32 i = 0; i < 4u * 4u; i++) {
                greenRect[i * 4u + 0] = 0x10;
                greenRect[i * 4u + 1] = 0xE0;
                greenRect[i * 4u + 2] = 0x20;
                greenRect[i * 4u + 3] = 0x00; /* zero alpha in raw BGRX/BGRA must NOT overwrite GPU alpha plane */
            }
            RDPGFX_SURFACE_COMMAND rUncomp = {
                .surfaceId = 10, .codecId = RDPGFX_CODECID_UNCOMPRESSED, .format = PIXEL_FORMAT_BGRX32,
                .left = 0, .top = 0, .right = 4, .bottom = 4, .width = 4, .height = 4,
                .data = greenRect, .length = sizeof(greenRect)
            };
            UINT32 expectedCount = rc.count + 1u;
            sf2.frameId = 6; ef2.frameId = 6;
            rr.StartFrame(&rr, &sf2); rr.SurfaceCommand(&rr, &rUncomp); rr.EndFrame(&rr, &ef2);
            const BYTE* u0 = rc.pixels;                       /* row 0: transparent (alpha=0x00) */
            const BYTE* u1 = rc.pixels + (1u * 64u) * 4u;     /* row 1: translucent (alpha=0x60) */
            const BYTE* u2 = rc.pixels + (2u * 64u) * 4u;     /* row 2: opaque (alpha=0xFF) */
            if (rc.count != expectedCount || u0[3] != 0x00 || u1[3] != 0x60 ||
                u2[3] != 0xFF || u2[0] != 0x10 || u2[1] != 0xE0 || u2[2] != 0x20) {
                console_gfx_disconnect(cr, &rr); exhv_destroy(cr); return 968;
            }
        }
        console_gfx_disconnect(cr, &rr);
        exhv_destroy(cr);

        /* Also exercise the CPU H.264 fallback path on RAIL XRGB surfaces (used on headless
         * WARP adapters and machines without DXGI H.264 MFT) so both opaque pre-alpha frames
         * and post-alpha GPU write-mask preservation are verified on every hardware host. */
        RailFrameCheck rcCpu = { 0 };
        ConsoleContext* crCpu = exhv_create_rail("12345678-1234-1234-1234-123456789abc", EXHV_SESSION_ENHANCED,
            256, 256, 100, 2000, NULL, NULL, NULL, "explorer.exe", NULL, check_rail_frame, &rcCpu);
        if (!crCpu || !exhv_is_gfx_d3d11(crCpu)) { if (crCpu) exhv_destroy(crCpu); return 983; }
        crCpu->gfx->canDxgiMft = FALSE;
        RdpgfxClientContext rrCpu; memset(&rrCpu, 0, sizeof(rrCpu));
        if (!console_gfx_connect(crCpu, &rrCpu) || rrCpu.CreateSurface(&rrCpu, &csr) || rrCpu.MapSurfaceToWindow(&rrCpu, &mr)) {
            console_gfx_disconnect(crCpu, &rrCpu); exhv_destroy(crCpu); return 984;
        }
        sf2.frameId = 1; ef2.frameId = 1;
        rrCpu.StartFrame(&rrCpu, &sf2); rrCpu.SurfaceCommand(&rrCpu, &rCmd420); rrCpu.EndFrame(&rrCpu, &ef2);
        const BYTE* cp1 = rcCpu.pixels + (32u * 64u + 32u) * 4u;
        if (rcCpu.count != 1 || rcCpu.windowId != 99 || rcCpu.length != 64u * 64u * 4u ||
            !(cp1[0] > 210 && cp1[1] > 165 && cp1[2] < 110 && cp1[3] == 0xFF)) {
            console_gfx_disconnect(crCpu, &rrCpu); exhv_destroy(crCpu); return 985;
        }
        sf2.frameId = 2; ef2.frameId = 2;
        rrCpu.StartFrame(&rrCpu, &sf2); rrCpu.SurfaceCommand(&rrCpu, &rAlpha); rrCpu.EndFrame(&rrCpu, &ef2);
        sf2.frameId = 3; ef2.frameId = 3;
        rrCpu.StartFrame(&rrCpu, &sf2); rrCpu.SurfaceCommand(&rrCpu, &rCmd444); rrCpu.EndFrame(&rrCpu, &ef2);
        const BYTE* cr0 = rcCpu.pixels;
        const BYTE* cr1 = rcCpu.pixels + (1u * 64u + 33u) * 4u;
        const BYTE* cr2p = rcCpu.pixels + (32u * 64u + 33u) * 4u;
        if (rcCpu.count != 3 || cr0[3] != 0x00 || cr1[3] != 0x60 || cr2p[3] != 0xFF || cr2p[2] <= 100) {
            console_gfx_disconnect(crCpu, &rrCpu); exhv_destroy(crCpu); return 986;
        }
        console_gfx_disconnect(crCpu, &rrCpu);
        exhv_destroy(crCpu);
    }
    /* Fifth isolated test: RAIL per-window DirectComposition zero-copy GPU SwapChain + ResizeBuffers */
    {
        typedef HWND (WINAPI *PFN_CreateWindowExW)(DWORD, LPCWSTR, LPCWSTR, DWORD, int, int, int, int, HWND, HMENU, HINSTANCE, LPVOID);
        typedef BOOL (WINAPI *PFN_DestroyWindow)(HWND);
        HMODULE u32 = LoadLibraryExW(L"user32.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
        PFN_CreateWindowExW pCreateWindowExW = u32 ? (PFN_CreateWindowExW)(void*)GetProcAddress(u32, "CreateWindowExW") : NULL;
        PFN_DestroyWindow pDestroyWindow = u32 ? (PFN_DestroyWindow)(void*)GetProcAddress(u32, "DestroyWindow") : NULL;
        if (pCreateWindowExW && pDestroyWindow) {
            HWND testHwnd = pCreateWindowExW(0x00200000u, L"STATIC", L"", 0x80000000u, -10000, -10000, 64, 64, NULL, NULL, NULL, NULL);
            if (testHwnd) {
                RailFrameCheck gc = { 0 };
                ConsoleContext* cg = exhv_create_rail("12345678-1234-1234-1234-123456789abc", EXHV_SESSION_ENHANCED,
                    256, 256, 100, 2000, NULL, NULL, NULL, "explorer.exe", NULL, check_rail_frame, &gc);
                if (!cg || !exhv_is_gfx_d3d11(cg)) {
                    if (cg) exhv_destroy(cg);
                    pDestroyWindow(testHwnd);
                    return 970;
                }
                if (exhv_rail_enable_gpu(cg, 1)) {
                    RdpgfxClientContext rg; memset(&rg, 0, sizeof(rg));
                    if (!console_gfx_connect(cg, &rg)) {
                        exhv_destroy(cg); pDestroyWindow(testHwnd); return 971;
                    }
                    RDPGFX_CREATE_SURFACE_PDU csg = { .surfaceId = 20, .width = 64, .height = 64, .pixelFormat = GFX_PIXEL_FORMAT_XRGB_8888 };
                    RDPGFX_MAP_SURFACE_TO_WINDOW_PDU mg = { .surfaceId = 20, .windowId = 77, .mappedWidth = 64, .mappedHeight = 64 };
                    if (rg.CreateSurface(&rg, &csg) || rg.MapSurfaceToWindow(&rg, &mg)) {
                        console_gfx_disconnect(cg, &rg); exhv_destroy(cg); pDestroyWindow(testHwnd); return 972;
                    }
                    RDPGFX_SURFACE_COMMAND gCmd420 = cmd420;
                    gCmd420.surfaceId = 20;
                    sf2.frameId = 1; ef2.frameId = 1;
                    rg.StartFrame(&rg, &sf2); rg.SurfaceCommand(&rg, &gCmd420); rg.EndFrame(&rg, &ef2);
                    /* GPU mode must emit kind-27 metadata and ZERO CPU kind-22 copies */
                    if (gc.count != 0 || gc.gpuNotifyCount != 1 || gc.gpuWindowId != 77 || gc.gpuDims != (64u | (64u << 16))) {
                        console_gfx_disconnect(cg, &rg); exhv_destroy(cg); pDestroyWindow(testHwnd); return 973;
                    }
                    if (!exhv_rail_attach_hwnd(cg, 77, testHwnd)) {
                        console_gfx_disconnect(cg, &rg); exhv_destroy(cg); pDestroyWindow(testHwnd); return 974;
                    }
                    /* Second same-size frame + GPU ALPHA + GPU-preserved UNCOMPRESSED RGB + Present1 dirty rects
                     * must perform ZERO GPU->CPU readbacks (readbackCount == 0) and ZERO CPU snapshots. */
                    RDPGFX_SURFACE_COMMAND gCmd444 = cmd444;
                    gCmd444.surfaceId = 20;
                    sf2.frameId = 2; ef2.frameId = 2;
                    rg.StartFrame(&rg, &sf2); rg.SurfaceCommand(&rg, &gCmd444); rg.EndFrame(&rg, &ef2);
                    if (gc.count != 0 || gc.gpuNotifyCount != 1 || cg->gfx->readbackCount != 0) {
                        exhv_rail_attach_hwnd(cg, 77, NULL);
                        console_gfx_disconnect(cg, &rg); exhv_destroy(cg); pDestroyWindow(testHwnd); return 975;
                    }
                    BYTE gAlphaRuns[] = {
                        0x4c, 0x41, 1, 0,
                        0x00, 64,
                        0xFF, 0xFF, (BYTE)((63u * 64u) & 0xFFu), (BYTE)((63u * 64u) >> 8)
                    };
                    RDPGFX_SURFACE_COMMAND gAlpha = {
                        .surfaceId = 20, .codecId = RDPGFX_CODECID_ALPHA,
                        .left = 0, .top = 0, .right = 64, .bottom = 64, .width = 64, .height = 64,
                        .data = gAlphaRuns, .length = sizeof(gAlphaRuns)
                    };
                    sf2.frameId = 3; ef2.frameId = 3;
                    rg.StartFrame(&rg, &sf2); rg.SurfaceCommand(&rg, &gAlpha); rg.EndFrame(&rg, &ef2);
                    /* Push two more frames so fullFramesRemaining reaches 0 and exercises Present1 dirty rects */
                    BYTE gDirtyPx[8u * 8u * 4u];
                    memset(gDirtyPx, 0xCC, sizeof(gDirtyPx));
                    RDPGFX_SURFACE_COMMAND gUncomp = {
                        .surfaceId = 20, .codecId = RDPGFX_CODECID_UNCOMPRESSED, .format = PIXEL_FORMAT_BGRX32,
                        .left = 4, .top = 4, .right = 12, .bottom = 12, .width = 8, .height = 8,
                        .data = gDirtyPx, .length = sizeof(gDirtyPx)
                    };
                    sf2.frameId = 4; ef2.frameId = 4;
                    rg.StartFrame(&rg, &sf2); rg.SurfaceCommand(&rg, &gUncomp); rg.EndFrame(&rg, &ef2);
                    sf2.frameId = 5; ef2.frameId = 5;
                    rg.StartFrame(&rg, &sf2); rg.SurfaceCommand(&rg, &gUncomp); rg.EndFrame(&rg, &ef2);
                    if (gc.count != 0 || gc.gpuNotifyCount != 1 || cg->gfx->readbackCount != 0) {
                        exhv_rail_attach_hwnd(cg, 77, NULL);
                        console_gfx_disconnect(cg, &rg); exhv_destroy(cg); pDestroyWindow(testHwnd); return 978;
                    }
                    /* Verify minimize freeze + restore anti-flash gate blocks uniform splash/transparent frames
                     * while preserving crisp pre-minimize SwapChain content until varied UI returns. */
                    {
                        RECTANGLE_16 topHalf = { 0, 0, 64, 32 };
                        RECTANGLE_16 botHalf = { 0, 32, 64, 64 };
                        RECTANGLE_16 fullRect = { 0, 0, 64, 64 };
                        RDPGFX_SOLID_FILL_PDU darkTop = { .surfaceId = 20, .fillPixel = { .B = 0x20, .G = 0x20, .R = 0x20, .XA = 0xFF }, .fillRectCount = 1, .fillRects = &topHalf };
                        RDPGFX_SOLID_FILL_PDU lightBot = { .surfaceId = 20, .fillPixel = { .B = 0xFF, .G = 0xC2, .R = 0x4C, .XA = 0xFF }, .fillRectCount = 1, .fillRects = &botHalf };
                        RDPGFX_SOLID_FILL_PDU blueSplash = { .surfaceId = 20, .fillPixel = { .B = 0xD7, .G = 0x78, .R = 0x00, .XA = 0xFF }, .fillRectCount = 1, .fillRects = &fullRect };
                        /* Clear alpha plane back to opaque before snapshotting varied UI. */
                        BYTE opaqueAlpha[] = { 0x4c, 0x41, 1, 0, 0xFF, 0xFF, 0x00, 0x10 };
                        RDPGFX_SURFACE_COMMAND rOpaque = {
                            .surfaceId = 20, .codecId = RDPGFX_CODECID_ALPHA,
                            .left = 0, .top = 0, .right = 64, .bottom = 64, .width = 64, .height = 64,
                            .data = opaqueAlpha, .length = sizeof(opaqueAlpha)
                        };
                        sf2.frameId = 6; ef2.frameId = 6;
                        rg.StartFrame(&rg, &sf2); rg.SolidFill(&rg, &darkTop); rg.SolidFill(&rg, &lightBot); rg.SurfaceCommand(&rg, &rOpaque); rg.EndFrame(&rg, &ef2);

                        console_gfx_rail_window_show(cg, 77, 2u);
                        sf2.frameId = 7; ef2.frameId = 7;
                        rg.StartFrame(&rg, &sf2); rg.SolidFill(&rg, &blueSplash); rg.EndFrame(&rg, &ef2);
                        GfxRailTarget* rt = rail_find_target_locked(cg->gfx, 77);
                        if (!rt || !rt->guestMinimized || !rt->restoreDeferred || !rt->preMinSig.valid || rt->preMinSig.uniform) {
                            exhv_rail_attach_hwnd(cg, 77, NULL);
                            console_gfx_disconnect(cg, &rg); exhv_destroy(cg); pDestroyWindow(testHwnd); return 979;
                        }

                        console_gfx_rail_window_show(cg, 77, 5u);
                        sf2.frameId = 8; ef2.frameId = 8;
                        rg.StartFrame(&rg, &sf2); rg.SolidFill(&rg, &blueSplash); rg.EndFrame(&rg, &ef2);
                        if (!rt->restoreGateActive || rt->restoreGatedCount < 1u) {
                            exhv_rail_attach_hwnd(cg, 77, NULL);
                            console_gfx_disconnect(cg, &rg); exhv_destroy(cg); pDestroyWindow(testHwnd); return 980;
                        }
                        int flushHeld = exhv_rail_flush_window(cg, 77, 0u);
                        if ((flushHeld & 0xF) != 2) {
                            exhv_rail_attach_hwnd(cg, 77, NULL);
                            console_gfx_disconnect(cg, &rg); exhv_destroy(cg); pDestroyWindow(testHwnd); return 981;
                        }

                        /* Varied real UI frame passes gate immediately and clears restoreDeferred. */
                        sf2.frameId = 9; ef2.frameId = 9;
                        rg.StartFrame(&rg, &sf2); rg.SolidFill(&rg, &darkTop); rg.SolidFill(&rg, &lightBot); rg.EndFrame(&rg, &ef2);
                        if (rt->restoreGateActive || rt->restoreDeferred) {
                            exhv_rail_attach_hwnd(cg, 77, NULL);
                            console_gfx_disconnect(cg, &rg); exhv_destroy(cg); pDestroyWindow(testHwnd); return 982;
                        }
                    }
                    /* Resize surface to 48x32 triggers SwapChain ResizeBuffers + ONE kind-27 size update */
                    mg.mappedWidth = 48; mg.mappedHeight = 32;
                    if (rg.MapSurfaceToWindow(&rg, &mg) || gc.count != 0 || gc.gpuNotifyCount != 2 ||
                        gc.gpuDims != (48u | (32u << 16))) {
                        exhv_rail_attach_hwnd(cg, 77, NULL);
                        console_gfx_disconnect(cg, &rg); exhv_destroy(cg); pDestroyWindow(testHwnd); return 976;
                    }
                    if (!exhv_rail_attach_hwnd(cg, 77, NULL)) {
                        console_gfx_disconnect(cg, &rg); exhv_destroy(cg); pDestroyWindow(testHwnd); return 977;
                    }
                    console_gfx_disconnect(cg, &rg);
                }
                exhv_destroy(cg);
                pDestroyWindow(testHwnd);
            }
        }
    }
    return selftest_rail_mapping();
}

uint32_t EXHV_CALL exhv_selftest_gfx_d3d11(void) {
    return (uint32_t)console_gfx_selftest();
}
