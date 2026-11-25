using System.Windows;
using Microsoft.Win32;
using Trip.App.ViewModels;
using Trip.App.Views;

namespace Trip.App.Services;

public sealed class Dialogs
{
    public Window? Owner => Application.Current.MainWindow;
    public bool Editing { get; private set; }
    public void Show(FormViewModel form)
    {
        void ShowChild(FormViewModel child)
        {
            var editor = new FormWindow { DataContext = child, Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Owner };
            child.Saved += () => editor.DialogResult = true;
            editor.ShowDialog();
        }
        form.ChildRequested += ShowChild;
        var window = new FormWindow { DataContext = form, Owner = Owner }; form.Saved += () => window.DialogResult = true; Editing = true; try { window.ShowDialog(); } finally { form.ChildRequested -= ShowChild; Editing = false; }
    }
    public Task<bool> Confirm(string title, string text, string primary = "确定") => Task.FromResult(MessageBox.Show(Owner!, text, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK);
    public void Error(string text) => MessageBox.Show(Owner!, text, "旅行规划", MessageBoxButton.OK, MessageBoxImage.Error);
    public Task<string?> OpenFile() { var d = new OpenFileDialog { Title = "打开旅行项目", Filter = "旅行项目或整合包 (*.trip;*.trippack)|*.trip;*.trippack", CheckFileExists = true }; return Task.FromResult(d.ShowDialog(Owner) == true ? d.FileName : null); }
    public Task<string?> OpenAnyFile() { var d = new OpenFileDialog { Title = "添加附件", Filter = "所有文件 (*.*)|*.*", CheckFileExists = true }; return Task.FromResult(d.ShowDialog(Owner) == true ? d.FileName : null); }
    public Task<string?> SaveFile(string name, string extension = "trip") { var d = new SaveFileDialog { Title = extension switch { "trip" => "另存旅行项目", "ics" => "导出日历", "trippack" => "导出整合包", _ => "导出 PDF" }, FileName = name, DefaultExt = "." + extension, Filter = extension switch { "trip" => "旅行项目 (*.trip)|*.trip", "ics" => "iCalendar 日历 (*.ics)|*.ics", "trippack" => "旅行整合包 (*.trippack)|*.trippack", _ => "PDF 文档 (*.pdf)|*.pdf" }, AddExtension = true, OverwritePrompt = true }; return Task.FromResult(d.ShowDialog(Owner) == true ? d.FileName : null); }
    public void Defer(Action action) => Application.Current.Dispatcher.BeginInvoke(action);
}
