using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LocalBackup.App;

/// <summary>What the picture and its colours express.</summary>
public enum Mood { Good, Working, Returning, Bad, Missing, Away }

internal static class Paint
{
    public static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    public static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
    public static SolidColorBrush Brush(string hex, double opacity = 1) => Frozen(new SolidColorBrush(C(hex)) { Opacity = opacity });
    public static Brush Tone(Mood m) => m switch { Mood.Good => Green, Mood.Working or Mood.Returning => Blue, Mood.Away => Pale, _ => Orange };
    private static readonly Brush Green = Brush("#5DF2B0"), Blue = Brush("#6FDCFF"), Orange = Brush("#FFB27A"), Pale = Brush("#9FC3EE");
}

/// <summary>The blue panel behind pictures and numbers.</summary>
public sealed class Stage : Decorator
{
    public static readonly DependencyProperty MoodProperty = DependencyProperty.Register(nameof(Mood), typeof(Mood), typeof(Stage), new FrameworkPropertyMetadata(Mood.Good, FrameworkPropertyMetadataOptions.AffectsRender));
    public Mood Mood { get => (Mood)GetValue(MoodProperty); set => SetValue(MoodProperty, value); }
    private const double Radius = 20;

    // The colours are painted once and kept as a picture, so moving things in front of them costs little.
    private readonly DrawingVisual _back = new() { CacheMode = new BitmapCache() };

    public Stage() { TextElement.SetForeground(this, Brushes.White); AddVisualChild(_back); }
    protected override int VisualChildrenCount => base.VisualChildrenCount + 1;
    protected override Visual GetVisualChild(int index) => index == 0 ? _back : base.GetVisualChild(index - 1);
    protected override void OnDpiChanged(DpiScale a, DpiScale b) { base.OnDpiChanged(a, b); InvalidateVisual(); }

    protected override void OnRender(DrawingContext _)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        _back.CacheMode = new BitmapCache(VisualTreeHelper.GetDpi(this).DpiScaleX);
        using var dc = _back.RenderOpen();
        var box = new Rect(0, 0, w, h);
        double a = 115 * Math.PI / 180, dx = Math.Sin(a), dy = -Math.Cos(a), len = (Math.Abs(w * dx) + Math.Abs(h * dy)) / 2;
        var back = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new(w / 2 - dx * len, h / 2 - dy * len), EndPoint = new(w / 2 + dx * len, h / 2 + dy * len) };
        back.GradientStops.Add(new(Paint.C("#06152F"), 0)); back.GradientStops.Add(new(Paint.C("#0A2F6B"), .55)); back.GradientStops.Add(new(Paint.C("#0B57B0"), 1));
        dc.DrawRoundedRectangle(back, null, box, Radius, Radius);
        dc.DrawRoundedRectangle(Glow(Mood is Mood.Bad or Mood.Missing ? "#61FF9254" : "#803FD0FF", w * .8, h * .7, 460, 380), null, box, Radius, Radius);
        dc.DrawRoundedRectangle(Glow("#8C5A6BFF", w * .02, 0, 480, 360), null, box, Radius, Radius);
    }

    private static RadialGradientBrush Glow(string color, double x, double y, double rx, double ry)
    {
        var c = Paint.C(color);
        return new(c, Color.FromArgb(0, c.R, c.G, c.B)) { MappingMode = BrushMappingMode.Absolute, Center = new(x, y), GradientOrigin = new(x, y), RadiusX = rx, RadiusY = ry };
    }

    /// <summary>After the setup the narrow panel grows into the wide one.</summary>
    public void Unfold(double from)
    {
        if (!SystemParameters.ClientAreaAnimation || ActualWidth <= from) return;
        var clip = new RectangleGeometry(new(from, 0, ActualWidth - from, ActualHeight), Radius, Radius);
        Clip = clip;
        var move = new RectAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(.75) };
        move.KeyFrames.Add(new SplineRectKeyFrame(new(0, 0, ActualWidth, ActualHeight), KeyTime.FromPercent(1), new KeySpline(.2, .8, .2, 1)));
        move.Completed += (_, _) => Clip = null;
        clip.BeginAnimation(RectangleGeometry.RectProperty, move);
    }
}

