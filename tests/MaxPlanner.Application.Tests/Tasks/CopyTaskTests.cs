using AwesomeAssertions;
using MaxPlanner.Application.Abstractions;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.SubtaskCards;
using MaxPlanner.Application.Tasks;
using MaxPlanner.Domain.Common;
using MaxPlanner.Domain.Fields;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Domain.Policies;
using MaxPlanner.Domain.Tasks;
using MaxPlanner.Domain.Values;
using static MaxPlanner.Application.Tests.TestWorkspace;

namespace MaxPlanner.Application.Tests.Tasks;

[Trait("Req", "B-06")]
public sealed class CopyTaskTests
{
    private readonly TestWorkspace _workspace = new();

    [Fact]
    [Trait("Req", "AC-09")]
    public async Task Copying_an_archived_linked_task_creates_a_new_active_unlinked_task_with_only_the_chosen_content()
    {
        var cr = await _workspace.AddCrAsync(title: "Instant card freeze");
        var source = await _workspace.AddLinkedTaskAsync(cr, status: Review);
        var item = new ChecklistItemId(Guid.NewGuid());
        Succeeded(await new UpdateTask(_workspace.Coordinator).ExecuteAsync(
            new UpdateTaskCommand(OperationId.New(), source, 1, Draft(null, "Mobile Banking", "Notes") with { TagIds = [Mobile.Id], DesignerId = Bob.Id },
                Review.Id, High.Id, DateIntent.Set(Today.AddDays(-2)), DateIntent.Unchanged, [new(item, "Step", true)]),
            TestContext.Current.CancellationToken));
        Succeeded(await new CreateSubtaskCard(_workspace.Coordinator).ExecuteAsync(
            new CreateSubtaskCardCommand(OperationId.New(), source, new SubtaskCardId(Guid.NewGuid()), "Card"), TestContext.Current.CancellationToken));
        Succeeded(await new ArchiveTask(_workspace.Coordinator).ExecuteAsync(new ArchiveTaskCommand(OperationId.New(), source, 2), TestContext.Current.CancellationToken));
        var copyId = new TaskId(Guid.NewGuid());

        Succeeded(await Copy(source, copyId, "Instant card freeze", options: new CopyOptions { CopyTags = true, CopyChecklistItems = true }));

        var copy = _workspace.Task(copyId);
        copy.Revision.Should().Be(1);
        copy.IsArchived.Should().BeFalse();
        copy.ChangeRequestId.Should().BeNull("AC-09: copies start unlinked");
        copy.OwnTitle!.Value.Should().Be("Instant card freeze", "the own title is prefilled from the source's effective title");
        copy.Service.Should().BeNull("B-06: Service starts blank");
        copy.StatusId.Should().Be(Backlog.Id, "B-06: the configured default status unless Keep current status");
        copy.PriorityId.Should().Be(High.Id, "the source priority still exists");
        copy.TagIds.Should().Equal(Mobile.Id);
        copy.DesignerId.Should().BeNull("people were not selected");
        copy.Notes.Should().BeNull();
        copy.Dates.Start.Should().BeNull("dates were not copied");
        copy.ChecklistItems.Should().ContainSingle().Which.Should().Match<Domain.Tasks.ChecklistItem>(i => i.Id != item && !i.IsCompleted && i.Text.Value == "Step");
        _workspace.Data.SubtaskCards.Values.Should().OnlyContain(c => c.ParentTaskId == source, "Subtask cards are not copied");
        _workspace.Task(source).IsArchived.Should().BeTrue("the source is unchanged");
        _workspace.Data.AssertIntegrity();
    }

