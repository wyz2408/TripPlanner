using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Trip.App.ViewModels;
namespace Trip.App.Views;
public partial class MainWindow : Window
{
    bool closing;
    public MainWindow() { InitializeComponent(); PreviewKeyDown += KeyDownHandler; Closing += OnClosing; AllowDrop = true; Drop += OnFileDrop; }
    void OpenMenu(object sender, RoutedEventArgs e) { if (sender is Button { ContextMenu: not null } button) { button.ContextMenu.DataContext = button.DataContext; button.ContextMenu.PlacementTarget = button; button.ContextMenu.Placement = PlacementMode.Bottom; button.ContextMenu.IsOpen = true; } }
    async void KeyDownHandler(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return; bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control); if (ctrl && e.Key == Key.S) { e.Handled = true; await vm.Execute(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? "save-as" : "save"); return; }
        if (e.OriginalSource is TextBoxBase or ComboBox) return;
        string? command = ctrl ? e.Key switch { Key.Z => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? "redo" : "undo", Key.Y => "redo", Key.O => "open", Key.N => "new", _ => null } : e.Key switch { Key.Delete => "item-delete", Key.Enter => "item-edit", _ => null }; if (command != null) { e.Handled = true; await vm.Execute(command); }
    }
    async void OnClosing(object? sender, CancelEventArgs e) { if (closing) return; e.Cancel = true; try { await ((MainViewModel)DataContext).Flush(); closing = true; Close(); } catch (Exception ex) { MessageBox.Show(this, "保存尚未完成，请另存后再退出。\n" + ex.Message, "无法退出", MessageBoxButton.OK, MessageBoxImage.Warning); } }
    async void OnFileDrop(object sender, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) { e.Handled = true; try { await ((MainViewModel)DataContext).OpenPath(files[0]); } catch (Exception ex) { MessageBox.Show(this, ex.Message, "无法打开"); } } }
}
