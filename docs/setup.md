# 準備

初めて使う前に一度だけ行います。

## 必要なもの

- Windows 10（バージョン2004以降）またはWindows 11のx64版
- Steam版の雀魂
- [OBS Studio](https://obsproject.com/)
- [Tesseract](https://github.com/UB-Mannheim/tesseract/wiki) 5（英語データ付き。アプリの設定画面から導入できます）

.NET ランタイムはアプリに同梱しているので、別に入れる必要はありません。

## 1. 雀魂段位メーター

インストール版とポータブル版があります。どちらか一方を使ってください。

### インストール版（自動アップデートあり）

1. [GitHub Releases](https://github.com/sakots/majsoul-rank-overlay/releases/latest) の **Assets** から、`majsoul-rank-overlay-v<バージョン>-win-x64-setup.exe` をダウンロードして起動します。
2. インストール後はスタートメニューの「majsoulRankMeter - 雀魂段位メーター」を起動します。スタートメニューのアプリを検索できるランチャーでも `majsoul` で探せます。
3. 設定と既定のOBS用ファイルは `%LOCALAPPDATA%\MajsoulRankOverlay` に保存されます。従来のZIP版でこのフォルダーに保存していた設定やテキストは引き続き使用します。

新しい版は起動時に自動で確認します。詳しくは[使い方](usage.md#アプリの更新)を見てください。

### ポータブル版（インストール不要）

1. 同じリリースの `majsoul-rank-overlay-v<バージョン>-win-x64-portable.zip` を、書き込み可能なフォルダーにすべて展開します。
2. 展開先の `RankOverlay.Windows.exe` を起動します。
3. 設定と既定のOBS用ファイルは、同じフォルダー内の `data` に保存されます。

ポータブル版は自動アップデートを行いません。更新の手順は[使い方](usage.md#ポータブル版の更新)を見てください。

## 2. Tesseract

文字の読み取りにTesseractを使います。アプリには同梱していません。

1. メイン画面の「設定…」を開き、「Tesseractを導入」を押します。
2. Windows Package Manager（WinGet）のインストール画面が開くので、画面に従って導入します。すでに導入済みの場合はインストール画面は開きません。
3. 導入先が「Tesseract」欄に自動で入り、英語データを確認したメッセージが出たら、「設定を保存」を押します。

WinGetが使えない場合や、すでに別の場所へ導入している場合は、英語データ付きのTesseract 5の `tesseract.exe` を「参照…」から指定して「設定を保存」を押します。

## 3. 出力先

既定の出力先は次のとおりです。三麻と四麻で別のファイルに書き出します。

| 種別 | インストール版 | ポータブル版 |
| --- | --- | --- |
| 三麻 | `%LOCALAPPDATA%\MajsoulRankOverlay\rank-3.txt` | 展開先の `data\rank-3.txt` |
| 四麻 | `%LOCALAPPDATA%\MajsoulRankOverlay\rank-4.txt` | 展開先の `data\rank-4.txt` |

変更する場合は、「設定…」の「三麻の出力先」「四麻の出力先」でファイルを指定し、「設定を保存」を押します。同じファイルは指定できません。以前に独自の出力基準名を設定していた場合は、使っていた2つのファイルをそれぞれ指定してください。

準備ができたら[使い方](usage.md)に進みます。
