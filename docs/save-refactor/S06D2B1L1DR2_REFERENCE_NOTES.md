# L1D R2 frozen business reference

This preparation adds an Editor-only copy of the business validation reached from the frozen cart quote oracle. It does not change Domain behavior or enable the typed query.

## Scope and provenance

The only existing-source edit is one routing change in `LegacyCartQueryValuationReference.LegacyValidateCore`: the old call to `GarageBusiness.Validate(profile)` now calls `LegacyCartQueryBusinessReference.Validate(profile)`. The rest of the valuation reference is untouched.

The new `LegacyCartQueryBusinessReference.cs` is wrapped entirely in `#if UNITY_EDITOR`. It copies these methods from the pre-edit `GarageBusiness.cs` snapshot pinned in `S06D2B1L1DR2_PRE_EDIT.md`:

| Frozen source method | Pinned source lines | Source method SHA-256 | Reference role |
|---|---:|---|---|
| `GarageBusiness.Validate(PlayerProfile)` | 104–109 | `D6AD538B65DAA91210220CCB03F52D48EE3144090D6E818A189EB217C590DA2B` | `LegacyCartQueryBusinessReference.Validate(PlayerProfile)` |
| `GarageBusiness.Matches(PlayerProfile, OwnedCar, AssignedGarageJob)` | 89 | `714B6891D7941B0DD732760B77702F059D6FEF7FB7D6FF9BC06906921467D661` | `LegacyCartQueryBusinessReference.Matches(...)` |
| `GarageBusiness.Snapshot(PlayerProfile, OwnedCar)` | 82–87 | `3AA6DE284D6D2340093FC56EE15F1C26081A612CB2ED325D047158A636FFB441` | copied private helper |
| `GarageBusiness.Contents(PlayerProfile, OwnedCar)` | 88 | `3F69F43CF0CFA6B4BF5C48C573B61FE77CF9E6515982173B3604CF22211932A1` | copied private helper |

The source declaration of `Matches` is made `internal` in the Editor-only copy so the independent checker can compare raw matcher behavior. Its body and the copied validation/matching order remain unchanged. `Snapshot` and `Contents` remain private.

`SnapshotEquality.Serialized`, `SnapshotEquality.Same`, and `SnapshotEquality.Fields` remain unchanged dependencies. Their source file hash and method hashes are pinned in `S06D2B1L1DR2_PRE_EDIT.md`; the reference does not use R1 reservation values, candidate query code, or changed production validation.

## Behavior retained

The copy preserves the original metadata validation order, job and car traversal order, first-error strings, reservation hash comparison before the JSON fallback, fallback short-circuit, and serialized-field comparison behavior. The copied helper uses the existing Unity JSON serializer only in this Editor reference. The future typed query must remain JSON-free; the separate R1 importer owns the named import boundary. This preparation does not activate that query or claim global runtime JSON removal.

## Verification boundary

This is reference preparation only. The complete F query-reference liveness matrix passes 785 assertions with zero failures, OPEN prerequisites or runner exceptions, including active-job metadata, hash, JSON-text, independently established decoded fallback, and error ordering. Focused E and full F use the same frozen source. Failed earlier fixture attempts and the limited launcher-exit observation are retained in [the root results](../../reports/save-refactor/S06D2B1L1DR2_RESULTS.md). Independent high review accepts the reference preparation for local commit; this is not typed-query, caller, gameplay or performance acceptance.
