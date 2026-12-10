#!/usr/bin/env sh
# Builds Buddy-<version>-x86_64.AppImage from the self-contained publish (out/Buddy), as release.yml does:
# packaging/linux/appimage.sh 1.4.0
set -e
version=${1:?version}
root=$(cd "$(dirname "$0")/../.." && pwd)
dir="$root/out/Buddy.AppDir"
rm -rf "$dir"
mkdir -p "$dir/usr/bin"
cp -r "$root/out/Buddy/." "$dir/usr/bin/"
cp "$root/packaging/linux/AppRun" "$dir/AppRun"
chmod +x "$dir/AppRun" "$dir/usr/bin/Buddy.App"
cp "$root/packaging/linux/buddy.desktop" "$dir/buddy.desktop"
# The icon: the largest image of the Windows .ico, as PNG (ImageMagick).
convert "$root/src/Buddy.App/buddy.ico[0]" -resize 256x256 "$dir/buddy.png"
ARCH=x86_64 appimagetool "$dir" "$root/out/Buddy-$version-x86_64.AppImage"