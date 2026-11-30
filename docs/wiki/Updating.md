# Checking and installing updates

```sh
spn update
spn update check --json
spn update check --prerelease
spn update install --prerelease --dry-run
spn host stop
spn update install --prerelease
spn update status --json
spn host start --phone default
```

A bare `update` checks the stable channel in scripts. In a terminal, Check and Install
offer a choice of release channel, with previews listed first in beta builds.
Checks use GitHub public releases without an account/token. Stable releases are
the default. `--prerelease` includes published prereleases and selects the highest
semantic version. Drafts, tags without releases and Actions artifacts are excluded.
A prerelease lookup is bounded to 1,000 releases; rate limits fail with a concise
error. Equal/older versions never downgrade an installation. Missing release assets
or checksums prevent installation. No published release is a normal check result.

Installation is explicit. The updater chooses the current process architecture
(x64/ARM64), downloads the matching ZIP/tar.gz and `SHA256SUMS`, verifies SHA-256
before extraction and additionally checks GitHub asset digests when supplied.
It verifies a version/runtime/file-hash manifest and rejects archive traversal,
links, duplicate files, special entries and excessive sizes. Checksums establish
integrity against the published release metadata; they are not independent code
signatures or protection against a compromised publisher account.

## Replacement and recovery

Self-update requires a self-contained distribution containing `sidepulse-install.json`.
Source builds, framework-dependent binaries, older previews without that manifest,
modified application files and symlinked installations require manual installation.
Beta 2 adds single-file manifest format 2, with exactly one owned executable.
It also reads legacy format-1 directory packages. Beta 1's updater cannot read the
new format: download the new executable and use `spn install` to adopt/upgrade the
owned installation, or install into a separate directory. Stop the host first.
Alpha still requires the manual rename transition described in beta 1's notes.
The install directory and its parent must be writable; the updater
never elevates privileges. Package-manager installations should use that manager.

Run the command from outside the installation directory. Stop the agent host and
other processes using the installation first. The updater
does not kill processes or change startup registration. Downloading/staging leaves
the current installation intact. A helper copied outside the installation waits
for the calling process to exit, replaces the whole application directory, and
runs the new executable's version check. A failed replacement/probe attempts to
restore the original directory. A per-installation lock prevents concurrent swaps.

`update install` returning success means **scheduled**, not already installed.
Run `update status` after it exits; wait for `installed` before restarting the host
with its previous target/profile options. Failure/recovery states return exit 1.
The JSON receipt includes target, backup, workspace and state. If interrupted,
status may remain scheduled/applying. Inspect those paths before manual recovery;
never delete the only intact backup. Updating is not a crash-atomic transaction
across the two directory renames. A power failure between them may require restoring
the backup directory manually before the CLI can run again.

Unknown user-added files are copied into the new directory unless they collide
with a new application-owned file. Existing directory access permissions and access
permissions on user-added files are preserved. Preparation records content and access
permission fingerprints of the current and staged trees, including empty directories.
Apply checks both again under the update lock before renaming anything. Additions,
equal-size edits, deletions, permission changes or altered staged copies refuse the
swap and preserve the current directory; stop writers and prepare again. Plans from
older versions without fingerprints are refused rather than assumed safe.

The helper checks again after moving the old directory to its backup and after the
startup probe. Detected changes during that interval trigger rollback. A modified
replacement is retained under `workspace/failed-package`; edits there are not silently
merged into the restored installation. Writers must remain stopped throughout the
transaction: file fingerprints cannot freeze arbitrary external processes or their
already-open handles. Inspect both retained trees after a failure.
Phone links, profiles and hooks normally live outside it and are not changed.
The complete old installation and temporary download/helper workspace are retained
for recovery. Once installation is confirmed and no helper is running, these
paths may be removed manually to reclaim space. Failed updates preserve evidence.

## Publishing

The Prepare release workflow accepts matching `vVERSION` tags or manual dispatch on
`main`. The project version and matching `docs/releases/VERSION.md` are required.
It builds/tests all three native platforms and verifies all six runtime archives.
**Publication stays manual:** preparation creates an unpublished draft; it never
publishes a release or rewrites an existing tag.

All preparation runs share one non-cancelling concurrency group, including tag and
manual-dispatch runs. Preflight refuses any already-published version before building,
even if an extra draft has the same tag. Use a new project version and matching notes.
An existing draft must match its commit, notes, prerelease flag and recorded asset
inventory. Complete drafts are reused without rebuilding or replacing anything.
Partial drafts resume only missing uploads from their original workflow artifacts;
accepted uploads are reconciled by SHA-256/size instead of replayed or overwritten.
If those artifacts expired, preserve/review the draft and choose a new version rather
than mixing rebuilt binaries into it. Conflicting metadata/assets or multiple drafts
are refused. Do not publish manually while a preparation workflow is still running;
GitHub does not offer an atomic draft-state condition on an asset upload.

The hidden release-plan comment records the originating run, commit and seven asset
digests. Do not edit it during preparation. Legacy drafts without that provenance
require explicit review. The existing extra beta.2 draft was inspected and retained
because its archive hashes differ from the published beta.2; see
[the audit](../reviews/release-draft-2026-11-30.md). Neither public beta nor its assets
or tags were changed.

`update status --json` always exposes the same lower-camel-case fields: `state`,
`version`, `target`, `backup`, `workspace`, `error`, and `receipt`. Missing values
are null; no receipt gives state `none`. Scripts should inspect `state` rather
than infer completion from an install command returning successfully.
