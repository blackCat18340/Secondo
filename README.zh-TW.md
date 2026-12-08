# Secondo（原始碼）

[English](README.md) | **繁體中文**

**Secondo** 的私人原始碼倉庫，包含 Windows 11 主程式與 Flutter 行動接收端
（`Android`、`iOS`），可透過 USB 或區域網路將手機／平板作為 Windows 副螢幕、
虛擬控制台、USB 媒體面板或觸控板使用，不經雲端亦無須帳號。

- **目前版本**：`1.1.0`（Android build `86`）— 詳見 [版本說明](docs/RELEASE_NOTES.zh-TW.md)
- **公開下載與使用者版 README**：
  [blackCat18340/Secondo-Release](https://github.com/blackCat18340/Secondo-Release)
  （公開版 README 來源存放於 [docs/release-readme/](docs/release-readme/README.zh-TW.md)；
  **原始碼絕不推送至公開倉庫**）

## 目錄結構

| 路徑 | 用途 |
|---|---|
| `windows/src/` | Windows 受控程式與函式庫：WPF 主介面（`Secondo.App`）、串流／工作階段宿主（`Secondo.Host`）、通訊協定（`Secondo.Protocol`），以及音訊、硬體監控與顯示代理程式（`Secondo.Audio`、`Secondo.AudioAgent`、`Secondo.DisplayAgent`、`Secondo.Monitoring`、`Secondo.MonitorAgent`、`Secondo.Windows`、`Secondo.DeckPluginSdk`） |
| `windows/driver/` | 虛擬螢幕驅動程式（`SecondoIdd`，IddCx）與虛擬 HID 輸入驅動程式（`SecondoInput`） |
| `windows/native/` | 原生 C++ DXGI + NVENC/AMF/QSV 擷取編碼器（`Secondo.Capture`）、麥克風 APO（`Secondo.MicApo`）與原生輔助程式（`Secondo.Native`） |
| `windows/tests/` | 自動化驗證與介面預覽測試工具（`Secondo.DisplayCheck`、`Secondo.DeckPreview`、`Secondo.AudioCheck`、`Secondo.SpotifyCheck`、`Secondo.SmartHomeScan`） |
| `mobile/` | Flutter 接收端（`lib/`）、Android Java/Kotlin/C++ 解碼與 VSync 排程／CPU 拓樸／JCA 加密（`android/`）、iOS 專案（`ios/`），以及 Dart／JVM 單元測試（`test/`、`android/app/src/test/`） |
| `rust/secondo-spotify/` | 本機 Spotify client-protocol 整合用 Rust 輔助程式 |
| `protocol/` | 通訊協定規格文件（[PROTOCOL.md](protocol/PROTOCOL.md)） |
| `installer/` 與 `scripts/` | Inno Setup 安裝腳本（`Secondo.iss`）及建置、簽章、驅動安裝、驗收等 PowerShell 腳本 |
| `assets/` | 應用程式圖示、控制台圖示定義、品牌規範與公開 README 封面橫幅（`assets/banner*.webp`） |
| `docs/` | 系統架構、建置流程、設計決策、效能紀錄、錄製指南、版本說明與公開 README 來源（`docs/release-readme/`） |

以下為 `.gitignore` 忽略之本機開發目錄：

- `.tools/` — 專案專用 Android SDK（`setup-android.ps1`）、固定版 Flutter SDK（`setup-flutter.ps1`）、pub cache 與隨附字型
- `secrets/` — Android 發行簽章金鑰（`screenbridge-release.jks`）與 `secrets/android/signing.properties`
- `artifacts/` — 建置封裝、安裝程式、manifest、測試截圖與效能報告

## 開發環境需求與初始化

於 **Windows 11 x64** 專案根目錄執行：

- [global.json](global.json) 指定的 .NET SDK（`10.0.302`）
- Visual Studio 2022（含 MSVC v143 x64 與 Spectre 緩解函式庫）
- Windows 11 SDK（`10.0.26100`）與對應版 Windows Driver Kit（WDK）
- JDK 17（`javac` 於 `PATH`）、Rust stable（`x86_64-pc-windows-msvc`）與 Inno Setup 6 或 7

首次建置前初始化專案專屬 Android 與 Flutter 工具鏈：

```powershell
.\scripts\setup-android.ps1
.\scripts\setup-flutter.ps1
```

## 建置與本機安裝

> [!NOTE]
> 執行 `build-installer.ps1` 與 `build-package.ps1` 時**請勿重導 stderr**
> （如 `2>&1`、`*>`）。在 Windows PowerShell 5.1 下，Cargo 寫入 stderr 的正常進度輸出會被誤判為終止錯誤。

```powershell
# 建置完整 Windows 安裝檔（含所有 Windows 程式、驅動、原生/Rust 輔助程式與簽章 Android APK）
.\scripts\build-installer.ps1 -Version 1.1.0

# 執行本機安裝並依 manifest 驗證已安裝檔案（會觸發 UAC）
.\scripts\install-local.ps1
.\scripts\install-local.ps1 -VerifyOnly

# 僅建置應用程式封裝（artifacts/Secondo）
.\scripts\build-package.ps1 -Version 1.1.0 -Configuration Release

# 僅建置 Android 接收端（Debug / 簽章 Release）
.\scripts\build-android.ps1
.\scripts\build-android.ps1 -Release

# 僅建置 Rust Spotify 輔助程式
cargo build --release --locked --manifest-path .\rust\secondo-spotify\Cargo.toml
```

部署至 `C:\Program Files\Secondo` 請一律透過安裝程式執行，以確保五個 .NET 程式共用
`app\dotnet` 私有執行階段並正確更新隨附的 `android\Secondo-Android.apk`。簽章設定、
驅動憑證與排錯細節請見 [docs/BUILDING.zh-TW.md](docs/BUILDING.zh-TW.md)。

## 測試與檢查

```powershell
# 副螢幕串流協定、排程與加密檢查
dotnet run --project windows/tests/Secondo.DisplayCheck/Secondo.DisplayCheck.csproj -c Release

# Windows 介面 / 虛擬控制台 / 媒體面板預覽檢查（帶入情境名稱）
dotnet run --project windows/tests/Secondo.DeckPreview/Secondo.DeckPreview.csproj -c Release -- <scenario>

# Flutter 靜態分析與單元／Widget 測試（使用 .tools/flutter）
$env:PUB_CACHE = (Resolve-Path .tools\pub-cache).Path
Push-Location mobile
..\.tools\flutter\bin\flutter.bat analyze --no-pub --fatal-infos
..\.tools\flutter\bin\flutter.bat test --no-pub
Pop-Location

# 共用控制台圖示一致性檢查
.\scripts\check-deck-icons.ps1
```

Android JVM 單元測試位於 `mobile/android/app/src/test/java/com/secondo/client/`。

## 開發文件索引

| 文件 | 說明 |
|---|---|
| [docs/ARCHITECTURE.zh-TW.md](docs/ARCHITECTURE.zh-TW.md) · [English](docs/ARCHITECTURE.md) | 系統架構、處理程序分工、傳輸機制、驅動與智慧家庭本機路徑 |
| [docs/BUILDING.zh-TW.md](docs/BUILDING.zh-TW.md) · [English](docs/BUILDING.md) | 工具鏈、簽章、封裝、本機部署與版本更新檢查清單 |
| [protocol/PROTOCOL.md](protocol/PROTOCOL.md) | 通訊協定規格（TCP 控制、UDP 視訊／FEC、配對與遙測） |
| [docs/DESIGN.md](docs/DESIGN.md) | UI/UX 設計偏好與產品決策紀錄 |
| [docs/PERFORMANCE.md](docs/PERFORMANCE.md) | 原生解析度串流原則與歷次效能實測紀錄 |
| [docs/RECORDING.md](docs/RECORDING.md) | 裝置端實機錄製與封面素材製作指南 |
| [docs/RELEASE_NOTES.zh-TW.md](docs/RELEASE_NOTES.zh-TW.md) · [English](docs/RELEASE_NOTES.md) | 版本更新紀錄與實機效能對照表 |
| [mobile/README.md](mobile/README.md) | Flutter 行動接收端建置與 iOS／Codemagic 說明 |
| [docs/release-readme/README.zh-TW.md](docs/release-readme/README.zh-TW.md) · [English](docs/release-readme/README.md) | 同步至公開倉庫 `Secondo-Release` 的使用者版 README 來源 |
| [AGENTS.md](AGENTS.md) | 專案協作規範、保留的 ScreenBridge 舊版相容名稱與約束 |

## 發佈新版本流程

1. 依 [docs/BUILDING.zh-TW.md](docs/BUILDING.zh-TW.md#更新版本) 同步所有版本欄位（只要接收端有更動，務必遞增 Android build 碼）。
2. 更新 [docs/RELEASE_NOTES.zh-TW.md](docs/RELEASE_NOTES.zh-TW.md)、[docs/RELEASE_NOTES.md](docs/RELEASE_NOTES.md) 與公開版 README 來源 [docs/release-readme/](docs/release-readme/README.zh-TW.md)。
3. 執行測試並建置 `artifacts\installer\Secondo-<版本>-win-x64-setup.exe`。
4. 在此私人倉庫（`blackCat18340/Secondo`）提交並建立 `v<版本>` 標籤。
5. **僅複製** `docs/release-readme/README.md`、`docs/release-readme/README.zh-TW.md`、`THIRD_PARTY_NOTICES.md` 與 `assets/banner*.webp` 至公開倉庫 `blackCat18340/Secondo-Release`，並建立 `v<版本>` Release 上傳安裝檔。

## 授權

Secondo 保留所有權利。第三方元件與授權條款列於 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
