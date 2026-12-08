<img src="assets/banner.zh-TW.webp" alt="Secondo：一台 Android 裝置，四種接上電腦的方式" width="100%">

[下載](https://github.com/blackCat18340/Secondo-Release/releases/latest) · [版本紀錄](https://github.com/blackCat18340/Secondo-Release/releases) · [English](README.md)

</div>

Secondo 是 Windows 11 程式，搭配 Android App 使用，可以把 Android 手機或平板當成
Windows 的螢幕、虛擬控制台、媒體面板或觸控板。電腦和裝置用 USB 或區域網路直接連線，
不用註冊帳號，資料也不經過雲端。

## 功能

### 螢幕

把 Android 裝置加成 Windows 的一塊螢幕，最多四塊。使用裝置的原生解析度，更新率最高
165 FPS（依裝置螢幕而定），並可依需求開啟「低延遲」模式以縮短操作反應時間。可以直接
在裝置上用手指操作 Windows。

### 虛擬控制台

用按鍵、旋鈕和推桿排出自己的控制台，可以分成多頁，切到不同的 Windows 程式時自動換頁。
按鍵可以：

- 開啟程式、輸入文字、送出快捷鍵、控制 OBS
- 控制 Spotify 的播放和音量
- 播放音效，也可以混進麥克風
- 開關燈，調整亮度、色溫和顏色
- 顯示 CPU、GPU 等硬體數值

同一顆按鍵可以分別設定短按、長按和連按兩下。也可以在電腦桌面上開一個置頂的控制台。

### 媒體面板

裝置用 USB 接著電腦，持續顯示圖片、GIF、影片，以及即時的 CPU、GPU、記憶體、儲存和網路
數值，可以放在機殼裡或桌上。
內建 20 組預設版面。可以設定自動啟動，斷線後會自動重連。
只支援 USB，不支援 Wi-Fi。

### 觸控板

不建立螢幕，只把裝置當觸控板用：點擊、拖曳、雙指捲動和縮放，以及三指、四指的 Windows
手勢。

## 安裝

1. 從 [Releases](https://github.com/blackCat18340/Secondo-Release/releases/latest) 下載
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

## 系統需求

- Windows 11 x64，安裝時需要系統管理員權限
- Android 11 以上
- 支援硬體 H.264 編碼的 GPU；使用 HEVC 時，GPU 和 Android 裝置都要支援硬體編解碼
- 可傳輸資料的 USB 線並開啟 USB 偵錯，或兩台裝置連在同一個區域網路
  （5 GHz 或 6 GHz 較穩定）

已在 NVIDIA GeForce RTX 3070 Ti、RTX 5080 和 Intel Iris Xe Graphics 上測試。
實際的解析度和更新率，取決於編碼器、Android 解碼器、電源模式和連線品質。

> [!IMPORTANT]
> 螢幕和輸入驅動程式使用測試簽署。為了讓 Windows 載入它們，安裝程式會把 Secondo
> 驅動程式憑證加進這台電腦的「受信任的根憑證授權單位」和「受信任的發行者」。
> 解除安裝 Secondo 時會一併移除。

## 效能

測試環境為 NVIDIA GeForce RTX 5080（NVENC、HEVC）搭配 Lenovo TB373FU 平板，透過
Wi-Fi 播放捲動和動態的測試畫面。數值為中位數，兩種畫面結果不同時列出範圍。

| 解析度 | 更新率 | 電腦端編碼 | 平板端解碼與顯示 |
|---|---|---|---|
| 1920 × 1080 | 60 FPS | 0.8 ms | 26 ms |
| 1920 × 1080 | 144 FPS | 0.7 ms | 16–17 ms |
| 2560 × 1440 | 60 FPS | 1.0 ms | 30–38 ms |
| 2560 × 1440 | 144 FPS | 1.0 ms | 17 ms |
| 3840 × 2160 | 60 FPS | 1.8–1.9 ms | 34–38 ms |
| 3840 × 2160 | 144 FPS | 1.8 ms | 18–19 ms |

以上設定透過 Wi-Fi 都沒有掉幀，包括 3840 × 2160、144 FPS。電腦和平板之間的往返時間約
4 ms。延遲主要來自平板的硬體解碼器和等待下一次螢幕更新，因此會依 Android 裝置而不同；
這台平板在 144 FPS 時反而比 60 FPS 時快。

## 疑難排解

- **Android App 顯示「啟動失敗，請重試」：** 有其他程式佔用了它的網路埠
  （TCP 28183、UDP 28182），通常是舊版的 ScreenBridge App。強制停止或解除安裝它，
  再重新開啟 Secondo。
- **Wi-Fi 找不到裝置：** 讓 Android App 停在前景，兩台裝置連同一個網路。訪客網路通常
  會讓裝置彼此看不到。
- **USB 接上後沒有出現裝置：** 使用可傳輸資料的線，開啟 USB 偵錯，並在裝置上允許
  USB 偵錯。
- **其他問題：** 開啟 **設定 › 診斷日誌 › 檢視日誌**，可以篩選和匯出日誌。

## 授權

Secondo 保留所有權利。使用的第三方元件和授權條款列在 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)，
安裝目錄裡也有一份。
