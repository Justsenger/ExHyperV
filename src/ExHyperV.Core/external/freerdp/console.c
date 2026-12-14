/* Per-connection headless FreeRDP bridge, adapted from the 2.0 console backend.
 * No worker process, global runtime, GUI handles or host clipboard dependency. */
#include "console_internal.h"
#include <freerdp/gdi/gdi.h>
#include <freerdp/gdi/gfx.h>
#include <freerdp/constants.h>
#include <freerdp/client/cmdline.h>
#include <freerdp/client/channels.h>
#include <freerdp/addin.h>
#include <freerdp/client/rdpgfx.h>
#include <freerdp/channels/channels.h>
#include <freerdp/channels/rdpsnd.h>
#include <freerdp/channels/audin.h>
#include <freerdp/input.h>
#include <freerdp/graphics.h>
#include <freerdp/codec/color.h>
#include <freerdp/codec/h264.h>
#include <freerdp/error.h>
#include <freerdp/log.h>
#include <iphlpapi.h>
#include <objbase.h>
#include <winsvc.h>
#include <ws2tcpip.h>
#include <stdlib.h>
#include <stdio.h>
#include <string.h>
#include <wchar.h>

static BOOL vmms_peer(BOOL connected);
static void register_pointer(rdpContext* ctx);
static BOOL dimensions(UINT32 w,UINT32 h) {
    return w>=200&&h>=200&&w<=8192&&h<=8192&&(UINT64)w*h*4<=CONSOLE_LIMIT-64;
}
void console_fail(ConsoleContext* c,UINT32 error){InterlockedCompareExchange(&c->internalError,(LONG)(error?error:ERROR_INVALID_DATA),0);SetEvent(c->stop);freerdp_abort_connect_context(&c->common.context);}
static UINT32 final_error(ConsoleContext* c,UINT32 error){UINT32 failure=(UINT32)InterlockedCompareExchange(&c->internalError,0,0);return failure?failure:InterlockedCompareExchange(&c->callerStop,0,0)?0:error;}
void console_emit(ConsoleContext* c,UINT32 kind,const BYTE* data,UINT32 length,UINT32 a,UINT32 b) {
    if(kind==4||kind==13){
        BYTE* copy=malloc(length);if(!copy)return;memcpy(copy,data,length);
        EnterCriticalSection(&c->outputGate);free(c->pendingClipboard);c->pendingClipboard=copy;c->pendingClipboardKind=kind;c->pendingClipboardEpoch=b;c->pendingClipboardSize=length;c->pendingClipboardRevision=a;LeaveCriticalSection(&c->outputGate);SetEvent(c->outputReady);return;
    }
    if(kind==5){EnterCriticalSection(&c->outputGate);c->readyPending=TRUE;c->readyValue=a;LeaveCriticalSection(&c->outputGate);SetEvent(c->outputReady);return;}
    if(kind==6){EnterCriticalSection(&c->outputGate);c->commandFailurePending=TRUE;c->failedCommand=a;c->commandError=b;LeaveCriticalSection(&c->outputGate);SetEvent(c->outputReady);return;}
    if(c->callback&&WaitForSingleObject(c->stop,0)!=WAIT_OBJECT_0)c->callback(kind,data,length,a,b,c->user);
}
void console_deliver_aux(ConsoleContext* c){
    if(!InterlockedCompareExchange(&c->connectedNotified,0,0))return;
    EnterCriticalSection(&c->outputGate);BYTE* clip=c->pendingClipboard;UINT32 size=c->pendingClipboardSize,revision=c->pendingClipboardRevision;BOOL ready=c->readyPending;UINT32 value=c->readyValue;
    BOOL failed=c->commandFailurePending;UINT32 command=c->failedCommand,error=c->commandError;
    UINT32 kind=c->pendingClipboardKind,epoch=c->pendingClipboardEpoch;
    BOOL reset=c->fileResetPending,ack=c->fileAckPending,success=c->ackSuccess;
    UINT32 resetRev=c->resetRevision,resetEpoch=c->resetEpoch,ackRev=c->ackRevision;
    c->fileResetPending=FALSE;c->fileAckPending=FALSE;
    c->pendingClipboard=NULL;c->pendingClipboardSize=0;c->readyPending=FALSE;c->commandFailurePending=FALSE;LeaveCriticalSection(&c->outputGate);
    UINT32 cw=0,ch=0,chx=0,chy=0,cbytes=0;BYTE* cpixels=NULL;BOOL emitCursor=console_cursor_pop_pending(c,&cw,&ch,&chx,&chy,&cpixels,&cbytes);
    if(c->callback&&WaitForSingleObject(c->stop,0)!=WAIT_OBJECT_0){
        if(ready)c->callback(5,NULL,0,value,0,c->user);
        if(reset)c->callback(16,NULL,0,resetRev,resetEpoch,c->user);
        if(ack)c->callback(15,NULL,0,ackRev,success,c->user);
        if(clip)c->callback(kind,clip,size,revision,epoch,c->user);
        if(emitCursor){
            UINT32 dim=(cw&0xFFFFu)|((ch&0xFFFFu)<<16),hot=(chx&0xFFFFu)|((chy&0xFFFFu)<<16);
            c->callback(11,cpixels,cbytes,dim,hot,c->user);
        }
        if(failed)c->callback(6,NULL,0,command,error,c->user);
    }
    free(clip);free(cpixels);
    console_audio_deliver(c);
}
static DWORD WINAPI output_thread(void* arg) {
    ConsoleContext* c=arg;HANDLE waits[]={c->stop,c->outputReady,console_frames_available(c)};
    for(;;){
        DWORD wake=WaitForMultipleObjects(3,waits,FALSE,INFINITE);
        if(wake==WAIT_OBJECT_0)break;
        if(wake!=WAIT_OBJECT_0+1&&wake!=WAIT_OBJECT_0+2){console_fail(c,GetLastError());break;}
        if(!InterlockedCompareExchange(&c->connectedNotified,0,0))continue;
        console_deliver_aux(c);
        const exhv_frame* frame=console_frame_next(c);
        if(frame){console_emit(c,7,(const BYTE*)frame,sizeof(*frame),frame->width,frame->height);exhv_frame_release((void*)frame);}
    }return 0;
}
static BOOL input_valid(UINT32 kind,const BYTE* b,UINT32 n) {
    if(kind==6)return n==0;
    if(!b)return FALSE;
    switch(kind){
    case 1:return n==4&&get16(b)>0&&get16(b)<=255&&b[2]<=1&&b[3]<=1;
    case 2:{if(n!=8)return FALSE;UINT16 buttons=get16(b+4);INT16 wheel=(INT16)get16(b+6);return !(buttons&~15)&&((buttons&7)==0||(buttons&7)==1||(buttons&7)==2||(buttons&7)==4)&&buttons!=8&&(!wheel||buttons==0)&&wheel>=-255&&wheel<=255;}
    case 3:return n==12&&dimensions(get32(b),get32(b+4))&&get32(b+8)>=100&&get32(b+8)<=500;
    case 4:return console_clip_valid(b,n);
    case 11:case 12:case 13:return console_file_input_valid(kind,b,n);
    case 14:return n==4;
    case 15:return n==4&&get32(b)<=1;
    case 5:return n==4&&!(get32(b)&~15u);
    case 7:return console_audio_input_valid(b,n);
    case 8:return n==4&&get32(b)<=1u;
    case 9:return n==4&&get16(b)!=0&&b[2]<=1&&b[3]==0;
    case 10:{if(n!=8)return FALSE;UINT16 buttons=get16(b+4);INT16 wheel=(INT16)get16(b+6);return !(buttons&~15)&&((buttons&7)==0||(buttons&7)==1||(buttons&7)==2||(buttons&7)==4)&&buttons!=8&&(!wheel||buttons==0)&&wheel>=-255&&wheel<=255;}
    case 20:case 21:case 22:case 23:return console_rail_input_valid(kind,b,n);
    default:return FALSE;
    }
}
static BOOL pure_mouse_move(UINT32 kind,const BYTE* data,UINT32 size) {
    return (kind==2||kind==10)&&size==8&&!(get16(data+4)&7)&&(INT16)get16(data+6)==0;
}
static void add_mouse_delta(BYTE* queued,const BYTE* next) {
    INT32 sum=(INT16)get16(queued)+(INT16)get16(next);
    put16(queued,(UINT16)MAX(INT16_MIN,MIN(INT16_MAX,sum)));
}
int EXHV_CALL exhv_send(void* handle,UINT32 kind,const BYTE* b,UINT32 n) {
    ConsoleContext* c=handle;if(!c||!input_valid(kind,b,n)||WaitForSingleObject(c->stop,0)==WAIT_OBJECT_0)return 0;
    if(kind==15){
        if(!c->enhanced)return 0;
        InterlockedExchange(&c->receiveFileLists,(LONG)get32(b));
        return 1;
    }
    if(kind==8){
        LONG enabled=get32(b)!=0?1:0;
        InterlockedExchange(&c->nativeCursor,enabled);
        if(enabled){EnterCriticalSection(&c->outputGate);c->cursorEmitPending=TRUE;LeaveCriticalSection(&c->outputGate);SetEvent(c->outputReady);}
        return 1;
    }
    if(!InterlockedCompareExchange(&c->connected,0,0))return 0;
    if(kind==7)return console_audio_send(c,b,n)?1:0;
    // A response completes a previously reserved request slot. Send it directly through
    // the synchronized cliprdr channel so a full input queue cannot strand that slot.
    if(kind==12 && c->enhanced){console_file_input(c,kind,b,n,0);return 1;}
    if((kind<=2||kind==6||kind==9||kind==10||kind==14)&&!InterlockedCompareExchange(&c->displayReady,0,0))return 0;
    if(kind==9&&(!c->enhanced||!freerdp_settings_get_bool(c->common.context.settings,FreeRDP_UnicodeInput)))return 0;
    if(kind==10&&(!c->enhanced||!freerdp_settings_get_bool(c->common.context.settings,FreeRDP_HasRelativeMouseEvent)))return 0;
    if(kind==2){EnterCriticalSection(&c->outputGate);BOOL inside=get16(b)<c->frameWidth&&get16(b+2)<c->frameHeight;LeaveCriticalSection(&c->outputGate);if(!inside)return 0;}
    if(kind==3&&(!c->enhanced||!InterlockedCompareExchange(&c->resizeReady,0,0)))return 0;
    if(kind>=20&&kind<=23&&(!c->railMode||!InterlockedCompareExchange(&c->railReady,0,0)))return 0;
    if(kind==4||(kind>=11&&kind<=14)){
        EnterCriticalSection(&c->clipGate);
        BOOL ready=c->enhanced&&c->clipReady&&(kind==4||(c->fileCaps&CB_STREAM_FILECLIP_ENABLED));
        if(kind==14)ready=ready&&console_clip_can_paste(c,get32(b));
        LeaveCriticalSection(&c->clipGate);if(!ready)return 0;
    }
    BOOL move=pure_mouse_move(kind,b,n);
    BYTE* copy=NULL;
    if(!move&&n){ // Keep large clipboard copies outside the input lock.
        copy=malloc(n);if(!copy)return 0;
        memcpy(copy,b,n);
    }
    EnterCriticalSection(&c->inputGate);
    if(WaitForSingleObject(c->stop,0)==WAIT_OBJECT_0){LeaveCriticalSection(&c->inputGate);free(copy);return 0;}
    if(move&&c->count){
        ConsoleInput* tail=&c->input[(c->head+c->count-1)%INPUT_COUNT];
        if(tail->kind==kind&&pure_mouse_move(tail->kind,tail->data,tail->size)){
            if(kind==2)memcpy(tail->data,b,8);
            else{
                add_mouse_delta(tail->data,b);
                add_mouse_delta(tail->data+2,b+2);
            }
            LeaveCriticalSection(&c->inputGate);SetEvent(c->inputReady);return 1;
        }
    }
    if(c->count==INPUT_COUNT||n>CLIP_LIMIT-c->inputBytes){LeaveCriticalSection(&c->inputGate);free(copy);return 0;}
    if(move){
        copy=malloc(8);
        if(!copy){LeaveCriticalSection(&c->inputGate);return 0;}
        memcpy(copy,b,8);
    }
    UINT32 revision=(kind==4||kind==11)?(UINT32)InterlockedIncrement(&c->clipboardRevision):0;
    unsigned i=(c->head+c->count)%INPUT_COUNT;c->input[i]=(ConsoleInput){kind,n,copy,revision};c->inputBytes+=n;c->count++;
    LeaveCriticalSection(&c->inputGate);SetEvent(c->inputReady);return 1;
}
static BOOL process_input(ConsoleContext* c) {
    if(!console_audio_process_input(c))return FALSE;
    for(;;){if(WaitForSingleObject(c->stop,0)==WAIT_OBJECT_0)return TRUE;ConsoleInput entry={0};EnterCriticalSection(&c->inputGate);if(!c->count){LeaveCriticalSection(&c->inputGate);return TRUE;}
        entry=c->input[c->head];memset(&c->input[c->head],0,sizeof(entry));c->head=(c->head+1)%INPUT_COUNT;c->count--;c->inputBytes-=entry.size;
        LeaveCriticalSection(&c->inputGate);
        BYTE* b=entry.data;BOOL ok=TRUE;rdpContext* ctx=&c->common.context;
        if(entry.kind==1){UINT16 flags=(b[2]?KBD_FLAGS_EXTENDED:0)|(b[3]?KBD_FLAGS_DOWN:KBD_FLAGS_RELEASE);ok=freerdp_input_send_keyboard_event(ctx->input,flags,get16(b));}
        else if(entry.kind==2){UINT16 x=get16(b),y=get16(b+2),buttons=get16(b+4);INT16 wheel=(INT16)get16(b+6);
            EnterCriticalSection(&c->outputGate);x=(UINT16)MIN(x,c->frameWidth-1);y=(UINT16)MIN(y,c->frameHeight-1);LeaveCriticalSection(&c->outputGate);console_cursor_position(c,x,y);
            UINT16 flags=PTR_FLAGS_MOVE;if(wheel)flags=PTR_FLAGS_WHEEL|((UINT16)wheel&0x01ff);else if(buttons&7)flags=((buttons&1)?PTR_FLAGS_BUTTON1:(buttons&2)?PTR_FLAGS_BUTTON2:PTR_FLAGS_BUTTON3)|((buttons&8)?PTR_FLAGS_DOWN:0);
            ok=freerdp_input_send_mouse_event(ctx->input,flags,x,y);
        }else if(entry.kind==10){
            if(freerdp_settings_get_bool(ctx->settings,FreeRDP_HasRelativeMouseEvent)){
                INT16 dx=(INT16)get16(b),dy=(INT16)get16(b+2);UINT16 buttons=get16(b+4);INT16 wheel=(INT16)get16(b+6);
                UINT16 flags=PTR_FLAGS_MOVE;if(wheel)flags=PTR_FLAGS_WHEEL|((UINT16)wheel&0x01ff);else if(buttons&7)flags=((buttons&1)?PTR_FLAGS_BUTTON1:(buttons&2)?PTR_FLAGS_BUTTON2:PTR_FLAGS_BUTTON3)|((buttons&8)?PTR_FLAGS_DOWN:0);
                ok=freerdp_input_send_rel_mouse_event(ctx->input,flags,dx,dy);
            }
        }else if(entry.kind==3){
            UINT resizeResult=ERROR_NOT_READY;
            EnterCriticalSection(&c->displayGate);
            if(c->disp){DISPLAY_CONTROL_MONITOR_LAYOUT m={0};m.Flags=1;m.Width=get32(b)&~1u;m.Height=get32(b+4);m.DesktopScaleFactor=get32(b+8);m.DeviceScaleFactor=100;
                m.PhysicalWidth=(UINT32)((UINT64)m.Width*2540/(96*m.DesktopScaleFactor));m.PhysicalHeight=(UINT32)((UINT64)m.Height*2540/(96*m.DesktopScaleFactor));
                // Resolution negotiation can fail independently of keyboard/graphics.
                resizeResult=c->disp->SendMonitorLayout(c->disp,1,&m);
            }
            LeaveCriticalSection(&c->displayGate);
            if(resizeResult!=CHANNEL_RC_OK)console_emit(c,6,NULL,0,3,resizeResult);
        }else if(entry.kind==4){(void)console_clip_set(c,b,entry.size,entry.revision);}
        else if(entry.kind==14){
            EnterCriticalSection(&c->clipGate);
            if(console_clip_can_paste(c,get32(b))){
                BOOL ctrl=freerdp_input_send_keyboard_event(ctx->input,KBD_FLAGS_DOWN,0x1d);
                BOOL v=ctrl && freerdp_input_send_keyboard_event(ctx->input,KBD_FLAGS_DOWN,0x2f);
                if(v)ok=freerdp_input_send_keyboard_event(ctx->input,KBD_FLAGS_RELEASE,0x2f);
                if(ctrl)ok=freerdp_input_send_keyboard_event(ctx->input,KBD_FLAGS_RELEASE,0x1d)&&ok;
                ok=ok&&v;
            }
            LeaveCriticalSection(&c->clipGate);
        }
        else if(entry.kind>=11&&entry.kind<=14){console_file_input(c,entry.kind,b,entry.size,entry.revision);}
        else if(entry.kind>=20&&entry.kind<=23){ok=console_rail_process_input(c,entry.kind,b,entry.size);}
        else if(entry.kind==5){ok=freerdp_input_send_focus_in_event(ctx->input,(UINT16)get32(b));}
        else if(entry.kind==6){ok=freerdp_input_send_keyboard_pause_event(ctx->input);}
        else if(entry.kind==9){
            if(freerdp_settings_get_bool(ctx->settings,FreeRDP_UnicodeInput)){
                UINT16 flags=b[2]?KBD_FLAGS_DOWN:KBD_FLAGS_RELEASE;
                ok=freerdp_input_send_unicode_keyboard_event(ctx->input,flags,get16(b));
            }
        }
        free(b);if(!ok)return FALSE;
    }
}
static BOOL begin_paint(rdpContext* ctx){ctx->gdi->primary->hdc->hwnd->invalid->null=TRUE;ctx->gdi->primary->hdc->hwnd->ninvalid=0;return TRUE;}
static BOOL end_paint(rdpContext* ctx){
    HGDI_WND hwnd=ctx->gdi->primary->hdc->hwnd;
    HGDI_RGN inv=hwnd->invalid;
    if(inv->null)return TRUE;
    INT32 w=(INT32)ctx->gdi->width,h=(INT32)ctx->gdi->height;
    INT32 bl=MAX(0,inv->x),bt=MAX(0,inv->y),br=MIN(w,inv->x+inv->w),bb=MIN(h,inv->y+inv->h);
    if(br<=bl||bb<=bt)return TRUE;
    if(hwnd->ninvalid>1&&hwnd->cinvalid){
        ConsoleRect stackRects[32];
        ConsoleRect* rects=stackRects;
        if((UINT32)hwnd->ninvalid>32)rects=malloc((size_t)hwnd->ninvalid*sizeof(*rects));
        if(rects){
            UINT32 count=0;
            for(INT32 i=0;i<hwnd->ninvalid;i++){
                if(hwnd->cinvalid[i].null)continue;
                INT32 l=MAX(0,hwnd->cinvalid[i].x),t=MAX(0,hwnd->cinvalid[i].y);
                INT32 r=MIN(w,hwnd->cinvalid[i].x+hwnd->cinvalid[i].w),b=MIN(h,hwnd->cinvalid[i].y+hwnd->cinvalid[i].h);
                if(r>l&&b>t){rects[count++]=(ConsoleRect){l,t,r,b};}
            }
            BOOL ok=console_frame_regions((ConsoleContext*)ctx,ctx->gdi->primary_buffer,
                ctx->gdi->width,ctx->gdi->height,ctx->gdi->stride,FALSE,rects,count,FALSE);
            if(rects!=stackRects)free(rects);
            return ok;
        }
    }
    return console_frame_region((ConsoleContext*)ctx,ctx->gdi->primary_buffer,ctx->gdi->width,ctx->gdi->height,ctx->gdi->stride,FALSE,bl,bt,br,bb,FALSE);
}
static BOOL desktop_resize(rdpContext* ctx){UINT32 w=freerdp_settings_get_uint32(ctx->settings,FreeRDP_DesktopWidth),h=freerdp_settings_get_uint32(ctx->settings,FreeRDP_DesktopHeight);return w&&h&&w<=8192&&h<=8192&&(UINT64)w*h*4<=CONSOLE_LIMIT-64&&gdi_resize(ctx->gdi,w,h);}
static void notify_login(ConsoleContext* c){
    if(InterlockedCompareExchange(&c->connectedNotified,0,0)&&InterlockedCompareExchange(&c->loginComplete,0,0)&&InterlockedCompareExchange(&c->loginNotified,1,0)==0)console_emit(c,2,NULL,0,0,0);
}
static void connection_ready(ConsoleContext* c){
    UINT32 caps=(c->enhanced&&freerdp_settings_get_bool(c->common.context.settings,FreeRDP_HasRelativeMouseEvent))?1u:0u;
    InterlockedExchange(&c->connected,TRUE);console_emit(c,1,NULL,0,caps,0);
    // Input may be accepted from Connected itself. Other notifications wait
    // until that callback returns, including logon received during activation.
    InterlockedExchange(&c->connectedNotified,TRUE);notify_login(c);SetEvent(c->outputReady);
}
static BOOL save_session_info(rdpContext* ctx,UINT32 type,const void* data){
    ConsoleContext* c=(ConsoleContext*)ctx;BOOL result=!c->previousSaveSessionInfo||c->previousSaveSessionInfo(ctx,type,data);
    // MS-RDPBCGR logon notification, not mere graphics activation/login screen.
    if(result&&type<=2){InterlockedExchange(&c->loginComplete,TRUE);notify_login(c);}
    return result;
}
static UINT32 advertised_gfx_flags(UINT32 version, UINT32 flags, BOOL thinClient) {
    // The 8.1 AVC encoder can disconnect on a later resize beyond 2048 pixels.
    // Negotiate Progressive from the start, even for a small initial window.
    if (version == RDPGFX_CAPVERSION_81)
        return RDPGFX_CAPS_FLAG_SMALL_CACHE;
    if (thinClient && version >= RDPGFX_CAPVERSION_103 && version <= RDPGFX_CAPVERSION_115 &&
        !(flags & RDPGFX_CAPS_FLAG_AVC_DISABLED))
        flags |= RDPGFX_CAPS_FLAG_AVC_THINCLIENT;
    return flags;
}

