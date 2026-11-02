using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Trip.WinUI.Views;

public sealed class DragGrip : ContentControl
{
    static readonly InputCursor Hand = InputSystemCursor.Create(InputSystemCursorShape.Hand);
    bool over, pressed;
    public DragGrip()
    {
        DefaultStyleKey = typeof(ContentControl);
        ProtectedCursor = Hand; IsTabStop = false;
        VerticalContentAlignment = VerticalAlignment.Center;
        HorizontalContentAlignment = HorizontalAlignment.Center;
        // DragGripStyle supplies CommonStates; drive them like a button so the larger hit area reads as a target.
        PointerEntered += (_, _) => { over = true; UpdateState(); };
        PointerExited += (_, _) => { over = false; pressed = false; UpdateState(); };
        PointerCaptureLost += (_, _) => { pressed = false; UpdateState(); };
    }
    protected override void OnPointerPressed(PointerRoutedEventArgs e) { base.OnPointerPressed(e); pressed = true; UpdateState(); }
    protected override void OnPointerReleased(PointerRoutedEventArgs e) { base.OnPointerReleased(e); pressed = false; UpdateState(); }
    // The window captures the pointer while dragging, so the grip never sees its own exit or release.
    public void ResetState() { over = pressed = false; UpdateState(); }
    void UpdateState() => VisualStateManager.GoToState(this, pressed ? "Pressed" : over ? "PointerOver" : "Normal", false);
}
