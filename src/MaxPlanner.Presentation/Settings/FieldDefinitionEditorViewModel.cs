using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MaxPlanner.Application.Abstractions;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.Settings;
using MaxPlanner.Application.Workflow;
using MaxPlanner.Domain.Common;
using MaxPlanner.Domain.Fields;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Domain.Values;
using MaxPlanner.Presentation.Common;
using MaxPlanner.Presentation.Common.Dialogs;
using MaxPlanner.Presentation.Common.Fields;
using MaxPlanner.Presentation.Common.Services;
using MaxPlanner.Presentation.Workspace;

namespace MaxPlanner.Presentation.Settings;

/// <summary>One Lookup option in the field dialog; an existing option keeps its ID so stored values survive a rename.</summary>
public sealed partial class FieldOptionRowViewModel : ObservableObject
{
    public FieldOptionRowViewModel(FieldOptionId id, string label, string removeName)
    {
        Id = id;
        Label = label;
        RemoveName = removeName;
        AutomationId = "FieldDialog_OptionBox_" + id.Value.ToString("N");
        RemoveAutomationId = "FieldDialog_OptionRemoveButton_" + id.Value.ToString("N");
    }

    public FieldOptionId Id { get; }

    public string AutomationId { get; }

    public string RemoveAutomationId { get; }

    public string RemoveName { get; }

    [ObservableProperty]
    public partial string Label { get; set; }
}

/// <summary>The custom field dialog asks for nothing after it closes.</summary>
public enum FieldEditorFollowUp
{
    None,
}

/// <summary>
/// The custom field dialog (design §4.6 "Add field…"/"Edit…", B-11): Label*, Key* (proposed from the label and
/// fixed after the first save), Kind* (fixed after creation: no silent retyping), Required, Default, and the
/// options of a Lookup field. It edits a draft like the record editors (design §5.0, §5.8) and saves it through one
/// Settings use case; errors stay in the dialog. Use on the UI thread.
/// </summary>
/// <remarks>
/// A definition has no revision: a save against settings that changed meanwhile is refused by its stamp (ADR 0022), so
/// there are no conflict steps, and the dialog does not follow committed changes.
/// </remarks>
public sealed partial class FieldDefinitionEditorViewModel : EditorViewModelBase<FieldEditorFollowUp>
{
    private readonly SettingsUseCases _useCases;
    private readonly FieldDefinition? _existing;
    private readonly string _stamp = string.Empty;
    private readonly FieldId _id;
    private readonly StoredNumber _storedDefault = new();
    private readonly string _baseSignature;
    private CustomValue? _defaultValue;
    private FieldOptionId? _defaultOptionId;
    private bool _isRefreshingOptions;
    private bool _keyEdited;
    private bool _isProposingKey;

    private FieldDefinitionEditorViewModel(
        WorkspaceContext context,
        SettingsUseCases useCases,
        WorkflowSnapshot workflow,
        FieldTarget target,
        FieldDefinition? existing)
        : base(context, isNew: existing is null, "Record_Field")
    {
        _useCases = useCases ?? throw new ArgumentNullException(nameof(useCases));
        ArgumentNullException.ThrowIfNull(workflow);
        _existing = existing;
        Target = target;
        _id = existing?.Id ?? new FieldId(Guid.NewGuid());
        KindChoices = [.. Enum.GetValues<FieldKind>().Select(k => context.Strings.GetString("FieldKind_" + k))];
        Options = [];
        IsLoading = true;
        if (existing is not null)
        {
            _stamp = WorkflowStamps.Field(workflow, existing.Id);
            Label = existing.Label.Display;
            Key = existing.Key.Display;
            KindIndex = (int)existing.Kind;
            IsRequired = existing.IsRequired;
            foreach (var option in existing.Options.OrderBy(o => o.Order))
            {
                Options.Add(NewOption(option.Id, option.Label.Display));
            }

            LoadDefault(existing.DefaultValue);
        }
        else
        {
            KindIndex = 0;
        }

        IsLoading = false;
        _baseSignature = Signature();
    }

    public FieldTarget Target { get; }

    public string DialogTitle => Context.Strings.GetString(IsNew
        ? (Target == FieldTarget.Task ? "FieldDialog_TitleNewTask" : "FieldDialog_TitleNewCr")
        : "FieldDialog_TitleEdit");

    public string PrimaryButtonText => Context.Strings.GetString(IsNew ? "FieldDialog_AddButton" : "FieldDialog_SaveButton");

    public IReadOnlyList<string> KindChoices { get; }

    public ObservableCollection<FieldOptionRowViewModel> Options { get; }

