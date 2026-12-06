<#
.SYNOPSIS
Collects health and metrics evidence from a running MarketData Worker.

.DESCRIPTION
The Worker must already be running. This script does not start, stop, or
reconfigure it. It polls /health and /metrics, stores raw metric snapshots,
appends JSONL samples, and writes a Markdown summary when it finishes.

Exit codes: 0 PASS, 2 WARN, 1 FAIL.

.EXAMPLE
.\collect-marketdata-evidence.ps1 -DurationMinutes 150 -IntervalSeconds 30 `
  -OutputDirectory C:\MarketData\validation\20261207\evidence\morning
#>
param(
    [Parameter(Mandatory = $false)]
    [string]$BaseUrl = "http://127.0.0.1:5080",

    [Parameter(Mandatory = $false)]
    [int]$DurationMinutes = 120,

    [Parameter(Mandatory = $false)]
    [int]$DurationSeconds = 0,

    [Parameter(Mandatory = $false)]
    [int]$IntervalSeconds = 30,

    [Parameter(Mandatory = $false)]
    [string]$OutputDirectory = ""
)

$ErrorActionPreference = "Stop"
$base = $BaseUrl.TrimEnd("/")
if ($DurationMinutes -le 0) {
    throw "DurationMinutes must be positive."
}
if ($IntervalSeconds -le 0) {
    throw "IntervalSeconds must be positive."
}

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $PSScriptRoot (
        "..\..\docs\observability\validation\evidence-" +
        (Get-Date -Format "yyyyMMdd-HHmmss"))
}
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
$metricsDirectory = Join-Path $OutputDirectory "metrics"
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $metricsDirectory -Force | Out-Null

$samplesPath = Join-Path $OutputDirectory "samples.jsonl"
$summaryPath = Join-Path $OutputDirectory "summary.md"
$samples = New-Object System.Collections.Generic.List[object]
$startedAt = Get-Date
$duration = if ($DurationSeconds -gt 0) {
    [TimeSpan]::FromSeconds($DurationSeconds)
}
else {
    [TimeSpan]::FromMinutes($DurationMinutes)
}
$deadline = $startedAt.Add($duration)

$metricNames = @(
    "marketdata_ticks_received_total",
    "marketdata_ticks_rejected_total",
    "marketdata_events_received_total",
    "marketdata_reconnects_total",
    "marketdata_raw_written_total",
    "marketdata_raw_dropped_total",
    "marketdata_bars_written_total",
    "marketdata_bars_dropped_total",
    "marketdata_raw_queue_depth",
    "marketdata_bars_queue_depth",
    "marketdata_last_tick_age",
    "marketdata_worker_healthy",
    "marketdata_in_session",
    "marketdata_shards_connected",
    "marketdata_push_connections",
    "marketdata_push_batches_total",
    "marketdata_push_ticks_total",
    "marketdata_push_dropped_total"
)

function Get-MetricValue {
    param(
        [string]$MetricsText,
        [string]$Name
    )

    if ([string]::IsNullOrWhiteSpace($MetricsText)) {
        return $null
    }

    $pattern = "^" + [regex]::Escape($Name) +
        "(?:\{[^}]*\})?\s+([0-9.eE+-]+)"
    $sum = 0.0
    $found = $false
    foreach ($line in ($MetricsText -split "`n")) {
        $match = [regex]::Match($line, $pattern)
        if ($match.Success) {
            $sum += [double]$match.Groups[1].Value
            $found = $true
        }
    }

    if ($found) {
        return $sum
    }

    return $null
}

