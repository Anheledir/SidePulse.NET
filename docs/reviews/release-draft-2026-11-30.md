# Beta 2 draft audit — 2026-11-30

Issue #57 records an extra draft for `v0.1.0-beta.2`.

| Release | ID | State | Target |
|---|---|---|---|
| Beta 1 | 422776643 | Published, preserved | f02d61a9607a4105b5d510d7bff391c0e5177316 |
| Beta 2 | 422825899 | Published, preserved | b5982f259ac2818f3fb39038c6809d1c191969ca |
| Extra Beta 2 | 424050144 | Unpublished, retained | b5982f259ac2818f3fb39038c6809d1c191969ca |

The extra draft and its seven assets were created by `github-actions[bot]`. Assets
were uploaded on 2026-10-26 at 09:24 UTC. The successful tag-push Prepare release
[run 40298814975](https://github.com/Anheledir/SidePulse.NET/actions/runs/40298814975)
started at 09:20 UTC at the same target commit. The old workflow unconditionally
ran `gh release create --draft` and used a per-ref concurrency key, allowing repeat
or tag/dispatch preparation to produce another draft.

Both beta.2 records have six archives plus `SHA256SUMS`, but all seven GitHub asset
digests differ. Equal target commits do not establish byte-identical artifacts.
The draft was therefore retained as unpublished evidence. No release, asset or tag
was deleted, replaced, renamed or published during this work. This is a deliberate
retention decision, not a claim that the duplicate was removed.

The revised workflow refuses this published version even when a same-tag draft
exists. A read-only live preflight against beta.2 confirmed the refusal. Future
preparation uses a shared concurrency group, recorded provenance, immutable asset
checks and original-run artifact resumption. No live release was created to test
those mutation paths; deterministic API-contract tests cover them.
