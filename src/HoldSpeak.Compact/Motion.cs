using System;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Media;

namespace HoldSpeak.Compact;

public static class Motion
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.RegisterAttached(
        "Radius", typeof(CornerRadius), typeof(Motion), new PropertyMetadata(new CornerRadius()));

    public static void SetRadius(DependencyObject owner, CornerRadius value) => owner.SetValue(RadiusProperty, value);
    public static CornerRadius GetRadius(DependencyObject owner) => (CornerRadius)owner.GetValue(RadiusProperty);

    public static readonly DependencyProperty LevelProperty = DependencyProperty.RegisterAttached(
        "Level", typeof(double), typeof(Motion), new PropertyMetadata(0d,
            (owner, change) => FadeTo((UIElement)owner,(double)change.NewValue,145)));

    public static void SetLevel(DependencyObject owner,double value) => owner.SetValue(LevelProperty,value);
    public static double GetLevel(DependencyObject owner) => (double)owner.GetValue(LevelProperty);

    internal static RadialGradientBrush RevealMask(bool inside)
    {
        Color body = inside ? Colors.White : Colors.Transparent, edge = inside ? Colors.Transparent : Colors.White;
        var mask = new RadialGradientBrush { MappingMode=BrushMappingMode.Absolute, RadiusX=.01, RadiusY=.01 };
        mask.GradientStops.Add(new(body,0));
        mask.GradientStops.Add(new(body,.86));
        mask.GradientStops.Add(new(edge,1));
        return mask;
    }

    internal static double RevealExtent(Point origin, Size size)
    {
        double dx = Math.Max(origin.X,size.Width-origin.X), dy = Math.Max(origin.Y,size.Height-origin.Y);
        return Math.Sqrt(dx*dx + dy*dy)/.86 + 1;
    }

    internal static void FadeTo(UIElement element, double target, int milliseconds)
    {
        if ((double)element.GetAnimationBaseValue(UIElement.OpacityProperty) == target &&
            (target == 0 || element.Visibility == Visibility.Visible) &&
            (milliseconds != 0 || Math.Abs(element.Opacity-target)<.001)) return;
        double from = element.Visibility == Visibility.Visible ? element.Opacity : 0;
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = target;
        if (milliseconds == 0 || !SystemParameters.ClientAreaAnimation || Math.Abs(target - from) < .01)
        {
            element.Visibility = target == 0 ? Visibility.Collapsed : Visibility.Visible;
            return;
        }
        element.Visibility = Visibility.Visible;
        var fade = new DoubleAnimation(from,target,TimeSpan.FromMilliseconds(milliseconds)) {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop
        };
        if (target == 0) fade.Completed += (_,_) => {
            if ((double)element.GetAnimationBaseValue(UIElement.OpacityProperty) == 0) element.Visibility = Visibility.Collapsed;
        };
        element.BeginAnimation(UIElement.OpacityProperty,fade);
    }

}
