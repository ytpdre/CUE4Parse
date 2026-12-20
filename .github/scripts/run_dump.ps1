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
$saved = "$w\MyProject\Saved\Logs"

Write-Host "=== 1. prerequisites ==="
$pre = Join-Path $w "Engine\Extras\Redist\en-us\UEPrereqSetup_x64.exe"
$pr = Start-Process -FilePath $pre -ArgumentList "/quiet /norestart" -Wait -PassThru
Write-Host "prereq exit=$($pr.ExitCode)"

Write-Host "=== 2. junction ==="
$jp = Join-Path $w "Content\Paks"
New-Item -ItemType Directory -Force -Path (Join-Path $w "Content") | Out-Null
if (-not (Test-Path -LiteralPath $jp)) { cmd /c mklink /J "$jp" "$w\MyProject\Content\Paks" | Out-Null }
Write-Host "junction: $(Test-Path -LiteralPath $jp) files=$((Get-ChildItem -LiteralPath $jp -ErrorAction SilentlyContinue | Measure-Object).Count)"

$variants = @(
    @{ name = "nullrhi"; args = "-nullrhi -nosound -unattended -nosplash -log" },
    @{ name = "warp";    args = "-warp -windowed -ResX=640 -ResY=480 -nosound -unattended -nosplash -log" },
    @{ name = "forcewarp"; args = "-ForceWarp -windowed -ResX=640 -ResY=480 -nosound -unattended -nosplash -log" }
)

$best = $null

foreach ($v in $variants) {
    Write-Host "########## variant: $($v.name) ##########"
    Remove-Item -LiteralPath "$saved\MyProject.log" -Force -ErrorAction SilentlyContinue
    $p = Start-Process -FilePath $exe -ArgumentList $v.args -WorkingDirectory $cwd -PassThru
    Write-Host "  pid=$($p.Id)"
    Start-Sleep -Seconds 45
    $q = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
    if (-not $q) { Write-Host "  exited within 45s"; continue }
    Write-Host ("  alive cpu={0:F2} ws={1} title='{2}'" -f $q.CPU, $q.WorkingSet64, $q.MainWindowTitle)
    $lg = Join-Path $saved "MyProject.log"
    if (Test-Path -LiteralPath $lg) {
        $txt = Get-Content -LiteralPath $lg -Raw
        $fail = ($txt -match "Failed to choose a D3D11 Adapter") -or ($txt -match "Fatal error")
        $rhi = ($txt -match "LogNullRHI|NullRHI|LogRHI: Null")
        $paks = ($txt -match "LogPakFile.*Mounted|LogIoStore.*Mounted|Mounted.*paks")
        Write-Host "  log size=$((Get-Item $lg).Length) d3d11fail=$fail nullrhi=$rhi paksMounted=$paks"
        Write-Host "  --- log tail ---"
        Get-Content -LiteralPath $lg -Tail 12 | ForEach-Object { Write-Host "    $_" }
        if (-not $fail) { $best = @{name=$v.name; pid=$p.Id; ws=$q.WorkingSet64}; Write-Host "  CANDIDATE OK"; }
    } else { Write-Host "  no log file" }
    if ($best -and $best.name -ne $v.name) { break }
    if (-not $best) { Get-Process -Id $p.Id -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 5 }
}

if (-not $best) {
    Write-Host "=== no viable launch variant ==="
    Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host
    exit 0
}

Write-Host "=== 3. inject into variant $($best.name) pid=$($best.pid) ws=$($best.ws) ==="
python $injector $dll "UnrealGame" --wait=15
Write-Host "  inject rc=$LASTEXITCODE"

Write-Host "=== 4. observe ==="
for ($i = 1; $i -le 12; $i++) {
    Start-Sleep -Seconds 15
    $q = Get-Process -Id $best.pid -ErrorAction SilentlyContinue
    Write-Host "  t=$($i*15)s alive=$($q -ne $null) cpu=$(if($q){[math]::Round($q.CPU,2)}else{'-'}) ws=$(if($q){$q.WorkingSet64}else{'-'})"
    Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.Extension -ne ".pdb" } | ForEach-Object { Write-Host ("    dumper " + $_.FullName + " " + $_.Length) }
    if (Get-ChildItem -LiteralPath $dumper -Recurse -Filter *.usmap -ErrorAction SilentlyContinue) { Write-Host "  USMAP FOUND"; break }
    if (-not $q) { Write-Host "  engine exited"; break }
}

Write-Host "=== 5. final ==="
Get-ChildItem -LiteralPath $dumper -Recurse -ErrorAction SilentlyContinue | Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host
$lg = Join-Path $saved "MyProject.log"
if (Test-Path -LiteralPath $lg) { Write-Host "--- log tail ---"; Get-Content -LiteralPath $lg -Tail 30 }
Get-Process -Name UnrealGame, MyProject -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
