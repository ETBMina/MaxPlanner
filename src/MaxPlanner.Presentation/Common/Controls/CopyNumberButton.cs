using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;
using XamlApplication = Microsoft.UI.Xaml.Application;

namespace MaxPlanner.Presentation.Common.Controls;

/// <summary>
/// The small copy icon beside a number in an editor's info box (design §5.1, §5.2): a click puts <see cref="Text"/> on
/// the clipboard, the copy glyph cross-fades to a check mark with a short scale-in, a "Copied" tooltip shows at the
/// icon (<see cref="CopyFeedback"/>) for <see cref="CopyFeedbackRules.HintDuration"/>, then the copy glyph fades back.
/// With Windows animation effects off the glyphs swap at once. <see cref="CopiedCommand"/> runs with the copied text so
/// the editor can announce it. A repeated click during the hold restarts the hold without restarting the animation.
/// </summary>
/// <remarks>
/// The icon is hover-revealed: it is transparent (it keeps its space and stays reachable by Tab) until the pointer is
/// over its parent panel, focus is inside that panel, or it holds its check mark. Give the parent panel a
/// <c>Transparent</c> background so it receives pointer events across its whole area. With nothing to copy the icon
/// collapses. Glyphs use the button's foreground, so light, dark and contrast themes follow the system.
/// </remarks>
public sealed partial class CopyNumberButton : Button
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(CopyNumberButton), new PropertyMetadata(string.Empty, (d, _) => ((CopyNumberButton)d).UpdateVisibility()));

    public static readonly DependencyProperty CopiedCommandProperty = DependencyProperty.Register(
        nameof(CopiedCommand), typeof(ICommand), typeof(CopyNumberButton), new PropertyMetadata(null));

    private const string CopyGlyph = "";
    private const string CheckGlyph = "";
    private const double CheckStartScale = 0.6;

    private static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan ScaleDuration = TimeSpan.FromMilliseconds(200);
    private static readonly UISettings SystemSettings = new();

    private readonly FontIcon _copyIcon;
    private readonly FontIcon _checkIcon;
    private readonly ScaleTransform _checkScale = new();
    private Storyboard? _swap;
    private FrameworkElement? _host;
    private bool _isPointerOver;
    private bool _isCheckShown;

    public CopyNumberButton()
    {
        DefaultStyleKey = typeof(Button);
        Style = (Style)XamlApplication.Current.Resources["SubtleButtonStyle"];
        Padding = new Thickness(5);
        VerticalAlignment = VerticalAlignment.Center;
        var iconSize = (double)XamlApplication.Current.Resources["CaptionIconSize"];
        _copyIcon = new FontIcon { Glyph = CopyGlyph, FontSize = iconSize };
        _checkIcon = new FontIcon
        {
            Glyph = CheckGlyph,
            FontSize = iconSize,
            Opacity = 0,
            RenderTransform = _checkScale,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
        };
        var glyphs = new Microsoft.UI.Xaml.Controls.Grid();
        glyphs.Children.Add(_copyIcon);
        glyphs.Children.Add(_checkIcon);
        Content = glyphs;
        Opacity = 0;
        UpdateVisibility();
        Click += OnClick;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>The plain text the button copies, for example "RP-116"; null or empty collapses the button.</summary>
    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>Runs with the copied text after it reached the clipboard (the editor announces "Copied RP-116").</summary>
    public ICommand? CopiedCommand
    {
        get => (ICommand?)GetValue(CopiedCommandProperty);
        set => SetValue(CopiedCommandProperty, value);
    }

    private void OnClick(object sender, RoutedEventArgs e)
    {
        var text = Text ?? string.Empty;
        if (!CopyFeedbackRules.ShowsFeedback(text, ClipboardText.Set(text)))
        {
            return;
        }

        SwapGlyph(showCheck: true);
        CopyFeedback.Show(this, () => SwapGlyph(showCheck: false));
        CopiedCommand?.Execute(text);
    }

    private void UpdateVisibility() => Visibility = CopyFeedbackRules.CanCopy(Text) ? Visibility.Visible : Visibility.Collapsed;

    // One storyboard at a time: the final values are set first, so stopping a running swap never leaves a glyph half-faded.
    private void SwapGlyph(bool showCheck)
    {
        var swap = CopyFeedbackRules.GlyphSwap(_isCheckShown, showCheck, SystemSettings.AnimationsEnabled);
        if (swap == CopyGlyphSwap.None)
        {
            return;
        }

        _isCheckShown = showCheck;
        _swap?.Stop();
        _swap = null;
        _copyIcon.Opacity = showCheck ? 0 : 1;
        _checkIcon.Opacity = showCheck ? 1 : 0;
        _checkScale.ScaleX = _checkScale.ScaleY = 1;
        if (swap == CopyGlyphSwap.Animated)
        {
            _swap = new Storyboard();
            _swap.Children.Add(Animate(_copyIcon, "Opacity", showCheck ? 1 : 0, showCheck ? 0 : 1, FadeDuration));
            _swap.Children.Add(Animate(_checkIcon, "Opacity", showCheck ? 0 : 1, showCheck ? 1 : 0, FadeDuration));
            if (showCheck)
            {
                _swap.Children.Add(Animate(_checkScale, "ScaleX", CheckStartScale, 1, ScaleDuration));
                _swap.Children.Add(Animate(_checkScale, "ScaleY", CheckStartScale, 1, ScaleDuration));
            }

            _swap.Begin();
        }

        UpdateReveal();
    }

    private static DoubleAnimation Animate(DependencyObject target, string property, double from, double to, TimeSpan duration)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(duration),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    // Loaded can fire more than once (and without Unloaded in between), so the old host is always let go first.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        DetachHost();
        _host = VisualTreeHelper.GetParent(this) as FrameworkElement;
        if (_host is not null)
        {
            _host.PointerEntered += OnHostPointerEntered;
            _host.PointerExited += OnHostPointerExited;
            _host.PointerCanceled += OnHostPointerExited;
            _host.GotFocus += OnHostFocusChanged;
            _host.LostFocus += OnHostFocusChanged;
        }

        UpdateReveal();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachHost();

    private void DetachHost()
    {
        if (_host is not null)
        {
            _host.PointerEntered -= OnHostPointerEntered;
            _host.PointerExited -= OnHostPointerExited;
            _host.PointerCanceled -= OnHostPointerExited;
            _host.GotFocus -= OnHostFocusChanged;
            _host.LostFocus -= OnHostFocusChanged;
            _host = null;
        }

        _isPointerOver = false;
    }

    private void OnHostPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOver = true;
        UpdateReveal();
    }

    private void OnHostPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOver = false;
        UpdateReveal();
    }

    // Focus moving between the host's own parts raises LostFocus too, so the state is read once focus has settled.
    private void OnHostFocusChanged(object sender, RoutedEventArgs e) => DispatcherQueue.TryEnqueue(UpdateReveal);

    // Opacity, not Visibility: the hidden icon keeps its space, so nothing shifts, and stays reachable by Tab.
    private void UpdateReveal() => Opacity = CopyFeedbackRules.IsCopyIconRevealed(_isPointerOver, IsFocusWithinHost(), _isCheckShown) ? 1 : 0;

    private bool IsFocusWithinHost()
    {
        if (_host is null || XamlRoot is null)
        {
            return false;
        }

        for (var element = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (ReferenceEquals(element, _host))
            {
                return true;
            }
        }

        return false;
    }
}
