using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Mousekey.Compact;

internal sealed class PageReveal : Animatable
{
    private readonly RadialGradientBrush inside = Motion.RevealMask(true);
    private readonly RadialGradientBrush outside = Motion.RevealMask(false);
    private readonly EllipseGeometry edge = new(), cutout = new();
    private int generation;
    private bool aboveOnTop = true;
    private Point origin;
    private static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        "Radius",typeof(double),typeof(PageReveal),new PropertyMetadata(.01d,
            (owner,change) => ((PageReveal)owner).SetRadius((double)change.NewValue)));
    protected override Freezable CreateInstanceCore() => new PageReveal();

    private void SetRadius(double radius)
    {
        inside.RadiusX = inside.RadiusY = outside.RadiusX = outside.RadiusY = radius;
        edge.RadiusX = edge.RadiusY = radius;
        cutout.RadiusX = cutout.RadiusY = radius * .86;
    }

    internal void Show(FrameworkElement host, FrameworkElement below, FrameworkElement above,
                       bool showAbove, bool animate, Point? from = null, Action? completed = null)
    {
        bool moving = above.OpacityMask != null;
        bool previouslyAbove = above.Visibility == Visibility.Visible;
        if (!moving && from.HasValue)
        {
            origin = from.Value;
            aboveOnTop = showAbove;
        }
        var top = aboveOnTop ? above : below;
        var bottom = aboveOnTop ? below : above;
        var destination = showAbove ? above : below;
        var previous = showAbove ? below : above;
        bool expanding = top == destination;
        double extent = Motion.RevealExtent(origin,host.RenderSize);
        double start = moving ? (double)GetValue(RadiusProperty)
                              : previouslyAbove == aboveOnTop ? extent : .01;
        double end = expanding ? extent : .01;
        int run = ++generation;
        BeginAnimation(RadiusProperty,null);
        SetValue(RadiusProperty,start);
        SetRadius(start);
        previous.IsHitTestVisible = false;
        destination.IsHitTestVisible = true;
        void Finish()
        {
            if (run != generation) return;
            BeginAnimation(RadiusProperty,null);
            below.OpacityMask = above.OpacityMask = null;
            below.Clip = above.Clip = null;
            previous.Visibility = showAbove ? Visibility.Hidden : Visibility.Collapsed;
            destination.Visibility = Visibility.Visible;
            completed?.Invoke();
        }
        if (!animate || !host.IsVisible || !SystemParameters.ClientAreaAnimation ||
            host.ActualWidth < 1 || host.ActualHeight < 1 || Math.Abs(end-start) < .5)
        { Finish(); return; }

        below.Visibility = above.Visibility = Visibility.Visible;
        inside.Center = inside.GradientOrigin = outside.Center = outside.GradientOrigin = origin;
        edge.Center = cutout.Center = origin;
        top.OpacityMask = inside;
        bottom.OpacityMask = outside;
        top.Clip = edge;
        bottom.Clip = new CombinedGeometry(GeometryCombineMode.Exclude,new RectangleGeometry(new Rect(host.RenderSize)),cutout);
        var duration = TimeSpan.FromMilliseconds((expanding ? 460 : 370) * Math.Clamp(Math.Abs(end-start)/extent,.18,1));
        var animation = new DoubleAnimation(start,end,duration) {
            EasingFunction = new SineEase { EasingMode=EasingMode.EaseInOut }, FillBehavior=FillBehavior.Stop
        };
        animation.Completed += (_,_) => Finish();
        BeginAnimation(RadiusProperty,animation);
    }
}
