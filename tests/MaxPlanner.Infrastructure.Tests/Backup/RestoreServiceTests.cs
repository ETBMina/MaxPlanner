using System.Security.Cryptography;
using System.Text.Json;
using AwesomeAssertions;
using MaxPlanner.Infrastructure.Backup;
using MaxPlanner.Infrastructure.Persistence;
using MaxPlanner.Infrastructure.Persistence.Migrations;
using MaxPlanner.Infrastructure.Storage;
using MaxPlanner.Infrastructure.Tests.Persistence;
using Microsoft.Data.Sqlite;

namespace MaxPlanner.Infrastructure.Tests.Backup;

/// <summary>
/// The ADR 0015 restore protocol over real files in disposable folders: which folders count as a backup, what is staged,
/// and what a failed or interrupted swap leaves behind.
/// </summary>
[Trait("Req", "T-09")]
[Trait("Req", "AC-15")]
public sealed class RestoreServiceTests
{
    private const string AppVersion = "9.9.9-test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ----- Manifests -----
    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{ "name": "some web app", "icons": [] }""")]
    [InlineData("""{ "formatVersion": 1, "appVersion": "1", "schemaVersion": 4, "datasetId": "11111111-1111-1111-1111-111111111111", "kind": "manual", "createdAtUtc": "2026-10-22T09:00:00+00:00" }""")]
    [InlineData("""{ "formatVersion": 1, "appVersion": "1", "schemaVersion": 4, "datasetId": "11111111-1111-1111-1111-111111111111", "kind": "manual", "createdAtUtc": "2026-10-22T09:00:00+00:00", "files": null }""")]
    [InlineData("""{ "formatVersion": 1, "appVersion": "1", "schemaVersion": 4, "datasetId": "11111111-1111-1111-1111-111111111111", "kind": "manual", "createdAtUtc": "2026-10-22T09:00:00+00:00", "files": [null] }""")]
    [InlineData("""{ "formatVersion": 1, "appVersion": "1", "schemaVersion": 4, "datasetId": "11111111-1111-1111-1111-111111111111", "kind": "manual", "createdAtUtc": "2026-10-22T09:00:00+00:00", "files": [{ "length": 3 }] }""")]
    [InlineData("""{ "formatVersion": 1, "appVersion": "1", "schemaVersion": 4, "datasetId": "11111111-1111-1111-1111-111111111111", "kind": "manual", "createdAtUtc": "2026-10-22T09:00:00+00:00", "files": [{ "name": "..\\data.db", "length": 3, "sha256": "00" }] }""")]
    public async Task A_folder_whose_manifest_lacks_the_required_parts_is_not_a_valid_backup(string manifest)
    {
        await using var db = await TestDataset.CreateAsync();
        var folder = Path.Combine(db.Paths.BackupsDirectory, "20261022T080000Z-manual");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, BackupManifest.FileName), manifest, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "data.db"), "abc", Ct);

        BackupCatalog.ReadManifest(folder).Should().BeNull();
        BackupCatalog.List(db.Paths.BackupsDirectory).Should().ContainSingle().Which.Manifest.Should().Be(BackupManifestState.Invalid);
        var validation = RestoreService.Validate(db.Paths, folder, Ct);

        validation.IsValid.Should().BeFalse();
        validation.Checks.Should().Equal(new RestoreCheck(RestoreCheckKind.Manifest, false));
    }

    [Fact]
    public async Task A_restore_marker_without_its_paths_is_left_unresolved()
    {
        await using var db = await TestDataset.CreateAsync();
        await db.CloseAsync();
        await File.WriteAllTextAsync(db.Paths.RestoreMarkerFile, """{ "phase": "swapping" }""", Ct);

        RestoreService.RecoverInterrupted(db.Paths).Should().Be(RestoreRecoveryOutcome.Unresolved);

        File.Exists(db.Paths.RestoreMarkerFile).Should().BeTrue();
        File.Exists(db.Paths.DatabaseFile).Should().BeTrue();
    }

    // ----- Migration safety -----
    [Fact]
    public async Task The_migration_safety_backup_restores_and_migrates_again()
    {
        await using var db = await TestDataset.CreateAsync();
        await db.AddTaskAsync("Before the upgrade");
        await File.WriteAllTextAsync(db.Paths.ConfigurationFile, "{}", Ct);
        var datasetId = db.Dataset.Id.Value;
        await db.CloseAsync();
        DowngradeToVersion3(db);

        var upgraded = await SqliteDataset.OpenExistingAsync(db.Paths, db.Options);
        upgraded.Status.Should().Be(DatasetOpenStatus.Opened);
        await upgraded.Dataset!.DisposeAsync();
        var folder = upgraded.SafetyBackupDirectory!;

        var manifest = BackupCatalog.ReadManifest(folder)!;
        (manifest.SchemaVersion, manifest.DatasetId, manifest.Kind).Should().Be((3, datasetId, BackupKinds.MigrationSafety));
        manifest.CreatedAtUtc.Should().Be(db.Clock.UtcNow);
        manifest.Files.Select(f => f.Name).Should().Equal("data.db", "configuration.json");
        BackupCatalog.List(db.Paths.BackupsDirectory).Should().ContainSingle(b => b.Path == folder).Which.Manifest.Should().Be(BackupManifestState.Valid);
        Directory.GetFileSystemEntries(db.Paths.TempDirectory).Should().BeEmpty("the backup is assembled there and moved into place");

        db.Execute("DELETE FROM tasks;");
        var validation = RestoreService.Validate(db.Paths, folder, Ct);
        validation.IsValid.Should().BeTrue();
        validation.SchemaVersion.Should().Be(3);
        RestoreService.Swap(db.Paths, validation).Should().BeTrue();

        await db.ReopenAsync();
        db.Dataset.SchemaVersion.Should().Be(SqliteDataset.SupportedSchemaVersion);
        (await db.SnapshotAsync()).Tasks.Should().ContainSingle();
    }

    [Fact]
    public async Task A_migration_safety_backup_that_fails_leaves_no_partial_folder_and_nothing_is_migrated()
    {
        await using var db = await TestDataset.CreateAsync();
        await db.CloseAsync();
        DowngradeToVersion3(db);

        // The configuration file cannot be read, so the copy fails after the database was copied.
        await using (var locked = new FileStream(db.Paths.ConfigurationFile, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            var result = await SqliteDataset.OpenExistingAsync(db.Paths, db.Options);

            result.Status.Should().Be(DatasetOpenStatus.Failed);
            result.Error.Should().BeOfType<Application.Common.StorageFailureError>();
            result.SafetyBackupDirectory.Should().BeNull();
        }

        db.Scalar("PRAGMA user_version;").Should().Be(3);
        (Directory.Exists(db.Paths.BackupsDirectory) ? Directory.GetDirectories(db.Paths.BackupsDirectory) : []).Should().BeEmpty();
        Directory.GetFileSystemEntries(db.Paths.TempDirectory).Should().BeEmpty();
    }

    // ----- Raw copies with a WAL -----
    [Fact]
    public async Task Commits_that_only_the_wal_of_a_raw_safety_copy_holds_are_restored()
    {
        await using var crashed = await CrashedDataset.CreateAsync();
        var before = crashed.HashDatabaseFiles();

        var folder = RestoreService.CreateRawSafetyCopy(crashed.Paths, new DateTimeOffset(2026, 10, 22, 9, 0, 0, TimeSpan.Zero), AppVersion)!;

        crashed.HashDatabaseFiles().Should().Equal(before, "making the copy never changes the originals");
        BackupCatalog.ReadManifest(folder)!.Files.Select(f => f.Name).Should().Contain(["data.db", "data.db-wal"]);

        var backupBefore = Hashes(folder);
        var validation = RestoreService.Validate(crashed.Paths, folder, Ct);
        validation.Checks.Should().OnlyContain(c => c.Passed);
        Hashes(folder).Should().Equal(backupBefore, "the backup itself is only read");
        CountTasks(validation.StagedDatabase).Should().Be(2, "the staged database alone holds the commits of the WAL");

        RestoreService.Swap(crashed.Paths, validation).Should().BeTrue();
        File.Exists(crashed.Paths.DatabaseFile + "-wal").Should().BeFalse();
        CountTasks(crashed.Paths.DatabaseFile).Should().Be(2);
    }

    [Fact]
    public async Task A_raw_safety_copy_whose_wal_was_changed_or_removed_is_refused()
    {
        await using var crashed = await CrashedDataset.CreateAsync();
        var folder = RestoreService.CreateRawSafetyCopy(crashed.Paths, DateTimeOffset.UnixEpoch, AppVersion)!;
        var wal = Path.Combine(folder, "data.db-wal");
        var bytes = await File.ReadAllBytesAsync(wal, Ct);
        bytes[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(wal, bytes, Ct);

        RestoreService.Validate(crashed.Paths, folder, Ct).Checks[^1].Should().Be(new RestoreCheck(RestoreCheckKind.Checksums, false));

        File.Delete(wal);
        RestoreService.Validate(crashed.Paths, folder, Ct).Checks.Should().Equal(new RestoreCheck(RestoreCheckKind.Manifest, false));
    }

    [Fact]
    public async Task A_raw_safety_copy_of_a_damaged_database_with_a_wal_is_made_and_refused_without_an_exception()
    {
        await using var crashed = await CrashedDataset.CreateAsync();
        await File.WriteAllTextAsync(crashed.Paths.DatabaseFile, new string('x', 8192), Ct);
        var before = crashed.HashDatabaseFiles();

        var folder = RestoreService.CreateRawSafetyCopy(crashed.Paths, DateTimeOffset.UnixEpoch, AppVersion)!;
        var validation = RestoreService.Validate(crashed.Paths, folder, Ct);

        validation.IsValid.Should().BeFalse();
        crashed.HashDatabaseFiles().Should().Equal(before);
    }

    // ----- Failed and interrupted swaps -----
    [Fact]
    public async Task A_swap_that_fails_after_the_first_file_moved_keeps_the_original_wal()
    {
        await using var crashed = await CrashedDataset.CreateAsync();
        var before = crashed.HashDatabaseFiles();
        var validation = await ValidBackupAsync(crashed.Paths);

        // A folder in the way of the second move: data.db is moved to previous/, data.db-wal cannot be.
        Directory.CreateDirectory(Path.Combine(validation.RestoreFolder, "previous", "data.db-wal"));

        RestoreService.Swap(crashed.Paths, validation).Should().BeFalse("the swap was rolled back");

        crashed.HashDatabaseFiles().Should().Equal(before);
        File.Exists(crashed.Paths.RestoreMarkerFile).Should().BeFalse();
        CountTasks(crashed.Paths.DatabaseFile).Should().Be(2);
    }

    [Fact]
    public async Task A_restore_interrupted_after_the_first_file_moved_rolls_back_with_the_original_wal()
    {
        await using var crashed = await CrashedDataset.CreateAsync();
        var before = crashed.HashDatabaseFiles();
        var previous = Interrupt(crashed.Paths);
        File.Move(crashed.Paths.DatabaseFile, Path.Combine(previous, "data.db"));

        RestoreService.RecoverInterrupted(crashed.Paths).Should().Be(RestoreRecoveryOutcome.RolledBack);

        crashed.HashDatabaseFiles().Should().Equal(before);
        CountTasks(crashed.Paths.DatabaseFile).Should().Be(2);
    }

    [Fact]
    public async Task A_restore_interrupted_with_a_bad_restored_copy_in_place_drops_only_the_restored_files()
    {
        await using var crashed = await CrashedDataset.CreateAsync();
        var before = crashed.HashDatabaseFiles();
        var previous = Interrupt(crashed.Paths);
        foreach (var file in crashed.DatabaseFiles())
        {
            File.Move(file, Path.Combine(previous, Path.GetFileName(file)));
        }

        // The restored copy is in place but damaged, and something opened it, so it has side files of its own.
        await File.WriteAllTextAsync(crashed.Paths.DatabaseFile, "damaged", Ct);
        await File.WriteAllTextAsync(crashed.Paths.DatabaseFile + "-wal", "not the original", Ct);
        await File.WriteAllTextAsync(crashed.Paths.DatabaseFile + "-shm", "not the original", Ct);

        RestoreService.RecoverInterrupted(crashed.Paths).Should().Be(RestoreRecoveryOutcome.RolledBack);

        crashed.HashDatabaseFiles().Should().Equal(before);
        File.Exists(crashed.Paths.DatabaseFile + "-shm").Should().BeFalse("the original had none, and a foreign one must not join it");
        CountTasks(crashed.Paths.DatabaseFile).Should().Be(2);
    }

    [Fact]
    public async Task A_wal_left_in_previous_without_its_database_is_never_thrown_away()
    {
        await using var crashed = await CrashedDataset.CreateAsync();
        var previous = Interrupt(crashed.Paths);
        var wal = Path.Combine(previous, "data.db-wal");
        File.Move(crashed.Paths.DatabaseFile + "-wal", wal);

        // data.db may be the original or a damaged restored copy; nothing is guessed.
        RestoreService.RecoverInterrupted(crashed.Paths).Should().Be(RestoreRecoveryOutcome.Unresolved);

        File.Exists(wal).Should().BeTrue();
        File.Exists(crashed.Paths.RestoreMarkerFile).Should().BeTrue();
    }

    [Fact]
    public async Task A_committed_marker_without_a_database_puts_the_previous_files_back()
    {
        await using var crashed = await CrashedDataset.CreateAsync();
        var before = crashed.HashDatabaseFiles();
        var previous = Interrupt(crashed.Paths, RestoreService.PhaseCommitted);
        foreach (var file in crashed.DatabaseFiles())
        {
            File.Move(file, Path.Combine(previous, Path.GetFileName(file)));
        }

        RestoreService.RecoverInterrupted(crashed.Paths).Should().Be(RestoreRecoveryOutcome.RolledBack);

        crashed.HashDatabaseFiles().Should().Equal(before);
    }

    // ----- Clock moved back -----
    [Fact]
    [Trait("Req", "T-05")]
    public async Task A_dataset_written_after_the_clock_moved_back_opens_and_its_backup_restores()
    {
        await using var db = await TestDataset.CreateAsync();
        var task = await db.AddTaskAsync("Card freeze");
        var created = db.Clock.UtcNow;

        // What earlier versions stored: an update time before the creation time.
        db.Execute("UPDATE tasks SET updated_at_utc = $ticks;", ("$ticks", created.AddHours(-3).UtcTicks));

        await db.ReopenAsync();

        var loaded = (await db.SnapshotAsync()).Tasks.Single(t => t.Id == task);
        (loaded.CreatedAtUtc, loaded.UpdatedAtUtc).Should().Be((created, created));
        var backup = BackupMaintenance.Create(db.Dataset, BackupKinds.Manual, created, AppVersion).Value;
        RestoreService.Validate(db.Paths, backup, Ct).Checks.Should().OnlyContain(c => c.Passed);

        db.Execute("UPDATE tasks SET updated_at_utc = -1;");
        (await db.Dataset.Snapshots.LoadAsync(Ct)).Error.Should().NotBeNull("other damage is still reported");
    }

    /// <summary>A valid backup of another dataset, staged for a restore into <paramref name="paths"/>.</summary>
    private static async Task<RestoreValidation> ValidBackupAsync(DataPaths paths)
    {
        await using var other = await TestDataset.CreateAsync();
        var folder = BackupMaintenance.Create(other.Dataset, BackupKinds.Manual, other.Clock.UtcNow, AppVersion).Value;
        var validation = RestoreService.Validate(paths, folder, Ct);
        validation.IsValid.Should().BeTrue();
        return validation;
    }

    /// <summary>Writes the marker of a restore whose staged copy is gone, and returns its empty <c>previous/</c> folder.</summary>
    private static string Interrupt(DataPaths paths, string phase = RestoreService.PhaseSwapping)
    {
        var restoreFolder = Path.Combine(paths.TempDirectory, "restore-test");
        var previous = Path.Combine(restoreFolder, "previous");
        Directory.CreateDirectory(previous);
        var marker = new RestoreMarker(phase, restoreFolder, Path.Combine(restoreFolder, "staging", "data.db"), previous, new string('0', 64), DateTimeOffset.UnixEpoch);
        File.WriteAllBytes(paths.RestoreMarkerFile, JsonSerializer.SerializeToUtf8Bytes(marker, RestoreJsonContext.Default.RestoreMarker));
        return previous;
    }

    private static void DowngradeToVersion3(TestDataset db)
    {
        SchemaMigrations.All[^1].Version.Should().Be(4, "this helper undoes M0004 only");
        db.Execute(
            """
            UPDATE app_metadata SET schema_version = 3, migration_history_json = json_remove(migration_history_json, '$[3]');
            ALTER TABLE app_metadata DROP COLUMN copy_id_format;
            PRAGMA user_version = 3;
            """);
    }

    private static long CountTasks(string databaseFile)
    {
        // A copy is read, so the check never checkpoints or removes the files under test.
        var folder = Directory.CreateTempSubdirectory("maxplanner-count-");
        try
        {
            foreach (var suffix in new[] { string.Empty, "-wal" }.Where(s => File.Exists(databaseFile + s)))
            {
                File.Copy(databaseFile + suffix, Path.Combine(folder.FullName, "data.db" + suffix));
            }

            using var connection = new SqliteConnection($"Data Source={Path.Combine(folder.FullName, "data.db")};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM tasks;";
            return (long)command.ExecuteScalar()!;
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static Dictionary<string, string> Hashes(string folder) =>
        Directory.GetFiles(folder).ToDictionary(f => Path.GetFileName(f), f => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f))));

    /// <summary>
    /// The files a crash leaves: <c>data.db</c> holds one task, and a second commit exists only in the real,
    /// un-checkpointed <c>data.db-wal</c>. No connection is open.
    /// </summary>
    private sealed class CrashedDataset : IAsyncDisposable
    {
        private CrashedDataset(string root)
        {
            Root = root;
            Paths = DataPaths.ForDirectory(root);
        }

        public DataPaths Paths { get; }

        private string Root { get; }

        public static async Task<CrashedDataset> CreateAsync()
        {
            await using var live = await TestDataset.CreateAsync();
            await live.AddTaskAsync("In the database file");
            live.Execute("PRAGMA wal_checkpoint(TRUNCATE);");
            await live.AddTaskAsync("Only in the WAL");

            var crashed = new CrashedDataset(TestDataset.NewRoot());
            Directory.CreateDirectory(crashed.Paths.DataDirectory);
            foreach (var suffix in new[] { string.Empty, "-wal" })
            {
                await using var source = new FileStream(live.Paths.DatabaseFile + suffix, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                await using var target = File.Create(crashed.Paths.DatabaseFile + suffix);
                await source.CopyToAsync(target, Ct);
            }

            new FileInfo(crashed.Paths.DatabaseFile + "-wal").Length.Should().BePositive();
            CountTasks(crashed.Paths.DatabaseFile).Should().Be(2);
            return crashed;
        }

        public string[] DatabaseFiles() => Directory.GetFiles(Paths.DataDirectory, "data.db*");

        public Dictionary<string, string> HashDatabaseFiles() =>
            DatabaseFiles().ToDictionary(f => Path.GetFileName(f), f => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f))));

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(Root, recursive: true);
            return ValueTask.CompletedTask;
        }
    }
}
