$ErrorActionPreference = "Continue"
$ProgressPreference = "SilentlyContinue"

$w = "D:\game\demo\Windows"
$out = "D:\out"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$dumper = "D:\dumper"
$dll = Join-Path $dumper "Dumper-7.dll"
$injector = ".github/scripts/inject.py"
$launcher = Join-Path $w "MyProject.exe"

Write-Host "=== 1. prerequisites ==="
$pre = Join-Path $w "Engine\Extras\Redist\en-us\UEPrereqSetup_x64.exe"
$pr = Start-Process -FilePath $pre -ArgumentList "/quiet /norestart" -Wait -PassThru
Write-Host "prereq exit=$($pr.ExitCode)"

Write-Host "=== 2. junction ==="
$jp = Join-Path $w "Content\Paks"
New-Item -ItemType Directory -Force -Path (Join-Path $w "Content") | Out-Null
if (-not (Test-Path -LiteralPath $jp)) { cmd /c mklink /J "$jp" "$w\MyProject\Content\Paks" | Out-Null }
Write-Host "junction: $(Test-Path -LiteralPath $jp)"

function State([string]$tag) {
    $procs = Get-Process -Name UnrealGame, MyProject -ErrorAction SilentlyContinue
    if (-not $procs) { Write-Host "  [$tag] no game process"; return }
    foreach ($q in $procs) { Write-Host ("  [{0}] {1} pid={2} cpu={3:F2} ws={4} title='{5}'" -f $tag, $q.ProcessName, $q.Id, $q.CPU, $q.WorkingSet64, $q.MainWindowTitle) }
}
function Logs([string]$tag) {
    foreach ($d in @("$w\Saved\Logs", "$w\MyProject\Saved\Logs", "D:\game\demo\Windows\Engine\Saved\Logs")) {
        $f = Get-ChildItem -LiteralPath $d -Filter *.log -ErrorAction SilentlyContinue
        if ($f) { foreach ($x in $f) { Write-Host ("  [{0}] log {1} {2} {3}" -f $tag, $x.FullName, $x.Length, $x.LastWriteTime) } }
    }
}

Write-Host "=== 3. launch via bootstrap launcher, no injection ==="
$p = Start-Process -FilePath $launcher -WorkingDirectory $w -PassThru
Write-Host "launcher pid=$($p.Id)"
for ($i = 1; $i -le 6; $i++) { Start-Sleep -Seconds 15; State "boot t=$($i*15)s"; Logs "boot t=$($i*15)s" }

Write-Host "=== 4. inject ==="
$targets = Get-Process -Name UnrealGame -ErrorAction SilentlyContinue
if (-not $targets) { Write-Host "  no UnrealGame, abort injection" } else {
    foreach ($t in $targets) { Write-Host "  pre-inject: pid=$($t.Id) cpu=$($t.CPU) ws=$($t.WorkingSet64)" }
    python $injector $dll "UnrealGame" --wait=15
    Write-Host "  inject rc=$LASTEXITCODE"
}

Write-Host "=== 5. observe ==="
for ($i = 1; $i -le 10; $i++) {
    Start-Sleep -Seconds 15
    State "post t=$($i*15)s"
    Logs "post t=$($i*15)s"
    Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.Extension -ne ".pdb" } | ForEach-Object { Write-Host ("    dumper " + $_.FullName + " " + $_.Length) }
    if (Get-ChildItem -LiteralPath $dumper -Recurse -Filter *.usmap -ErrorAction SilentlyContinue) { Write-Host "  USMAP FOUND"; break }
    if (($i % 3) -eq 0 -and -not (Get-Process -Name UnrealGame -ErrorAction SilentlyContinue)) { Write-Host "  engine gone, stop observing"; break }
}

Write-Host "=== 6. crash events ==="
Get-WinEvent -LogName Application -MaxEvents 40 -ErrorAction SilentlyContinue |
    Where-Object { $_.Message -match "UnrealGame|Dumper" } |
    Select-Object -First 4 TimeCreated, Id, ProviderName, Message | Format-List | Out-String | Write-Host

Write-Host "=== 7. engine log tail ==="
foreach ($d in @("$w\Saved\Logs", "$w\MyProject\Saved\Logs")) {
    $latest = Get-ChildItem -LiteralPath $d -Filter *.log -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($latest) { Write-Host "--- $($latest.FullName) ---"; Get-Content -LiteralPath $latest.FullName -Tail 45 }
}

Write-Host "=== 8. final dumper dir ==="
Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host
Get-Process -Name UnrealGame, MyProject -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
