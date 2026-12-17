param(
    [Parameter(Mandatory=$true)][string]$Phase,
    [ValidatePattern('^[a-z0-9][a-z0-9-]{0,31}$')][string]$Revision
)
$ErrorActionPreference = 'Stop'
if ($Phase -notmatch '^(2[a-l]|3[a-h])$') { throw 'Expected phase 2a through 2l or 3a through 3h.' }
$taskRoot = Split-Path $PSScriptRoot -Parent
& python -B (Join-Path $PSScriptRoot 'check_repository_discovery.py') --preflight
if ($LASTEXITCODE -ne 0) { throw 'Repository discovery failed. Fix the discovery rules before packaging checkpoint source.' }
$taskDestination = Join-Path $taskRoot "reports/phases/$Phase"
$taskBuild = Join-Path $taskRoot 'Game/Builds/Windows'
$taskSuffix = if($Revision){'-'+$Revision}else{''}
$taskZip = Join-Path $taskDestination "Windows-checkpoint$taskSuffix.zip"
if (Test-Path -LiteralPath $taskZip) { throw 'Checkpoint already exists; choose an explicit new checkpoint instead of overwriting it.' }
$taskSourceZip=Join-Path $taskDestination "source-checkpoint$taskSuffix.zip"
if(Test-Path -LiteralPath $taskSourceZip){throw 'Source checkpoint already exists.'}
$taskInventoryArgs = @('-B', (Join-Path $PSScriptRoot 'repository_discovery.py'))
if($Phase -ne '3h'){$taskInventoryArgs += '--small'}
$taskInventory = & python @taskInventoryArgs
if($LASTEXITCODE -ne 0){throw 'Cannot inventory checkpoint source.'}
$taskFiles = ConvertFrom-Json -InputObject $taskInventory
if(!$taskFiles.Count){throw 'Checkpoint source inventory is empty.'}

New-Item -ItemType Directory -Path $taskDestination -Force | Out-Null
Compress-Archive -LiteralPath $taskBuild -DestinationPath $taskZip -CompressionLevel Fastest
$taskSourceArchive=[IO.Compression.ZipFile]::Open($taskSourceZip,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach($taskRelative in $taskFiles) {
        $taskEntry = $taskRelative
        if($Phase -ne '3h') {
            # Keep the historical entry paths for the smaller phase archives.
            if($taskRelative -match '^Game/Assets/(DragLab/.+)$' -or
               $taskRelative -match '^Game/((?:Packages|ProjectSettings)/.+)$') {
                $taskEntry = $Matches[1]
            } elseif($taskRelative -notmatch '^(docs|tools)/') {continue}
        }
        $taskAbsolute=[IO.Path]::GetFullPath((Join-Path $taskRoot $taskRelative))
        if(!$taskAbsolute.StartsWith($taskRoot+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Source inventory escaped workspace.'}
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($taskSourceArchive,$taskAbsolute,$taskEntry,[IO.Compression.CompressionLevel]::Fastest)|Out-Null
    }
} finally {$taskSourceArchive.Dispose()}
if ($Phase -eq '3h') {
    # Fresh domain/native evidence is already collected under 3h. Do not relabel
    # restored historical root reports as a current acceptance gate.
} elseif ($Phase.StartsWith('3')) {
    Copy-Item -LiteralPath (Join-Path $taskRoot 'reports/unity-verification.txt') -Destination (Join-Path $taskDestination 'prior-2l-foundation-verification.txt')
    Copy-Item -LiteralPath (Join-Path $taskRoot 'reports/unity-scene-verification.txt') -Destination (Join-Path $taskDestination 'scene-verification.txt')
} else {
    Copy-Item -LiteralPath (Join-Path $taskRoot 'reports/unity-verification.txt') -Destination (Join-Path $taskDestination 'unity-verification.txt')
}
Write-Output "Saved $Phase executable, required data and source checkpoint in $taskDestination"
