param([Parameter(Mandatory)][string]$SeedFixture)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$fixtures = Join-Path $root 'reports/player-fixtures'
$seed = (Resolve-Path -LiteralPath $SeedFixture).Path
if ((Split-Path -Parent $seed) -ne $fixtures) {
    throw 'Seed must be an isolated direct child of reports/player-fixtures.'
}
$player = (Resolve-Path -LiteralPath (Join-Path $root 'Game/Builds/Windows/DragLab.exe')).Path
$assembly = Join-Path (Split-Path -Parent $player) 'DragLab_Data/Managed/Assembly-CSharp.dll'
$entryFlag = '--draglab-preference-interruption-stage'
$assemblyBytes = [IO.File]::ReadAllBytes($assembly)
# The flag is emitted into the managed string heap only in Windows development builds.
$encoding = [Text.Encoding]::Unicode
if (-not $encoding.GetString($assemblyBytes).Contains($entryFlag) -and
    -not $encoding.GetString($assemblyBytes, 1, $assemblyBytes.Length - 1).Contains($entryFlag)) {
    throw 'Build the Windows development player with the isolated interruption probe before running this script.'
}
$run = Join-Path $fixtures ('pref-kill-' + [DateTime]::UtcNow.ToString('yyMMdd-HHmmssfff'))
$settings = @('driving-settings.json', 'audio-settings.json', 'unit-settings.json')
$progression = @('save-slot-1.sqlite3', 'save-slot-1.sqlite3.bak')
$journalName = 'settings-commit.json'
$utf8 = [Text.UTF8Encoding]::new($false)
foreach ($path in @((Join-Path $root 'reports'), $fixtures, $seed) + ($settings + $progression | ForEach-Object { Join-Path $seed $_ })) {
    if ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Fixture inputs must not link outside the isolated workspace: $path"
    }
}
if (Test-Path -LiteralPath (Join-Path $seed $journalName)) { throw 'Seed has an unresolved preference journal.' }

function Assert-NoDurableSidecars([string]$Folder) {
    foreach ($file in $progression) {
        foreach ($suffix in @('-wal', '-journal')) {
            $path = Join-Path $Folder ($file + $suffix)
            if ((Test-Path -LiteralPath $path) -and (Get-Item -LiteralPath $path).Length -ne 0) {
                throw "Cannot compare a database with a nonempty durable sidecar: $path"
            }
        }
    }
}

Assert-NoDurableSidecars $seed
New-Item -ItemType Directory -Path $run | Out-Null
$report = Join-Path $run 'interruption-verification.txt'

function Record([string]$Line) {
    [IO.File]::AppendAllText($report, $Line + "`n", $utf8)
    Write-Output $Line
}

function Same-File([string]$Left, [string]$Right) {
    return (Get-FileHash -LiteralPath $Left).Hash -eq (Get-FileHash -LiteralPath $Right).Hash
}

function Copy-Seed([string]$Name) {
    $destination = Join-Path $run $Name
    New-Item -ItemType Directory -Path $destination | Out-Null
    foreach ($file in $settings + $progression) {
        Copy-Item -LiteralPath (Join-Path $seed $file) -Destination $destination
    }
    return $destination
}

function Stop-Fixture([Diagnostics.Process]$Process, [string]$Folder, [string]$Stage) {
    if ($Process.HasExited) { throw "Fixture exited before forced termination ($Stage)." }
    $observed = Get-CimInstance Win32_Process -Filter "ProcessId=$($Process.Id)"
    if ($observed.ExecutablePath -ne $player -or
        $observed.CommandLine.IndexOf($Folder, [StringComparison]::OrdinalIgnoreCase) -lt 0 -or
        -not $observed.CommandLine.Contains("$entryFlag $Stage")) {
        throw "Cannot identify the exact disposable fixture process for $Stage."
    }
    $Process.Kill()
    if (-not $Process.WaitForExit(5000)) { throw "Disposable fixture did not terminate ($Stage)." }
}

function Start-Fixture([string]$Folder, [string]$Stage) {
    $log = Join-Path $Folder "player-$Stage.log"
    $quote = [char]34
    $arguments = @('-force-d3d11', '-screen-fullscreen', '0', '-screen-width', '1280', '-screen-height', '720',
        '-logFile', ($quote + $log + $quote), '--draglab-verify', ($quote + $Folder + $quote),
        '--draglab-native-menu-verify', $entryFlag, $Stage, '--draglab-frame-probe')
    return Start-Process -FilePath $player -ArgumentList $arguments -WindowStyle Normal -PassThru
}

function Invoke-CompletedFixture([string]$Folder, [string]$Stage) {
    $process = Start-Fixture $Folder $Stage
    if (-not $process.WaitForExit(60000)) {
        Stop-Fixture $process $Folder $Stage
        throw "Fixture timed out. Inspect $Folder/player-$Stage.log."
    }
    $verification = Join-Path $Folder 'verification.txt'
    if (Test-Path -LiteralPath $verification) { Get-Content -LiteralPath $verification -Encoding UTF8 }
    if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $verification)) {
        throw "Fixture failed ($Stage). Inspect $Folder/player-$Stage.log."
    }
    Record "PASS $Stage exited normally."
}

