# Secondo 系統架構

[English](ARCHITECTURE.md) | **繁體中文**

適用版本：**Secondo 1.1.0**。變更內容見 [GitHub Releases](https://github.com/blackCat18340/Secondo-Release/releases)。

Secondo 將 Android 裝置呈現為獨立的 Windows IddCx 顯示器。每個執行中的
顯示器都有隔離的擷取、編碼、傳輸、解碼與輸入工作階段。串流可使用 ADB USB
直接通道或已驗證的區域 Wi-Fi 傳輸。觸控板工作階段透過相同的配對與傳輸機制傳送
原始多點接觸資料。USB 媒體面板則傳送受管理的圖片或影片素材，不建立 Windows
顯示器。

## 系統概觀

```mermaid
flowchart LR
    subgraph WINDOWS["Windows"]
        DWM["DWM"] --> IDD["Secondo IddCx 顯示器"]
        IDD --> DDA["DXGI Desktop Duplication"]
        DDA --> CURSOR["D3D11 桌面與游標合成"]
        CURSOR --> NV12["D3D11 BGRA 轉 NV12"]
        NV12 --> ENCODER["顯示 GPU 的 H.264 或 HEVC 編碼器"]
        ENCODER --> PIPE["Named pipe"]
        PIPE --> HOST["Secondo Host"]
        LIBRARY["受管理的媒體庫"] --> HOST
        HOST --> WINTOUCH["Windows 合成觸控輸入"]
        HOST --> VHID["Secondo 虛擬 HID 游標"]
        VHID --> HIDCLASS["Windows HID 輸入堆疊"]
        HOST --> WINGESTURE["Windows 滾輪與手勢輸入"]
    end

    subgraph TRANSPORT["傳輸"]
        HOST <--> USB["ADB forwarding USB socket"]
        HOST <--> CONTROL["已驗證加密 TCP 控制與輸入"]
        HOST --> VIDEO["已驗證加密且具節奏控制的 UDP 影像"]
        VIDEO --> FEC["有界重排與 Reed-Solomon 修復"]
    end

    subgraph ANDROID["Android 接收端"]
        USB --> CODEC["MediaCodec"]
        FEC --> CODEC
        CODEC --> SURFACE["SurfaceView"]
        DISPLAYTOUCH["顯示器觸控接觸資料"] --> USB
        DISPLAYTOUCH --> CONTROL
        PAD["原始觸控板接觸資料"] --> USB
        PAD --> CONTROL
        USB --> MEDIA["媒體快取與面板畫面"]
    end
```

## 元件

| 元件 | 職責 |
| --- | --- |
| `Secondo.App` | WPF 使用者介面、裝置探索、顯示配置、配對、設定、媒體庫與工作階段生命週期 |
| `Secondo.Audio` | 音效版解碼、透過 Windows 預設輸出播放音效，以及與原麥克風注入服務通訊 |
| `Secondo.AudioAgent` | 將音效 PCM 傳給麥克風 APO 的 Windows 服務 |
| `Secondo.MicApo` | 將音效混入選定實體麥克風的原生 APO |
| `Secondo.DeckPluginSdk` | 受控 Virtual Deck 外掛使用的公開介面 |
| `Secondo.DisplayAgent` | 以提高權限建立及探測 software display adapter |
| `Secondo.Monitoring` | 硬體感測器收集，以及與提權代理程式溝通的 named-pipe 介面 |
| `Secondo.MonitorAgent` | 以提高權限讀取需要 ring-0 存取的硬體感測器 |
| `Secondo.Native` | software-device 與驅動程式控制操作的原生 bridge |
| `SecondoIdd` | IddCx 介面卡、顯示器 connector、EDID 產生與顯示模式發佈 |
| `SecondoInput` | 提供觸控板游標移動與按鍵報告的 UMDF 虛擬 HID 驅動程式 |
| `Secondo.Capture` | DDA 擷取、游標合成、D3D11 轉換，以及 H.264 或 HEVC 硬體編碼 |
| `Secondo.Host` | USB／Wi-Fi 工作階段、已驗證握手、影像與媒體傳輸、傳輸回饋、顯示器觸控與觸控板輸入注入 |
| `Secondo.Protocol` | 封包 framing、網路安全、UDP 影像 framing、Reed-Solomon 修復、顯示器觸控與原始觸控板 frame 定義 |
| Android 接收端 | 探索、配對、傳輸驗證、封包修復、MediaCodec 解碼、媒體呈現、顯示器觸控傳送與原始觸控板取樣 |

## 顯示器生命週期

顯示介面卡使用一個固定的 software-device 身分。Display Agent 會在安裝或應用程式
第一次啟動時建立介面卡；一般操作則由 Windows UI 開啟驅動程式控制介面。

UI 管理最多四個顯示器插槽。新增顯示器時，會指派可用的 connector index，並將下列
身分資料送給驅動程式：

- 原生寬度與高度
- 實體寬度與高度（毫米）
- 固定 connector index
- 固定 monitor container 身分

驅動程式依資料建立 EDID，並發佈原生模式及內建的橫向與直向模式。Windows 接著透過
DisplayConfig 將該顯示器連接到延伸桌面。

替換 Android 指派時，Secondo 插槽會保持不變。若新裝置的原生尺寸或實體尺寸
不同，UI 會替換該插槽的顯示器身分、等待顯示拓撲穩定，再還原已儲存的顯示狀態。
其他執行中的 Secondo 插槽會保留自己的顯示器物件與串流工作階段。

新增虛擬螢幕時，若偵測到 Wallpaper Engine 正在執行且其受管螢幕對照表未包含新螢幕，
`WallpaperEngineMonitorGuard` 會短暫等待其寫回設定；若仍未更新，則以 `-silent`
模式優雅重啟 Wallpaper Engine，讓副螢幕桌布維持正常運作。

## 顯示器狀態

Secondo 會為每個 connector 在下列檔案儲存一筆記錄：

```text
%LOCALAPPDATA%\Secondo\display-settings.json
```

每筆記錄包含：

- 桌面位置
- 解析度與更新率
- 方向與 fixed-output mode
- 原生解析度與實體尺寸
- 編碼器碼率
- 影像編碼格式
- 低延遲模式（`lowLatencyMode`：預設 Cap 3 或低延遲 Cap 2）
- Android 裝置指派
- 觸控設定

儲存區也會記錄每個 Android serial 最後選取的更新率。插槽恢復時，Secondo 會
還原 Windows 配置與串流設定。改指派其他裝置時，會先調整原生尺寸及該裝置的更新率
偏好，再重新連接顯示器。

應用程式偏好儲存在 `%LOCALAPPDATA%\Secondo\application-settings.json`；
Windows 配對中繼資料儲存在 `%LOCALAPPDATA%\Secondo\pairing.json`，配對 token
本身則存於 Windows 認證管理員（`CredentialVault`），舊版明文會在啟動時自動遷移並
清除。無法解析或版本不符的設定檔會被隔離保留，而非靜默覆寫。

媒體面板定義儲存在 `%LOCALAPPDATA%\Secondo\media-panel-settings.json`。
匯入內容會複製到 `%LOCALAPPDATA%\Secondo\media-library`，因此移動原始檔案
不會破壞已指派的面板。

## 串流生命週期

每個執行中的串流都會建立一個 `Secondo.Host` 程序。

1. UI 驗證所選顯示器與 Android 裝置。
2. 接收端能力提供原生像素尺寸、實體尺寸與最高更新率。
3. UI 驗證配對並取得已授權的配對 token。
4. USB 會為 Android 使用者目前的 profile 啟動接收端並建立專用 ADB forwarding；
   Wi-Fi 則直接連接接收端的區域 TCP listener。
5. Windows 傳送 `Hello`；Android 驗證關係並回傳 `Capabilities`。
6. Wi-Fi 工作階段以已記住的配對 secret 與全新 nonce 推導雙向控制金鑰及獨立影像
   金鑰；USB 沿用直接封包串流。
7. Windows 傳送 `VideoConfig` 並啟動原生擷取程序。
8. USB 將所選編碼格式的每個 access unit 包成 `VideoFrame` 封包；Wi-Fi 對 access
   unit 加密一次、切成 UDP shard，並加入自適應 Reed-Solomon parity。
9. Android 在有界期限內重排並修復網路 shard，驗證完整影格後送入 MediaCodec。
   觸控封包則沿控制通道反向傳送。
10. 接收端回饋遺失、修復、jitter、組合時間、queue drop、關鍵影格需求與播放遙測
    （含晶振速率同步用的 `recommendedRatePpm`）。網路傳送端依 queue 與 jitter
    壓力平滑控制節奏，parity 跟隨實際傳輸遺失率，擷取節拍則以 ±1000 ppm 鎖定面板
    真實刷新率。
11. FEC 等級改變時，傳送端重新計算編碼器碼率，並在不重啟擷取的情況下重新設定
    硬體編碼器。
12. 工作階段結束時取消擷取，並只關閉該串流使用的傳輸資源。

每個同時執行的串流都使用自己的 Host 程序、顯示器路徑、接收端指派與傳輸工作階段。
USB 串流另擁有自己的 ADB forwarding port 與 Android serial；Wi-Fi 串流則擁有自己的
TCP 連線、UDP port、隨機 session ID 與 session keys。

## 擷取與編碼

### GPU 選擇

Host 會解析所選虛擬顯示器所屬的 DXGI adapter。`Secondo.Capture` 會在該 adapter
分別建立擷取與編碼 D3D11 裝置，使桌面擷取、色彩轉換與編碼都留在顯示器所屬 GPU。
這對混合 GPU 筆電尤其重要。

編碼器依顯示 adapter 選擇：

| 顯示 GPU | 編碼器 |
| --- | --- |
| NVIDIA | NVENC |
| AMD | AMF（`AmfEncoder`） |
| Intel | oneVPL Quick Sync |
| 其他支援的 adapter | Media Foundation 硬體影像編碼器 |

### 執行緒與 texture 所有權

擷取與編碼使用不同的 worker thread 與 D3D11 裝置。有界的共用 BGRA texture pool
連接兩者。每個 texture 會在兩個裝置上開啟，並以 `IDXGIKeyedMutex` 同步，讓擷取與
轉換命令能各自排入佇列，同時讓每個裝置保有自己的 immediate context。

擷取 worker：

1. 阻塞等待 `IDXGIOutputDuplication::AcquireNextFrame`。
2. 依 DDA pointer metadata 更新游標位置與形狀。
3. 不需要合成游標時，將桌面直接複製到 pool texture。
4. 只有需要合成游標時才使用乾淨桌面快取。
5. 將 texture 所有權交給編碼裝置，並只發佈最新完成的影格。

編碼 worker：

1. 等待新的擷取 surface。
2. 取得共用 BGRA texture 所有權。
3. 使用編碼裝置的 D3D11 video processor 轉為 NV12。
4. 將 BGRA texture 歸還擷取 pool。
5. 將 NV12 texture 送入所選硬體編碼器。
6. 透過 named pipe 將每個 Annex-B access unit 寫給 Host。

擷取 worker 會把更新率限制在設定 FPS。畫面不變時會等待 DDA 回報桌面或游標更新。
condition-variable handoff 會在新內容抵達時立即喚醒編碼器，避免累積過時 surface。
DDA timeout 會在短暫等待前釋放裝置，避免閒置輸出長時間占用 D3D11 device lock。

Intel GPU 的 NV12 texture 會建立成共用 D3D11 encoder surface，再匯入 oneVPL；
NVENC 則直接註冊 D3D11 input resource。texture pool 讓資源配置不出現在逐影格路徑。

### 影格與延遲策略

- 新連線從 IDR 影格開始。
- 每個 IDR 前都會重送 H.264 SPS/PPS 或 HEVC VPS/SPS/PPS。
- 設定 FPS 是上限；輸出沒有變化時編碼器保持閒置。
- 已編碼的參考影格在 Host 與 Android decoder 中維持順序。
- Socket 與 decoder queue 保持有界容量，使背壓靠近來源。
- Android 端由 `FramePacingScheduler` 在 `URGENT_DISPLAY` 執行緒預掛
  `Choreographer` VSync，並將解碼後的畫面釋放至物理 VSync 格點。預設模式採用 3 幀
  輸出佇列（Cap 3）與自適應防抖緩衝以維持零掉格節奏；開啟單一副螢幕的**低延遲**開關
  時則改用 2 幀佇列（Cap 2）以縮短操作反應時間。
- `PlayoutTelemetry` 會持續估算面板真實 VSync 週期，並透過 `StreamFeedback` 回傳
  `recommendedRatePpm`（±1000 ppm）；`NativeCaptureSource` 將 `rate_ppm` 傳給
  `Secondo.Capture` 微調擷取頻率，消除長時鐘飄。
- `CpuTopologyScheduler`（搭配 JNI `cpu_affinity.cpp`）於執行期讀取 sysfs CPU 拓樸
  與 `cpuset`，將解碼、MediaCodec 與 VSync 執行緒固定在非 Prime 大核上，不對機型寫死，
  並於工作階段結束時完整還原親和性。
- 串流目標為 60 FPS 且裝置面板支援時，Android 優先選用 2× 整數倍頻（120 Hz）面板模式，
  避免高解析度下受限於 60 Hz 緊迫的鎖存視窗而掉格。
- Android 控制通道的 AES-256-GCM 加解密透過平台 JCA（`ControlChannelCrypto` /
  `AndroidOpenSSL` ARMv8 硬體指令）執行，取代純 Dart 實作。

### 與前景工作負載共存

擷取 worker 使用 `THREAD_PRIORITY_HIGHEST`，編碼 worker 使用
`THREAD_PRIORITY_ABOVE_NORMAL`。DDA 等待實際顯示更新，共用 surface queue 只保留
最新完成的影格，閒置時也不排入硬體編碼工作。這些策略避免串流在前景遊戲後方累積
GPU 工作。

## 傳輸

### USB

Host 的每個 ADB 操作都會指定所選 Android serial。它會啟動目前 Android 使用者的
receiver Activity、等待該使用者的 bridge socket，再建立從專用 loopback TCP port
到該 socket 的 ADB forwarding。

連線會雙向承載 Secondo packet framing：

- Windows 到 Android：握手、影像設定、已編碼 access unit 與媒體面板內容
- Android 到 Windows：能力、配對回應與觸控 frame

封包格式定義於 [`docs/PROTOCOL.md`](PROTOCOL.md)。

### 區域 Wi-Fi

Android 接收端會以綁定 nonce 的 UDP 探索回應，在區域 IPv4 網路宣告固定裝置身分。
USB 與 Wi-Fi 同時可用時，Windows UI 會將相同身分合併。選擇與占用依實體裝置身分，
而非傳輸標籤判斷。探索回應也會回報接收端版本與支援的網路更新協定。

Android Activity 擁有 UDP discovery socket、TCP control listener、畫面呈現、配對提示、
解碼 surface 與觸控輸入。只有 receiver Activity 執行時才能進行區域 Wi-Fi 探索。

執行中的接收端會依已授權串流工作階段直接回傳 streaming flag。Windows 會獨立於 ADB
列舉更新占用狀態、在每個選擇器中保留裝置並標示忙碌，且只有擁有本機工作階段的顯示器
能繼續選擇它。Android 接收端會拒絕執行期間額外的 USB 或網路工作階段，因此其他 Host
無法取代目前串流。

安裝接收端前，Windows 設定對話框可在 TCP 28185 啟動具 token 的區域 HTTP endpoint，
並產生 APK URL 的 QR Code。endpoint 只提供 Windows 安裝中內嵌的 APK，且只在下載對話框
開啟時存在。安裝程式只允許區域子網路連到此 port，並在解除安裝時移除規則。

較舊且支援更新的接收端，可透過專用且已驗證的工作階段取得 Windows 安裝內嵌的 APK。
連線會重用已記住的配對 secret，以全新雙向 AES-256-GCM 金鑰加密，並且只接受與已安裝
接收端使用相同憑證簽署的 Secondo 套件。Android 原生 package installer 會暫存 APK，
並要求裝置使用者核准安裝。

網路資料平面會分開處理延遲敏感流量：

| 通道 | 內容 | 可靠性策略 |
| --- | --- | --- |
| 加密 TCP 控制 | 握手、能力、影像設定、時間同步、回饋與觸控 | 有序且可靠 |
| 加密 UDP 影像 | 切成 1,156-byte shard 的 H.264 或 HEVC access unit | 有界重排、Reed-Solomon 修復，之後捨棄並要求 IDR |

UDP datagram 上限為 1,200 bytes，避免一般區域網路上的 IP fragmentation。每組最多包含
16 個 data shard。傳送端從兩個 parity shard 開始，並依接收端遺失回饋在一至四個之間
調整。Datagram pacing 會將一個影格分散到大部分 frame interval；設定碼率則限制包含
parity 與 header 在內的完整加密 UDP 流量。扣除目前 parity 比例與 datagram header 後，
剩餘預算才交給編碼器。接收端回饋會在遺失發生時立即提高 parity，連線健康一段時間後
再逐步把容量還給編碼器。Windows 的網路工作階段也會讓連接的 WLAN 介面維持
media-streaming mode，直到工作階段結束。

接收端最多保留四個 frame assembly，deadline 依目標 FPS 計算並限制在 2 至 8 毫秒。
延遲或無法修復的參考影格會被丟棄，相關影格則等到新 IDR 抵達。這些限制優先保留最新
畫面，而不是等待過時影格最終送達。

## 配對

Windows 擁有固定 `hostId`。新關係以配對連線開始，兩端會顯示相同的六位數字。
Windows 與 Android 可分別決定是否保留回傳的 256-bit token。

USB 配對使用直接 ADB tunnel。網路配對會在兩端建立暫時性 P-256 ECDH key，並依完整
握手 transcript 推導顯示的六位數 short-authentication string。配對 token 在網路傳遞
期間持續使用該交換推導的 AES-256-GCM 金鑰加密。

已記住的 Wi-Fi 串流會將 token 作為 pre-shared secret。HMAC proof 驗證兩端，
HKDF-SHA256 則以每次連線全新的 256-bit nonce 推導 host-to-device、device-to-host 與
video key。控制封包 header 作為 associated data 驗證，payload 使用 AES-256-GCM。
影像 frame 在 fragmentation 與 FEC 前使用獨立 AES-256-GCM 驗證與加密。驗證失敗會
終止受影響的工作階段。

## 觸控輸入

Android 接收端將 MotionEvent contact 轉成正規化 `TouchFrame` 封包。每個 frame 最多
包含十個 contact，以及 contact ID、座標、壓力和 down、move、up 或 cancel 狀態。

Host 將正規化座標映射到所選虛擬顯示器目前的桌面範圍，再透過 Windows synthetic
pointer API 提交。單點輸入也會更新 Windows 滑鼠位置，使硬體游標持續顯示在擷取畫面。

影像傳送與觸控接收由獨立非同步工作執行。USB 共用全雙工 forwarding socket；Wi-Fi
使用 TCP 控制通道傳送觸控、獨立 UDP 通道傳送影像。觸控封包很小，不會等待影像編碼
或 frame write。實體 Windows 鍵盤與滑鼠仍完全使用原生輸入路徑。

## 觸控板模式

Windows UI 會在四個虛擬顯示器插槽之外建立一個持久化觸控板配件。即使同一實體
Android 身分同時透過 USB 與 Wi-Fi 出現，也不能同時用於顯示器與觸控板工作階段。

Android 將最多五個 pointer 映射成固定 contact ID，並傳送有序 `TouchpadContacts`
frame，內容包含實體座標、壓力、接觸幾何、可信度及 100-microsecond scan time。
歷史 MotionEvent sample 會保留在有界非同步 queue，讓 Host 在不阻塞 UI thread 的
情況下取得裝置可用觸控取樣率。

Host 以百分之一英吋進行手勢辨識，並在可用時採用觸控硬體回報的解析度。它會排除手掌、
套用依速度調整且不合併 mouse event 的游標濾波，並以實體距離門檻區分移動、輕觸與雙擊
拖曳。游標與按鍵事件透過 `SecondoInput` UMDF HID minidriver 及 Windows HID
輸入堆疊送出，因此在提權與安全 Windows 畫面仍能使用。Host 也會透過 Windows 輸入
路徑產生具衰減慣性的高解析度雙指捲動、方向鎖定的上一頁與下一頁、縮放、工作檢視、
應用程式切換、虛擬桌面切換及選用三指拖曳。確認點擊、拖曳鎖定與多指手勢後，會先將
結果回傳 Android，再產生震動回饋。

## 媒體面板模式

Windows UI 可儲存多個具名稱的媒體面板。每個面板都有自己的 USB Android 指派、
媒體素材、方向、縮放模式、焦點偏移與自動啟動設定。一台實體 Android 裝置只能屬於
一個面板，也不能與執行中的顯示器或觸控板共用。

匯入的 JPG、PNG、GIF、WebP、MP4 與 WebM 檔案會複製到本機媒體庫，單檔上限
512 MiB。Host 會在設定階段傳送素材描述、`designAspect`、字型（若接收端支援）與
SHA-256 hash。接收端依版面的 `designAspect` 定位圖層與元件，確保在不同螢幕長寬比
裝置上維持對齊，並重用 hash 相符的快取素材或以有界協定封包接收未快取檔案，驗證長度
與 hash 後在專用全螢幕媒體畫面呈現。媒體傳輸不會啟動桌面擷取、D3D11 轉換、硬體編碼
或 Secondo 低延遲影像解碼器。

版面也可包含硬體監控元件，用來即時顯示感測器數值而非媒體檔案。當版面含有監控元件時，
Host 每秒取樣一次並透過 `MediaMetrics` 傳送。大部分讀數由 Host 自身取得；需要 ring-0
權限的 CPU 溫度、功耗、時脈與儲存指標，則由 Host 提權啟動 `Secondo.MonitorAgent`，
透過驗證過用戶端身分的每工作階段 named pipe 取得，並隨面板關閉而結束。只有版面實際
需要這些指標時才會觸發提權提示。

所有感測器皆視為選用：機器未提供、讀取失敗、拒絕提權或代理程式中途結束時，該數值會以
缺漏處理並在接收端顯示為破折號（`—`）。監控永遠不會中斷面板，也不會重複送出過期讀數。

已指派面板可在 USB 裝置出現時啟動。啟動只會在有界次數內重試；手動停止面板後，
目前應用程式執行期間不會再自動重新啟動。

監控元件的螢光在電腦與手機上完全相同。編輯器（`MediaGlow.cs`）與接收端
（`mobile/lib/ui/media_widget.dart` 的 `glowAlpha`）以同一套 CPU 演算法計算
螢光，不使用 WPF 與 Flutter 各自的模糊效果，因為兩者對顏色與模糊寬度的處理
不同。`MediaPanelChecks.cs` 與 `mobile/test/media_glow_test.dart` 共用同一組
測試向量，確保兩邊一致；要改就兩邊一起改。手機在 UI 執行緒以外逐一計算各
元件的螢光，新螢光算好之前沿用舊的，因此讀數更新不會讓動畫圖層卡頓。

## 虛擬控制台

虛擬控制台不會建立 Windows 顯示器或影像串流。Windows 編輯器儲存情境設定、分頁、
網格與按鍵；按鍵可跨越多格、固定於各分頁，並依每個動作的 `press` 欄位分成短按、
連按兩下與長按群組。Host 以自己的版面解析按鍵 ID，再執行符合條件的動作。
Android 只繪製控制台並回傳操作，不提供可執行命令或本機路徑。

前景程式、音訊與硬體感測器監視器會透過與輸入迴圈共用的序列化封包寫入器發出
`VirtualDeckState` 更新，調整作用中情境或按鍵的標題、啟用狀態、作用狀態、圖示、
顏色、即時數值、範圍、單位與趨勢歷史。硬體監控按鍵會探索 LibreHardwareMonitor
公開的所有感測器，而不限於媒體面板的固定指標清單；單一收集器服務該工作階段中的所有
監控按鍵，缺漏讀數只會停用對應按鍵，絕不重播過期數值。編輯器預設先列出免提權可用的
感測器，僅在使用者明確執行完整掃描時才請隔離的 `MonitorAgent` 回報需 ring-0 權限的
完整清單，主介面本身保持非提權執行。PNG、JPEG、SVG、動畫 GIF 與動畫 WebP 素材與
媒體面板共用內容雜湊快取，啟用前會驗證長度與 SHA-256。

桌面控制台沿用同一份版面、監控與動作執行器。**Key Size** 會同時改變開啟時的
桌面視窗與按鍵尺寸，不影響編輯器縮放或 Android 版面。

## Spotify 歌曲清單

Virtual Deck 透過 Windows 的 Spotify 帳號連線，自動跟隨 Windows 播放器回報的播放來源，
讀取正在播放的清單或目前佇列。
Host 在本機保留歌曲 URI 與播放清單位置，只傳送不透明的列 ID、顯示資訊及封面網址。
點選歌曲時，Host 會核對快取與播放清單位置，再指定本機 Windows Spotify 播放。
桌面清單使用虛擬化列；Android 只繪製可見列並提供原生觸控捲動。兩端皆快取封面，
播放狀態更新時保留捲動位置，並以背景標示正在播放的歌曲。捲動接近底部時請求下一頁；
重繪或刷新同一批歌曲不會重複發出分頁請求。
切換清單時，不透明的 context ID 會讓捲動位置重設；點選歌曲前會核對目前播放來源，
避免舊清單的點擊重新啟動已切換的播放來源。

Windows 回報新歌曲或恢復播放時，共用播放器快取會進入最長八秒的啟動視窗。
播放器回應為空時，請求可在 500 ms 後重新讀取，不會沿用一般的 30 秒快取。
多個元件仍共用同一個進行中的讀取並遵守速率限制；確認本機播放器後立即結束啟動
視窗。取得播放來源期間，歌曲清單顯示既有的載入中狀態。

自 2026 年 2 月起，Spotify Web API 只把歌單的曲目回傳給擁有者或協作者。
其他歌單由 `secondo-spotify.exe`（以 librespot 實作）透過 Spotify 的用戶端
協定讀取，access token 經 stdin 傳入。公開的嵌入頁面只用來取得封面：拿來讀
歌單時上限 100 首，順序也可能與聽眾看到的不同（見 `SpotifyEmbedPlaylist.cs`）。

## 音效混音

`Secondo.Audio` 解碼音效，送往 Windows 預設播放裝置，並透過
`SecondoAudio` 服務將音效樣本送到選定麥克風的 endpoint APO。EFX APO 將音效
混入麥克風擷取串流，語音軟體繼續選用該實體麥克風，不需要虛擬音源線或替代輸入。

每個音效動作儲存自己的 0～200% 音量。獨立的 0～100% 音效總音量與麥克風選擇
儲存在此電腦的 `%LOCALAPPDATA%\Secondo\soundboard.json`，不放入共用控制台
版面。兩條輸出路徑的音效貢獻皆為「音效樣本 × 按鍵音量 × 總音量」；總音量也會影響
正在播放的音效，不改變人聲增益。APO 會將最後混音樣本限制在有效輸出範圍內。

控制台設定提供麥克風與總音量；音效動作設定提供個別音量與播放／停止選項。
音效元件庫另有「停止所有音效」。

## Deck 狀態契約

Deck 回報包含 `stateSession`、`sequence`、`source`、`quality` 與 `observedAt`。
接收端拒絕重複、過期及舊連線的狀態。OBS／監控的非同步讀取在開始前取得讀取版本；
操作會使之前與操作期間開始的舊讀取失效。Android 套用排入 UI 佇列的回呼時，也會
核對來源連線。接收端須宣告 `virtualDeckStateVersion: 1`，舊版需要更新。

已確認開／關、處理中（`…`）、未知／過期（`—`）分開顯示。讀取失敗可保留快取內容，
但不能將它當成目前已確認的播放狀態。拖曳預覽與正式觀測值分開保存。

Spotify 由每位使用者的 broker 共用播放快取與控制。Windows 本機讀值提供播放狀態；
雲端提供播放來源、Tracks 與收藏資訊。`Secondo.Host --spotify-capabilities`
不呼叫 Web API，回報前置條件、本機已確認能力、冷卻或不可用原因；可設定的路徑
不等同實測成功。只有來源改變、歌曲不變的情境仍靠輪詢，不宣告即時保證。
目前推薦佇列的直接選曲仍不可用：公開播放器 API 沒有直接選取既有佇列項目的操作。
可查閱 [Spotify 播放請求](https://developer.spotify.com/documentation/web-api/reference/start-a-users-playback)
與 [佇列讀取](https://developer.spotify.com/documentation/web-api/reference/get-queue)。

## 智慧家庭

Secondo 本身就是智慧家庭層：`windows/src/Secondo.Host/SmartHome/` 直接以各
品牌裝置的區域網路協定控制裝置。只有在必須從廠商帳號取得裝置的本機金鑰
（小米），或裝置沒有本機控制方式時（SwitchBot：Bot 是透過 Wi-Fi 集線器轉接
的藍牙裝置，官方 API 免費），才使用廠商帳號。不依賴任何付費方案或訂閱。

掃描會一次掃過所有支援的品牌，並以三個層級回報每台裝置自己的名稱與狀態：
可立即控制、已找到但需要金鑰、僅能識別。新增品牌只需加入一個回傳
`List<SmartHomeDevice>` 的探測，並登錄到 `SmartHome.ScanAsync`。

## 診斷

`Secondo.App`、`Secondo.Host` 與 `Secondo.DisplayAgent` 會在
`%LOCALAPPDATA%\Secondo\Logs` 寫入 JSON Lines。每個程序都透過背景工作的
有界 queue 寫入，擷取與輸入 thread 不會等待日誌檔案。

每筆記錄包含 run ID，並在適用時包含串流 session ID、顯示器插槽、雜湊後裝置 ID
與傳輸方式。Host 輸出、原生擷取錯誤、驅動程式探測、工作階段變更及彙總串流指標使用
相同格式。設定對話框可依層級、元件、工作階段、傳輸方式、時間或文字篩選，並匯出
篩選結果。

Android 接收端會分別回報影格就緒、MediaCodec 解碼與畫面呈現的時間，因此 Wi-Fi
指標能分辨解碼本身的耗時，以及在 Android 輸出 queue 與等待螢幕更新的時間。

日誌檔達到 5 MiB 時輪替，超過七天的檔案會被移除，整個目錄上限為 50 MiB。日誌不會
記錄配對 token、裝置 serial、觸控座標、按鍵內容或影格內容。
