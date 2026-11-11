# S06D2B1 typed engine-workshop preview

Baseline `cb55eba`. The typed workshop preview validates a nonempty cart against the selected car with the workshop's existing Total rules. It replays the cart and the requested engine swap in a private working set, preserving the destination, assembly identities, wear, tune and fluid state. It returns owned inspection, stats and readiness values for the detail and swap views. [Contract](../../docs/save-refactor/S06D2B1_CALLER_ENGINE_CONTRACT.md).

## Verification

| Gate | Status | Exact run |
| --- | --- | --- |
| Focused workshop parity | 382 passed, zero failed, no OPEN or runner exceptions, process exit 0 | Unity PID `40200`, `diagnostic-focused4-20261111-073331128` |
| Existing whole-engine move regressions | 473 passed, zero failed, no OPEN or runner exceptions, process exit 0 | Unity PID `4792`, `diagnostic-engine-move-regression-20261111-123853033` |
| Existing block preparation checks after shared replay helper rename | 357 passed, zero failed, no OPEN or runner exceptions, process exit 0 | Unity PID `5340`, `diagnostic-block-regression-20261111-124423499` |
| Windows development player | Build succeeded, process exit 0 | Unity PID `39636`, `diagnostic-windows-20261111-124731665` |

Raw run artifacts are local under `reports/save-refactor/S06D2B1ENGINE/`. All 2,199 tracked baseline paths matched the previous verified Windows source before implementation. All four final runs used the same 2,205-path manifest with SHA-256 `4808D53BC76BC7FF62DB992144A6E64E69D8D94C5BB762A78BA12CAC8F926265` and exited with zero source mismatches. The workshop, whole-engine and block trace hashes are `44C589B2DA151F62908B4483C4C124F59AABB18CD1D0FFFFA96887A4C5CA172E`, `9C683623EB806BAA98D85EEA34BB9852694C8878969236BBF1B11BB9AF082F46` and `C06073C118772B18AD6AC7FB76E83C36C84830E40E3353F8C535A1CA8C4DB0F1`, respectively.

The Windows build wrote `Game/Builds/Windows/DragLab_Data/Managed/Assembly-CSharp.dll` with SHA-256 `7A39057C0E5963F471EF8A5B715B75E2E0BABAF0C8E4DE754223D630720AFF9F`. The binary includes `PreviewEngineWorkshop` and excludes the frozen reference and Editor checker.

The first verification exposed a test enum name error. The next check stopped on a fixture that treated an empty engine ID as an attached engine. The subsequent run exercised the full sequence and found one legacy encoding difference across the condition comparisons. JSON turns an unset optional `EngineElement.definitionId` into an empty string. The final checker compares that representation only at the frozen oracle boundary and separately compares each typed member to the original owner without any such conversion.

The ordered cart fixture detaches the occupied chassis, attaches the incoming assembly and fits an actual loose piston set. Reversing the first two rows fails at Total with the original occupied-chassis error. Other fixtures exercise an exact market hold, a different cart owner and swap target, a compatible empty chassis, incomplete-engine readiness, authored mount and workshop guards, malformed rows and no-target precedence. The checks verify defensive output, owner state, observed JSON calls, gameplay identities and Unity RNG.

Independent Luna-high approved the implementation, focused and regression evidence, source integrity and Windows build for local commit. The candidate remains dormant pending coordinated native and F8 activation. The native checkout quote, durable swap, clone-backed direct action preflights and market engine purchasing remain on their existing paths. The broader S06 recovery and packaged frame timing gates remain open.
