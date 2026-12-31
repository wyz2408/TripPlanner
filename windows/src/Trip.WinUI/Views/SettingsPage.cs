using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Trip.App.ViewModels;

namespace Trip.WinUI.Views;

public sealed class SettingsPage : Grid
{
    public SettingsPage(MainViewModel vm, Action back, Action? startTutorial = null, Button? account = null)
    {
        Padding = new Thickness(32, 24, 32, 24); RowSpacing = 28;
        RowDefinitions.Add(new() { Height = GridLength.Auto }); RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        var goBack = new Button { Content = "← 返回" }; goBack.Click += (_, _) => back(); header.Children.Add(goBack);
        Children.Add(header);
        Children.Add(new TextBlock { Text = "设置", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
        var body = new StackPanel { Spacing = 22, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Stretch };
        if(account!=null)body.Children.Add(account);
        body.Children.Add(new TextBlock { Text = "外观", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold });
        var theme = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        var times = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 16,
            Margin = new Thickness(0, 14, 0, 0),
            Visibility = vm.Theme == "Scheduled" ? Visibility.Visible : Visibility.Collapsed
        };
        var (lightField, lightTime) = ScheduleTime("切换为浅色", vm.LightAt);
        var (darkField, darkTime) = ScheduleTime("切换为深色", vm.DarkAt);
        var saveTimes = new Button { Content = "保存时间", Height = 32, VerticalAlignment = VerticalAlignment.Bottom };
        times.Children.Add(lightField);
        times.Children.Add(darkField);
        times.Children.Add(saveTimes);
        saveTimes.Click += async (_, _) =>
        {
            saveTimes.IsEnabled = false;
            try
            {
                string title = "已保存";
                string message = "主题切换时间已更新。";
                try { await vm.SetThemeTimes(lightTime.Time, darkTime.Time); }
                catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    title = "未能保存";
                    message = error.Message;
                }

                if (XamlRoot is not { } root) return;
                var dialog = new PlannerDialog
                {
                    XamlRoot = root,
                    RequestedTheme = ActualTheme,
                    Title = title,
                    Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    CloseButtonText = "确定",
                    DefaultButton = ContentDialogButton.Close
                };
                await dialog.ShowAsync();
            }
            finally { saveTimes.IsEnabled = true; }
        };
        foreach (var (mode, label, glyph) in new[] { ("System", "跟随系统", "\uE770"), ("Light", "浅色", "\uE706"), ("Dark", "深色", "\uE708"), ("Scheduled", "定时", "\uE916") })
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 17, VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var radio = new RadioButton { Content = content, GroupName = "Appearance", Width = 158, IsChecked = vm.Theme == mode, Height = 32, MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(10, 0, 0, 0), Margin = new Thickness(0) };
            radio.Checked += async (_, _) => { times.Visibility = mode == "Scheduled" ? Visibility.Visible : Visibility.Collapsed; await vm.SetTheme(mode); };
            theme.Children.Add(radio);
        }
        var appearance = new StackPanel();
        appearance.Children.Add(theme);
        appearance.Children.Add(times);
        body.Children.Add(Panel(appearance));
        body.SizeChanged += (_, _) => theme.Orientation = body.ActualWidth < 730 ? Orientation.Vertical : Orientation.Horizontal;
        body.Children.Add(new TextBlock { Text = "常用预约平台", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold });
        var manage = new Button();
        void Count() => manage.Content = $"管理常用平台（{vm.BookingPlatforms.Count}）";
        Count();
        manage.Click += async (_, _) =>
        {
            var draft = new System.Collections.ObjectModel.ObservableCollection<string>(vm.BookingPlatforms);
            var fields = new StackPanel { Spacing = 12, MinWidth = 360 };
            var heading = new Grid();
            var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            var add = new Button { Content = "＋ 添加平台", HorizontalAlignment = HorizontalAlignment.Right, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            heading.Children.Add(count); heading.Children.Add(add); fields.Children.Add(heading);
            var list = new ListView
            {
                ItemsSource = draft, MaxHeight = 236, SelectionMode = ListViewSelectionMode.Single,
                ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
                    """<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><StackPanel Orientation="Horizontal" Spacing="12"><FontIcon Glyph="&#xE700;" FontSize="12" Opacity=".65"/><TextBlock Text="{Binding}" TextTrimming="CharacterEllipsis"/></StackPanel></DataTemplate>""")
            };
            var hint = new TextBlock { FontSize = 13, Opacity = .78 };
            void RefreshCount()
            {
                count.Text = $"已保存的平台（{draft.Count}）";
                hint.Text = draft.Count == 0 ? "还没有常用平台。点击「添加平台」开始。" : "选择平台可重命名或删除，拖动行可调整顺序。";
            }
            RefreshCount(); draft.CollectionChanged += (_, _) => RefreshCount();
            fields.Children.Add(hint);
            var frame = Panel(new PlatformOrderView(list, draft)); frame.Padding = new Thickness(4); fields.Children.Add(frame);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var rename = new Button { Content = "重命名", IsEnabled = false };
            var remove = new Button { Content = "删除", IsEnabled = false };
            list.SelectionChanged += (_, _) => rename.IsEnabled = remove.IsEnabled = list.SelectedItem != null;
            remove.Click += (_, _) => { if (list.SelectedItem is string item) draft.Remove(item); };
            actions.Children.Add(rename); actions.Children.Add(remove); fields.Children.Add(actions);
            var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap };
            void EditName(Button anchor, string? original)
            {
                var input = new TextBox { Header = original == null ? "新平台名称" : "重命名平台", Text = original ?? "", PlaceholderText = "例如：携程", MaxLength = 200, MinWidth = 240 };
                var body = new StackPanel { Spacing = 10 };
                var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
                var confirm = new Button { Content = original == null ? "添加" : "确认更名" };
                var cancel = new Button { Content = "取消" };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                buttons.Children.Add(confirm); buttons.Children.Add(cancel);
                body.Children.Add(input); body.Children.Add(error); body.Children.Add(buttons);
                var flyout = new Flyout { Content = body, ShouldConstrainToRootBounds = true };
                void Accept()
                {
                    var value = input.Text.Trim();
                    if (value.Length == 0 || draft.Any(n => n != original && StringComparer.CurrentCultureIgnoreCase.Equals(n, value)))
                    {
                        error.Text = value.Length == 0 ? "请输入平台名称。" : "列表中已有此名称。";
                        error.Visibility = Visibility.Visible; input.Focus(FocusState.Programmatic); return;
                    }
                    if (original == null) draft.Add(value); else draft[draft.IndexOf(original)] = value;
                    list.SelectedItem = value; list.ScrollIntoView(value); flyout.Hide();
                }
                flyout.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
                confirm.Click += (_, _) => Accept(); cancel.Click += (_, _) => flyout.Hide();
                input.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Accept(); } };
                flyout.ShowAt(anchor);
            }
            add.Click += (_, _) => EditName(add, null);
            rename.Click += (_, _) => { if (list.SelectedItem is string selected) EditName(rename, selected); };
            fields.Children.Add(feedback);
            var dialog = new PlannerDialog { Title = "管理常用平台", Content = fields, XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                PrimaryButtonText = "保存", CloseButtonText = "取消" };
            dialog.PrimaryButtonClick += async (_, args) =>
            {
                var defer = args.GetDeferral();
                try
                {
                    await vm.SaveBookingPlatforms(string.Join(Environment.NewLine, draft)); Count();
                }
                catch (Exception ex) { feedback.Text = ex.Message; args.Cancel = true; }
                finally { defer.Complete(); }
            };
            await dialog.ShowAsync();
        };
        body.Children.Add(Panel(manage));
        body.Children.Add(new TextBlock { Text = "使用教程", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Margin = new Thickness(0, 12, 0, 0) });
        var tutorial = new Button { Content = "重新开始教程", MinHeight = 40 };
        tutorial.Click += (_, _) => startTutorial?.Invoke();
        body.Children.Add(Panel(tutorial));
        body.Children.Add(new TextBlock { Text = "关于", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Margin = new Thickness(0, 24, 0, 0) });
        var about = new StackPanel { Spacing = 20 };
        foreach (var (label, value) in new[] { ("软件名称", "旅行规划"), ("软件版本", typeof(SettingsPage).Assembly.GetName().Version!.ToString(3)), ("项目格式", $".trip v{Trip.Core.Contract.Version}") })
        {
            var row = new Grid { ColumnSpacing = 24 }; row.ColumnDefinitions.Add(new() { Width = new GridLength(100) }); row.ColumnDefinitions.Add(new());
            row.Children.Add(new TextBlock { Text = label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var text = new TextBlock { Text = value }; SetColumn(text, 1); row.Children.Add(text); about.Children.Add(row);
        }
        body.Children.Add(Panel(about));
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        body.HorizontalAlignment = HorizontalAlignment.Center;
        scroll.SizeChanged += (_,_) => body.Width = Math.Min(900,Math.Max(0,scroll.ActualWidth-24));
        SetRow(scroll, 1); Children.Add(scroll);
        void Surface() => Background = Palette.Get("UtilitySurfaceBrush", this);
        CornerRadius = new CornerRadius(12); Loaded += (_,_) => Surface(); ActualThemeChanged += (_,_) => Surface();
    }
    static (StackPanel Field, TimePickerFlyout Picker) ScheduleTime(string label, TimeSpan time)
    {
        var picker = new TimePickerFlyout { Time = time, ClockIdentifier = "24HourClock" };
        string Format(TimeSpan value) => value.ToString(@"hh\:mm", System.Globalization.CultureInfo.InvariantCulture);
        var button = new Button
        {
            Content = Format(time),
            Flyout = picker,
            MinWidth = 0,
            Height = 32,
            Padding = new Thickness(10, 0, 10, 0),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        void UpdateTime(TimeSpan value)
        {
            button.Content = Format(value);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{label} {Format(value)}");
        }
        UpdateTime(time);
        picker.TimePicked += (_, args) => UpdateTime(args.NewTime);
        var field = new StackPanel { Spacing = 5 };
        field.Children.Add(new TextBlock { Text = label });
        field.Children.Add(button);
        return (field, picker);
    }

    internal static Border Panel(UIElement content)
    {
        var panel = new Border { Child = content, Padding = new Thickness(24), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        void Theme()
        {
            panel.Background = Palette.Get("GlassPanelBrush", panel);
            panel.BorderBrush = Palette.Get("HairlineBrush", panel);
        }
        panel.ActualThemeChanged += (_,_) => Theme(); panel.Loaded += (_,_) => Theme(); return panel;
    }
}
