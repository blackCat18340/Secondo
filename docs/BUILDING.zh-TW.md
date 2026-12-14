# 建置 Secondo

[English](BUILDING.md) | **繁體中文**

Windows 原始碼版本：**1.1.2**；Flutter 接收端：**1.1.1**，版本碼 **89**。
以下命令皆在 Windows 11 x64 的專案根目錄執行。

## 建置環境

- [`global.json`](../global.json) 指定的 .NET SDK，目前為 `10.0.302`
- Visual Studio 2022，包含 MSVC v143 x64 與 Spectre 緩解程式庫
- Windows 11 SDK `10.0.26100` 及對應的 Windows Driver Kit
- JDK 17，且 `PATH` 中可執行 `javac`
- Rust stable，使用 MSVC target
- Inno Setup 6 或 7

準備專案內的 Android 工具與固定版本 Flutter SDK：

```powershell
.\scripts\setup-android.ps1
.\scripts\setup-flutter.ps1
```

## Android Release 簽署

Windows 安裝程式包含已簽署的 Android Release APK。建置前，在自己的 keystore
旁建立 `secrets/android/signing.properties`：

```properties
storeFile=<your-keystore>.jks
storePassword=<keystore password>
keyAlias=<key-alias>
keyPassword=<key password>
```

keystore 與簽署設定不得納入版本控制。後續 APK 更新須沿用相同的簽署金鑰。

## 建置 Windows 安裝程式

```powershell
.\scripts\build-installer.ps1 -Version 1.1.2
```

腳本會建置 Windows 應用程式與代理、原生擷取及麥克風 APO、顯示與輸入驅動程式、
Rust Spotify 輔助程式及 Android 接收端。受控應用程式以自包含 `win-x64` 形式發佈。

輸出位置：

```text
artifacts\installer\Secondo-1.1.2-win-x64-setup.exe
artifacts\installer\Secondo-1.1.2-win-x64-setup.exe.json
artifacts\installer\Secondo-1.1.2-win-x64-setup.exe.manifest.json
```

兩份 JSON 記錄安裝檔及套件內檔案的雜湊值，請與安裝程式一起保留，供安裝驗證使用。
打包會檢查檔案完整性；回歸測試與實機測試分開執行。

安裝程式建置會在成功或失敗後清除暫存套件與建置中間檔。需要診斷建置失敗時，
可加上 `-KeepBuildIntermediates`。

## 本機安裝與驗證

執行安裝程式並驗證安裝後的檔案：

```powershell
.\scripts\install-local.ps1
```

依保留的檔案清單驗證現有安裝：

```powershell
.\scripts\install-local.ps1 -VerifyOnly
```

安裝程式會處理驅動程式與音訊服務，安裝期間由 Windows 要求提權。驅動專案使用
測試簽署供本機開發；公開發行須完成正式的驅動程式與安裝程式簽署。

## 不產生安裝程式的建置方式

建立應用程式套件，輸出至 `artifacts/Secondo`：

```powershell
.\scripts\build-package.ps1 -Version 1.1.2 -Configuration Release
```

套件包含 `app/`、`android/`、`driver/`、`scripts/`、`licenses/` 及
`package-manifest.json`。麥克風 APO 與音訊服務位於 `app/audio-agent/`。

只建置 Android 接收端：

```powershell
.\scripts\build-android.ps1
.\scripts\build-android.ps1 -Release
```

APK 分別輸出至 `mobile/build/app/outputs/flutter-apk/app-debug.apk` 與
`mobile/build/app/outputs/flutter-apk/app-release.apk`。Debug 建置不需要 Release
簽署設定。

行動接收端從 [`mobile/`](../mobile/README.md) 建置，使用 Flutter 3.47.8、Android SDK 36
及 `mobile/android/` 內的 Gradle wrapper。iPhone／iPad 請使用根目錄的 `codemagic.yaml`
在 macOS runner 建置；行動端說明包含無簽署編譯檢查與 TestFlight 簽署設定。

使用版本控制內的相依套件鎖定檔，只建置 Spotify 輔助程式：

```powershell
cargo build --release --locked --manifest-path .\windows\native\secondo-spotify\Cargo.toml
```

## 選用檢查

修改 `assets/deck-icons.json` 後，檢查共用的控制台圖示：

```powershell
.\scripts\check-deck-icons.ps1
```

安裝完成後，可另外執行驗收檢查：

