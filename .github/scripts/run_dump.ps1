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

$src = @"
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public class WinX {
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr p, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    public static List<string> All(uint pid) {
        var res = new List<string>();
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p == pid) {
                var t = new StringBuilder(1024); GetWindowTextW(h, t, 1024);
                var c = new StringBuilder(256); GetClassNameW(h, c, 256);
                res.Add("TOP[" + c + "] " + t);
                EnumChildWindows(h, (ch, l2) => {
                    var ct = new StringBuilder(1024); GetWindowTextW(ch, ct, 1024);
                    var cc = new StringBuilder(256); GetClassNameW(ch, cc, 256);
                    if (ct.Length > 0) res.Add("   CHILD[" + cc + "] " + ct);
                    return true;
                }, IntPtr.Zero);
            }
            return true;
        }, IntPtr.Zero);
        return res;
    }
}
"@
Add-Type -TypeDefinition $src -ErrorAction Continue

Write-Host "=== 1. prerequisites ==="
$pre = Join-Path $w "Engine\Extras\Redist\en-us\UEPrereqSetup_x64.exe"
if (Test-Path -LiteralPath $pre) {
    $pr = Start-Process -FilePath $pre -ArgumentList "/quiet /norestart" -Wait -PassThru
    Write-Host "prereq exit=$($pr.ExitCode)"
} else { Write-Host "no prereq setup" }
Get-ChildItem "C:\Windows\System32\vcruntime140*.dll" -ErrorAction SilentlyContinue | Select-Object Name, Length | Format-Table -AutoSize | Out-String | Write-Host

Write-Host "=== 2. junction ==="
$jp = Join-Path $w "Content\Paks"
New-Item -ItemType Directory -Force -Path (Join-Path $w "Content") | Out-Null
if (-not (Test-Path -LiteralPath $jp)) { cmd /c mklink /J "$jp" "$w\MyProject\Content\Paks" | Out-Null }
Write-Host "junction: $(Test-Path -LiteralPath $jp)"

Write-Host "=== 3. staged layout + launcher, read error dialog ==="
$dst = "$w\MyProject\Binaries\Win64"
New-Item -ItemType Directory -Force -Path $dst | Out-Null
Copy-Item $exe "$dst\MyProject.exe" -Force
Get-ChildItem "$w\Engine\Binaries\Win64" -Filter *.dll -ErrorAction SilentlyContinue | Copy-Item -Destination $dst -Force
$p = Start-Process -FilePath $launcher -WorkingDirectory $w -PassThru
Write-Host "launcher pid=$($p.Id)"
for ($i = 1; $i -le 6; $i++) {
    Start-Sleep -Seconds 5
    $q = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
    if (-not $q) { Write-Host "  t=$($i*5)s launcher exited"; break }
    Write-Host "  t=$($i*5)s title='$($q.MainWindowTitle)'"
    $wins = [WinX]::All([uint32]$p.Id)
    if ($wins.Count -gt 0) { foreach ($ln in $wins) { Write-Host "    $ln" } }
    if ($wins -match "CHILD") { break }
}

Write-Host "=== 4. direct engine, read its windows too ==="
$p2 = Start-Process -FilePath $exe -ArgumentList "-windowed -ResX=640 -ResY=480 -log -nosplash" -WorkingDirectory $cwd -PassThru
Write-Host "engine pid=$($p2.Id)"
for ($i = 1; $i -le 5; $i++) {
    Start-Sleep -Seconds 6
    $q = Get-Process -Id $p2.Id -ErrorAction SilentlyContinue
    if (-not $q) { Write-Host "  t=$($i*6)s engine exited"; break }
    Write-Host "  t=$($i*6)s cpu=$($q.CPU) ws=$($q.WorkingSet64) title='$($q.MainWindowTitle)'"
    $wins = [WinX]::All([uint32]$p2.Id)
    foreach ($ln in $wins) { Write-Host "    $ln" }
}

Write-Host "=== 5. inject into engine ==="
$q = Get-Process -Id $p2.Id -ErrorAction SilentlyContinue
if ($q) {
    python $injector $dll "UnrealGame" --wait=15
    Write-Host "  inject rc=$LASTEXITCODE"
    for ($i = 1; $i -le 6; $i++) {
        Start-Sleep -Seconds 20
        $qq = Get-Process -Id $p2.Id -ErrorAction SilentlyContinue
        Write-Host "  t=$($i*20)s alive=$($qq -ne $null) cpu=$(if($qq){$qq.CPU}else{'-'}) ws=$(if($qq){$qq.WorkingSet64}else{'-'})"
        Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.Extension -ne ".pdb" } | ForEach-Object { Write-Host ("    " + $_.FullName + " " + $_.Length) }
        if (Get-ChildItem -LiteralPath $dumper -Recurse -Filter *.usmap -ErrorAction SilentlyContinue) { Write-Host "  USMAP FOUND"; break }
    }
}

Write-Host "=== 6. launcher strings (path hints) ==="
$bytes = [System.IO.File]::ReadAllBytes($launcher)
$u16 = [System.Text.Encoding]::Unicode.GetString($bytes)
$asc = [System.Text.Encoding]::ASCII.GetString($bytes)
$pat = "[A-Za-z0-9_\\.:/\\\\-]{5,}"
$hits1 = [regex]::Matches($u16, $pat) | ForEach-Object { $_.Value }
$hits2 = [regex]::Matches($asc, $pat) | ForEach-Object { $_.Value }
($hits1 + $hits2) | Where-Object { $_ -match "exe|dll|Engine|Binaries|Content|Paks|Saved|Epic|Steam|Error|Failed|Project" } | Select-Object -Unique | Select-Object -First 40 | ForEach-Object { Write-Host "  $_" }

Write-Host "=== 7. final ==="
Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host
Get-Process -Name UnrealGame, MyProject -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
