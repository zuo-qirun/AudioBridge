[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Serial,
    [Parameter(Mandatory)][string] $PhoneIPv4,
    [Parameter(Mandatory)][string] $PcIPv4,
    [ValidateRange(5, 900)][int] $Seconds = 180,
    [ValidateSet('steady','spikes','stalls')][string] $Profile = 'steady',
    [string] $TraceFile,
    [ValidateRange(0, 300)][int] $TargetMs = 0
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$lab = Join-Path $root 'artifacts/wifi'
$tag = [guid]::NewGuid().ToString('N')
$remote = "/data/local/tmp/audiobridge-$tag.dex"
$work = Join-Path $lab $tag
$null = New-Item -ItemType Directory -Path $work
if (!$TraceFile) { $TraceFile = Join-Path $lab "$Profile-$tag.tsv" }
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } elseif ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } else { "$env:LOCALAPPDATA\Android\Sdk" }
$gradle = if ($env:GRADLE_USER_HOME) { $env:GRADLE_USER_HOME } else { "$env:USERPROFILE\.gradle" }
$classes = "$root\android\app\build\tmp\kotlin-classes\debug"
$stdlib = (Get-Item "$gradle\caches\modules-2\files-2.1\org.jetbrains.kotlin\kotlin-stdlib\2.0.21\*\kotlin-stdlib-2.0.21.jar" | Select-Object -First 1).FullName
if (!(Test-Path "$classes\dev\audiobridge\BatchReader.class") -or !$stdlib) { throw 'Build android assembleDebug first.' }
$apk = (adb -s $Serial shell pm path dev.audiobridge | Where-Object { $_ -match '/base\.apk$' } | Select-Object -First 1)
if ($LASTEXITCODE -or !$apk) { throw 'Install the current debug APK first.' }
$apk = $apk.Trim().Substring('package:'.Length)
& "$env:JAVA_HOME\bin\javac.exe" --release 11 -cp "$classes;$stdlib" -d $work "$PSScriptRoot\WifiProbe.java"
if ($LASTEXITCODE) { throw 'javac failed' }
& "$sdk\build-tools\35.0.0\d8.bat" --min-api 31 --lib "$sdk\platforms\android-35\android.jar" --classpath $classes --classpath $stdlib --output $work "$work\WifiProbe.class"
if ($LASTEXITCODE) { throw 'd8 failed' }
dotnet build "$root\windows\Checks" -c Release
if ($LASTEXITCODE) { throw 'Checks build failed' }
try {
    adb -s $Serial push "$work\classes.dex" $remote
    if ($LASTEXITCODE) { throw 'adb push failed' }
    adb -s $Serial shell chmod 444 $remote
    if ($LASTEXITCODE) { throw 'chmod failed' }
    dotnet run --project "$root\windows\Checks" -c Release --no-build -- wifi $Serial $PhoneIPv4 $PcIPv4 $remote $apk $Seconds $Profile $TraceFile $TargetMs
    if ($LASTEXITCODE) { throw 'Wi-Fi validation failed' }
    Write-Host "Trace saved to $TraceFile"
} finally {
    adb -s $Serial shell rm -f $remote
    if ($LASTEXITCODE) { Write-Warning "Could not remove $remote from test phone" }
    Remove-Item -LiteralPath "$work\WifiProbe.class","$work\classes.dex" -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $work -ErrorAction SilentlyContinue
}
