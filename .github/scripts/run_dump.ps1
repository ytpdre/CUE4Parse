$ErrorActionPreference = "Continue"
$ProgressPreference = "SilentlyContinue"

$w = "D:\game\demo\Windows"
$out = "D:\out"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$dumper = "D:\dumper"
$dll = Join-Path $dumper "Dumper-7.dll"
$injector = ".github/scripts/inject.py"
$exe = Join-Path $w "Engine\Binaries\Win64\UnrealGame.exe"
$cwd = Split-Path $exe
$launcher = Join-Path $w "MyProject.exe"

$jp = Join-Path $w "Content\Paks"
New-Item -ItemType Directory -Force -Path (Join-Path $w "Content") | Out-Null
if (-not (Test-Path -LiteralPath $jp)) { cmd /c mklink /J "$jp" "$w\MyProject\Content\Paks" | Out-Null }
Write-Host "junction: $(Test-Path -LiteralPath $jp)"

$src = @"
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public class WL {
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    public static List<string> List(uint target) {
        var res = new List<string>();
        EnumWindows((h, l) => {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid == target) {
                var t = new StringBuilder(512); GetWindowTextW(h, t, 512);
                var c = new StringBuilder(256); GetClassNameW(h, c, 256);
                res.Add(c + "|" + t);
            }
            return true;
        }, IntPtr.Zero);
        return res;
    }
}
"@
Add-Type -TypeDefinition $src -ErrorAction Continue

function Probe {
    param([string]$label, [scriptblock]$starter, [int]$wait = 35)
    Write-Host "=== PROBE: $label ==="
    $before = (Get-Process -Name UnrealGame, MyProject -ErrorAction SilentlyContinue | Measure-Object).Count
    $p = & $starter
    Start-Sleep -Seconds $wait
    $procs = Get-Process -Name UnrealGame, MyProject -ErrorAction SilentlyContinue
    if (-not $procs) { Write-Host "  RESULT: no process"; return $null }
    foreach ($q in $procs) {
        $wins = [WL]::List([uint32]$q.Id) -join "; "
        Write-Host ("  {0} pid={1} cpu={2} ws={3} title='{4}' wins=[{5}]" -f $q.ProcessName, $q.Id, $q.CPU, $q.WorkingSet64, $q.MainWindowTitle, $wins)
    }
    $saved = Get-ChildItem -LiteralPath "$w\Saved\Logs" -ErrorAction SilentlyContinue
    Write-Host ("  savedLogs=" + (($saved | ForEach-Object { $_.Name + ":" + $_.Length }) -join ","))
    $alive = $procs | Where-Object { $_.WorkingSet64 -gt 50MB }
    if ($alive) { Write-Host "  RESULT: engine-like process present ($($alive[0].ProcessName) ws=$($alive[0].WorkingSet64))" }
    return $procs
}

Write-Host "########## PROBE 1: direct -windowed -log ##########"
$p1 = Start-Process -FilePath $exe -ArgumentList "-windowed -ResX=640 -ResY=480 -log -nosplash" -WorkingDirectory $cwd -PassThru
Probe "p1" { $p1 } | Out-Null
Get-Process -Name UnrealGame -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 5

Write-Host "########## PROBE 2: direct -nullrhi -log ##########"
$p2 = Start-Process -FilePath $exe -ArgumentList "-nullrhi -log -nosplash -nosound -unattended" -WorkingDirectory $cwd -PassThru
Probe "p2" { $p2 } | Out-Null
Get-Process -Name UnrealGame -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 5

Write-Host "########## PROBE 3: cmd start with -windowed ##########"
cmd /c start "" "$exe" -windowed -ResX=640 -ResY=480 -log
Start-Sleep -Seconds 35
$procs = Get-Process -Name UnrealGame -ErrorAction SilentlyContinue
if ($procs) { foreach ($q in $procs) { Write-Host ("  {0} pid={1} cpu={2} ws={3} title='{4}'" -f $q.ProcessName, $q.Id, $q.CPU, $q.WorkingSet64, $q.MainWindowTitle) } } else { Write-Host "  RESULT: no process" }
$saved = Get-ChildItem -LiteralPath "$w\Saved\Logs" -ErrorAction SilentlyContinue
Write-Host ("  savedLogs=" + (($saved | ForEach-Object { $_.Name + ":" + $_.Length }) -join ","))
Get-Process -Name UnrealGame -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 5

Write-Host "########## PROBE 4: standard packaged layout via launcher ##########"
$dst = "$w\MyProject\Binaries\Win64"
New-Item -ItemType Directory -Force -Path $dst | Out-Null
Copy-Item $exe "$dst\MyProject.exe" -Force
Get-ChildItem "$w\Engine\Binaries\Win64" -Filter *.dll -ErrorAction SilentlyContinue | Copy-Item -Destination $dst -Force
Copy-Item $exe "$dst\UnrealGame.exe" -Force
Write-Host "  staged: $((Get-ChildItem $dst | ForEach-Object { $_.Name }) -join ',')"
$p4 = Start-Process -FilePath $launcher -WorkingDirectory $w -PassThru
Start-Sleep -Seconds 45
$procs = Get-Process -Name UnrealGame, MyProject -ErrorAction SilentlyContinue
foreach ($q in $procs) { Write-Host ("  {0} pid={1} cpu={2} ws={3} title='{4}'" -f $q.ProcessName, $q.Id, $q.CPU, $q.WorkingSet64, $q.MainWindowTitle) }
$saved = Get-ChildItem -LiteralPath "$w\Saved\Logs" -ErrorAction SilentlyContinue
Write-Host ("  savedLogs=" + (($saved | ForEach-Object { $_.Name + ":" + $_.Length + ":" + $_.LastWriteTime }) -join ","))

Write-Host "########## INJECT into best candidate ##########"
$best = $procs | Where-Object { $_.ProcessName -eq "UnrealGame" } | Sort-Object WorkingSet64 -Descending | Select-Object -First 1
if (-not $best) { $best = $procs | Sort-Object WorkingSet64 -Descending | Select-Object -First 1 }
if ($best) {
    Write-Host "  target: $($best.ProcessName) pid=$($best.Id) ws=$($best.WorkingSet64)"
    python $injector $dll $best.ProcessName --wait=20
    Write-Host "  inject rc=$LASTEXITCODE"
    for ($i = 1; $i -le 8; $i++) {
        Start-Sleep -Seconds 20
        $q = Get-Process -Id $best.Id -ErrorAction SilentlyContinue
        Write-Host "  t=$($i*20)s alive=$($q -ne $null) cpu=$(if($q){$q.CPU}else{'-'}) ws=$(if($q){$q.WorkingSet64}else{'-'})"
        Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.Extension -ne ".pdb" } | ForEach-Object { Write-Host ("    file " + $_.FullName + " " + $_.Length) }
        $usm = Get-ChildItem -LiteralPath $dumper -Recurse -Filter *.usmap -ErrorAction SilentlyContinue
        if ($usm) { Write-Host "  USMAP FOUND"; break }
    }
} else { Write-Host "  no candidate" }

Write-Host "########## final ##########"
Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host
$latest = Get-ChildItem -LiteralPath "$w\Saved\Logs" -Filter *.log -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if ($latest) { Write-Host "--- $($latest.Name) ---"; Get-Content -LiteralPath $latest.FullName -Tail 40 }
Get-Process -Name UnrealGame, MyProject -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
