param(
    [Parameter(Mandatory)][string]$SeedArchive,
    [string[]]$Workloads = @(
        '1cars-0spares', '1cars-24spares', '1cars-96spares',
        '5cars-0spares', '5cars-24spares', '5cars-96spares',
        '20cars-0spares', '20cars-24spares', '20cars-96spares'
    ),
    [double]$LimitMs = 50,
    [string]$ExpectedManifestSha256 = 'DDB3C9ABED5465435B6B9ACFB45D4BB61F2A02967AA83AFDE5407379276F197A',
    [ValidateRange(30,3600)][int]$TimeoutSeconds = 240
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$fixtureRoot = [IO.Path]::GetFullPath((Join-Path $root 'reports/player-fixtures'))
$archiveRoot = [IO.Path]::GetFullPath((Join-Path $root 'reports/save-refactor'))
$seed = (Resolve-Path -LiteralPath $SeedArchive).Path
$manifestPath = Join-Path $seed 'manifest.csv'
$expectedWorkloads = @(
    '1cars-0spares', '1cars-24spares', '1cars-96spares',
    '5cars-0spares', '5cars-24spares', '5cars-96spares',
    '20cars-0spares', '20cars-24spares', '20cars-96spares'
)
$requiredFiles = @('save-slot-1.sqlite3', 'save-slot-1.sqlite3.bak', 'driving-settings.json')
$entryFlag = '--draglab-scaled-save-replay'
$frameFlag = '--draglab-frame-probe'
$verifyFlag = '--draglab-verify'
$nativeFlag = '--draglab-native-menu-verify'
$requiredPhases = @(
    'scaled-save/garage-select', 'scaled-save/owned-return', 'scaled-save/oil-refill',
    'scaled-save/coolant-refill', 'scaled-save/build-navigation', 'scaled-save/inventory-transition',
    'scaled-save/installed-transition', 'scaled-save/shop-return', 'scaled-save/brake-add-install',
    'scaled-save/cart-open-ready', 'scaled-save/cart-warm-reopen', 'scaled-save/cart-return',
    'scaled-save/cart-return-after-edit', 'scaled-save/cart-return-after-condition-change',
    'scaled-save/garage-return', 'scaled-save/oil-finish-fill',
    'scaled-save/owned-return-after-refill'
)
$utf8 = [Text.UTF8Encoding]::new($false)

if ($Workloads.Count -eq 0 -or @($Workloads | Select-Object -Unique).Count -ne $Workloads.Count -or
    @($Workloads | Where-Object { $_ -notin $expectedWorkloads }).Count -gt 0) {
    throw 'Workloads must be a nonempty, duplicate-free subset of the nine named 1/5/20-car fixture cases.'
}
if ([double]::IsNaN($LimitMs) -or [double]::IsInfinity($LimitMs) -or $LimitMs -le 0) { throw 'LimitMs must be finite and positive.' }
if ((Split-Path -Leaf $seed) -ne 's06-scaled-save-fixtures' -or
    -not $seed.StartsWith($archiveRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'SeedArchive must be the isolated s06-scaled-save-fixtures directory under reports/save-refactor.'
}
foreach ($path in @($root, (Join-Path $root 'reports'), $archiveRoot, $fixtureRoot, $manifestPath)) {
    $item = Get-Item -LiteralPath $path
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Replay path cannot be a reparse point: $path" }
}
for ($path = $seed; $path -ne $archiveRoot; $path = Split-Path -Parent $path) {
    if ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Seed path cannot be a reparse point: $path"
    }
}
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw 'Seed archive has no manifest.csv.' }

