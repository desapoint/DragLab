$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'InterfaceScreenshots.ps1')
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$root = Join-Path $project ('reports/screenshot-tool-fixture/' + [Guid]::NewGuid().ToString('N'))
$fixture = Join-Path $root 'reports/player-fixtures/repeated-run'
$run = Start-InterfaceScreenshotRun $root $fixture 'native-test'
[IO.File]::WriteAllBytes((Join-Path $fixture 'old.png'), [byte[]]@(1,2,3))
'Keep this log' | Set-Content -LiteralPath (Join-Path $fixture 'player.log') -Encoding UTF8
Complete-InterfaceScreenshotRun $run $true | Out-Null
if (-not (Test-Path -LiteralPath (Join-Path $run.Gallery 'old.png'))) { throw 'Initial images were not exported.' }
$other = Start-InterfaceScreenshotRun $root (Join-Path $root 'reports/player-fixtures/other') 'other-suite'
[IO.File]::WriteAllBytes((Join-Path $other.Gallery 'preserved.png'), [byte[]]@(4))
$run = Start-InterfaceScreenshotRun $root $fixture 'native-test'
if ((Test-Path -LiteralPath (Join-Path $fixture 'old.png')) -or (Test-Path -LiteralPath (Join-Path $run.Gallery 'old.png'))) { throw 'Old run screenshots were retained.' }
if (-not (Test-Path -LiteralPath (Join-Path $fixture 'player.log')) -or -not (Test-Path -LiteralPath (Join-Path $other.Gallery 'preserved.png'))) { throw 'Nonimage history or another suite was removed.' }
[IO.File]::WriteAllBytes((Join-Path $fixture 'new.png'), [byte[]]@(5,6))
[IO.File]::WriteAllBytes((Join-Path $fixture 'new-4k.png'), [byte[]]@(7,8))
Complete-InterfaceScreenshotRun $run $false | Out-Null
if (-not (Test-Path -LiteralPath (Join-Path $run.Gallery 'new.png')) -or -not ((Get-Content -LiteralPath $run.StatusFile -Encoding UTF8) -match 'FAILED')) { throw 'Failed-run screenshots/status were not refreshed.' }
if ((Test-Path -LiteralPath (Join-Path $run.Gallery 'new-4k.png')) -or -not (Test-Path -LiteralPath (Join-Path $run.Gallery 'resolution-tests/new-4k.png'))) { throw 'Alternate-resolution image was not separated.' }
$normalHeader=[Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAABQAAAALQ')
$alternateHeader=[Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAACAAAAASA')
[IO.File]::WriteAllBytes((Join-Path $fixture 'header-normal-4k.png'),$normalHeader)
[IO.File]::WriteAllBytes((Join-Path $fixture 'header-other.png'),$alternateHeader)
Complete-InterfaceScreenshotRun $run $true | Out-Null
if(-not (Test-Path -LiteralPath (Join-Path $run.Gallery 'header-normal-4k.png')) -or -not (Test-Path -LiteralPath (Join-Path $run.Gallery 'resolution-tests/header-other.png'))){throw 'Actual PNG dimensions did not override filename hints.'}
[IO.File]::WriteAllBytes((Join-Path $fixture 'header-other.png'),$normalHeader)
Complete-InterfaceScreenshotRun $run $true | Out-Null
if(-not (Test-Path -LiteralPath (Join-Path $run.Gallery 'header-other.png')) -or (Test-Path -LiteralPath (Join-Path $run.Gallery 'resolution-tests/header-other.png'))){throw 'Changed resolution left a stale duplicate at its previous destination.'}
$again=Start-InterfaceScreenshotRun $root $fixture 'native-test'
if ((Test-Path -LiteralPath (Join-Path $run.Gallery 'new.png')) -or (Test-Path -LiteralPath (Join-Path $run.Gallery 'resolution-tests/new-4k.png'))) { throw 'Normal/alternate previous images were not both cleared.' }
[IO.File]::WriteAllBytes((Join-Path $fixture 'shared.png'),[byte[]]@(1))
Complete-InterfaceScreenshotRun $again $true | Out-Null
[IO.File]::WriteAllBytes((Join-Path $other.Fixture 'shared.png'),[byte[]]@(2))
Complete-InterfaceScreenshotRun $other $true | Out-Null
Start-InterfaceScreenshotRun $root $fixture 'native-test' | Out-Null
if([IO.File]::ReadAllBytes((Join-Path $run.Gallery 'shared.png'))[0] -ne 2){throw 'Older suite removed a newer shared-name capture.'}
foreach ($path in @((Join-Path $root 'outside'), (Join-Path $root 'reports/player-fixtures/../outside'))) {
    $rejected = $false
    try { Start-InterfaceScreenshotRun $root $path 'native-test' | Out-Null } catch { $rejected=$true }
    if (-not $rejected) { throw 'Path escape accepted.' }
}
$rejected=$false
try { Start-InterfaceScreenshotRun $root $fixture '../bad' | Out-Null } catch { $rejected=$true }
if (-not $rejected) { throw 'Suite path escape accepted.' }

# Run the real collector in this isolated project so only the named fixtures can contribute.
$toolCopy = New-Item -ItemType Directory -Path (Join-Path $root 'tools')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'InterfaceScreenshots.ps1'),(Join-Path $PSScriptRoot 'Collect-InterfaceScreenshots.ps1') -Destination $toolCopy.FullName
$collector = Join-Path $toolCopy.FullName 'Collect-InterfaceScreenshots.ps1'
$recordedAt = [DateTime]::UtcNow.AddDays(-1)
foreach ($name in @('recorded-first','recorded newer.v2','recorded-failed','recorded-unlisted')) {
    $folder = New-Item -ItemType Directory -Path (Join-Path $root "reports/player-fixtures/$name")
    $receipt = Join-Path $folder.FullName 'verification.txt'
    'Checks: 1 / runtime errors: 0' | Set-Content -LiteralPath $receipt -Encoding UTF8
    if ($name -eq 'recorded-failed') { 'FAIL: deliberate' | Add-Content -LiteralPath $receipt -Encoding UTF8 }
    $value = if ($name -eq 'recorded newer.v2') { 9 } else { 8 }
    $time = if ($name -eq 'recorded newer.v2') { $recordedAt.AddHours(1) } else { $recordedAt }
    foreach ($image in @("$name.png",'historical.png','shared.png')) {
        $path = Join-Path $folder.FullName $image
        [IO.File]::WriteAllBytes($path,[byte[]]@($value))
        [IO.File]::SetLastWriteTimeUtc($path,$time)
    }
}
& $collector -FixtureName recorded-first,recorded-failed | Out-Null
& $collector -FixtureName 'recorded newer.v2' | Out-Null
$gallery = $run.Gallery
if ([IO.File]::ReadAllBytes((Join-Path $gallery 'historical.png'))[0] -ne 9) { throw 'Newest named capture did not win.' }
if ([IO.File]::ReadAllBytes((Join-Path $gallery 'shared.png'))[0] -ne 2) { throw 'Historical import overwrote a current-run capture.' }
if (!(Test-Path -LiteralPath (Join-Path $gallery 'recorded-first.png'))) { throw 'Historical import removed an earlier recorded capture.' }
foreach ($name in @('recorded-failed','recorded-unlisted')) {
    if (Test-Path -LiteralPath (Join-Path $gallery "$name.png")) { throw "Historical import included an ineligible fixture: $name" }
}
$restored = Join-Path $gallery 'historical.png'
Remove-Item -LiteralPath $restored
& $collector -FixtureName 'recorded newer.v2' | Out-Null
if ([IO.File]::ReadAllBytes($restored)[0] -ne 9) { throw 'Historical import did not restore a missing recorded image.' }
'Screenshot export: repeat-run cleanup, fresh copies, failed-run status, retained logs/other suites, path guards and scoped historical imports PASS.'
