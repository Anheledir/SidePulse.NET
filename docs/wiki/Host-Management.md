# Host management

One shared host collects supported agent events and owns the selected output.
Start it before starting your agents. It uses current-user IPC, not a network
listener. The phone token remains in the native credential store or process
environment; it is never added to command arguments or logs.

```shell
spn host start --phone default
spn host status
spn host status --json
spn host logs --tail 30
spn host stop
```

Choose a target with `--phone`, `--device` or `--token-env`. `--dry-run` runs the
host without delivery. `host start` launches a detached process and waits for an
IPC readiness response. The executable directory is its working directory;
explicit USB paths are made absolute before starting. Use `--exe` when invoking
through `dotnet` rather than a published apphost. Starting again reports the
existing host and does not silently switch its target.

`host status` returns running state, PID, aggregate state and provider-specific
session snapshots. `host stop` requests shutdown over the same current-user IPC;
it never blindly kills a PID from a stale file. The host leaves the last LED
program in place. Stopping does not mark unfinished work complete. Sessions are
in memory only and begin unknown after restart.

For a foreground session:

```shell
spn host run --phone default
```

The earlier `spn host --phone default` shorthand remains supported.
Ctrl+C stops the foreground host. Upgrade by stopping the old host before
replacing binaries; older preview hosts do not implement the control protocol.
A process started from a terminal is detached on Unix. Windows launches it without
a console window. Background logs live under `host/host.log` in the SidePulse.NET
configuration directory, with rotation around 1 MiB and one previous file. Logs
contain state/count diagnostics, not prompts, tool arguments or credentials.
`host logs` reads the current log; `.previous` remains available for inspection.

Login startup registration and system service installation are not implemented
in this preview. `host start` starts a user process for the current login session.
Linux desktop/Keychain availability can change after logout or keyring locking;
check `doctor` and the host log if phone output becomes unavailable.

Tests exercise detached start, idempotent start, status snapshots, mixed-provider
hook delivery and graceful stop. Foreground tests also reject competing hosts
and verify restart after forced termination. These are simulated device tests,
not evidence of actual LED or phone receipt.

## Clearing abandoned sessions

`spn host reset` clears all tracked sessions and queues the Unknown
pattern. Use `--json` for a machine-readable snapshot. This explicitly discards
history; it does not mark tasks successful or stop agent processes. The next agent
event establishes fresh state. A stopped host returns exit code 1.

IPC messages and host snapshots now carry `ProtocolVersion: 1`. Unknown explicit
versions are rejected; legacy messages without the field are treated as v1.
This does not establish compatibility between arbitrary application versions:
stop the host before upgrades and run matching CLI/host binaries. Restart remains
Unknown with no restored session history; reset provides explicit recovery from
abandoned sessions without a timeout inventing successful completion.

## Manual output priority

A successful `state`, `write` or `animations apply` holds its target for five
seconds. CLI and host writes to the same resolved LED file or phone token
are serialized within the same SPN configuration directory. The host retains
the newest state during the hold and resumes with that state. It wakes up
when a manual command notifies it, or on its next output event if notification
cannot reach the host. A restart waits for new events and observes any
remaining hold. Failed sends and previews do not start a hold.

## Session retention and recovery

Idle, Done and Unknown sessions expire 30 minutes after the host last accepted
an event for them. The host uses elapsed time on the host and checks while
waiting for hooks. Provider timestamps still reject older events while a
session is tracked. An event received after eviction starts a new entry.

Working, Waiting and Error stay visible until their provider updates them or
you run `spn host reset`. A quiet agent may still be working or waiting for
you, so elapsed time alone does not mark it complete. If the host reaches
1,024 sessions, it evicts the oldest quiet entry first. When all entries
are active or unresolved, it keeps them and declines new session IDs until
capacity becomes available.

A restart starts with an empty snapshot and Unknown state, whether the host
stopped gracefully or crashed. The host waits for new events before sending
another LED program. Use `spn host reset` to clear abandoned entries and
explicitly display Unknown while the host is running.
