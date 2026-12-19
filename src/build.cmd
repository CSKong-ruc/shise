@echo off
setlocal
pushd "%~dp0"
set "NET=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%NET%\csc.exe" (
    echo Microsoft .NET Framework 4.x compiler is required.
    popd
    exit /b 1
)
if not exist "..\ddcolor.onnx" echo Keep the model and ONNX Runtime DLLs beside the executable.
"%NET%\csc.exe" /nologo /codepage:65001 /platform:x64 /target:winexe /optimize+ /out:..\Shise.exe /win32icon:App.ico ^
 /r:"%NET%\WPF\WindowsBase.dll" /r:"%NET%\WPF\PresentationCore.dll" /r:"%NET%\WPF\PresentationFramework.dll" ^
 /r:System.Xaml.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
 /resource:Main.xaml,Main.xaml /resource:Sample.jpg,Sample.jpg /resource:Sample.dat,Sample.dat ^
 App.cs ColorEngine.cs OrtSession.cs PhotoIO.cs
set "RESULT=%ERRORLEVEL%"
popd
exit /b %RESULT%