```powershell
.\scripts\verify-acceptance.ps1 `
  -Installer artifacts\installer\Secondo-1.1.2-win-x64-setup.exe `
  -Installed 'C:\Program Files\Secondo'
```

## 開發注意事項

- 執行 `build-installer.ps1`、`build-package.ps1` 時不要重導 stderr
  （`2>&1`、`*>`）。在 Windows PowerShell 5.1 下，cargo 正常寫到 stderr 的
  訊息會變成終止錯誤，cargo 明明成功，建置卻失敗。
- `build-installer.ps1` 會清掉 `windows\src\Secondo.App\obj`，下一次增量
  建置 `windows\tests\Secondo.DeckPreview` 會出現 BG1002（找不到
  `.baml`）。請用 `-t:Rebuild` 建置；若仍失敗，先刪除該 `obj` 資料夾。Rebuild
  會清空檢查程式的 `bin`，之後要從 `C:\Program Files\Secondo\app\host\`
  複製回 `Secondo.Native.dll`。檢查建置輸出時要搜尋錯誤，不要只看最後幾行。
- 一律透過安裝程式部署。五個程式透過相對路徑的啟動器共用 `app\dotnet` 裡的
  私有 .NET；一般 `bin\Release` 的輸出會改用電腦上的 .NET，兩者混用會無法
  啟動。安裝包另含 `android\`、`driver\`、`licenses\` 與 `scripts\`，手機
  收到的 APK 是 `android\Secondo-Android.apk`。這些子資料夾要逐一複製，不可對
  安裝根目錄使用 `/MIR`（會刪掉 `unins000.exe`）。要確認啟動器用的是哪個
  runtime，可設定 `COREHOST_TRACE=1` 與 `COREHOST_TRACEFILE`，再找「Using
  app-relative location」。
- 寫入 `C:\Program Files\Secondo` 需要系統管理員權限。沒有權限時 robocopy
  會印出「Access is denied」卻仍回傳 0，請檢查檔案時間而不是結束代碼。
- 驅動程式以「Secondo Driver Test Signing」憑證做測試簽署，
  `build-package.ps1` 會在建置者的個人憑證存放區找到它，或自動建立。

### Android 接收端

- 使用 repo 內的 Flutter SDK：`.tools\flutter`（pub cache 為
  `.tools\pub-cache`）。
- 出貨前要看手機上的控制台，在 `mobile` 執行
  `SB_CAPTURE_UI=1 flutter test test/ui_test.dart`，會把畫面輸出到
  `artifacts\flutter-ui`。APK 用 `scripts\build-android.ps1` 建置。
- Gradle 出現「Could not close incremental caches」時，加上
  `--android-project-arg=kotlin.incremental=false` 重新建置。
- 電腦可能同時接著多台 Android 裝置，安裝前先執行 `adb devices -l` 確認。
  要立刻把已安裝版本的接收端裝到手機上：
  `adb install -r "C:\Program Files\Secondo\android\Secondo-Android.apk"`。
- `flutter test` 以 Skia 繪製，手機則用 Impeller，兩者的模糊效果與每格成本
  不同，畫面相關的修改要在實機上判斷：DeckPreview 的 `panel-snapshot` 情境
  會以編輯器的方式畫出目前使用中的媒體面板，可與 `adb exec-out screencap`
  的截圖比對；對接收端的 `SurfaceView` 圖層執行
  `dumpsys SurfaceFlinger --latency` 可取得手機的影格時間。重新安裝接收端會
  結束執行中的媒體面板，需要使用者自行重新開啟。

## 更新版本

建置新版本前，請同步以下欄位：

| 檔案 | 欄位 |
| --- | --- |
| `windows/Directory.Build.props` | 受控應用程式版本 |
| `mobile/pubspec.yaml` | `version`：版本名稱與遞增的建置碼 |
| `windows/src/Secondo.App/AndroidPairingService.cs` | 隨附接收端版本名稱與版本碼 |
| `scripts/build-installer.ps1` | 預設安裝程式版本 |
| `scripts/build-package.ps1` | 預設封裝版本 |
| `scripts/install-local.ps1` | 預設安裝檔名稱 |
| `installer/Secondo.iss` | 預設 `MyAppVersion` |

`README.md`、`README.zh-TW.md` 與 GitHub Release 說明也須同步更新。
產品版本與協定版本各自管理。

接收端有修改時，即使版本名稱不變，也要遞增 `mobile/pubspec.yaml` 的 build
號與 `PackagedVersionCode`：電腦只會把接收端送給版本號比較低的手機。
