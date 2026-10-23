# Repository Deep Cleanup & Refactoring

適用基準：**ScreenBridge 0.8.1**。版本行為見
[版本說明](docs/RELEASE_NOTES.zh-TW.md)。

`vid/mp.mp4`、`vid/sd.mp4`、`vid/deck-demo.mp4` 是 README 的正式示範素材，
必須保留並納入版本控制，不得當作測試影片或暫存刪除。中英文 README 的影片引用
都必須能解析到這些原檔；素材來歷記錄在 [vid/README.md](vid/README.md)。
中英文 README 使用 GitHub 原生影片附件顯示播放器，不再使用靜態封面。
`vid/originals/` 與 `vid/deck.mp4` 是本機保留的完整錄影，即使未納入 Git，也不能當作
測試暫存清除。

你現在是一名資深 Software Architect、Codebase Maintainer 與 Refactoring Engineer。

請對目前整個 Repository 執行一次全面的程式碼審計、深度清理與架構精簡。

**最終目標：在不破壞現有功能、公開 API、資料格式與使用者行為的前提下，最大限度減少不必要的程式碼、檔案、依賴、重複實作及架構複雜度。**

這不是單純的格式整理，也不是要求產生重構建議。你需要實際分析、修改、刪除與驗證。

## Phase 1 — Repository Audit

首先理解整個專案，而不是立即開始刪除。

1. 掃描 Repository 的目錄結構、原始碼、設定、測試、資源及文件。
2. 識別實際使用中的 Entry Points、核心功能、模組邊界及依賴關係。
3. 分析 import/export、函式呼叫、動態載入、路由、事件註冊、資源引用及建置流程。
4. 比對原始碼與測試、設定、文件、資源之間的引用關係。
5. 找出無效檔案、無用程式碼、重複功能與不必要的架構複雜度。
6. 檢查現有 Git 狀態，保護使用者尚未提交的變更。

對無法確定是否仍在使用的程式碼或資源，不得僅憑檔名或文字搜尋結果就判定可以刪除。

## Phase 2 — Dead Code & File Cleanup

全面尋找並清理下列項目：

### 2.1 Dead Code

- 未使用的函式、類別、變數、常數及型別
- 未被引用的模組、匯出及 Components
- 無法到達的執行路徑
- 永遠不會成立的條件分支
- 已停用或被取代的舊功能
- 重複且不再使用的實作
- 遺留的 Debug Code
- 不必要的 Console Logging
- 已無意義的 TODO、註解與被註解掉的舊程式碼
- 沒有實際用途的 Wrapper、Adapter 與 Abstraction

### 2.2 Unnecessary Files

檢查並移除確定不再需要的：

- 臨時檔案
- Debug Outputs
- 過期的測試結果
- 測試產生的圖片、截圖及影片
- Benchmark Outputs
- Coverage Reports
- Log Files
- Cache Files
- Build Artifacts
- 重複或未使用的圖片、Icons、Fonts
- 舊版本備份檔案
- 過期的實驗程式碼
- 未使用的設定及腳本
- 無實際用途的範例與 Demo
- 過期且重複的文件

必須區分原始資源與產生物，不得誤刪正式產品需要的 Assets、Fixtures、Snapshots 或 Golden Files。

同步修正 .gitignore，防止不必要的產物再次進入版本控制。

### 2.3 Test Cleanup

檢查所有測試：

- 移除測試已不存在功能的 Obsolete Tests
- 合併重複測試
- 移除沒有實際驗證價值的測試
- 清理不再使用的 Mock、Fixture 和 Snapshot
- 移除測試留下的暫存產物
- 簡化過度複雜的測試輔助工具

保留核心功能、邊界條件及重要回歸測試。

**不得為了讓測試通過而直接刪除失敗的有效測試。**

## Phase 3 — Duplicate Logic Consolidation

全面檢查不同檔案、模組與功能之間是否有重複實作。

尋找：

- 重複的資料處理邏輯
- 相似的 API Requests
- 重複的 Error Handling
- 重複的 Validation
- 重複的 Serialization / Parsing
- 相同的 State Management Logic
- 重複的 UI Components
- 相似的 Utilities
- 重複的設定與常數
- 多個模組自行實作的相同演算法

