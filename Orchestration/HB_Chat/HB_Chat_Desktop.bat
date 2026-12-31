@echo off
rem ============================================================================
rem  HB Chat Desktop - the chat app and the orchestration dashboard in one window (WebView2 tabs)
rem    <this>.bat : build (Release) the chat server, the dashboard and the desktop app, then start the desktop app.
rem                 The desktop app starts both servers hidden (or attaches to ones already running) and stops
rem                 the ones it started when it exits.
rem  A server whose port is already in use is not rebuilt (its exe is locked by the running server).
rem  If the desktop app is already running, this only brings its window to the front.
rem    <this>.bat --rebuild [app args] : close the running app (it asks if turns are running), build, start it again
rem                 with the same args. The tray menu does this too. Do not run it from a chat room: it stops with the server.
rem    HB_REBUILD_ERRORS=<file> in the environment (set when asked from the phone) : nobody is at the PC, so never wait for a key,
rem                 and write the build errors to that file.
rem  After the build it also brings the MCP server (publish), the modes and the agent settings up to this code when they are behind,
rem  however it was started. Modes and values edited on this PC are kept. The app tells what was done and what is left.
rem  Desktop settings: %LOCALAPPDATA%\HB_Chat\desktop.json (optional). Server logs: %LOCALAPPDATA%\HB_Chat\logs.
rem ============================================================================
setlocal EnableExtensions
chcp 65001 >nul
cd /d "%~dp0"

rem The app started below reads these: what was behind before this run, and the file that lists the agent settings that followed the source.
set "HB_OUTDATED="
set "HB_SETTINGS_UPDATE="
rem Read by the app after an update: the screen could not be built, so it runs with the last good build.
set "HB_SCREEN_FAILED="
rem Read by the app after a rebuild asked from the phone: the build failed, so it runs with the last good build.
set "HB_BUILD_FAILED="
rem Read by the app too: the servers that were skipped because they were already running.
set "HB_NOT_REBUILT="
set "ERRORS=%HB_REBUILD_ERRORS%"
set "HB_REBUILD_ERRORS="
set "ERROR_LOG="
if defined ERRORS set ERROR_LOG="-flp:errorsonly;logfile=%ERRORS%"
if defined ERRORS del "%ERRORS%" >nul 2>nul
set "CONFIGURATION=Release"
if not defined CHAT_PORT set "CHAT_PORT=5290"
if not defined DASH_PORT set "DASH_PORT=5280"
set "CHAT_PROJ=%~dp0src\HB.Chat\HB.Chat.csproj"
set "DASH_PROJ=%~dp0..\HB_Orchestration\src\HB.Orchestration.Dashboard\HB.Orchestration.Dashboard.csproj"
set "DESK_PROJ=%~dp0src\HB.Chat.Desktop\HB.Chat.Desktop.csproj"
set "DESK_EXE=%~dp0src\HB.Chat.Desktop\bin\%CONFIGURATION%\net10.0-windows10.0.17763.0\HB.Chat.Desktop.exe"

where dotnet >nul 2>nul
if errorlevel 1 (
    echo [ERROR] dotnet was not found on PATH. Install the .NET SDK first.
    if not defined ERRORS pause
    exit /b 1
)

set "REBUILD="
if /I "%~1"=="--rebuild" set "REBUILD=1"
if defined REBUILD goto :close_app

rem Already running: starting it again just brings the existing window to the front.
tasklist /FI "IMAGENAME eq HB.Chat.Desktop.exe" 2>nul | find /I "HB.Chat.Desktop.exe" >nul
if not errorlevel 1 (
    echo [Info] HB Chat Desktop is already running - bringing it to the front.
    if exist "%DESK_EXE%" start "" "%DESK_EXE%"
    exit /b 0
)

:build
call :build_if_free "%CHAT_PORT%" "%CHAT_PROJ%" "chat server" "%~dp0src\HB.Chat.Web\build.cmd"
if errorlevel 1 goto :fail
call :build_if_free "%DASH_PORT%" "%DASH_PROJ%" "dashboard"
if errorlevel 1 goto :fail

echo [Build] desktop app...
dotnet build "%DESK_PROJ%" -c %CONFIGURATION% --nologo -v q %ERROR_LOG%
if errorlevel 1 goto :fail

rem The app starts even if this fails (an agent run is going on, ...): it looks again and tells what is still behind.
call :match_orchestration

echo [Info] Starting HB Chat Desktop.
if defined REBUILD goto :start_same
start "" "%DESK_EXE%"
exit /b 0

rem The app ignores --rebuild, so the args go through as they came.
:start_same
start "" "%DESK_EXE%" %*
exit /b 0