    [ObservableProperty]
    public partial string Label { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Key { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Kind), nameof(IsLookup), nameof(DefaultIsText), nameof(DefaultIsNumber), nameof(DefaultIsDate), nameof(DefaultIsLookup), nameof(HasNoDefault))]
    public partial int KindIndex { get; set; }

    [ObservableProperty]
    public partial bool IsRequired { get; set; }

    [ObservableProperty]
    public partial string DefaultText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double DefaultNumber { get; set; } = double.NaN;

    [ObservableProperty]
    public partial DateTimeOffset? DefaultDate { get; set; }

    /// <summary>
    /// Index into <see cref="DefaultOptionChoices"/>; 0 is "None". The default itself is kept by option ID, because the
    /// indexes move when options are added or removed.
    /// </summary>
    [ObservableProperty]
    public partial int DefaultOptionIndex { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<string> DefaultOptionChoices { get; private set; } = [];

    [ObservableProperty]
    public partial string? LabelError { get; private set; }

    [ObservableProperty]
    public partial string? KeyError { get; private set; }

    [ObservableProperty]
    public partial string? OptionsError { get; private set; }

    [ObservableProperty]
    public partial string? DefaultError { get; private set; }

    [ObservableProperty]
    public partial string? RequiredError { get; private set; }

    public override bool CanSave => !IsSaving;

    public FieldKind Kind => KindIndex >= 0 && KindIndex < KindChoices.Count ? (FieldKind)KindIndex : FieldKind.Text;

    public bool IsLookup => Kind == FieldKind.Lookup;

    public bool DefaultIsText => Kind is FieldKind.Text or FieldKind.MultilineText or FieldKind.Url;

    public bool DefaultIsNumber => Kind == FieldKind.Number;

    public bool DefaultIsDate => Kind == FieldKind.Date;

    public bool DefaultIsLookup => Kind == FieldKind.Lookup;

    /// <summary>People and Tags fields start empty (interim: no default picker for them in release 1).</summary>
    public bool HasNoDefault => Kind is FieldKind.People or FieldKind.Tags;

    protected override bool NeedsClosePrompt => IsDirty;

    private FieldOptionRowViewModel? DefaultOption => Options.FirstOrDefault(o => o.Id == _defaultOptionId);

    public static FieldDefinitionEditorViewModel ForNew(WorkspaceContext context, SettingsUseCases useCases, WorkflowSnapshot workflow, FieldTarget target) =>
        new(context, useCases, workflow, target, null);

    public static FieldDefinitionEditorViewModel ForExisting(WorkspaceContext context, SettingsUseCases useCases, WorkflowSnapshot workflow, FieldDefinition field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return new(context, useCases, workflow, field.Target, field);
    }

    [RelayCommand]
    public void AddOption()
    {
        Options.Add(NewOption(new FieldOptionId(Guid.NewGuid()), string.Empty));
        RefreshDefaultOptions();
    }

    public void RemoveOption(FieldOptionRowViewModel option)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (!Options.Remove(option))
        {
            return;
        }

        if (option.Id == _defaultOptionId)
        {
            _defaultOptionId = null;
        }

        RefreshDefaultOptions();
    }

    protected override bool TryPrepareSave()
    {
        if (TryBuildDefault(out _defaultValue))
        {
            return true;
        }

        ShowValidationSummary(1, "DefaultValue");
        return false;
    }

    protected override async Task<AppResult<CommandOutcome<long>>> ExecuteSaveAsync(OperationId operation)
    {
        var options = IsLookup ? Options.Select(o => new FieldOptionDraft(o.Id, o.Label)).ToList() : [];
        var draft = new FieldDefinitionDraft(Label, IsRequired, _defaultValue, options);
        var saved = _existing is null
            ? await _useCases.AddFieldDefinition.ExecuteAsync(new AddFieldDefinitionCommand(operation, _id, Target, Key, Kind, draft), CancellationToken.None).ConfigureAwait(true)
            : await _useCases.UpdateFieldDefinition.ExecuteAsync(new UpdateFieldDefinitionCommand(operation, _id, _stamp, draft), CancellationToken.None).ConfigureAwait(true);
        return ToSaveResult(saved);
    }

    protected override void OnSaved() => Context.Announce(Context.Strings.GetString("SaveStatus_Saved"));

    // The stamp is fixed when the dialog opens, so saving again cannot succeed: the text says to open the field again.
    protected override void ShowFailure(CommandFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        base.ShowFailure(failure.Error is WorkflowChangedError
            ? failure with { Message = Context.Strings.GetString("FieldDialog_ChangedElsewhere") }
            : failure);
    }

    protected override void ShowFieldErrors(IReadOnlyList<DomainError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        foreach (var error in errors)
        {
            var text = CommandErrorText.Describe(error, Context.Strings);
            switch (error.Field)
            {
                case "Label":
                    LabelError = text;
                    break;
                case "Key":
                    KeyError = text;
                    break;
                case "Options":
                    OptionsError = text;
                    break;
                case "DefaultValue":
                    DefaultError = text;
                    break;
                case "IsRequired":
                    RequiredError = text;
                    break;
                default:
                    SaveError = text;
                    break;
            }
        }

        ShowValidationSummary(errors.Select(e => e.Field).Distinct(StringComparer.Ordinal).Count(), errors[0].Field);
    }

    protected override void ClearFieldErrors() => LabelError = KeyError = OptionsError = DefaultError = RequiredError = null;

    protected override bool ComputeIsDirty() => Signature() != _baseSignature;

    protected override object CaptureDraft() => Signature();

    protected override void OnCommitted()
    {
    }

    protected override void OnSavingChanged() => OnPropertyChanged(nameof(CanSave));

    partial void OnLabelChanged(string value)
    {
        // Design §4.6: the key is proposed from the label until the user edits it, and only before the first save.
        if (IsNew && !_keyEdited)
        {
            _isProposingKey = true;
            Key = FieldKey.Propose(value);
            _isProposingKey = false;
        }

        RecomputeDirty();
    }

    partial void OnKeyChanged(string value)
    {
        if (!_isProposingKey)
        {
            _keyEdited = true;
        }

        RecomputeDirty();
    }

    partial void OnKindIndexChanged(int value) => RefreshDefaultOptions();

    partial void OnIsRequiredChanged(bool value) => RecomputeDirty();

    partial void OnDefaultTextChanged(string value) => RecomputeDirty();

    partial void OnDefaultNumberChanged(double value) => RecomputeDirty();

    partial void OnDefaultDateChanged(DateTimeOffset? value) => RecomputeDirty();

    // The ComboBox writes -1 back whenever its choices are replaced, which is not a choice; only the user's pick changes
    // the default.
    partial void OnDefaultOptionIndexChanged(int value)
    {
        if (_isRefreshingOptions || value < 0 || value > Options.Count)
        {
            return;
        }

        _defaultOptionId = value == 0 ? null : Options[value - 1].Id;
        RecomputeDirty();
    }

    private FieldOptionRowViewModel NewOption(FieldOptionId id, string label)
    {
        var option = new FieldOptionRowViewModel(id, label, Context.Strings.GetString("FieldDialog_RemoveOption"));
        option.PropertyChanged += (_, _) => RefreshDefaultOptions();
        return option;
    }

    private void RefreshDefaultOptions()
    {
        _isRefreshingOptions = true;
        DefaultOptionChoices = [Context.Strings.GetString("Common_None"), .. Options.Select(o => o.Label)];
        DefaultOptionIndex = DefaultOption is { } option ? Options.IndexOf(option) + 1 : 0;
        _isRefreshingOptions = false;
        RecomputeDirty();
    }

    private void LoadDefault(CustomValue? value)
    {
        switch (value)
        {
            case TextCustomValue text:
                DefaultText = text.Value;
                break;
            case MultilineTextCustomValue text:
                DefaultText = text.Value;
                break;
            case UrlCustomValue url:
                DefaultText = url.Url.ToString();
                break;
            case NumberCustomValue number:
                DefaultNumber = _storedDefault.Load(number.Value);
                break;
            case DateCustomValue date:
                DefaultDate = DraftDates.ToPicker(date.Value);
                break;
            case LookupCustomValue lookup:
                _defaultOptionId = lookup.OptionId;
                break;
            default:
                break;
        }

        RefreshDefaultOptions();
    }

    private bool TryBuildDefault(out CustomValue? value)
    {
        value = null;
        switch (Kind)
        {
            case FieldKind.Text when !string.IsNullOrWhiteSpace(DefaultText):
                value = new TextCustomValue(DefaultText.Trim());
                return true;
            case FieldKind.MultilineText when !string.IsNullOrWhiteSpace(DefaultText):
                value = new MultilineTextCustomValue(DefaultText);
                return true;
            case FieldKind.Url when !string.IsNullOrWhiteSpace(DefaultText):
                var url = HttpUrl.CreateOptional(DefaultText, "DefaultValue");
                if (!url.IsSuccess || url.Value is null)
                {
                    DefaultError = Context.Strings.GetString("Error_InvalidUrl");
                    return false;
                }

                value = new UrlCustomValue(url.Value);
                return true;
            case FieldKind.Number when !double.IsNaN(DefaultNumber):
                if (!_storedDefault.TryGet(DefaultNumber, out var number))
                {
                    DefaultError = Context.Strings.Format("Error_Invalid", Context.Strings.GetString("Field_DefaultValue"));
                    return false;
                }

                value = new NumberCustomValue(number!.Value);
                return true;
            case FieldKind.Date when DraftDates.FromPicker(DefaultDate) is { } day:
                value = new DateCustomValue(day);
                return true;
            case FieldKind.Lookup when DefaultOption is { } option:
                value = new LookupCustomValue(option.Id);
                return true;
            default:
                return true;
        }
    }

    // Every field as entered, also a default typed for another kind: closing would lose it too.
    private string Signature() => string.Join(
        '\u001F',
        [
            Label,
            Key,
            KindIndex.ToString(CultureInfo.InvariantCulture),
            IsRequired ? "required" : string.Empty,
            LineBreaks.Normalize(DefaultText),
            _storedDefault.Signature(DefaultNumber),
            DraftDates.FromPicker(DefaultDate)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
            DefaultOption?.Id.Value.ToString("N") ?? string.Empty,
            .. Options.Select(o => o.Id.Value.ToString("N") + o.Label),
        ]);

    /// <summary>The kind label for the read-only kind of an existing field.</summary>
    public string KindText => KindChoices[(int)Kind];
}
