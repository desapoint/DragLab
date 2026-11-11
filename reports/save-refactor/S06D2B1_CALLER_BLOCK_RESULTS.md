# S06D2B1 typed block preparation

Baseline `84fe9f2`. The typed planner keeps the retained cart rows in order and applies them with the replacement block before it selects supporting parts. Reuse, Manual and OEM share the legacy choice and validation rules. The complete draft is priced on the original owner and replayed in a separate private working set. The result owns its rows, choices, physical and no-wear inspections and Tuning Summary. The synchronous candidate reads the original owner for the actual installed and loose identities. [Contract](../../docs/save-refactor/S06D2B1_CALLER_BLOCK_CONTRACT.md).

## Verification

| Gate | Result | Exact run |
| --- | --- | --- |
| Focused block preparation | 357 passed, zero failed, no OPEN or runner exceptions, process exit 0 | Unity PID `41560`, `diagnostic-focused5-20261111-063354486` |
| Existing ordered-cart block and duplicate-row regressions | 276 passed, zero failed, no OPEN or runner exceptions, process exit 0 | Unity PID `17688`, `diagnostic-cart-regression-20261111-063719925` |
| Windows development player | Build succeeded, process exit 0 | Unity PID `13916`, `diagnostic-windows-20261111-064341287` |

The focused trace SHA-256 is `B89EF1A843BAD4BB589631DE8343A572B501F1617EE60F99ECE3B6CF36EB8BC2`. The existing cart regression trace SHA-256 is `1B1107B90CFC4CE7F2230F9AC95231D5A7A1C4CC01D6198B39462FA1A5783B3B`. The final source manifest hashes 2,199 Game and tool paths and has SHA-256 `959B7A1C825CF1EDA6882D406964B9788BB9C0D663ECE023E76D13781C7E5894`. Both checks and the Windows build used this manifest and exited with zero source mismatches. The broader 6,032-assertion suite was last run on the preceding stats checkpoint. Raw run artifacts remain local in `reports/save-refactor/S06D2B1BLOCK/`.

The Windows build wrote a new `Game/Builds/Windows/DragLab_Data/Managed/Assembly-CSharp.dll` with SHA-256 `92C61E346B059EC7DDB7305FC6A82B0ACFF052739510BF9BDF289BA6BDF6B36C`. The assembly contains `PrepareBlock` and excludes the Editor-only reference and checker entry point. Unity reused the native `DragLab.exe` stub.

The focused checks use a separately named Editor-only reference pinned to `84fe9f2`. They compare exact order, quote, choices, error precedence, output presence, inspection values and Tuning Summary. The authored V8 EFI conversion makes the previously optional and absent Controls required, while the carbureted control omits that choice. A matching cart hold covers one block and the second incurs express delivery. Moved, used and reused parts retain their persisted IDs, exact wear, history and member values in the proposed build. Each measured candidate preserves borrowed state, references and RNG, with zero observed JSON calls and zero gameplay identity allocations. The typed source and scoped helpers were reviewed separately from the JSON-call instrumentation.

The first run caught a test-only binding property mistake. The next run found the chosen seed had no used block fixture, addressed by the authored stock generator. The third run found a difference in the exact null-row exception message. The planner now follows the old field access order and normalizes copied null position lists to empty. Focused4 passed all 351 assertions. Focused5 added six direct part-identity and condition assertions with unchanged production source.

Independent Luna-high review approved the final source, focused and affected regression reports, source manifests and packaged Windows build for local commit. Live native and F8 caller activation, Android and frame timing remain part of the caller activation checkpoint. Whole-application JSON manipulation and full-profile save cloning remain open.
