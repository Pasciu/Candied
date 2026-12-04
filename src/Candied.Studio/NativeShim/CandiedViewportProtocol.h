#pragma once

#include <stdint.h>
#include <windows.h>

static const uint32_t CANDIED_VIEWPORT_MAGIC = 0x434E4456u; // 'CNDV'
static const uint32_t CANDIED_VIEWPORT_VERSION = 1u;
static const uint32_t CANDIED_MAX_PIXEL_BYTES = 2560u * 1440u * 4u; // 14,745,600 bytes

static const UINT WM_CANDIED_SYNTH_MOUSE = WM_APP + 0x3C1u;
static const UINT WM_CANDIED_SYNTH_RESIZE = WM_APP + 0x3C2u;
static const UINT WM_CANDIED_SYNTH_KEY = WM_APP + 0x3C3u;
static const UINT WM_CANDIED_INPUT_CONTROL = WM_APP + 0x3C4u;
static const UINT WM_CANDIED_STAGE_CLICKED = WM_APP + 0x3C5u;

static const LONG CANDIED_INPUT_FLAG_HUMAN_ACTIVE = 0x1;
static const LONG CANDIED_INPUT_FLAG_AGENT_MODE = 0x2;

static const WPARAM CANDIED_INPUT_CTRL_ACQUIRE_HUMAN = 1u;
static const WPARAM CANDIED_INPUT_CTRL_RELEASE_FOCUS = 2u;
static const WPARAM CANDIED_INPUT_CTRL_ENTER_AGENT = 3u;

#pragma pack(push, 8)
struct CandiedViewportHeader {
    uint32_t Magic;
    uint32_t Version;
    volatile LONG VirtualWidth;
    volatile LONG VirtualHeight;
    volatile LONG64 TargetHwnd;
    volatile LONG ConfigSequence;
    volatile LONG ShimActive;
    volatile LONG DxgiHooked;
    volatile LONG Subclassed;
    volatile LONG CaptureRequestSeq;
    volatile LONG CaptureReadySeq;
    volatile LONG CapturedWidth;
    volatile LONG CapturedHeight;
    volatile LONG CapturedStride;
    volatile LONG CaptureFormat; // 1 = BGRA8 opaque
    volatile LONG64 DxgiOutputHwnd;
    uint32_t MaxPixelBytes;
    volatile LONG InputFlags;
};
#pragma pack(pop)

static_assert(sizeof(CandiedViewportHeader) == 80, "CandiedViewportHeader must be exactly 80 bytes.");
