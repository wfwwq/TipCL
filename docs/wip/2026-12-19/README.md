# Unfinished TipCL source snapshots — 2026-12-19

These are unapplied source patches for handoff. They are not used by the build, packager, or runtime. Do not apply them to the working branch as a batch.

| Draft | Starting point | Outstanding work |
| --- | --- | --- |
| E01 market discovery | `2f7d69f` experiment baseline | The 54-binding candidate does not match the existing 53-binding release check. Rebase and validate the intended package contract before integration. |
| S11 owned storage cleaner | `2f7d69f` | The retry-only UI fix already shipped separately. Rebase the remaining cleaner change and verify that review and execution stay bound to the same managed files before enabling deletion. |
| D16 export recipe | `765ecdd` source baseline | The folder recipe has managed API evidence but not the corresponding normal installed-content selection UI or native validation. The separate V2 follow-up is based on the D16 draft postimages and was not validated as a complete candidate. |

No draft is a completed strict acceptance item. The integrated branch changes are separate from these snapshots.
