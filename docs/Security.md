# Stage 1 security review

The runtime has no HTTP, remote telemetry, cloud inference, or log upload integration in the reviewed production code. Package restore and dependency auditing are development-time network operations.

| Severity | Finding and remediation | Verification |
| --- | --- | --- |
| Medium | Configuration previously parsed unbounded files. The loader now rejects files over 1 MiB, limits JSON depth, and preserves oversized files. | Oversized-file regression and existing validation/recovery tests |
| Medium | Settings paths did not consistently reject reparse points. The loader and lock acquisition now check the primary, backup, lock, and ancestor paths. | Source review. Junction and same-user race behavior remain environment-dependent |
| Low | File logging health previously reported Active on sink creation. It now requires evidence of nonzero file length after an accepted event. | Isolated log persistence and cleanup tests |
| Informational | IPC accepts only a bounded, versioned activation message. The mutex and pipe names are user/session scoped. The named pipe checks the current user and Windows elevation level. | Same-user activation, malformed input, cancellation, and ownership tests. A separate Windows user and elevated/unelevated matrix are pending |

The review found no confirmed Critical or High defects in its scope. The direct and transitive NuGet audit completed with no known advisory warnings using the configured NuGet advisory data. This applies to the audited dependency graph and advisory snapshot.

The logging allowlist excludes user messages, raw exception text, clipboard contents, paths, and arbitrary framework properties. Diagnostic summaries omit private paths. Logs remain ordinary local files under the current user's filesystem permissions.

Reparse checks are path-based and do not protect against every concurrent namespace change by another process running with the same permissions. Local installation folders, user config directories, and the current-user Run key remain within the Windows user trust boundary. Startup registration checks deployment path and reports rollback failures. Real registration and sign-in were outside automated verification.

- [Microsoft documentation for named-pipe current-user behavior](https://learn.microsoft.com/dotnet/api/system.io.pipes.pipeoptions)
- [Microsoft documentation for NuGet Audit](https://learn.microsoft.com/nuget/concepts/auditing-packages)
