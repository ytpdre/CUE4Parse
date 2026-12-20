$ErrorActionPreference = "Continue"
$ProgressPreference = "SilentlyContinue"

$w = "D:\game\demo\Windows"
$out = "D:\out"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$dumper = "D:\dumper"
$dll = Join-Path $dumper "Dumper-7.dll"
$injector = ".github/scripts/inject.py"

Write-Host "=== 0. junction ==="
$jp = Join-Path $w "Content\Paks"
New-Item -ItemType Directory -Force -Path (Join-Path $w "Content") | Out-Null
if (-not (Test-Path -LiteralPath $jp)) { cmd /c mklink /J "$jp" "$w\MyProject\Content\Paks" | Out-Null }
Write-Host "junction: $(Test-Path -LiteralPath $jp)"

Write-Host "=== 1. add native windows helper ==="
$src = @"
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public class WinList {
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr SendMessageW(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
    public static List<string> List(uint target) {
        var res = new List<string>();
        EnumWindows((h, l) => {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid == target) {
                var t = new StringBuilder(512); GetWindowTextW(h, t, 512);
                var c = new StringBuilder(256); GetClassNameW(h, c, 256);
                res.Add(h.ToInt64() + "|" + c + "|" + (IsWindowVisible(h) ? "vis" : "hid") + "|" + t);
            }
            return true;
        }, IntPtr.Zero);
        return res;
    }
}
"@
Add-Type -TypeDefinition $src -ErrorAction Continue

Write-Host "=== 2. launch engine ==="
$exe = Join-Path $w "Engine\Binaries\Win64\UnrealGame.exe"
$cwd = Split-Path $exe
$a = "-nosplash -nosafemode -nullrhi -nosound -unattended -windowed -ResX=1280 -ResY=720"
$p = Start-Process -FilePath $exe -ArgumentList $a -WorkingDirectory $cwd -PassThru
Write-Host "pid=$($p.Id)"
Start-Sleep -Seconds 50

Write-Host "=== 3. state before inject ==="
$q = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
if ($q) { Write-Host ("alive cpu={0} ws={1} title='{2}'" -f $q.CPU, $q.WorkingSet64, $q.MainWindowTitle) } else { Write-Host "gone"; exit 0 }
Write-Host "--- windows ---"
[WinList]::List([uint32]$p.Id) | ForEach-Object { Write-Host "  $_" }
Write-Host "--- saved logs ---"
Get-ChildItem -LiteralPath "$w\Saved\Logs" -ErrorAction SilentlyContinue | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize | Out-String | Write-Host

Write-Host "=== 4. inject ==="
python $injector $dll "UnrealGame" --wait=20
Write-Host "inject rc=$LASTEXITCODE"

Write-Host "=== 5. long observation ==="
for ($i = 1; $i -le 12; $i++) {
    Start-Sleep -Seconds 25
    $q = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
    if ($q) { Write-Host "--- t=$($i*25)s alive cpu=$($q.CPU) ws=$($q.WorkingSet64)" } else { Write-Host "--- t=$($i*25)s process gone"; break }
    $wins = [WinList]::List([uint32]$p.Id)
    foreach ($ln in $wins) { Write-Host "    win $ln" }
    $mods = (tasklist /m /fi "PID eq $($p.Id)" | Out-String)
    if ($mods -match "Dumper") { Write-Host "    DUMPER MODULE LOADED" }
    $files = Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue
    foreach ($f in $files) { Write-Host ("    file " + $f.FullName + " " + $f.Length) }
    $usm = $files | Where-Object { $_.Extension -eq ".usmap" }
    if ($usm) { Write-Host "USMAP FOUND $($usm[0].FullName)"; break }
    # 尝试关闭可能阻塞的对话框
    foreach ($ln in $wins) {
        if ($ln -match "\|#32770\|") {
            $h = [IntPtr][int64]($ln.Split("|")[0])
            Write-Host "    closing dialog window"
            [void][WinList]::PostMessageW($h, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
        }
    }
}

Write-Host "=== 6. final files ==="
Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host
Get-ChildItem -LiteralPath "$w\Saved\Logs" -ErrorAction SilentlyContinue | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize | Out-String | Write-Host
$latest = Get-ChildItem -LiteralPath "$w\Saved\Logs" -Filter *.log -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if ($latest) { Write-Host "--- tail $($latest.Name) ---"; Get-Content -LiteralPath $latest.FullName -Tail 40 }

Get-Process -Name UnrealGame, MyProject -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