function Write-Summary {
    $first = if ($samples.Count -gt 0) { $samples[0] } else { $null }
    $last = if ($samples.Count -gt 0) { $samples[$samples.Count - 1] } else { $null }
    $healthy = @($samples | Where-Object { $_.HealthCode -eq 200 }).Count
    $uptime = if ($samples.Count -gt 0) {
        [Math]::Round(100.0 * $healthy / $samples.Count, 1)
    }
    else {
        0
    }

    function Get-Delta {
        param($Name)
        if ($null -eq $first -or $null -eq $last) {
            return $null
        }
        $a = $first.$Name
        $b = $last.$Name
        if ($null -eq $a -or $null -eq $b) {
            return $null
        }
        return $b - $a
    }

    $ticksDelta = Get-Delta "Ticks"
    $rejectedDelta = Get-Delta "Rejected"
    $reconnectsDelta = Get-Delta "Reconnects"
    $rawDroppedDelta = Get-Delta "RawDropped"
    $barsDroppedDelta = Get-Delta "BarsDropped"
    $pushDroppedDelta = Get-Delta "PushDropped"

    $result = "PASS"
    if ($samples.Count -eq 0 -or $healthy -eq 0) {
        $result = "FAIL"
    }
    elseif ($null -eq $ticksDelta -or $ticksDelta -le 0) {
        $result = "WARN_NO_TICKS"
    }
    elseif (($null -ne $reconnectsDelta -and $reconnectsDelta -gt 0) -or
            ($null -ne $rejectedDelta -and $rejectedDelta -gt 0) -or
            ($null -ne $rawDroppedDelta -and $rawDroppedDelta -gt 0) -or
            ($null -ne $barsDroppedDelta -and $barsDroppedDelta -gt 0) -or
            ($null -ne $pushDroppedDelta -and $pushDroppedDelta -gt 0)) {
        $result = "WARN"
    }

    $rows = New-Object System.Collections.Generic.List[string]
    foreach ($name in @(
        "Ticks",
        "Rejected",
        "Reconnects",
        "RawDropped",
        "BarsDropped",
        "PushBatches",
        "PushDropped"
    )) {
        $a = if ($null -eq $first) { "" } else { $first.$name }
        $b = if ($null -eq $last) { "" } else { $last.$name }
        $delta = Get-Delta $name
        $rows.Add("| $name | $a | $b | $delta |")
    }

    $summary = @"
# MarketData Evidence Summary

- Base URL: $base
- Started: $($startedAt.ToString("yyyy-MM-dd HH:mm:ss zzz"))
- Finished: $((Get-Date).ToString("yyyy-MM-dd HH:mm:ss zzz"))
- Samples: $($samples.Count)
- Healthy samples: $healthy
- Health uptime: $uptime%
- Result: $result

## Metrics

| Metric | First | Last | Delta |
| --- | ---: | ---: | ---: |
$($rows -join "`n")

## Notes

- PASS requires healthy samples, increasing ticks, and no rejected/dropped deltas.
- WARN_NO_TICKS is expected outside trading sessions or before the first tick.
- Raw metric snapshots are under the metrics/ directory.
- JSONL samples are in samples.jsonl.
"@

    Set-Content -Path $summaryPath -Value $summary -Encoding UTF8
    Write-Host "Evidence summary: $summaryPath"
    Write-Host "Result: $result"
}

