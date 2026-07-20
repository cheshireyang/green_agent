@echo off
setlocal
cd /d "%~dp0"
PortableAgent.exe %*
set "ERR=%ERRORLEVEL%"
echo.
pause
exit /b %ERR%