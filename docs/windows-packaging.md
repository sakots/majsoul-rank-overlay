# 配布ファイルを作る

.NET 10 SDK、Bash、`curl`、`jq`、`zip`、`unzip` と ImageSharp のビルド用ライセンスを用意し、リポジトリのルートで `bash scripts/package-windows.sh 0.1.2` を実行します。成果物は `dist/v0.1.2/` に出力されます。

自動アップデート用の `releases.win-x64.json` と、それが参照する `*-full.nupkg` は、インストーラー・ポータブルZIPと同じ GitHub Release に添付します。更新フィードは各バージョンの正式リリースに必要です。ビルドコマンドはリリースを公開しません。

## Tauri開発版のインストーラー

Tauri開発版は、C#版とは別のNSISインストーラーを作れます。GitHub Releaseには添付せず、自動更新もありません。インストールは現在のユーザーだけに行い、アプリIDは `jp.sakots.majsoul-rank-meter.tauri-dev` のままなので、C#版と同時に入れても設定や出力先は共有しません。署名はしないため、初回起動時にSmartScreenの警告が出ることがあります。

Windowsでは [Tauriの開発要件](https://v2.tauri.app/start/prerequisites/) を満たしたうえで、リポジトリのルートから実行します。

```powershell
cd experimental/tauri
cargo tauri build
```

`experimental/tauri/src-tauri/target/release/bundle/nsis/` に `Majsoul Rank Meter Tauri Dev_<version>_x64-setup.exe` が出力されます。

Linuxからは、`x86_64-pc-windows-gnu` ターゲット、mingw-w64、NSIS（`makensis`）を用意して `cargo tauri build --target x86_64-pc-windows-gnu` を実行すると、`src-tauri/target/x86_64-pc-windows-gnu/release/bundle/nsis/` に出力されます。Tauriのクロスビルドは実験的な扱いなので、Windowsで動作を確認してから使ってください。