UINT console_advertise_gfx_caps(ConsoleContext* c,RdpgfxClientContext* gfx,const RDPGFX_CAPS_ADVERTISE_PDU* pdu) {
    if (!c || !c->sendGfxCaps || !pdu) return ERROR_INVALID_PARAMETER;
    const BOOL thinClient = freerdp_settings_get_bool(c->common.context.settings,FreeRDP_GfxThinClient) &&
        freerdp_settings_get_bool(c->common.context.settings,FreeRDP_GfxAVC444);
    for (UINT16 i = 0; i < pdu->capsSetCount; i++) {
        RDPGFX_CAPSET* cap = &pdu->capsSets[i];
        cap->flags = advertised_gfx_flags(cap->version, cap->flags, thinClient);
    }
    return c->sendGfxCaps(gfx,pdu);
}

UINT console_confirm_gfx_caps(ConsoleContext* c,RdpgfxClientContext* gfx,const RDPGFX_CAPS_CONFIRM_PDU* pdu) {
    if (!c || !pdu) return ERROR_INVALID_PARAMETER;
    UINT result = c->confirmGfxCaps ? c->confirmGfxCaps(gfx,pdu) : CHANNEL_RC_OK;
    if (result == CHANNEL_RC_OK)
        console_emit(c,17,NULL,0,gfx->ConfirmedCaps.version,0);
    return result;
}

