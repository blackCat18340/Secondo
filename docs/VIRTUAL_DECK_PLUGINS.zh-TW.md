# Virtual Deck 外掛

[English](VIRTUAL_DECK_PLUGINS.md) | **繁體中文**

適用版本：**ScreenBridge 0.8.1**。此版本已隱藏「外掛」按鈕，保留執行功能與既有
外掛資料。以下記錄現有實作的契約，不代表 UI 目前提供安裝入口。
變更內容見[版本說明](RELEASE_NOTES.zh-TW.md)。

保留的安裝器可處理 ScreenBridge `.sbplugin` 與未受保護的 `.streamDeckPlugin`
套件；先檢查資訊清單、封裝路徑、宣告的執行檔、識別碼與解壓縮大小，再放到目前
使用者的應用程式資料目錄。

## Marketplace 相容範圍

目前僅支援 `manifest.json` 為可讀 JSON 的套件。帶有 DRM 保護的 Marketplace
資訊清單無法匯入，包括本次檢查、帶有 `ELGATO` 二進位標頭的 ChatGPT & Codex
1.0.1.9 套件。ScreenBridge 尚未實作 Elgato 的 DRM 授權與受保護檔案載入機制。
詳見 [Elgato 發佈文件](https://docs.elgato.com/streamdeck/sdk/introduction/distribution/#drm-protection)。

## Stream Deck 套件

ScreenBridge 會讀取標準 `manifest.json`，在按鈕編輯器列出每個
`Actions[].UUID`，並在外掛提供圖示時直接套用。原生外掛會收到標準命令列註冊參數，
再連到 ScreenBridge 建立的本機 WebSocket。

裝置註冊與按鍵事件會回報目前版面的實際網格大小及按鍵座標。Virtual Deck 可使用
1 × 1 到 100 × 100 的自訂網格，上限由共用版面模型定義。

目前支援的按鍵協定如下：

- `willAppear`、`willDisappear`、`keyDown`、`keyUp`
- `didReceiveSettings`、`didReceiveGlobalSettings`
- `setSettings`、`setGlobalSettings`、`getSettings`、`getGlobalSettings`
- `setTitle`、`setImage`、`setState`、`showOk`、`showAlert`
- `openUrl`、`logMessage`

`setImage` 可回傳 PNG、JPEG、WebP、SVG 資料，或外掛資料夾內的圖片檔。
個別按鍵與全域設定會存放於
`%LOCALAPPDATA%\ScreenBridge\DeckPluginSettings`，重新啟動後仍會保留。
JavaScript 進入點會使用外掛隨附或 ScreenBridge 可取得的 `node.exe`。若動作有宣告
Property Inspector，可直接在 Virtual Deck 編輯器開啟設定頁面，並使用標準的
Property Inspector WebSocket 訊息。Virtual Deck 不支援旋鈕與撥盤動作。

## ScreenBridge 套件

`.sbplugin` 是 ZIP 封裝，根目錄包含自含式執行檔與下列資訊清單：

```json
{
  "id": "com.example.controls",
  "name": "Example Controls",
  "version": "1.0.0",
  "executable": "Example.Controls.exe",
  "actions": [
    { "id": "toggle", "name": "Toggle" }
  ]
}
```

識別碼只能使用 ASCII 英文字母、數字、`.`、`-` 與 `_`；執行檔必須位於封裝內。
每次按下按鈕時，ScreenBridge 會啟動外掛、透過標準輸入送出一個 JSON 請求，並等待
最多十秒。外掛可在標準輸出回傳一個 `VirtualDeckState` JSON 物件更新按鍵。
`iconData` 可包含最大 1.5 MB 的 Base64 按鍵圖片。

`ScreenBridge.DeckPluginSdk` 提供 .NET 請求、狀態與 Host 型別；其他語言可直接實作
相同的標準輸入／輸出 JSON 合約。
範例中的 `1.0.0` 是外掛自己的版本，與 ScreenBridge 0.8.1 分開管理。
