@echo off
setlocal
cd /d "%~dp0"
PortableAgent.exe doctor %*
set "ERR=%ERRORLEVEL%"
echo.
pause
exit /b %ERR%