    [Fact]
    public async Task Keep_current_status_and_preserve_completion_carry_the_source_state()
    {
        var source = await _workspace.AddTaskAsync("Source", InProgress);
        Succeeded(await new UpdateTask(_workspace.Coordinator).ExecuteAsync(
            new UpdateTaskCommand(OperationId.New(), source, 1, Draft("Source"), InProgress.Id, Medium.Id, DateIntent.Unchanged, DateIntent.Unchanged,
                [new(new ChecklistItemId(Guid.NewGuid()), "Done step", true)]), TestContext.Current.CancellationToken));
        var copyId = new TaskId(Guid.NewGuid());

        Succeeded(await Copy(source, copyId, "Copy", options: new CopyOptions { CopyStatus = true, CopyChecklistItems = true, PreserveChecklistCompletion = true, CopyDates = true }));

        var copy = _workspace.Task(copyId);
        copy.StatusId.Should().Be(InProgress.Id);
        copy.Dates.Start.Should().Be(Today, "the copied start date is kept");
        copy.ChecklistItems.Single().IsCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task An_explicit_status_from_the_dialog_applies_creation_dates_for_that_status()
    {
        var source = await _workspace.AddTaskAsync("Source");
        var copyId = new TaskId(Guid.NewGuid());

        Succeeded(await Copy(source, copyId, "Copy", status: Completed.Id));

        _workspace.Task(copyId).Dates.End.Should().Be(Today, "B-04: creation in a completed status fills EndDate");
    }

    [Fact]
    [Trait("Req", "B-02.4")]
    public async Task Linking_a_copy_needs_a_service_and_links_permanently()
    {
        var cr = await _workspace.AddCrAsync();
        var source = await _workspace.AddTaskAsync("Source");

        var withoutService = await Copy(source, new TaskId(Guid.NewGuid()), "Copy", linkTo: new CrLinkTarget(cr, 1));
        Failed<TaskId, ValidationFailedError>(withoutService).Errors.Single().Code.Should().Be(DomainErrorCodes.ServiceRequiredWhenLinked);

        var copyId = new TaskId(Guid.NewGuid());
        Succeeded(await Copy(source, copyId, "Ignored title", service: "Cards API", linkTo: new CrLinkTarget(cr, 1)));

        var copy = _workspace.Task(copyId);
        copy.ChangeRequestId.Should().Be(cr);
        copy.OwnTitle.Should().BeNull("a linked task shows its CR's title");
        _workspace.Data.Links.Should().ContainKey(copyId);
    }

    [Fact]
    [Trait("Req", "B-06")]
    public async Task A_copy_linked_to_the_source_cr_is_created_and_linked_in_one_transaction()
    {
        var cr = await _workspace.AddCrAsync();
        var source = await _workspace.AddLinkedTaskAsync(cr);
        var revision = _workspace.Data.ChangeRequests[cr].Revision;

        var stale = new TaskId(Guid.NewGuid());
        var rejected = await Copy(source, stale, null, service: "Cards API", linkTo: new CrLinkTarget(cr, revision + 98));
        rejected.IsSuccess.Should().BeFalse("a stale CR revision rejects the whole copy");
        _workspace.Data.Tasks.Should().NotContainKey(stale, "the task is not created without its link");
        _workspace.Data.Links.Should().NotContainKey(stale);

        var copyId = new TaskId(Guid.NewGuid());
        Succeeded(await Copy(source, copyId, null, service: "Cards API", linkTo: new CrLinkTarget(cr, revision)));

        _workspace.Task(copyId).ChangeRequestId.Should().Be(cr);
        _workspace.Task(source).ChangeRequestId.Should().Be(cr, "the source keeps its link");
        _workspace.Data.Links.Should().ContainKey(copyId);
        _workspace.Data.AssertIntegrity();
    }

    [Fact]
    [Trait("Req", "B-02.2")]
    public async Task An_unlinked_copy_needs_a_title()
    {
        var source = await _workspace.AddTaskAsync("Source");

        var result = await Copy(source, new TaskId(Guid.NewGuid()), "   ");

        Failed<TaskId, ValidationFailedError>(result).Errors.Single().Should().Be(new DomainError(DomainErrorCodes.Required, "Title"));
    }

    [Fact]
    [Trait("Req", "B-11")]
    public async Task Required_custom_fields_are_filled_from_the_source_then_the_default_and_optional_ones_are_not_copied()
    {
        var source = await _workspace.AddTaskAsync("Source");
        var fromSource = TextField("risk", isRequired: true, defaultValue: "Default risk");
        var fromDefault = TextField("team", isRequired: true, defaultValue: "Default team");
        var optional = TextField("note", isRequired: false, defaultValue: "Default note");
        var removed = TextField("old", isRequired: true).Deactivate();
        _workspace.Data.Workflow = SeedWorkflow with { Fields = [fromSource, fromDefault, optional, removed] };
        SetValues(source, (fromSource, "Source risk"), (fromDefault, " "), (optional, "Source note"), (removed, "Source old"));
        var copyId = new TaskId(Guid.NewGuid());

        Succeeded(await Copy(source, copyId, "Copy"));

        _workspace.Task(copyId).CustomValues.Should().BeEquivalentTo(new Dictionary<FieldId, CustomValue>
        {
            [fromSource.Id] = new TextCustomValue("Source risk"),
            [fromDefault.Id] = new TextCustomValue("Default team"),
        });
    }

    [Fact]
    [Trait("Req", "B-11")]
    public async Task Copying_custom_values_still_copies_all_and_fills_a_required_field_the_source_lacks()
    {
        var source = await _workspace.AddTaskAsync("Source");
        var required = TextField("team", isRequired: true, defaultValue: "Default team");
        var optional = TextField("note", isRequired: false);
        _workspace.Data.Workflow = SeedWorkflow with { Fields = [required, optional] };
        SetValues(source, (optional, "Source note"));
        var copyId = new TaskId(Guid.NewGuid());

        Succeeded(await Copy(source, copyId, "Copy", options: new CopyOptions { CopyCustomValues = true }));

        _workspace.Task(copyId).CustomValues.Should().BeEquivalentTo(new Dictionary<FieldId, CustomValue>
        {
            [required.Id] = new TextCustomValue("Default team"),
            [optional.Id] = new TextCustomValue("Source note"),
        });
    }

    [Fact]
    [Trait("Req", "B-11")]
    public async Task A_required_custom_field_without_a_source_value_or_default_fails_with_the_fields_label()
    {
        var source = await _workspace.AddTaskAsync("Source");
        _workspace.Data.Workflow = SeedWorkflow with { Fields = [TextField("risk", isRequired: true)] };

        var result = await Copy(source, new TaskId(Guid.NewGuid()), "Copy");

        Failed<TaskId, ValidationFailedError>(result).Errors.Should().Equal(new DomainError(DomainErrorCodes.Required, "Custom:risk") { FieldLabel = "Label of risk" });
    }

    private static FieldDefinition TextField(string key, bool isRequired, string? defaultValue = null) =>
        FieldDefinition.Create(new FieldId(Guid.NewGuid()), FieldKey.Create(key).Value, FieldTarget.Task, LookupName.Create("Label of " + key).Value,
            FieldKind.Text, isRequired, defaultValue is null ? null : new TextCustomValue(defaultValue), 0, []).Value;

    private void SetValues(TaskId task, params (FieldDefinition Field, string Value)[] values) => _workspace.Arrange(
        t => t.UpdateContent(
            new TaskContent(t.OwnTitle, t.Service, t.DesignerId, t.DeveloperId, t.TagIds, t.Notes, values.ToDictionary(v => v.Field.Id, v => (CustomValue)new TextCustomValue(v.Value))),
            _workspace.Time.GetUtcNow()).Value,
        task);

    private Task<AppResult<CommandOutcome<TaskId>>> Copy(
        TaskId source,
        TaskId copy,
        string? title,
        string? service = null,
        CopyOptions? options = null,
        TaskStatusId? status = null,
        CrLinkTarget? linkTo = null) =>
        new CopyTask(_workspace.Coordinator).ExecuteAsync(
            new CopyTaskCommand(OperationId.New(), source, copy, title, service, options ?? new CopyOptions(), status, null, linkTo),
            CancellationToken.None);
}
