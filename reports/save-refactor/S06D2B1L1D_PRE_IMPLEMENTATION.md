# S06D2B1L1D pre-implementation source pin check

Status: finite pre-implementation evidence for root review. This report does not authorize a production edit or global GO.

## Fresh source manifests

Read-only comparison found **266/266** current Domain files and **28/28** current existing-reference files equal their saved F baseline manifests. Root's fresh post-R2 full-source capture contains **2,179 entries**; its SHA-256 is `FA4E619F9695FEA2C8FBEB571C1DADDAFFAA76E669C7C430DE932EA1D5E801D6`. Root reports this capture is byte-identical to full F and that no Unity Editor/player or DragLab process remained running. The 428-member/43-file physical fixture remains the unchanged reuse inventory inside the source boundary; it is not an edit scope.

## Concrete existing method pins

A total of **98 pin-check records** from the finite proposal were compared to their recorded member spans and hashes. This is a record count, not a deduplicated method count: at least `ValuationPolicy.Validate`, `MechanicalCatalog.Recipe`, and `MechanicalCatalog.Fits` appear in both earlier and additional check groups. No unique-method total is claimed. The pin types are intentionally row-specific:

| Group | Count | Hash convention | Result |
|---|---:|---|---|
| Earlier query/sale/reservation and helper/direct-validation checks | 66 | UTF-8-SIG read, LF-normalized inclusive source line span, preserving first-line indentation, no final LF | All matched. This includes the five public PartCart methods, `PartCart.Quote`, `InspectionBuild.Capture`, the 44 helper/direct-validation pins, and the 13 direct model-validation leaves. |
| `CartApplyState.cs` reader methods | 15 | Mixed recorded provenance: first 10 raw inclusive source spans; last five Roslyn syntax-span text with first-token indentation excluded | All matched their recorded row convention and file SHA-256 `1390BBF5C32E5463284F4E54F9B33A9009DBB81BACA4623E8EC514C80536BFB8`. |
| `ScopedMarketReadSet.OpenBorrowed(PlayerProfile,ICartCatalogRead)` | 1 | Raw inclusive source line span, preserving first-line indentation | Matched. |
| Additional physical/inspection reuse methods | 8 | Roslyn syntax-span text (`SyntaxNode.ToString()`: first-token indentation excluded) | All matched. |
| Additional direct quote-validation leaves | 8 | Raw inclusive source line spans, preserving first-line indentation | All matched. |

The 15 `CartApplyState` members are `LiveCartCatalogRead` constructor, `Models`, `FindProduct`, `FindDefinition`, `Recipe`, `Spec`, `Resolve`, `Fits`, `Dispose`, and `CartApplyCatalogReaders.Live` (10 raw-span pins); then `ScopedCartCatalogRead.Scope`, `FindDefinition`, `Resolve`, `Fits`, and `Dispose` (five syntax-span pins). The same method source can yield distinct digests under those documented conventions; for example, the constructor at line 86 is raw `747FC24B...` and syntax-span `CDCA87CB...`, while `Scope` at line 278 is raw `5D94EB29...` and syntax-span `76EBDC11...`. These are convention differences, not source changes or alternate pin substitutions.

The eight additional physical/inspection methods checked as syntax spans are `ConcreteInstalledBuildInput.FromTransitionFacts` and `.Inspection`, `InstalledBuildResolution.Resolve`, `MechanicalCatalog.ResolveCore`, `CarInspection.PrepareCar`, `.CalculatePrepared`, `.Diagnose`, and `CarSimulation` constructor. Their recorded hashes all matched. The original `InspectionBuild.Capture` override remains the raw inclusive method span `24E09E2C...`; the physical audit's `FA0CB33D...` is its distinct Roslyn syntax-span digest. `PartCart.cs` remains the exact whole-file SHA-256 `D6A78BB5038234B0FDE0B0AD6DED505FCB628E07289DFCD2C1EF25BAB9038C05`.

The eight additional quote-validation leaves are `ValuationPolicy.Validate`, `Factor`, and `Unique`; `EngineElements.Supported`; `SavedSetups.InScope`; `SharedInventory.StorageOf`; and `MechanicalCatalog.Recipe` and `Fits`. Along with the existing direct-leaf rows, the current reused quote-validation route joins to the finite provenance for `VehicleInspection.Validate`, `MechanicsSchema.Finite`, clutch/component/part/fuel/fluid validation, `EngineElement.Validate`, the three registered part-element validators, `TireCondition.Validate`, and `AwdSpec.Validate`. The five `OwnershipValidationLookup` methods (`Capture`, `FindCar`, `FindEngine`, `FindPart`, `CarContainingPart`) were individually matched in the earlier 44-pin group. No current reused quote/physical route inspected here required a method outside the finite provenance rows.

## Scope and limits

The recorded method spans, full-file hashes, and path/member identities were matched using only their documented normalization; no arbitrary normalization was substituted. Hashing checks and document/source inspection were read-only. No Game or tools file, Git state, Unity process, build, or runtime test was changed or invoked. The report is UTF-8 without BOM and LF-only.

This closes the requested current existing-pin checks for the approved finite reuse proposal. It does not claim a future candidate call-closure result before candidate code exists. Any concrete implementation route to an unlisted existing project method remains a pause-only expansion for that exact row. Root owns the final implementation gate and any production authorization.