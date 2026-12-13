using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace ArchCommander.Services;

/// <summary>
/// Небольшой набор анимаций интерфейса. Все они выключаются настройкой
/// «Вид → Анимации» — тогда элементы сразу показываются в конечном состоянии.
/// </summary>
public static class UiAnimations
{
    public static bool Enabled => App.AnimationsEnabled;

    /// <summary>Плавное появление (только прозрачность).</summary>
    public static void FadeIn(UIElement element, int milliseconds = 220, double from = 0)
    {
        if (!Enabled)
        {
            element.Opacity = 1;
            return;
        }

        element.Opacity = from;

        var fade = new DoubleAnimation
        {
            From = from,
            To = 1,
            Duration = Duration(milliseconds),
            EnableDependentAnimation = true
        };

        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");

        Begin(null, fade);
    }

    /// <summary>Появление со сдвигом по вертикали.</summary>
    public static void FadeInWithSlide(UIElement element, double fromY = 8, int milliseconds = 200)
    {
        if (!Enabled)
        {
            element.Opacity = 1;
            element.RenderTransform = null;
            return;
        }

        var transform = new CompositeTransform { TranslateY = fromY };
        element.RenderTransform = transform;
        element.Opacity = 0;

        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = Duration(milliseconds),
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var slide = new DoubleAnimation
        {
            From = fromY,
            To = 0,
            Duration = Duration(milliseconds),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(slide, transform);
        Storyboard.SetTargetProperty(slide, "TranslateY");

        Begin(() =>
        {
            if (ReferenceEquals(element.RenderTransform, transform)) element.RenderTransform = null;
        }, fade, slide);
    }

    /// <summary>Появление с лёгким увеличением — для диалогов и оверлеев.</summary>
    public static void ScaleFadeIn(UIElement element, double fromScale = 0.96, int milliseconds = 190)
    {
        if (!Enabled)
        {
            element.Opacity = 1;
            element.RenderTransform = null;
            return;
        }

        var transform = new CompositeTransform { ScaleX = fromScale, ScaleY = fromScale };
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = transform;
        element.Opacity = 0;

        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = Duration(milliseconds),
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var scaleX = new DoubleAnimation
        {
            From = fromScale,
            To = 1,
            Duration = Duration(milliseconds),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(scaleX, transform);
        Storyboard.SetTargetProperty(scaleX, "ScaleX");

        var scaleY = new DoubleAnimation
        {
            From = fromScale,
            To = 1,
            Duration = Duration(milliseconds),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(scaleY, transform);
        Storyboard.SetTargetProperty(scaleY, "ScaleY");

        Begin(() =>
        {
            if (ReferenceEquals(element.RenderTransform, transform)) element.RenderTransform = null;
        }, fade, scaleX, scaleY);
    }

    /// <summary>Плавное исчезновение с последующим действием.</summary>
    public static void FadeOut(UIElement element, int milliseconds = 120, Action? completed = null)
    {
        if (!Enabled)
        {
            element.Opacity = 1;
            completed?.Invoke();
            return;
        }

        var fade = new DoubleAnimation
        {
            From = element.Opacity,
            To = 0,
            Duration = Duration(milliseconds),
            EnableDependentAnimation = true
        };

        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");

        Begin(() =>
        {
            element.Opacity = 1;
            completed?.Invoke();
        }, fade);
    }

    /// <summary>Короткая «вспышка» прозрачности — обращает внимание на изменение.</summary>
    public static void Pulse(UIElement element, int milliseconds = 260, double from = 0.35)
    {
        if (!Enabled) return;

        element.Opacity = from;

        var fade = new DoubleAnimation
        {
            From = from,
            To = 1,
            Duration = Duration(milliseconds),
            EnableDependentAnimation = true
        };

        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");

        Begin(null, fade);
    }

    private static Duration Duration(int milliseconds) => new(TimeSpan.FromMilliseconds(milliseconds));

    private static void Begin(Action? completed, params Timeline[] animations)
    {
        var storyboard = new Storyboard();
        foreach (var animation in animations) storyboard.Children.Add(animation);
        if (completed is not null) storyboard.Completed += (_, _) => completed();
        storyboard.Begin();
    }
}
