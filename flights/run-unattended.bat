@echo off
rem Runs one Crucible flight N times, unattended: writes queue.txt, starts the game through Steam, waits for it to close
rem (the flight closes it at the end because quit_at_end=true).
rem   run-unattended.bat FLIGHT.txt "Campaign/save" N
rem Example:  run-unattended.bat loads.txt "Default/pad" 3
rem Save is only needed if the flight uses $SAVE (use "" if not). Needs Steam running. Stop with Ctrl+C.
setlocal
set "HERE=%~dp0"
set "FLIGHT=%~1"
set "SAVE=%~2"
set "N=%~3"
if "%FLIGHT%"=="" (echo usage: run-unattended.bat FLIGHT.txt "Campaign/save" N & exit /b 1)
if "%N%"=="" set N=1
if not exist "%HERE%%FLIGHT%" (echo no flight %HERE%%FLIGHT% & exit /b 1)
for /l %%i in (1,1,%N%) do call :one %%i
exit /b 0

:one
echo run %1 of %N%: %FLIGHT%
(
  echo # written by run-unattended.bat
  echo flight=%FLIGHT%
  echo save=%SAVE%
  echo quit_at_end=true
) > "%HERE%..\queue.txt"
start "" steam://rungameid/954850
:wait_start
timeout /t 10 /nobreak >nul
tasklist /fi "imagename eq KSP2_x64.exe" | find /i "KSP2_x64.exe" >nul || goto wait_start
:wait_end
timeout /t 10 /nobreak >nul
tasklist /fi "imagename eq KSP2_x64.exe" | find /i "KSP2_x64.exe" >nul && goto wait_end
echo run %1 finished
exit /b 0
