@echo off
cd /d "%~dp0"
echo Derleniyor...
dotnet build src\Gecit -c Release -v q --nologo > derleme.txt 2>&1
if errorlevel 1 (
  type derleme.txt
  echo.
  echo Derleme hatasi. derleme.txt dosyasina bakin.
  pause
  exit /b 1
)
src\Gecit\bin\Release\net10.0\Gecit.exe --kayit son-calisma.txt %*
if errorlevel 1 pause
