using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Trip.App.ViewModels;

namespace Trip.WinUI.Views;

// Header and action buttons belong to ContentDialog. Only this middle region scrolls.
public sealed class FormEditor : Grid, IDisposable
{
    readonly FormViewModel model;
    internal FormViewModel Model => model;
    readonly StackPanel sections = new() { Spacing = 20 };
    readonly InfoBar errors = new() { Severity = InfoBarSeverity.Error, IsClosable = false };
    readonly ScrollViewer scroll;
    bool queued;
    bool disposed;
    bool scrollToTop;
    sealed record FieldEditor(FrameworkElement View, Action<Field> Update, Action Release);
    readonly Dictionary<string, FieldEditor> editors = [];
    readonly Dictionary<string, StackPanel> groups = [];
    readonly Dictionary<string, TextBlock> subheadings = [];
    readonly Dictionary<string, Grid> rows = [];
    readonly Dictionary<string, Button> buttons = [];
    readonly Dictionary<string, StackPanel> actionRows = [];
    bool synchronizing;

    public FormEditor(FormViewModel model)
    {
        this.model = model;
        Width = Math.Min(660, Math.Max(300, App.Main.RootElement.ActualWidth - 100));
        MaxHeight = Math.Max(220, App.Main.RootElement.ActualHeight - 220);
        RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        scroll = new ScrollViewer { Content = sections, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 12, 0) };
        Children.Add(scroll); SetRow(errors, 1); Children.Add(errors);
        Build();
        model.Sections.CollectionChanged += OnSectionsChanged;
        model.PropertyChanged += OnModelChanged;
        model.ChildRequested += ShowChild;
        model.ScrollToTopRequested += OnScrollToTop;
    }

    // ContentDialog reparents its content while opening. Unloaded is not disposal.
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        model.Sections.CollectionChanged -= OnSectionsChanged;
        model.PropertyChanged -= OnModelChanged;
        model.ChildRequested -= ShowChild;
        model.ScrollToTopRequested -= OnScrollToTop;
        ReleaseEditors();
    }

    void ShowChild(FormViewModel child)
    {
        var editor = new FormEditor(child) { Width = Math.Min(380, Width), MaxHeight = Math.Max(120, MaxHeight - 100) };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(Heading(child.Title));
        content.Children.Add(editor);
        var flyout = new Flyout { Content = content, ShouldConstrainToRootBounds = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消" };
        cancel.Click += (_, _) => flyout.Hide();
        actions.Children.Add(cancel);
        actions.Children.Add(new Button { Content = child.SubmitLabel, Command = child.SaveCommand });
        content.Children.Add(actions);
        child.Saved += flyout.Hide;
        flyout.Closed += (_, _) => { child.Saved -= flyout.Hide; editor.Dispose(); };
        flyout.ShowAt(buttons.Values.FirstOrDefault(b => Equals(b.Content, child.Title)) as FrameworkElement ?? this);
    }

    void OnSectionsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => QueueBuild();
    void OnScrollToTop() { scrollToTop = true; QueueBuild(); }
    void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(model.Error)) { errors.Message = model.Error; errors.IsOpen = model.Error != ""; }
    }
    void ReleaseEditors()
    {
        foreach (var editor in editors.Values) editor.Release();
        editors.Clear(); groups.Clear(); subheadings.Clear(); rows.Clear(); buttons.Clear(); actionRows.Clear();
    }

    void QueueBuild()
    {
        if (queued || disposed) return;
        queued = true;
        double offset = scroll.VerticalOffset;
        DispatcherQueue.TryEnqueue(() =>
        {
            queued = false; if (disposed) return; Build();
            double target = scrollToTop ? 0 : offset;
            scrollToTop = false;
            DispatcherQueue.TryEnqueue(() => { if (!disposed) scroll.ChangeView(null, target, null, true); });
        });
    }

    // Preserve native control instances and focus. A conditional field change must
    // not tear down unrelated controls or restart their pointer/focus animations.
    void Build()
    {
        synchronizing = true;
        try
        {
            var usedEditors = new HashSet<string>();
            var usedGroups = new HashSet<string>();
            var usedRows = new HashSet<string>();
            var usedSubheadings = new HashSet<string>();
            var usedButtons = new HashSet<string>();
            var desiredGroups = new List<UIElement>();
            var occurrences = new Dictionary<string, int>();
            foreach (var section in model.Sections.Where(s => s.Title != "" || s.Fields.Count > 0 || s.Actions.Count > 0))
            {
                occurrences.TryGetValue(section.Title, out int occurrence);
                occurrences[section.Title] = occurrence + 1;
                string groupKey = section.Title + "#" + occurrence;
                usedGroups.Add(groupKey);
                if (!groups.TryGetValue(groupKey, out var group))
                {
                    group = new StackPanel { Spacing = section.CompactRow ? 4 : 12 };
                    groups.Add(groupKey, group);
                    if (section.Title != "")
                    {
                        var rule = new Border
                        {
                            BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 7),
                            Child = Heading(section.Title)
                        };
                        void PaintRule() => rule.BorderBrush = Palette.Get("SectionRuleBrush", rule);
                        rule.Loaded += (_, _) => PaintRule();
                        rule.ActualThemeChanged += (_, _) => PaintRule();
                        group.Children.Add(rule);
                    }
                }
                var desired = new List<UIElement>();
                if (section.Title != "") desired.Add(group.Children[0]);
                var fields = section.Fields.ToList();
                var remembered = fields.FirstOrDefault(f => f.Label is "已用住宿地点" or "常用平台");
                fields.RemoveAll(f => f == remembered);
                var fieldOccurrences = new Dictionary<string, int>();
                Grid? inlineRow = null;
                List<UIElement>? inlineFields = null;
                for (int i = 0; i < fields.Count;)
                {
                    var first = fields[i++];
                    if (first.GroupHeading != "")
                    {
                        string headingKey = groupKey + "/heading/" + first.GroupHeading;
                        usedSubheadings.Add(headingKey);
                        if (!subheadings.TryGetValue(headingKey, out var subheading))
                        {
                            subheading = Heading(first.GroupHeading);
                            subheading.FontSize = 14;
                            subheading.Margin = new Thickness(0, 8, 0, 0);
                            subheadings.Add(headingKey, subheading);
                        }
                        desired.Add(subheading);
                    }
                    var chunk = new List<Field> { first };
                    if (first.RowGroup != "")
                        while (i < fields.Count && fields[i].RowGroup == first.RowGroup) chunk.Add(fields[i++]);
                    else if (first.Kind != "Multiline" && i < fields.Count && fields[i].RowGroup == "" && fields[i].GroupHeading == "" && fields[i].Kind != "Multiline") chunk.Add(fields[i++]);
                    string rowKey = groupKey + "/" + desired.Count;
                    usedRows.Add(rowKey);
                    if (!rows.TryGetValue(rowKey, out var row)) rows.Add(rowKey, row = new Grid { ColumnSpacing = 14, Transitions = new TransitionCollection { new RepositionThemeTransition() } });
                    while (row.ColumnDefinitions.Count < chunk.Count) row.ColumnDefinitions.Add(new());
                    while (row.ColumnDefinitions.Count > chunk.Count) row.ColumnDefinitions.RemoveAt(row.ColumnDefinitions.Count - 1);
                    var controls = new List<UIElement>();
                    foreach (var field in chunk)
                    {
                        string identity = field.Label + "/" + field.Kind;
                        fieldOccurrences.TryGetValue(identity, out int fieldOccurrence);
                        fieldOccurrences[identity] = fieldOccurrence + 1;
                        string key = groupKey + "/" + identity + "#" + fieldOccurrence;
                        usedEditors.Add(key);
                        if (!editors.TryGetValue(key, out var editor))
                            editors.Add(key, editor = Editor(field, field.Label is "住宿地点" or "预订平台 / 商家" ? remembered : null, section.CompactRow));
                        else editor.Update(field);
                        int column = controls.Count;
                        row.ColumnDefinitions[column].Width = new GridLength(field.RowGroup != "" && field.Label.EndsWith("行程日") ? 1.6 : 1, GridUnitType.Star);
                        if (section.CompactRow && field.Kind == "Check") row.ColumnDefinitions[column].Width = GridLength.Auto;
                        SetColumn(editor.View, column);
                        controls.Add(editor.View);
                    }
                    if (section.InlineActions) { inlineRow = row; inlineFields = controls; }
                    else Sync(row, controls);
                    desired.Add(row);
                }
                var desiredActions = new List<UIElement>();
                for (int i = 0; i < section.Actions.Count; i++)
                {
                    var action = section.Actions[i];
                    string key = groupKey + "/action/" + action.Label;
                    usedButtons.Add(key);
                    if (!buttons.TryGetValue(key, out var button))
                        buttons.Add(key, button = new Button { Content = action.Label, MinHeight = 36 });
                    button.Command = action.Command;
                    desiredActions.Add(button);
                }
                if (section.InlineActions && inlineRow != null && inlineFields != null)
                {
                    foreach (var action in desiredActions)
                    {
                        inlineRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                        SetColumn((FrameworkElement)action, inlineFields.Count);
                        ((FrameworkElement)action).Height = 40;
                        ((FrameworkElement)action).VerticalAlignment = VerticalAlignment.Top;
                        ((FrameworkElement)action).Margin = new Thickness(0, section.CompactRow ? 0 : 26, 0, 0);
                        inlineFields.Add(action);
                    }
                    Sync(inlineRow, inlineFields);
                }
                else if (desiredActions.Count > 0)
                {
                    if (!actionRows.TryGetValue(groupKey, out var actions))
                        actionRows.Add(groupKey, actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 });
                    Sync(actions, desiredActions);
                    desired.Add(actions);
                }
                Sync(group, desired);
                desiredGroups.Add(group);
            }
            Sync(sections, desiredGroups);
            foreach (var key in editors.Keys.Where(k => !usedEditors.Contains(k)).ToArray()) { editors[key].Release(); editors.Remove(key); }
            foreach (var key in groups.Keys.Where(k => !usedGroups.Contains(k)).ToArray()) { groups.Remove(key); actionRows.Remove(key); }
            foreach (var key in subheadings.Keys.Where(k => !usedSubheadings.Contains(k)).ToArray()) subheadings.Remove(key);
            foreach (var key in rows.Keys.Where(k => !usedRows.Contains(k)).ToArray()) rows.Remove(key);
            foreach (var key in buttons.Keys.Where(k => !usedButtons.Contains(k)).ToArray()) buttons.Remove(key);
        }
        finally { synchronizing = false; }
    }

    static void Sync(Panel parent, IReadOnlyList<UIElement> desired)
    {
        for (int i = parent.Children.Count - 1; i >= 0; i--)
            if (!desired.Contains(parent.Children[i])) parent.Children.RemoveAt(i);
        for (int i = 0; i < desired.Count; i++)
        {
            var element = desired[i];
            if (i < parent.Children.Count && ReferenceEquals(parent.Children[i], element)) continue;
            if (VisualTreeHelper.GetParent(element) is Panel previous) previous.Children.Remove(element);
            parent.Children.Insert(i, element);
        }
    }

    static TextBlock Heading(string text)
    {
        var heading = new TextBlock { Text = text, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        void Paint() => heading.Foreground = Palette.Get("SectionHeadingBrush", heading);
        heading.Loaded += (_,_) => Paint(); heading.ActualThemeChanged += (_,_) => Paint(); return heading;
    }

    FieldEditor Editor(Field field, Field? remembered = null, bool compact = false)
    {
        var container = new StackPanel { Spacing = 6 };
        bool inlineCheckLabel = field.Kind == "Check" && field.RowGroup == "transportOptions";
        if (!compact && !inlineCheckLabel)
        {
            var label = new TextBlock { Text = field.Label, FontSize = 13, MinHeight = 20, TextWrapping = TextWrapping.Wrap };
            void PaintLabel() => label.Foreground = Palette.Get("TextFillColorSecondaryBrush", label);
            label.Loaded += (_, _) => PaintLabel();
            label.ActualThemeChanged += (_, _) => PaintLabel();
            container.Children.Add(label);
        }
        FrameworkElement control;
        if (field.Kind == "Check")
        {
            var check = new CheckBox { MinWidth = 32, VerticalAlignment = VerticalAlignment.Center };
            if (inlineCheckLabel) check.Content = field.Label;
            else if (field.Label == "跨天行程") check.Content = "结束日期跨天时勾选此项";
            check.SetBinding(CheckBox.IsCheckedProperty, Bind(field, nameof(field.Flag))); control = check;
        }
        else if (field.Kind == "Choice")
        {
            var combo = new ClickComboBox { ItemsSource = field.Choices, DisplayMemberPath = "Label", SelectedValuePath = "Key", HorizontalAlignment = HorizontalAlignment.Stretch, SelectedValue = field.Value };
            combo.SelectionChanged += (_, _) =>
            {
                if (synchronizing || combo.SelectedValue is not string value) return;
                field.Value = value;
                if (field.Value != value) combo.SelectedValue = field.Value;
            };
            control = combo;
        }
        else if (field.Hint.StartsWith("HH:mm")) control = new TimeInput(field);
        else if (field.Label == "日期" && field.MaxLength == 10)
        {
            var date = new CalendarDatePicker { PlaceholderText = "选择日期", HorizontalAlignment = HorizontalAlignment.Stretch, DateFormat = "{year.full}-{month.integer(2)}-{day.integer(2)}" };
            if (DateTime.TryParseExact(field.Value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var value)) date.Date = new DateTimeOffset(value);
            date.DateChanged += (_, _) => { if (!synchronizing) field.Value = date.Date?.ToString("yyyy-MM-dd") ?? ""; };
            // Same as ClickComboBox: keep the calendar inside the window so it never shows a stale busy cursor.
            date.Loaded += (_, _) => { if (VisualTreeHelper.GetChildrenCount(date) > 0 && VisualTreeHelper.GetChild(date, 0) is FrameworkElement root && Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.GetAttachedFlyout(root) is { } calendar && !calendar.IsOpen) calendar.ShouldConstrainToRootBounds = true; };
            control = date;
        }
        else if (field.Kind == "Number")
        {
            var number = new TextBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = field.Hint, InputScope = new Microsoft.UI.Xaml.Input.InputScope { Names = { new Microsoft.UI.Xaml.Input.InputScopeName { NameValue = Microsoft.UI.Xaml.Input.InputScopeNameValue.Number } } } };
            number.SetBinding(TextBox.TextProperty, Bind(field, nameof(field.Value)));
            control = number;
        }
        else if (field.Kind == "Toggle")
        {
            var toggle = new ToggleSwitch { OnContent = "开启", OffContent = "关闭" };
            toggle.SetBinding(ToggleSwitch.IsOnProperty, Bind(field, nameof(field.Flag))); control = toggle;
        }
        else
        {
            bool multiline = field.Kind == "Multiline";
            var text = new TextBox { MaxLength = field.MaxLength, AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = multiline ? 80 : 0, PlaceholderText = field.Hint };
            text.SetBinding(TextBox.TextProperty, Bind(field, nameof(field.Value))); control = text;
        }
        if (control is Control input)
        {
            input.MinHeight = field.Kind == "Multiline" ? 88 : 40;
            input.VerticalContentAlignment = field.Kind == "Multiline" ? VerticalAlignment.Top : VerticalAlignment.Center;
            if (input is TextBox) input.Padding = new Thickness(11, 9, 11, 9);
            if (field.Kind != "Multiline" && input is not ToggleSwitch) input.Height = 40;
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, field.Label);
        control.IsHitTestVisible = !field.ReadOnly;
        if (control is Control c) c.IsEnabled = !field.ReadOnly;
        if (remembered != null)
        {
            var line = new Grid { ColumnSpacing = 8 };
            line.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            line.Children.Add(control);
            var menu = new MenuFlyout { ShouldConstrainToRootBounds = true };
            foreach (var choice in remembered.Choices.Where(c => !string.IsNullOrWhiteSpace(c.Key)))
            {
                var option = new MenuFlyoutItem { Text = choice.Label };
                option.Click += (_, _) => { field.Value = choice.Key; if (control is TextBox input) input.Text = field.Value; };
                menu.Items.Add(option);
            }
            var recall = new Button { Content = remembered.Label == "常用平台" ? "常用平台" : "已用地点", Flyout = menu, Height = 40, Padding = new Thickness(10, 0, 10, 0), IsEnabled = menu.Items.Count > 0 };
            Grid.SetColumn(recall, 1); line.Children.Add(recall); container.Children.Add(line);
        }
        else container.Children.Add(control);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        void PaintError() => error.Foreground = Palette.Get("DangerTextBrush", error);
        PaintError(); error.ActualThemeChanged += (_, _) => PaintError();
        error.SetBinding(TextBlock.TextProperty, new Binding { Source = field, Path = new PropertyPath(nameof(field.Error)) });
        error.Visibility = field.Error == "" ? Visibility.Collapsed : Visibility.Visible;
        System.ComponentModel.PropertyChangedEventHandler handler = (_, e) => { if (e.PropertyName == nameof(field.Error)) error.Visibility = field.Error == "" ? Visibility.Collapsed : Visibility.Visible; };
        field.PropertyChanged += handler;
        container.Children.Add(error);
        void Update(Field next)
        {
            field.PropertyChanged -= handler;
            field = next;
            field.PropertyChanged += handler;
            switch (control)
            {
                case CheckBox check: check.SetBinding(CheckBox.IsCheckedProperty, Bind(field, nameof(field.Flag))); break;
                case ComboBox combo:
                    // Keep an open flyout and its item containers when choices are unchanged.
                    if (combo.ItemsSource is not IEnumerable<Choice> choices || !choices.SequenceEqual(field.Choices)) combo.ItemsSource = field.Choices;
                    if (!Equals(combo.SelectedValue, field.Value)) combo.SelectedValue = field.Value;
                    break;
                case TextBox text:
                    text.SetBinding(TextBox.TextProperty, Bind(field, nameof(field.Value)));
                    break;
                case ToggleSwitch toggle:
                    toggle.SetBinding(ToggleSwitch.IsOnProperty, Bind(field, nameof(field.Flag)));
                    break;
                case TimeInput time: time.UpdateField(field); break;
                case CalendarDatePicker date:
                    if (DateTime.TryParseExact(field.Value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var value))
                    { if (date.Date?.Date != value.Date) date.Date = new DateTimeOffset(value); }
                    else date.Date = null;
                    break;
            }
            if (control is Control input) input.IsEnabled = !field.ReadOnly;
            control.IsHitTestVisible = !field.ReadOnly;
            error.SetBinding(TextBlock.TextProperty, new Binding { Source = field, Path = new PropertyPath(nameof(field.Error)) });
            error.Visibility = field.Error == "" ? Visibility.Collapsed : Visibility.Visible;
        }
        return new FieldEditor(container, Update, () => field.PropertyChanged -= handler);
    }
    static Binding Bind(Field field, string property) => new() { Source = field, Path = new PropertyPath(property), Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
}
