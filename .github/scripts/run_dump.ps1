$ErrorActionPreference = "Continue"
$ProgressPreference = "SilentlyContinue"

$w = "D:\game\demo\Windows"
$exe = Join-Path $w "Engine\Binaries\Win64\UnrealGame.exe"
$cwd = Split-Path $exe
$saved = "$w\MyProject\Saved\Logs"

Write-Host "=== 1. scan engine binary for switch names ==="
$fs = [System.IO.File]::OpenRead($exe)
$buf = New-Object byte[] (8MB)
$sb = New-Object System.Text.StringBuilder
$pattern = "[A-Za-z][A-Za-z0-9_\-\\.]{3,40}"
$found = New-Object System.Collections.Generic.HashSet[string]
$total = 0
while (($read = $fs.Read($buf, 0, $buf.Length)) -gt 0) {
    $total += $read
    $s = [System.Text.Encoding]::ASCII.GetString($buf, 0, $read)
    foreach ($m in [regex]::Matches($s, $pattern)) {
        $val = $m.Value
        if ($val -match "warp|WARP|allowsoft|SoftRend|software|adapter|Adapter|featurelevel|FeatureLevel|d3d11|D3D11|Renderer|RHI|Null") {
            if ($val.Length -le 40) { [void]$found.Add($val) }
        }
    }
}
$fs.Close()
Write-Host "scanned=$total bytes, hits=$($found.Count)"
$found | Where-Object { $_.Length -le 32 } | Sort-Object | Select-Object -First 90 | ForEach-Object { Write-Host "  $_" }

Write-Host "=== 2. run with -warp and dump full log ==="
Remove-Item -LiteralPath "$saved\MyProject.log" -Force -ErrorAction SilentlyContinue
$p = Start-Process -FilePath $exe -ArgumentList "-warp -windowed -ResX=640 -ResY=480 -nosound -unattended -nosplash -log" -WorkingDirectory $cwd -PassThru
Write-Host "pid=$($p.Id)"
Start-Sleep -Seconds 40
$q = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
Write-Host "alive=$($q -ne $null) ws=$(if($q){$q.WorkingSet64}else{'-'}) title=$(if($q){$q.MainWindowTitle}else{'-'})"
$lg = Join-Path $saved "MyProject.log"
if (Test-Path -LiteralPath $lg) {
    Write-Host "logsize=$((Get-Item $lg).Length)"
    Get-Content -LiteralPath $lg -Tail 45 | ForEach-Object { Write-Host "  $_" }
} else { Write-Host "no log" }
Get-Process -Name UnrealGame -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

Write-Host "=== 3. check available display adapters ==="
Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue | Select-Object Name, DriverVersion, AdapterRAM, VideoProcessor | Format-List | Out-String | Write-Host
