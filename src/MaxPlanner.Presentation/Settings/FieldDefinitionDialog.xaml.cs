using MaxPlanner.Presentation.Common.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace MaxPlanner.Presentation.Settings;

/// <summary>
/// The custom field dialog (design §4.6). Buttons bind commands, and <see cref="EditorDialogShell"/> wires the primary
/// button, Ctrl+Enter, the close guard and focus requests; code-behind forwards an option's Remove and moves focus where
/// the ViewModel asks.
/// </summary>
public sealed partial class FieldDefinitionDialog : ContentDialog
{
    public FieldDefinitionDialog(FieldDefinitionEditorViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        EditorDialogShell.Attach(this, viewModel, Root, OnFocusRequested, () => LabelBox, _ => SizeToContent());

        // Design §5.0: not a record editor, so 640 is a maximum and the dialog sizes to its content.
        Resources["ContentDialogMaxWidth"] = EditorDialogSizing.MediumWidth;
    }

    public FieldDefinitionEditorViewModel ViewModel { get; }

    // The shell fixes the content width for the record editors; this dialog lets it go again after each layout.
    private void SizeToContent()
    {
        if (Content is FrameworkElement content)
        {
            content.Width = double.NaN;
        }
    }

    private void OnFocusRequested(string field)
    {
        // Design §5.0: focus moves to the first invalid field.
        Func<Control?>? find = field switch
        {
            "Label" => () => LabelBox,
            "Key" => () => KeyBox,
            "Options" => () => FocusManager.FindFirstFocusableElement(OptionsList) as Control ?? AddOptionButton,
            "IsRequired" => () => RequiredToggle,
            "DefaultValue" => () => new Control[] { DefaultTextBox, DefaultNumberBox, DefaultDatePicker, DefaultOptionCombo }
                .FirstOrDefault(c => c.Visibility == Visibility.Visible),
            _ => null,
        };
        if (find is not null)
        {
            DispatcherQueue.TryEnqueue(() => find()?.Focus(FocusState.Programmatic));
        }
    }

    private void OnRemoveOptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FieldOptionRowViewModel option })
        {
            ViewModel.RemoveOption(option);
        }
    }
}
