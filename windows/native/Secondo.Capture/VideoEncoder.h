#pragma once

#include <cstdint>
#include <vector>

struct ID3D11Texture2D;

struct EncodedPacket
{
    std::vector<uint8_t> Data;
    bool KeyFrame = false;
};

class IVideoEncoder
{
public:
    virtual ~IVideoEncoder() = default;

    virtual EncodedPacket Encode(
        uint64_t frameIndex,
        bool forceKeyFrame) = 0;

    virtual EncodedPacket EncodeTexture(
        ID3D11Texture2D* inputTexture,
        uint64_t frameIndex,
        bool forceKeyFrame)
    {
        (void) inputTexture;
        return Encode(frameIndex, forceKeyFrame);
    }

    virtual void SetBitrateMbps(uint32_t bitrateMbps) = 0;
};
