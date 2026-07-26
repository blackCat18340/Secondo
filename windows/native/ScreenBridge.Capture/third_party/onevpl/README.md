# Intel oneVPL dispatcher

This directory contains the Intel oneVPL 2.17 API headers and the Windows
x64 dispatcher used by ScreenBridge's Intel Quick Sync encoder.

- Upstream: https://github.com/intel/libvpl
- Source revision: `674d015bcb294bc39fa276e99a652ea045423e82`
- License: MIT (`LICENSE.txt`)
- Dispatcher build: Release x64, shared library, static MSVC runtime

The Intel GPU implementation is supplied by the installed Intel graphics
driver. ScreenBridge falls back to its Media Foundation encoder when a
compatible oneVPL GPU implementation is unavailable.
