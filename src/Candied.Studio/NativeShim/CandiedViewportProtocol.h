#pragma once

#include <stdint.h>
#include <windows.h>

static const uint32_t CANDIED_VIEWPORT_MAGIC = 0x434E4456u; // 'CNDV'
static const uint32_t CANDIED_VIEWPORT_VERSION = 1u;
static const uint32_t CANDIED_MAX_PIXEL_BYTES = 2560u * 1440u * 4u; // 14,745,600 bytes
static const UINT WM_CANDIED_SYNTH_MOUSE = WM_APP + 0x3C1u;
static const UINT WM_CANDIED_SYNTH_RESIZE = WM_APP + 0x3C2u;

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
    uint32_t Reserved;
};
#pragma pack(pop)

static_assert(sizeof(CandiedViewportHeader) == 80, "CandiedViewportHeader must be exactly 80 bytes.");