:fail
echo [ERROR] Build failed. See the messages above.
if not defined REBUILD goto :fail_end
if not exist "%DESK_EXE%" goto :fail_end
rem An app built before the React screen was the only one has no screen to show without it.
if not exist "%~dp0src\HB.Chat\wwwroot\v2\index.html" goto :fail_end
set "HB_BUILD_FAILED=1"
if defined ERRORS goto :start_same
echo 빌드에 실패했습니다. 아무 키나 누르면 전에 빌드한 앱을 켭니다.
pause >nul
goto :start_same
:fail_end
if not defined ERRORS pause
exit /b 1

rem A window app: only "start /wait" waits for it and passes its exit code on.
:close_app
if not exist "%DESK_EXE%" goto :wait_port
echo [Info] 떠 있는 앱을 끄는 중... (도는 일이 있으면 앱이 묻습니다)
start "" /wait "%DESK_EXE%" --exit %*
rem A crash gives a negative code, which "if errorlevel 1" would take as success.
if not "%errorlevel%"=="0" (
    echo [ERROR] 앱이 끝나지 않아 멈췄습니다.
    if not defined ERRORS pause
    exit /b 1
)
rem Both ports: a server still closing would look "in use" and not be rebuilt.
:wait_port
powershell -NoProfile -Command "for ($i = 0; $i -lt 20 -and (Get-NetTCPConnection -State Listen -LocalPort %CHAT_PORT%,%DASH_PORT% -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }" >nul 2>nul
goto :build

rem The app just built knows what is behind: 1 = MCP server, 2 = modes, 4 = agent settings, added up in its exit code.
rem 8 = the modes were edited on this PC and stay as they are: nothing to do here, the app started below tells it.
rem When the server cannot be published the rest is left as it is: an old server may not know the new modes.
:match_orchestration
start "" /wait "%DESK_EXE%" --outdated
set "HB_OUTDATED=%errorlevel%"
if %HB_OUTDATED% LSS 1 goto :match_nothing
if %HB_OUTDATED% GTR 15 goto :match_nothing
set "ORCH_BAT=%~dp0..\HB_Orchestration\HB_Orchestration.bat"
set /a "OLD_SERVER=HB_OUTDATED & 1, OLD_MODES=HB_OUTDATED & 2, OLD_SETTINGS=HB_OUTDATED & 4"
if "%OLD_SERVER%"=="0" goto :match_modes
call "%ORCH_BAT%" publish --yes
if errorlevel 1 exit /b 1
:match_modes
if not "%OLD_MODES%"=="0" call "%ORCH_BAT%" modes --yes
if "%OLD_SETTINGS%"=="0" exit /b 0
if not exist "%LOCALAPPDATA%\HB_Orchestration\" mkdir "%LOCALAPPDATA%\HB_Orchestration"
set "HB_SETTINGS_UPDATE=%LOCALAPPDATA%\HB_Orchestration\settings-update.log"
call "%ORCH_BAT%" settings > "%HB_SETTINGS_UPDATE%"
type "%HB_SETTINGS_UPDATE%"
exit /b 0
:match_nothing
set "HB_OUTDATED="
exit /b 0

rem %1 = port, %2 = project, %3 = name, %4 = screen build (optional, a failure only warns while an earlier build is there).
rem Skips the build when something already listens on the port.
rem The server is built first: a new screen on an old server would look as if saving failed.
:build_if_free
powershell -NoProfile -Command "if (Get-NetTCPConnection -State Listen -LocalPort %~1 -ErrorAction SilentlyContinue) { exit 0 } else { exit 1 }" >nul 2>nul
if not errorlevel 1 (
    echo [Info] Port %~1 is in use - the %~3 seems to be running. Not rebuilding it; the desktop app will attach to it.
    set "HB_NOT_REBUILT=%HB_NOT_REBUILT%%~3;"
    exit /b 0
)
if not exist "%~2" (
    echo [ERROR] Project not found: %~2
    exit /b 1
)
echo [Build] %~3...
dotnet build "%~2" -c %CONFIGURATION% --nologo -v q %ERROR_LOG%
if errorlevel 1 exit /b 1
if "%~4"=="" exit /b 0
call "%~4"
if not errorlevel 1 exit /b 0
rem A rebuild from the tray menu runs with the PATH the app was started with.
echo [WARN] If Node.js 24 is missing: install it, exit the app and start this file again from Explorer. The tray menu does not find a new Node.js.
if not exist "%~dp0src\HB.Chat\wwwroot\v2\index.html" (
    echo [ERROR] The screen was not built and there is no earlier build of it.
    exit /b 1
)
set "HB_SCREEN_FAILED=1"
echo [WARN] The screen was not built. Starting with the last good build of it. See the messages above.
timeout /t 10
exit /b 0
