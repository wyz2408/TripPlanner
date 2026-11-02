using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;
using Microsoft.UI.Xaml.Media.Animation;

namespace Trip.WinUI.Views;
public static class Motion
{
    static readonly UISettings Settings = new();
    sealed class AnimationState { public long Started; public Storyboard? Storyboard; public TaskCompletionSource? Completion; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UIElement, AnimationState> Animations = new();
    public static bool Enabled => Settings.AnimationsEnabled;
    public static void Reset(UIElement element)
    {
        Stop(element);
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Translation"); visual.StopAnimation("Opacity");
        visual.Properties.InsertVector3("Translation", Vector3.Zero); visual.Opacity = 1;
    }
    public static Task Exit(UIElement element) => Play(element, new PopOutThemeAnimation());
    public static Task FadeOut(UIElement element) => Play(element, new FadeOutThemeAnimation());
    public static void Offset(UIElement element, double y)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(1, new Vector3(0, (float)y, 0));
        animation.Duration = TimeSpan.FromMilliseconds(240);
        if (Settings.AnimationsEnabled) visual.StartAnimation("Translation", animation);
        else visual.Properties.InsertVector3("Translation", new Vector3(0,(float)y,0));
    }
    public static void Fade(UIElement element, float from = .15f)
    {
        if (!Settings.AnimationsEnabled) return;
        var state = Animations.GetOrCreateValue(element);
        long now = Environment.TickCount64;
        if (now - state.Started < 180) return;
        state.Started = now;
        // Composition opacity also works on recycled ListView containers, whose
        // theme-animation target names are scoped inside separate templates.
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(0, from); animation.InsertKeyFrame(1, 1);
        animation.Duration = TimeSpan.FromMilliseconds(180);
        visual.StartAnimation("Opacity", animation);
    }
    public static void Reposition(UIElement element, double fromY)
    {
        if (Math.Abs(fromY) < 1 || !Settings.AnimationsEnabled) return;
        _ = Play(element, new RepositionThemeAnimation { FromVerticalOffset = fromY, FromHorizontalOffset = 0 });
    }
    public static async Task Settle(UIElement element, double x, double y)
    {
        if (!Settings.AnimationsEnabled) return;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(0, Vector3.Zero);
        animation.InsertKeyFrame(1, new Vector3((float)x, (float)y, 0));
        animation.Duration = TimeSpan.FromMilliseconds(180);
        using var batch = visual.Compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
        var completion = new TaskCompletionSource();
        batch.Completed += (_, _) => completion.TrySetResult();
        visual.StartAnimation("Translation", animation); batch.End();
        await completion.Task;
    }
    public static void Enter(UIElement element)
    {
        _ = Play(element, new PopInThemeAnimation { FromVerticalOffset = 12, FromHorizontalOffset = 0 });
    }
    static void Stop(UIElement element)
    {
        if (!Animations.TryGetValue(element, out var state)) return;
        state.Storyboard?.Stop(); state.Completion?.TrySetResult();
        state.Storyboard = null; state.Completion = null;
    }
    static Task Play(UIElement element, Timeline animation)
    {
        Stop(element);
        if (!Enabled) return Task.CompletedTask;
        var state = Animations.GetOrCreateValue(element);
        // Preserve native easing and spatial effects, with a slightly quicker
        // response. Stop(element) above prevents interrupted actions queuing up.
        var storyboard = new Storyboard { SpeedRatio = 1.15 };
        var completion = new TaskCompletionSource();
        Storyboard.SetTarget(animation, element); storyboard.Children.Add(animation);
        state.Storyboard = storyboard; state.Completion = completion;
        storyboard.Completed += (_, _) => completion.TrySetResult();
        storyboard.Begin(); return completion.Task;
    }
}
