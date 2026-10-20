<p align="center">
  <img
    src="windows/src/ScreenBridge.App/Assets/ScreenBridge-Windows.png"
    alt="ScreenBridge"
    width="160">
</p>

<h1 align="center">ScreenBridge</h1>

<p align="center">
  <a href="README.md">English</a> |
  <strong>繁體中文</strong>
</p>

<p align="center">
  <strong>透過 USB 或區域 Wi-Fi，將 Android 裝置變成 Windows 延伸螢幕。</strong>
</p>

<p align="center">
  <a href="https://github.com/blackCat18340/ScreenBridge-Releases/releases/latest">下載</a>
</p>

ScreenBridge 會在 Windows 建立獨立的虛擬顯示器，透過 USB 或區域 Wi-Fi
將延伸桌面傳送到 Android，並把觸控輸入送回 Windows。Android 裝置也能獨立
作為低延遲觸控板、用來持續顯示圖片、動畫與影片的 USB 媒體面板，或以大圖示操作
Windows 的虛擬控制台。每個工作階段
都有自己的裝置指派與配對狀態。

## 功能

### 虛擬顯示器

最多可建立四個獨立的 Windows 顯示器，並將每個顯示器分別指派給不同的 Android
裝置。每個顯示器都能個別設定解析度、更新率、編碼格式、碼率、傳輸方式、方向與觸控。

- 使用裝置原生解析度，並支援橫向與直向顯示模式
- 提供 `50`、`60`、`90`、`120`、`144` 與 `165 FPS`，上限依接收端原生更新率決定
- 使用 DXGI Desktop Duplication 與 D3D11 處理畫面，支援 H.264 或 HEVC 硬體編碼
- Android MediaCodec 硬體解碼與等比例畫面輸出
- 直接觸控操作，並在 Windows 顯示游標回饋
- 每個顯示器可獨立使用 USB 或區域 Wi-Fi

已實機測試的 GPU 包括 NVIDIA GeForce RTX 3070 Ti、NVIDIA GeForce RTX 5080
與 Intel Iris Xe Graphics。實際可達解析度與更新率仍會受到硬體編碼器、Android
裝置解碼能力、電源模式及連線品質影響。

**虛擬顯示器示範**

https://github.com/user-attachments/assets/a8c16f68-1d61-40cc-97c3-aa55971791f8

### 觸控板

不建立虛擬顯示器，直接將 Android 觸控螢幕作為 Windows 觸控板。

- 游標加速、輕觸點擊、輕觸拖曳與選用的三指拖曳
- 高解析度雙指捲動、縮放與震動回饋
- 瀏覽器上一頁與下一頁手勢
- Windows 三指與四指手勢
- 手掌排除、實體尺寸校正與自適應游標濾波
- 透過虛擬 HID 操作已提權視窗與安全確認畫面

### 媒體面板

將一台或多台 USB 連接的 Android 裝置作為機殼內、桌面或其他固定位置的媒體面板。
媒體面板不會建立 Windows 顯示器，也不會啟動桌面影像編碼器。

- 多個獨立媒體面板與持久化裝置指派
- 集中管理圖片、動畫與影片素材
- 多圖層版面，支援位置、尺寸、旋轉、透明度、裁切與適應方式
- 硬體監控元件，顯示 CPU、GPU、記憶體、儲存與網路讀數，每秒更新，可與素材並存
- 開機自動啟動與 USB 重新連線
- 每個面板使用獨立內容與版面

硬體不支援的讀數，以及使用者拒絕提權要求的讀數，會顯示為破折號；面板不會因為
感測器讀不到而中斷。

**媒體面板示範**

https://github.com/user-attachments/assets/e3a7b35f-6b84-472d-9483-05761e4b38f4

### 虛擬控制台

建立以大圖示為主的分頁控制介面，不會建立虛擬顯示器，也不會啟動影像串流。