/// <summary>Progress ring around a symbol or a number.</summary>
public sealed class Ring : FrameworkElement
{
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(nameof(Fraction), typeof(double), typeof(Ring), new(0d, (o, e) => ((Ring)o).Glide((double)e.NewValue)));
    private static readonly DependencyProperty ShownProperty = DependencyProperty.Register("Shown", typeof(double), typeof(Ring), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(Ring), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Brush), typeof(Ring), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Fraction { get => (double)GetValue(FractionProperty); set => SetValue(FractionProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public double Thickness { get; set; } = 7;

    private void Glide(double to) => BeginAnimation(ShownProperty, new DoubleAnimation(to, TimeSpan.FromSeconds(SystemParameters.ClientAreaAnimation && IsVisible ? .25 : 0)));

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight), r = size * 66 / 148, m = size / 2, f = Math.Clamp((double)GetValue(ShownProperty), 0, 1);
        dc.DrawEllipse(null, new(Track, Thickness), new(m, m), r, r);
        if (f <= 0) return;
        var pen = new Pen(Fill, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (f > .999) { dc.DrawEllipse(null, pen, new(m, m), r, r); return; }
        var end = new Point(m + r * Math.Sin(2 * Math.PI * f), m - r * Math.Cos(2 * Math.PI * f));
        dc.DrawGeometry(null, pen, new PathGeometry([new PathFigure(new(m, m - r), [new ArcSegment(end, new(r, r), 0, f > .5, SweepDirection.Clockwise, true)], false)]));
    }
}

/// <summary>Turns while something is being looked for.</summary>
public sealed class Spin : FrameworkElement
{
    private readonly RotateTransform _turn = new();
    public Spin()
    {
        RenderTransform = _turn; RenderTransformOrigin = new(.5, .5);
        IsVisibleChanged += (_, _) => _turn.BeginAnimation(RotateTransform.AngleProperty, IsVisible ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(SystemParameters.ClientAreaAnimation ? .9 : 3)) { RepeatBehavior = RepeatBehavior.Forever } : null);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double m = ActualWidth / 2, r = m - 1.25;
        dc.DrawEllipse(null, new((Brush)FindResource("Track"), 2.5), new(m, m), r, r);
        var arc = new PathFigure(new(m, m - r), [new ArcSegment(new(m + r, m), new(r, r), 0, false, SweepDirection.Clockwise, true)], false);
        dc.DrawGeometry(null, new((Brush)FindResource("Accent"), 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, new PathGeometry([arc]));
    }
}

/// <summary>Small pictures seen from the same angle as the big one: drive, nas, stick, raw, clock, folders, or "sheet" for one folder.</summary>
public sealed class Iso : FrameworkElement
{
    private static DependencyProperty P(string name, string value) => DependencyProperty.Register(name, typeof(string), typeof(Iso), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty KindProperty = P(nameof(Kind), "drive"), GlyphProperty = P(nameof(Glyph), ""), TintProperty = P(nameof(Tint), "#FFD15C"), DarkProperty = P(nameof(Dark), "#D99512");
    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public string Tint { get => (string)GetValue(TintProperty); set => SetValue(TintProperty, value); }
    public string Dark { get => (string)GetValue(DarkProperty); set => SetValue(DarkProperty, value); }

    private static readonly Dictionary<string, Drawing> Done = [];
    private static readonly Brush Shine = Slope("#73FFFFFF", "#00FFFFFF"), Metal = Slope("#FFFFFF", "#C2D5EC");
    private static readonly Pen Edge = Paint.Frozen(new Pen(Paint.Brush("#FFFFFF", .85), 4)), Rim = Paint.Frozen(new Pen(Paint.Brush("#8FABCD"), 3.5));
    private static readonly Rect Full = new(0, 0, 128, 128), Inner = new(2, 2, 124, 124);
    private static Brush Slope(string from, string to) => Paint.Frozen(new LinearGradientBrush(Paint.C(from), Paint.C(to), new Point(0, 0), new Point(1, 1)));

    protected override Size MeasureOverride(Size s) => new(double.IsNaN(Height) ? 0 : Height * 198 / 162, 0);

    protected override void OnRender(DrawingContext dc)
    {
        var key = Kind == "sheet" ? Glyph + Tint : Kind;
        if (!Done.TryGetValue(key, out var d)) Done[key] = d = Paint.Frozen(Draw());
        var zoom = Math.Min(ActualWidth / 198, ActualHeight / 162);
        dc.PushTransform(new MatrixTransform(zoom, 0, 0, zoom, ActualWidth / 2 - 160 * zoom, ActualHeight / 2 - 87 * zoom));
        dc.DrawDrawing(d);
        dc.Pop();
    }

    private DrawingGroup Draw()
    {
        var g = new DrawingGroup();
        using var dc = g.Open();
        void At(double y, Action draw) { dc.PushTransform(new MatrixTransform(.866, .5, -.866, .5, 160, y)); draw(); dc.Pop(); }
        void Plate(string color, double opacity = 1) => dc.DrawRoundedRectangle(Paint.Brush(color, opacity), null, Full, 26, 26);
        void Body(double top, double bottom) { for (var y = bottom; y > top; y -= 4) { var c = y == bottom ? "#5F7EA6" : "#86A4C9"; At(y, () => Plate(c)); } }
        void Face(double top, string light) => At(top, () =>
        {
            dc.DrawRoundedRectangle(Metal, null, Full, 26, 26); dc.DrawRoundedRectangle(null, Rim, Inner, 24, 24);
            dc.DrawRoundedRectangle(Paint.Brush("#8FA9C8"), null, new(20, 96, 44, 9), 4.5, 4.5); dc.DrawEllipse(Paint.Brush(light), null, new(102, 100), 9, 9);
        });
        void Glass() { dc.DrawRoundedRectangle(Shine, null, Full, 26, 26); dc.DrawRoundedRectangle(null, Edge, Inner, 24, 24); }

        switch (Kind)
        {
            case "sheet":
                At(46, () => Plate(Dark, .42)); At(23, () => Plate(Dark, .75));
                At(0, () =>
                {
                    Plate(Dark); Plate(Tint, .55); Glass();
                    var face = new Typeface((FontFamily)Application.Current.Resources["Icons"], FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                    var text = new FormattedText(Glyph, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 80, Brushes.White, 1);
                    dc.DrawGeometry(Brushes.White, null, text.BuildGeometry(new(24, 24)));
                });
                break;
            case "folders":
                At(46, () => { Plate("#2B83D6"); Plate("#5AB4FF", .5); });
                At(23, () => { Plate("#239A8F"); Plate("#4FD3C4", .6); dc.DrawRoundedRectangle(null, Edge, Inner, 24, 24); });
                At(0, () => { Plate("#DD6640"); Plate("#FF9F6B", .6); Glass(); });
                break;
            case "clock":
                for (var y = 44; y > 0; y -= 4) { var c = y == 44 ? "#5A3F96" : "#8A68CC"; At(y, () => dc.DrawEllipse(Paint.Brush(c), null, new(64, 64), 66, 66)); }
                At(0, () =>
                {
                    dc.DrawEllipse(Metal, new(Paint.Brush("#8A68CC"), 3.5), new(64, 64), 64.5, 64.5);
                    dc.PushTransform(new RotateTransform(-45, 64, 64));
                    dc.DrawGeometry(null, new(Paint.Brush("#6D43AD"), 11) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, Geometry.Parse("M64,26 v38 l26,16"));
                    dc.Pop();
                });
                break;
            case "stick":
                dc.PushTransform(new MatrixTransform(-1, 0, 0, 1, 320, 0));
                Rect plug = new(94, 44, 40, 40), body = new(-4, 30, 100, 68);
                for (var y = 36; y > 8; y -= 4) { var c = y == 36 ? "#12655F" : "#1F8F86"; At(y, () => { dc.DrawRoundedRectangle(Paint.Brush("#8A9BB0"), null, plug, 5, 5); dc.DrawRoundedRectangle(Paint.Brush(c), null, body, 22, 22); }); }
                At(8, () =>
                {
                    dc.DrawRoundedRectangle(Paint.Brush("#DBE4EE"), new(Paint.Brush("#8A9BB0"), 3), plug, 5, 5);
                    dc.DrawRectangle(Paint.Brush("#8A9BB0"), null, new(108, 53, 10, 8)); dc.DrawRectangle(Paint.Brush("#8A9BB0"), null, new(108, 67, 10, 8));
                    dc.DrawRoundedRectangle(Paint.Brush("#4FD3C4"), null, body, 22, 22); dc.DrawRoundedRectangle(Shine, Edge, new(-2, 32, 96, 64), 20, 20);
                    dc.DrawEllipse(Brushes.White, null, new(20, 64), 8, 8);
                });
                dc.Pop();
                break;
            case "nas": Body(26, 46); Face(26, "#22C777"); Body(0, 18); Face(0, "#22C777"); break;
            case "raw": dc.PushOpacity(.55); Body(0, 44); Face(0, "#E8833A"); dc.Pop(); break;
            default: Body(0, 44); Face(0, "#22C777"); break;
        }
        return g;
    }
}

/// <summary>One folder of the user as a sheet of glass.</summary>
public sealed record Layer(string Id, string Glyph, string Tint);

/// <summary>The drive with one sheet of glass per folder. The sheets float, and sink into the drive during a backup.</summary>
public sealed class Art : Viewbox
{
    public static readonly DependencyProperty MoodProperty = DependencyProperty.Register(nameof(Mood), typeof(Mood), typeof(Art), new(Mood.Good, (o, _) => ((Art)o).Animate()));
    public static readonly DependencyProperty LayersProperty = DependencyProperty.Register(nameof(Layers), typeof(IReadOnlyList<Layer>), typeof(Art), new(null, (o, _) => ((Art)o).Arrange()));
    public Mood Mood { get => (Mood)GetValue(MoodProperty); set => SetValue(MoodProperty, value); }
    public IReadOnlyList<Layer>? Layers { get => (IReadOnlyList<Layer>?)GetValue(LayersProperty); set => SetValue(LayersProperty, value); }
    /// <summary>Only the drive with a single sheet, drawn larger.</summary>
    public bool Single { get => _single; set { _single = value; Fit(); } }
    private bool _single;

    private const double DriveTop = 286;
    private static readonly Matrix Iso = new(.866, .5, -.866, .5, 160, 0);
    private readonly Canvas _canvas = new();
    private readonly Drive _drive = new();
    private readonly Dictionary<string, Sheet> _sheets = [];
    private Mood? _moving;

    public Art()
    {
        IsHitTestVisible = false;
        _drive.CacheMode = new BitmapCache(2);
        _canvas.Children.Add(_drive);
        Child = _canvas;
        Fit();
        Loaded += (_, _) =>
        {
            if (_window is null && Window.GetWindow(this) is { } w) { _window = w; w.StateChanged += (_, _) => Animate(); w.IsVisibleChanged += (_, _) => Animate(); }
            Arrange(); Animate();
        };
        IsVisibleChanged += (_, _) => Animate();
    }

    private void Fit()
    {
        (_canvas.Width, _canvas.Height) = (264, Single ? 246 : 400);
        _canvas.RenderTransform = new TranslateTransform(-28, Single ? -200 : -52);
    }

    private Window? _window;
    private bool Moves => SystemParameters.ClientAreaAnimation && IsVisible && _window is { IsVisible: true, WindowState: not WindowState.Minimized };

    private void Arrange()
    {
        var list = Single ? [new Layer("one", "\uE8B7", "#5AB4FF")] : Layers ?? [];
        foreach (var gone in _sheets.Keys.Where(k => list.All(l => l.Id != k)).ToList()) { _canvas.Children.Remove(_sheets[gone]); _sheets.Remove(gone); }
        var step = list.Count < 2 ? 0 : Math.Min(60, 146d / (list.Count - 1));
        for (var i = 0; i < list.Count; i++)
        {
            var top = i == list.Count - 1;
            var y = Single ? 214 : 222 - i * step;
            var isNew = !_sheets.TryGetValue(list[i].Id, out var s);
            if (isNew) { _sheets[list[i].Id] = s = new Sheet(); _canvas.Children.Add(s); }
            Panel.SetZIndex(s!, i + 1);
            var changed = s!.Show(list[i], i, Single ? 94 : top ? 64 : list.Count > 3 ? 105 : 94, Single ? 1.8 : top ? 2.1 : list.Count > 3 ? 1.15 : 1.7, DriveTop - 2 - y);
            s.Place(y, !isNew && Moves);
            if (isNew) s.FadeIn(IsLoaded && Moves);
            if (isNew || changed) s.Move(_moving, list.Count);
        }
    }

    private void Animate()
    {
        _drive.Show(Mood, Moves);
        Mood? wanted = IsLoaded && Moves ? Mood is Mood.Working or Mood.Returning ? Mood : Mood.Good : null;
        if (wanted == _moving) return;
        _moving = wanted;
        foreach (var s in _sheets.Values) s.Move(wanted, _sheets.Count);
    }

    private sealed class Drive : FrameworkElement
    {
        private static readonly RectangleGeometry Body = Paint.Frozen(new RectangleGeometry(new(0, 0, 128, 128), 24, 24));
        private static readonly Brush Top = Paint.Frozen(new LinearGradientBrush(Colors.White, Paint.C("#BCD0E8"), new Point(0, 0), new Point(1, 1)));
        private Mood _mood;

        public void Show(Mood mood, bool glide)
        {
            BeginAnimation(OpacityProperty, new DoubleAnimation(mood is Mood.Missing or Mood.Away ? .2 : 1, TimeSpan.FromSeconds(glide ? .4 : 0)));
            if (mood == _mood) return;
            _mood = mood; InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            void At(double y, Action draw) { var m = Iso; m.OffsetY = y; dc.PushTransform(new MatrixTransform(m)); draw(); dc.Pop(); }
            At(322, () => dc.DrawRoundedRectangle(Paint.Brush("#020A1C", .35), null, new(-8, -8, 144, 144), 30, 30));
            for (var y = 304; y > DriveTop; y -= 2) { var c = y == 304 ? "#5F7EA6" : y > 298 ? "#6D8CB4" : "#86A4C9"; At(y, () => dc.DrawGeometry(Paint.Brush(c), null, Body)); }
            At(DriveTop, () =>
            {
                dc.DrawGeometry(Top, null, Body);
                dc.DrawRoundedRectangle(null, new(Paint.Brush("#FFFFFF", .9), 1.5), new(1, 1, 126, 126), 23, 23);
                dc.DrawRoundedRectangle(Paint.Brush("#8FA9C8"), null, new(20, 102, 44, 6), 3, 3);
                var led = Paint.Tone(_mood);
                dc.DrawEllipse(led, null, new(103, 105), 5, 5);
                dc.PushOpacity(.25); dc.DrawEllipse(led, null, new(103, 105), 11, 11); dc.Pop();
            });
        }
    }

    private sealed class Sheet : Canvas
    {
        private readonly TranslateTransform _place = new();
        private readonly Glass _glass = new();
        private int _index;
        private double _drop;

        public Sheet() { RenderTransform = _place; Children.Add(_glass); }

        /// <summary>True if the movement has to start again because the position in the stack changed.</summary>
        public bool Show(Layer layer, int index, double middle, double zoom, double drop)
        {
            _glass.Show(layer, middle, zoom);
            var changed = index != _index || Math.Abs(drop - _drop) > .1;
            (_index, _drop) = (index, drop);
            return changed;
        }

        public void Place(double y, bool glide)
        {
            var move = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(glide ? .4 : 0) };
            move.KeyFrames.Add(new SplineDoubleKeyFrame(y, KeyTime.FromPercent(1), new KeySpline(.2, .8, .2, 1)));
            _place.BeginAnimation(TranslateTransform.YProperty, move);
        }

        public void FadeIn(bool on) { if (on) BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(.45))); }

