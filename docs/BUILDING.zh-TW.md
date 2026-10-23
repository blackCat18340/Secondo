# 建置 ScreenBridge

[English](BUILDING.md) | **繁體中文**

適用版本：**ScreenBridge 0.8.1**；Android `versionCode` 為 **53**。
變更內容見[版本說明](RELEASE_NOTES.zh-TW.md)。

本指南涵蓋 Windows x64 應用程式套件、Android 接收端、IddCx 顯示驅動程式、
UMDF 虛擬輸入驅動程式，以及單一檔案 Windows 安裝程式。

## 交付驗證

`build-installer.ps1` 只發佈一次自包含套件，再以同一份內容編譯安裝程式。
`package-manifest.json` 記錄逐檔 SHA-256、原始碼指紋、Build ID 與 Android
版本碼；安裝程式旁會保留 `.exe.json` 收據與 `.exe.manifest.json` 檔案清單，
不隨暫存套件一起清除。打包途中修改原始碼會使建置失敗。

回歸檢查透過 `verify-acceptance.ps1` 分開執行，不是安裝包建置的必要關卡。
報告分別記錄建置、離線契約、WPF
渲染／處理函式、實際游標、Android 單元測試、套件內容、已安裝檔案與實機／
帳號驗收。`Pass`、`Fail`、`Blocked`、`NotRun` 不會混用；模擬資料測試不能算成
Spotify 實際帳號或 Android 實機通過。

```powershell
.\scripts\install-local.ps1
.\scripts\install-local.ps1 -VerifyOnly

# 安裝後可另外執行回歸檢查：
.\scripts\verify-acceptance.ps1 `
  -Installer artifacts\installer\ScreenBridge-0.8.1-win-x64-setup.exe `
  -Installed 'C:\Program Files\ScreenBridge'
```

`install-local.ps1` 會執行正式安裝程式，安裝後以保留的清單比對所有 App 檔案，
不再依賴已清除的暫存套件；
檔案時間不能當成替換完成的證據。打包收據會記錄 `PackageIntegrity: "Pass"`、
`ContractGate: "NotRun"` 與 `AcceptanceComplete: false`，不會將打包成功寫成實機或
帳號測試通過。只有要求完整驗收時才加上 `-RequireComplete`，必要證據缺少
或受阻時回傳代碼 2。實機紀錄須對應此次 Build ID 與原始碼指紋、宣告
`RunType: "live"`，包含案例 ID、結果與 `artifacts` 內證據檔的雜湊，
以 `-LiveEvidence` 傳入。

## 建置環境

請使用具備下列項目的 Windows 11 x64 開發電腦：

- .NET SDK `10.0.302`，或 `global.json` 選取的相容 SDK
- Visual Studio 2022 與 MSVC v143 x64 C++ 工具組
- MSVC Spectre 緩解程式庫
- Windows 11 SDK `10.0.26100`
- 對應 Windows 11 SDK 的 Windows Driver Kit
- JDK 17
- 用於產生安裝程式的 Inno Setup 6 或 7
- 用於 Spotify client-protocol helper 的 Rust stable 工具鏈；MSVC 為其 linker

原生擷取專案使用 C++20。Android 專案以 API 35 為目標，並需要 Java 17。

## 準備 Android 工具鏈

在專案根目錄執行：

```powershell
.\scripts\setup-android.ps1
```

腳本會在 `.tools` 下準備：

- Android command-line tools
- Android SDK Platform 35
- Android Build Tools 35.0.0
- Android Platform-Tools
- Gradle 8.9

它也會建立 `android/local.properties`，指向專案內的 SDK 路徑。

## 建置完整應用程式套件

標準 Release 建置命令：

```powershell
.\scripts\build-package.ps1 -Version 0.8.1 -Configuration Release
```

`build-package.ps1` 會自動建置 Rust Spotify helper。完整安裝程式建置會使用
獨立的 `artifacts/.build` 工作區，無論成功或失敗，都會清除封裝暫存、Rust、
.NET、Gradle、原生程式與驅動程式中間檔。`artifacts/installer` 只留下安裝檔、
打包收據與檔案清單。測試與渲染暫存放在 `artifacts/.build`；仍需保留的證據應先移出
暫存目錄。只有在診斷建置問題時，才需要對 `build-installer.ps1` 傳入
`-KeepBuildIntermediates`。

