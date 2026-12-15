using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Threading;
using Inu.App.ViewModels;

namespace Inu.App.Views;

/// <summary>
/// The method box of a tab and of New request (decision 141): <see cref="MethodChoicesViewModel"/>
/// behind a list that can't be typed in, and the Custom… field in a flyout under it. The request's
/// method comes in and goes out through <see cref="Method"/>, unchanged either way.
/// </summary>
public sealed partial class MethodBox : UserControl
{
    public static readonly StyledProperty<string?> MethodProperty =
        AvaloniaProperty.Register<MethodBox, string?>(nameof(Method), defaultBindingMode: BindingMode.TwoWay);

    private readonly MethodChoicesViewModel _choices = new();
    private bool _choosing;

    public MethodBox()
    {
        InitializeComponent();
        // The box's own data; the control's DataContext stays the request's, for the Method binding.
        MethodChoices.DataContext = _choices;
        CustomMethodPanel.DataContext = _choices;
        _choices.MethodChosen += (_, method) =>
        {
            _choosing = true;
            try
            {
                SetCurrentValue(MethodProperty, method);
            }
            finally
            {
                _choosing = false;
            }
        };
        _choices.CustomRequested += (_, _) =>
            // After the list's drop-down has closed, which would otherwise take the flyout with it.
            Dispatcher.UIThread.Post(() => FlyoutBase.ShowAttachedFlyout(MethodChoices), DispatcherPriority.Input);
        _choices.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MethodChoicesViewModel.IsCustomOpen) && !_choices.IsCustomOpen)
            {
                FlyoutBase.GetAttachedFlyout(MethodChoices)?.Hide();
                MethodChoices.Focus();
            }
        };

        var flyout = FlyoutBase.GetAttachedFlyout(MethodChoices)!;
        flyout.Opened += (_, _) => Dispatcher.UIThread.Post(
            () =>
            {
                CustomMethodText.Focus();
                CustomMethodText.SelectAll();
            },
            DispatcherPriority.Loaded);
        // A click outside, or the window losing focus, closes it as Cancel does.
        flyout.Closed += (_, _) =>
        {
            if (_choices.IsCustomOpen)
            {
                _choices.CancelCustomCommand.Execute(null);
            }
        };
    }

    /// <summary>The request's method, exactly as it's sent.</summary>
    public string? Method
    {
        get => GetValue(MethodProperty);
        set => SetValue(MethodProperty, value);
    }

    /// <summary>The box's list and custom field, for tests.</summary>
    internal MethodChoicesViewModel Choices => _choices;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MethodProperty && !_choosing)
        {
            _choices.Show(change.GetNewValue<string?>());
        }
    }
}
