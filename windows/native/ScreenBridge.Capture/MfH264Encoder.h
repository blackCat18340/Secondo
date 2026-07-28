#pragma once

#include "VideoEncoder.h"

#include <d3d11.h>

#include <cstdint>
#include <memory>

std::unique_ptr<IVideoEncoder> CreateMfVideoEncoder(
    ID3D11Device* device,
    ID3D11Texture2D* inputTexture,
    const LUID& adapterLuid,
    uint32_t width,
    uint32_t height,
    uint32_t fps,
    uint32_t bitrateMbps,
    bool hevc);
