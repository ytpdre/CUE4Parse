$ErrorActionPreference = "Continue"
$ProgressPreference = "SilentlyContinue"

$w = "D:\game\demo\Windows"
$out = "D:\out"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$log = Join-Path $out "unrealgame.log"
$dumper = "D:\dumper"
$dll = Join-Path $dumper "Dumper-7.dll"
$injector = ".github/scripts/inject.py"
$exe = Join-Path $w "Engine\Binaries\Win64\UnrealGame.exe"
$cwd = Split-Path $exe

Write-Host "=== 1. junction Content\Paks ==="
$jp = Join-Path $w "Content\Paks"
New-Item -ItemType Directory -Force -Path (Join-Path $w "Content") | Out-Null
if (-not (Test-Path -LiteralPath $jp)) {
    cmd /c mklink /J "$jp" "$w\MyProject\Content\Paks" | Out-Null
}
Write-Host "junction ready: $(Test-Path -LiteralPath $jp)"
Write-Host "exe: $exe exists=$(Test-Path -LiteralPath $exe)"
Write-Host "dll: $dll exists=$(Test-Path -LiteralPath $dll)"

Write-Host "=== 2. launch engine ==="
$notice = Join-Path $out "ug_out.txt"
$nerr = Join-Path $out "ug_err.txt"
$launchArgs = "-abslog=$log -nosplash -nosafemode -nullrhi -nosound -unattended -windowed -ResX=1280 -ResY=720"
$p = Start-Process -FilePath $exe -ArgumentList $launchArgs -WorkingDirectory $cwd -PassThru -RedirectStandardOutput $notice -RedirectStandardError $nerr
Write-Host "launched pid=$($p.Id)"
Start-Sleep -Seconds 40

Write-Host "=== 3. state at 40s ==="
$q = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
if ($q) { Write-Host ("alive pid={0} ws={1}" -f $q.Id, $q.WorkingSet64) } else { Write-Host "process gone" }
if (Test-Path -LiteralPath $log) {
    Write-Host ("log size: " + (Get-Item -LiteralPath $log).Length)
    Get-Content -LiteralPath $log -Tail 30
} else {
    Write-Host "no abslog yet"
}

Write-Host "=== 4. inject ==="
python $injector $dll "UnrealGame" --wait=40
Write-Host "inject rc=$LASTEXITCODE"
Start-Sleep -Seconds 15

Write-Host "=== 5. modules loaded in UnrealGame ==="
tasklist /m /fi "IMAGENAME eq UnrealGame.exe" | Select-String -Pattern "Dumper|UnrealGame|No tasks"

Write-Host "=== 6. poll dumper dir ==="
for ($i = 1; $i -le 9; $i++) {
    $alive = (Get-Process -Id $p.Id -ErrorAction SilentlyContinue) -ne $null
    Write-Host "--- tick $i alive=$alive"
    Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host
    $usm = Get-ChildItem -LiteralPath $dumper -Recurse -Filter *.usmap -ErrorAction SilentlyContinue
    if ($usm) { Write-Host "USMAP FOUND: $($usm.FullName)"; break }
    Start-Sleep -Seconds 20
}

Write-Host "=== 7. final engine log ==="
if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 60 } else { Write-Host "(missing $log)" }
if (Test-Path -LiteralPath $nerr) { Write-Host "-- stderr --"; Get-Content -LiteralPath $nerr -Tail 20 }

Write-Host "=== 8. stop ==="
Get-Process -Name UnrealGame -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 10
Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host
