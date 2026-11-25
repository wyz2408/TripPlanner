using System.Windows;
using System.Windows.Input;
using Trip.App.ViewModels;
namespace Trip.App.Views;
public partial class FormWindow : Window
{
    public FormWindow() { InitializeComponent(); MaxHeight = SystemParameters.WorkArea.Height - 35; MaxWidth = SystemParameters.WorkArea.Width - 30; PreviewKeyDown += (_, e) => { if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { ((FormViewModel)DataContext).SaveCommand.Execute(null); e.Handled = true; } }; Closing += (_, e) => { if (DialogResult != true && DataContext is FormViewModel { IsDirty: true } && MessageBox.Show(this, "放弃此编辑窗口中尚未提交的修改？", "未提交的修改", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) e.Cancel = true; }; }
}