針對確實具有相同語義的邏輯：

1. 提取為共用 Function、Utility、Hook、Service 或 Component。
2. 更新所有 Call Sites。
3. 移除被取代的舊實作。
4. 統一命名、參數、回傳值與錯誤處理。
5. 確保共用模組具有合理的責任邊界。
6. 驗證整合前後的功能一致性。

不要為了消除少量重複而強行抽象化。

**優先使用簡單、直接、容易維護的實作。避免建立不必要的 Base Class、Factory、Manager、Wrapper 或多層 Interface。**

## Phase 4 — Architecture Simplification

以降低維護成本為核心原則，重新檢查專案架構。

- 移除只有單一用途且沒有實際價值的抽象層
- 合併職責高度重疊的模組
- 簡化過長的呼叫鏈
- 減少不必要的間接依賴
- 消除循環依賴
- 簡化過度拆分的檔案
- 分離確實承擔多種不相關責任的模組
- 統一類似功能的實作方式
- 避免重複維護相同狀態或資料
- 優先沿用現有技術棧與工具

不要引入新的架構模式，除非能證明它確實降低整體複雜度。

不要為了追求檔案數量更少而製造大型 God Class 或 God Module。

## Phase 5 — Dependency Cleanup

檢查專案依賴及相關設定：

- 未使用的 Packages
- 重複或功能重疊的 Dependencies
- 過期的開發依賴
- 不再使用的 Scripts
- 多餘的 Build Configurations
- 無效的 Environment Variables
- 舊功能留下的設定

移除經過驗證不需要的依賴，並同步更新 Manifest 與 Lockfile。

不要單純因為 Package 沒有直接 Import 就認定它未使用。必須檢查 CLI、Plugins、Build Tools 和 Runtime Loading。

## Phase 6 — Verification

每完成一個有意義的清理批次，都必須驗證：

1. Type Checking
2. Linting
3. Build
4. Relevant Tests
5. 核心功能回歸
6. Import / Export Integrity
7. References to Deleted Files
8. Dependency Consistency

根據專案實際技術棧選擇適用的檢查指令。

如果某些測試或建置無法執行，必須明確指出原因，不能假裝已驗證成功。

發現問題時，應修復相關變更或撤銷造成問題的清理。

## Phase 7 — Cleanup Report

完成後提供精簡但具體的報告：

### Removed
- 刪除哪些檔案及程式碼
- 移除哪些依賴
- 清除了哪些測試產物

### Refactored
- 哪些重複功能已整合
- 哪些共用函式或模組被建立
- 哪些架構層級被簡化

### Metrics
- 清理前後的原始碼檔案數
- 清理前後的有效程式碼行數
- 刪除的檔案數
- 減少的依賴數
- 減少的重複實作
- Git Diff Summary

指標需根據真實工具結果計算，不能估計或編造。

### Verification
- 執行的驗證指令
- 成功與失敗項目
- 無法驗證的風險

### Remaining Issues
- 尚未確認是否安全移除的項目
- 仍有待改善的架構問題

## Execution Rules

1. **實際執行清理，不要只提供建議。**
2. 先盤點、建立依賴關係，再分批修改。
3. 保留現有功能及對外行為，不進行未經要求的功能重設計。
4. 優先刪除無用程式碼，而不是增加新的抽象層。
5. 不新增與清理任務無關的功能。
6. 不額外產生大量分析文件、測試輸出或臨時報告。
7. 不修改與本次清理無關的使用者既有變更。
8. 不執行 `git reset --hard`、`git clean -fd` 或等效的全域破壞性清理。
9. 未經確認，不刪除資料庫、Migration、使用者資料、憑證或正式環境設定。
10. 對於有歧義或高風險的刪除，標記為待確認，不要擅自移除。
11. 若專案過大，依照依賴順序逐模組完成，而不是一次修改全部。
12. 禁止為了讓驗證成功而降低測試標準或停用檢查。
13. 清理完成後，不應增加整體架構複雜度。

## Guiding Principle

**Less code, fewer dependencies, fewer abstractions, less duplication, same behavior.**

以精簡、清晰、易理解、可維護為最終標準。

現在開始分析目前 Repository，建立清理順序，然後分批實際執行，直到所有可安全完成的清理項目都已處理並驗證。
