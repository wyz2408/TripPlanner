using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Input;

namespace Trip.WinUI.Views;

// Wheel input scrolls the surrounding form or open list, never changes selection.
public sealed class ClickComboBox : ComboBox
{
    public ClickComboBox()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
        DefaultStyleKey = typeof(ComboBox);
        Style = (Style)Application.Current.Resources["DefaultComboBoxStyle"];
        CornerRadius = new CornerRadius(8);
    }
    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        // By default the drop-down is a separate popup window. When it appears under a stationary
        // pointer nothing claims that window's cursor, so Windows keeps the last one shown, often the
        // busy cursor. Hosting the list inside the main window keeps it on the window's own cursor handling.
        // The property cannot change while the popup is open (a template can be re-applied at any time).
        if (GetTemplateChild("Popup") is Popup { IsOpen: false } popup) popup.ShouldConstrainToRootBounds = true;
    }
    protected override void OnPointerWheelChanged(PointerRoutedEventArgs e) { }
    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (element is ComboBoxItem option && item is Trip.App.ViewModels.Choice choice)
        {
            if (choice.GroupStart)
            {
                option.BorderThickness = new Thickness(0, 1, 0, 0);
                option.BorderBrush = Palette.Get("HairlineBrush", this);
            }
            else { option.ClearValue(Control.BorderThicknessProperty); option.ClearValue(Control.BorderBrushProperty); }
        }
    }
    protected override DependencyObject GetContainerForItemOverride() => new ArrowComboBoxItem();
}

// Items keep an explicit arrow so the list never inherits another element's cursor.
public sealed class ArrowComboBoxItem : ComboBoxItem
{
    public ArrowComboBoxItem()
    {
        DefaultStyleKey = typeof(ComboBoxItem);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
    }
}
