# S06D2B1 standalone inventory prices

The standalone typed read captures loose part and unit sale prices for a fixed buyer and caller-supplied clock. It returns ordered prices and error values and releases the scoped owner reader before returning. The live legacy delegate and all cart callers retain their current entry points. [Exact contract](../../docs/save-refactor/S06D2B1_CALLER_PRICE_CONTRACT.md).

## Diagnostics before the final run

- `diagnostic-price1-20261110-201245123` exited 1 at compilation with a missing namespace in the Editor-only checker. The checker also compared a value-type row to `null`. No assertions ran.
- `diagnostic-price2-20261110-201605562` compiled and exited 1 after two fixture failures. The checker used a raw loose tire purchase before the legacy transaction's after-operation normalization. The resulting tire pack had no four-member array and failed the fixture's ownership prerequisite. The final fixture detaches the normalized car's actual tires and wheels, preserving each member and its condition. It separately acquires individual tires and wheels through the ordinary unit operation. This leaves the existing tire creation and transaction behavior intact. A later direct checkout conversion must prepare complete newly purchased tire packs explicitly.
- Each failed run reported zero differences across all 2,185 frozen project/tool files. Runtime assertions, build and final review evidence are recorded below only for the exact final source.

## Final Unity verification

`diagnostic-price3-20261110-201728515` exited 0 with **284 passing assertions, zero failures, zero OPEN fixtures and no runner exception**. The report's SHA-256 is `4C52A2AFC4C6C1E1B5E739584CD2D70E5A08C6588B1B97766E9D3FA335BD8097`. All 2,185 frozen project and tool hashes matched after execution. The source manifest SHA-256 is `3605BEB5A9C7F56BC5A90F27970A94299E37D71F89ECCE9AF382CF9C11984C8A`.

- The frozen standalone valuation oracle matched successful prices for an ordinary part, complete tire and wheel sets, and two individual members of each. Duplicate order, missing/null/empty asset IDs, invalid time/buyer, installed asset rejection, request and reservation guard precedence, empty requests and both row-error modes passed.
- A cold tire set remained cold after pricing. Owner and catalogue values, indexes and references were stable. The measured capture made zero observed JSON calls or identity allocations, left Unity RNG state intact, and returned fresh prices after a same-revision condition edit.
- A real active business reservation matched the frozen price for an unrelated loose part and the rejection for an installed reserved item. Removing the imported context produced a common error with zero rows. The existing L1D lazy sale-validation, cold-tire and business-context suites also passed. Fixture import and the frozen legacy oracle remain separate from the measured candidate calls.

## Windows development player

`diagnostic-windows1-20261110-202406733` ran `DragLab.Editor.PlayerBuild.BuildPlayerOnly` and exited 0. Unity reported `Build Finished, Result: Success` and `DRAGLAB BUILD SUCCESS`. Its frozen manifest was byte-identical to the test manifest. All 2,185 source hashes matched after the build.

| Output | SHA-256 |
| --- | --- |
| `Game/Builds/Windows/DragLab.exe` | `437691663C5FB21231524F4886E60A10B1841F13E42FBBC93EE39FBD827930CD` |
| `Game/Builds/Windows/DragLab_Data/Managed/Assembly-CSharp.dll` | `64BBCBBBFAB3FDDD436916348B5DDBA79892B78DA118198AC1A811E94F00ED1A` |

Independent Luna-high reviewed the implementation, frozen oracle independence, final fixture, test results, identical manifests and build artifacts. The reviewer approved the local checkpoint. The reserved installed item in the control fails at loose-asset eligibility. Matching and missing imported job context are both tested on the standalone entry point.

Native and desktop F8 callers still use the legacy paths. The caller cutover, end-to-end frame and Android gates remain pending. This checkpoint does not establish the final application-wide runtime JSON and full-profile save-clone requirements.
