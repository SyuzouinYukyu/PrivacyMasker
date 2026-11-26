@echo off
if /i not "%USERNAME%"=="WDAGUtilityAccount" exit /b 1
copy /y "C:\PMInput\guest-probe.ps1" "%TEMP%\PrivacyMasker-guest-probe.ps1" >nul
if errorlevel 1 exit /b 1
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "%TEMP%\PrivacyMasker-guest-probe.ps1" >C:\PMResults\stdout.txt 2>C:\PMResults\stderr.txt
if errorlevel 1 echo sandbox logon command failed > C:\PMResults\launch-error.txt

