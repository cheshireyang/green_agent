@echo off
setlocal
cd /d "%~dp0"
PortableAgent.exe configure %*
set "ERR=%ERRORLEVEL%"
echo.
pause
exit /b %ERR%