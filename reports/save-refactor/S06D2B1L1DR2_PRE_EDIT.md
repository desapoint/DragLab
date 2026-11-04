# L1D R2 business-reference preparation: pre-edit provenance

Baseline `1e7d08e`; limited preparation GO is in `docs/save-refactor/S06D2B1L1D_IMPLEMENTATION_GATE_REVIEW.md`. No Domain production edit is authorized by this preparation.

Full 2,177-path pre-edit Game/Packages/ProjectSettings/tools manifest: `S06D2B1L1D/source-business-reference-before-sha256.txt`, SHA-256 `0652B04AB7A13B48EED20F8210E301919CFF257E641AFED4E407EBFCDDFD1AB6`. Root freeze exited 0 and found no running Editor/player.

| Existing exact source | File SHA-256 |
|---|---|
| Game/Assets/DragLab/Scripts/Domain/GarageBusiness.cs | DD95ED2C2C957B1E0D40C2491079908E9DC3DD0F595B1969EDA4B8FAC1C7F732 |
| Game/Assets/DragLab/Scripts/Domain/SnapshotEquality.cs | A7DBAF5C217A62D950D37646B933F1B23DBCCE6CFABAE20D3A23DD8820FDBA80 |
| Game/Assets/DragLab/Scripts/Runtime/LegacyCartQueryValuationReference.cs | 7610C015AA6812F88BF1C6C44679EE0239B7B6C9D058C2F058E9F06CA9F078E7 |
| Game/Assets/DragLab/Scripts/Runtime/LegacyCartQueryReference.cs | 6686A8D884A41B8B01CE2666546E56DAF3A59D28534B3FBD104740A817BBB754 |
| Game/Assets/DragLab/Scripts/Runtime/CartQueryReferenceChecks.cs | ECC69BD08CE934235826CF587B5EF493619A156CBDA1985FF4A789FBC34030DA |
| Game/Assets/DragLab/Scripts/Runtime/ReservedBuildValuesChecks.cs | E9FF5679605C951CDF92F8D1B2A3FA5D52F3F7A627E293014A221D02D5A3D93E |

## Literal source declarations

Method hashes below retain declaration-line indentation, normalize CRLF/CR to LF and omit the final newline, matching the original query provenance convention. The semantic inventory uses a distinct syntax-span first-line convention; do not compare those digests as if they were the same extraction.

| Existing declaration | Source lines | SHA-256 |
|---|---|
| GarageBusiness.cs Validate | 104–109 | D6AD538B65DAA91210220CCB03F52D48EE3144090D6E818A189EB217C590DA2B |
| GarageBusiness.cs Snapshot | 82–87 | 3AA6DE284D6D2340093FC56EE15F1C26081A612CB2ED325D047158A636FFB441 |
| GarageBusiness.cs Contents | 88–88 | 3F69F43CF0CFA6B4BF5C48C573B61FE77CF9E6515982173B3604CF22211932A1 |
| GarageBusiness.cs Matches | 89–89 | 714B6891D7941B0DD732760B77702F059D6FEF7FB7D6FF9BC06906921467D661 |
| SnapshotEquality.cs Fields | 13–13 | BE21EE9DF4DD93359A0845FB7FBF415C90E64DCCB5E0004DCD92E2CD5A763350 |
| SnapshotEquality.cs Serialized | 19–19 | AB566294361227E7485FA3570BB04109E884EB74439B876F4710D355D9A82BBA |
| SnapshotEquality.cs Same | 20–31 | A41C3E69EFB03B48A836A9223F3C2A229841B43F96AF63B07A1AED5DFEE5C8D6 |

Allowed source changes: add only `Runtime/LegacyCartQueryBusinessReference.cs` and metadata; change the single copied-core call `GarageBusiness.Validate(profile)` in `LegacyCartQueryValuationReference.cs` to the frozen helper; append focused independent business liveness to `CartQueryReferenceChecks.cs` without weakening or removing existing cases. The existing Editor runner remains unchanged.

All Domain, C0/C1/R1 sources and unrelated files must remain unchanged. The existing query-reference checker and copied valuation file are the two intentional preparation edits; every other pre-existing source byte must remain pinned. Run the complete prior query-reference liveness matrix plus active-job metadata/hash/text/decoded/error-order controls before the independent review and local commit. No source/caller/worker/schema or full L1D acceptance is inferred.
