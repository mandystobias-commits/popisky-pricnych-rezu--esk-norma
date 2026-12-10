@echo off
chcp 65001 >nul
echo.
echo  Instalace pluginu PopiskyRezu pro Civil 3D 2026 a 2027
echo  =======================================================
echo.
set "CIL=%APPDATA%\Autodesk\ApplicationPlugins\PopiskyRezu.bundle"
if not exist "%~dp0PopiskyRezu.bundle\PackageContents.xml" (
  echo  CHYBA: Vedle tohoto souboru chybi slozka PopiskyRezu.bundle.
  echo  Nejdriv rozbal cely ZIP a spust tento soubor z rozbalene slozky.
  echo.
  pause
  exit /b 1
)
if not exist "%APPDATA%\Autodesk\ApplicationPlugins" mkdir "%APPDATA%\Autodesk\ApplicationPlugins"
if exist "%CIL%" rmdir /s /q "%CIL%"
xcopy "%~dp0PopiskyRezu.bundle" "%CIL%\" /e /i /q /y >nul
if errorlevel 1 (
  echo  CHYBA: Kopirovani se nepovedlo. Zavri Civil 3D a zkus to znovu.
) else (
  echo  HOTOVO. Plugin je nainstalovany do:
  echo  %CIL%
  echo.
  echo  Ted zavri a znovu spust Civil 3D (2026 nebo 2027).
)
echo.
pause
