# DroidDeck 第三方组件

便携版内嵌 scrcpy 的官方 Windows x64 压缩包和 QRCoder 的 .NET Framework 4.0 程序集。DroidDeck 未修改这些第三方二进制文件。各组件的版权与许可归其原作者，许可原文见 `notices/`。

| 组件 | 许可与声明 | 来源 |
| --- | --- | --- |
| scrcpy 5.1 客户端与服务端 | [Apache 2.0](notices/scrcpy-Apache-2.0.txt) · © 2018 Genymobile，© 2018–2026 Romain Vimont | [源码](https://github.com/Genymobile/scrcpy/tree/v5.1) · [Win64 包](https://github.com/Genymobile/scrcpy/releases/download/v5.1/scrcpy-win64-v5.1.zip) |
| Android SDK Platform-Tools 37.0.4 中的 adb.exe 和两个 AdbWin DLL | [Google 原包完整 NOTICE](notices/Android-Platform-Tools-NOTICE.txt)，含 Apache 2.0 等各项声明 | [ADB 上游](https://android.googlesource.com/platform/packages/modules/adb/) · [取用文件清单](https://github.com/Genymobile/scrcpy/blob/v5.1/app/deps/adb_windows.sh) |
| FFmpeg 9.1 的 avcodec、avformat、avutil、swresample | [LGPL 2.1 或更高版本](notices/LGPL-2.1.txt) · © FFmpeg 开发者 | [源码](https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz) · [构建选项](https://github.com/Genymobile/scrcpy/blob/v5.1/app/deps/ffmpeg.sh) |
| libusb 1.0.30 | [LGPL 2.1 或更高版本](notices/LGPL-2.1.txt) | [源码](https://github.com/libusb/libusb/tree/v1.0.30) |
| SDL 3.4.22 | [zlib](notices/SDL-zlib.txt) | [源码](https://github.com/libsdl-org/SDL/tree/release-3.4.22) |
| dav1d 1.5.5 | [BSD 2-Clause](notices/dav1d-BSD-2-Clause.txt) | [源码](https://downloads.videolan.org/pub/videolan/dav1d/1.5.5/dav1d-1.5.5.tar.xz) |
| zlib 1.3.1 | [zlib](notices/zlib.txt) | [源码](https://zlib.net/fossils/zlib-1.3.1.tar.gz) |
| QRCoder 1.10.0 | [MIT](notices/QRCoder-MIT.txt) | [对应提交](https://github.com/Shane32/QRCoder/tree/5b9e5213b89adacf5354a7297b1c32ffb6507676) · [NuGet 包](https://api.nuget.org/v3-flatcontainer/qrcoder/1.10.0/qrcoder.1.10.0.nupkg) |

## 对应源码

scrcpy 动态加载 FFmpeg 与 libusb。发布二进制时，请在同一下载位置同时提供 `DroidDeck-dependency-sources.zip`。该文件可用仓库根目录的 `dependency-sources.ps1` 生成，运行软件无需下载它。包内含原始源码、校验值及 scrcpy 的 [Windows 构建脚本](https://github.com/Genymobile/scrcpy/blob/v5.1/release/build_windows.sh)。源码范围不含 Google 的整套 Android SDK。ADB 三个文件与 Google 原包逐一核对，未重建 Google 的构建环境。zlib 版本依据 FFmpeg DLL 中的版本标识，未确认发行版的补丁集。

## 下载校验

- [scrcpy 官方 Win64 SHA-256](https://github.com/Genymobile/scrcpy/blob/v5.1/doc/windows.md) 为 `c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4`。
- QRCoder 完整包的本地 SHA-256 为 `83f6eeaa4151fd990c8187b0797341bcee00a598a9d41940fca4cfd69d5c6254`。其 SHA-512 与 [NuGet 官方元数据](https://api.nuget.org/v3/catalog0/data/2026.12.19.05.32.21/qrcoder.1.10.0.json) 相符。