音效版透過 `ScreenBridge.AudioAgent` 與原生 `ScreenBridge.MicApo` 元件將音效
混入實體麥克風。套件會建置這兩個元件，不會建立虛擬音訊輸入裝置。
服務會將 APO 掛到選定的原麥克風，本機音效播放跟隨 Windows 預設輸出。每個音效
動作可設定 0～200% 音量，此電腦共用的音效總音量為 0～100%，不會改變麥克風人聲
音量。0.8.1 套件不包含 VB-CABLE。

README 使用的 [`vid/`](../vid/README.md) 影片與封面是正式文件素材，清理時必須保留。

腳本會依序建置：

1. `ScreenBridge.Native`
2. `ScreenBridge.Capture`
3. `ScreenBridgeIdd` 與 `ScreenBridgeInput`
4. `ScreenBridge.MicApo`
5. Android 接收端
6. 受控 Windows 應用程式與代理程式
7. 可散佈的應用程式目錄

輸出位置：

```text
artifacts\ScreenBridge
```

套件目錄：

| 路徑 | 內容 |
| --- | --- |
| `app\` | Windows UI 與原生顯示控制 bridge |
| `app\display-agent\` | 提權的顯示介面卡代理程式 |
| `app\monitor-agent\` | 隔離的硬體監控代理程式 |
| `app\audio-agent\` | 音訊服務、麥克風 APO 與自包含 runtime |
| `app\host\` | Host、原生擷取程序與 oneVPL dispatcher |
| `app\tools\adb\` | 隨附的 Android Platform-Tools runtime |
| `android\` | ScreenBridge Android APK |
| `driver\` | IddCx、UMDF 虛擬輸入驅動程式套件與測試憑證 |
| `scripts\` | 顯示／輸入驅動程式與麥克風 APO 的安裝及移除腳本 |
| `licenses\` | 隨附的第三方授權文件 |

應用程式套件會將已簽署的
`android\app\build\outputs\apk\release\app-release.apk` 內嵌為
`android\ScreenBridge-Android.apk`。

## 個別建置元件

### Android 接收端

建置 Debug APK：

```powershell
.\scripts\build-android.ps1
```

建置 Release APK：

```powershell
.\scripts\build-android.ps1 -Release
```

Release 建置會讀取 `android\signing.properties`：

```properties
storeFile=../secrets/android/screenbridge-release.jks
storePassword=<keystore password>
keyAlias=screenbridge
keyPassword=<key password>
```

請將引用的 keystore 與 `signing.properties` 排除在版本控制之外。每個公開 APK
都必須使用相同的簽署金鑰。

輸出位置：

```text
android\app\build\outputs\apk\debug\app-debug.apk
android\app\build\outputs\apk\release\app-release.apk
```

### Windows 原生元件

在 Visual Studio Developer PowerShell 執行：

```powershell
msbuild .\windows\native\ScreenBridge.Native\ScreenBridge.Native.vcxproj `
  /p:Configuration=Release `
  /p:Platform=x64 `
  /m:1

msbuild .\windows\native\ScreenBridge.Capture\ScreenBridge.Capture.vcxproj `
  /p:Configuration=Release `
  /p:Platform=x64 `
  /m:1

msbuild .\windows\driver\ScreenBridgeIdd.sln `
  /p:Configuration=Release `
  /p:Platform=x64 `
  /p:Inf2CatUseLocalTime=true `
  /m:1
```

### Windows 受控元件

```powershell
dotnet msbuild .\windows\ScreenBridge.sln `
  -restore `
  -p:Configuration=Release `
  -m:1 `
  -nr:false `
  -p:BuildInParallel=false
```

請先建置原生專案，再建置受控 solution，讓 WPF 應用程式能將
`ScreenBridge.Native.dll` 複製到輸出目錄。

## 建置 Windows 安裝程式

建立應用程式套件與安裝程式：

```powershell
.\scripts\build-installer.ps1 -Version 0.8.1
```

安裝程式建置會：

1. 建立 Release 應用程式套件。
2. 建置已簽署的 Android Release APK。
3. 將受控應用程式發佈為自包含 `win-x64` 檔案。
4. 加入隨附 runtime 與第三方授權文件。
5. 驗證必要檔案。
6. 編譯 Inno Setup 定義。

輸出位置：

```text
artifacts\installer\ScreenBridge-0.8.1-win-x64-setup.exe
```

