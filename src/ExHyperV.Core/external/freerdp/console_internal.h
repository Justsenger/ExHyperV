#pragma once
#include "exhv_freerdp.h"
#include <freerdp/config.h>
#include <freerdp/client.h>
#include <freerdp/dvc.h>
#include <freerdp/client/disp.h>
#include <freerdp/client/cliprdr.h>
#include <freerdp/client/rdpgfx.h>
#include <freerdp/client/rail.h>
#include <freerdp/window.h>
#define CONSOLE_LIMIT (64u * 1024u * 1024u)
#define CLIP_LIMIT (32u * 1024u * 1024u)
#define CLIP_ITEM_LIMIT (16u * 1024u * 1024u)
#define CLIP_REQUEST_TIMEOUT 30000u
#define CLIP_LIST_ACK_TIMEOUT 3000u
#define INPUT_COUNT 256
#define FILE_CLIP_CHUNK (1024u * 1024u)
#define FILE_CLIP_COUNT 4096u
#define FILE_CLIP_SLOTS 32
typedef struct { BOOL used; UINT32 id, revision, limit, flags; UINT64 at; } ClipStream;
typedef struct { UINT32 id, size; char name[12]; BYTE* data; } ClipItem;
typedef struct { UINT32 kind, size; BYTE* data; UINT32 revision; } ConsoleInput;
typedef exhv_rect ConsoleRect;
typedef struct ConsoleFrame ConsoleFrame;
typedef struct ConsoleFrames ConsoleFrames;
typedef struct ConsoleCursor ConsoleCursor;
typedef struct ConsoleGfx ConsoleGfx;
typedef struct {
    rdpClientContext common;
    HANDLE stop, outputReady, inputReady, outputThread;
    CRITICAL_SECTION outputGate, inputGate, clipGate, displayGate, audioGate;
    ConsoleFrames* frames;
    BYTE* pendingClipboard; UINT32 pendingClipboardSize;
    UINT32 pendingClipboardRevision;
    UINT32 pendingClipboardKind, pendingClipboardEpoch;
    BOOL fileResetPending, fileAckPending;
    UINT32 resetRevision, resetEpoch, ackRevision;
    BOOL ackSuccess;
    BOOL readyPending; UINT32 readyValue;
    BOOL commandFailurePending; UINT32 failedCommand, commandError;
    ConsoleInput input[INPUT_COUNT]; unsigned head, count; UINT32 inputBytes;
    volatile LONG runStarted, runFinished, connected, connectedNotified, loginComplete, loginNotified, displayReady, resizeReady;
    volatile LONG callerStop, internalError, nativeCursor;
    BOOL enhanced; exhv_callback callback; void* user;
    UINT32 frameWidth, frameHeight, cursorX, cursorY;
    UINT64 cursorRevision;
    BOOL cursorEmitPending, cursorShapeInitialized;
    ConsoleCursor* cursor; DispClientContext* disp;
    CliprdrClientContext* clip; BOOL clipReady, localSnapshotProvided;
    ClipItem local[3], remote[3]; UINT32 localCount, remoteCount, remoteIndex;
    BOOL remoteWaiting, remoteObsolete, remotePending, remoteTimedOut;
    volatile LONG clipboardRevision;
    volatile LONG receiveFileLists;
    UINT32 remoteRevision;
    UINT32 fileCaps, localRevision, fileEpoch, announcedRevision;
    BOOL waitingListAck, announceAgain, descriptorServed, remoteFileList, fileAcked;
    BYTE* localFiles; UINT32 localFilesSize, remoteFileCount;
    ClipStream outgoing[FILE_CLIP_SLOTS], incoming[FILE_CLIP_SLOTS];
    UINT64 remoteRequestAt, listAckAt;
    pSaveSessionInfo previousSaveSessionInfo;
    pcRdpgfxCapsAdvertise sendGfxCaps;
    pcRdpgfxCapsConfirm confirmGfxCaps;
    void* audioDevs; void* activePlayback; void* activeCapture;
    void* audinReceive; void* audinUserData;
    UINT32 audioInputRate; UINT16 audioInputChannels, audioInputSampleFormat; UINT16 audioInputPad;
    BOOL audioOutputOpen, audioInputOpen, audioInit;
    void* audioOutHead; void* audioOutTail; UINT32 audioOutCount, audioOutBytes;
    void* audioInHead; void* audioInTail; UINT32 audioInCount, audioInBytes;
    ConsoleGfx* gfx;
    volatile LONG gfxD3D11, gfxForceDisable;
    BOOL railMode;
    BOOL railHiDef;
    volatile LONG railReady;
    CRITICAL_SECTION railGate;
    RailClientContext* rail;
} ConsoleContext;
static inline UINT16 get16(const BYTE* p) { return (UINT16)(p[0] | (p[1] << 8)); }
static inline UINT32 get32(const BYTE* p) { return (UINT32)p[0] | ((UINT32)p[1]<<8) | ((UINT32)p[2]<<16) | ((UINT32)p[3]<<24); }
static inline void put16(BYTE* p,UINT16 v) { p[0]=(BYTE)v;p[1]=(BYTE)(v>>8); }
static inline void put32(BYTE* p,UINT32 v) { for(unsigned i=0;i<4;i++)p[i]=(BYTE)(v>>(8*i)); }
BOOL console_frame(ConsoleContext*,const BYTE*,UINT32,UINT32,UINT32,BOOL);
BOOL console_frame_region(ConsoleContext*,const BYTE*,UINT32,UINT32,UINT32,BOOL,INT32,INT32,INT32,INT32,BOOL);
BOOL console_frame_regions(ConsoleContext*,const BYTE*,UINT32,UINT32,UINT32,BOOL,const ConsoleRect*,UINT32,BOOL);
BOOL console_frames_init(ConsoleContext*);
void console_frames_free(ConsoleContext*);
HANDLE console_frames_available(ConsoleContext*);
// Reserve before taking the VMMS mutex; commit/cancel releases the reservation.
ConsoleFrame* console_frame_reserve(ConsoleContext*,UINT32,UINT32);
BOOL console_frame_needs_full(const ConsoleFrame*);
BOOL console_frame_copy(ConsoleFrame*,const BYTE*,UINT32,BOOL);
BOOL console_frame_copy_region(ConsoleFrame*,const BYTE*,UINT32,BOOL,INT32,INT32,INT32,INT32,BOOL);
void console_frame_commit(ConsoleContext*,ConsoleFrame*);
void console_frame_commit_region(ConsoleContext*,ConsoleFrame*,INT32,INT32,INT32,INT32,BOOL);
void console_frame_cancel(ConsoleContext*,ConsoleFrame*);
const exhv_frame* console_frame_next(ConsoleContext*);
BOOL console_frame_promote_front(ConsoleContext*);
BOOL console_gfx_init(ConsoleContext*);
BOOL console_gfx_supports_hevc(ConsoleContext*);
BOOL console_gfx_connect(ConsoleContext*,RdpgfxClientContext*);
UINT console_advertise_gfx_caps(ConsoleContext*,RdpgfxClientContext*,const RDPGFX_CAPS_ADVERTISE_PDU*);
UINT console_confirm_gfx_caps(ConsoleContext*,RdpgfxClientContext*,const RDPGFX_CAPS_CONFIRM_PDU*);
void console_gfx_disconnect(ConsoleContext*,RdpgfxClientContext*);
void console_gfx_free(ConsoleContext*);
BOOL console_gfx_sync_cpu_if_needed(ConsoleContext*);
void console_gfx_rail_window_show(ConsoleContext*, UINT32 windowId, UINT32 showState);
int console_gfx_selftest(void);
BOOL console_cursor_set(ConsoleContext*,const BYTE*,UINT32,UINT32,UINT32,UINT32);
BOOL console_cursor_position(ConsoleContext*,UINT32,UINT32);
BOOL console_cursor_pop_pending(ConsoleContext*,UINT32*,UINT32*,UINT32*,UINT32*,BYTE**,UINT32*);
int console_frames_selftest(void);
typedef struct {
    UINT64 slotAllocations,bufferGrowths,poolHits,poolMisses,captureBytes,cursorCopyBytes,preparedFrames,coalescedCaptures;
} ConsoleFrameStats;
// Zero in production builds; enabled only by EXHV_FRAME_DIAGNOSTICS.
void console_frame_statistics(ConsoleContext*,ConsoleFrameStats*);
void console_emit(ConsoleContext*,UINT32,const BYTE*,UINT32,UINT32,UINT32);
void console_deliver_aux(ConsoleContext*);
void console_fail(ConsoleContext*,UINT32);
UINT VCAPITYPE console_fbr_entry(IDRDYNVC_ENTRY_POINTS*);
int console_fbr_selftest(void);
BOOL console_clip_valid(const BYTE*,UINT32);
BOOL console_clip_set(ConsoleContext*,const BYTE*,UINT32,UINT32);
BOOL console_file_input_valid(UINT32,const BYTE*,UINT32);
void console_file_input(ConsoleContext*,UINT32,const BYTE*,UINT32,UINT32);
BOOL console_clip_can_paste(ConsoleContext*,UINT32);
DWORD console_clip_wait_timeout(ConsoleContext*,UINT64);
void console_clip_connect(ConsoleContext*,CliprdrClientContext*);
void console_clip_disconnect(ConsoleContext*);
void console_clip_free(ConsoleContext*);
int console_clip_selftest(void);
UINT VCAPITYPE console_rdpsnd_entry(void*);
UINT VCAPITYPE console_audin_entry(void*);
void console_audio_init(ConsoleContext*);
BOOL console_audio_input_valid(const BYTE*,UINT32);
BOOL console_audio_send(ConsoleContext*,const BYTE*,UINT32);
BOOL console_audio_process_input(ConsoleContext*);
void console_audio_deliver(ConsoleContext*);
void console_audio_disconnect(ConsoleContext*);
void console_audio_free(ConsoleContext*);
int console_audio_selftest(void);
void console_rail_register_window_orders(ConsoleContext*, rdpContext*);
void console_rail_connect(ConsoleContext*, RailClientContext*);
void console_rail_disconnect(ConsoleContext*, RailClientContext*);
BOOL console_rail_input_valid(UINT32, const BYTE*, UINT32);
BOOL console_rail_process_input(ConsoleContext*, UINT32, const BYTE*, UINT32);
void console_rail_emit_window_surface(ConsoleContext*, UINT32 windowId, UINT32 width, UINT32 height, const BYTE* bgra, UINT32 byteLength);
void console_rail_emit_window_gpu_ready(ConsoleContext*, UINT32 windowId, UINT32 width, UINT32 height);