$manifest = @(Import-Csv -LiteralPath $manifestPath -Encoding UTF8)
$columns = @('cars','spares','caseDirectory','sqliteFile','backupFile','settingsFile','schema','seed','clockTicks','settings','selectedCarId','selectedModel','carIds','engineIds','partIds','spareIds','memberIds','ownedPartCount','engineCount','memberCount','marketSeed','marketGeneration','oilCapacity','oilLitres','coolantCapacity','coolantLitres','compatibleDefinition','stockRowIndex','stockUnits','compatibleSetUnits','stockDefinitions','cartQuote','cash','sqliteSha256','backupSha256','settingsSha256')
if ($manifest.Count -ne 9 -or (@($manifest[0].PSObject.Properties.Name) -join ',') -ne ($columns -join ',')) {
    throw 'Seed manifest does not match the expected nine-row S06 scaled fixture schema.'
}
if ($ExpectedManifestSha256 -notmatch '^[0-9a-fA-F]{64}$' -or (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash -ne $ExpectedManifestSha256) {
    throw 'Manifest SHA-256 differs from the pinned acceptance archive; supply an explicit expected hash for a new legitimate archive.'
}
foreach ($row in $manifest) {
    $expected = "$($row.cars)cars-$($row.spares)spares"
    if ($row.caseDirectory -cne $expected -or $row.sqliteFile -cne $requiredFiles[0] -or
        $row.backupFile -cne $requiredFiles[1] -or $row.settingsFile -cne $requiredFiles[2] -or
        [int]$row.schema -ne 3) { throw "Invalid fixture manifest row: $($row.caseDirectory)" }
}
if (@($manifest.caseDirectory | Sort-Object -Unique).Count -ne 9 -or
    @($manifest.caseDirectory | Where-Object { $_ -notin $expectedWorkloads }).Count -gt 0) {
    throw 'Manifest must contain exactly one row for each named workload.'
}

$player = Join-Path $root 'Game/Builds/Windows/DragLab.exe'
if (-not (Test-Path -LiteralPath $player -PathType Leaf)) { throw 'No Windows player package exists at Game/Builds/Windows/DragLab.exe.' }
$player = (Resolve-Path -LiteralPath $player).Path
$assembly = Join-Path (Split-Path -Parent $player) 'DragLab_Data/Managed/Assembly-CSharp.dll'
if (-not (Test-Path -LiteralPath $assembly -PathType Leaf)) { throw 'Windows player has no Assembly-CSharp.dll.' }
$assemblyBytes = [IO.File]::ReadAllBytes($assembly)
$managedStringsEven = [Text.Encoding]::Unicode.GetString($assemblyBytes)
$managedStringsOdd = if ($assemblyBytes.Length -gt 1) { [Text.Encoding]::Unicode.GetString($assemblyBytes,1,$assemblyBytes.Length-1) } else { '' }
if (-not $managedStringsEven.Contains($entryFlag) -and -not $managedStringsOdd.Contains($entryFlag)) { throw "Build the Windows development player with $entryFlag before running this script." }

function Assert-Confined([string]$Path, [string]$Parent) {
    $full = [IO.Path]::GetFullPath($Path)
    $base = [IO.Path]::GetFullPath($Parent).TrimEnd('\') + '\'
    if (-not $full.StartsWith($base, [StringComparison]::OrdinalIgnoreCase)) { throw "Path escapes its intended root: $Path" }
    return $full
}

function Assert-NoUnexaminedSidecars([string]$Folder, [string]$Database) {
    foreach ($suffix in @('-wal','-shm','-journal')) {
        $path = Join-Path $Folder ($Database + $suffix)
        if (Test-Path -LiteralPath $path) {
            $item = Get-Item -LiteralPath $path
            if ($suffix -ne '-shm' -or $item.Length -gt 0) { throw "Cannot copy a fixture with an unexamined SQLite sidecar: $path" }
        }
    }
}

function Get-Hash([string]$Path) { return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

function Assert-SeedRow($Row) {
    $folder = Assert-Confined (Join-Path $seed $Row.caseDirectory) $seed
    foreach ($path in @($folder) + ($requiredFiles | ForEach-Object { Join-Path $folder $_ })) {
        if (-not (Test-Path -LiteralPath $path)) { throw "Missing archived fixture input: $path" }
        if ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Fixture input cannot be a reparse point: $path" }
    }
    Assert-NoUnexaminedSidecars $folder $Row.sqliteFile
    Assert-NoUnexaminedSidecars $folder $Row.backupFile
    foreach ($spec in @(
        @{ Name=$Row.sqliteFile; Expected=$Row.sqliteSha256 },
        @{ Name=$Row.backupFile; Expected=$Row.backupSha256 },
        @{ Name=$Row.settingsFile; Expected=$Row.settingsSha256 }
    )) {
        if ($spec.Expected -notmatch '^[0-9a-fA-F]{64}$' -or (Get-Hash (Join-Path $folder $spec.Name)) -ne $spec.Expected.ToLowerInvariant()) {
            throw "Archived fixture hash mismatch: $($Row.caseDirectory)/$($spec.Name)"
        }
    }
    return $folder
}

foreach ($workload in $Workloads) { $null = Assert-SeedRow ($manifest | Where-Object caseDirectory -CEQ $workload) }

$runName = 's06-scaled-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff')
$run = Assert-Confined (Join-Path $fixtureRoot $runName) $fixtureRoot
if (Test-Path -LiteralPath $run) { throw "Output path already exists: $run" }
New-Item -ItemType Directory -Path $run | Out-Null
$report = Join-Path $run 'runner-results.txt'

function Record([string]$Text) {
    [IO.File]::AppendAllText($report, $Text + "`n", $utf8)
    Write-Output $Text
}

function Start-ScaledPlayer([string]$Fixture, [string]$Workload, [string]$Log) {
    $quote = [char]34
    $arguments = @('-force-d3d11','-screen-fullscreen','0','-screen-width','1280','-screen-height','720',
        '-logFile',($quote+$Log+$quote),$verifyFlag,($quote+$Fixture+$quote),$nativeFlag,
        $entryFlag,$Workload,$frameFlag)
    return Start-Process -FilePath $player -ArgumentList $arguments -WindowStyle Normal -PassThru
}

function Stop-ExactScaledPlayer([Diagnostics.Process]$Process, [string]$Fixture, [string]$Workload) {
    if ($Process.HasExited) { return }
    $observed = Get-CimInstance Win32_Process -Filter "ProcessId=$($Process.Id)"
    if ($observed.ExecutablePath -ne $player -or
        $observed.CommandLine.IndexOf($Fixture,[StringComparison]::OrdinalIgnoreCase) -lt 0 -or
        -not $observed.CommandLine.Contains("$entryFlag $Workload") -or
        -not $observed.CommandLine.Contains($frameFlag)) {
        throw "Cannot safely identify exact scaled replay process $($Process.Id)."
    }
    $Process.Kill()
    if (-not $Process.WaitForExit(10000)) { throw "Scaled replay process $($Process.Id) did not stop." }
}

function Invoke-FrameCheck([string]$Csv, [string]$Destination, [string]$Prefix) {
    if (-not (Test-Path -LiteralPath $Csv -PathType Leaf)) {
        [IO.File]::WriteAllText($Destination, 'FRAME EVIDENCE MISSING', $utf8)
        return @{ ExitCode=2; Output='FRAME EVIDENCE MISSING' }
    }
    $checker = Join-Path $root 'tools/check_parts_browser_frames.py'
    try {
        [string[]]$phasePrefixes = if ($Prefix) { @("--prefix=$Prefix") } else {
            @(Import-Csv -LiteralPath $Csv -Encoding UTF8 | Select-Object -ExpandProperty phase -Unique |
                ForEach-Object { "--prefix=$_" })
        }
    } catch {
        $reason = "FRAME EVIDENCE INVALID: $($_.Exception.Message)"
        [IO.File]::WriteAllText($Destination, $reason, $utf8)
        return @{ ExitCode=2; Output=$reason }
    }
    $output = & python $checker $Csv @phasePrefixes --limit-ms $LimitMs 2>&1
    $exit = $LASTEXITCODE
    [IO.File]::WriteAllLines($Destination, [string[]]$output, $utf8)
    return @{ ExitCode=$exit; Output=($output -join "`n") }
}

function Assert-ScaledTimeline([string]$Verification, [string]$Csv, [string]$Workload) {
    $lines = [IO.File]::ReadAllLines($Verification)
    $begin = @($lines | Where-Object { $_ -match '^SCALED_REPLAY_BEGIN workload=([^\s]+)(?:\s|$)' -and $Matches[1] -ceq $Workload })
    $terminalPattern = '^SCALED_REPLAY_COMPLETE workload=' + [regex]::Escape($Workload) +
        ' phaseCount=' + $requiredPhases.Count + ' finalFrame=(\d+)$'
    $terminal = @($lines | Where-Object { $_ -cmatch $terminalPattern })
    if ($begin.Count -ne 1 -or
        -not ($lines | Where-Object { $_ -match '^SCALED_PREFLIGHT PASS\b' }) -or
        $terminal.Count -ne 1) {
        throw "Scaled replay is missing matching begin, passed preflight, or complete markers ($Workload)."
    }
    $finalFrame = [int][regex]::Match($terminal[0], $terminalPattern).Groups[1].Value
    $phases = @{}
    foreach ($line in $lines) {
        if ($line -match '^SCALED_PHASE phase=(\S+) firstFrame=(\d+) readyFrame=(\d+) tailFrame=(\d+) status=(PASS|FAIL)$') {
            $name = $Matches[1]
            if ($phases.ContainsKey($name)) { throw "Duplicate scaled phase marker: $name" }
            $first = [int]$Matches[2]; $ready = [int]$Matches[3]; $tail = [int]$Matches[4]
            if ($Matches[5] -ne 'PASS' -or $first -lt 1 -or $ready -lt $first -or $tail -lt $ready) {
                throw "Invalid scaled phase frame bounds/status: $line"
            }
            $phases[$name] = @{ First=$first; Ready=$ready; Tail=$tail }
        }
    }
    if ($phases.Count -ne $requiredPhases.Count -or @($requiredPhases | Where-Object { -not $phases.ContainsKey($_) }).Count -gt 0) {
        throw "Scaled replay phase coverage differs from required list ($Workload)."
    }
    $rows = @(Import-Csv -LiteralPath $Csv -Encoding UTF8)
    $priorTail = 0
    foreach ($phase in $requiredPhases) {
        $bounds = $phases[$phase]
        $observed = @($rows | Where-Object { [int]$_.frame -gt $bounds.First -and [int]$_.frame -le $bounds.Tail })
        if ($bounds.First -lt $priorTail -or $bounds.Tail - $bounds.Ready -lt 5 -or
            $observed.Count -ne ($bounds.Tail - $bounds.First) -or @($observed | Where-Object { $_.phase -cne $phase }).Count -ne 0) {
            throw "Frame CSV does not cover the reported inclusive phase bounds: $phase"
        }
        $priorTail = $bounds.Tail
    }
    if ($finalFrame -lt ($priorTail + 2) -or $rows.Count -eq 0 -or [int]$rows[-1].frame -lt $finalFrame) {
        throw "Frame CSV does not retain the last two sampled frames after the final phase ($Workload)."
    }
}

Record "Output $run"
Record "Seed archive $seed"
Record "Limit $LimitMs ms; timeout $TimeoutSeconds s per workload; rendering and real-input interaction enabled."
Record "Player SHA-256 $(Get-Hash $player)"
Record "Assembly SHA-256 $(Get-Hash $assembly)"
Record "Manifest SHA-256 $(Get-Hash $manifestPath)"

$failures = 0
foreach ($workload in $Workloads) {
    $row = $manifest | Where-Object caseDirectory -CEQ $workload
    $source = Assert-SeedRow $row
    $caseOut = Join-Path $run $workload
    $fixture = Join-Path $caseOut 'fixture'
    New-Item -ItemType Directory -Path $fixture -Force | Out-Null
    foreach ($file in $requiredFiles) { Copy-Item -LiteralPath (Join-Path $source $file) -Destination $fixture }
    $archiveHashes = Join-Path $caseOut 'input-hashes.csv'
    @(
        [pscustomobject]@{ file=$row.sqliteFile; sha256=$row.sqliteSha256.ToLowerInvariant() },
        [pscustomobject]@{ file=$row.backupFile; sha256=$row.backupSha256.ToLowerInvariant() },
        [pscustomobject]@{ file=$row.settingsFile; sha256=$row.settingsSha256.ToLowerInvariant() }
    ) | Export-Csv -LiteralPath $archiveHashes -NoTypeInformation -Encoding UTF8
    $copyHashes = @($requiredFiles | ForEach-Object { [pscustomobject]@{ file=$_; sha256=(Get-Hash (Join-Path $fixture $_)) } })
    $expectedHashes = @{
        'save-slot-1.sqlite3' = $row.sqliteSha256.ToLowerInvariant()
        'save-slot-1.sqlite3.bak' = $row.backupSha256.ToLowerInvariant()
        'driving-settings.json' = $row.settingsSha256.ToLowerInvariant()
    }
    if (@($copyHashes | Where-Object { $_.sha256 -ne $expectedHashes[$_.file] }).Count -gt 0) {
        Record "FAIL $workload copied fixture hash mismatch"
        $failures++
        continue
    }
    Record "START $workload fixture=$(Get-Hash (Join-Path $fixture $row.sqliteFile))"
    $log = Join-Path $caseOut 'player.log'
    $process = $null
    $timedOut = $false
    try {
        $process = Start-ScaledPlayer $fixture $workload $log
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            $timedOut = $true
            Stop-ExactScaledPlayer $process $fixture $workload
        }
        $verification = Join-Path $fixture 'verification.txt'
        if (-not $timedOut -and $process.ExitCode -eq 0 -and
            (Test-Path -LiteralPath $verification -PathType Leaf)) {
            Assert-ScaledTimeline $verification (Join-Path $fixture 'frame-pacing.csv') $workload
            Record "INTERACTION PASS $workload exit=$($process.ExitCode); verification and timeline present"
            Get-Content -LiteralPath $verification -Encoding UTF8 |
                Where-Object { $_ -match '^SCALED_(REPLAY_BEGIN|PREFLIGHT|PHASE|REPLAY_COMPLETE)\b' } |
                ForEach-Object { Record "TIMELINE $workload $_" }
        } else {
            Record "INTERACTION FAIL $workload timeout=$timedOut exit=$(if ($process.HasExited) {$process.ExitCode} else {'running'})"
            if (Test-Path -LiteralPath $verification) { Get-Content -LiteralPath $verification -Encoding UTF8 | ForEach-Object { Record "VERIFY $workload $_" } }
            $failures++
        }
    } catch {
        Record "INTERACTION FAIL $workload $($_.Exception.Message)"
        $failures++
        if ($process -and -not $process.HasExited) { Stop-ExactScaledPlayer $process $fixture $workload }
    }
    $csv = Join-Path $fixture 'frame-pacing.csv'
    $allFrameReport = Join-Path $caseOut 'all-frame-check.txt'
    $allFrameResult = Invoke-FrameCheck $csv $allFrameReport ''
    Record "TRACE $(if ($allFrameResult.ExitCode -eq 0) {'VALID'} elseif ($allFrameResult.ExitCode -eq 1) {'VALID_WITH_OVER_LIMIT'} else {'INVALID'}) $workload checkerExit=$($allFrameResult.ExitCode)"
    foreach ($line in ($allFrameResult.Output -split "`n")) { Record "TRACE-REPORT $workload $line" }
    $frameReport = Join-Path $caseOut 'scaled-save-frame-check.txt'
    $frameResult = Invoke-FrameCheck $csv $frameReport 'scaled-save/'
    Record "FRAME $(if ($frameResult.ExitCode -eq 0) {'PASS'} elseif ($frameResult.ExitCode -eq 1) {'FAIL'} else {'INVALID'}) $workload checkerExit=$($frameResult.ExitCode)"
    foreach ($line in ($frameResult.Output -split "`n")) { Record "FRAME-REPORT $workload $line" }
    if ($frameResult.ExitCode -ne 0) { $failures++ }
    if ($timedOut) { Record "TIMEOUT $workload timed out; process stopped only after exact identity check." }
}
Record "RESULT failures=$failures workloads=$($Workloads.Count)"
if ($failures -gt 0) { exit 1 }
exit 0
