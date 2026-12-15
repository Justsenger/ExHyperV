/* Native RAIL (RemoteApp) bridge for ExHyperV FreeRDP enhanced sessions. */
#include "console_internal.h"
#include <freerdp/codec/color.h>
#include <stdlib.h>
#include <string.h>

static void emit_rail_window_state(ConsoleContext* c, const WINDOW_ORDER_INFO* info, const WINDOW_STATE_ORDER* st, BOOL isNew) {
    if (!c || !info || !st || !c->railMode) return;
    if (info->fieldFlags & WINDOW_ORDER_FIELD_SHOW) {
        console_gfx_rail_window_show(c, info->windowId, st->showState);
    }
    char* titleUtf8 = NULL;
    UINT32 titleLen = 0;
    if ((info->fieldFlags & WINDOW_ORDER_FIELD_TITLE) && st->titleInfo.string && st->titleInfo.length >= 2) {
        int wcharCount = (int)(st->titleInfo.length / 2u);
        while (wcharCount > 0 && st->titleInfo.string[wcharCount - 1] == 0) wcharCount--;
        if (wcharCount > 0) {
            int needed = WideCharToMultiByte(CP_UTF8, 0, st->titleInfo.string, wcharCount, NULL, 0, NULL, NULL);
            if (needed > 0 && needed <= 4096) {
                titleUtf8 = malloc((size_t)needed);
                if (titleUtf8) {
                    int written = WideCharToMultiByte(CP_UTF8, 0, st->titleInfo.string, wcharCount, titleUtf8, needed, NULL, NULL);
                    if (written > 0) titleLen = (UINT32)written;
                }
            }
        }
    }

    UINT32 visRectCount = 0;
    if ((info->fieldFlags & WINDOW_ORDER_FIELD_VISIBILITY) && st->visibilityRects && st->numVisibilityRects > 0) {
        visRectCount = st->numVisibilityRects > 64u ? 64u : st->numVisibilityRects;
    }

    UINT32 payloadLen = 56u + titleLen + visRectCount * 8u;
    BYTE* buf = malloc(payloadLen);
    if (!buf) {
        free(titleUtf8);
        return;
    }
    put32(buf + 0, info->windowId);
    put32(buf + 4, info->fieldFlags);
    put32(buf + 8, st->ownerWindowId);
    put32(buf + 12, st->style);
    put32(buf + 16, st->extendedStyle);
    put32(buf + 20, st->showState);
    put32(buf + 24, (UINT32)st->windowOffsetX);
    put32(buf + 28, (UINT32)st->windowOffsetY);
    put32(buf + 32, st->windowWidth);
    put32(buf + 36, st->windowHeight);
    put32(buf + 40, (UINT32)st->visibleOffsetX);
    put32(buf + 44, (UINT32)st->visibleOffsetY);
    put32(buf + 48, titleLen);
    put32(buf + 52, visRectCount);
    if (titleLen > 0 && titleUtf8) memcpy(buf + 56, titleUtf8, titleLen);
    BYTE* rp = buf + 56 + titleLen;
    for (UINT32 i = 0; i < visRectCount; i++) {
        put16(rp + 0, (UINT16)st->visibilityRects[i].left);
        put16(rp + 2, (UINT16)st->visibilityRects[i].top);
        put16(rp + 4, (UINT16)st->visibilityRects[i].right);
        put16(rp + 6, (UINT16)st->visibilityRects[i].bottom);
        rp += 8;
    }
    free(titleUtf8);
    console_emit(c, 20, buf, payloadLen, info->windowId, isNew ? 1u : 0u);
    free(buf);
}

static BOOL rail_window_create(rdpContext* ctx, const WINDOW_ORDER_INFO* info, const WINDOW_STATE_ORDER* st) {
    emit_rail_window_state((ConsoleContext*)ctx, info, st, TRUE);
    return TRUE;
}

