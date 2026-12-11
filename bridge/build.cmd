@echo off
rem Compila ScratchCable.exe con el compilador de C# que trae .NET Framework 4 (viene con Windows).
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" /nologo /langversion:5 /target:exe /platform:anycpu /optimize+ /out:"%~dp0..\dist\ScratchCable.exe" /r:System.Management.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "%~dp0ScratchCable.cs" "%~dp0ConexionPlaca.cs" "%~dp0Diagnostico.cs"
