using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Trip.WinUI.Views;

/// <summary>Text actions remain visually quiet and expose their availability through the cursor.</summary>
public sealed class TextActionButton : Button
{
    static readonly InputCursor HandCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
    static readonly InputCursor ArrowCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);

    public TextActionButton()
    {
        ProtectedCursor = HandCursor;
        RegisterPropertyChangedCallback(IsEnabledProperty, OnAvailabilityChanged);
    }

    static void OnAvailabilityChanged(DependencyObject sender, DependencyProperty property)
    {
        var button = (TextActionButton)sender;
        button.ProtectedCursor = button.IsEnabled ? HandCursor : ArrowCursor;
    }
}
