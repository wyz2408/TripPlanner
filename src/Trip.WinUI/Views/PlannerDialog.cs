using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Trip.WinUI.Views;

// Resolve parts in this dialog's own template namescope. Searching the visual
// tree can reach other popups retained by WinUI and animate the wrong dialog.
public sealed class PlannerDialog : ContentDialog
{
    public bool ConfirmOnRight { get; set; }
    Storyboard? entering, leaving;
    TaskCompletionSource? completion;
    internal FrameworkElement? Part(string name) => GetTemplateChild(name) as FrameworkElement;

    public PlannerDialog()
    {
        DefaultStyleKey = typeof(ContentDialog);
        Template = (Microsoft.UI.Xaml.Controls.ControlTemplate)Application.Current.Resources["PlannerDialogTemplate"];
        Opened += (_, _) =>
        {
            App.Main.TutorialDialogOpened(this);
            if (ConfirmOnRight && Part("PrimaryButton") is Button confirm && Part("CloseButton") is Button cancel)
            { Grid.SetColumn(cancel, 0); Grid.SetColumn(confirm, 4); }
            if (Motion.Enabled) VisualStateManager.GoToState(this, "PlannerEntered", false);
        };
        Closing += async (_, args) =>
        {
            if (args.Cancel || !Motion.Enabled || leaving == null) return;
            var deferral = args.GetDeferral();
            try
            {
                completion = new TaskCompletionSource();
                if (VisualStateManager.GoToState(this, "PlannerLeaving", false)) await completion.Task;
            }
            finally { deferral.Complete(); }
        };
        Closed += (_, _) => { App.Main.TutorialDialogClosed(this); entering?.Stop(); leaving?.Stop(); completion?.TrySetResult(); };
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (Part("CommandSpace") is Grid commands)
        {
            // Preserve native state-managed button columns and keyboard handling.
            commands.HorizontalAlignment = HorizontalAlignment.Right;
            commands.MaxWidth = string.IsNullOrEmpty(SecondaryButtonText) ? 280 : 400;
            foreach (var button in commands.Children.OfType<Button>()) button.MinWidth = 80;
        }
        // Animate only the body, not the smoke layer. Native theme animations
        // resolve BackgroundElement in this template's own XAML namescope.
        if (Part("Container") is FrameworkElement container)
        {
            var states = VisualStateManager.GetVisualStateGroups(container).First(g => g.Name == "PlannerMotionStates");
            entering = states.States.First(s => s.Name == "PlannerEntered").Storyboard;
            leaving = states.States.First(s => s.Name == "PlannerLeaving").Storyboard;
            leaving.Completed += (_, _) => completion?.TrySetResult();
            if (Motion.Enabled) VisualStateManager.GoToState(this, "PlannerReady", false);
        }
    }
}
