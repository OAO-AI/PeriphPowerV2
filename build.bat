@echo off
chcp 65001 >nul
setlocal
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FW%\csc.exe" set "FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319"

"%FW%\csc.exe" /nologo /target:winexe /optimize+ /debug- /platform:anycpu ^
  /codepage:65001 /filealign:512 ^
  /win32manifest:"%~dp0src\app.manifest" ^
  /win32icon:"%~dp0src\app.ico" ^
  /resource:"%~dp0src\web\index.html",PeriphPower.web.index.html ^
  /resource:"%~dp0src\web\styles.css",PeriphPower.web.styles.css ^
  /resource:"%~dp0src\web\app.js",PeriphPower.web.app.js ^
  /resource:"%~dp0src\app.ico",PeriphPower.app.ico ^
  /out:"%~dp0PeriphPower.exe" ^
  /r:"%FW%\mscorlib.dll" ^
  /r:"%FW%\System.dll" ^
  /r:"%FW%\System.Core.dll" ^
  /r:"%FW%\System.Drawing.dll" ^
  /r:"%FW%\System.Windows.Forms.dll" ^
  "%~dp0src\AssemblyInfo.cs" ^
  "%~dp0src\Models.cs" ^
  "%~dp0src\Json.cs" ^
  "%~dp0src\HiddenDevices.cs" ^
  "%~dp0src\UsbCatalog.cs" ^
  "%~dp0src\UsbEnumerator.cs" ^
  "%~dp0src\PassiveListener.cs" ^
  "%~dp0src\TrayMenu.cs" ^
  "%~dp0src\DeviceScanner.cs" ^
  "%~dp0src\BluetoothScanner.cs" ^
  "%~dp0src\UsbReceiverScanner.cs" ^
  "%~dp0src\DeviceMerger.cs" ^
  "%~dp0src\DeviceNaming.cs" ^
  "%~dp0src\Theme.cs" ^
  "%~dp0src\IconFactory.cs" ^
  "%~dp0src\HttpServer.cs" ^
  "%~dp0src\WebUi.cs" ^
  "%~dp0src\UiCache.cs" ^
  "%~dp0src\AppWindow.cs" ^
  "%~dp0src\TrayApp.cs" ^
  "%~dp0src\ApiHandlers.cs" ^
  "%~dp0src\StateBuilder.cs" ^
  "%~dp0src\Alerts.cs" ^
  "%~dp0src\TrayIcon.cs" ^
  "%~dp0src\Program.cs"

if errorlevel 1 (
  echo.
  echo Build failed.
  exit /b 1
) else (
  echo.
  echo Done -^> PeriphPower.exe
  exit /b 0
)