param(
    [Parameter(Mandatory = $false)]
    [string]$Scenario = "LIVE",
    [Parameter(Mandatory = $false)]
    [int]$DurationSeconds = 15,
    [Parameter(Mandatory = $false)]
    [int]$SampleIntervalSeconds = 1,
    [Parameter(Mandatory = $false)]
    [string]$ProcessName = "WiredScreen.App"
)

$ErrorActionPreference = "SilentlyContinue"
$outDir = Join-Path $env:LOCALAPPDATA "WiredScreen\diagnostics\benchmarks"
New-Item -ItemType Directory -Path $outDir -Force | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$csvPath = Join-Path $outDir "bench-${Scenario}-${stamp}.csv"
$jsonPath = Join-Path $outDir "bench-${Scenario}-${stamp}.json"

$proc = Get-Process -Name $ProcessName | Select-Object -First 1
$cpuCount = [Environment]::ProcessorCount
$samples = @()

$prevCpu = if ($null -ne $proc) { $proc.TotalProcessorTime.TotalSeconds } else { 0 }
$prevTime = Get-Date
Start-Sleep -Seconds $SampleIntervalSeconds

for ($i = 1; $i -le $DurationSeconds; $i++) {
    $now = Get-Date
    $dt = ($now - $prevTime).TotalSeconds
    if ($dt -le 0) { $dt = 1 }

    $sysCpu = [math]::Round((Get-Counter '\Processor(_Total)\% Processor Time').CounterSamples[0].CookedValue, 2)
    $appCpu = 0.0
    $wsMb = 0.0
    $privMb = 0.0
    $threads = 0
    $handles = 0
    $gpu3d = 0.0
    $gpuEncode = 0.0
    $gpuCopy = 0.0
    $gpuDecode = 0.0

    if ($null -ne $proc) {
        $proc.Refresh()
        $curCpu = $proc.TotalProcessorTime.TotalSeconds
        $appCpu = [math]::Round((($curCpu - $prevCpu) / $dt / $cpuCount) * 100.0, 2)
        if ($appCpu -lt 0) { $appCpu = 0.0 }
        $prevCpu = $curCpu
        $wsMb = [math]::Round($proc.WorkingSet64 / 1MB, 1)
        $privMb = [math]::Round($proc.PrivateMemorySize64 / 1MB, 1)
        $threads = $proc.Threads.Count
        $handles = $proc.HandleCount

        $pidTag = "*pid_$($proc.Id)*"
        $gpuCounters = (Get-Counter "\GPU Engine($pidTag)\Utilization Percentage").CounterSamples
        foreach ($gc in $gpuCounters) {
            if ($gc.InstanceName -match "engtype_3d") { $gpu3d += $gc.CookedValue }
            elseif ($gc.InstanceName -match "engtype_videoencode") { $gpuEncode += $gc.CookedValue }
            elseif ($gc.InstanceName -match "engtype_copy") { $gpuCopy += $gc.CookedValue }
            elseif ($gc.InstanceName -match "engtype_videodecode") { $gpuDecode += $gc.CookedValue }
        }
    }

    $prevTime = $now
    $row = [PSCustomObject]@{
        Timestamp    = $now.ToString("yyyy-MM-dd HH:mm:ss")
        Scenario     = $Scenario
        AppCpuPct    = $appCpu
        SysCpuPct    = $sysCpu
        WsMb         = $wsMb
        PrivateMb    = $privMb
        Threads      = $threads
        Handles      = $handles
        Gpu3dPct     = [math]::Round($gpu3d, 2)
        GpuEncodePct = [math]::Round($gpuEncode, 2)
        GpuCopyPct   = [math]::Round($gpuCopy, 2)
        GpuDecodePct = [math]::Round($gpuDecode, 2)
        AdbCount     = @(Get-Process -Name "adb").Count
    }
    $samples += $row
    if ($i -lt $DurationSeconds) { Start-Sleep -Seconds $SampleIntervalSeconds }
}

$samples | Export-Csv -Path $csvPath -NoTypeInformation -Encoding UTF8

function Get-Percentile([double[]]$values, [double]$p) {
    if ($values.Count -eq 0) { return 0 }
    $sorted = $values | Sort-Object
    $idx = [math]::Min($sorted.Count - 1, [math]::Max(0, [int][math]::Ceiling($sorted.Count * $p) - 1))
    return [math]::Round($sorted[$idx], 2)
}

$cpus = [double[]]($samples | ForEach-Object { $_.AppCpuPct })
$wss  = [double[]]($samples | ForEach-Object { $_.WsMb })
$priv = [double[]]($samples | ForEach-Object { $_.PrivateMb })
$enc  = [double[]]($samples | ForEach-Object { $_.GpuEncodePct })
$g3d  = [double[]]($samples | ForEach-Object { $_.Gpu3dPct })
$gcp  = [double[]]($samples | ForEach-Object { $_.GpuCopyPct })

$summary = [PSCustomObject]@{
    Scenario       = $Scenario
    Samples        = $samples.Count
    AppPid         = if ($null -ne $proc) { $proc.Id } else { 0 }
    CpuAvgPct      = [math]::Round(($cpus | Measure-Object -Average).Average, 2)
    CpuP95Pct      = Get-Percentile $cpus 0.95
    CpuPeakPct     = [math]::Round(($cpus | Measure-Object -Maximum).Maximum, 2)
    SysCpuAvgPct   = [math]::Round((($samples | ForEach-Object { $_.SysCpuPct }) | Measure-Object -Average).Average, 2)
    WsAvgMb        = [math]::Round(($wss | Measure-Object -Average).Average, 1)
    WsPeakMb       = [math]::Round(($wss | Measure-Object -Maximum).Maximum, 1)
    PrivateAvgMb   = [math]::Round(($priv | Measure-Object -Average).Average, 1)
    Gpu3dAvgPct    = [math]::Round(($g3d | Measure-Object -Average).Average, 2)
    GpuEncodeAvgPct= [math]::Round(($enc | Measure-Object -Average).Average, 2)
    GpuCopyAvgPct  = [math]::Round(($gcp | Measure-Object -Average).Average, 2)
    ThreadsAvg     = [math]::Round((($samples | ForEach-Object { $_.Threads }) | Measure-Object -Average).Average, 1)
    HandlesAvg     = [math]::Round((($samples | ForEach-Object { $_.Handles }) | Measure-Object -Average).Average, 1)
    AdbCountMax    = ($samples | ForEach-Object { $_.AdbCount } | Measure-Object -Maximum).Maximum
    CsvPath        = $csvPath
}

$summary | ConvertTo-Json -Depth 3 | Set-Content -Path $jsonPath -Encoding UTF8
Write-Host "=== BENCHMARK SUMMARY ($Scenario) ==="
$summary | Format-List
Write-Host "JSON saved: $jsonPath"
