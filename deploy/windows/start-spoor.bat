@echo off
rem ================================================================
rem  SPOOR-server testen op deze pc, bereikbaar via een tijdelijke
rem  HTTPS-tunnel van Cloudflare (gratis, geen account nodig).
rem ================================================================
title SPOOR-server (test)
cd /d "%~dp0"

if not exist cloudflared.exe (
  echo cloudflared.exe wordt eenmalig gedownload van github.com/cloudflare ...
  powershell -NoProfile -Command "Invoke-WebRequest https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe -OutFile cloudflared.exe"
  if not exist cloudflared.exe (
    echo Downloaden mislukt. Download cloudflared-windows-amd64.exe handmatig, hernoem naar cloudflared.exe en zet het in deze map.
    pause
    exit /b 1
  )
)

rem Server starten (alleen bereikbaar op deze pc; de tunnel maakt hem bereikbaar voor telefoons).
rem De server vraagt het tunneladres op bij cloudflared, zodat de QR-code in het dashboard klopt.
set SPOOR_CLOUDFLARED_METRICS=http://127.0.0.1:5081
start "SPOOR-server" Spoor.Server.exe --urls http://localhost:5080
timeout /t 4 /nobreak >nul

echo.
echo ================================================================
echo  Dashboard op deze pc:  http://localhost:5080
echo  Wachtwoord dashboard:  zie data\admin-password.txt
echo.
echo  Hieronder verschijnt zo een regel met  https://....trycloudflare.com
echo  Dat is het SERVERADRES dat zoekers in de app invullen.
echo  Het adres verandert bij elke herstart van dit venster.
echo  Sluit dit venster om de tunnel te stoppen.
echo ================================================================
echo.
start "" http://localhost:5080
cloudflared.exe tunnel --no-autoupdate --metrics 127.0.0.1:5081 --url http://localhost:5080
