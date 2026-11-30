// Lucian UX/UI Prompt #021 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#021
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

// Day–night sky switch for the light / dark theme: the sun knob rolls across and becomes a cratered moon, the sky
// deepens, the clouds sink and the stars twinkle. A WPF port of the HTML original with its sizes, curves and timings.
namespace VietDang.VTool.Wpf
{
    internal sealed class DayNightSwitch : StackPanel
    {
        private static readonly CubicBezier Ease = new CubicBezier(.2, .8, .2, 1), Spring = new CubicBezier(.34, 1.45, .64, 1);
        private static readonly Color DayShadow = Color.FromArgb(178, 40, 110, 200), NightShadow = Color.FromArgb(230, 20, 24, 70);

        private readonly ToggleButton _button = new ToggleButton();
        private readonly Border _night;
        private readonly TranslateTransform _haloX = new TranslateTransform(), _knobX = new TranslateTransform(), _moonX = new TranslateTransform(78, 0);
        private readonly TranslateTransform _cloudsY = new TranslateTransform(), _starsY = new TranslateTransform(0, -30);
        private readonly RotateTransform _knobSpin = new RotateTransform(0, 39, 39);
        private readonly Ellipse _moon;
        private readonly Canvas _clouds, _stars;
        private readonly DropShadowEffect _shadow = new DropShadowEffect { BlurRadius = 34, ShadowDepth = 9, Direction = 270, Color = DayShadow, Opacity = 1 };
        private readonly Storyboard _twinkle = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };

        internal event Action<bool> Toggled;

        internal DayNightSwitch(bool night)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch;

            // The sky: a 224 × 94 pill, day gradient with the night gradient fading in on top.
            var sky = new Grid { Width = 224, Height = 94, ClipToBounds = true };
            sky.Clip = new RectangleGeometry(new Rect(0, 0, 224, 94), 47, 47);
            sky.Children.Add(new Border { Background = Vertical("#5DB7FF", "#9ED8FF") });
            _night = new Border { Background = Vertical("#141A3A", "#232C5C"), Opacity = 0 };
            sky.Children.Add(_night);

            var layers = new Canvas();
            // Halo: three soft rings around the sun's centre (47, 47).
            var halo = new Canvas { RenderTransform = _haloX };
            foreach (double d in new[] { 130.0, 176.0, 222.0 })
            {
                var ring = new Ellipse { Width = d, Height = d, Fill = new SolidColorBrush(Color.FromArgb(31, 255, 255, 255)) };
                Canvas.SetLeft(ring, 47 - d / 2);
                Canvas.SetTop(ring, 47 - d / 2);
                halo.Children.Add(ring);
            }
            layers.Children.Add(halo);

            // Stars: six dots, each twinkling on its own phase.
            _stars = new Canvas { Opacity = 0, RenderTransform = _starsY };
            double[,] stars = { { 30, 20, 4, 0 }, { 58, 56, 3, .6 }, { 86, 26, 4, 1.2 }, { 44, 72, 3, 1.8 }, { 110, 60, 2, .9 }, { 20, 46, 2, 1.5 } };
            for (int i = 0; i < stars.GetLength(0); i++) _stars.Children.Add(Star(stars[i, 0], stars[i, 1], stars[i, 2], stars[i, 3]));
            layers.Children.Add(_stars);

            // Clouds: puffs built from rounded pills, the paler cloud behind.
            _clouds = new Canvas { Width = 224, Height = 94, RenderTransform = _cloudsY };
            AddPuff("#E3F1FF", 224 - 20 - 96 - 44 + 8, 94 + 30 - 52 + 6 + 8, 80, 36);
            AddPuff("#E3F1FF", 224 - 20 - 96, 94 + 30 - 52, 96, 52);
            AddPuff("#FFFFFF", 224 + 10 - 120 - 80 + 10, 94 + 18 - 56 + 18 + 10, 100, 36);
            AddPuff("#FFFFFF", 224 + 10 - 120 - 46 + 6, 94 + 18 - 56 + 8 + 6, 108, 44);
            AddPuff("#FFFFFF", 224 + 10 - 120, 94 + 18 - 56, 120, 56);
            layers.Children.Add(_clouds);

