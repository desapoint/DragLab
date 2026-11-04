# L1D R2 business-reference results

**Status: full reference liveness passed; independently accepted for the local R2 commit.** This checkpoint prepares the independent Editor-only oracle. It does not approve production edits, establish typed L1D query parity, or complete S06/S07.

## Scope and baseline

- Baseline: `1e7d08e`.
- Authorized scope: new Editor-only `LegacyCartQueryBusinessReference.cs` and metadata; one call-routing change in `LegacyCartQueryValuationReference.cs`; focused business liveness additions to `CartQueryReferenceChecks.cs`.
- The 2,177-path pre-edit source manifest is `reports/save-refactor/S06D2B1L1D/source-business-reference-before-sha256.txt`, SHA-256 `0652B04AB7A13B48EED20F8210E301919CFF257E641AFED4E407EBFCDDFD1AB6`.
- Frozen `GarageBusiness` and `SnapshotEquality` source and method pins, copied-route details, and the pre-edit process exclusion evidence are recorded in [the pre-edit provenance](S06D2B1L1DR2_PRE_EDIT.md) and [the reference notes](../../docs/save-refactor/S06D2B1L1DR2_REFERENCE_NOTES.md).
- Pre-existing unrelated workspace changes are outside this checkpoint and are not attributed to R2.

The copied business helper is Editor-only and routes through the unchanged `SnapshotEquality.Serialized` dependency. The copied valuation reference has one business-validation route to that helper. No Domain production behavior or caller activation is included.

## Liveness attempts

| Attempt | Outcome | Recorded issue |
|---|---|---|
| A | Failed, exit 1 | Checker compile errors involving `C0Fixture` and private `Matches` access. |
| B | Failed, exit 1 | Checker compile errors from missing `System.Reflection` import. |
| C | **Failed, actual exit 1: 762 PASS / 4 FAIL / 2 OPEN / 0 runner exceptions** | `CartPreviewCharacterizationChecks.RunCartQueryReferenceLiveness`; checker source SHA-256 `70BFDC5ABC3F0929FA1808534314581A567EE77519ADF433B41C0C523C1BC5DE`; completed session `18968`, Editor PID `58904`; report folder `reports/save-refactor/S06D2B1/cart-query-reference-20261104-010455089`. The decoded positive-control fixture failed its clean baseline and therefore did not execute its 4/5-ULP controls. Other reached reference assertions passed. |
| D, focused diagnostic | **Failed as expected, actual exit 1: 32 PASS / 3 FAIL / 2 OPEN / 0 runner exceptions** | Separate Editor-only `RunCartQueryReferenceBusinessDiagnostic`, checker SHA-256 `989C2CFA6F91D71D9F0956A0A58B43363ECC6DF5EF0C70D8E8C0541F3D5FBAE2`; completed session `10549`, Editor PID `66480`; no fixture correction or production edit. |
| E, corrected focused fixture | **Passed, actual exit 0: 54 PASS / 0 FAIL / 0 OPEN / 0 runner exceptions** | Same focused entry; checker SHA-256 `D3DC6C1AF11CB4D37011D43C3B41FE42A51DB94945FBDD69A867B06ECC3533C8`; completed session `61909`, Editor PID `63200`; positive setup and untouched-default negative control independently reviewed before launch. |
| F, complete liveness rerun | **Passed: 785 PASS / 0 FAIL / 0 OPEN / 0 runner exceptions; Unity reports return code 0** | Unchanged focused-tested source; full existing `RunCartQueryReferenceLiveness` entry; former session `76578`, Editor PID `31876`; report folder `reports/save-refactor/S06D2B1/cart-query-reference-20261104-021649176`; no case bypass. The launcher handle expired after a tool-session reset; its parent OS exit status was not re-observed. |

C's checks file is 131,428 bytes, SHA-256 `653127F4E4676F80D59B296DA673526311B08A491D8BEE1559D36CEFACE8C3CB`; its final trace is 2,850,598 bytes, SHA-256 `DB966CB90AA9D7D8B9DAC1EA248F7438A9AD19DB941BF0F9A165DADF9404F191`. All 29 legacy-purity diagnostics remain recorded; these are required future typed-candidate divergences, not waived mutations. The fixture failure and propagated OPEN assertions are retained, not reclassified as a passing reference checkpoint.

Independent Luna-medium evidence review compared B and C assertion status/labels in order: all 729 old nonterminal checks remain PASS, with no missing/reordered label; the old final zero-OPEN gate changes from PASS (`remaining=0`) to FAIL (`remaining=2`). C adds one passing provenance check and 35 business checks (32 PASS / 3 FAIL). Dynamic output suffixes were not compared byte-for-byte; this is ordered assertion continuity, not a global output-equivalence claim.

After C exited, root reverified all 2,179 frozen source paths, Domain266 and older-reference28 manifests, and the two-file existing-source allowlist (all other 2,175 prior files unchanged). All checks exited 0. Elevated process inventory found no project Editor or DragLab player. An unrelated Steam game's crash handler was left untouched.

The retained Windows `Assembly-CSharp.dll` remains 4,105,728 bytes, SHA-256 `B68135DED78473C14BA7C9B5FA83A7D731310D092304BFC83CC97264F7AC3C33`. This is the previously accepted R1 build, not a new R2 build. The C-source fail-closed player-exclusion proof parses all three R2 source files without `UNITY_EDITOR`: zero parser errors and zero compilation-unit members for each. Its checker pin is the C hash above; final-source exclusion must be rechecked after the diagnostic/fixture edits.

## Focused diagnosis and revised fixture boundary

