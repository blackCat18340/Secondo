# 編碼顯示卡的選擇

適用版本：**ScreenBridge 0.8.1**。目前仍依虛擬顯示器所屬的 GPU 擷取與編碼，
尚未提供下方提議的手動選卡、跨 GPU 搬運或電源策略切換。
版本變更見[版本說明](RELEASE_NOTES.zh-TW.md)。

這份文件記錄「讓使用者選擇由哪張顯示卡編碼」的調查結果、可行設計與代價。
寫在動工之前,因為其中最關鍵的一段程式碼無法在開發這台機器上驗證。

## 要解決的問題

混合顯示的筆電上:

- Windows 把虛擬螢幕交給內顯合成,於是編碼也落在內顯 —— **效能不足**。
- 改用獨顯編碼 —— 拔掉電源後**很耗電**。
- 想換一邊 —— 目前要改設定並**重新開機**。

桌機不受影響:只有一張顯示卡時,擷取與編碼本來就在同一張卡上。

## 目前的行為(已查證)

擷取端會列舉所有顯示卡,找出**擁有目標顯示輸出的那一張**,在它上面建立
Desktop Duplication:

- `windows/native/ScreenBridge.Capture/main.cpp` 的介面卡列舉與 `ProbeDesktopDuplication`
- 記錄 `_captureAdapterVendorId` 與 `_captureAdapterLuid`
- 廠商代號決定編碼器偏好:`0x10DE` → NVENC、`0x8086` → oneVPL、其餘 → Media Foundation
  (`EncoderPreference()`)

**架構上已經分成兩個 D3D11 device**:`_captureDevice` 與 `_encodeDevice`。目前兩者
都由同一張介面卡建立,所以沒有跨卡問題,也沒有複製成本。

驅動端(`windows/driver/ScreenBridgeIdd/Driver.cpp`)的 `SwapChainProcessor` 只負責
取出並釋放 swapchain 緩衝(順帶處理硬體游標),像素本身由擷取程序透過 DDA 取得。

## 平台限制(已從 WDK 標頭確認)

WDK `10.0.26100.0` 的 `um/iddcx/1.0/IddCx.h`:

- `IDDCX_ADAPTER_CAPS` **沒有任何「偏好 render adapter」欄位**。只有 `Size`、
  `Flags`、`MaxDisplayPipelineRate`、`MaxMonitorsSupported`、`EndPointDiagnostics`、
  `StaticDesktopReencodeFrameCount`。
- `IDARG_IN_SWAPCHAINSETDEVICE` 的 `RenderAdapterLuid` 標註為 **`[In]`**,註解寫
  「桌面畫面**被算繪的那張卡**的 LUID」。

結論:**IddCx 驅動無法要求由哪張卡算繪虛擬螢幕,只能被告知。** 而 Desktop
Duplication 規定必須在擁有該輸出的介面卡上進行。因此「換一張卡編碼」必然要把畫面
從擷取卡搬到編碼卡。

以下設計仍須以混合顯示硬體驗證，不能當作 0.8.1 已提供的能力。

## 動工前先做的免費實驗

在受影響的筆電上:

1. `設定 → 系統 → 顯示 → 圖形`,把 ScreenBridge 的圖形偏好設為「高效能」
   (或調整「預設圖形設定」)。
2. 重新啟動 ScreenBridge,觀察擷取端記錄的介面卡是否變成獨顯。

- **有變** → 使用者要的效果**零程式碼即可取得**,擷取與編碼都落在獨顯,沒有跨卡
  複製。本文件其餘部分不需要實作。
- **沒變** → 才需要下面的設計。

這個實驗花費數分鐘,可能省下數百行無法在桌機上驗證的程式碼。

## 設計

### 一、編碼介面卡策略

| 模式 | 行為 |
| --- | --- |
| `auto`(預設) | 編碼卡 = 擷取卡。等同目前行為,零複製 |
| `performance` | 編碼固定用獨顯 |
| `efficiency` | 編碼固定用內顯 |
| `manual` | 指定 LUID |

策略存在既有的顯示設定檔中,與解析度、位元率同層。

### 二、跟著電源自動切換

監聽 `WM_POWERBROADCAST` / `GetSystemPowerStatus`:

- 插電 → `performance`
- 電池 → `efficiency`

使用者可關閉自動切換,改用固定模式。

### 三、切換時只重建編碼器

**不重建虛擬螢幕,不中斷連線,不重新配對。** 切換時:

1. 暫停擷取工作執行緒的輸出交付。
2. 釋放舊編碼器與其輸入材質。
3. 以新介面卡建立 `_encodeDevice` 與編碼器。
4. 送出一張 IDR(既有的 IDR-on-demand 路徑)。
5. 恢復輸出。

既有的重建路徑(介面卡消失、驅動重啟、HDR 切換)已經處理過類似情境,應該擴充它
而不是另寫一條。

### 四、跨卡搬運畫面

當編碼卡 ≠ 擷取卡時:

- **共享 BGRA,而不是 NV12。** D3D11 的跨卡共享材質要求 `SHARED_CROSS_ADAPTER`
  且為 row-major,NV12 通常不被接受。
- 在**編碼卡**上才做 BGRA → NV12 轉換(目前是在擷取卡上做)。
- 以 keyed mutex 同步兩個 device。
- 若某組顯示卡連 BGRA 跨卡共享都拒絕,退回 **CPU staging**(更慢,見代價)。

這是 OBS 跨 GPU 編碼採用的作法。

## 代價

### 執行期

下表是規劃階段的估計，並非 0.8.1 的實測延遲；實際結果取決於介面卡與搬運方式。

| 項目 | 同一張卡 | 跨卡 |
| --- | --- | --- |
| 每幀延遲 | 0 | +1～3 ms(CPU staging 退路:3～6 ms) |
| 頻寬 | 0 | BGRA 1080×1920@60 約 500 MB/s,且跨卡共享材質通常位於系統記憶體,等於記憶體匯流排來回 |
| GPU 記憶體 | 0 | 兩張卡各多一份幀緩衝與 staging |
| NV12 轉換 | 擷取卡 | 編碼卡(總工作量不變) |

`auto` 模式完全不經過跨卡路徑,桌機使用者不受任何影響。

### 工程

- 規模約 400～700 行,橫跨擷取、設定與介面。
- 其中**約 150 行(跨卡共享)無法在單顯示卡的開發機上執行到**。
- 兩個 device 的 keyed mutex 同步是間歇性卡頓與死鎖的經典來源。
- 熱重建必須與擷取執行緒協調,避免競態。
- Intel+NVIDIA、Intel+AMD、AMD+NVIDIA 行為不同;有 MUX 與無 MUX 的筆電也不同。

## 驗證計畫

| 項目 | 在哪裡驗 |
| --- | --- |
| 策略選擇、電源監聽、編碼器熱重建不中斷連線 | 開發機即可。單卡上用「NVENC ↔ Media Foundation 互切」走同一條重建路徑 |
| 跨卡共享、BGRA → NV12 移至編碼卡、CPU staging 退路 | **需要混合顯示的筆電**,無法在開發機驗證 |

未經真實硬體驗證的跨卡程式碼不應標示為完成。

## 開放問題

1. 那台筆電是否為無 MUX 設計(獨顯沒有顯示輸出)?若是,獨顯永遠不會擁有輸出,
   跨卡複製就是唯一選項。
2. Windows 的「圖形偏好」是否會影響虛擬螢幕的 render adapter?(見上方實驗)
3. 切換瞬間是否需要短暫的黑畫面或可接受一張 IDR 的閃動?
