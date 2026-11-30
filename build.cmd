@echo off
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo [ERROR] csc.exe not found. .NET Framework 4.x is required.
  exit /b 1
)

rem ---- WinRT projection: read bluetooth "connected" state (built into Windows) ----
set WMD=%WINDIR%\System32\WinMetadata
set GAC=%WINDIR%\Microsoft.NET\assembly\GAC_MSIL
set RTFAC=%GAC%\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll
set WIRUN=%GAC%\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll
if not exist "%RTFAC%" (
  echo [ERROR] System.Runtime facade not found: %RTFAC%
  exit /b 1
)
if not exist "%WIRUN%" (
  echo [ERROR] WindowsRuntime facade not found: %WIRUN%
  exit /b 1
)

"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 ^
 /out:"%~dp0BlueDevice.exe" ^
 /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
 /r:"%RTFAC%" /r:"%WIRUN%" ^
 /r:"%WMD%\Windows.Foundation.winmd" /r:"%WMD%\Windows.Devices.winmd" /r:"%WMD%\Windows.Storage.winmd" ^
 "%~dp0src\Native.cs" "%~dp0src\Model.cs" "%~dp0src\Config.cs" "%~dp0src\Aep.cs" "%~dp0src\BleLink.cs" "%~dp0src\Gatt.cs" ^
 "%~dp0src\BtService.cs" "%~dp0src\LocalDevices.cs" "%~dp0src\Pnp.cs" "%~dp0src\IconFactory.cs" "%~dp0src\Ui.cs" ^
 "%~dp0src\MainForm.cs" "%~dp0src\SideForm.cs" "%~dp0src\SettingsForm.cs" "%~dp0src\NotifyForm.cs" "%~dp0src\TrayTipForm.cs" "%~dp0src\ToastForm.cs" "%~dp0src\App.cs"

if errorlevel 1 (
  echo.
  echo [FAILED] build error
  exit /b 1
)
echo.
echo [OK] BlueDevice.exe built at %~dp0
endlocal
