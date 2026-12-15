# 配布ファイルを作る

.NET 10 SDK、Bash、`curl`、`jq`、`zip`、`unzip` と ImageSharp のビルド用ライセンスを用意し、リポジトリのルートで `bash scripts/package-windows.sh 0.1.2` を実行します。成果物は `dist/v0.1.2/` に出力されます。

自動アップデート用の `releases.win-x64.json` と、それが参照する `*-full.nupkg` は、インストーラー・ポータブルZIPと同じ GitHub Release に添付します。更新フィードは各バージョンの正式リリースに必要です。ビルドコマンドはリリースを公開しません。
