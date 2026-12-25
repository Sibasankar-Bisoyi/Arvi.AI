# Database management

Data & Storage is part of Settings. It provides local database health, counts, integrity verification, manual backup, backup history, confirmed deletion, confirmed restore, automatic scheduling preferences, and folder actions. Restore intentionally completes during the next application launch, which reloads settings and conversations through the normal startup sequence.

## Backup storage and publication

Backups are under `%LOCALAPPDATA%\Arvi.AI\Backups`. Final names follow `arvi-{Kind}-{UTC timestamp}-{GUID}.db`. The adjacent `.db.json` catalog entry contains the backup identifier, type, filename, UTC time, bytes, SHA-256, application version, applied migrations, integrity result and execution duration.

The service uses Microsoft.Data.Sqlite's online backup API to snapshot committed SQLite data, including WAL contents, into a staging file. It checks integrity, foreign keys and migration compatibility, computes the checksum, flushes the file, renames it, and publishes metadata by a temporary file and atomic rename. Unfinished staging files remain unselectable. A completed orphan snapshot can reconstruct its missing catalog entry after inspection and hashing. Reconstructed application version and original duration are reported as Unknown and zero. Invalid metadata and invalid orphan files remain excluded.

Manual, pre-migration, pre-restore and recovery artifacts remain available until deliberately managed. Automatic backup defaults are enabled, every 24 hours, keeping seven successful automatic snapshots. A persisted policy file sits beside the active database. The scheduler runs after application readiness and checks hourly while the application is running. Restart scheduling uses the newest verified catalog time. Retention occurs only after a new snapshot has passed verification. Manual snapshots are preserved.

## Coordination

Each EF connection acquires a shared operating-system file handle on `arvi.db.maintenance` until close or disposal. Readers can run concurrently. Exclusive initialization, backup, restore staging and policy updates wait for those handles to close. Another cooperating process uses the same lock path. Acquisition is cancellable and bounded to 35 seconds. SQLite command timeouts continue to bound busy/locked retries. Restore and migration journals block new runtime connections until recovery finishes.

Before replacement, startup clears the current process's connection pool and confirms exclusive access to the original file. An idle pool or external tool in another process may cause restore to remain pending. Close that process and restart Arvi.AI. This behavior preserves data while physical file ownership remains uncertain. Filesystem races caused by a process with the same user permissions remain outside the path-based guarantees.

## Restore workflow

1. Select a managed backup or an explicit local external file, and confirm replacement of current data.
2. Validate the input, inspect integrity and relationships, and reject unknown or newer migration histories.
3. Check free disk space and create a staged snapshot. Migrate a compatible older staged copy. A migration lock can be cleared only on this private staged file.
4. Verify the stage and create a verified pre-restore backup of a readable current database.
5. Persist a restore journal with a staged-file checksum, then block database access. The UI asks the user to exit and reopen.
6. On startup under exclusive ownership, verify the stage, clear local pools and check physical file ownership. Preserve original database and sidecars. Replace the database atomically and verify the result.
7. Archive the original files with a recovery identifier and finish normal initialization. If verification fails after replacement, put the original back and keep the failed replacement and rollback journal for review.

An interrupted replacement can be recognized from the staged checksum even if the next journal update did not complete. A corrupt original is retained as recovery artifacts. Restore can be prepared from backup history while normal repositories are blocked. A rollback failure leaves its files and journal in place and prevents normal database access. Power loss and storage hardware failures can still interrupt writes.

## Migration recovery

Existing databases with pending migrations require a verified pre-migration backup. Failure to create it stops migration. A separate migration journal records the backup ID before applying schema changes. Startup rejects unsupported histories before changing journal mode or applying migrations. Successful migration passes history and integrity checks before the journal is removed.

A failed or interrupted migration retains its journal, failed database state and verified backup. Subsequent launches enter RecoveryRequired instead of repeatedly migrating. Use Data & Storage to restore the pre-migration backup. The restored private copy is migrated and verified before publication. An initial empty database that encountered only a lock can retry after proving it contains no business or migration history tables.

## Recovery instructions

Exit all Arvi.AI processes before manually inspecting management files. Preserve the database, WAL, SHM, journals and backups together. Prefer the Data & Storage restore workflow. If a restore remains pending because an external application holds the database, close that application and launch Arvi.AI again. A RolledBack journal preserves the restored original and allows another explicit backup selection. For unrecognized or damaged journals, retain every artifact and obtain technical review instead of deleting migration locks or recreating the database.

## Security and limits

All operations are local. Paths, ancestor directories, SQLite sidecars and metadata files are checked for reparse points. Catalog paths must remain in the managed directory and match recognized names. Integrity and SHA-256 detect corruption relative to the supplied catalog; they do not authenticate an external source. Treat external SQLite files as untrusted, and use a known source. Standard SQLite files and backups have no encryption or automatic forensic erasure guarantee.

The backup API is synchronous and can block writers during its native call. Cancellation is checked at operation boundaries and before publication. Native calls already executing may outlive the application cleanup timeout. The scheduler and UI operation tasks are observed and cancellation is requested at shutdown.

The UI saves automatic backup policy through its dedicated Save backup policy action. Other preferences keep the existing Settings Save/Cancel workflow. Independent policy storage keeps backup control available when the main database cannot be read.

No schema migration was needed for management metadata. EF tooling, business schema and application version remain at the existing versions.

