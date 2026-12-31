$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (Get-Process AudioBridge -ErrorAction SilentlyContinue) {
        throw 'Exit AudioBridge from the system tray before publishing.'
    }
    New-Item -ItemType Directory -Path artifacts -Force | Out-Null
    Push-Location android
    try {
        .\gradlew.bat assembleDebug assembleDebugAndroidTest testDebugUnitTest lintDebug
        if ($LASTEXITCODE) { throw 'Android build or tests failed.' }
    } finally { Pop-Location }
    Copy-Item android/app/build/outputs/apk/debug/app-debug.apk artifacts/AudioBridge-0.2.0-debug.apk
    dotnet run --project windows/Checks
    if ($LASTEXITCODE) { throw 'Windows checks failed.' }
    dotnet publish windows/AudioBridge -c Release -r win-x64 -p:Platform=x64 --self-contained true -o artifacts/Windows-x64
    if ($LASTEXITCODE) { throw 'Windows publish failed.' }
    foreach ($item in 'AudioBridge.exe','MainPage.xbf','MainWindow.xbf','App.xbf','AudioBridge.pri','Assets/AppIcon.ico') {
        if (!(Test-Path -LiteralPath "artifacts/Windows-x64/$item")) { throw "Missing $item" }
    }
    Compress-Archive -Path artifacts/Windows-x64 -DestinationPath artifacts/AudioBridge-0.2.0-Windows-x64.zip -Force
} finally { Pop-Location }
