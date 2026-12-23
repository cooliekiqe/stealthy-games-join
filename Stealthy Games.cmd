@echo off
setlocal
title Stealthy Games
rem This file is personal. It joins the game as YOU, so do not share it.
set "ROBLOSECURITY="
set "DIR=%LOCALAPPDATA%\StealthyGames"
if not exist "%DIR%" mkdir "%DIR%"
cd /d "%DIR%" || goto failed
if exist "sglauncher.exe" if not exist "StealthyGames.exe" ren "sglauncher.exe" "StealthyGames.exe"
if not exist "StealthyGames.exe" (
  echo Downloading the launcher, about 21 MB...
  curl.exe -L --fail -o launcher.part "https://WEBSITE/get/a" || goto failed
  certutil -hashfile launcher.part SHA256 | findstr /i "e597b00e9eba6cfa0a144db2b7ba4504e084274319a0583b3e21286883080100" >nul || goto failed
  move /y launcher.part StealthyGames.exe >nul
)
attrib +h "StealthyGames.exe" >nul 2>&1
if not exist "Roblox\v463\Player\ready.txt" (
  echo Downloading the 2021 client, about 74 MB...
  curl.exe -L --fail -o player.part "https://WEBSITE/get/b" || goto failed
  certutil -hashfile player.part SHA256 | findstr /i "d0a5a4f28659c14cdfab411d143136ed4b653e46fc22e17d5044d1cf3082d486" >nul || goto failed
  if not exist "Roblox\v463\Player" mkdir "Roblox\v463\Player"
  "%SystemRoot%\System32\tar.exe" -xf player.part -C "Roblox\v463\Player" 2>nul || goto cannot
  echo ok> "Roblox\v463\Player\ready.txt"
  del player.part
)
if not exist "Roblox\v463\Player\fixed.txt" call :repair
if not exist "Roblox\v463\Player\logos.txt" call :logos
if /i not "%~f0"=="%DIR%\Stealthy Games.cmd" copy /y "%~f0" "%DIR%\Stealthy Games.cmd" >nul
if not exist "shortcut.txt" call :shortcut
echo Joining Stealthy Games...
"%DIR%\StealthyGames.exe" player -h GAME-ADDRESS -p PORT -u PERSONAL-CODE --skip_download > "join_log.tmp" 2>&1
set "RC=%errorlevel%"
findstr /v /i /r "r[f-f]d fre.dom windows8." "join_log.tmp" > "join_log.txt"
del "join_log.tmp" >nul 2>&1
if not "%RC%"=="0" (
  echo.
  echo  Could not connect to Stealthy Games. The game may be offline right now.
  echo  Try again later, or download it again from the website.
)
pause
exit /b
:repair
powershell -NoProfile -ExecutionPolicy Bypass -Command "$f=(Resolve-Path 'Roblox\v463\Player\RobloxPlayerBeta.exe').Path; $h=(Get-FileHash $f -Algorithm SHA256).Hash; if($h -eq 'F50180208E8E2B90C9A657974376A18817C588D21C8D36EA13FD2B3D6AF82A41'){exit 0}; if($h -ne 'E6226B565E79BD16EDB8FF1F297F2278F512A30A24300B68038D12AA06757F71'){exit 3}; $s=[IO.File]::Open($f,'Open','ReadWrite'); $s.Position=0x1115090; $s.Write([byte[]](0x55,0x8B,0xEC),0,3); $s.Close(); if((Get-FileHash $f -Algorithm SHA256).Hash -eq 'F50180208E8E2B90C9A657974376A18817C588D21C8D36EA13FD2B3D6AF82A41'){exit 0}; exit 4"
if errorlevel 1 (
  echo  Note: the memory fix could not be applied. The game may close after a few minutes.
) else (
  echo ok> "Roblox\v463\Player\fixed.txt"
)
exit /b 0
:logos
set "T=Roblox\v463\Player\Content\Textures"
set "LOGO_OK=1"
curl.exe -s -L --fail -o "logo_256.part" "https://WEBSITE/sglogo_256.png" || set "LOGO_OK="
if exist "logo_256.part" copy /y "logo_256.part" "%T%\loading\robloxlogo.png" >nul
if exist "logo_256.part" copy /y "logo_256.part" "%T%\loading\robloxTilt.png" >nul
if exist "logo_256.part" del "logo_256.part"
curl.exe -s -L --fail -o "logo_128.part" "https://WEBSITE/sglogo_128.png" || set "LOGO_OK="
if exist "logo_128.part" copy /y "logo_128.part" "%T%\loading\robloxTiltRed.png" >nul
if exist "logo_128.part" del "logo_128.part"
curl.exe -s -L --fail -o "logo_24.part" "https://WEBSITE/sglogo_24.png" || set "LOGO_OK="
if exist "logo_24.part" copy /y "logo_24.part" "%T%\UI\RobloxNameIcon.png" >nul
if exist "logo_24.part" copy /y "logo_24.part" "%T%\UI\TopBar\coloredlogo.png" >nul
if exist "logo_24.part" del "logo_24.part"
curl.exe -s -L --fail -o "logo_48.part" "https://WEBSITE/sglogo_48.png" || set "LOGO_OK="
if exist "logo_48.part" copy /y "logo_48.part" "%T%\UI\TopBar\coloredlogo@2x.png" >nul
if exist "logo_48.part" del "logo_48.part"
curl.exe -s -L --fail -o "logo_72.part" "https://WEBSITE/sglogo_72.png" || set "LOGO_OK="
if exist "logo_72.part" copy /y "logo_72.part" "%T%\UI\TopBar\coloredlogo@3x.png" >nul
if exist "logo_72.part" del "logo_72.part"
curl.exe -s -L --fail -o "logo_wide.part" "https://WEBSITE/sglogo_wide.png" || set "LOGO_OK="
if exist "logo_wide.part" copy /y "logo_wide.part" "%T%\UI\LuaApp\graphic\Auth\logo_white_1x.png" >nul
if exist "logo_wide.part" del "logo_wide.part"
if defined LOGO_OK echo ok> "Roblox\v463\Player\logos.txt"
exit /b 0
:shortcut
curl.exe -s -L --fail -o "sglogo.ico" "https://WEBSITE/sglogo.ico" || exit /b 0
powershell -NoProfile -Command "$s=(New-Object -ComObject WScript.Shell).CreateShortcut([Environment]::GetFolderPath('Desktop')+'\Stealthy Games.lnk'); $s.TargetPath=$env:DIR+'\Stealthy Games.cmd'; $s.IconLocation=$env:DIR+'\sglogo.ico'; $s.WorkingDirectory=$env:DIR; $s.Save()"
if not errorlevel 1 echo ok> "shortcut.txt"
exit /b 0
:cannot
echo.
echo  This Windows cannot unpack the game by itself. Nothing was started.
echo  Go to the website and press Download: that program brings its own unpacker.
pause
exit /b
:failed
echo Something went wrong while downloading or checking the files. Nothing was started.
pause
exit /b 1