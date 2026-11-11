# S06D2B1 owned stats and dyno values

The typed cart query now captures the resolved redline and optional owned stat rows. Current and Proposed rows use the same detached inspections that supply the ordinary typed previews. The four existing rule files moved to Domain with their metadata GUIDs preserved. [Contract](../../docs/save-refactor/S06D2B1_CALLER_STATS_CONTRACT.md).

## Focused Unity verification

`DragLab.Runtime.CartPreviewCharacterizationChecks.RunCartStatPresentation` exited 0 in `diagnostic-focused3-20261111-012859596`, with **16,047 passing assertions and zero failures**. All 2,193 frozen source hashes matched. The source manifest SHA-256 is `937F6CE85516748CC6ADFC875D9D2A29E772E22A05574111B12AC61CBB8A40A6`. The trace SHA-256 is `CBEDF8D12979CD736276B08B6FDF3116A2EFB44C19946FC5FA899B6C7FF93433`.

- The ordered group and row projections matched the frozen rule source, including the comparison of authored vehicles with different gear and exhaust counts, relevant part groups, pending and completed warnings, metric and imperial values, and `fr-FR` formatting. The separately named Editor reference was derived from the four `86dd41f` rule bodies with the old failed-part predicate copied literally. Its SHA-256 is `46A71B7B522F760208AB79829128B6DC36CD217AC9FEAA76AEEF1FD57DD65B85`. Each moved `.meta` matched the pre-edit file byte for byte.
- The actual and no-wear previews matched independent raw Current and Planned inspections including resolved redlines. A worn intake replacement changed its displayed condition. The original fitted identity and wear were retained, and requesting stats alongside four inspection types for two targets still performed only the eight requested calculations and probes. The query observed zero runtime JSON calls or physical identity allocation. No new mutable graph or delegates appeared in the owned stat results.
- The first diagnostic stopped at an Editor checker compile error. The second reached runtime and failed a test that expected the replacement of a fresh intake with the same specification to affect a displayed stat. The final fixture uses a real worn intake and checks the exact condition change. Both diagnostic runs retained all frozen source hashes.

The first Editor capture of all six stat views took **72.992 ms** on an already-calculated comparison. This is a single projection sample, separate from packaged input and frame timing. The actual requested views and end-to-end native and Android frame timings still need measurement during activation.

## Existing stat rules and Windows development build

`DragLab.Runtime.CartPreviewCharacterizationChecks.RunExistingInspectionStatRules` exited 0 in `diagnostic-rules1-20261111-013009064`. The stat-help and affected-category regressions passed **2,020 assertions** using 52 authored vehicle definitions. Its trace SHA-256 is `EA20A36AE1DC8586F3DE108FC2CEE36334800C2DE44FB679C9DDC3607198C9F6`.

`DragLab.Editor.PlayerBuild.BuildPlayerOnly` exited 0 in `diagnostic-windows1-20261111-013238015` with `Build Finished, Result: Success` and `DRAGLAB BUILD SUCCESS`. Both runs matched all 2,193 files and used the same frozen manifest as the focused test.

| Build output | SHA-256 |
| --- | --- |
| `Game/Builds/Windows/DragLab.exe` | `437691663C5FB21231524F4886E60A10B1841F13E42FBBC93EE39FBD827930CD` |
| `Game/Builds/Windows/DragLab_Data/Managed/Assembly-CSharp.dll` | `CD184C1FF88C6712210EA1018ED950D094641EF54217799307F0AC7E4BB8A49A` |

## Full ordered cart regression

`DragLab.Runtime.CartPreviewCharacterizationChecks.RunOrderedCartQuery` exited 0 in `diagnostic-full1-20261111-034254689` with **6,032 passing assertions and zero failures**. All 29 historical preview cases ran. There were no open prerequisites or runner or callback exceptions. Its manifest matched the focused run, and all 2,193 source hashes matched after execution. The trace SHA-256 is `D75E025CD518C701CD1556088C3304044CC97097727249BD63882BCE18CD2ED3`.

## Independent review

The staged check identified trailing whitespace and an extra blank line in the Editor checker's `.meta`. The trim retained every metadata field and the GUID. The resulting manifest changed only that one file. Focused verification reran in `diagnostic-focused4-20261111-042949460` and exited 0 with **16,047 passing assertions** and no failures or post-run mismatches. The manifest SHA-256 is `7F8A7D18E3D2BFAD5C43B8D766E45D2FF0199FC91B10B1360A14CD481B3F05FA`. The trace SHA-256 is `1C33EBD33D1C02A86701B6245861C6F1ACB23A7A1D787ED180EE65728A4F2A8F`. The corresponding Editor sample for all six views was **74.705 ms**.

Luna-high approved the source, frozen oracle, stats checks, full regression and Windows build for the local checkpoint. The reviewer confirmed that the Editor metadata trim preserves the compiled source used for the broader runs. Live caller conversion, native and F8 interface verification, and the Windows and Android frame gate remain pending.
