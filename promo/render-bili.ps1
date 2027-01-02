[CmdletBinding()]
param(
    [string]$Soundtrack = "$PSScriptRoot/public/theme.mp3",
    [string]$Browser = "C:/Program Files/Google/Chrome/Application/chrome.exe",
    [switch]$MixOnly
)

$ErrorActionPreference = "Stop"
$Soundtrack = (Resolve-Path -LiteralPath $Soundtrack).Path
Push-Location $PSScriptRoot
try {
    function Invoke-RenderStep([string]$Program, [string[]]$Arguments) {
        & $Program @Arguments
        if ($LASTEXITCODE -ne 0) { throw "$Program failed ($LASTEXITCODE)" }
    }
    $media = "../artifacts/media"
    $dest = "../artifacts/bilibili"
    New-Item -ItemType Directory -Path $media, $dest -Force | Out-Null
    $base = "$media/bili-base.mp4"
    $output = "$dest/AudioBridge-Bilibili.mp4"
    if (!$MixOnly) {
        $remotion = "./node_modules/.bin/remotion.cmd"
        $options = @("--gl=angle")
        if ($Browser -and (Test-Path -LiteralPath $Browser)) { $options += "--browser-executable=$Browser" }
        Invoke-RenderStep "npm.cmd" @("run", "check")
        foreach ($item in @{"Cover"="AudioBridge-cover.jpg"; "Compact"="AudioBridge-cover-4x3.jpg"}.GetEnumerator()) {
            Invoke-RenderStep $remotion (@("still", "src/bili.tsx", $item.Key, "$dest/$($item.Value)", "--jpeg-quality=96") + $options)
        }
        Invoke-RenderStep $remotion (@("render", "src/bili.tsx", "Bili", $base, "--muted", "--scale=1.3333333333333333",
            "--concurrency=6", "--crf=15", "--image-format=jpeg", "--jpeg-quality=97", "--color-space=bt709", "--x264-preset=fast") + $options)
    }
    if (!(Test-Path -LiteralPath $base)) { throw "Missing video. Render without -MixOnly first." }
    Invoke-RenderStep "python" @("sound_design.py")
    $mix = "[0:a][1:a]amix=inputs=2:normalize=0,volume=3.6dB,afade=t=out:st=29.48:d=0.52"
    Invoke-RenderStep "ffmpeg" @("-v", "error", "-y", "-i", $Soundtrack, "-i", "$media/gestures.wav", "-filter_complex", $mix,
        "-c:a", "aac", "-ar", "48000", "-b:a", "320k", "-t", "30", "$media/finished.m4a")
    Invoke-RenderStep "ffmpeg" @("-v", "error", "-y", "-i", $base, "-i", "$media/finished.m4a", "-map", "0:v:0", "-map", "1:a:0",
        "-c", "copy", "-movflags", "+faststart", "-metadata", "title=AudioBridge", $output)
    Get-Item $output
} finally {
    Pop-Location
}
