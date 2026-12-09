@echo off
chcp 65001 >nul
set "CIL=%APPDATA%\Autodesk\ApplicationPlugins\PopiskyRezu.bundle"
if exist "%CIL%" (
  rmdir /s /q "%CIL%"
  echo  Plugin PopiskyRezu je odinstalovany. Restartuj Civil 3D.
) else (
  echo  Plugin PopiskyRezu nebyl nainstalovany.
)
echo.
pause
