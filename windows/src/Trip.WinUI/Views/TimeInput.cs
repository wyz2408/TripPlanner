using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Trip.App.ViewModels;

namespace Trip.WinUI.Views;

public sealed class TimeInput : StackPanel
{
    Field field;
    readonly TextBox hours, minutes;
    bool updating;

    public void UpdateField(Field next)
    {
        bool changed = field.Value != next.Value;
        field = next;
        if (!changed) return;
        updating = true;
        if (TimeOnly.TryParseExact(field.Value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        { hours.Text = time.Hour.ToString("00"); minutes.Text = time.Minute.ToString("00"); }
        else hours.Text = minutes.Text = "";
        updating = false;
    }

    public TimeInput(Field field)
    {
        this.field = field;
        Spacing = 0;
        var line = new Grid { ColumnSpacing = 4 };
        line.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        hours = Part("时", 23);
        minutes = Part("分", 59);
        updating = true;
        if (TimeOnly.TryParseExact(this.field.Value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) { hours.Text = time.Hour.ToString("00"); minutes.Text = time.Minute.ToString("00"); }
        var separator = new TextBlock { Text = ":", VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(separator, 1);
        Grid.SetColumn(minutes, 2); var clear = new Button { Content = "×", Padding = new Thickness(5), MinWidth = 24 }; Grid.SetColumn(clear, 3); ToolTipService.SetToolTip(clear, "清空时间");
        line.Children.Add(hours); line.Children.Add(separator); line.Children.Add(minutes); line.Children.Add(clear); Children.Add(line);
        updating = false;
        void Change()
        {
            if (updating) return;
            updating = true;
            if (hours.Text == "" && minutes.Text == "") this.field.Value = "";
            else
            {
                int.TryParse(hours.Text, out int h); int.TryParse(minutes.Text, out int m);
                this.field.Value = $"{h:00}:{m:00}";
            }
            updating = false;
        }
        hours.TextChanged += (_, _) => Change(); minutes.TextChanged += (_, _) => Change();
        clear.Click += (_, _) => { updating = true; hours.Text = minutes.Text = ""; this.field.Value = ""; updating = false; };
    }

    static TextBox Part(string label, int maximum)
    {
        var box = new TextBox { Height = 40, MaxLength = 2, PlaceholderText = label, Padding = new Thickness(10, 9, 10, 9), VerticalContentAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, label);
        box.BeforeTextChanging += (_, e) => e.Cancel = e.NewText.Length > 0 && (e.NewText.Any(c => c < '0' || c > '9') || !int.TryParse(e.NewText, out int number) || number > maximum);
        box.LostFocus += (_, _) => { if (int.TryParse(box.Text, out int value)) box.Text = value.ToString("00"); };
        return box;
    }
}