static UINT gdi_confirm_caps(RdpgfxClientContext* gfx,const RDPGFX_CAPS_CONFIRM_PDU* pdu) {
    rdpGdi* gdi = gfx->custom;
    return console_confirm_gfx_caps(gdi ? (ConsoleContext*)gdi->context : NULL,gfx,pdu);
}

static UINT gdi_advertise_caps(RdpgfxClientContext* gfx,const RDPGFX_CAPS_ADVERTISE_PDU* pdu) {
    rdpGdi* gdi = gfx->custom;
    return console_advertise_gfx_caps(gdi ? (ConsoleContext*)gdi->context : NULL,gfx,pdu);
}

// MS-RDPBCGR TS_LOGON_ERRORS_INFO. For LOGON_MSG_* notifications 'data' is a
// session ID, not a password result. Never turn session contention into a retry.
static UINT32 rail_logon_failure(UINT32 data,UINT32 type){
    if(type==ERROR_CODE_ACCESS_DENIED)return FREERDP_ERROR_CONNECT_ACCESS_DENIED;
    if(type==LOGON_MSG_NO_PERMISSION)return FREERDP_ERROR_CONNECT_LOGON_TYPE_NOT_GRANTED;
    if(type>=LOGON_MSG_SESSION_BUSY_OPTIONS)return 0;
    switch(data){
    case LOGON_FAILED_BAD_PASSWORD:return FREERDP_ERROR_CONNECT_LOGON_FAILURE;
    case LOGON_FAILED_UPDATE_PASSWORD:return FREERDP_ERROR_CONNECT_PASSWORD_MUST_CHANGE;
    case LOGON_FAILED_OTHER:return FREERDP_ERROR_CONNECT_ACCOUNT_RESTRICTION;
    default:return 0;
    }
}
static int rail_logon_error(freerdp* instance,UINT32 data,UINT32 type){
    ConsoleContext* c=instance?(ConsoleContext*)instance->context:NULL;
    if(!c||!c->railMode||InterlockedCompareExchange(&c->loginComplete,0,0)||
       InterlockedCompareExchange(&c->railReady,0,0))return 1;
    UINT32 error=rail_logon_failure(data,type);
    if(!error)return 1;
    // End this attempt before the desktop host opens a fresh native prompt.
    console_fail(c,error);
    return -1;
}
static void channel_connected(void* context,const ChannelConnectedEventArgs* e){ConsoleContext* c=context;if(strcmp(e->name,DISP_DVC_CHANNEL_NAME)==0){EnterCriticalSection(&c->displayGate);c->disp=e->pInterface;InterlockedExchange(&c->resizeReady,TRUE);LeaveCriticalSection(&c->displayGate);}
    if(c->enhanced&&strcmp(e->name,CLIPRDR_SVC_CHANNEL_NAME)==0)console_clip_connect(c,e->pInterface);
    if(c->railMode&&strcmp(e->name,RAIL_SVC_CHANNEL_NAME)==0){console_rail_connect(c,(RailClientContext*)e->pInterface);return;}
    if(c->gfx&&strcmp(e->name,RDPGFX_DVC_CHANNEL_NAME)==0){console_gfx_connect(c,(RdpgfxClientContext*)e->pInterface);return;}
    freerdp_client_OnChannelConnectedEventHandler(&c->common,e);
    if(strcmp(e->name,RDPGFX_DVC_CHANNEL_NAME)==0 && e->pInterface){
        RdpgfxClientContext* gfx=e->pInterface;
        c->sendGfxCaps=gfx->CapsAdvertise;
        gfx->CapsAdvertise=gdi_advertise_caps;
        c->confirmGfxCaps=gfx->CapsConfirm;
        gfx->CapsConfirm=gdi_confirm_caps;
    }
}
static void channel_disconnected(void* context,const ChannelDisconnectedEventArgs* e){ConsoleContext* c=context;if(strcmp(e->name,DISP_DVC_CHANNEL_NAME)==0){EnterCriticalSection(&c->displayGate);c->disp=NULL;InterlockedExchange(&c->resizeReady,FALSE);LeaveCriticalSection(&c->displayGate);}
    if(strcmp(e->name,CLIPRDR_SVC_CHANNEL_NAME)==0)console_clip_disconnect(c);
    if(c->railMode&&strcmp(e->name,RAIL_SVC_CHANNEL_NAME)==0){console_rail_disconnect(c,(RailClientContext*)e->pInterface);return;}
    if(c->gfx&&strcmp(e->name,RDPGFX_DVC_CHANNEL_NAME)==0){console_gfx_disconnect(c,(RdpgfxClientContext*)e->pInterface);return;}
    if (strcmp(e->name,RDPGFX_DVC_CHANNEL_NAME)==0 && e->pInterface) {
        RdpgfxClientContext* gfx=e->pInterface;
        if (gfx->CapsAdvertise == gdi_advertise_caps)
            gfx->CapsAdvertise = c->sendGfxCaps;
        if (gfx->CapsConfirm == gdi_confirm_caps)
            gfx->CapsConfirm = c->confirmGfxCaps;
    }
    freerdp_client_OnChannelDisconnectedEventHandler(&c->common,e);
}
static BOOL pre_connect(freerdp* i){
    return PubSub_SubscribeChannelConnected(i->context->pubSub,channel_connected)>=0&&PubSub_SubscribeChannelDisconnected(i->context->pubSub,channel_disconnected)>=0&&freerdp_client_load_addins(i->context->channels,i->context->settings);
}
static BOOL post_connect(freerdp* i){
    if(!vmms_peer(TRUE)||!gdi_init(i,PIXEL_FORMAT_BGRA32))return FALSE;
    i->context->update->BeginPaint=begin_paint;i->context->update->EndPaint=end_paint;i->context->update->DesktopResize=desktop_resize;
    console_rail_register_window_orders((ConsoleContext*)i->context,i->context);
    register_pointer(i->context);return TRUE;
}
static void post_disconnect(freerdp* i){ConsoleContext* c=(ConsoleContext*)i->context;InterlockedExchange(&c->connected,FALSE);console_audio_disconnect(c);gdi_free(i);}
static DWORD verify_certificate(freerdp* i,const char* host,UINT16 port,const char* cn,const char* subject,const char* issuer,const char* fp,DWORD flags){
    (void)i;(void)cn;(void)subject;(void)issuer;(void)fp;return host&&strcmp(host,"127.0.0.1")==0&&port==2179&&!(flags&(VERIFY_CERT_FLAG_GATEWAY|VERIFY_CERT_FLAG_REDIRECT))&&vmms_peer(TRUE)?2:0;
}
static int verify_x509(freerdp* i,const BYTE* data,size_t length,const char* host,UINT16 port,DWORD flags){
    if(!data||!length)return 0;
    return (int)verify_certificate(i,host,port,NULL,NULL,NULL,NULL,flags);
}
static SSIZE_T no_retry(freerdp* i,const char* what,size_t current,void* user){(void)i;(void)what;(void)current;(void)user;return -1;}
static BOOL authenticate(freerdp* i,char** user,char** password,char** domain,rdp_auth_reason reason){(void)i;(void)user;(void)password;(void)domain;(void)reason;return TRUE;}
static BOOL client_new(freerdp* i,rdpContext* ctx){
    i->LoadChannels=freerdp_client_load_channels;
    ((ConsoleContext*)ctx)->previousSaveSessionInfo=client_common_save_session_info;ctx->update->SaveSessionInfo=save_session_info;
    i->PreConnect=pre_connect;i->PostConnect=post_connect;i->PostDisconnect=post_disconnect;i->VerifyCertificateEx=verify_certificate;i->VerifyX509Certificate=verify_x509;i->VerifyChangedCertificateEx=NULL;i->RetryDialog=no_retry;i->AuthenticateEx=authenticate;return TRUE;
}
static PVIRTUALCHANNELENTRY addin(LPCSTR name,LPCSTR subsystem,LPCSTR type,DWORD flags){
    if(strcmp(name,"exhv-fbr")==0&&(flags&FREERDP_ADDIN_CHANNEL_DYNAMIC))return (PVIRTUALCHANNELENTRY)console_fbr_entry;
    if(strcmp(name,RDPSND_CHANNEL_NAME)==0&&subsystem&&strcmp(subsystem,"exhv-audio")==0)return (PVIRTUALCHANNELENTRY)console_rdpsnd_entry;
    if(strcmp(name,AUDIN_CHANNEL_NAME)==0&&subsystem&&strcmp(subsystem,"exhv-audio")==0)return (PVIRTUALCHANNELENTRY)console_audin_entry;
    return freerdp_channels_load_static_addin_entry(name,subsystem,type,flags);
}
static INIT_ONCE h264ProbeOnce=INIT_ONCE_STATIC_INIT;
static volatile LONG h264MfSupported=0;
static volatile LONG h264ForceDisable=0;
static volatile LONG gfxForceDisable=0;
static volatile LONG hevcForceDisable=0;
static DWORD WINAPI h264_probe_thread(void* param){
    BOOL* supported=(BOOL*)param;
    // FreeRDP's MediaFoundation H.264 decoder initializes STA COM and unconditionally calls
    // CoUninitialize() on teardown even on RPC_E_CHANGED_MODE. Isolate the probe on a
    // dedicated Win32 thread so the caller thread's COM apartment state is never altered.
    H264_CONTEXT* h264=h264_context_new(FALSE);
    if(h264){
        *supported=h264_context_reset(h264,64,64);
        h264_context_free(h264);
    }
    return 0;
}
static BOOL CALLBACK probe_h264_once(PINIT_ONCE once,PVOID parameter,PVOID* context){
    (void)once;(void)parameter;(void)context;
    BOOL supported=FALSE;
    HANDLE thread=CreateThread(NULL,0,h264_probe_thread,&supported,0,NULL);
    if(thread){
        WaitForSingleObject(thread,INFINITE);
        CloseHandle(thread);
    }
    InterlockedExchange(&h264MfSupported,supported?1:0);
    return TRUE;
}
static BOOL h264_available(void){
    if(InterlockedCompareExchange(&h264ForceDisable,0,0))return FALSE;
    if(!InitOnceExecuteOnce(&h264ProbeOnce,probe_h264_once,NULL,NULL))return FALSE;
    return InterlockedCompareExchange(&h264MfSupported,0,0)!=0;
}
static INIT_ONCE initializeOnce=INIT_ONCE_STATIC_INIT;
static BOOL CALLBACK initialize_library(PINIT_ONCE once,PVOID parameter,PVOID* context){
    (void)once;(void)parameter;(void)context;WSADATA data={0};
    // The stock Windows/SDL clients own this initialization. A headless library
    // must do it too; a numeric getaddrinfo still requires initialized Winsock.
    if(WSAStartup(MAKEWORD(2,2),&data)!=0)return FALSE;
    if(data.wVersion!=MAKEWORD(2,2)||freerdp_register_addin_provider(addin,0)<0){WSACleanup();return FALSE;}
    // The successful reference is process-owned alongside the pinned libraries.
    // Individual console teardown must not deinitialize other connections.
    return TRUE;
}
static BOOL valid_guid(const char* id){if(!id||strlen(id)!=36)return FALSE;for(unsigned i=0;i<36;i++){char v=id[i];if(i==8||i==13||i==18||i==23){if(v!='-')return FALSE;}else if(!((v>='0'&&v<='9')||(v>='a'&&v<='f')||(v>='A'&&v<='F')))return FALSE;}return strcmp(id,"00000000-0000-0000-0000-000000000000")!=0;}
static BOOL local_product_id(char* result,size_t capacity){
    WCHAR value[32]={0};DWORD bytes=sizeof(value);
    if(RegGetValueW(HKEY_LOCAL_MACHINE,L"SYSTEM\\CurrentControlSet\\Control\\Terminal Server",L"InstanceID",RRF_RT_REG_SZ,NULL,value,&bytes)!=ERROR_SUCCESS||bytes!=sizeof(value)||value[31]!=0||wcslen(value)!=31)return FALSE;
    return WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,value,-1,result,(int)capacity,NULL,NULL)>0;
}
static void* create_connection(const char* id,UINT32 enhanced,UINT32 w,UINT32 h,UINT32 scale,UINT32 timeout,
    BOOL railMode,const char* domain,const char* username,const char* password,const char* program,const char* arguments,
    exhv_callback callback,void* user){
    BOOL isEnhanced=(enhanced&EXHV_SESSION_ENHANCED)!=0;
    BOOL allowClipboard=isEnhanced&&(enhanced&EXHV_SESSION_NO_CLIPBOARD)==0;
    BOOL allowAudioOutput=isEnhanced&&(enhanced&EXHV_SESSION_NO_AUDIO_OUTPUT)==0;
    BOOL allowAudioInput=isEnhanced&&(enhanced&EXHV_SESSION_NO_AUDIO_INPUT)==0;
    UINT32 qualityMode=(enhanced&EXHV_SESSION_QUALITY_MASK)>>EXHV_SESSION_QUALITY_SHIFT;
    if(railMode&&!isEnhanced)return NULL;
    if(!valid_guid(id)||(enhanced&~EXHV_SESSION_MASK)||qualityMode>2u||(!isEnhanced&&enhanced!=0u)||!dimensions(w,h)||scale<100||scale>500||!timeout||timeout>120000||!callback||!InitOnceExecuteOnce(&initializeOnce,initialize_library,NULL,NULL))return NULL;
    // The CLI client_context_new helper overwrites the process addin provider
    // on every call. Use the core allocator so concurrent console creation can
    // never replace our FBR provider while another connection loads its DVCs.
    freerdp* instance=freerdp_new();if(!instance)return NULL;
    instance->ContextSize=sizeof(ConsoleContext);instance->ContextNew=client_new;
    if(!freerdp_context_new(instance)){freerdp_free(instance);return NULL;}
    rdpContext* ctx=instance->context;ConsoleContext* c=(ConsoleContext*)ctx;
    c->callback=callback;c->user=user;c->enhanced=isEnhanced;c->railMode=railMode;c->stop=CreateEventW(NULL,TRUE,FALSE,NULL);c->outputReady=CreateEventW(NULL,FALSE,FALSE,NULL);c->inputReady=CreateEventW(NULL,FALSE,FALSE,NULL);
    InitializeCriticalSection(&c->outputGate);InitializeCriticalSection(&c->inputGate);InitializeCriticalSection(&c->clipGate);InitializeCriticalSection(&c->displayGate);InitializeCriticalSection(&c->railGate);console_audio_init(c);
    if(!console_frames_init(c)){exhv_destroy(c);return NULL;}
    char pcb[80];snprintf(pcb,sizeof(pcb),"%s%s",id,isEnhanced?";EnhancedMode=1":"");rdpSettings* s=ctx->settings;BOOL ok=TRUE;
#define SET_BOOL(k,v) ok=freerdp_settings_set_bool(s,FreeRDP_##k,v)&&ok
#define SET_INT(k,v) ok=freerdp_settings_set_uint32(s,FreeRDP_##k,v)&&ok
#define SET_STR(k,v) ok=freerdp_settings_set_string(s,FreeRDP_##k,v)&&ok
    SET_STR(ServerHostname,"127.0.0.1");SET_INT(ServerPort,2179);SET_STR(PreconnectionBlob,pcb);SET_BOOL(VmConnectMode,TRUE);SET_BOOL(SendPreconnectionPdu,TRUE);
    // VMMS offers local FBR only when clientDigProductId matches this host's
    // Terminal Server identity. Merely connecting to loopback is insufficient.
    char productId[128];if(local_product_id(productId,sizeof(productId)))SET_STR(ClientProductId,productId);else ok=FALSE;
    // VMMS is always local; never inherit a host application's HTTPS proxy.
    SET_INT(ProxyType,PROXY_TYPE_IGNORE);
    BOOL hasGuestCreds=railMode&&username&&username[0];
    SET_BOOL(NegotiateSecurityLayer,FALSE);SET_BOOL(NlaSecurity,TRUE);SET_BOOL(TlsSecurity,FALSE);SET_BOOL(RdpSecurity,FALSE);SET_BOOL(DisableCredentialsDelegation,!hasGuestCreds);
    if(hasGuestCreds){
        SET_BOOL(AutoLogonEnabled,TRUE);
        if(domain&&domain[0])SET_STR(Domain,domain);
        SET_STR(Username,username);
        if(password&&password[0])SET_STR(Password,password);
    }
    // VMMS uses HYBRID, not HYBRID_EX's additional Early User Authorization PDU.
    SET_BOOL(ExtSecurity,FALSE);
    SET_STR(AuthenticationServiceClass,"Microsoft Virtual Console Service");SET_BOOL(AutoReconnectionEnabled,FALSE);SET_BOOL(CertificateCallbackPreferPEM,TRUE);
    SET_BOOL(ExternalCertificateManagement,TRUE);SET_BOOL(IgnoreCertificate,FALSE);SET_BOOL(UseCommonStdioCallbacks,FALSE);
    BOOL allowVideoCodec=isEnhanced&&qualityMode!=2u;
    BOOL useThinClient=isEnhanced&&qualityMode==0u;
    BOOL useH264=allowVideoCodec&&h264_available();
    BOOL useD3D11Gfx=isEnhanced&&!InterlockedCompareExchange(&gfxForceDisable,0,0)&&console_gfx_init(c);
    BOOL useHevc=isEnhanced&&qualityMode==0u&&useD3D11Gfx&&!InterlockedCompareExchange(&hevcForceDisable,0,0)&&console_gfx_supports_hevc(c);
    BOOL useAvcMm=isEnhanced&&qualityMode==1u&&useH264;
    SET_INT(DesktopWidth,w);SET_INT(DesktopHeight,h);SET_INT(DesktopScaleFactor,scale);SET_INT(DeviceScaleFactor,100);SET_INT(TcpConnectTimeout,timeout);SET_INT(ColorDepth,32);
    SET_BOOL(SoftwareGdi,!useD3D11Gfx);SET_BOOL(SupportGraphicsPipeline,TRUE);
    // Quality mode 0 (FrameRate): pair ThinClient with H.264/HEVC for full-screen video (Avc444FullScreenProfile / HEVC420).
    // Quality mode 1 (Balanced): disable ThinClient and HEVC420, enable AVC mixed mode so static text uses ClearCodec alongside AVC video.
    // Quality mode 2 (Quality): disable lossy H.264/HEVC video codecs so Windows delivers ClearCodec + Progressive lossless refinement.
    SET_BOOL(GfxThinClient,useThinClient&&useH264);SET_BOOL(GfxSmallCache,FALSE);
    SET_BOOL(GfxProgressive,TRUE);SET_BOOL(GfxProgressiveV2,TRUE);
    SET_BOOL(GfxH264,useH264);SET_BOOL(GfxAVC444,useH264);SET_BOOL(GfxAVC444v2,useH264);
    SET_BOOL(GfxCodecHEVC,useHevc);
    SET_BOOL(GfxCodecAVCMM,useAvcMm);
    SET_BOOL(GfxSendQoeAck,TRUE);SET_BOOL(GfxSuspendFrameAck,FALSE);SET_INT(FrameAcknowledge,2);
    SET_INT(ConnectionType,CONNECTION_TYPE_LAN);
    SET_BOOL(RemoteFxCodec,TRUE);
    SET_BOOL(AllowDesktopComposition,isEnhanced);SET_BOOL(DisableFullWindowDrag,!isEnhanced);SET_BOOL(DisableMenuAnims,!isEnhanced);
    SET_BOOL(DisableThemes,FALSE);SET_BOOL(DisableWallpaper,railMode);
    SET_BOOL(DynamicResolutionUpdate,isEnhanced&&!railMode);SET_BOOL(RedirectClipboard,allowClipboard);SET_BOOL(LogonNotify,TRUE);SET_BOOL(AllowFontSmoothing,TRUE);
    if(railMode){
        instance->LogonErrorInfo=rail_logon_error;
        SET_BOOL(RemoteApplicationMode,TRUE);
        // Only our GFX backend delivers per-window surfaces. GDI needs classic RAIL.
        SET_BOOL(HiDefRemoteApp,useD3D11Gfx);
        SET_BOOL(RemoteAppLanguageBarSupported,FALSE);
        SET_BOOL(Workarea,TRUE);
        SET_STR(AlternateShell,"rdpinit.exe");
        if(program&&program[0]){
            SET_STR(RemoteApplicationProgram,program);
            if(arguments&&arguments[0])SET_STR(RemoteApplicationCmdLine,arguments);
        }
    }
    // Match mstscax.dll client OS identification (Windows / Windows NT, RdpCoreTS Event 169).
    SET_INT(OsMajorType,OSMAJORTYPE_WINDOWS);SET_INT(OsMinorType,OSMINORTYPE_WINDOWS_NT);
    // Enable RDP8 bandwidth auto-detection for enhanced sessions so TermService detects real
    // VMBus throughput (~102400+ kbps) instead of clamping to 10 Mbps (FreeRDP 3.34.2 includes
    // headerLength in bandwidthMeasureByteCount). Basic VMConnect sessions skip probing.
    SET_BOOL(NetworkAutoDetect,isEnhanced);SET_BOOL(SupportHeartbeatPdu,isEnhanced);SET_BOOL(SupportMultitransport,FALSE);SET_BOOL(DeviceRedirection,FALSE);
    SET_BOOL(RedirectDrives,FALSE);SET_BOOL(RedirectHomeDrive,FALSE);SET_BOOL(RedirectSerialPorts,FALSE);SET_BOOL(RedirectSmartCards,FALSE);SET_BOOL(RedirectPrinters,FALSE);
    SET_BOOL(AudioPlayback,allowAudioOutput);SET_BOOL(AudioCapture,allowAudioInput);
    // In this headless client GrabMouse only enables remote pointer-position
    // callbacks; no native window or host mouse capture exists.
    SET_BOOL(GrabMouse,TRUE);
    SET_BOOL(HasRelativeMouseEvent,isEnhanced);
    char systemPath[MAX_PATH+32];UINT length=GetSystemDirectoryA(systemPath,MAX_PATH);if(!length||length>=MAX_PATH)ok=FALSE;else{strcat(systemPath,"\\secur32.dll");SET_STR(SspiModule,systemPath);}
    const char* fbr[]={"exhv-fbr"};const char* gfx[]={"rdpgfx"};const char* disp[]={"disp"};const char* clip[]={"cliprdr"};
    const char* rail[]={RAIL_SVC_CHANNEL_NAME};
    const char* snd[]={"rdpsnd","sys:exhv-audio","latency:200"};const char* mic[]={"audin","sys:exhv-audio"};
    ok=freerdp_client_add_dynamic_channel(s,1,fbr)&&freerdp_client_add_dynamic_channel(s,1,gfx)&&ok;
    if(isEnhanced&&!railMode)ok=freerdp_client_add_dynamic_channel(s,1,disp)&&ok;
    if(railMode)ok=freerdp_client_add_static_channel(s,1,rail)&&ok;
    if(allowClipboard)ok=freerdp_client_add_static_channel(s,1,clip)&&ok;
    if(allowAudioOutput)ok=freerdp_client_add_static_channel(s,3,snd)&&freerdp_client_add_dynamic_channel(s,3,snd)&&ok;
    if(allowAudioInput)ok=freerdp_client_add_dynamic_channel(s,2,mic)&&ok;
#undef SET_BOOL
#undef SET_INT
#undef SET_STR
    if(!ok||!c->stop||!c->inputReady||!c->outputReady){exhv_destroy(c);return NULL;}return c;
}
void* EXHV_CALL exhv_create(const char* id,UINT32 enhanced,UINT32 w,UINT32 h,UINT32 scale,UINT32 timeout,exhv_callback callback,void* user){
    return create_connection(id,enhanced,w,h,scale,timeout,FALSE,NULL,NULL,NULL,NULL,NULL,callback,user);
}
void* EXHV_CALL exhv_create_rail(const char* id,UINT32 enhanced,UINT32 w,UINT32 h,UINT32 scale,UINT32 timeout,
    const char* domain,const char* username,const char* password,const char* program,const char* arguments,
    exhv_callback callback,void* user){
    return create_connection(id,enhanced,w,h,scale,timeout,TRUE,domain,username,password,program,arguments,callback,user);
}
UINT32 EXHV_CALL exhv_run(void* handle){ConsoleContext* c=handle;if(!c||InterlockedCompareExchange(&c->runStarted,1,0))return ERROR_INVALID_PARAMETER;rdpContext* ctx=&c->common.context;UINT32 result=0;
    if(WaitForSingleObject(c->stop,0)==WAIT_OBJECT_0)goto cleanup;
    c->outputThread=CreateThread(NULL,0,output_thread,c,0,NULL);if(!c->outputThread){result=GetLastError();goto cleanup;}
    if(!vmms_peer(FALSE)){result=ERROR_ACCESS_DENIED;goto cleanup;}
    if(WaitForSingleObject(c->stop,0)==WAIT_OBJECT_0)goto cleanup;
    if(!freerdp_connect(ctx->instance)){result=freerdp_get_last_error(ctx);if(!result)result=ERROR_CONNECTION_ABORTED;goto cleanup;}
    connection_ready(c);
    while(!freerdp_shall_disconnect_context(ctx)){
        HANDLE events[MAXIMUM_WAIT_OBJECTS];events[0]=c->stop;events[1]=c->inputReady;DWORD count=freerdp_get_event_handles(ctx,events+2,MAXIMUM_WAIT_OBJECTS-2);if(!count){result=ERROR_INVALID_HANDLE;break;}
        DWORD r=WaitForMultipleObjects(count+2,events,FALSE,console_clip_wait_timeout(c,GetTickCount64()));if(r==WAIT_OBJECT_0)break;
        if(r==WAIT_FAILED||!process_input(c)||!freerdp_check_event_handles(ctx)){result=freerdp_get_last_error(ctx);if(!result)result=ERROR_CONNECTION_ABORTED;break;}
    }
cleanup:
    if(!result)result=freerdp_get_last_error(ctx);
    result=final_error(c,result);
    SetEvent(c->stop);InterlockedExchange(&c->connected,FALSE);freerdp_abort_connect_context(ctx);freerdp_disconnect(ctx->instance);
    if(c->outputThread){WaitForSingleObject(c->outputThread,INFINITE);CloseHandle(c->outputThread);c->outputThread=NULL;}
    result=final_error(c,result);InterlockedExchange(&c->runFinished,TRUE);return result;
}
void EXHV_CALL exhv_stop(void* handle){ConsoleContext* c=handle;if(!c)return;InterlockedExchange(&c->callerStop,TRUE);SetEvent(c->stop);freerdp_abort_connect_context(&c->common.context);}
void EXHV_CALL exhv_destroy(void* handle){ConsoleContext* c=handle;if(!c)return;exhv_stop(c);if(c->runStarted&&!c->runFinished)return;
    for(unsigned i=0;i<INPUT_COUNT;i++)free(c->input[i].data);console_gfx_free(c);console_frames_free(c);free(c->pendingClipboard);console_clip_free(c);console_audio_free(c);
    if(c->stop)CloseHandle(c->stop);if(c->inputReady)CloseHandle(c->inputReady);if(c->outputReady)CloseHandle(c->outputReady);
    DeleteCriticalSection(&c->inputGate);DeleteCriticalSection(&c->outputGate);DeleteCriticalSection(&c->clipGate);DeleteCriticalSection(&c->displayGate);DeleteCriticalSection(&c->railGate);if(c->audioInit){DeleteCriticalSection(&c->audioGate);c->audioInit=FALSE;}
    freerdp* instance=c->common.context.instance;freerdp_context_free(instance);freerdp_free(instance);
}
static void EXHV_CALL selftest_callback(UINT32 kind,const BYTE* data,UINT32 length,UINT32 a,UINT32 b,void* user){(void)kind;(void)data;(void)length;(void)a;(void)b;(void)user;}
typedef struct {UINT32 count,kinds[8];} EventTest;
static void EXHV_CALL event_test_callback(UINT32 kind,const BYTE* data,UINT32 length,UINT32 a,UINT32 b,void* user){
    (void)data;(void)length;(void)a;(void)b;EventTest* test=user;if(test->count<8)test->kinds[test->count]=kind;test->count++;
}
typedef struct {
    HANDLE entered,release,second;
    volatile LONG count,invalid;
    BYTE firstValue,secondValue;
} FrameOutputTest;
static void EXHV_CALL frame_test_callback(UINT32 kind,const BYTE* data,UINT32 length,UINT32 w,UINT32 h,void* user){
    if(kind!=7)return;
    FrameOutputTest* test=user;
    if(!data||length!=sizeof(exhv_frame)||w!=2||h!=2){InterlockedExchange(&test->invalid,TRUE);return;}
    const exhv_frame* frame=(const exhv_frame*)data;const BYTE* pixels=frame->pixels;
    if(frame->size!=64||frame->byteLength!=16||frame->stride!=8){InterlockedExchange(&test->invalid,TRUE);return;}
    for(UINT32 i=3;i<frame->byteLength;i+=4)if(pixels[i]!=255)InterlockedExchange(&test->invalid,TRUE);
    LONG index=InterlockedIncrement(&test->count);
    if(index==1){
        test->firstValue=pixels[0];SetEvent(test->entered);
        WaitForSingleObject(test->release,INFINITE);
        // Replacing latest must not invalidate a callback's borrowed snapshot.
        if(pixels[0]!=test->firstValue)InterlockedExchange(&test->invalid,TRUE);
    }else if(index==2){test->secondValue=pixels[0];SetEvent(test->second);}
    else InterlockedExchange(&test->invalid,TRUE);
}
static UINT32 frame_output_selftest(void){
    UINT32 result=0;ConsoleContext c={0};FrameOutputTest test={0};HANDLE thread=NULL;
    InitializeCriticalSection(&c.outputGate);
    c.stop=CreateEventW(NULL,TRUE,FALSE,NULL);c.outputReady=CreateEventW(NULL,FALSE,FALSE,NULL);
    test.entered=CreateEventW(NULL,TRUE,FALSE,NULL);test.release=CreateEventW(NULL,TRUE,FALSE,NULL);test.second=CreateEventW(NULL,TRUE,FALSE,NULL);
    if(!c.stop||!c.outputReady||!test.entered||!test.release||!test.second||!console_frames_init(&c)){result=1;goto done;}
    BYTE pixels[16]={11,2,3,0,4,5,6,0,7,8,9,0,10,11,12,0};
    c.connectedNotified=TRUE;c.callback=frame_test_callback;c.user=&test;
    if(!console_frame(&c,pixels,2,2,8,FALSE)){result=8;goto done;}
    thread=CreateThread(NULL,0,output_thread,&c,0,NULL);
    if(!thread||WaitForSingleObject(test.entered,3000)!=WAIT_OBJECT_0){result=9;goto done;}
    // The consumer is deliberately blocked. Producers must still own their
    // snapshots, acquire outputGate, and coalesce several updates into latest.
    if(!TryEnterCriticalSection(&c.outputGate)){result=10;goto done;}
    LeaveCriticalSection(&c.outputGate);
    pixels[0]=31;if(!console_frame(&c,pixels,2,2,8,FALSE)){result=11;goto done;}
    pixels[0]=47;if(!console_frame(&c,pixels,2,2,8,FALSE)){result=12;goto done;}
    if(InterlockedCompareExchange(&test.count,0,0)!=1){result=13;goto done;}
    SetEvent(test.release);
    if(WaitForSingleObject(test.second,3000)!=WAIT_OBJECT_0||test.firstValue!=11||test.secondValue!=47||InterlockedCompareExchange(&test.invalid,0,0)){result=14;goto done;}
    SetEvent(c.stop);
    if(WaitForSingleObject(thread,3000)!=WAIT_OBJECT_0||InterlockedCompareExchange(&test.count,0,0)!=2){result=15;goto done;}
done:
    if(c.stop)SetEvent(c.stop);if(test.release)SetEvent(test.release);
    if(thread){WaitForSingleObject(thread,INFINITE);CloseHandle(thread);}
    console_frames_free(&c);
    if(c.stop)CloseHandle(c.stop);if(c.outputReady)CloseHandle(c.outputReady);
    if(test.entered)CloseHandle(test.entered);if(test.release)CloseHandle(test.release);if(test.second)CloseHandle(test.second);
    DeleteCriticalSection(&c.outputGate);return result;
}
static DWORD WINAPI h264_com_selftest_thread(void* param){
    UINT32* err=(UINT32*)param;
    HRESULT hrFirst=CoInitializeEx(NULL,COINIT_MULTITHREADED);
    if(hrFirst!=S_OK&&hrFirst!=S_FALSE){*err=76;return 0;}
    (void)h264_available();
    HRESULT hrAfter=CoInitializeEx(NULL,COINIT_MULTITHREADED);
    if(hrAfter!=S_FALSE)*err=77;
    if(hrAfter==S_OK||hrAfter==S_FALSE)CoUninitialize();
    CoUninitialize();
    return 0;
}
UINT32 EXHV_CALL exhv_selftest(void){
    const UINT32 avc = RDPGFX_CAPS_FLAG_AVC420_ENABLED;
    if (advertised_gfx_flags(RDPGFX_CAPVERSION_81, avc | RDPGFX_CAPS_FLAG_THINCLIENT, TRUE) != RDPGFX_CAPS_FLAG_SMALL_CACHE ||
        advertised_gfx_flags(RDPGFX_CAPVERSION_81, 0, FALSE) != RDPGFX_CAPS_FLAG_SMALL_CACHE ||
        advertised_gfx_flags(RDPGFX_CAPVERSION_8, 0, TRUE) != 0 ||
        advertised_gfx_flags(RDPGFX_CAPVERSION_102, avc, TRUE) != avc ||
        advertised_gfx_flags(RDPGFX_CAPVERSION_103, avc, TRUE) != (avc | RDPGFX_CAPS_FLAG_AVC_THINCLIENT) ||
        advertised_gfx_flags(RDPGFX_CAPVERSION_115, RDPGFX_CAPS_FLAG_AVC_DISABLED, TRUE) != RDPGFX_CAPS_FLAG_AVC_DISABLED ||
        advertised_gfx_flags(RDPGFX_CAPVERSION_115, 0, FALSE) != 0) return 94;
    BYTE key[]={30,0,0,1};if(!input_valid(1,key,4))return 1;key[2]=2;if(input_valid(1,key,4))return 2;
    BYTE pointer[8]={0};put16(pointer+4,8);if(input_valid(2,pointer,8))return 3;put16(pointer+4,0);put16(pointer+6,(UINT16)-120);if(!input_valid(2,pointer,8))return 4;
    if(!input_valid(10,pointer,8))return 73;put16(pointer+4,8);if(input_valid(10,pointer,8))return 74;
    BYTE resize[12]={0};put32(resize,8192);put32(resize+4,8192);put32(resize+8,100);if(input_valid(3,resize,12))return 5;
    if(!input_valid(6,NULL,0)||input_valid(6,key,1))return 56;BYTE toggles[4]={15,0,0,0};if(!input_valid(5,toggles,4))return 57;toggles[0]=16;if(input_valid(5,toggles,4))return 58;
    BYTE nc[4]={1,0,0,0};if(!input_valid(8,nc,4))return 71;nc[0]=2;if(input_valid(8,nc,4))return 72;
    if(console_clip_selftest())return 10+console_clip_selftest();if(console_fbr_selftest())return 30+console_fbr_selftest();
    UINT32 framesCheck=(UINT32)console_frames_selftest();if(framesCheck)return 100+framesCheck;
    int audioCheck=console_audio_selftest();if(audioCheck)return 150+audioCheck;
    ConsoleContext c={0};
    UINT32 frameCheck=frame_output_selftest();if(frameCheck)return 70+frameCheck;
    if(valid_guid("00000000-0000-0000-0000-000000000000")||!valid_guid("12345678-1234-1234-1234-123456789abc"))return 41;
    c.internalError=ERROR_INVALID_DATA;if(final_error(&c,0)!=ERROR_INVALID_DATA)return 49;c.callerStop=TRUE;if(final_error(&c,0)!=ERROR_INVALID_DATA)return 50;c.internalError=0;if(final_error(&c,ERROR_CONNECTION_ABORTED)!=0)return 51;
    ConsoleContext* actual=exhv_create("12345678-1234-1234-1234-123456789abc",1,1024,768,150,2000,selftest_callback,NULL);
    if(!actual)return 42;
    // Dynamic lookup must reach the in-process FBR entry after any context
    // creation; testing only load_addins does not exercise drdynvc's lookup.
    ConsoleContext* second=exhv_create("12345678-1234-1234-1234-123456789abd",0,1024,768,100,2000,selftest_callback,NULL);
    if(!second){exhv_destroy(actual);return 64;}
    BOOL providerGood=freerdp_get_current_addin_provider()==addin&&
        freerdp_load_channel_addin_entry("exhv-fbr",NULL,NULL,FREERDP_ADDIN_CHANNEL_DYNAMIC)==(PVIRTUALCHANNELENTRY)console_fbr_entry&&
        freerdp_load_channel_addin_entry(RDPSND_CHANNEL_NAME,"exhv-audio",NULL,FREERDP_ADDIN_CHANNEL_DYNAMIC)==(PVIRTUALCHANNELENTRY)console_rdpsnd_entry&&
        freerdp_load_channel_addin_entry(AUDIN_CHANNEL_NAME,"exhv-audio",NULL,0)==(PVIRTUALCHANNELENTRY)console_audin_entry;
    exhv_destroy(second);if(!providerGood){exhv_destroy(actual);return 65;}
    EventTest eventTest={0};actual->callback=event_test_callback;actual->user=&eventTest;
    actual->loginComplete=TRUE;notify_login(actual);console_emit(actual,5,NULL,0,1,0);console_deliver_aux(actual);
    if(eventTest.count||!actual->readyPending){exhv_destroy(actual);return 66;}
    connection_ready(actual);notify_login(actual);console_deliver_aux(actual);
    if(eventTest.count!=3||eventTest.kinds[0]!=1||eventTest.kinds[1]!=2||eventTest.kinds[2]!=5){exhv_destroy(actual);return 67;}
    actual->connected=actual->connectedNotified=actual->loginComplete=actual->loginNotified=0;actual->callback=selftest_callback;actual->user=NULL;
    ADDRINFOA hints={0},*address=NULL;hints.ai_family=AF_INET;hints.ai_socktype=SOCK_STREAM;hints.ai_flags=AI_NUMERICHOST|AI_NUMERICSERV;
    int resolved=getaddrinfo("127.0.0.1","2179",&hints,&address);if(resolved||!address){exhv_destroy(actual);return 59;}freeaddrinfo(address);
    if(freerdp_settings_get_uint32(actual->common.context.settings,FreeRDP_ProxyType)!=PROXY_TYPE_IGNORE){exhv_destroy(actual);return 60;}
    const char* sspi=freerdp_settings_get_string(actual->common.context.settings,FreeRDP_SspiModule);
    if(!sspi||!strstr(sspi,"\\secur32.dll")){exhv_destroy(actual);return 43;}
    freerdp* instance=actual->common.context.instance;rdpSettings* settings=actual->common.context.settings;BYTE certificate=0;
    if(instance->VerifyX509Certificate!=verify_x509||instance->VerifyChangedCertificateEx||instance->RetryDialog!=no_retry||
        !freerdp_settings_get_bool(settings,FreeRDP_ExternalCertificateManagement)||freerdp_settings_get_bool(settings,FreeRDP_IgnoreCertificate)||
        freerdp_settings_get_bool(settings,FreeRDP_UseCommonStdioCallbacks)||instance->RetryDialog(instance,"connection",0,NULL)!=-1){exhv_destroy(actual);return 61;}
    // All these fail before any VMMS lookup; no VM/network access in the test.
    if(verify_x509(instance,&certificate,1,"remote.example",2179,0)||verify_x509(instance,&certificate,1,"127.0.0.1",3389,0)||
        verify_x509(instance,&certificate,1,"127.0.0.1",2179,VERIFY_CERT_FLAG_GATEWAY)||verify_x509(instance,NULL,0,"127.0.0.1",2179,0)){exhv_destroy(actual);return 62;}
    if(!freerdp_settings_get_bool(actual->common.context.settings,FreeRDP_AllowFontSmoothing)){exhv_destroy(actual);return 48;}
    if(freerdp_settings_get_bool(settings,FreeRDP_ExtSecurity)){exhv_destroy(actual);return 63;}
    BOOL expectedH264=h264_available();
    BOOL expectedHevc=exhv_is_gfx_d3d11(actual)&&console_gfx_supports_hevc(actual);
    if(freerdp_settings_get_bool(settings,FreeRDP_GfxSmallCache)||
        freerdp_settings_get_bool(settings,FreeRDP_GfxThinClient)!=expectedH264||
        !freerdp_settings_get_bool(settings,FreeRDP_GfxProgressive)||!freerdp_settings_get_bool(settings,FreeRDP_GfxProgressiveV2)||
        !freerdp_settings_get_bool(settings,FreeRDP_GfxSendQoeAck)||freerdp_settings_get_bool(settings,FreeRDP_GfxSuspendFrameAck)||
        freerdp_settings_get_uint32(settings,FreeRDP_FrameAcknowledge)!=2u||
        freerdp_settings_get_uint32(settings,FreeRDP_ConnectionType)!=CONNECTION_TYPE_LAN||
        freerdp_settings_get_uint32(settings,FreeRDP_OsMajorType)!=OSMAJORTYPE_WINDOWS||
        freerdp_settings_get_uint32(settings,FreeRDP_OsMinorType)!=OSMINORTYPE_WINDOWS_NT||
        !freerdp_settings_get_bool(settings,FreeRDP_NetworkAutoDetect)||
        !freerdp_settings_get_bool(settings,FreeRDP_SupportHeartbeatPdu)||
        !freerdp_settings_get_bool(settings,FreeRDP_RemoteFxCodec)||!freerdp_settings_get_bool(settings,FreeRDP_AllowDesktopComposition)||
        freerdp_settings_get_bool(settings,FreeRDP_GfxH264)!=expectedH264||
        freerdp_settings_get_bool(settings,FreeRDP_GfxAVC444)!=expectedH264||
        freerdp_settings_get_bool(settings,FreeRDP_GfxAVC444v2)!=expectedH264||
        freerdp_settings_get_bool(settings,FreeRDP_GfxCodecHEVC)!=expectedHevc){exhv_destroy(actual);return 78;}
    char expectedProductId[128];const char* configuredProductId=freerdp_settings_get_string(settings,FreeRDP_ClientProductId);
    if(!local_product_id(expectedProductId,sizeof(expectedProductId))||!configuredProductId||strcmp(expectedProductId,configuredProductId)!=0){exhv_destroy(actual);return 68;}
    // A full input queue explicitly refuses the next item; no accepted key-up
    // is silently overwritten or coalesced with pointer/resize messages.
    InterlockedExchange(&actual->connected,TRUE);InterlockedExchange(&actual->displayReady,TRUE);key[2]=0;
    for(unsigned i=0;i<INPUT_COUNT;i++){key[3]=(BYTE)(i&1);if(!exhv_send(actual,1,key,4)){exhv_destroy(actual);return 44;}}
    if(exhv_send(actual,1,key,4)||actual->count!=INPUT_COUNT){exhv_destroy(actual);return 45;}
    for(unsigned i=0;i<INPUT_COUNT;i++)if(actual->input[i].data[3]!=(i&1)){exhv_destroy(actual);return 46;}
    // Exercise actual compiled static/dynamic addin configuration before any
    // VM connection, catching default options that require excluded channels.
    if(!pre_connect(actual->common.context.instance)){exhv_destroy(actual);return 52;}
    InterlockedExchange(&actual->connected,FALSE);exhv_stop(actual);
    // Must return before VMMS peer lookup or Connect, including stop-before-run.
    UINT32 stopped=exhv_run(actual);exhv_destroy(actual);if(stopped)return 47;
    actual=exhv_create("12345678-1234-1234-1234-123456789abc",0,1024,768,100,2000,selftest_callback,NULL);
    if(!actual)return 53;
    if(freerdp_settings_get_bool(actual->common.context.settings,FreeRDP_AudioPlayback)||freerdp_settings_get_bool(actual->common.context.settings,FreeRDP_AudioCapture)||
        freerdp_settings_get_bool(actual->common.context.settings,FreeRDP_NetworkAutoDetect)||freerdp_settings_get_bool(actual->common.context.settings,FreeRDP_SupportHeartbeatPdu)||
        freerdp_settings_get_bool(actual->common.context.settings,FreeRDP_GfxCodecHEVC)){exhv_destroy(actual);return 69;}
    BYTE basicPcm[20]={0};put32(basicPcm,48000);put16(basicPcm+4,2);put16(basicPcm+6,0);put32(basicPcm+8,8);
    BYTE unicodeA[4]={0x41,0x00,1,0};BYTE unicodeZero[4]={0,0,1,0};BYTE unicodeBad[4]={0x41,0x00,2,0};
    InterlockedExchange(&actual->connected,TRUE);InterlockedExchange(&actual->displayReady,TRUE);
    BOOL basicRejected=!exhv_send(actual,7,basicPcm,sizeof(basicPcm));
    BOOL basicUnicodeRejected=!exhv_send(actual,9,unicodeA,sizeof(unicodeA));
    InterlockedExchange(&actual->displayReady,FALSE);InterlockedExchange(&actual->connected,FALSE);
    if(!basicRejected||!basicUnicodeRejected){exhv_destroy(actual);return 70;}
    if(!pre_connect(actual->common.context.instance)){exhv_destroy(actual);return 54;}exhv_stop(actual);stopped=exhv_run(actual);exhv_destroy(actual);if(stopped)return 55;
    if(exhv_create("12345678-1234-1234-1234-123456789abc",EXHV_SESSION_NO_CLIPBOARD,1024,768,100,2000,selftest_callback,NULL)||
        exhv_create("12345678-1234-1234-1234-123456789abc",EXHV_SESSION_MASK+1u,1024,768,100,2000,selftest_callback,NULL))return 71;
    actual=exhv_create("12345678-1234-1234-1234-123456789abc",EXHV_SESSION_ENHANCED|EXHV_SESSION_NO_CLIPBOARD|EXHV_SESSION_NO_AUDIO_OUTPUT|EXHV_SESSION_NO_AUDIO_INPUT,1024,768,100,2000,selftest_callback,NULL);
    if(!actual)return 72;
    InterlockedExchange(&actual->connected,TRUE);InterlockedExchange(&actual->displayReady,TRUE);
    BOOL enhUnicodeOk=exhv_send(actual,9,unicodeA,sizeof(unicodeA))&&!exhv_send(actual,9,unicodeZero,sizeof(unicodeZero))&&!exhv_send(actual,9,unicodeBad,sizeof(unicodeBad));
    InterlockedExchange(&actual->displayReady,FALSE);InterlockedExchange(&actual->connected,FALSE);
    if(!enhUnicodeOk){exhv_destroy(actual);return 87;}
    rdpSettings* optOutSettings=actual->common.context.settings;
    if(!freerdp_settings_get_bool(optOutSettings,FreeRDP_DynamicResolutionUpdate)||
        freerdp_settings_get_bool(optOutSettings,FreeRDP_RedirectClipboard)||
        freerdp_settings_get_bool(optOutSettings,FreeRDP_AudioPlayback)||
        freerdp_settings_get_bool(optOutSettings,FreeRDP_AudioCapture)){exhv_destroy(actual);return 73;}
    if(!pre_connect(actual->common.context.instance)){exhv_destroy(actual);return 74;}
    exhv_stop(actual);stopped=exhv_run(actual);exhv_destroy(actual);if(stopped)return 75;
    UINT32 comErr=0;HANDLE comThread=CreateThread(NULL,0,h264_com_selftest_thread,&comErr,0,NULL);
    if(!comThread)return 79;
    if(WaitForSingleObject(comThread,5000)!=WAIT_OBJECT_0){CloseHandle(comThread);return 80;}
    CloseHandle(comThread);if(comErr)return comErr;
    InterlockedExchange(&h264ForceDisable,1);
    ConsoleContext* fallback=exhv_create("12345678-1234-1234-1234-123456789abc",EXHV_SESSION_ENHANCED,1024,768,100,2000,selftest_callback,NULL);
    InterlockedExchange(&h264ForceDisable,0);
    if(!fallback)return 81;
    rdpSettings* fbSettings=fallback->common.context.settings;
    if(freerdp_settings_get_bool(fbSettings,FreeRDP_GfxH264)||
        freerdp_settings_get_bool(fbSettings,FreeRDP_GfxThinClient)||
        freerdp_settings_get_bool(fbSettings,FreeRDP_GfxAVC444)||
        freerdp_settings_get_bool(fbSettings,FreeRDP_GfxAVC444v2)||
        !freerdp_settings_get_bool(fbSettings,FreeRDP_SupportGraphicsPipeline)||
        !freerdp_settings_get_bool(fbSettings,FreeRDP_GfxProgressive)||
        !freerdp_settings_get_bool(fbSettings,FreeRDP_RemoteFxCodec)){exhv_destroy(fallback);return 82;}
    if(!pre_connect(fallback->common.context.instance)){exhv_destroy(fallback);return 83;}
    exhv_stop(fallback);stopped=exhv_run(fallback);exhv_destroy(fallback);if(stopped)return 84;
    InterlockedExchange(&gfxForceDisable,1);
    ConsoleContext* gfxFb=exhv_create("12345678-1234-1234-1234-123456789abc",EXHV_SESSION_ENHANCED,1024,768,100,2000,selftest_callback,NULL);
    InterlockedExchange(&gfxForceDisable,0);
    if(!gfxFb)return 85;
    if(!freerdp_settings_get_bool(gfxFb->common.context.settings,FreeRDP_SoftwareGdi)||exhv_is_gfx_d3d11(gfxFb)||
        freerdp_settings_get_bool(gfxFb->common.context.settings,FreeRDP_GfxCodecHEVC)){exhv_destroy(gfxFb);return 86;}
    exhv_destroy(gfxFb);
    InterlockedExchange(&gfxForceDisable,1);
    ConsoleContext* railFb=exhv_create_rail("12345678-1234-1234-1234-123456789abc",EXHV_SESSION_ENHANCED,
        1024,768,100,2000,NULL,NULL,NULL,"explorer.exe",NULL,selftest_callback,NULL);
    InterlockedExchange(&gfxForceDisable,0);
    if(!railFb)return 94;
    // The CLI channel handler expects a different context. Exercise both routes
    // through our bridge without running a connection or starting an application.
    RailClientContext rail={0};
    ChannelConnectedEventArgs attach={.name=RAIL_SVC_CHANNEL_NAME,.pInterface=&rail};
    ChannelDisconnectedEventArgs detach={.name=RAIL_SVC_CHANNEL_NAME,.pInterface=&rail};
    channel_connected(railFb,&attach);
    BOOL railOk=railFb->rail==&rail&&rail.custom==railFb&&rail.ServerHandshakeEx&&
        !freerdp_settings_get_bool(railFb->common.context.settings,FreeRDP_HiDefRemoteApp)&&
        !freerdp_settings_get_bool(railFb->common.context.settings,FreeRDP_GfxCodecHEVC);
    channel_disconnected(railFb,&detach);
    railOk=railOk&&!railFb->rail&&!rail.custom;
    if(rail_logon_failure(0,LOGON_MSG_SESSION_CONTINUE)||rail_logon_failure(0,LOGON_MSG_BUMP_OPTIONS)||
       rail_logon_failure(LOGON_WARNING,0)||
       rail_logon_failure(0,ERROR_CODE_ACCESS_DENIED)!=FREERDP_ERROR_CONNECT_ACCESS_DENIED||
       rail_logon_failure(LOGON_FAILED_UPDATE_PASSWORD,0)!=FREERDP_ERROR_CONNECT_PASSWORD_MUST_CHANGE)
       railOk=FALSE;
    freerdp* railInstance=railFb->common.context.instance;
    if(!railInstance->LogonErrorInfo||railInstance->LogonErrorInfo(railInstance,LOGON_FAILED_BAD_PASSWORD,0)>=0||
       final_error(railFb,0)!=FREERDP_ERROR_CONNECT_LOGON_FAILURE)railOk=FALSE;
    exhv_destroy(railFb);
    if(!railOk)return 95;
    ConsoleContext* railIdle=exhv_create_rail("12345678-1234-1234-1234-123456789abc",EXHV_SESSION_ENHANCED,
        1024,768,100,2000,NULL,NULL,NULL,NULL,NULL,selftest_callback,NULL);
    if(!railIdle)return 96;
    rdpSettings* railIdleSettings=railIdle->common.context.settings;
    BOOL railIdleOk=freerdp_settings_get_bool(railIdleSettings,FreeRDP_RemoteApplicationMode)&&
        !freerdp_settings_get_string(railIdleSettings,FreeRDP_RemoteApplicationProgram)&&
        freerdp_settings_get_bool(railIdleSettings,FreeRDP_HiDefRemoteApp)==exhv_is_gfx_d3d11(railIdle)&&
        freerdp_settings_get_bool(railIdleSettings,FreeRDP_GfxThinClient)==expectedH264&&
        freerdp_settings_get_bool(railIdleSettings,FreeRDP_GfxH264)==expectedH264&&
        freerdp_settings_get_bool(railIdleSettings,FreeRDP_GfxAVC444)==expectedH264&&
        freerdp_settings_get_bool(railIdleSettings,FreeRDP_GfxAVC444v2)==expectedH264&&
        freerdp_settings_get_bool(railIdleSettings,FreeRDP_GfxCodecHEVC)==expectedHevc;
    exhv_destroy(railIdle);
    if(!railIdleOk)return 97;
    InterlockedExchange(&hevcForceDisable,1);
    ConsoleContext* hevcFb=exhv_create("12345678-1234-1234-1234-123456789abc",EXHV_SESSION_ENHANCED,1024,768,100,2000,selftest_callback,NULL);
    InterlockedExchange(&hevcForceDisable,0);
    if(!hevcFb)return 90;
    rdpSettings* hevcFbSettings=hevcFb->common.context.settings;
    if(freerdp_settings_get_bool(hevcFbSettings,FreeRDP_GfxCodecHEVC)||
        freerdp_settings_get_bool(hevcFbSettings,FreeRDP_GfxH264)!=expectedH264||
        freerdp_settings_get_bool(hevcFbSettings,FreeRDP_GfxAVC444)!=expectedH264||
        freerdp_settings_get_bool(hevcFbSettings,FreeRDP_GfxAVC444v2)!=expectedH264){exhv_destroy(hevcFb);return 91;}
    if(!pre_connect(hevcFb->common.context.instance)){exhv_destroy(hevcFb);return 92;}
    exhv_stop(hevcFb);stopped=exhv_run(hevcFb);exhv_destroy(hevcFb);if(stopped)return 93;
    if(exhv_create("12345678-1234-1234-1234-123456789abc",EXHV_SESSION_ENHANCED|EXHV_SESSION_QUALITY_MASK,1024,768,100,2000,selftest_callback,NULL))return 98;
    if(exhv_create("12345678-1234-1234-1234-123456789abc",EXHV_SESSION_QUALITY_SHARP,1024,768,100,2000,selftest_callback,NULL))return 99;
    ConsoleContext* balanced=exhv_create("12345678-1234-1234-1234-123456789abc",EXHV_SESSION_ENHANCED|EXHV_SESSION_QUALITY_BALANCED,1024,768,100,2000,selftest_callback,NULL);
    if(!balanced)return 200;
    rdpSettings* balancedSettings=balanced->common.context.settings;
    BOOL balancedOk=!freerdp_settings_get_bool(balancedSettings,FreeRDP_GfxThinClient)&&
        freerdp_settings_get_bool(balancedSettings,FreeRDP_GfxH264)==expectedH264&&
        freerdp_settings_get_bool(balancedSettings,FreeRDP_GfxAVC444)==expectedH264&&
        freerdp_settings_get_bool(balancedSettings,FreeRDP_GfxAVC444v2)==expectedH264&&
        !freerdp_settings_get_bool(balancedSettings,FreeRDP_GfxCodecHEVC)&&
        freerdp_settings_get_bool(balancedSettings,FreeRDP_GfxCodecAVCMM)==expectedH264&&
        freerdp_settings_get_bool(balancedSettings,FreeRDP_GfxProgressive)&&
        freerdp_settings_get_bool(balancedSettings,FreeRDP_GfxProgressiveV2)&&
        freerdp_settings_get_bool(balancedSettings,FreeRDP_RemoteFxCodec);
    exhv_destroy(balanced);
    if(!balancedOk)return 201;
    ConsoleContext* sharp=exhv_create("12345678-1234-1234-1234-123456789abc",EXHV_SESSION_ENHANCED|EXHV_SESSION_QUALITY_SHARP,1024,768,100,2000,selftest_callback,NULL);
    if(!sharp)return 202;
    rdpSettings* sharpSettings=sharp->common.context.settings;
    BOOL sharpOk=!freerdp_settings_get_bool(sharpSettings,FreeRDP_GfxThinClient)&&
        !freerdp_settings_get_bool(sharpSettings,FreeRDP_GfxH264)&&
        !freerdp_settings_get_bool(sharpSettings,FreeRDP_GfxAVC444)&&
        !freerdp_settings_get_bool(sharpSettings,FreeRDP_GfxAVC444v2)&&
        !freerdp_settings_get_bool(sharpSettings,FreeRDP_GfxCodecHEVC)&&
        !freerdp_settings_get_bool(sharpSettings,FreeRDP_GfxCodecAVCMM)&&
        freerdp_settings_get_bool(sharpSettings,FreeRDP_GfxProgressive)&&
        freerdp_settings_get_bool(sharpSettings,FreeRDP_GfxProgressiveV2)&&
        freerdp_settings_get_bool(sharpSettings,FreeRDP_RemoteFxCodec);
    exhv_destroy(sharp);
    if(!sharpOk)return 203;
    int gfxErr=console_gfx_selftest();if(gfxErr)return (uint32_t)gfxErr;
    return 0;
}
typedef struct {rdpPointer common; BYTE* pixels;} ConsolePointer;
static BOOL pointer_new(rdpContext* ctx,rdpPointer* pointer) {
    if(!pointer->width||!pointer->height||pointer->width>384||pointer->height>384||pointer->xPos>=pointer->width||pointer->yPos>=pointer->height)return FALSE;
    ConsolePointer* p=(ConsolePointer*)pointer;p->pixels=calloc((size_t)pointer->width*pointer->height,4);if(!p->pixels)return FALSE;
    return freerdp_image_copy_from_pointer_data(p->pixels,PIXEL_FORMAT_BGRA32,pointer->width*4,0,0,pointer->width,pointer->height,pointer->xorMaskData,pointer->lengthXorMask,pointer->andMaskData,pointer->lengthAndMask,pointer->xorBpp,&ctx->gdi->palette);
}
static void pointer_free(rdpContext* ctx,rdpPointer* pointer) {(void)ctx;free(((ConsolePointer*)pointer)->pixels);}
static BOOL pointer_set(rdpContext* ctx,rdpPointer* pointer) {
    return console_cursor_set((ConsoleContext*)ctx,((ConsolePointer*)pointer)->pixels,pointer->width,pointer->height,pointer->xPos,pointer->yPos);
}
static BOOL pointer_null(rdpContext* ctx) {return console_cursor_set((ConsoleContext*)ctx,NULL,0,0,0,0);}
static BOOL pointer_default(rdpContext* ctx) {
    ConsolePointer p={0};BYTE pixels[16*20*4]={0};p.common.width=16;p.common.height=20;p.pixels=pixels;
    for(unsigned y=0;y<17;y++)for(unsigned x=0;x<=y/2;x++){BYTE* q=pixels+(y*16+x)*4;q[3]=255;q[0]=q[1]=q[2]=(x==0||x==y/2||y==16)?0:255;}
    return pointer_set(ctx,&p.common);
}
static BOOL pointer_position(rdpContext* ctx,UINT32 x,UINT32 y) {return console_cursor_position((ConsoleContext*)ctx,x,y);}