            // Knob: the sun, with the moon sliding in over it at night; it rolls 130 px and turns 200°.
            var knob = new Grid { Width = 78, Height = 78 };
            var knobTransform = new TransformGroup();
            knobTransform.Children.Add(_knobSpin);
            knobTransform.Children.Add(_knobX);
            knob.RenderTransform = knobTransform;
            knob.Clip = new EllipseGeometry(new Point(39, 39), 39, 39);
            knob.Children.Add(new Ellipse { Fill = Radial("#FFF1A8", 0, "#FFD23F", .45, "#F8A91E", 1) });
            knob.Children.Add(new Ellipse { Fill = new RadialGradientBrush(Color.FromArgb(0, 200, 110, 0), Color.FromArgb(90, 200, 110, 0)) { GradientOrigin = new Point(.3, .25), Center = new Point(.3, .25), RadiusX = .9, RadiusY = .9 } });
            var moonLayer = new Grid { RenderTransform = _moonX };
            _moon = new Ellipse { Fill = Radial("#F4F6FB", 0, "#C9CFDD", .6, "#A9B0C2", 1), Opacity = 0 };
            moonLayer.Children.Add(_moon);
            var craters = new Canvas { IsHitTestVisible = false };
            craters.SetBinding(OpacityProperty, new System.Windows.Data.Binding("Opacity") { Source = _moon });
            craters.Children.Add(Crater(20, 16, 20));
            craters.Children.Add(Crater(46, 40, 14));
            craters.Children.Add(Crater(24, 48, 9));
            moonLayer.Children.Add(craters);
            knob.Children.Add(moonLayer);
            var knobHost = new Border { Child = knob, Effect = new DropShadowEffect { Color = Color.FromRgb(140, 80, 0), Opacity = .5, BlurRadius = 14, ShadowDepth = 4, Direction = 270 } };
            Canvas.SetLeft(knobHost, 8);
            Canvas.SetTop(knobHost, 8);
            layers.Children.Add(knobHost);
            sky.Children.Add(layers);

            var frame = new Border { Width = 224, Height = 94, CornerRadius = new CornerRadius(47), Child = sky, Effect = _shadow };


            _button.Content = frame;
            _button.IsChecked = night;
            _button.Cursor = Cursors.Hand;
            _button.Template = PlainTemplate();
            _button.FocusVisualStyle = FocusRing();
            AutomationProperties.SetName(_button, "Giao diện tối");
            _button.Checked += (s, e) => Apply(true, true);
            _button.Unchecked += (s, e) => Apply(false, true);