static BOOL rail_window_update(rdpContext* ctx, const WINDOW_ORDER_INFO* info, const WINDOW_STATE_ORDER* st) {
    emit_rail_window_state((ConsoleContext*)ctx, info, st, FALSE);
    return TRUE;
}

static BOOL rail_window_delete(rdpContext* ctx, const WINDOW_ORDER_INFO* info) {
    ConsoleContext* c = (ConsoleContext*)ctx;
    if (c && info && c->railMode)
        console_emit(c, 21, NULL, 0, info->windowId, 0);
    return TRUE;
}

static BOOL rail_window_icon(rdpContext* ctx, const WINDOW_ORDER_INFO* info, const WINDOW_ICON_ORDER* iconOrder) {
    ConsoleContext* c = (ConsoleContext*)ctx;
    if (!c || !info || !iconOrder || !iconOrder->iconInfo || !c->railMode) return TRUE;
    const ICON_INFO* ic = iconOrder->iconInfo;
    if (!ic->width || !ic->height || ic->width > 256u || ic->height > 256u) return TRUE;
    UINT32 stride = ic->width * 4u;
    UINT32 bytes = stride * ic->height;
    BYTE* bgra = calloc(1, bytes);
    if (!bgra) return TRUE;
    if (freerdp_image_copy_from_icon_data(bgra, PIXEL_FORMAT_BGRA32, stride, 0, 0,
                                          (UINT16)ic->width, (UINT16)ic->height,
                                          ic->bitsColor, (UINT16)ic->cbBitsColor,
                                          ic->bitsMask, (UINT16)ic->cbBitsMask,
                                          ic->colorTable, (UINT16)ic->cbColorTable, ic->bpp)) {
        UINT32 dim = (ic->width & 0xFFFFu) | ((ic->height & 0xFFFFu) << 16);
        console_emit(c, 23, bgra, bytes, info->windowId, dim);
    }
    free(bgra);
    return TRUE;
}

static BOOL rail_window_cached_icon(rdpContext* ctx, const WINDOW_ORDER_INFO* info, const WINDOW_CACHED_ICON_ORDER* cachedIcon) {
    (void)ctx; (void)info; (void)cachedIcon;
    return TRUE;
}

static BOOL rail_monitored_desktop(rdpContext* ctx, const WINDOW_ORDER_INFO* info, const MONITORED_DESKTOP_ORDER* desktop) {
    (void)ctx; (void)info; (void)desktop;
    return TRUE;
}

static BOOL rail_non_monitored_desktop(rdpContext* ctx, const WINDOW_ORDER_INFO* info) {
    (void)ctx; (void)info;
    return TRUE;
}

void console_rail_register_window_orders(ConsoleContext* c, rdpContext* ctx) {
    if (!c || !ctx || !c->railMode || !ctx->update || !ctx->update->window) return;
    rdpWindowUpdate* w = ctx->update->window;
    w->WindowCreate = rail_window_create;
    w->WindowUpdate = rail_window_update;
    w->WindowDelete = rail_window_delete;
    w->WindowIcon = rail_window_icon;
    w->WindowCachedIcon = rail_window_cached_icon;
    w->MonitoredDesktop = rail_monitored_desktop;
    w->NonMonitoredDesktop = rail_non_monitored_desktop;
}

static UINT finish_rail_handshake(ConsoleContext* c, RailClientContext* rail, BOOL hiDef) {
    if (!c || !rail) return ERROR_INVALID_PARAMETER;
    rdpSettings* s = c->common.context.settings;
    c->railHiDef = hiDef;
    UINT32 build = freerdp_settings_get_uint32(s, FreeRDP_ClientBuild);
    RAIL_HANDSHAKE_ORDER clientHandshake = { build };
    UINT rc = rail->ClientHandshake(rail, &clientHandshake);
    if (rc != CHANNEL_RC_OK) return rc;

    rc = client_rail_server_start_cmd(rail);
    if (rc != CHANNEL_RC_OK) return rc;

    EnterCriticalSection(&c->outputGate);
    if (!c->frameWidth || !c->frameHeight) {
        c->frameWidth = freerdp_settings_get_uint32(s, FreeRDP_DesktopWidth);
        c->frameHeight = freerdp_settings_get_uint32(s, FreeRDP_DesktopHeight);
    }
    InterlockedExchange(&c->displayReady, TRUE);
    LeaveCriticalSection(&c->outputGate);
    InterlockedExchange(&c->railReady, TRUE);
    console_emit(c, 26, NULL, 0, hiDef ? 1u : 0u, 0);
    return CHANNEL_RC_OK;
}

