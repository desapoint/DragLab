# S06D2B1 no-wear cart inspection

The typed physical query can produce owned Current and Planned no-wear inspections on request. The normal result and Apply effects retain actual condition and identities. This capability is dormant pending coordinated caller conversion. [Contract and caller manifest](../../docs/save-refactor/S06D2B1_CALLER_PHYSICAL_MANIFEST.md).

## Focused verification

Unity `6000.6.4f1` ran `DragLab.Runtime.CartPreviewCharacterizationChecks.RunCartHealthyInspection` in `diagnostic-focused1-20261110-203823361`. The process exited 0 with **68 passing assertions and zero failures**. There were no open prerequisites or runner exceptions. All 2,187 frozen source hashes matched after execution.

- Current-only, Planned-only and simultaneous actual/no-wear queries matched an independent reset on isolated fixtures, using the frozen legacy cart operation for the planned input. The checker compares curves, performance scalars, warnings and probes against raw authoritative inspection values.
- Actual tire wear remained distinct. The worn fixtures included independent tire condition, a valve-spring fault and low retained oil/coolant. Owner values, object references and market/catalogue indexes matched after the measured candidate calls. The probes observed zero runtime JSON calls or physical identity allocation.
- Ordered distinct and duplicate targets, defensive result arrays, optional calculation/probe dispatch and empty/null target shapes passed. A real engine detachment retained its warning and skipped the driving probe. Missing members, invalid original pack condition and an ordered Apply failure suppressed the no-wear output. TotalOnly and FeeOnly rejected no-wear output requests.

The trace SHA-256 is `C8FD9A47B8AC80D0C37A8928526BC955D8343744C27A9C20C7BA806FF8787C6C`. The source manifest SHA-256 is `93B86AE260A9D9449B82E929E8CA14E66416DD15B7AD9CF47970E24952F9633D`.

## Full cart-query regression

`DragLab.Runtime.CartPreviewCharacterizationChecks.RunOrderedCartQuery` completed in `diagnostic-full1-20261110-203941106`. Unity exited 0 after **6,032 passing assertions and zero failures**, with no open prerequisites or runner exceptions. All 29 historical preview cases ran, including ordered rows, reservation and validation paths. The full-run source manifest matches the focused one and all 2,187 hashes matched after execution. The full trace SHA-256 is `3FDEBF7FC019B26D5BFC7710C86B80D5DC619BAE90A36C68311AEB47E7BF5C4B`.

## Windows development build

`DragLab.Editor.PlayerBuild.BuildPlayerOnly` completed in `diagnostic-windows1-20261110-212319012`. Unity reported `Build Finished, Result: Success` and `DRAGLAB BUILD SUCCESS` and exited 0. The manifest matched both test runs and all 2,187 source hashes matched after the build.

| Output | SHA-256 |
| --- | --- |
| `Game/Builds/Windows/DragLab.exe` | `437691663C5FB21231524F4886E60A10B1841F13E42FBBC93EE39FBD827930CD` |
| `Game/Builds/Windows/DragLab_Data/Managed/Assembly-CSharp.dll` | `9FD23EC6A305BF3E911C6DF3D38A961F50EF23E05571CA47AE39450F88BDA9DB` |

## Independent review and remaining gates

Luna-high approved the exact scoped source, independent oracle, passing traces and Windows artifacts. Baseline comparison shows only the five authorized domain files and new Editor checker and metadata in the frozen source delta. The legacy cart oracle, its metadata and the live cart entry points are unchanged.

The focused checker compares the no-wear values field by field. With both views requested it checks output presence and that ordinary Current still shows tire wear. The full regression covers the prior ordinary query flags. Live caller conversion, native and F8 interface verification, Android and the end-to-end frame gate remain pending.