            // The original 224 px switch at half size, so it fits the sidebar and the stars still show.
            Children.Add(new Viewbox { Width = 112, Stretch = Stretch.Uniform, Child = _button, HorizontalAlignment = HorizontalAlignment.Center });
            Apply(night, false);
        }

        internal bool Night { get { return _button.IsChecked == true; } }

        private void Apply(bool night, bool animate)
        {
            bool motion = animate && SystemParameters.ClientAreaAnimation;
            Run(_night, OpacityProperty, night ? 1 : 0, 800, Ease, motion);
            Run(_haloX, TranslateTransform.XProperty, night ? 130 : 0, 900, Spring, motion);
            Run(_knobX, TranslateTransform.XProperty, night ? 130 : 0, 900, Spring, motion);
            Run(_knobSpin, RotateTransform.AngleProperty, night ? 200 : 0, 900, Spring, motion);
            Run(_moonX, TranslateTransform.XProperty, night ? 0 : 78, 800, Ease, motion);
            Run(_moon, OpacityProperty, night ? 1 : 0, 400, Ease, motion);
            Run(_cloudsY, TranslateTransform.YProperty, night ? 80 : 0, 800, Ease, motion);
            Run(_clouds, OpacityProperty, night ? 0 : 1, 600, Ease, motion);
            Run(_starsY, TranslateTransform.YProperty, night ? 0 : -30, 800, Ease, motion);
            Run(_stars, OpacityProperty, night ? 1 : 0, 600, Ease, motion);
            var shadow = new ColorAnimation(night ? NightShadow : DayShadow, TimeSpan.FromMilliseconds(motion ? 800 : 0)) { EasingFunction = Ease };
            _shadow.BeginAnimation(DropShadowEffect.ColorProperty, shadow);
            // Stars only twinkle while they can be seen, and not at all when Windows animations are off.
            if (night && SystemParameters.ClientAreaAnimation) _twinkle.Begin(_stars, true);
            else _twinkle.Stop(_stars);
            if (animate && Toggled != null) Toggled(night);
        }

        private static void Run(Animatable target, DependencyProperty property, double to, double ms, IEasingFunction ease, bool motion)
        {
            target.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromMilliseconds(motion ? ms : 0)) { EasingFunction = ease });
        }
        private static void Run(UIElement target, DependencyProperty property, double to, double ms, IEasingFunction ease, bool motion)
        {
            target.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromMilliseconds(motion ? ms : 0)) { EasingFunction = ease });
        }

        // @keyframes u021-tw {50% {opacity:.3; transform:scale(.6)}}, 2.4 s ease-in-out, each star on its own delay.
        private UIElement Star(double x, double y, double size, double delay)
        {
            var scale = new ScaleTransform(1, 1, size / 2, size / 2);
            var star = new Ellipse
            {
                Width = size, Height = size, Fill = Brushes.White, RenderTransform = scale,
                Effect = new DropShadowEffect { Color = Colors.White, BlurRadius = 6, ShadowDepth = 0, Opacity = 1 }
            };
            Canvas.SetLeft(star, x);
            Canvas.SetTop(star, y);
            var inOut = new KeySpline(.42, 0, .58, 1);
            TimeSpan start = TimeSpan.FromSeconds((2.4 - delay) % 2.4); // a negative CSS delay is the same phase, started later
            foreach (var target in new[] { Tuple.Create((DependencyObject)star, "Opacity", .3), Tuple.Create((DependencyObject)scale, "ScaleX", .6), Tuple.Create((DependencyObject)scale, "ScaleY", .6) })
            {
                var frames = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(2.4), RepeatBehavior = RepeatBehavior.Forever, BeginTime = start };
                frames.KeyFrames.Add(new SplineDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                frames.KeyFrames.Add(new SplineDoubleKeyFrame(target.Item3, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.2)), inOut));
                frames.KeyFrames.Add(new SplineDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.4)), inOut));
                Storyboard.SetTarget(frames, target.Item1);
                Storyboard.SetTargetProperty(frames, new PropertyPath(target.Item2));
                _twinkle.Children.Add(frames);
            }
            return star;
        }

        private void AddPuff(string color, double left, double top, double width, double height)
        {
            var puff = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(height / 2), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)) };
            Canvas.SetLeft(puff, left);
            Canvas.SetTop(puff, top);
            _clouds.Children.Add(puff);
        }

        private static UIElement Crater(double x, double y, double size)
        {
            var crater = new Ellipse
            {
                Width = size, Height = size, Fill = new SolidColorBrush(Color.FromRgb(0xA3, 0xAA, 0xBC)),
                Stroke = new SolidColorBrush(Color.FromArgb(46, 0, 0, 0)), StrokeThickness = 1
            };
            Canvas.SetLeft(crater, x);
            Canvas.SetTop(crater, y);
            return crater;
        }

        private static Brush Vertical(string top, string bottom)
        {
            return new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top), (Color)ColorConverter.ConvertFromString(bottom), 90);
        }

        private static Brush Radial(string a, double at, string b, double bt, string c, double ct)
        {
            var brush = new RadialGradientBrush { GradientOrigin = new Point(.35, .3), Center = new Point(.35, .3), RadiusX = .8, RadiusY = .8 };
            brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(a), at));
            brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(b), bt));
            brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(c), ct));
            return brush;
        }

        private static ControlTemplate PlainTemplate()
        {
            var template = new ControlTemplate(typeof(ToggleButton));
            template.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
            return template;
        }

        // :focus-visible {outline: 2px solid accent; outline-offset: 5px}
        private static Style FocusRing()
        {
            var ring = new FrameworkElementFactory(typeof(Border));
            ring.SetValue(Border.BorderThicknessProperty, new Thickness(2));
            ring.SetResourceReference(Border.BorderBrushProperty, "Ui.Blue");
            ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(52));
            ring.SetValue(MarginProperty, new Thickness(-5));
            var style = new Style(typeof(Control));
            style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Control)) { VisualTree = ring }));
            return style;
        }

        // CSS cubic-bezier() as a WPF easing function (y may overshoot 1, which is the spring).
        private sealed class CubicBezier : EasingFunctionBase
        {
            private readonly double _x1, _y1, _x2, _y2;
            internal CubicBezier(double x1, double y1, double x2, double y2) { _x1 = x1; _y1 = y1; _x2 = x2; _y2 = y2; EasingMode = EasingMode.EaseIn; }
            protected override double EaseInCore(double p)
            {
                if (p <= 0) return 0;
                if (p >= 1) return 1;
                double lo = 0, hi = 1, t = p;
                for (int i = 0; i < 20; i++)
                {
                    double x = B(_x1, _x2, t) - p;
                    if (Math.Abs(x) < 1e-5) break;
                    if (x > 0) hi = t; else lo = t;
                    t = (lo + hi) / 2;
                }
                return B(_y1, _y2, t);
            }
            private static double B(double a, double b, double t) { return 3 * a * t * (1 - t) * (1 - t) + 3 * b * t * t * (1 - t) + t * t * t; }
            protected override Freezable CreateInstanceCore() { return new CubicBezier(_x1, _y1, _x2, _y2); }
        }
    }
}