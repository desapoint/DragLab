param([string]$FixtureName = 'native-menu-shell', [switch]$OnboardingOnly, [switch]$ClipBudgetOnly, [switch]$DealershipOnly, [switch]$InspectionOnly, [switch]$TuningOnly, [switch]$ShineOnly, [switch]$PartsOnly, [switch]$PurchaseOnly, [switch]$CartOnly, [switch]$WarningsOnly, [switch]$WorkshopOnly, [switch]$BlockOnly, [switch]$MaintenanceOnly, [switch]$MaintenanceBrokenOnly, [switch]$RebuildOnly, [switch]$RebuildScopedOnly, [switch]$PricingOnly, [switch]$FrameProbe, [switch]$ResponsivenessOnly, [switch]$AwdHardwareOnly, [switch]$PartBrandsOnly, [switch]$SqliteStateOnly, [switch]$DisposalOnly, [switch]$RaceSelectionOnly, [switch]$BusinessOnly, [switch]$SetupManagementOnly, [switch]$SetupLoadOnly, [switch]$RaceHudOnly, [switch]$TouchPedalsOnly, [switch]$MobileOnly, [switch]$FlickOnly, [switch]$QuickLeaveOnly, [switch]$EngineListeningOnly, [switch]$ListeningControlsOnly, [switch]$ResultsOnly, [switch]$FinishPacingOnly, [switch]$MarketBaselineOnly, [switch]$OwnedFittedOnly, [switch]$TireSwapOnly, [switch]$FinishExitOnly, [switch]$RacePauseOnly, [switch]$NavigationOnly, [switch]$ResetRequiredOnly, [string]$PlayerPath = '', [switch]$DeterministicCapture, [switch]$TypedRefillOnly, [switch]$TypedRefillF8Only, [switch]$TypedRefillLifecycleOnly, [switch]$BrowserPreparationOnly, [switch]$CartPreviewCharacterizationOnly, [switch]$CartPreviewDestinationsOnly, [switch]$CartPreviewPassiveEnvelopeOnly, [switch]$CartQueryWorkProbe, [switch]$CurrentSave, [switch]$Schema8, [switch]$TypedCheckoutOnly, [switch]$CheckoutWorkshopOnly, [switch]$MaintenanceWornOnly, [switch]$InventoryMoveOnly, [switch]$MemberInstallationOnly, [switch]$PreparedEngineSwapOnly, [switch]$InventorySaleOnly)
if ($RebuildOnly -and $RebuildScopedOnly) { throw 'Choose the historical -RebuildOnly fixture or the current-save -RebuildScopedOnly lane.' }
if ($RebuildScopedOnly) { $CurrentSave = $true; $DeterministicCapture = $true }
$ErrorActionPreference = 'Stop'
if ($TypedCheckoutOnly) { $CurrentSave = $true; $FrameProbe = $true }
if ($SetupLoadOnly -or $TuningOnly) { $CurrentSave = $true }
if ($CheckoutWorkshopOnly) { $CurrentSave = $true }
if ($InventoryMoveOnly) { $CurrentSave = $true }
if ($MemberInstallationOnly) { $CurrentSave = $true }
if ($PreparedEngineSwapOnly -or $InventorySaleOnly) { $CurrentSave = $true }
if ($MaintenanceBrokenOnly -or $MaintenanceWornOnly) { $CurrentSave = $true }
if ($MaintenanceBrokenOnly -and $MaintenanceWornOnly) { throw 'Choose one current-save maintenance activation route per run.' }
if (@($CartPreviewCharacterizationOnly, $CartPreviewDestinationsOnly, $CartPreviewPassiveEnvelopeOnly | Where-Object { $_ }).Count -gt 1) {
    throw 'Choose only one isolated cart preview route per run.'
}
if (($CartPreviewCharacterizationOnly -or $CartPreviewDestinationsOnly) -and -not $DeterministicCapture) {
    throw 'Cart preview characterization requires -DeterministicCapture for its isolated clock and identity observations.'
}
$taskRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
& python -B (Join-Path $PSScriptRoot 'check_repository_discovery.py') --preflight
if ($LASTEXITCODE -ne 0) { throw 'Repository discovery failed. Fix the discovery rules before creating native fixture output.' }
. (Join-Path $PSScriptRoot 'InterfaceScreenshots.ps1')
$taskFixture = [IO.Path]::GetFullPath((Join-Path $taskRoot ('reports/player-fixtures/' + $FixtureName)))
if (-not $taskFixture.StartsWith((Join-Path $taskRoot 'reports/player-fixtures/'), [StringComparison]::OrdinalIgnoreCase)) { throw 'Fixture must stay inside reports/player-fixtures.' }
if ($Schema8) {
    if ($FixtureName -cnotmatch '^s10c-schema8-[a-z0-9-]+$' -or (Test-Path -LiteralPath $taskFixture)) {
        throw 'Schema 8 requires a fresh s10c-schema8-<run> fixture name.'
    }
    $CurrentSave = $true
}
$taskSuite = @($PSBoundParameters.Keys | Where-Object { $_ -like '*Only' -and $PSBoundParameters[$_] } | Sort-Object)
$taskScreenshotSuite = if ($taskSuite.Count) { 'native-' + ($taskSuite -join '-') } else { 'native-menus' }
$taskScreenshots = Start-InterfaceScreenshotRun $taskRoot $taskFixture $taskScreenshotSuite
Write-Output "Native menu output: $taskFixture"
$taskPlayer = Join-Path $taskRoot 'Game/Builds/Windows/DragLab.exe'
if ($PlayerPath) { $taskPlayer = [IO.Path]::GetFullPath($PlayerPath) }
$taskArgs = @('-screen-fullscreen','0','-screen-width','1280','-screen-height','720','-logFile',('"' + (Join-Path $taskFixture 'player.log') + '"'),'--draglab-verify',('"' + $taskFixture + '"'),'--draglab-native-menu-verify')
if ($CurrentSave) { $taskArgs += @('--draglab-verify-current-save', ('"' + $taskFixture + '"')) }
if ($Schema8) { $taskArgs += '--draglab-verify-schema8' }
if ($ResetRequiredOnly) {
    $taskArgs += '--draglab-reset-required-only-verify'
    $taskSaveName = if ($CurrentSave) { 'save-slot-1.v4.sqlite3' } else { 'save-slot-1.sqlite3' }
    if (Test-Path -LiteralPath (Join-Path $taskFixture $taskSaveName)) { throw 'Reset-required verification needs a fresh disposable FixtureName.' }
    $resetFiles = @{''='isolated incompatible database'; '.bak'='isolated incompatible recovery'; '.reset-generation'='1'; '.reset-intent'='2|1'}
    foreach ($suffix in $resetFiles.Keys) {
        [IO.File]::WriteAllText((Join-Path $taskFixture ($taskSaveName + $suffix)), $resetFiles[$suffix], [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText((Join-Path $taskFixture ('reset-original' + $suffix + '.bin')), $resetFiles[$suffix], [Text.UTF8Encoding]::new($false))
    }
    [IO.File]::WriteAllText((Join-Path $taskFixture 'driving-settings.json'), '{"version":1,"driving":{"wearMode":1,"shifting":1},"difficulty":2}', [Text.UTF8Encoding]::new($false))
}
if ($CartPreviewCharacterizationOnly) { $taskArgs += '--draglab-native-cart-preview-characterization-only-verify' }
if ($CartPreviewDestinationsOnly) { $taskArgs += '--draglab-native-cart-preview-destinations-only-verify' }
if ($CartPreviewPassiveEnvelopeOnly) { $taskArgs += '--draglab-native-cart-preview-passive-envelope-only-verify' }
if ($BrowserPreparationOnly) { $taskArgs += '--draglab-native-browser-preparation-only-verify' }
if ($TypedRefillLifecycleOnly) { $taskArgs += '--draglab-typed-refill-lifecycle-only-verify' }
if ($TypedRefillOnly) { $taskArgs += '--draglab-typed-refill-only-verify' }
if ($TypedCheckoutOnly) { $taskArgs += '--draglab-typed-checkout-only-verify' }
if ($CheckoutWorkshopOnly) { $taskArgs += '--draglab-checkout-workshop-only-verify' }
if ($InventoryMoveOnly) { $taskArgs += '--draglab-inventory-move-only-verify' }
if ($MemberInstallationOnly) { $taskArgs += '--draglab-member-installation-only-verify' }
if ($PreparedEngineSwapOnly) { $taskArgs += '--draglab-prepared-engine-swap-only-verify' }
if ($InventorySaleOnly) { $taskArgs += '--draglab-native-inventory-sale-only' }
if ($TypedRefillF8Only) { $taskArgs += '--draglab-typed-refill-f8-only-verify' }
if ($ListeningControlsOnly) { $taskArgs += '--draglab-listening-controls-only-verify' }
if ($EngineListeningOnly) { $taskArgs += '--draglab-engine-listening-only-verify' }
if ($QuickLeaveOnly) { $taskArgs += '--draglab-quick-leave-only-verify' }
if ($NavigationOnly) { $taskArgs += '--draglab-navigation-only-verify' }
if ($RacePauseOnly) { $taskArgs += '--draglab-race-pause-only-verify' }
if ($FinishPacingOnly) { $taskArgs += '--draglab-finish-pacing-only-verify' }
if ($MarketBaselineOnly) { $taskArgs += '--draglab-market-baseline-only-verify' }
if ($OwnedFittedOnly) { $taskArgs += '--draglab-owned-fitted-only-verify' }
if ($TireSwapOnly) { $taskArgs += '--draglab-tire-swap-only-verify' }
if ($FinishExitOnly) { $taskArgs += '--draglab-finish-exit-only-verify' }
if ($ResultsOnly) { $taskArgs += '--draglab-race-results-only-verify' }
if ($FlickOnly) { $taskArgs += '--draglab-flick-only-verify' }
if ($MobileOnly) { $taskArgs += '--draglab-mobile-only-verify' }
if ($TouchPedalsOnly) { $taskArgs += '--draglab-touch-pedals-only-verify' }
if ($RaceHudOnly) { $taskArgs += '--draglab-race-hud-only-verify' }
if ($SetupManagementOnly) { $taskArgs += '--draglab-setup-management-only-verify' }
if ($SetupLoadOnly) { $taskArgs += '--draglab-setup-load-only-verify' }
if ($BusinessOnly) { $taskArgs += '--draglab-business-only-verify' }
if ($RaceSelectionOnly) { $taskArgs += '--draglab-race-selection-only-verify' }
if ($ClipBudgetOnly) { $taskArgs += '--draglab-clip-budget-only-verify' }
if ($OnboardingOnly) { $taskArgs += '--draglab-onboarding-only-verify' }
if ($DisposalOnly) { $taskArgs += '--draglab-disposal-only-verify' }
if ($SqliteStateOnly) { $taskArgs += '--draglab-sqlite-state-only-verify' }
if ($PartBrandsOnly) { $taskArgs += '--draglab-part-brands-only-verify' }
if ($AwdHardwareOnly) { $taskArgs += '--draglab-awd-hardware-only-verify' }
if ($ResponsivenessOnly) { $taskArgs += '--draglab-responsiveness-only-verify' }
if ($FrameProbe -or $CartQueryWorkProbe) { $taskArgs += '--draglab-frame-probe' }
if ($CartQueryWorkProbe) { $taskArgs += '--draglab-cart-query-work-probe' }
if ($PricingOnly) { $taskArgs += '--draglab-pricing-only-verify' }
if ($RebuildOnly) { $taskArgs += '--draglab-rebuild-only-verify' }
if ($RebuildScopedOnly) { $taskArgs += '--draglab-rebuild-scoped-only-verify' }
if ($MaintenanceOnly) { $taskArgs += '--draglab-maintenance-only-verify' }
if ($MaintenanceBrokenOnly) { $taskArgs += '--draglab-maintenance-broken-only-verify' }
if ($MaintenanceWornOnly) { $taskArgs += '--draglab-maintenance-worn-only-verify' }
if ($InspectionOnly) { $taskArgs += '--draglab-inspection-only-verify' }
if ($DealershipOnly) { $taskArgs += '--draglab-dealership-only-verify' }
if ($TuningOnly) { $taskArgs += '--draglab-tuning-only-verify' }
if ($ShineOnly) { $taskArgs += '--draglab-shine-only-verify' }
if ($PartsOnly -or $PurchaseOnly -or $CartOnly -or $WarningsOnly -or $WorkshopOnly -or $BlockOnly) { $taskArgs += '--draglab-parts-only-verify' }
if ($BlockOnly) { $taskArgs += '--draglab-block-only-verify' }
if ($WorkshopOnly) { $taskArgs += '--draglab-workshop-only-verify' }
if ($WarningsOnly) { $taskArgs += '--draglab-warnings-only-verify' }
if ($CartOnly) { $taskArgs += '--draglab-cart-only-verify' }
if ($PurchaseOnly) { $taskArgs += '--draglab-purchase-only-verify' }
# Real native events require the interactive player window, not a hidden helper.
$taskReport = Join-Path $taskFixture 'verification.txt'
if ($DeterministicCapture) { $taskArgs += '--draglab-deterministic-capture' }
$taskPassed = $false
try {
    $taskProcess = Start-Process -FilePath $taskPlayer -ArgumentList $taskArgs -WindowStyle Normal -PassThru
    $taskProcess.WaitForExit()
    if (Test-Path -LiteralPath $taskReport) {
        if ($CartPreviewCharacterizationOnly -or $CartPreviewDestinationsOnly -or $CartPreviewPassiveEnvelopeOnly) {
            Write-Output ('Full cart diagnostic report: ' + $taskReport)
            foreach ($taskLine in [IO.File]::ReadLines($taskReport, [Text.Encoding]::UTF8)) {
                if ($taskLine.Length -gt 1800) {
                    Write-Output ($taskLine.Substring(0,300) + ' ... [' + $taskLine.Length + ' chars; complete record retained in report] ... ' + $taskLine.Substring($taskLine.Length-1200))
                } else { Write-Output $taskLine }
            }
        } else { Get-Content -LiteralPath $taskReport -Encoding UTF8 }
    }
    $taskPassed = $taskProcess.ExitCode -eq 0 -and (Test-Path -LiteralPath $taskReport) -and (Get-Item -LiteralPath $taskReport).LastWriteTimeUtc -ge $taskScreenshots.Started
    if (-not $taskPassed) { throw "Native menu check failed; inspect $taskFixture/player.log" }
    if ($Schema8) {
        # An older player can ignore the opt-in flag and pass the same UI checks on schema 7.
        $taskPassed = $false
        $taskSave = Join-Path $taskFixture 'save-slot-1.v4.sqlite3'
        $taskAuthority = $taskSave + '.schema-8-authority'
        if (-not (Test-Path -LiteralPath $taskSave -PathType Leaf) -or
            -not (Test-Path -LiteralPath $taskAuthority -PathType Leaf) -or
            [IO.File]::ReadAllText($taskAuthority, [Text.Encoding]::UTF8).Trim() -cne '8') {
            throw "Missing schema 8 authority in $taskFixture. Check the player build."
        }
        $taskPassed = $true
    }
} finally { Complete-InterfaceScreenshotRun $taskScreenshots $taskPassed $taskReport }
