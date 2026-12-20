$ErrorActionPreference = "Continue"
$ProgressPreference = "SilentlyContinue"

$w = "D:\game\demo\Windows"
$out = "D:\out"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$log = Join-Path $out "unrealgame.log"
$dumper = "D:\dumper"
$dll = Join-Path $dumper "Dumper-7.dll"
$injector = ".github/scripts/inject.py"

Write-Host "=== A. all executables in demo ==="
Get-ChildItem -LiteralPath $w -Recurse -Include *.exe, *.dll -ErrorAction SilentlyContinue |
    Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host

Write-Host "=== B. project dir tree ==="
Get-ChildItem -LiteralPath "$w\MyProject" -Recurse -Depth 2 -ErrorAction SilentlyContinue |
    Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host

Write-Host "=== C. junction ==="
$jp = Join-Path $w "Content\Paks"
New-Item -ItemType Directory -Force -Path (Join-Path $w "Content") | Out-Null
if (-not (Test-Path -LiteralPath $jp)) { cmd /c mklink /J "$jp" "$w\MyProject\Content\Paks" | Out-Null }
Write-Host "junction: $(Test-Path -LiteralPath $jp)"
Get-ChildItem -LiteralPath $jp -ErrorAction SilentlyContinue | Select-Object Name, Length | Format-Table -AutoSize | Out-String | Write-Host

Write-Host "=== D. run engine directly and capture exit code ==="
$exe = Join-Path $w "Engine\Binaries\Win64\UnrealGame.exe"
$cwd = Split-Path $exe
$a = "-abslog=$log -nosplash -nosafemode -nullrhi -nosound -unattended -windowed -ResX=1280 -ResY=720"
$p = Start-Process -FilePath $exe -ArgumentList $a -WorkingDirectory $cwd -PassThru
Write-Host "pid=$($p.Id)"
$exited = $p.WaitForExit(90000)
Write-Host "exitedWithin90s=$exited"
if ($exited) { Write-Host ("ExitCode=" + $p.ExitCode + " (0x" + $p.ExitCode.ToString("X8") + ")") }
Write-Host "abslog exists=$(Test-Path -LiteralPath $log)"

Write-Host "=== E. application event log for crashes ==="
Get-WinEvent -LogName Application -MaxEvents 60 -ErrorAction SilentlyContinue |
    Where-Object { $_.Message -match "UnrealGame|MyProject|Dumper" } |
    Select-Object -First 6 TimeCreated, Id, LevelDisplayName, ProviderName, Message |
    Format-List | Out-String | Write-Host

Write-Host "=== F. relaunch and try injection window ==="
$p2 = Start-Process -FilePath $exe -ArgumentList $a -WorkingDirectory $cwd -PassThru
Write-Host "pid2=$($p2.Id)"
for ($i = 1; $i -le 8; $i++) {
    Start-Sleep -Seconds 4
    $alive = (Get-Process -Id $p2.Id -ErrorAction SilentlyContinue) -ne $null
    Write-Host "  t=$((($i) * 4))s alive=$alive"
    if (-not $alive) { break }
    if ($i -eq 4) {
        python $injector $dll "UnrealGame" --wait=10
        Write-Host "  inject rc=$LASTEXITCODE"
        tasklist /m /fi "IMAGENAME eq UnrealGame.exe" | Select-String -Pattern "Dumper|No tasks"
    }
}
if (-not (Get-Process -Id $p2.Id -ErrorAction SilentlyContinue)) {
    Write-Host ("pid2 exit code=" + $p2.ExitCode)
}

Write-Host "=== G. dumper dir ==="
Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host

Write-Host "=== H. engine log tail ==="
if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 60 } else { Write-Host "(missing $log)" }
$saved = Join-Path $w "Saved\Logs"
if (Test-Path -LiteralPath $saved) { Get-ChildItem -LiteralPath $saved | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize | Out-String | Write-Host }

Get-Process -Name UnrealGame, MyProject -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
