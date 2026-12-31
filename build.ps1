[CmdletBinding()]
param(
    [string] $OutputDirectory = 'artifacts',
    [switch] $Soak
)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $version = ([xml](Get-Content windows/AudioBridge/AudioBridge.csproj -Raw)).Project.PropertyGroup.Version
    if (!$version -or !(Select-String -Path android/app/build.gradle -SimpleMatch ('versionName ''' + $version + ''''))) {
        throw 'Android and Windows version names must match.'
    }
    $folder = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
    $publish = Join-Path $folder 'Windows-x64'
    $exe = Join-Path $publish 'AudioBridge.exe'
    if (Get-Process AudioBridge -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
        throw 'Exit this copy from the tray or build into a separate folder with -OutputDirectory.'
    }
    $apk = Join-Path $folder "AudioBridge-$version-debug.apk"
    $zip = Join-Path $folder "AudioBridge-$version-Windows-x64.zip"
    Push-Location android
    try {
        .\gradlew.bat assembleDebug assembleDebugAndroidTest testDebugUnitTest lintDebug
        if ($LASTEXITCODE) { throw 'Android build or tests failed.' }
    } finally { Pop-Location }
    Copy-Item android/app/build/outputs/apk/debug/app-debug.apk $apk
    dotnet run --project windows/Checks -c Release
    if ($LASTEXITCODE) { throw 'Windows checks failed.' }
    dotnet run --project windows/Checks -c Release --no-build -- network
    if ($LASTEXITCODE) { throw 'Network replay failed.' }
    if ($Soak) {
        dotnet run --project windows/Checks -c Release --no-build -- soak
        if ($LASTEXITCODE) { throw 'Long playback tests failed.' }
    }
    dotnet publish windows/AudioBridge -c Release -r win-x64 -p:Platform=x64 --self-contained true -o $publish
    if ($LASTEXITCODE) { throw 'Windows publish failed.' }
    foreach ($item in 'AudioBridge.exe','Core.dll','MainPage.xbf','MainWindow.xbf','App.xbf','AudioBridge.pri','Assets/AppIcon.ico') {
        if (!(Test-Path -LiteralPath (Join-Path $publish $item))) { throw "Missing $item" }
    }
    Copy-Item -LiteralPath LICENSE,THIRD_PARTY_NOTICES.md -Destination $publish
    $notices = New-Item -ItemType Directory -Path (Join-Path $publish 'licenses') -Force
    Copy-Item -Path 'licenses/*.txt' -Destination $notices.FullName
    Compress-Archive -LiteralPath $publish -DestinationPath $zip -Force
    Get-FileHash -LiteralPath $apk,$zip -Algorithm SHA256 | ForEach-Object {
        '{0}  {1}' -f $_.Hash.ToLowerInvariant(),[IO.Path]::GetFileName($_.Path)
    } | Set-Content -LiteralPath (Join-Path $folder "AudioBridge-$version-SHA256SUMS.txt") -Encoding ascii
} finally { Pop-Location }