        public void Move(Mood? mood, int count)
        {
            var move = _glass.Float;
            if (mood is null) { move.BeginAnimation(TranslateTransform.YProperty, null); _glass.BeginAnimation(OpacityProperty, null); return; }
            if (mood == Mood.Good)
            {
                _glass.BeginAnimation(OpacityProperty, null);
                Run(move, TranslateTransform.YProperty, new DoubleAnimation(0, -7, TimeSpan.FromSeconds(3.5)) { AutoReverse = true, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } }, _index * 1.7 % 7);
                return;
            }
            var back = mood == Mood.Returning;
            Run(move, TranslateTransform.YProperty, Frames(back, -26, 0, _drop, _drop + 8), 3.6 * _index / count);
            Run(_glass, OpacityProperty, Frames(back, 0, 1, 1, 0), 3.6 * _index / count);
        }

        private static DoubleAnimationUsingKeyFrames Frames(bool back, params double[] v)
        {
            if (back) Array.Reverse(v);
            var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(3.6) };
            var ease = back ? new KeySpline(0, 0, .58, 1) : new KeySpline(.42, 0, 1, 1);
            a.KeyFrames.Add(new DiscreteDoubleKeyFrame(v[0], KeyTime.FromPercent(0)));
            for (var i = 1; i < 4; i++) a.KeyFrames.Add(new SplineDoubleKeyFrame(v[i], KeyTime.FromPercent(i == 1 ? .22 : i == 2 ? .78 : 1), ease));
            return a;
        }

        private static void Run(IAnimatable on, DependencyProperty p, AnimationTimeline a, double ahead)
        {
            a.RepeatBehavior = RepeatBehavior.Forever;
            a.BeginTime = TimeSpan.FromSeconds(-ahead);
            Timeline.SetDesiredFrameRate(a, 30);
            on.BeginAnimation(p, a);
        }
    }

    private sealed class Glass : FrameworkElement
    {
        private static readonly Brush Shine = Paint.Frozen(new LinearGradientBrush(Paint.C("#61FFFFFF"), Paint.C("#00FFFFFF"), new Point(0, 0), new Point(1, 1)));
        private Layer? _layer;
        private double _middle, _zoom;
        public TranslateTransform Float { get; } = new();

        // Drawn once and then only moved, so the animation costs next to nothing.
        public Glass() { RenderTransform = Float; CacheMode = new BitmapCache(2) { SnapsToDevicePixels = false }; }

        public void Show(Layer layer, double middle, double zoom)
        {
            if (layer == _layer && middle == _middle && zoom == _zoom) return;
            (_layer, _middle, _zoom) = (layer, middle, zoom);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_layer is null) return;
            var box = new Rect(0, 0, 128, 128);
            var m = Iso; m.OffsetY = 5;
            dc.PushTransform(new MatrixTransform(m)); dc.DrawRoundedRectangle(Paint.Brush("#041230", .26), null, box, 24, 24); dc.Pop();
            dc.PushTransform(new MatrixTransform(Iso));
            dc.DrawRoundedRectangle(Paint.Brush(_layer.Tint, .8), null, box, 24, 24);
            dc.DrawRoundedRectangle(Shine, null, box, 24, 24);
            dc.DrawRoundedRectangle(null, new(Paint.Brush("#FFFFFF", .7), 1.5), new(.75, .75, 126.5, 126.5), 23.25, 23.25);
            var face = new Typeface((FontFamily)Application.Current.Resources["Icons"], FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var text = new FormattedText(_layer.Glyph, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 20 * _zoom, Brushes.White, 1);
            dc.DrawGeometry(Brushes.White, null, text.BuildGeometry(new(_middle - 10 * _zoom, _middle - 10 * _zoom)));
            dc.Pop();
        }
    }
}
