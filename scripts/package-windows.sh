#!/usr/bin/env bash
set -euo pipefail

fail() {
    printf 'package-windows: %s\n' "$*" >&2
    exit 1
}

if (( $# < 1 || $# > 2 )); then
    fail 'usage: bash scripts/package-windows.sh VERSION [OUTPUT_DIRECTORY]'
fi
version=$1
[[ $version =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] ||
    fail 'VERSION must be a stable major.minor.patch version (e.g. 0.1.2)'

repo=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)
output=${2:-"$repo/dist/v$version"}
output_name=$(basename -- "$output")
case $output_name in
    /|.|..) fail 'choose a dedicated output directory' ;;
esac

check_output() (
    if [[ -e $1 || -L $1 ]]; then
        [[ -d $1 && ! -L $1 ]] || fail "output is not a directory: $1"
        shopt -s nullglob dotglob
        entries=("$1"/*)
        (( ${#entries[@]} == 0 )) || fail "output directory is not empty: $1"
    fi
)

check_output "$output"
for tool in dotnet curl jq zip unzip; do
    command -v "$tool" >/dev/null || fail "required tool not found: $tool"
done

output_parent=$(dirname -- "$output")
mkdir -p -- "$output_parent"
output_parent=$(cd -- "$output_parent" && pwd -P)
output="$output_parent/$output_name"
work=$(mktemp -d "$output_parent/.package-windows.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

project="$repo/src/RankOverlay.Windows"
channel=win-x64
app_id=MajsoulRankOverlay.App
main_exe=RankOverlay.Windows.exe
vpk_version=1.2.161
prefix="majsoul-rank-overlay-v$version-$channel"
publish="$work/publish"
packed="$work/velopack"
stage="$work/assets/$output_name"
mkdir -p -- "$packed" "$stage"

dotnet publish "$project/RankOverlay.Windows.csproj" --configuration Release \
    --runtime "$channel" --self-contained true -p:Version="$version" -p:DistributionBuild=true \
    -p:DebugType=None --output "$publish"

for entry in "$main_exe" templates/result-screen.png templates/match-mode/{three-player,four-player}.png \
    templates/rank/{3players,4players}/{novice,adept,expert,master,saint,celestial}.png; do
    [[ -s $publish/$entry ]] || fail "publish is missing $entry"
done
private_entry=$(find "$publish" \( -iname '*.lic' -o -iname portable.flag -o \
    -iname settings.json -o -iname data \) -print -quit)
[[ -z $private_entry ]] || fail "unexpected private file or marker in publish: $private_entry"

# Use the notices from the actual self-contained runtime packs selected by the SDK.
licenses="$publish/licenses"
mkdir -- "$licenses"
cp -- "$repo/LICENSE" "$licenses/majsoul-rank-overlay-MIT.txt"
deps="$publish/RankOverlay.Windows.deps.json"
assets="$project/obj/project.assets.json"
package_folders=$(jq -er '.packageFolders | keys[]' "$assets")

runtime_version() {
    jq -er --arg prefix "runtimepack.$1/" '
        [.libraries | keys[] | select(startswith($prefix)) | ltrimstr($prefix)]
        | if length == 1 then .[0] else error("expected one installed runtime pack: " + $prefix) end
    ' "$deps"
}

copy_pack_notice() {
    local folder
    while IFS= read -r folder; do
        if [[ -f $folder/$1/$2/$3 ]]; then
            cp -- "$folder/$1/$2/$3" "$licenses/$4"
            return
        fi
    done <<< "$package_folders"
    fail "missing NuGet runtime notice: $1/$2/$3"
}

fetch_notice() {
    curl -fsSL --output "$licenses/$2" "$1"
    [[ -s $licenses/$2 ]] || fail "empty license or notice: $1"
}

core_version=$(runtime_version "Microsoft.NETCore.App.Runtime.$channel")
desktop_version=$(runtime_version "Microsoft.WindowsDesktop.App.Runtime.$channel")
copy_pack_notice "microsoft.netcore.app.runtime.$channel" "$core_version" LICENSE.TXT dotnet-runtime-MIT.txt
copy_pack_notice "microsoft.netcore.app.runtime.$channel" "$core_version" THIRD-PARTY-NOTICES.TXT dotnet-runtime-third-party.txt
copy_pack_notice "microsoft.windowsdesktop.app.runtime.$channel" "$desktop_version" LICENSE dotnet-desktop-MIT.txt
raw=https://raw.githubusercontent.com
fetch_notice "$raw/dotnet/winforms/v$desktop_version/THIRD-PARTY-NOTICES.TXT" dotnet-desktop-third-party.txt

# The Windows SDK projection and WinRT.Runtime.dll are distributed alongside .NET.
fetch_notice 'https://aka.ms/WinSDKLicenseURL' windows-sdk-license.rtf
fetch_notice "$raw/microsoft/CsWinRT/2.2.0.241111.1/LICENSE" cswinrt-MIT.txt

# ImageSharp's Apache-2.0 option applies to this open-source app. The build key is not a notice.
printf 'ImageSharp\nCopyright (c) Six Labors\nLicensed under the Apache License, Version 2.0.\n' > "$licenses/ImageSharp-notice.txt"
fetch_notice 'https://www.apache.org/licenses/LICENSE-2.0.txt' ImageSharp-Apache-2.0.txt
fetch_notice "$raw/SixLabors/ImageSharp/8e97fb28195a06b9ff6da2938ce87419a828f922/THIRD-PARTY-NOTICES.TXT" ImageSharp-third-party.txt

# Source revisions come from the corresponding NuGet packages' repository metadata.
fetch_notice "$raw/amerkoleci/Vortice.Windows/9e609cb9439c9872aa1b339f177e40ec96f77239/LICENSE" Vortice.Windows-MIT.txt
fetch_notice "$raw/amerkoleci/Vortice.Mathematics/fa05ec6dcba48f3f7331791da6dc7f3d866b2ad6/LICENSE" Vortice.Mathematics-MIT.txt
fetch_notice "$raw/SharpGenTools/SharpGenTools/6990bcafe124a4c22515ad19cee5a081da8db67b/LICENSE.txt" SharpGenTools-MIT.txt
fetch_notice "$raw/velopack/velopack/$vpk_version/LICENSE" Velopack-MIT.txt

dotnet tool install vpk --version "$vpk_version" --tool-path "$work/tools"
"$work/tools/vpk" '[win]' pack --skip-updates --legacyConsole \
    --packId "$app_id" --packVersion "$version" --packDir "$publish" \
    --outputDir "$packed" --channel "$channel" --runtime win10.0.19041-x64 \
    --mainExe "$main_exe" --packTitle 'majsoulRankMeter - 雀魂段位メーター' --packAuthors sakots \
    --icon "$project/Assets/App.ico" --shortcuts StartMenuRoot --delta None --noPortable

feed="releases.$channel.json"
full=$(jq -er --arg id "$app_id" --arg version "$version" '
    .Assets
    | if length == 1 and .[0].Type == "Full" and .[0].PackageId == $id and .[0].Version == $version
      then .[0].FileName else error("expected one full update for the packaged version") end
' "$packed/$feed")
[[ $full == "$app_id-$version-$channel-full.nupkg" ]] || fail "unexpected update package name: $full"
unzip -Z1 "$packed/$full" > "$work/update-entries"
grep -Fxq "lib/app/$main_exe" "$work/update-entries" || fail 'main executable missing from update package'
if grep -Eiq '(^|/)(portable[.]flag|settings[.]json|data)(/|$)|[.]lic$' "$work/update-entries"; then
    fail 'unexpected private file or marker in update package'
fi
mv -- "$packed/$app_id-$channel-Setup.exe" "$stage/$prefix-setup.exe"
mv -- "$packed/$feed" "$packed/$full" "$stage/"

# Only the plain ZIP gets the portable marker, after Velopack has sealed its payload.
: > "$publish/portable.flag"
cp -- "$repo/README.md" "$publish/README.md"
cat > "$publish/QUICKSTART.txt" <<'EOF'
雀魂段位メーター：ポータブル版

1. ZIPをすべて展開し、フォルダー内の RankOverlay.Windows.exe を起動します。
2. タスクトレイから「設定」を開き、雀魂のウィンドウを選びます。
   Tesseractが未導入なら「Tesseractを導入」を選びます。
3. OBSでは、既定で data\rank-3.txt（三麻）、data\rank-4.txt（四麻）を使います。
4. 更新するときはアプリを終了し、新版を別のフォルダーに展開してから data をコピーします。
   設置場所を変えた場合はOBSの参照先も変更してください。

詳しい設定手順：README.md または https://github.com/sakots/majsoul-rank-overlay#readme
EOF
(
    cd -- "$publish"
    zip -q -r -X "$stage/$prefix-portable.zip" .
)

# Move to the parent so this directory replaces only an absent or empty target.
check_output "$output"
mv -- "$stage" "$output_parent/"
printf 'Release assets: %s\n' "$output"
