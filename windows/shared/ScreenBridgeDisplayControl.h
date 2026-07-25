#pragma once

#include <winioctl.h>

// {6D5E0D8C-744E-4CF8-9E5F-2A0C6B543911}
static const GUID GUID_DEVINTERFACE_SCREENBRIDGE_DISPLAY =
{
    0x6d5e0d8c,
    0x744e,
    0x4cf8,
    { 0x9e, 0x5f, 0x2a, 0x0c, 0x6b, 0x54, 0x39, 0x11 }
};

#define IOCTL_SCREENBRIDGE_ADD_MONITOR \
    CTL_CODE( \
        FILE_DEVICE_UNKNOWN, \
        0x801, \
        METHOD_BUFFERED, \
        FILE_READ_ACCESS | FILE_WRITE_ACCESS)

#define IOCTL_SCREENBRIDGE_REMOVE_MONITOR \
    CTL_CODE( \
        FILE_DEVICE_UNKNOWN, \
        0x802, \
        METHOD_BUFFERED, \
        FILE_READ_ACCESS | FILE_WRITE_ACCESS)

#define IOCTL_SCREENBRIDGE_QUERY_VERSION \
    CTL_CODE( \
        FILE_DEVICE_UNKNOWN, \
        0x804, \
        METHOD_BUFFERED, \
        FILE_READ_ACCESS | FILE_WRITE_ACCESS)

struct SCREENBRIDGE_MONITOR_CREATE
{
    ULONG NativeWidth;
    ULONG NativeHeight;
    ULONG PhysicalWidthMm;
    ULONG PhysicalHeightMm;
};

struct SCREENBRIDGE_MONITOR_REPLACE
{
    ULONG MonitorIndex;
    ULONG NativeWidth;
    ULONG NativeHeight;
    ULONG PhysicalWidthMm;
    ULONG PhysicalHeightMm;
};

#define IOCTL_SCREENBRIDGE_REPLACE_MONITOR \
    CTL_CODE( \
        FILE_DEVICE_UNKNOWN, \
        0x806, \
        METHOD_BUFFERED, \
        FILE_READ_ACCESS | FILE_WRITE_ACCESS)

static constexpr ULONG SCREENBRIDGE_MAX_MONITORS = 4;
static constexpr ULONG SCREENBRIDGE_DRIVER_VERSION = 0x000A0000;
