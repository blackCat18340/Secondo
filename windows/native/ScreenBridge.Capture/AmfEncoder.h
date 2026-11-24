#pragma once

#include "VideoEncoder.h"

#include <d3d11.h>

#include <cstdint>
#include <memory>

/// AMD's own encoder interface. Media Foundation can drive the same silicon,
/// but it exposes none of the low-latency controls this stream depends on:
/// no ultra-low-latency usage preset, no pre-analysis switch, no VBV sized
/// to a single frame.
std::unique_ptr<IVideoEncoder> CreateAmfVideoEncoder(
    ID3D11Device* device,
    ID3D11Texture2D* inputTexture,
    uint32_t width,
    uint32_t height,
    uint32_t fps,
    uint32_t bitrateMbps,
    bool hevc);
