using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Trip.App.ViewModels;
namespace Trip.App.Behaviors;
public static class ReorderBehavior
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(ReorderBehavior), new PropertyMetadata(false, Changed));
    public static void SetEnabled(DependencyObject o, bool v) => o.SetValue(EnabledProperty, v); public static bool GetEnabled(DependencyObject o) => (bool)o.GetValue(EnabledProperty);
    static void Changed(DependencyObject o, DependencyPropertyChangedEventArgs e) { if (o is ListBox list && (bool)e.NewValue) new Controller(list); }
    static T? Parent<T>(DependencyObject? o) where T : DependencyObject { while (o != null) { if (o is T t) return t; o = VisualTreeHelper.GetParent(o); } return null; }
    sealed class Controller
    {
        readonly ListBox list; Point start; string? id; Insertion? marker;
        public Controller(ListBox list) { this.list = list; list.AllowDrop = true; list.PreviewMouseLeftButtonDown += Down; list.PreviewMouseMove += Move; list.DragOver += Over; list.Drop += Drop; list.DragLeave += (_, _) => Clear(); }
        void Down(object sender, MouseButtonEventArgs e) { var button = Parent<Button>(e.OriginalSource as DependencyObject); id = button?.Tag as string == "drag" ? (button.DataContext as ItemRow)?.Id : null; start = e.GetPosition(list); }
        void Move(object sender, MouseEventArgs e) { if (id == null || e.LeftButton != MouseButtonState.Pressed) return; var point = e.GetPosition(list); if (Math.Abs(point.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(point.X - start.X) < SystemParameters.MinimumHorizontalDragDistance) return; var current = id; id = null; try { DragDrop.DoDragDrop(list, new DataObject("TripPlanner.Item", current), DragDropEffects.Move); } finally { Clear(); } }
        void Over(object sender, DragEventArgs e) { if (!e.Data.GetDataPresent("TripPlanner.Item")) return; e.Handled = true; e.Effects = DragDropEffects.Move; var point = e.GetPosition(list); var scroll = Find<ScrollViewer>(list); if (point.Y < 45) scroll?.ScrollToVerticalOffset(scroll.VerticalOffset - 18); if (point.Y > list.ActualHeight - 45) scroll?.ScrollToVerticalOffset(scroll.VerticalOffset + 18); var item = Parent<ListBoxItem>(list.InputHitTest(point) as DependencyObject); Clear(); if (item != null) { bool bottom = e.GetPosition(item).Y > item.ActualHeight / 2; marker = new Insertion(item, bottom); AdornerLayer.GetAdornerLayer(item)?.Add(marker); } }
        void Drop(object sender, DragEventArgs e) { if (!e.Data.GetDataPresent("TripPlanner.Item")) return; e.Handled = true; var dragged = (string)e.Data.GetData("TripPlanner.Item"); var item = Parent<ListBoxItem>(list.InputHitTest(e.GetPosition(list)) as DependencyObject); string? before = null; if (item?.DataContext is ItemRow row) { var index = list.Items.IndexOf(row); if (e.GetPosition(item).Y > item.ActualHeight / 2) index++; if (index < list.Items.Count) before = ((ItemRow)list.Items[index]).Id; } Clear(); ((MainViewModel)list.DataContext).Reorder(dragged, before); }
        void Clear() { if (marker != null) { AdornerLayer.GetAdornerLayer(marker.AdornedElement)?.Remove(marker); marker = null; } }
        static T? Find<T>(DependencyObject o) where T : DependencyObject { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); if (c is T t) return t; var nested = Find<T>(c); if (nested != null) return nested; } return null; }
    }
    sealed class Insertion(UIElement target, bool bottom) : Adorner(target)
    {
        protected override void OnRender(DrawingContext dc) { var y = bottom ? AdornedElement.RenderSize.Height : 0; dc.DrawLine(new Pen((Brush)Application.Current.FindResource("Accent"), 3), new Point(0, y), new Point(AdornedElement.RenderSize.Width, y)); }
    }
}
