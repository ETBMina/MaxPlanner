# ADR 0015: Backup and restore protocol

- **Status:** Accepted
- **Requirements:** T-09, AC-15

## Decision
**Backup**
- The SQLite online backup API copies `data.db` into `backups/<yyyyMMddTHHmmssZ>-<kind>/`, together with `configuration.json` and `manifest.json`. The manifest holds the format/app/schema versions, dataset ID, kind and a SHA-256 for each file.
- Backup kinds: `daily`, `manual`, `migration-safety`, `restore-safety`, `import-safety`.

**Retention**
- 7 daily backups. The one just made is always kept. Folders dated after now (the clock was ahead) are kept and not counted, so they never push out real ones.
- Safety backups are retained separately.
- Manual backups are never pruned.
- A backup failure is reported in an InfoBar and the log.

**Restore**
1. Extract to `temp/restore-<id>/staging`.
2. Verify checksums.
3. Open staging read-only and run `integrity_check`, `foreign_key_check`, the schema version check (migrating staging if older) and domain validation.
4. Block editing and let running commands finish.
5. Take a restore-safety backup, then close. If the backup fails, nothing is replaced, editing is allowed again and the session continues.
6. Write `restore.pending.json` with phase `swapping`.
7. Move current files to `previous/` and staging into `data/`.
8. Set the phase to `committed`, clean up, reopen, and rebuild projections.

**Interrupted restore.** A marker found at startup rolls forward if staging is complete and verified, or rolls back from `previous/` otherwise. The result is always reported. The app never substitutes an empty database.

## Verification
Fault tests that interrupt the restore at each phase.

## Implementation (Phase 15, 2026-10-23)
- `Infrastructure/Backup/RestoreService.cs`: `Validate` copies `data.db` (and `data.db-wal` when the manifest lists one: a raw safety copy) to `data/temp/restore-<id>/staging`, writes the WAL's commits into the staged database, and checks the manifest, SHA-256 and length, schema version (older is accepted and migrated by the normal open, newer refused), `integrity_check`, `foreign_key_check`, and loads every record through the storage mappers (domain `Rehydrate` rules) with link and Subtask card parent checks. `Swap` (dataset closed, pools cleared) writes `restore.pending.json` (phase `swapping`, staging path, `previous/` path, expected SHA-256), moves the current `data.db`/`-wal`/`-shm` to `previous/`, moves the staged copy in, verifies the checksum, sets `committed`, removes the marker and the restore folder; a failure before `committed` rolls back from `previous/` and removes the marker only after a verified rollback. `data.db` is the first file moved to `previous/` and the last one moved back, so a rollback can tell originals still in `data/` from the restored copy and never deletes an original. `RecoverInterrupted` rolls forward when `data/data.db` or the staged copy verifies against the marker's checksum, otherwise rolls back from `previous/`, otherwise leaves the marker (Unresolved). No path creates an empty database.
- The app side of the protocol lives in `MaxPlanner.Application.Startup.StartupCoordinator`. It reaches storage, restore and backups through ports declared beside it (`IDatasetStorage`, `IRestoreOperations`, `IDatasetBackups`), implemented by thin adapters in `Infrastructure/Startup`, and reaches the window through `IStartupShell`, implemented in Desktop. Its decisions and call order are unit-tested over fakes in `MaxPlanner.Application.Tests/Startup`.
- Settings › Data restore (`StartupCoordinator.RestoreAsync`): editing is blocked and running commands and imports finish (`IStartupShell.PauseEditingAsync`), so the safety backup holds every commit; restore-safety backup with the online API (no backup, no restore, and editing resumes); then the T-06.6 close of the session, the swap, and a normal reopen (full projection load). The recovery page offers **Finish the interrupted restore** (InterruptedRestore) and **Restore from a backup…** (Corrupt, DatabaseMissing, MigrationFailed; a raw checksummed copy of the current files is kept as a restore-safety backup because the dataset cannot be opened).
- **Interim decision:** a restore replaces `data.db` only; the running app's `configuration.json` (UI preferences) is kept, and the backup's copy stays in its folder. Saved filters that refer to lookups missing from the restored data are cleared visibly by the existing B-10 validation.
- Every kind is written by `BackupWriter` (assembled in `data/temp`, then moved into place). The migration-safety manifest records the schema version before the upgrade, so restoring it migrates again. Migration-safety folders written before 2026-12-26 hold only `data.db` without a manifest, so the app refuses them. A manifest that lacks a required part is not a valid backup.
- Manual backups: `BackupMaintenance.Create` (kinds `manual` and `import-safety` from the Data page) and `DeleteManual` (manual kind only, directly under `backups/`). `BackupCatalog.List` reports kind, date, size and a cheap manifest state (present, parsable, file sizes); full checksums are verified only by restore.
