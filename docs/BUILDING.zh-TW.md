# 建置 ScreenBridge

[English](BUILDING.md) | **繁體中文**

Windows 與行動端原始碼版本：**0.9.0**；Flutter 接收端版本碼：**62**。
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
storeFile=screenbridge-release.jks
storePassword=<keystore password>
keyAlias=screenbridge
keyPassword=<key password>
```

keystore 與簽署設定不得納入版本控制。後續 APK 更新須沿用相同的簽署金鑰。

## 建置 Windows 安裝程式

```powershell
.\scripts\build-installer.ps1 -Version 0.9.0
```

腳本會建置 Windows 應用程式與代理、原生擷取及麥克風 APO、顯示與輸入驅動程式、
Rust Spotify 輔助程式及 Android 接收端。受控應用程式以自包含 `win-x64` 形式發佈。

輸出位置：

```text
artifacts\installer\ScreenBridge-0.9.0-win-x64-setup.exe
artifacts\installer\ScreenBridge-0.9.0-win-x64-setup.exe.json
artifacts\installer\ScreenBridge-0.9.0-win-x64-setup.exe.manifest.json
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

建立應用程式套件，輸出至 `artifacts/ScreenBridge`：

```powershell
.\scripts\build-package.ps1 -Version 0.9.0 -Configuration Release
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
cargo build --release --locked --manifest-path .\rust\screenbridge-spotify\Cargo.toml
```

## 選用檢查

修改 `assets/deck-icons.json` 後，檢查共用的控制台圖示：

```powershell
.\scripts\check-deck-icons.ps1
```

安裝完成後，可另外執行驗收檢查：

```powershell
.\scripts\verify-acceptance.ps1 `
  -Installer artifacts\installer\ScreenBridge-0.9.0-win-x64-setup.exe `
  -Installed 'C:\Program Files\ScreenBridge'
```

## 更新版本

建置新版本前，請同步以下欄位：

| 檔案 | 欄位 |
| --- | --- |
| `windows/Directory.Build.props` | 受控應用程式版本 |
| `mobile/pubspec.yaml` | `version`：版本名稱與遞增的建置碼 |
| `windows/src/ScreenBridge.App/AndroidPairingService.cs` | 隨附接收端版本名稱與版本碼 |
| `scripts/build-installer.ps1` | 預設安裝程式版本 |
| `scripts/install-local.ps1` | 預設安裝檔名稱 |
| `installer/ScreenBridge.iss` | 預設 `MyAppVersion` |

README 與版本說明也須同步更新。產品版本與協定版本各自管理。