static UINT rail_on_server_handshake(RailClientContext* rail, const RAIL_HANDSHAKE_ORDER* handshake) {
    (void)handshake;
    ConsoleContext* c = rail ? (ConsoleContext*)rail->custom : NULL;
    return finish_rail_handshake(c, rail, FALSE);
}

static UINT rail_on_server_handshake_ex(RailClientContext* rail, const RAIL_HANDSHAKE_EX_ORDER* handshakeEx) {
    ConsoleContext* c = rail ? (ConsoleContext*)rail->custom : NULL;
    BOOL hiDef = handshakeEx && ((handshakeEx->railHandshakeFlags & TS_RAIL_ORDER_HANDSHAKEEX_FLAGS_HIDEF) != 0);
    return finish_rail_handshake(c, rail, hiDef);
}

static UINT rail_on_server_exec_result(RailClientContext* rail, const RAIL_EXEC_RESULT_ORDER* res) {
    ConsoleContext* c = rail ? (ConsoleContext*)rail->custom : NULL;
    if (c && res)
        console_emit(c, 24, NULL, 0, (UINT32)res->execResult, res->rawResult);
    return CHANNEL_RC_OK;
}

static UINT rail_on_server_local_move_size(RailClientContext* rail, const RAIL_LOCALMOVESIZE_ORDER* ms) {
    ConsoleContext* c = rail ? (ConsoleContext*)rail->custom : NULL;
    if (c && ms) {
        BYTE payload[8];
        put32(payload + 0, (UINT32)(INT32)ms->posX);
        put32(payload + 4, (UINT32)(INT32)ms->posY);
        UINT32 b = (ms->isMoveSizeStart ? 1u : 0u) | (((UINT32)ms->moveSizeType & 0xFFFFu) << 16);
        console_emit(c, 25, payload, sizeof(payload), ms->windowId, b);
    }
    return CHANNEL_RC_OK;
}

static UINT rail_on_server_sysparam(RailClientContext* rail, const RAIL_SYSPARAM_ORDER* sp) {
    (void)rail; (void)sp;
    return CHANNEL_RC_OK;
}

static UINT rail_on_server_minmax(RailClientContext* rail, const RAIL_MINMAXINFO_ORDER* mm) {
    (void)rail; (void)mm;
    return CHANNEL_RC_OK;
}

void console_rail_connect(ConsoleContext* c, RailClientContext* rail) {
    if (!c || !rail || !c->railMode) return;
    EnterCriticalSection(&c->railGate);
    c->rail = rail;
    rail->custom = c;
    rail->ServerHandshake = rail_on_server_handshake;
    rail->ServerHandshakeEx = rail_on_server_handshake_ex;
    rail->ServerExecuteResult = rail_on_server_exec_result;
    rail->ServerLocalMoveSize = rail_on_server_local_move_size;
    rail->ServerSystemParam = rail_on_server_sysparam;
    rail->ServerMinMaxInfo = rail_on_server_minmax;
    LeaveCriticalSection(&c->railGate);
}

void console_rail_disconnect(ConsoleContext* c, RailClientContext* rail) {
    if (!c) return;
    EnterCriticalSection(&c->railGate);
    if (!rail || c->rail == rail) {
        if (c->rail) c->rail->custom = NULL;
        c->rail = NULL;
    }
    InterlockedExchange(&c->railReady, FALSE);
    LeaveCriticalSection(&c->railGate);
}