版本參數會控制安裝程式檔名與中繼資料。請讓它與下方列出的 Windows 與 Android
版本欄位保持一致。

## 安裝已封裝的驅動程式

安裝程式會自動安裝驅動程式。若要安裝本機建置的應用程式套件，請開啟提權的
PowerShell 並執行：

```powershell
powershell -ExecutionPolicy Bypass `
  -File .\artifacts\ScreenBridge\scripts\install-driver.ps1
```

移除本機套件中的驅動程式：

```powershell
powershell -ExecutionPolicy Bypass `
  -File .\artifacts\ScreenBridge\scripts\uninstall-driver.ps1
```

安裝腳本會暫存兩個驅動程式套件、信任目前的測試憑證、在升級期間保留既有
ScreenBridge software-device 身分，並確認顯示與虛擬輸入介面已啟用。

## 版本更新檢查表

建立 Release 前更新所有產品版本：

| 檔案 | 欄位 |
| --- | --- |
| `windows/Directory.Build.props` | 受控應用程式版本 |
| `android/app/build.gradle.kts` | `versionName` 與遞增的 `versionCode` |
| `scripts/build-installer.ps1` | 預設安裝程式版本 |
| `installer/ScreenBridge.iss` | 預設 `MyAppVersion` |
| `windows/src/ScreenBridge.App/AndroidPairingService.cs` | 隨附接收端的版本名稱與版本碼 |
| `README*.md`、`docs/*.md`、`protocol/PROTOCOL.md` | 產品版本、實際行為與文件連結 |

0.8.1 的受控元件版本、Android `versionName`、隨附接收端版本名稱與安裝程式預設
版本皆為 `0.8.1`；兩個 Android 版本碼欄位皆為 `53`。協定編號獨立管理，不因更新
文件而改號。[編碼顯示卡文件](ENCODER_GPU.zh-TW.md) 仍是設計提案。

接著使用相同版本建置安裝程式：

```powershell
.\scripts\build-installer.ps1 -Version 0.8.1
```

## Release 簽署

已簽署的公開 Release 需要：

1. 用於 Release APK 的固定 Android 發行 keystore
2. 所有隨附 Windows 驅動程式套件的 Microsoft 簽署
3. Windows 安裝程式的 Authenticode 簽署
4. 在全新 Windows 11 x64 系統驗證安裝與升級

請將私密金鑰、憑證密碼與簽署屬性存放在專案之外，並透過受保護的 secret 提供給
自動建置流程。

## Release 驗證

發佈安裝程式前：

1. 在全新 Windows 11 x64 系統安裝。
2. 確認 ScreenBridge 顯示介面卡成功啟動。
3. 透過套件內的 USB 接收端流程連接並配對 Android 裝置。
4. 測試一種預設模式，以及裝置原生橫向與直向模式。
5. 在支援的硬體上驗證 H.264、HEVC、所選 FPS、觸控、游標顯示與 USB 重新連線。
6. 在相同區域網路保持接收端 Activity 開啟，確認裝置能被探索、跨 Host 串流占用狀態
   能即時更新，並在 Activity 關閉後消失。
7. 在輕微封包遺失下測試 Wi-Fi，確認修復後的影格乾淨、影格組合時間受限、關鍵影格
   能恢復畫面，且編碼碼率能隨 FEC 等級調整而不重新啟動擷取。
8. 測試多個獨立 ScreenBridge 顯示器，確認同一實體裝置的 USB 與 Wi-Fi 項目不能被
   重複指派。
9. 安裝較舊且支援更新的接收端，確認 Wi-Fi 探索會回報版本，並使用隨附 APK 完成
   已驗證的應用程式內更新。
10. 確認桌面未變更時編碼器會保持閒置。
11. 在高更新率串流旁執行高 GPU 負載應用程式，確認前景畫面更新率與實體鍵盤滑鼠輸入。
12. 新增觸控板，驗證 USB 與 Wi-Fi 游標移動、點擊、拖曳、慣性捲動、雙指上一頁與
    下一頁、縮放、手掌排除，以及三指與四指手勢。確認一般游標移動不會變成點擊或
    拖曳。啟用三指拖曳，確認它會取代三指應用程式手勢，並確認裝置不能同時指派給
    執行中的顯示器。開啟 UAC 確認畫面，確認游標移動與點擊仍可使用。
13. 將新版本直接安裝在上一個 Release 上。
14. 執行解除安裝，確認應用程式與驅動程式皆已移除。
