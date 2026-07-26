#pragma once

#include "VideoEncoder.h"

#include <d3d11.h>

#include <cstdint>
#include <memory>

std::unique_ptr<IVideoEncoder> CreateMfH264Encoder(
    ID3D11Device* device,
    ID3D11Texture2D* inputTexture,
    const LUID& adapterLuid,
    bool preferLowPowerEncoder,
    uint32_t width,
    uint32_t height,
    uint32_t fps,
    uint32_t bitrateMbps);