D's frozen 2,179-path manifest is `source-business-reference-d-sha256.txt`, SHA-256 `CD21F12B1106B4FD86838B0C24A62A8D09740686F955E50F7CFD53A0A7545BCB`. Its final diagnostic is `S06D2B1L1DR2/business-diagnostic-d/S06D2B1L1DR2_BUSINESS_DECODE_DIAGNOSTIC.txt`, 29,312 bytes, SHA-256 `FF75E354A71420F47ECE0FC43390438AB38D034FFF84579E33152CEC4A3001B8`. Post-D checks reverified all 2,179/266/28 paths and the two-file existing-source allowlist; no project Editor/player remained.

The independent bounded decode reports exactly 140 raw differences: 39 installed-part `storageId` null-to-empty strings, 100 member `definitionId` null-to-empty strings, and one `TireCondition[]` to `EngineElement[]` container type. No other field difference is reported. The legacy comparator distinguishes these representations; changing only the AWD fixture value cannot establish a positive decoded baseline.

Luna-high permits a deliberately authored disposable positive fixture before job assignment: explicit empty values for those optional metadata fields and an `EngineElement[]` container holding the same ordered tire member references. It forbids using decoded data, `Ensure`, healing or other member/value changes. The ordinary null/default assigned fixture stays a negative control. Exact allowed before/after differences, retained references/identities, global ownership validation and independent clean `SnapshotEquality.Serialized` must pass before the tolerance checks. This is a test-fixture boundary, not a change to player-state normalization or null/empty comparison rules.

E's 2,179-path manifest is `source-business-reference-e-sha256.txt`, SHA-256 `FA4E619F9695FEA2C8FBEB571C1DADDAFFAA76E669C7C430DE932EA1D5E801D6`. Root normalized the edited checker to LF before this freeze, following `.gitattributes`; no declaration or behavior changed by normalization. Final-source player exclusion is separately checked in `S06D2B1L1DR2/player-exclusion-e.txt`, SHA-256 `15030B53E045A3922FB4860433AD770CDABBF84A1C163A7521C7D666D52CF61A`: all three R2 files have zero player parse errors/members and zero Editor parse errors, with one active Editor namespace each. The first orchestration attempt hit an ambiguous PowerShell `GetRoot` overload and wrote no proof; the corrected check calls the inspected Roslyn `GetCompilationUnitRoot` API explicitly and exits 0.

E's final focused report is 37,533 bytes, SHA-256 `D727E911D06D67E38949DB01419C3912612896A63845A480CC0744D037FE0608`. It proves exactly 158 allowed/actual setup paths (the copied authored AWD fields plus the diagnosed optional-string/container fields), zero generated identities, the ordinary negative control, an independently clean positive decode, four-ULP acceptance and five-ULP rejection, and the required error ordering. Post-E checks passed for all 2,179 frozen paths, Domain266, older-reference28 and the 2,175 unchanged prior files; no project Editor/player remained. Independent high review accepted focused E before F. F's complete-run source manifest has the same 2,179 paths and SHA-256 as E.

## Full F acceptance evidence

F completed at 2026-11-04 03:05 UTC. Its checks file is 135,002 bytes, SHA-256 `549C44379FD2355C27641CC1B11A6A7639B7F273AD8C5D5F735A83152F1B5024`; the final trace is 2,877,547 bytes, SHA-256 `76FCD26B9893912994E3A6DA85FFCAEA458CC724C9A1D19091BF0BD9ABE7ABDF`. The complete report records `RESULT PASS count=785`, zero OPEN and zero runner exceptions. All 29 historical legacy-purity observations remain visible and required future candidate divergences.

The complete run retains all 730 old assertions in order, plus the business-helper provenance assertion and 54 business assertions. An exact old/new assertion-text comparison differs only in the generated part GUID printed by the conflicting-duplicate-ID case; each run still checks its own literal expected/live/frozen ID. This is fresh-fixture identity variation, not a missing or changed assertion.

After the tool session reset, root inspected the terminal files and Unity's own log: `Exiting batchmode successfully now!` and `Application will exit with return code 0`. The expired launcher session could not supply a newly observed parent OS exit status. Elevated process inspection found no remaining Unity/DragLab process. The run was not restarted merely because its handle expired; the distinction between reported Unity exit and observed launcher exit is retained.

Post-F verification exited 0: all 2,179 frozen source paths and their path set match; all 266 Domain baseline and 28 older-reference paths match; only the two authorized prior reference files differ from the 2,177-path pre-edit capture, leaving the other 2,175 unchanged. The final checker is `D3DC6C1AF11CB4D37011D43C3B41FE42A51DB94945FBDD69A867B06ECC3533C8`; the business helper is `EF02978D14D7BDEEDC923BE10F570383708C5EDF84F8128CA3D576C8E34180AC`; its metadata is `13FC2F35932D26B7EE981AEDFF69BDB67AF08C2763B5F1121B3FED472C82AFA3`; the valuation reference is `C6E3503A7478865AA73A1320F9A17D2D706C65BB2CFBB93C8F227C7085C79E48`. The retained Windows DLL hash is unchanged. The player-exclusion proof remains valid for these exact sources; no fresh Windows/Android build is claimed for this Editor-only increment.

Fresh Luna-high review accepts the R2 reference preparation for local commit, with the launcher-observation limit recorded. Gameplay/physics, caller activation, database/schema, save ownership and the typed query remain unchanged. Interface review is not applicable: no interface changed. No new device, visual, frame-budget or performance acceptance is claimed. Full L1D production, the remaining S06 gates and S07–S14 remain separate required work.