- 玻璃質感按鈕、大圖示與可選的文字標籤
- 可直接輸入按鈕寬度與高度，並檢查畫布邊界與按鈕重疊
- 可拖曳排列、巢狀頁面、返回導覽，以及固定於所有頁面的控制項
- PNG、JPEG、SVG、動態 GIF、動態 WebP 圖示，並可分別設定啟用時外觀
- 可依序執行多個動作並設定延遲與條件；包含快捷鍵、文字、啟動程式、媒體、音量、音效、Webhook、OBS WebSocket 與 Windows 系統動作
- 依目前 Windows 前景程式自動切換情境設定
- Spotify 播放控制與可捲動歌曲清單，自動跟隨 Windows Spotify 正在播放的清單或佇列，顯示封面、歌手，並以背景標示正在播放的歌曲；點選可選取的播放清單歌曲後在 Windows 電腦播放。桌面控制台與 Android 均支援調整清單尺寸、字體、封面大小及歌手顯示，捲動接近底部時自動載入下一頁
- 音量、亮度、MIDI CC 及支援的智慧家庭功能，可在設定中選擇滑桿或旋鈕
- 智慧家庭控制：直接顯示 RGB 色盤（預設 `2 x 2`），邊框跟隨選色；亮度與色溫採用線性滑桿，開／關狀態使用綠／紅螢光邊框。支援 RGB 與色溫的燈泡可切換日光／彩光，日光模式下色盤會停用並變暗
- 可匯入、匯出包含圖示素材的 `.sbdeck` 備份
- ScreenBridge 原生 `.sbplugin` 動作、動態按鍵狀態與 .NET 外掛 SDK
- 系統監控按鍵可自動列出感測器，顯示目前、最低、最高或平均值，提供文字數值、圓形、線性條、迷你曲線與三段變色門檻。圖示區分 CPU、GPU、記憶體等硬體，調整按鍵尺寸後仍保留相同的感測器名稱與單位。完整掃描只會提權隔離的監控代理，不會讓主程式以系統管理員身分執行
- 可安裝標準 `.streamDeckPlugin` 套件；支援可執行外掛的 Stream Deck WebSocket 按鍵事件、即時標題、圖片、狀態、個別設定更新與內嵌 Property Inspector
- 可調整大小、保持最上層，並以 `Ctrl+Shift+Space` 在滑鼠位置叫出的桌面控制台
- 沿用 ScreenBridge 的 USB 或加密 Wi-Fi 連線

