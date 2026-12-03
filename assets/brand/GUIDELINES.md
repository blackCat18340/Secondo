# Secondo — Logo 使用規範（精簡版）

## 1. 標誌

- **概念**：一條 S 形的縫把螢幕切成兩片咬合的拼塊。左上那片是 primo（電腦），右下那片是 secondo（手機），兩片合起來才是完整的一塊。外圈邊框讓它讀成螢幕。
- **版本**：橫式（主要）· 直式 · 只用標誌 · 只用字標 · App 圖示 · 小尺寸圖示
- **原則**：招牌綠永遠只落在 secondo 那片；邊框與 primo 用同一個中性色，隨背景翻轉（淺底用墨色、深底用象牙）。

## 2. 檔案（repo 內）

| 用途 | 檔案 |
|---|---|
| 淺色背景 | `assets/brand/svg/secondo-horizontal.svg` · `secondo-stacked.svg` · `secondo-symbol.svg` |
| 深色背景 | `assets/brand/svg/*-reversed.svg`（象牙 + 綠；縫隙略寬，抵消暗底上亮色看起來偏粗的錯覺） |
| 單色 | `assets/brand/svg/secondo-symbol-black.svg` · `secondo-symbol-white.svg` |
| 只用字標 | `assets/brand/svg/secondo-wordmark.svg` · `secondo-wordmark-reversed.svg` |
| App 圖示（48 px 以上） | `assets/brand/svg/secondo-app-icon.svg` · `assets/secondo-icon.png`（512，README 與 Windows「關於」頁） |
| 小尺寸（16–32 px） | `assets/brand/svg/secondo-icon-small.svg` · `assets/brand/secondo-icon-small.png`（Windows 標題列） |
| Windows | `assets/brand/secondo.ico`（16–256 px；16–32 用小尺寸版、40 以上用 App 圖示）→ 複製成 `windows/src/Secondo.App/Assets/Secondo.ico` |
| Android／iOS | `assets/secondo.png`（1024 滿版，iOS 與舊版 Android）· `assets/brand/secondo-android-foreground.png`（adaptive 前景，背景 `#201C1A`）；執行 `scripts/update-app-icons.ps1` 重新產生 |

完整套件（含網頁圖示、提案板）在 `artifacts/logo-20261201/secondo-kit/`，該資料夾不進版本控制。

## 3. 留白

標誌四周至少留 **標誌高度的 ¼**（256 單位的標誌 = 64 單位）。留白隨標誌等比縮放，不用固定距離。

## 4. 最小尺寸

| 版本 | 螢幕 | 印刷 |
|---|---|---|
| 橫式 | 寬 120 px | 寬 30 mm |
| 標誌（有外框） | 48 px | 12 mm |
| 小於 48 px | 改用 `secondo-icon-small.svg`，最小 16 px | 6 mm |

## 5. 顏色

| 名稱 | HEX | RGB | CMYK（約略） | 用途 |
|---|---|---|---|---|
| Verde 綠 | `#2F9271` | 47 146 113 | 68 0 23 43 | 招牌色，只用在 secondo 那片與少量強調 |
| Ink 墨色 | `#201C1A` | 32 28 26 | 0 12 19 87 | 淺底上的邊框、primo、字標；App 圖示底磚 |
| Ivory 象牙 | `#F3EBDD` | 243 235 221 | 0 3 9 5 | 深底上的邊框、primo、字標；App 圖示裡的 primo |

- CMYK 是從 RGB 直接換算的近似值。印刷前請印刷廠用 ICC 色彩描述檔轉換，並用實體 Pantone 色票比對 Verde；這份規範沒有指定 Pantone 編號。
- 對比：Verde 對白 3.8:1、對墨色 4.4:1、對象牙 3.2:1。綠色不要拿來排小字內文。
- **核可的組合**：白底／淺底用墨色 + 綠 · 墨色或深底用象牙 + 綠 · 單色黑 · 單色白 · 單色綠。

## 6. 字體

- 字標：**Figtree SemiBold（600）**，已轉成外框，字距 −1 %。Figtree 採 SIL Open Font License，可用於標誌。
- 介面與文件：英文用 Figtree，中文用 Noto Sans TC（同為 OFL，repo 已附）。
- 字標不要用打字重建，一律用 `svg/` 裡的檔案。

## 7. 不要這樣做

- 不要拉長、壓扁、旋轉或傾斜。
- 不要把綠色換到 primo 那片，或兩片都填綠色。
- 不要用規範以外的顏色，也不要加陰影、外框、漸層或其他特效。
- 不要把 S 縫填平，也不要把兩片拼塊分開或錯位。
- 不要移動、縮放或重新排列橫式和直式組合裡的各個部分。
- 背景太花時不要直接放標誌，請改用 App 圖示版（自帶墨色底磚）。

## 8. 交接備註

- 幾何：S 縫和外框都由圓弧與直線構成。縫一律從色塊的直邊離開，不經過圓角，所以不會留下碎片。母檔沒有 `<text>`、濾鏡和遮罩。
- 圖示分兩層：16–32 px 用沒有外框的小尺寸版，48 px 以上用有外框的 App 圖示。`secondo.ico` 每個尺寸都是分別算圖的，不是從同一張圖縮小。
- 商標：我只做了網路搜尋，沒有正式檢索。上架前請自行查詢台灣智慧財產局與美國 USPTO 第 9 類。
