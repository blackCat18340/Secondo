<p align="center">
  <img
    src="docs/assets/screenbridge-icon.png"
    alt="ScreenBridge"
    width="160">
</p>

<h1 align="center">ScreenBridge</h1>

<p align="center">
  <strong>把 Android 裝置變成 Windows 的有線 USB 外接螢幕。</strong>
</p>

<p align="center">
  <a href="https://github.com/danielChinPai/ScreenBridge-Releases/releases/latest">下載最新版本</a>
  ·
  <a href="docs/BUILDING.md">建置指南</a>
  ·
  <a href="docs/ARCHITECTURE.md">系統架構</a>
</p>

ScreenBridge 會在 Windows 建立獨立的虛擬顯示器，將延伸桌面經由 USB
傳送至 Android 裝置，並把裝置端的觸控輸入回傳給 Windows。每個虛擬
螢幕都有獨立的顯示設定、裝置配對與串流工作階段。

## 主要功能

- 最多同時建立 4 個獨立虛擬螢幕，分別串流至不同的 Android 裝置
- 提供原生解析度，以及 `2560 × 1600`、`2560 × 1440`、
  `1920 × 1200`、`1920 × 1080` 的橫向與直向模式
- 提供 `50`、`60`、`90`、`120`、`144`、`165 FPS`，並依裝置原生
  更新率限制可選上限
- 以 DXGI Desktop Duplication、D3D11 與 GPU H.264 硬體編碼建立
  低延遲串流
- 透過 Android MediaCodec 解碼，畫面維持原始比例並自動配合裝置方向
- 支援裝置端觸控操作與 Windows 游標回饋
- 首次連線使用六位數配對碼，Windows 與 Android 可分別記住配對
- 自動偵測接收端 App，經使用者確認後透過 USB 完成安裝
- 記住每個螢幕的位置、解析度、更新率、方向、位元率、觸控設定與
  指派裝置
- 支援系統匣背景執行、單一執行個體、檢查更新與解除安裝
- 串流與 USB 充電可同時運作

## 系統需求

### 使用 ScreenBridge

- Windows 11 x64
- Android 11 或更新版本
- 支援 H.264 硬體編碼的 GPU
- 可傳輸資料的 USB 連線
- Android USB 偵錯
- 安裝顯示驅動程式所需的系統管理員權限

高解析度與高更新率模式建議使用 USB 3.x 連接埠及線材。筆記型電腦的
電源模式與 GPU 驅動設定會直接影響可達到的 FPS。

## 安裝與開始使用

1. 從 [ScreenBridge Releases](https://github.com/danielChinPai/ScreenBridge-Releases/releases/latest)
   下載最新的 `ScreenBridge-<版本>-win-x64-setup.exe`。
2. 執行安裝程式。安裝過程會加入 ScreenBridge 顯示驅動程式，並可建立
   桌面與開始功能表捷徑。
3. 在 Android 裝置開啟「開發人員選項」與「USB 偵錯」，再以 USB
   連接 Windows。
4. 開啟 ScreenBridge，按下「＋」新增螢幕。
5. 在螢幕設定中選擇 Android 裝置、解析度、FPS、位元率與觸控功能，
   接著套用設定。
6. 按下「開始串流」。接收端 App 尚未安裝時，ScreenBridge 會先詢問
   是否安裝；首次連線時，請在 Windows 與 Android 核對配對碼。

關閉主視窗後，ScreenBridge 會留在 Windows 系統匣並維持目前的串流。
從系統匣選單可重新開啟視窗或完整結束程式。

> [!NOTE]
> 目前的 `0.x` 版本屬於 Alpha 階段，安裝程式會安裝測試簽章的
> ScreenBridge IddCx 顯示驅動程式。

## 串流架構

```mermaid
flowchart LR
    Desktop["Windows 桌面"] --> Display["ScreenBridge IddCx<br>虛擬顯示器"]
    Display --> Capture["DXGI Desktop Duplication"]
    Capture --> Convert["D3D11 BGRA → NV12"]
    Convert --> Encode["GPU H.264 硬體編碼"]
    Encode --> Host["ScreenBridge Host"]
    Host --> USB["ADB USB 通道"]
    USB --> Decode["Android MediaCodec"]
    Decode --> Surface["全螢幕 SurfaceView"]
    Surface --> Touch["Windows Touch Injection"]
    Touch --> Desktop
```

Windows 端會依顯示器所屬 GPU 選擇編碼路徑：

- NVIDIA：NVENC
- Intel：oneVPL Quick Sync
- 其他支援的顯示卡：Media Foundation 硬體 H.264 編碼器

每個串流工作階段綁定一個虛擬顯示器與一個 Android USB 裝置，並使用
獨立的擷取、編碼、傳輸與解碼流程。

## 專案結構

| 路徑 | 內容 |
| --- | --- |
| `android/` | Android 接收端、MediaCodec 解碼與觸控回傳 |
| `windows/driver/` | IddCx 虛擬顯示驅動程式 |
| `windows/native/` | 顯示控制、D3D11 擷取與硬體 H.264 編碼 |
| `windows/src/` | Windows UI、Display Agent、Host 與共用程式庫 |
| `protocol/` | ScreenBridge 封包協定 |
| `installer/` | Windows 安裝程式設定 |
| `scripts/` | 開發環境、建置、封裝與驅動管理腳本 |
| `docs/` | 建置及架構文件 |

## 從原始碼建置

### 開發環境

- Windows 11 x64
- .NET 10 SDK
- Visual Studio 2022 C++ Build Tools
- Windows 11 SDK 與 Windows Driver Kit
- JDK 17
- Inno Setup 6 或 7

### 建置步驟

```powershell
git clone https://github.com/danielChinPai/ScreenBridge.git
cd ScreenBridge

.\scripts\setup-android.ps1
.\scripts\build-package.ps1
.\scripts\build-installer.ps1
```

建置結果：

- 應用程式封裝：`artifacts/ScreenBridge`
- Windows 安裝程式：`artifacts/installer`

`setup-android.ps1` 會在專案的 `.tools` 目錄準備 Android SDK 35 與
Gradle。`build-package.ps1` 會建置 Windows 應用程式、原生擷取程式、
IddCx 顯示驅動與 Android App；`build-installer.ps1` 會產生單一
Windows x64 安裝檔。

更完整的建置與簽章流程請參閱
[docs/BUILDING.md](docs/BUILDING.md)，元件之間的責任與資料流請參閱
[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)。

## 授權

ScreenBridge 專案程式碼目前保留所有權利。第三方元件及其授權資訊列於
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
