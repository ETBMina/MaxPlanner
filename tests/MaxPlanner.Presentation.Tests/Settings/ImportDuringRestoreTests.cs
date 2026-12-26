using AwesomeAssertions;
using MaxPlanner.Application.Abstractions;
using MaxPlanner.Application.Checklists;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.Transfer;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Infrastructure.Transfer;
using MaxPlanner.Presentation.Common.Services;
using MaxPlanner.Presentation.Settings.DataPage;
using MaxPlanner.Presentation.Tests.Testing;

namespace MaxPlanner.Presentation.Tests.Settings;

/// <summary>
/// ADR 0015: an import commits outside the command runner, so the pause that precedes a restore-safety backup must wait
/// for it and refuse a new one.
/// </summary>
[Trait("Req", "T-09")]
public sealed class ImportDuringRestoreTests
{
    [Fact]
    public void A_restore_waits_for_a_running_import_and_refuses_one_that_starts_later()
    {
        var file = Path.Combine(Path.GetTempPath(), "maxplanner-import-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            ExportOneTodo(file);
            using var h = WorkspaceHarness.Create(async s => await s.TaskAsync("Existing"));
            var maintenance = new HeldMaintenance();
            using var wizard = new ImportWizardViewModel(h.Workspace.Context, new DataServices(
                new ExportTransfer(h.Dataset.Snapshots, TransferAdapters.CreateWriter(), Guid.NewGuid(), h.Clock),
                new ImportTransfer(h.Coordinator, h.Dataset.Snapshots, h.Dataset.ImportState, h.Clock),
                TransferAdapters.CreateReader(), TransferAdapters.CreateExternalReader(), h.Dataset.ImportState, maintenance, new OneFilePicker(file), h.Clock));
            h.Await(wizard.PickFilesCommand.ExecuteAsync(null));
            h.Await(wizard.NextCommand.ExecuteAsync(null));
            var previewStep = wizard.StepIndex;

            h.Await(h.Workspace.PauseEditingAsync());
            h.Await(wizard.NextCommand.ExecuteAsync(null));

            (wizard.ErrorMessage, wizard.StepIndex, maintenance.Backups).Should().Be(("Error_EditingBlocked", previewStep, 0));

            h.Workspace.ResumeEditing();
            wizard.NextCommand.CanExecute(null).Should().BeTrue("the page does not stay blocked");
            var import = wizard.NextCommand.ExecuteAsync(null);
            h.PumpUntil(() => maintenance.Backups == 1);
            var paused = h.Workspace.PauseEditingAsync();
            h.Settle();
            paused.IsCompleted.Should().BeFalse("the import still has to commit");

            maintenance.Release.SetResult();
            h.Await(import);
            h.Await(paused);
            wizard.ErrorMessage.Should().BeNull();
            h.PumpUntil(() => h.Store.GeneralTodos.Count == 1);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static void ExportOneTodo(string file)
    {
        using var source = WorkspaceHarness.Create();
        source.External(u => u.GeneralTodos.AddGeneralTodo.ExecuteAsync(
            new AddGeneralTodoCommand(OperationId.New(), new GeneralTodoId(Guid.NewGuid()), "Renew badge"), CancellationToken.None));
        var export = new ExportTransfer(source.Dataset.Snapshots, TransferAdapters.CreateWriter(), Guid.NewGuid(), source.Clock);
        source.Await(export.ExportAsync(new EntireDatasetScope(), TransferFileFormat.Json, null, file, CancellationToken.None, TransferContent.DataOnly)).Error.Should().BeNull();
    }

    /// <summary>Holds the import-safety backup until the test releases it.</summary>
    private sealed class HeldMaintenance : IDataMaintenance
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Backups { get; private set; }

        public string BackupsDirectory => @"C:\data\backups";

        public async Task<AppResult<string>> CreateBackupAsync(string kind, CancellationToken cancellationToken)
        {
            Backups++;
            await Release.Task;
            return AppResult.Success(BackupsDirectory);
        }

        public Task<IReadOnlyList<BackupListItem>> ListBackupsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BackupListItem>>([]);

        public Task<bool> DeleteManualBackupAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void OpenBackupsFolder() => throw new NotSupportedException();

        public void ShowInFolder(string filePath) => throw new NotSupportedException();

        public Task<RestorePreparation> PrepareRestoreAsync(string backupFolder, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void DiscardRestore(RestorePreparation preparation) => throw new NotSupportedException();

        public Task<RestoreRunOutcome> RestoreAsync(RestorePreparation preparation) => throw new NotSupportedException();
    }

    private sealed class OneFilePicker(string file) : IFilePickerService
    {
        public Task<string?> PickSaveFileAsync(string suggestedName, string typeLabel, string extension) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> PickOpenFilesAsync(IReadOnlyList<string> extensions, bool allowMultiple) => Task.FromResult<IReadOnlyList<string>>([file]);

        public Task<string?> PickFolderAsync() => throw new NotSupportedException();
    }
}
