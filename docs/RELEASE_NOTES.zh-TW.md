# ScreenBridge 0.8.1

[English](RELEASE_NOTES.md) | **繁體中文**

版本基準日期：**2026-10-23**。Windows 與 Android 版本：**0.8.1**；
Android 版本碼：**53**。

## 音效混音

- 透過 EFX APO 與 `ScreenBridgeAudio` 服務，將音效混入原本的實體麥克風；
  語音軟體繼續選用原麥克風。
- 移除 VB-CABLE 與虛擬音訊輸入的作法。本機播放跟隨 Windows 預設輸出，
  麥克風選擇移到控制台設定。
- 每個音效動作可調整 0～200% 音量，此電腦共用的音效總音量可調整 0～100%。
  總音量同時影響兩條輸出路徑及正在播放的音效，不改變人聲增益。
- 提供播放／切換／停止選項，音效元件庫另有「停止所有音效」。

實作：[音效引擎](../windows/src/ScreenBridge.Audio/SoundboardEngine.cs)與
[麥克風 APO](../windows/native/ScreenBridge.MicApo/MicApo.cpp)。

## 控制台與媒體面板

- 動作編輯器直接顯示短按、連按兩下與長按群組，可拖曳動作跨群組更換觸發方式。
- 桌面控制台依網格與 Key Size 一起決定視窗與按鍵尺寸；編輯器縮放及 Android
  尺寸獨立運作，大型網格可透過編輯器縮放與平移操作。
- 依螢幕、網格與 Key Size 保留桌面位置。
- 媒體面板編輯器採用 Deck 的主題、共用版面驗證、圖層控制與硬體監控呈現。
- 修正後續重新開啟 Deck 的監控恢復，以及小米裝置間歇可用時的智慧家庭狀態處理。

實作：[動作群組](../windows/src/ScreenBridge.App/VirtualDeckEditor.ActionGroups.cs)、
[桌面尺寸](../windows/src/ScreenBridge.App/VirtualDeckOverlayWindow.xaml.cs)與
[媒體版面規則](../windows/src/ScreenBridge.Protocol/MediaLayoutRules.cs)。

## Spotify 啟動

啟動時的空播放器回應改為有時限的重新讀取，不再快取 30 秒。
取得播放來源期間，歌曲清單顯示「載入歌曲…」；音量在讀到確定值之前維持未知。
多個元件仍共用讀取，並遵守速率限制的冷卻時間。

實作：[播放器快取](../windows/src/ScreenBridge.Host/Input/SpotifyClient.cs)與
[啟動回歸檢查](../windows/tests/ScreenBridge.SpotifyCheck/ObserverChecks.cs)。
已完成的 488 項 Spotify 回歸檢查使用隔離的模擬 API，不是實際帳號的冷啟動計時。

## 外掛

隱藏「外掛」按鈕，保留既有外掛資料與執行程式碼。目前相容範圍為資訊清單是 JSON
的未受保護套件；不支援帶有 DRM 保護的 Marketplace 套件，包括 ChatGPT & Codex
1.0.1.9。詳見[外掛文件](VIRTUAL_DECK_PLUGINS.zh-TW.md)。

## 打包與文件

安裝檔為 `ScreenBridge-0.8.1-win-x64-setup.exe`。打包會驗證套件內容，保留 SHA-256
收據與逐檔清單。回歸檢查及實機測試分開執行，不會將打包成功記為這些測試通過。
建置中間檔會自動清除。

中英文 README 直接顯示[顯示器、媒體面板與虛擬控制台影片](../vid/README.md)的播放器。
2026-10-23 已替換媒體面板錄影並新增控制台錄影，壓縮版納入版本控制，控制台的完整
錄影保留於本機；不再使用的靜態示範封面已移除。影片是正式文件素材，清理時必須保留。
另見[建置流程](BUILDING.zh-TW.md)與[系統架構](ARCHITECTURE.zh-TW.md)。
