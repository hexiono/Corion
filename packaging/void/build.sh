#!/usr/bin/env bash
# Usage: VOID_PACKAGES=/path/to/void-packages DOTNET=/path/to/dotnet build.sh
set -euo pipefail

root_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)
void_packages=${VOID_PACKAGES:-"$HOME/void-packages"}
dotnet=${DOTNET:-dotnet}
project="$root_dir/src/Corion.CrossPlatform/Corion.CrossPlatform.csproj"
setup_project="$root_dir/src/Corion.Setup.CrossPlatform/Corion.Setup.CrossPlatform.csproj"
updater_project="$root_dir/src/Corion.Updater.CrossPlatform/Corion.Updater.CrossPlatform.csproj"

if [[ ! -f "$project" ]]; then
    echo "Missing project: $project" >&2
    exit 1
fi
if [[ ! -f "$setup_project" ]]; then
    echo "Missing project: $setup_project" >&2
    exit 1
fi
if [[ ! -f "$updater_project" ]]; then
    echo "Missing project: $updater_project" >&2
    exit 1
fi
if [[ ! -x "$void_packages/xbps-src" ]]; then
    echo "Set VOID_PACKAGES to a void-packages checkout with xbps-src." >&2
    exit 1
fi
if ! command -v "$dotnet" >/dev/null 2>&1; then
    if [[ -x "$HOME/.dotnet/dotnet" ]]; then
        dotnet="$HOME/.dotnet/dotnet"
    else
        echo "Set DOTNET to the .NET 10 SDK executable." >&2
        exit 1
    fi
fi

void_packages=$(cd -- "$void_packages" && pwd)
pkg_dir="$void_packages/srcpkgs/corion"
if [[ -e "$pkg_dir" || -L "$pkg_dir" ]]; then
    echo "Refusing to overwrite existing package directory: $pkg_dir" >&2
    exit 1
fi

work_dir=$(mktemp -d "$void_packages/.corion-build.XXXXXX")
created_pkg_dir=0
cleanup() {
    rm -rf -- "$work_dir"
    if (( created_pkg_dir )); then
        rm -rf -- "$pkg_dir"
    fi
}
trap cleanup EXIT

# Build from a copy so publishing does not leave bin/obj changes in the repo.
# Copy all referenced projects, linked Shell sources, assets, and native projects.
mkdir -p "$work_dir/src"
for directory in Corion.CrossPlatform Corion.Core Corion.Platform Corion.Storage Corion.Shell \
    Corion.Setup.CrossPlatform Corion.Updater.CrossPlatform; do
    mkdir -p "$work_dir/src/$directory"
    tar -C "$root_dir/src/$directory" --exclude='*/bin' --exclude='*/obj' -cf - . \
        | tar -C "$work_dir/src/$directory" -xf -
done
cp -a "$root_dir/assets" "$work_dir/"
mkdir -p "$work_dir/native"
tar -C "$root_dir/native" --exclude='*/target' -cf - . | tar -C "$work_dir/native" -xf -
cp -a "$root_dir/packaging" "$work_dir/"
cp "$root_dir/Directory.Build.targets" "$work_dir/"
"$dotnet" publish "$work_dir/src/Corion.CrossPlatform/Corion.CrossPlatform.csproj" \
    -c Release -r linux-x64 --self-contained true \
    -o "$work_dir/publish" --nologo
"$dotnet" publish "$work_dir/src/Corion.Setup.CrossPlatform/Corion.Setup.CrossPlatform.csproj" \
    -c Release -r linux-x64 --self-contained true \
    -o "$work_dir/setup-publish" --nologo
"$dotnet" publish "$work_dir/src/Corion.Updater.CrossPlatform/Corion.Updater.CrossPlatform.csproj" \
    -c Release -r linux-x64 --self-contained true \
    -o "$work_dir/updater-publish" --nologo

# xbps-src resolves srcpkgs relative to its checkout. Stage a temporary
# package and remove it afterwards; an existing corion package is never touched.
created_pkg_dir=1
mkdir -p "$pkg_dir/files"
cp "$root_dir/packaging/void/template" "$pkg_dir/template"
cp -a "$work_dir/publish" "$pkg_dir/files/publish"
cp -a "$work_dir/setup-publish" "$pkg_dir/files/setup-publish"
cp -a "$work_dir/updater-publish" "$pkg_dir/files/updater-publish"
cp "$root_dir/LICENSE" "$pkg_dir/files/LICENSE"
cp "$root_dir/assets/brand/corion-mark.png" "$pkg_dir/files/corion.png"
if [[ -f "$root_dir/packaging/THIRD_PARTY_NOTICES.md" ]]; then
    cp "$root_dir/packaging/THIRD_PARTY_NOTICES.md" \
        "$pkg_dir/files/THIRD_PARTY_NOTICES.md"
fi

(
    cd "$void_packages"
    ./xbps-src pkg corion
)