try {
    Write-Host "Collecting evidence from $base for $($duration.TotalMinutes) minute(s)..."
    while ((Get-Date) -lt $deadline) {
        $timestamp = Get-Date
        $healthStatus = "unreachable"
        $healthCode = 0
        try {
            $healthResponse = Invoke-WebRequest `
                -Uri "$base/health" `
                -UseBasicParsing `
                -TimeoutSec 3
            $healthCode = [int]$healthResponse.StatusCode
            try {
                $healthStatus = ($healthResponse.Content | ConvertFrom-Json).status
            }
            catch {
                $healthStatus = "invalid-json"
            }
        }
        catch {
            if ($null -ne $_.Exception.Response) {
                $healthCode = [int]$_.Exception.Response.StatusCode
            }
            if ($healthCode -eq 503) {
                $healthStatus = "unhealthy-503"
            }
        }

        $metricsText = ""
        try {
            $metricsText = (Invoke-WebRequest `
                -Uri "$base/metrics" `
                -UseBasicParsing `
                -TimeoutSec 3).Content
        }
        catch {
        }

        if (-not [string]::IsNullOrWhiteSpace($metricsText)) {
            $metricsFile = Join-Path $metricsDirectory (
                "metrics-" + $timestamp.ToString("HHmmss") + ".txt")
            Set-Content -Path $metricsFile -Value $metricsText -Encoding UTF8
        }

        $values = @{}
        foreach ($name in $metricNames) {
            $values[$name] = Get-MetricValue $metricsText $name
        }

        $sample = [pscustomobject]@{
            Time = $timestamp.ToString("yyyy-MM-dd HH:mm:ss")
            HealthStatus = $healthStatus
            HealthCode = $healthCode
            Ticks = $values["marketdata_ticks_received_total"]
            Rejected = $values["marketdata_ticks_rejected_total"]
            Reconnects = $values["marketdata_reconnects_total"]
            RawWritten = $values["marketdata_raw_written_total"]
            RawDropped = $values["marketdata_raw_dropped_total"]
            BarsWritten = $values["marketdata_bars_written_total"]
            BarsDropped = $values["marketdata_bars_dropped_total"]
            RawQueueDepth = $values["marketdata_raw_queue_depth"]
            BarsQueueDepth = $values["marketdata_bars_queue_depth"]
            LastTickAge = $values["marketdata_last_tick_age"]
            WorkerHealthy = $values["marketdata_worker_healthy"]
            InSession = $values["marketdata_in_session"]
            ShardsConnected = $values["marketdata_shards_connected"]
            PushConnections = $values["marketdata_push_connections"]
            PushBatches = $values["marketdata_push_batches_total"]
            PushTicks = $values["marketdata_push_ticks_total"]
            PushDropped = $values["marketdata_push_dropped_total"]
        }

        $samples.Add($sample)
        Add-Content `
            -Path $samplesPath `
            -Value ($sample | ConvertTo-Json -Compress) `
            -Encoding UTF8

        Write-Host ((
            "{0} health={1} ticks={2} rejected={3} rawDropped={4} " +
            "barsDropped={5} lastTickAge={6}") -f
            $sample.Time,
            $sample.HealthStatus,
            $sample.Ticks,
            $sample.Rejected,
            $sample.RawDropped,
            $sample.BarsDropped,
            $sample.LastTickAge)

        $remaining = ($deadline - (Get-Date)).TotalSeconds
        if ($remaining -le 0) {
            break
        }

        Start-Sleep -Seconds ([Math]::Min(
            $IntervalSeconds,
            [Math]::Max(1, [int]$remaining)))
    }
}
finally {
    Write-Summary
    $first = if ($samples.Count -gt 0) { $samples[0] } else { $null }
    $last = if ($samples.Count -gt 0) { $samples[$samples.Count - 1] } else { $null }
    if ($null -eq $last -or $last.HealthCode -ne 200) {
        exit 1
    }
    if ($null -eq $first -or $null -eq $last -or
        $null -eq $first.Ticks -or $null -eq $last.Ticks -or
        $last.Ticks -le $first.Ticks) {
        exit 2
    }
    if (($null -ne $last.Rejected -and $null -ne $first.Rejected -and
         $last.Rejected -gt $first.Rejected) -or
        ($null -ne $last.RawDropped -and $null -ne $first.RawDropped -and
         $last.RawDropped -gt $first.RawDropped) -or
        ($null -ne $last.BarsDropped -and $null -ne $first.BarsDropped -and
         $last.BarsDropped -gt $first.BarsDropped) -or
        ($null -ne $last.PushDropped -and $null -ne $first.PushDropped -and
         $last.PushDropped -gt $first.PushDropped)) {
        exit 2
    }
    exit 0
}
