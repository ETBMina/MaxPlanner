using AwesomeAssertions;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.Settings;
using MaxPlanner.Domain.Fields;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Presentation.Common.Dialogs;
using MaxPlanner.Presentation.Settings;
using MaxPlanner.Presentation.Tests.Testing;

namespace MaxPlanner.Presentation.Tests.Settings;

/// <summary>
/// The custom field dialog as a draft editor (design §4.6, §5.0, §5.8): it asks before losing changes, keeps the default
/// option by its ID, and keeps a stored default number exactly.
/// </summary>
[Trait("Req", "B-11")]
public sealed class FieldDefinitionEditorViewModelTests
{
    private static readonly FieldOptionId Low = new(Guid.NewGuid());
    private static readonly FieldOptionId Medium = new(Guid.NewGuid());
    private static readonly FieldOptionId High = new(Guid.NewGuid());

    [Fact]
    [Trait("Req", "B-02.8")]
    public void A_new_dialog_closes_without_asking_until_something_is_typed()
    {
        using var h = WorkspaceHarness.Create();
        using (var untouched = New(h))
        {
            untouched.TryClose().Should().BeTrue();
        }

        using var editor = New(h);
        ((IWindowCloseGuard)editor).TryCloseForWindow().Should().BeTrue();

        using var typed = New(h);
        typed.Label = "Risk";
        typed.TryCloseForWindow().Should().BeFalse();
        (typed.IsDirtyClosePromptOpen, typed.IsWindowClosePending).Should().Be((true, true));
        typed.ContinueEditing();
        typed.Label.Should().Be("Risk");

        typed.TryClose().Should().BeFalse();
        h.Await(typed.SaveFromPromptAsync()).Should().BeTrue();
        h.Settle();
        h.Store.CurrentWorkflow!.Fields.Should().ContainSingle().Which.Label.Display.Should().Be("Risk");
    }

    [Fact]
    public void Every_field_counts_as_a_change_and_undoing_it_does_not()
    {
        using var h = Arrange(new LookupCustomValue(Medium), FieldKind.Lookup, out var editor);
        using (editor)
        {
            editor.IsDirty.Should().BeFalse("loading is not a change");

            Check(() => editor.Label = "Other", () => editor.Label = "Field");
            Check(() => editor.IsRequired = true, () => editor.IsRequired = false);
            Check(() => editor.DefaultOptionIndex = 1, () => editor.DefaultOptionIndex = 2);
            Check(() => editor.Options[0].Label = "Lowest", () => editor.Options[0].Label = "Low");
            Check(editor.AddOption, () => editor.RemoveOption(editor.Options[^1]));

            void Check(Action change, Action undo)
            {
                change();
                editor.IsDirty.Should().BeTrue();
                undo();
                editor.IsDirty.Should().BeFalse();
            }
        }
    }

    [Fact]
    public void Removing_another_option_keeps_the_default_and_removing_the_default_clears_it()
    {
        using var h = Arrange(new LookupCustomValue(Medium), FieldKind.Lookup, out var editor);
        using (editor)
        {
            // The ComboBox bound to the index resets it to -1 whenever its choices are replaced.
            editor.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(editor.DefaultOptionChoices))
                {
                    editor.DefaultOptionIndex = -1;
                }
            };

            editor.RemoveOption(editor.Options.Single(o => o.Id == Low));
            editor.DefaultOptionChoices[editor.DefaultOptionIndex].Should().Be("Medium");
            editor.Options.Single(o => o.Id == Medium).Label = "Middle";
            editor.DefaultOptionIndex = -1;

            h.Await(editor.SaveAsync()).Should().BeTrue();
            h.Settle();
            Saved(h).DefaultValue.Should().Be(new LookupCustomValue(Medium), "the default is the option, not its place in the list");
        }

        using var again = FieldDefinitionEditorViewModel.ForExisting(h.Workspace.Context, SettingsUseCases.Create(h.Coordinator, h.Dataset.Snapshots), h.Store.CurrentWorkflow!, Saved(h));
        again.RemoveOption(again.Options.Single(o => o.Id == Medium));
        again.DefaultOptionIndex.Should().Be(0);
        h.Await(again.SaveAsync()).Should().BeTrue();
        h.Settle();
        Saved(h).DefaultValue.Should().BeNull();
    }

    [Fact]
    public void A_long_default_number_survives_an_edit_of_another_field()
    {
        const decimal Long = 1234567890123456789m;
        using var h = Arrange(new NumberCustomValue(Long), FieldKind.Number, out var editor);
        using (editor)
        {
            editor.DefaultNumber = 1234567890123460000d;
            editor.IsDirty.Should().BeFalse("the number box writes back the digits it shows; nobody edited it");
            editor.Label = "Renamed";

            h.Await(editor.SaveAsync()).Should().BeTrue();
            h.Settle();
            Saved(h).DefaultValue.Should().Be(new NumberCustomValue(Long));
        }
    }

    [Fact]
    public void Errors_stay_at_their_fields_with_a_summary_and_a_focus_request()
    {
        using var h = WorkspaceHarness.Create();
        using var editor = New(h);
        string? focused = null;
        editor.FocusRequested += (_, key) => focused = key;
        editor.Key = "risk";

        h.Await(editor.SaveAsync()).Should().BeFalse();

        editor.LabelError.Should().Be("Field_Label is required.");
        (editor.ValidationSummary, focused).Should().Be(("TaskEditor_FixField", "Label"));
    }

    private static FieldDefinitionEditorViewModel New(WorkspaceHarness h) =>
        FieldDefinitionEditorViewModel.ForNew(h.Workspace.Context, SettingsUseCases.Create(h.Coordinator, h.Dataset.Snapshots), h.Store.CurrentWorkflow!, FieldTarget.Task);

    private static FieldDefinition Saved(WorkspaceHarness h) => h.Store.CurrentWorkflow!.Fields.Single();

    private static WorkspaceHarness Arrange(CustomValue defaultValue, FieldKind kind, out FieldDefinitionEditorViewModel editor)
    {
        FieldOptionDraft[] options = kind == FieldKind.Lookup ? [new(Low, "Low"), new(Medium, "Medium"), new(High, "High")] : [];
        var h = WorkspaceHarness.Create(async s => (await new AddFieldDefinition(s.Coordinator).ExecuteAsync(
            new AddFieldDefinitionCommand(OperationId.New(), new FieldId(Guid.NewGuid()), FieldTarget.Task, "field", kind, new FieldDefinitionDraft("Field", false, defaultValue, options)), default))
            .IsSuccess.Should().BeTrue());
        editor = FieldDefinitionEditorViewModel.ForExisting(h.Workspace.Context, SettingsUseCases.Create(h.Coordinator, h.Dataset.Snapshots), h.Store.CurrentWorkflow!, Saved(h));
        return h;
    }
}
