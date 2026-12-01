param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[^\\/:]+\z')]
    [string[]]$FixtureName
)

# Assemble the newest successful capture from the named historical runs.
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'InterfaceScreenshots.ps1')
$taskRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$taskImages=@{}
foreach($name in $FixtureName) {
    $fixture=Assert-InterfaceScreenshotPath $taskRoot (Join-Path $taskRoot "reports/player-fixtures/$name") 'reports/player-fixtures'
    if(!(Test-Path -LiteralPath $fixture -PathType Container)){throw "Unknown screenshot fixture: $name"}
    $report=@('verification.txt','runtime-verification.txt') | ForEach-Object { Join-Path $fixture $_ } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if(-not $report){continue}
    $content=Get-Content -LiteralPath $report -Encoding UTF8 -Raw
    if($content -match '(?m)^FAIL:' -or $content -notmatch '(?m)^Checks:' -or $content -match 'runtime errors: [1-9]'){continue}
    $completed=(Get-Item -LiteralPath $report).LastWriteTimeUtc
    foreach($file in Get-ChildItem -LiteralPath $fixture -File -Filter '*.png') {
        if($file.LastWriteTimeUtc -gt $completed){continue}
        if(-not $taskImages.ContainsKey($file.Name) -or $file.LastWriteTimeUtc -gt $taskImages[$file.Name].LastWriteTimeUtc){$taskImages[$file.Name]=$file}
    }
}
$gallery=Get-InterfaceScreenshotGallery $taskRoot
$current=@{}
foreach($entry in Read-InterfaceScreenshotIndex $gallery){$current[$entry.Image]=$entry}
$run=[pscustomobject]@{Fixture=($FixtureName -join ', ');Gallery=$gallery;Suite='recorded';Started=[DateTime]::UtcNow;StatusFile=(Join-Path $gallery 'run-info/recorded.txt')}
$files=@($taskImages.Values | Where-Object {
    $previous=$current[$_.Name]
    if(!$previous){return $true}
    if($previous.Suite -ne 'recorded'){return $false}
    if($_.LastWriteTimeUtc -gt ([DateTimeOffset]$previous.CapturedUtc).UtcDateTime){return $true}
    $alternate=if($previous.PSObject.Properties['AlternateResolution']){@{Alternate=$previous.AlternateResolution}}else{@{}}
    $path=Get-InterfaceScreenshotImagePath $gallery $previous.Image @alternate
    return !(Test-Path -LiteralPath $path -PathType Leaf)
} | Sort-Object Name)
if($files.Count){Complete-InterfaceScreenshotRun $run $true -Images $files -Recorded}
