#!/bin/sh
# Сборка на Linux/macOS с Mono (mcs):  ./build.sh 1.1.0
# На Windows то же делает GitHub Actions (.github/workflows/build-windows.yml).
set -e
VER="${1:-1.0.0}"
cd "$(dirname "$0")"
printf '[assembly: System.Reflection.AssemblyVersion("%s.0")]\n[assembly: System.Reflection.AssemblyFileVersion("%s.0")]\n' "$VER" "$VER" > Podruchny/Version.cs
mkdir -p out
(cd Podruchny && mcs -target:winexe -platform:x64 -codepage:65001 -win32icon:icon.ico -out:../out/Podruchny.exe \
  -resource:appicon.png,Podruchny.appicon.png $( [ -f music_recognizer.exe ] && echo -resource:music_recognizer.exe,Podruchny.music_recognizer.exe ) \
  -r:System.dll -r:System.Drawing.dll -r:System.Windows.Forms.dll -r:System.Web.Extensions.dll \
  Podruchny.cs UiKit.cs Wallpaper.cs Updater.cs VoiceChanger.cs Version.cs)
cp out/Podruchny.exe Installer/Podruchny.exe
echo "$VER" > Installer/version.txt
(cd Installer && mcs -target:winexe -platform:x64 -codepage:65001 -win32icon:../Podruchny/icon.ico -out:../out/Podruchny_Setup.exe \
  -resource:version.txt,version.txt -resource:Podruchny.exe,Podruchny.exe \
  -r:System.dll -r:System.Drawing.dll -r:System.Windows.Forms.dll Installer.cs)
rm -f Installer/Podruchny.exe Installer/version.txt
echo "Готово: out/Podruchny_Setup.exe (версия $VER)"
