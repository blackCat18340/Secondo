#pragma once

#include <cstdint>
#include <vector>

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

    virtual void SetBitrateMbps(uint32_t bitrateMbps) = 0;
};