BOOL console_rail_input_valid(UINT32 kind, const BYTE* b, UINT32 n) {
    if (!b) return FALSE;
    switch (kind) {
    case 20: {
        if (n < 8u || n > 8192u) return FALSE;
        UINT32 progLen = get32(b);
        UINT32 argsLen = get32(b + 4);
        return progLen > 0u && progLen <= 2048u && argsLen <= 4096u && (8u + progLen + argsLen == n);
    }
    case 21: return n == 8u && get32(b + 4) <= 1u;
    case 22: return n == 12u;
    case 23: return n == 8u;
    default: return FALSE;
    }
}

BOOL console_rail_process_input(ConsoleContext* c, UINT32 kind, const BYTE* b, UINT32 n) {
    if (!c || !c->railMode || !b) return TRUE;
    EnterCriticalSection(&c->railGate);
    RailClientContext* rail = c->rail;
    if (!rail || !InterlockedCompareExchange(&c->railReady, 0, 0)) {
        LeaveCriticalSection(&c->railGate);
        return TRUE;
    }
    if (kind == 20 && n >= 8u) {
        UINT32 progLen = get32(b);
        UINT32 argsLen = get32(b + 4);
        if (8u + progLen + argsLen == n && progLen > 0u) {
            char* prog = malloc((size_t)progLen + 1u);
            char* args = argsLen ? malloc((size_t)argsLen + 1u) : NULL;
            if (prog && (!argsLen || args)) {
                memcpy(prog, b + 8, progLen);
                prog[progLen] = '\0';
                if (argsLen) {
                    memcpy(args, b + 8 + progLen, argsLen);
                    args[argsLen] = '\0';
                }
                RAIL_EXEC_ORDER exec = { 0 };
                exec.flags = TS_RAIL_EXEC_FLAG_EXPAND_WORKINGDIRECTORY | TS_RAIL_EXEC_FLAG_EXPAND_ARGUMENTS;
                exec.RemoteApplicationProgram = prog;
                exec.RemoteApplicationArguments = args ? args : "";
                (void)rail->ClientExecute(rail, &exec);
            }
            free(prog);
            free(args);
        }
    } else if (kind == 21 && n == 8u) {
        RAIL_ACTIVATE_ORDER act = { .windowId = get32(b), .enabled = get32(b + 4) != 0 };
        (void)rail->ClientActivate(rail, &act);
    } else if (kind == 22 && n == 12u) {
        RAIL_WINDOW_MOVE_ORDER mv = {
            .windowId = get32(b),
            .left = (INT16)get16(b + 4),
            .top = (INT16)get16(b + 6),
            .right = (INT16)get16(b + 8),
            .bottom = (INT16)get16(b + 10)
        };
        (void)rail->ClientWindowMove(rail, &mv);
    } else if (kind == 23 && n == 8u) {
        RAIL_SYSCOMMAND_ORDER sc = { .windowId = get32(b), .command = (UINT16)get32(b + 4) };
        (void)rail->ClientSystemCommand(rail, &sc);
    }
    LeaveCriticalSection(&c->railGate);
    return TRUE;
}

void console_rail_emit_window_surface(ConsoleContext* c, UINT32 windowId, UINT32 width, UINT32 height, const BYTE* bgra, UINT32 byteLength) {
    if (!c || !c->railMode || !windowId || !width || !height || !bgra) return;
    if (width > 8192u || height > 8192u || byteLength != width * height * 4u) return;
    UINT32 dim = (width & 0xFFFFu) | ((height & 0xFFFFu) << 16);
    console_emit(c, 22, bgra, byteLength, windowId, dim);
}

void console_rail_emit_window_gpu_ready(ConsoleContext* c, UINT32 windowId, UINT32 width, UINT32 height) {
    if (!c || !c->railMode || !windowId || !width || !height) return;
    if (width > 8192u || height > 8192u) return;
    UINT32 dim = (width & 0xFFFFu) | ((height & 0xFFFFu) << 16);
    console_emit(c, 27, NULL, 0, windowId, dim);
}