static void* read_tcp_table(ULONG af, TCP_TABLE_CLASS cls) {
    DWORD size = 0;
    DWORD rc = GetExtendedTcpTable(NULL, &size, FALSE, af, cls, 0);
    if (rc != ERROR_INSUFFICIENT_BUFFER || !size) return NULL;
    for (unsigned attempt = 0; attempt < 4; attempt++) {
        void* table = malloc(size);
        if (!table) return NULL;
        rc = GetExtendedTcpTable(table, &size, FALSE, af, cls, 0);
        if (rc == NO_ERROR) return table;
        free(table);
        if (rc != ERROR_INSUFFICIENT_BUFFER || !size) break;
    }
    return NULL;
}

static BOOL is_v6_any_or_loopback(const UCHAR a[16]) {
    for (unsigned i = 0; i < 15; i++) if (a[i]) return FALSE;
    return a[15] == 0 || a[15] == 1;
}

static BOOL vmms_peer(BOOL connected) {
    BOOL ok = FALSE; SC_HANDLE scm = OpenSCManagerW(NULL, NULL, SC_MANAGER_CONNECT); if (!scm) return FALSE;
    SC_HANDLE svc = OpenServiceW(scm, L"vmms", SERVICE_QUERY_STATUS); SERVICE_STATUS_PROCESS st = {0}; DWORD n = 0;
    if (svc && QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, (BYTE*)&st, sizeof(st), &n) && st.dwCurrentState == SERVICE_RUNNING && st.dwProcessId) {
        if (!connected) {
            // Windows 26H1+ GetExtendedTcpTable reports dwState=0 for listeners in
            // PID tables. TCP_TABLE_OWNER_PID_LISTENER yields kernel listening sockets only.
            MIB_TCPTABLE_OWNER_PID* v4 = read_tcp_table(AF_INET, TCP_TABLE_OWNER_PID_LISTENER);
            if (v4) {
                for (DWORD k = 0; k < v4->dwNumEntries; k++) {
                    MIB_TCPROW_OWNER_PID* server = &v4->table[k];
                    if (server->dwOwningPid == st.dwProcessId && ntohs((u_short)server->dwLocalPort) == 2179 &&
                        server->dwRemotePort == 0 && (server->dwLocalAddr == 0 || server->dwLocalAddr == htonl(INADDR_LOOPBACK))) {
                        ok = TRUE; break;
                    }
                }
                free(v4);
            }
            if (!ok) {
                MIB_TCP6TABLE_OWNER_PID* v6 = read_tcp_table(AF_INET6, TCP_TABLE_OWNER_PID_LISTENER);
                if (v6) {
                    for (DWORD k = 0; k < v6->dwNumEntries; k++) {
                        MIB_TCP6ROW_OWNER_PID* server = &v6->table[k];
                        if (server->dwOwningPid == st.dwProcessId && ntohs((u_short)server->dwLocalPort) == 2179 &&
                            server->dwRemotePort == 0 && is_v6_any_or_loopback(server->ucLocalAddr)) {
                            ok = TRUE; break;
                        }
                    }
                    free(v6);
                }
            }
        } else {
            MIB_TCPTABLE_OWNER_PID* table = read_tcp_table(AF_INET, TCP_TABLE_OWNER_PID_ALL);
            if (table) {
                for (DWORD k = 0; k < table->dwNumEntries; k++) {
                    MIB_TCPROW_OWNER_PID* server = &table->table[k];
                    if (server->dwOwningPid != st.dwProcessId || ntohs((u_short)server->dwLocalPort) != 2179) continue;
                    if (server->dwState == MIB_TCP_STATE_ESTAB && server->dwLocalAddr == htonl(INADDR_LOOPBACK))
                        for (DWORD j = 0; j < table->dwNumEntries; j++) {
                            MIB_TCPROW_OWNER_PID* client = &table->table[j];
                            if (client->dwOwningPid == GetCurrentProcessId() && client->dwState == MIB_TCP_STATE_ESTAB &&
                                client->dwLocalAddr == server->dwRemoteAddr && client->dwRemoteAddr == server->dwLocalAddr &&
                                client->dwLocalPort == server->dwRemotePort && client->dwRemotePort == server->dwLocalPort) ok = TRUE;
                        }
                }
                free(table);
            }
        }
    }
    if (svc) CloseServiceHandle(svc); CloseServiceHandle(scm); return ok;
}

static void register_pointer(rdpContext* ctx) { rdpPointer pointer={0};pointer.size=sizeof(ConsolePointer);pointer.New=pointer_new;pointer.Free=pointer_free;pointer.Set=pointer_set;pointer.SetNull=pointer_null;pointer.SetDefault=pointer_default;pointer.SetPosition=pointer_position;graphics_register_pointer(ctx->graphics,&pointer); }
