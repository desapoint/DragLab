# DragLab project instructions

These instructions apply to this repository and all its subdirectories.

## Scope and behavior

- Read `docs/objective.md`, `docs/IMPLEMENTATION_PHASES.md` and the current status/report before implementing the next increment. Preserve approved spontaneous requirements as well as the ordered phase plan.
- Work on one slice/subphase or requested change at a time. Keep a runnable checkpoint and do not silently advance later phases.
- For Slice 4, follow `docs/SLICE_4_PLAN.md`: deliver and locally commit one lettered phase, report its checks/build and interface review checklist, continue through the controls or phases explicitly requested by the user without an extra approval pause. Stop for validation only when the user explicitly requests a review gate or the next phase is outside the authorized scope. Track technical completion separately from user acceptance; passing automation is not visual acceptance.
- Slice 4 now uses user-directed control-sized checkpoints within each lettered phase. Complete and locally commit each button, slider or infrastructure step before proceeding. When the user requests several controls together, continue through that authorized batch without stopping after each control. Web mockups are historical references, not an approved design. Use the native presentation wherever implemented on desktop and mobile. Interface comparison is limited to explicit development fixtures. Implement the user's specified controls in order; do not infer authorization for unrelated later work.
- New interfaces follow `docs/NATIVE_UI_DESIGN.md`: grey/red styling, persistent top navigation, full-screen menus, unified tabbed Settings and flexible modal dialogs. New Settings edits must remain drafts until explicit Save/confirmation; no gesture auto-save or live application. Settings is the first replacement page, built one reviewed control at a time with only needed shared infrastructure.
- Reuse the current native palette, surfaces, sliders, number inputs, joined choices, switches and dialogs documented in `docs/NATIVE_UI_DESIGN.md`. No focus/active-element highlights or Tab/Shift+Tab navigation. Preserve mouse-down styling, hover shine and selected value/page states; numeric fields remain mouse-focusable and keyboard-editable. Do not create separate per-screen control themes.
- Prefer recognizable icons and info dialogs for secondary details; part summaries prioritize HP, torque, weight and durability with actual change effects. Use consistent responsive scaling/anchors across resolutions and window modes: top full-width navigation and a right-anchored Settings control filling the bar height. Preserve essential warnings and draft/input state during resizing.
- Use filled icons. Target clear 1080p and crisp 4K presentation; keep current windowed defaults and most logical element sizes, using anchors/reflow before scaling. Main navigation order is Garage, Build, Tuning, Race, Business, Data; reserve a future current-car inspection drawer button left of Settings. Do not implement the drawer or new bench navigation until requested; retain existing development tools. Linked design conversations are references, not blanket approval.
- Use the same authoritative simulation in races and the physical bench; experimental bench state must remain isolated from player assets and resources.
- Preserve held throttle across shifts, keyboard/slider ownership, installed hardware tuning permissions, explicit Apply/Revert, actual component identities, retained wear/faults/resources and recoverable saves. Do not fabricate missing OEM parts or heal condition during normalization.

## Required local Git workflow

- At the start of work, inspect `git status --short` and recent commits. Identify pre-existing user changes and preserve them.
- Every completed slice, subphase, implementation step and spontaneous user-requested change MUST be committed locally before moving to the next increment or reporting it complete. This includes bug fixes, data/calibration, documentation, tooling and repository-instruction changes.
- Make each commit a coherent, reviewable increment. Use descriptive messages, for example `feat(3e): add qualification events`, `fix(bench): retain throttle through shifts` or `docs: correct UTF-8 report encoding`. Use intermediate commits for substantial work when they form working checkpoints.
- Run checks appropriate to the change before committing. Record checks actually run and material limits in the commit body or relevant phase report. Documentation/repository-only changes need appropriate static checks, not an unnecessary full Unity simulation rerun. Do not label failing or unfinished work as a completed checkpoint.
- Stage explicit paths belonging to the current change, including corresponding tests, data, documentation and Unity `.meta` files. Inspect the staged diff/stat and run `git diff --cached --check`. Avoid blanket staging that sweeps in unrelated user changes.
- After committing, verify the commit and worktree status. Mention the commit hash in the completion response. If only unrelated user changes remain, identify them without modifying or committing them.
- The initial repository commit records the actual current baseline through 3D, including the documentation encoding correction. Do not invent separate historical slice commits for work predating Git.
- Keep history additive. Do not amend, reset, rebase, force-push or discard unrelated changes without explicit user authorization. This repository is local; configure a remote or publish/push only when requested.

## Tracked files and local artifacts

- The root `.rgignore` governs repository discovery for agents, scripts and tests, including source inventories and test fixture discovery. Run `rg` or `rg --files` from the repository root with the narrowest relevant source paths and keep inherited ignore rules enabled. Start discovery from a searchable parent, since explicitly passing an ignored directory can bypass its exclusion. Avoid ignore-bypassing flags such as `-u` and `--no-ignore`. Recursive PowerShell, Python and .NET walks do not read `.rgignore` and must not be used for repository discovery.
- Put new test artifacts in a dedicated output directory and register it in `.rgignore` before running the test. The batch runner keeps manifests, results and logs together under `reports/validation-batches/<run>/` and prints the report path for direct access. Use directory rules to prune outputs before traversal. Keep tracked source, tools, review evidence and required fixtures searchable in mixed directories. When changing `.rgignore`, verify tracked paths with `rg --files --hidden` and verify directory pruning with `rg --files --debug` from a searchable parent.
- For generated test inputs and evidence, use the exact path printed by the runner, its manifest or its named status file. Test tools that need historical artifacts must take explicit run paths or run names and scope any enumeration to those runs. While a performance test is collecting timings, pause unrelated searches, builds and other disk-heavy work, including work delegated to subagents.
- Track `Game/Assets` with its metadata, `Game/Packages`, `Game/ProjectSettings`, current source art, development/test tools, design documents and concise review reports/matrices.
- Unity already uses Force Text serialization and Visible Meta Files. Preserve those settings and stable GUIDs; include the matching metadata when adding, renaming or deleting an asset.
- Keep Unity caches, IDE-generated files, `Game/Builds`, raw screenshots/audio/logs, generated save fixtures and checkpoint ZIPs out of Git. Leave these local files intact.
- The static `reports/phases/2a/before/legacy-earned-profile-v1.json` fixture is required by migration verification and must remain tracked. New required fixtures must be explicitly versioned rather than relying on ignored generated output.
- Preserve existing phase archives. Update concise reports alongside implementation and state clearly which gates were rerun versus retained historical baselines.

## Text encoding

- Read and write text with an explicit UTF-8 encoding. In Python use `encoding="utf-8-sig"` to read existing files with optional BOM and `encoding="utf-8"` or `"utf-8-sig"` to write intentionally. In PowerShell specify UTF-8 explicitly.
- Never rely on Windows default code-page decoding. Check edited Unicode text for garbled punctuation before committing. Respect `.gitattributes` for text line endings and binary assets.
