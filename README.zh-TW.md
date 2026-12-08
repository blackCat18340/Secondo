<img src="assets/banner.zh-TW.webp" alt="Secondo：一台 Android 裝置，四種接上電腦的方式" width="100%">

[下載](https://github.com/blackCat18340/Secondo/releases/latest) · [版本紀錄](https://github.com/blackCat18340/Secondo/releases) · [English](README.md)

**Secondo** 是 Windows 11 主程式搭配 Flutter 行動 App（`Android`、`iOS`），可以把手機或平板當成
Windows 的副螢幕、虛擬控制台、USB 媒體面板或觸控板。電腦和裝置透過 USB 或區域網路直接連線，
不需註冊帳號，資料也不經過雲端。

## 功能

### 螢幕

把 Android 裝置加成 Windows 的一塊螢幕，最多四塊。使用裝置的原生解析度，更新率最高
165 FPS（依裝置螢幕而定），並可為每個副螢幕獨立切換 **低延遲** 模式，在最順滑緩衝與最快反應間自由選擇。可以直接在裝置上以觸控操作 Windows。

### 虛擬控制台

用按鍵、旋鈕和推桿排出自己的控制台，可分成多頁並依目前前景 Windows 程式自動切換。同一顆按鍵可分別設定短按、長按與連按兩下，並支援：

- 開啟程式、輸入文字、送出快捷鍵與控制 OBS
- 控制 Spotify 播放與音量
- 播放音效，亦可透過麥克風 APO 混入現有麥克風
- 本機區域網路控制智慧燈具（開關、亮度、色溫、顏色）
- 顯示即時 CPU、GPU 等硬體感測器數值

亦可在 Windows 桌面上以置頂視窗開啟控制台。

### 媒體面板

透過 USB 連接裝置，持續顯示圖片、GIF、影片，以及即時的 CPU、GPU、記憶體、儲存和網路數值，
適合放在機殼內或桌上。內建 20 組預設版面，支援自動啟動與 USB 斷線自動重連（僅支援 USB）。

### 觸控板

不建立虛擬螢幕，專將裝置作為 Windows 精確式觸控板使用：點擊、拖曳、雙指捲動與縮放，以及三指、四指 Windows 手勢。

## 效能

以下數據以 **Secondo 1.1.0** 在 NVIDIA GeForce RTX 5080（NVENC、HEVC、50 Mbps）
搭配 Lenovo TB373FU 平板（Android 16，原生 `2944 × 1840 @ 144 Hz`）透過 Wi-Fi 實測。
實測 FPS 與掉幀率取自 OS 層 `SurfaceFlinger --latency`（`PresentFence`），UDP 零遺失；
解碼與顯示延遲為中位數（P50，自幀送入解碼至 VSync 呈現）。

<table>
  <thead>
    <tr>
      <th rowspan="2" align="left">解析度</th>
      <th rowspan="2" align="right">目標</th>
      <th colspan="3" align="center">預設模式（Cap 3）</th>
      <th colspan="3" align="center">低延遲模式（Cap 2）</th>
    </tr>
    <tr>
      <th align="right">FPS</th>
      <th align="right">掉幀</th>
      <th align="right">延遲</th>
      <th align="right">FPS</th>
      <th align="right">掉幀</th>
      <th align="right">延遲</th>
    </tr>
  </thead>
  <tbody>
    <tr><td>1920&nbsp;×&nbsp;1080</td><td align="right">60&nbsp;Hz</td><td align="right">60.0</td><td align="right">0.27%</td><td align="right">29.7&nbsp;ms</td><td align="right">59.5</td><td align="right">0.82%</td><td align="right">20.8&nbsp;ms</td></tr>
    <tr><td>1920&nbsp;×&nbsp;1080</td><td align="right">120&nbsp;Hz</td><td align="right">119.2</td><td align="right">0.68%</td><td align="right">22.8&nbsp;ms</td><td align="right">116.6</td><td align="right">2.90%</td><td align="right">15.5&nbsp;ms</td></tr>
    <tr><td>1920&nbsp;×&nbsp;1080</td><td align="right">144&nbsp;Hz</td><td align="right">143.6</td><td align="right">0.23%</td><td align="right">22.1&nbsp;ms</td><td align="right">142.9</td><td align="right">0.68%</td><td align="right">17.5&nbsp;ms</td></tr>
    <tr><td>2560&nbsp;×&nbsp;1440</td><td align="right">60&nbsp;Hz</td><td align="right">60.0</td><td align="right">0.00%</td><td align="right">27.9&nbsp;ms</td><td align="right">59.6</td><td align="right">0.68%</td><td align="right">21.7&nbsp;ms</td></tr>
    <tr><td>2560&nbsp;×&nbsp;1440</td><td align="right">120&nbsp;Hz</td><td align="right">116.6</td><td align="right">2.85%</td><td align="right">24.5&nbsp;ms</td><td align="right">117.6</td><td align="right">2.04%</td><td align="right">15.2&nbsp;ms</td></tr>
    <tr><td>2560&nbsp;×&nbsp;1440</td><td align="right">144&nbsp;Hz</td><td align="right">143.4</td><td align="right">0.34%</td><td align="right">22.8&nbsp;ms</td><td align="right">142.9</td><td align="right">0.68%</td><td align="right">17.5&nbsp;ms</td></tr>
    <tr><td>2944&nbsp;×&nbsp;1840*</td><td align="right">60&nbsp;Hz</td><td align="right">59.9</td><td align="right">0.27%</td><td align="right">30.1&nbsp;ms</td><td align="right">59.1</td><td align="right">1.49%</td><td align="right">23.1&nbsp;ms</td></tr>
    <tr><td>2944&nbsp;×&nbsp;1840*</td><td align="right">120&nbsp;Hz</td><td align="right">118.0</td><td align="right">1.70%</td><td align="right">24.2&nbsp;ms</td><td align="right">118.8</td><td align="right">1.01%</td><td align="right">21.9&nbsp;ms</td></tr>
    <tr><td>2944&nbsp;×&nbsp;1840*</td><td align="right">144&nbsp;Hz</td><td align="right">143.9</td><td align="right">0.00%</td><td align="right">24.2&nbsp;ms</td><td align="right">141.2</td><td align="right">1.87%</td><td align="right">15.2&nbsp;ms</td></tr>
    <tr><td>3840&nbsp;×&nbsp;2160</td><td align="right">60&nbsp;Hz</td><td align="right">60.1</td><td align="right">0.00%</td><td align="right">34.5&nbsp;ms</td><td align="right">59.7</td><td align="right">0.81%</td><td align="right">24.1&nbsp;ms</td></tr>
    <tr><td>3840&nbsp;×&nbsp;2160</td><td align="right">120&nbsp;Hz</td><td align="right">118.2</td><td align="right">1.55%</td><td align="right">25.4&nbsp;ms</td><td align="right">118.5</td><td align="right">1.28%</td><td align="right">20.3&nbsp;ms</td></tr>
    <tr><td>3840&nbsp;×&nbsp;2160</td><td align="right">144&nbsp;Hz</td><td align="right">143.6</td><td align="right">0.17%</td><td align="right">24.5&nbsp;ms</td><td align="right">143.2</td><td align="right">0.51%</td><td align="right">17.3&nbsp;ms</td></tr>
  </tbody>
</table>

<sub>* 測試平板（Lenovo TB373FU）原生解析度；延遲為平板端解碼至呈現中位數（P50）。</sub>

- **預設模式**（Cap 3 排程緩衝）：全 12 組平均面板掉幀僅 **0.67%**，原生 `2944 × 1840 @ 144 FPS` 與 `4K @ 60 FPS` 達 **0.00%** 零掉幀，144 FPS 下 P99 幀間隔抖動僅 `0.38–0.66 ms`。
- **低延遲模式**（Cap 2 緩衝）：解碼至顯示延遲壓低至 144 FPS **15.2–17.5 ms**、60 FPS **20.8–24.1 ms**（支援時自動以 120 Hz 整數倍頻呈現），全 12 組平均掉幀 **1.23%**。
- 電腦端 NVENC 編碼約 **0.7–1.8 ms**（1080p 至 4K），Wi-Fi 往返時間約 **4 ms**。

## 安裝

1. 從 [Releases](https://github.com/blackCat18340/Secondo/releases/latest) 下載
   `Secondo-<版本>-win-x64-setup.exe` 並執行。安裝驅動程式時需要系統管理員權限。
2. 在 Secondo 開啟 **設定 › Android App › 取得 App**，用手機掃描 QR Code 安裝 App。
   用 USB 連接的話，開啟 USB 偵錯後，Secondo 會詢問要不要幫你安裝。
3. 開啟 Android App。在 Secondo 按 **+**，選擇 **螢幕**、**虛擬控制台**、**媒體面板**
   或 **觸控板**。
4. 選擇裝置後開始。第一次連線時，確認兩邊顯示的六位數配對碼相同。

關掉主視窗後，Secondo 會留在通知區域繼續執行。

<details>
<summary>選用：連接 Spotify</summary>

用自己的 Spotify Premium 帳號在
[Spotify 開發者頁面](https://developer.spotify.com/dashboard/create)建立 Web API
應用程式，把 `http://127.0.0.1:28187/spotify/` 加為 Redirect URI，再到 Secondo 的
**連接 Spotify** 對話框填入它的 Client ID。

</details>

## 執行需求

- Windows 11 x64（安裝驅動程式時需要系統管理員權限）
- Android 11 以上
- 支援硬體 H.264 編碼之 GPU（HEVC 需電腦 GPU 與 Android 裝置雙端支援）；已於 RTX 3070 Ti、RTX 5080 與 Intel Iris Xe Graphics 實測
- 可傳輸資料之 USB 線並開啟 USB 偵錯，或連至同一區域網路（建議 5 / 6 GHz）

> [!IMPORTANT]
> 虛擬螢幕（`SecondoIdd`）與虛擬輸入（`SecondoInput`）驅動程式使用測試簽署。安裝程式會將 Secondo 驅動憑證加入「受信任的根憑證授權單位」與「受信任的發行者」，解除安裝時會一併移除。

## 疑難排解

- **Android App 顯示「啟動失敗，請重試」：** 有其他程式佔用了它的網路埠（TCP 28183、UDP 28182），例如舊版 ScreenBridge App。強制停止或解除安裝後重新開啟 Secondo。
- **Wi-Fi 找不到裝置：** 讓 Android App 停在前景，並確認兩台裝置連在同一個區域網路（訪客網路通常會隔離裝置）。
- **USB 接上後沒有出現裝置：** 使用可傳輸資料的線，開啟 USB 偵錯並在裝置上允許授權。
- **其他問題：** 開啟 **設定 › 診斷日誌 › 檢視日誌**，可篩選與匯出診斷日誌。

## 目錄結構

| 路徑 | 用途 |
|---|---|
| `windows/src/` | Windows 受控程式與函式庫：WPF 主介面（`Secondo.App`）、串流／工作階段宿主（`Secondo.Host`）、通訊協定（`Secondo.Protocol`），以及音訊、硬體監控與顯示代理程式（`Secondo.Audio`、`Secondo.AudioAgent`、`Secondo.DisplayAgent`、`Secondo.Monitoring`、`Secondo.MonitorAgent`、`Secondo.Windows`、`Secondo.DeckPluginSdk`） |
| `windows/driver/` | 虛擬螢幕驅動程式（`SecondoIdd`，IddCx）與虛擬 HID 輸入驅動程式（`SecondoInput`） |
| `windows/native/` | 原生 C++ DXGI + NVENC/AMF/QSV 擷取編碼器（`Secondo.Capture`）、麥克風 APO（`Secondo.MicApo`）、原生輔助程式（`Secondo.Native`）與本機 Spotify client-protocol 用 Rust 輔助程式（`secondo-spotify`） |
| `windows/tests/` | 自動化驗證與介面預覽測試工具（`Secondo.DisplayCheck`、`Secondo.DeckPreview`、`Secondo.AudioCheck`、`Secondo.SpotifyCheck`） |
| `mobile/` | Flutter 接收端（`lib/`）、Android Java/Kotlin/C++ 解碼與 VSync 排程／CPU 拓樸／JCA 加密（`android/`）、iOS 專案（`ios/`），以及 Dart／JVM 單元測試（`test/`、`android/app/src/test/`） |
| `installer/` 與 `scripts/` | Inno Setup 安裝腳本（`Secondo.iss`）及建置、簽章、驅動安裝、驗收等 PowerShell 腳本 |
| `assets/` | 應用程式圖示、控制台圖示定義、媒體面板預設版面與封面橫幅（`assets/banner*.webp`） |
| `docs/` | 系統架構、建置流程與通訊協定規格 |

以下為 `.gitignore` 忽略之本機開發目錄：

- `.tools/` — 專案專用 Android SDK（`setup-android.ps1`）、固定版 Flutter SDK（`setup-flutter.ps1`）、pub cache 與隨附字型
- `secrets/` — Android 發行簽章金鑰與 `secrets/android/signing.properties`
- `artifacts/` — 建置封裝、安裝程式、manifest、測試截圖與效能報告

## 建置與本機安裝

於 **Windows 11 x64** 專案根目錄執行。建置需求：

- [global.json](global.json) 指定的 .NET SDK（`10.0.302`）
- Visual Studio 2022（含 MSVC v143 x64 與 Spectre 緩解函式庫）
- Windows 11 SDK（`10.0.26100`）與對應版 Windows Driver Kit（WDK）
- JDK 17（`javac` 於 `PATH`）、Rust stable（`x86_64-pc-windows-msvc`）與 Inno Setup 6 或 7

首次建置前初始化專案專屬 Android 與 Flutter 工具鏈：

```powershell
.\scripts\setup-android.ps1
.\scripts\setup-flutter.ps1
```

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
cargo build --release --locked --manifest-path .\windows\native\secondo-spotify\Cargo.toml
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
| [docs/PROTOCOL.md](docs/PROTOCOL.md) | 通訊協定規格（TCP 控制、UDP 視訊／FEC、配對與遙測） |
| [mobile/README.md](mobile/README.md) | Flutter 行動接收端建置與 iOS／Codemagic 說明 |

## 授權

Secondo 原創原始碼採用 [MIT License](LICENSE) 授權。`windows/driver/` 中衍生自
Microsoft Windows Driver Samples 之部分維持 Microsoft Public License
（[MS-PL](windows/driver/LICENSE)）授權。第三方元件與授權條款列於
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
