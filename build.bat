@echo off
setlocal
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo csc.exe not found. Install .NET Framework 4.x.
  exit /b 1
)

"%CSC%" /nologo /target:exe /win32manifest:RogLanFix.manifest /out:RogLanFix.exe /r:System.dll /r:System.Core.dll /r:System.Management.dll /r:System.ServiceProcess.dll AssemblyInfo.cs RogLanFix.cs
if errorlevel 1 exit /b 1

"%CSC%" /nologo /target:winexe /win32manifest:RogLanFixCtl.manifest /out:RogLanFixCtl.exe /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll /r:System.ServiceProcess.dll AssemblyInfo.cs RogLanFixCtl.cs
if errorlevel 1 exit /b 1

"%CSC%" /nologo /target:winexe /out:RogLanFixTray.exe /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.ServiceProcess.dll AssemblyInfo.cs RogLanFixTray.cs
if errorlevel 1 exit /b 1

"%CSC%" /nologo /target:winexe /win32manifest:RogLanFixSetup.manifest /out:RogLanFixSetup.exe /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /resource:RogLanFix.exe /resource:RogLanFixCtl.exe /resource:RogLanFixTray.exe AssemblyInfo.cs RogLanFixSetup.cs
if errorlevel 1 exit /b 1

echo Build OK: RogLanFix.exe / RogLanFixCtl.exe / RogLanFixTray.exe / RogLanFixSetup.exe