使用 Spotify Web API 功能時，先以自己的 Spotify Premium 帳號在
[Spotify 開發者頁面](https://developer.spotify.com/dashboard/create)建立 Web API 應用程式，
加入 `http://127.0.0.1:28187/spotify/` 作為 Redirect URI，再於 ScreenBridge 的
**連接 Spotify** 對話框填入該應用程式的 Client ID，完成帳號授權。

### 連線與 Android 接收端管理

- USB 直接傳輸與低延遲區域 Wi-Fi 傳輸
- 初次連線使用六位數配對碼，Windows 與 Android 可分別選擇是否記住裝置
- Wi-Fi 控制與影像流量皆經過驗證與加密
- 透過 USB 偵測接收端，並由使用者確認安裝
- 沒有 USB 線時，可掃描區域網路 QR Code 下載 Android 接收端
- 透過 Wi-Fi 偵測接收端版本，並在已驗證的連線內更新 APK
- 保留顯示器、觸控板、媒體面板與裝置指派

### 效能與診斷

- 事件驅動畫面擷取與有界共用 GPU texture pool，避免重複編碼靜止畫面及累積過時影格
- Wi-Fi 影像封包節奏控制、短期封包重排與自適應 Reed-Solomon 遺失修復
- 分別顯示傳輸、MediaCodec 解碼與 Android 畫面呈現延遲
- Windows 設定中的結構化診斷日誌，可依層級、元件、工作階段、傳輸方式、時間與文字篩選

## 系統需求

- Windows 11 x64
- Android 11 或更新版本
- 支援 H.264 硬體編碼的 GPU；HEVC 需要 Windows GPU 與 Android 接收端同時支援
- 支援資料傳輸且已啟用 Android USB 偵錯的 USB 連線，或位於相同區域 IPv4 網路的兩端裝置
- 安裝驅動程式所需的系統管理員權限

使用 Wi-Fi 時，建議採用干擾較少的 5 GHz 或 6 GHz 直接區域連線。筆電電源模式與
GPU 驅動設定會直接影響可達更新率。

## 安裝與開始使用

1. 從 [ScreenBridge Releases](https://github.com/blackCat18340/ScreenBridge-Releases/releases/latest)
   下載最新的 `ScreenBridge-<version>-win-x64-setup.exe`。
2. 執行安裝程式。安裝程式會部署 ScreenBridge 顯示與虛擬輸入驅動程式，並可建立
   桌面與開始功能表捷徑。
3. 使用 Wi-Fi 時，在 Android 開啟接收端，並於 Windows 搜尋或串流期間保持開啟；
   兩端必須連接相同區域網路。使用 USB 時，先啟用開發人員選項與 USB 偵錯，再以
   支援資料傳輸的線材連接 Windows。若沒有 USB 線，請在 Windows 開啟
   **設定 > Android 應用程式 > 取得應用程式**，再掃描區域下載 QR Code。
4. 開啟 ScreenBridge，選擇 `+`，再選擇 **顯示器**、**觸控板**、**媒體面板**或
   **虛擬控制台**。
5. 顯示器可設定 Android 裝置、傳輸方式、解析度、更新率、碼率、編碼格式與觸控。
   觸控板可設定裝置、游標、捲動、點擊與手勢行為。
6. 啟動顯示器、觸控板、媒體面板或虛擬控制台工作階段。必要時，ScreenBridge 會
   詢問是否透過
   USB 安裝接收端。第一次連線時，請在 Windows 與 Android 確認相同配對碼。

透過 Wi-Fi 發現舊版接收端時，ScreenBridge 會將裝置標示為需要更新。支援內建更新的
接收端可透過已驗證且加密的連線接收隨附 APK，之後由 Android 顯示必要的安裝確認畫面。

關閉主視窗後，ScreenBridge 與執行中的工作階段會留在 Windows 通知區域。可從通知區域
選單重新開啟視窗或結束程式。

> [!NOTE]
> 安裝程式使用測試簽署的 ScreenBridge 顯示與虛擬輸入驅動程式。

## 效能與輸入行為

設定的 FPS 是最高畫面更新率。ScreenBridge 只會在 DXGI 回報新的桌面或游標內容時送出
影格，因此靜止桌面顯示的 FPS 可能低於設定值，但不會降低動態畫面的流暢度。

畫面擷取與編碼分別在獨立的 D3D11 裝置與工作執行緒上執行，並透過有界共用 texture
pool 連接。編碼器只取用最新完成的畫面，並回收過時畫面，在限制延遲的同時保留 GPU
時間給遊戲與其他應用程式。

實體鍵盤與滑鼠維持原本的 Windows 輸入路徑。Android 觸控封包透過獨立的非同步控制
路徑送回，並映射成 Windows 合成觸控輸入。單點操作也會更新所選虛擬顯示器上的
Windows 游標。

觸控板模式會透過已配對的 USB 或加密 Wi-Fi 控制通道傳送有序的高頻率接觸資料，包括
穩定接觸 ID、位置、壓力、接觸尺寸、可信度與取樣時間。Host 會處理實體尺寸校正、手掌
排除、自適應低延遲游標濾波、明確的輕觸與拖曳門檻、高解析度慣性捲動、方向鎖定的瀏覽器
上一頁與下一頁、縮放，以及 Windows 三指或四指手勢。啟用三指拖曳後，可用它直接移動
項目與視窗，取代三指應用程式手勢。

Wi-Fi 控制與輸入使用已驗證的 AES-256-GCM TCP 通道。H.264 或 HEVC 影格使用獨立且具
節奏控制的 UDP 通道，每個影格只驗證與加密一次，再切分為小型 shard。有界重排視窗與
自適應 Reed-Solomon parity 可修復短暫封包遺失；逾時影格組合會被捨棄，無法修復時則要求
關鍵影格恢復解碼。接收端回饋會平滑調整傳輸節奏，並依遺失狀況調整 parity。設定的網路
碼率是完整傳輸預算，編碼器預算會依當前 FEC 與協定負擔重新計算：連線乾淨時將更多頻寬
交還影像編碼器，遺失增加時則保留更多修復容量。接收端會分別回報影格就緒、MediaCodec
解碼與畫面呈現時間，以區分解碼負擔、Android 輸出佇列等待與顯示更新等待。

## 從原始碼建置

建置環境需要：

- Windows 11 x64
- .NET 10 SDK
- Visual Studio 2022 C++ Build Tools
- Windows 11 SDK 與 Windows Driver Kit
- JDK 17
- 用於建立 Windows 安裝程式的 Inno Setup 6 或 7

```powershell
git clone https://github.com/blackCat18340/ScreenBridge.git
cd ScreenBridge

.\scripts\setup-android.ps1
.\scripts\build-package.ps1
.\scripts\build-installer.ps1
```

建置輸出：

- 應用程式套件：`artifacts/ScreenBridge`
- Windows 安裝程式：`artifacts/installer`

`setup-android.ps1` 會在 `.tools` 準備 Android SDK 35 與 Gradle。`build-package.ps1`
會建置 Windows 應用程式、原生擷取程序、IddCx 驅動程式與 Android 接收端。
`build-installer.ps1` 會建立 Windows x64 安裝程式。

## 開發者文件

- [建置與簽署流程](docs/BUILDING.zh-TW.md)
- [元件職責與資料流程](docs/ARCHITECTURE.zh-TW.md)
- [虛擬控制台外掛](docs/VIRTUAL_DECK_PLUGINS.zh-TW.md)
- [編碼顯示卡的選擇](docs/ENCODER_GPU.zh-TW.md)

## 授權

ScreenBridge 原始程式碼保留所有權利。第三方元件及其授權條款列於
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
