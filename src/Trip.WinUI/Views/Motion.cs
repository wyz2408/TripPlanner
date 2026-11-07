using System.Numerics;
using Microsoft.UI.Composition;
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
    // Cross-fades two stacked icons with a slight scale, e.g. the two states of a toggle.
    public static void Swap(UIElement from, UIElement to, bool animate)
    {
        from.Opacity = 1; to.Opacity = 1; // XAML opacity only hides the second icon before the first swap
        var outgoing = ElementCompositionPreview.GetElementVisual(from); var incoming = ElementCompositionPreview.GetElementVisual(to);
        foreach (var visual in new[] { outgoing, incoming }) { visual.StopAnimation("Opacity"); visual.StopAnimation("Scale"); }
        if (!animate || !Settings.AnimationsEnabled) { outgoing.Opacity = 0; incoming.Opacity = 1; outgoing.Scale = incoming.Scale = Vector3.One; return; }
        outgoing.CenterPoint = new Vector3(from.ActualSize / 2, 0); incoming.CenterPoint = new Vector3(to.ActualSize / 2, 0);
        var compositor = outgoing.Compositor;
        var decelerate = compositor.CreateCubicBezierEasingFunction(new Vector2(.1f, .9f), new Vector2(.2f, 1));
        ScalarKeyFrameAnimation Fade(float to, int ms) { var a = compositor.CreateScalarKeyFrameAnimation(); a.InsertKeyFrame(1, to, decelerate); a.Duration = TimeSpan.FromMilliseconds(ms); return a; }
        Vector3KeyFrameAnimation Scale(float from, float to, int ms) { var a = compositor.CreateVector3KeyFrameAnimation(); a.InsertKeyFrame(0, new Vector3(from, from, 1)); a.InsertKeyFrame(1, new Vector3(to, to, 1), decelerate); a.Duration = TimeSpan.FromMilliseconds(ms); return a; }
        outgoing.StartAnimation("Opacity", Fade(0, 120)); outgoing.StartAnimation("Scale", Scale(1, .7f, 160));
        incoming.StartAnimation("Opacity", Fade(1, 220)); incoming.StartAnimation("Scale", Scale(.7f, 1, 260));
    }
    // Slides an element that has just moved horizontally from where it was, on the compositor.
    public static void SlideX(UIElement element, double fromX, double milliseconds)
    {
        if (Math.Abs(fromX) < 1 || !Settings.AnimationsEnabled) return;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element); var compositor = visual.Compositor;
        var animation = compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(0, new Vector3((float)fromX, 0, 0)); animation.InsertKeyFrame(1, Vector3.Zero, compositor.CreateCubicBezierEasingFunction(new Vector2(.1f, .9f), new Vector2(.2f, 1)));
        animation.Duration = TimeSpan.FromMilliseconds(milliseconds);
        visual.StartAnimation("Translation", animation);
    }
    // CSS-style cubic-bezier easing evaluated on the CPU (Newton steps on x, then y), matching the compositor curve.
    public static double Ease(double t, double x1, double y1, double x2, double y2)
    {
        static double Curve(double s, double a, double b) => 3 * a * s * (1 - s) * (1 - s) + 3 * b * s * s * (1 - s) + s * s * s;
        static double Slope(double s, double a, double b) => 3 * a * (1 - s) * (1 - s) + 6 * (b - a) * s * (1 - s) + 3 * (1 - b) * s * s;
        double u = t;
        for (int i = 0; i < 8; i++) { double d = Slope(u, x1, x2); if (Math.Abs(d) < 1e-6) break; u = Math.Clamp(u - (Curve(u, x1, x2) - t) / d, 0, 1); }
        return Curve(u, y1, y2);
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
