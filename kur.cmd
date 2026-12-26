@echo off
cd /d "%~dp0"
set "HEDEF=%LOCALAPPDATA%\Programs\Gecit"
echo Derleniyor...
dotnet build src\GecitApp -c Release -v q --nologo > derleme.txt 2>&1
if errorlevel 1 goto hata
if exist "%HEDEF%\GecitApp.exe" start "" /wait "%HEDEF%\GecitApp.exe" --kapat
xcopy /e /y /i /q "src\GecitApp\bin\Release\net10.0-windows" "%HEDEF%" >> derleme.txt 2>&1
if errorlevel 1 goto hata
start "" "%HEDEF%\GecitApp.exe" --kur
exit /b 0
:hata
type derleme.txt
echo.
echo Kurulum tamamlanamadi. derleme.txt dosyasina bakin.
pause
exit /b 1