function Assert-InterruptedFiles([string]$Folder, [string]$Stage, [string]$Reference) {
    if (Test-Path -LiteralPath (Join-Path $Folder 'preference-interruption.hold-expired')) {
        throw "The interruption fence expired ($Stage)."
    }
    $journal = Get-Content -LiteralPath (Join-Path $Folder $journalName) -Raw -Encoding UTF8 | ConvertFrom-Json
    $committed = $Stage -eq 'committed'
    if ([bool]$journal.committed -ne $committed -or $journal.entries.Count -ne $settings.Count) {
        throw "Journal marker or entry count is incorrect at $Stage."
    }
    for ($index = 0; $index -lt $settings.Count; $index++) {
        $file = $settings[$index]
        $original = Get-Content -LiteralPath (Join-Path $seed $file) -Raw -Encoding UTF8
        if (-not $journal.entries[$index].exists -or $journal.entries[$index].text -cne $original) {
            throw "Journal does not retain the original $file at $Stage."
        }
        $expected = if ($committed -or $index -eq 0) { $Reference } else { $seed }
        if (-not (Same-File (Join-Path $Folder $file) (Join-Path $expected $file))) {
            throw "Unexpected $file bytes at $Stage."
        }
    }
    foreach ($file in $progression) {
        if (-not (Same-File (Join-Path $Folder $file) (Join-Path $seed $file))) {
            throw "Preference work changed $file before interruption."
        }
    }
    Assert-NoDurableSidecars $Folder
}

function Invoke-InterruptedFixture([string]$Stage, [string]$Reference) {
    $folder = Copy-Seed $Stage
    $worker = Join-Path $folder 'preference-interruption.ready'
    $ui = Join-Path $folder 'preference-interruption.ui-ready'
    $process = Start-Fixture $folder $Stage
    try {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while (-not $process.HasExited -and $timer.Elapsed.TotalSeconds -lt 30 -and
            (-not (Test-Path -LiteralPath $worker) -or -not (Test-Path -LiteralPath $ui))) {
            Start-Sleep -Milliseconds 50
        }
        if ($process.HasExited -or -not (Test-Path -LiteralPath $worker) -or -not (Test-Path -LiteralPath $ui)) {
            throw "Fixture did not reach the worker and UI fences ($Stage). Inspect $folder/player-$Stage.log."
        }
        if ((Get-Content -LiteralPath $worker -Raw -Encoding UTF8).Trim() -ne $Stage -or
            (Get-Content -LiteralPath $ui -Raw -Encoding UTF8).Trim() -ne $Stage) {
            throw "Fixture signals do not describe $Stage."
        }
        Assert-InterruptedFiles $folder $Stage $Reference
        Stop-Fixture $process $folder $Stage
    }
    finally {
        if (-not $process.HasExited) { Stop-Fixture $process $folder $Stage }
    }
    Assert-InterruptedFiles $folder $Stage $Reference
    $interrupted = Join-Path $folder 'at-interruption'
    New-Item -ItemType Directory -Path $interrupted | Out-Null
    foreach ($file in $settings + $progression + $journalName) {
        Copy-Item -LiteralPath (Join-Path $folder $file) -Destination $interrupted
    }
    Record "PASS $Stage process $($process.Id) force-stopped with the expected durable journal and preference bytes."
    Invoke-CompletedFixture $folder "restart-$Stage"
    $expected = if ($Stage -eq 'committed') { $Reference } else { $seed }
    foreach ($file in $settings) {
        if (-not (Same-File (Join-Path $folder $file) (Join-Path $expected $file))) {
            throw "Restart after $Stage recovered incorrect $file bytes."
        }
    }
    if (Test-Path -LiteralPath (Join-Path $folder $journalName)) { throw "Restart left a $Stage journal." }
    Record "PASS restart-$Stage recovered all three expected preference files and retired the journal."
}

try {
    Record "Results $run"
    Record "Player SHA-256 $((Get-FileHash -LiteralPath $player).Hash)"
    Record "Player assembly SHA-256 $((Get-FileHash -LiteralPath $assembly).Hash)"
    $reference = Copy-Seed 'reference'
    Invoke-CompletedFixture $reference 'reference'
    foreach ($file in $settings) {
        if (Same-File (Join-Path $seed $file) (Join-Path $reference $file)) {
            throw "Reference needs a distinct confirmed value in $file."
        }
    }
    Invoke-InterruptedFixture 'prepared' $reference
    Invoke-InterruptedFixture 'committed' $reference
    Record 'PASS Preference interruption verification completed.'
}
catch {
    Record ('FAIL ' + $_.Exception.Message)
    throw
}
