param([Parameter(Mandatory)][ValidatePattern('^emulator-[0-9]+$')][string]$Serial)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (Get-Process AudioBridge -ErrorAction SilentlyContinue) { throw 'Please exit AudioBridge first.' }
    if ((adb -s $Serial shell getprop ro.kernel.qemu) -ne '1') { throw 'Expected Android emulator.' }
    dotnet build windows/Checks
    if ($LASTEXITCODE) { throw 'Checks build failed.' }
    foreach ($apk in 'debug/app-debug.apk','androidTest/debug/app-debug-androidTest.apk') {
        adb -s $Serial install -r "android/app/build/outputs/apk/$apk"
        if ($LASTEXITCODE) { throw 'Install failed.' }
    }
    $dir = New-Item -ItemType Directory -Force artifacts
    $path = Join-Path $dir.FullName "test-$([Guid]::NewGuid()).txt"
    $exe = (Get-Item windows/Checks/bin/Debug/*/Checks.exe).FullName
    $hostProcess = Start-Process -FilePath $exe -ArgumentList "emulator `"$path`"" -WindowStyle Hidden -PassThru -RedirectStandardOutput artifacts/loop.log -RedirectStandardError artifacts/loop.err
    try {
        for ($i=0; $i -lt 50 -and !(Test-Path $path); $i++) { Start-Sleep -Milliseconds 100 }
        $pair = Get-Content -LiteralPath $path -Raw
        $result = adb -s $Serial shell "am instrument -w -e pair '$pair' dev.audiobridge.test/androidx.test.runner.AndroidJUnitRunner"
        $result
        if ($result -notcontains 'OK (1 test)') { throw 'Android test failed.' }
        if (!$hostProcess.WaitForExit(10000) -or $hostProcess.ExitCode) { throw 'Check artifacts/loop.log and loop.err.' }
        Get-Content artifacts/loop.log | Select-String 'non-silent|PASS'
    } finally {
        if (Test-Path $path) { Remove-Item -LiteralPath $path }
        if (!$hostProcess.HasExited) { $hostProcess.Kill() }
    }
} finally { Pop-Location }
