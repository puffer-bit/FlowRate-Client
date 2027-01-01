#!/usr/bin/env bash
# Puts the winter icons (AppIcons/HeadphonesWinter: the headphones with a snowflake in place of the sound bars)
# over the usual ones (AppIcons/Headphones) in the working tree, so a build made after it carries them
# everywhere: the executable, the installers and update packages, the macOS bundle, the Linux icons, the
# Android launcher and notifications, the window, Dock and tray icons and the startup wordmark; its
# Kit.axaml (IsWinterKit) also lets snow fall behind the stream tiles. Run by the build workflow when
# its winter input is on (.github/workflows/build.yml); locally `git checkout -- <AppIcons/Headphones>`
# brings the usual icons back.
#
# The winter kit is built by `python3 AppIcons/Headphones/build.py --winter`.
#
# Usage: ./winter-icons.sh
set -euo pipefail
cd "$(dirname "$(readlink -f "$0")")/../.."

ICONS=Client/Client.Avalonia.Assets/AppIcons
[[ -f "$ICONS/HeadphonesWinter/flowrate.ico" ]] || { echo "error: $ICONS/HeadphonesWinter has no icons" >&2; exit 1; }

# Only what the winter kit has: the wordmarks, the builder and its README stay
cp -R "$ICONS/HeadphonesWinter/." "$ICONS/Headphones/"
echo "Winter icons put over $ICONS/Headphones"
