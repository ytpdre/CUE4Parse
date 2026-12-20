$ErrorActionPreference = "Continue"
$ProgressPreference = "SilentlyContinue"

$w = "D:\game\demo\Windows"
$out = "D:\out"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$log = Join-Path $out "unrealgame.log"
$dumper = "D:\dumper"
$dll = Join-Path $dumper "Dumper-7.dll"
$injector = ".github/scripts/inject.py"

function Show-Procs {
    $r = Get-Process -Name MyProject, UnrealGame -ErrorAction SilentlyContinue
    if (-not $r) { Write-Host "  (no game process)"; return }
    foreach ($q in $r) { Write-Host ("  {0} pid={1} ws={2} exited={3}" -f $q.ProcessName, $q.Id, $q.WorkingSet64, $q.HasExited) }
}

Write-Host "=== 1. prepare junction ==="
$jp = Join-Path $w "Content\Paks"
New-Item -ItemType Directory -Force -Path (Join-Path $w "Content") | Out-Null
if (-not (Test-Path -LiteralPath $jp)) {
    cmd /c mklink /J "$jp" "$w\MyProject\Content\Paks" | Out-Null
}
Write-Host "junction: $(Test-Path -LiteralPath $jp)"
Write-Host "dll: $(Test-Path -LiteralPath $dll)"

Write-Host "=== 2. launch original launcher ==="
$launcher = Join-Path $w "MyProject.exe"
Write-Host "launcher: $launcher $(Test-Path -LiteralPath $launcher)"
$p = Start-Process -FilePath $launcher -WorkingDirectory $w -PassThru
Write-Host "launcher pid=$($p.Id)"

$ugPid = 0
for ($i = 0; $i -lt 24; $i++) {
    Start-Sleep -Seconds 5
    $ug = Get-Process -Name UnrealGame -ErrorAction SilentlyContinue
    if ($ug) {
        $ugPid = ($ug | Select-Object -First 1).Id
        Write-Host "UnrealGame appeared at $((($i + 1) * 5))s pid=$ugPid"
        break
    }
    if (($i % 4) -eq 0) { Write-Host "waiting ${i}: $(Show-Procs)"; Show-Procs }
}
if ($ugPid -eq 0) {
    Write-Host "UnrealGame never appeared; state:"; Show-Procs
} else {
    Write-Host "=== 3. wait for engine init then inject ==="
    Start-Sleep -Seconds 30
    Show-Procs
    python $injector $dll "UnrealGame" --wait=120
    Write-Host "inject rc=$LASTEXITCODE"
    Start-Sleep -Seconds 15
    Write-Host "=== 4. module list ==="
    tasklist /m /fi "IMAGENAME eq UnrealGame.exe" | Select-String -Pattern "Dumper|UnrealGame|No tasks"
}

Write-Host "=== 5. poll dumper dir ==="
for ($i = 1; $i -le 10; $i++) {
    $alive = (Get-Process -Name UnrealGame -ErrorAction SilentlyContinue) -ne $null
    $la = (Get-Process -Id $p.Id -ErrorAction SilentlyContinue) -ne $null
    Write-Host "--- tick $i unrealgame=$alive launcher=$la"
    Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host
    $usm = Get-ChildItem -LiteralPath $dumper -Recurse -Filter *.usmap -ErrorAction SilentlyContinue
    if ($usm) { Write-Host "USMAP FOUND: $($usm.FullName)"; break }
    if (-not $alive -and -not $la) { Write-Host "both processes gone"; }
    Start-Sleep -Seconds 20
}

Write-Host "=== 6. logs ==="
if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 50 } else { Write-Host "(missing $log)" }
$saved = Join-Path $w "Saved\Logs"
if (Test-Path -LiteralPath $saved) {
    Write-Host "--- $saved ---"
    Get-ChildItem -LiteralPath $saved | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize | Out-String | Write-Host
    $latest = Get-ChildItem -LiteralPath $saved -Filter *.log | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($latest) { Write-Host "--- tail of $($latest.Name) ---"; Get-Content -LiteralPath $latest.FullName -Tail 40 }
} else { Write-Host "(no Saved\Logs)" }

Write-Host "=== 7. stop ==="
Get-Process -Name UnrealGame, MyProject -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 10
Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host
