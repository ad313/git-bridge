@echo off
REM update by deepseek 202611261406: SMB availability checker launcher.
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Test-GitBridgeSmb.ps1" %*
set EXITCODE=%ERRORLEVEL%
if not "%EXITCODE%"=="0" if "%~1"=="" pause
exit /b %EXITCODE%
