using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;

namespace LocalBackup.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    /// <summary>Everything may have changed.</summary>
    protected void RaiseAll() => PropertyChanged?.Invoke(this, new(""));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Raise(name); return true;
    }
}

public sealed class Command(Action<object?> run, Func<bool>? can = null) : ICommand
{
    public Command(Action run, Func<bool>? can = null) : this(_ => run(), can) { }
    /// <summary>For asynchronous work. Errors end up in the normal error handling instead of being lost.</summary>
    public Command(Func<Task> run, Func<bool>? can = null) : this(async _ => await run(), can) { }
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? p) => can?.Invoke() ?? true;
    public void Execute(object? p) => run(p);
}

/// <summary>Visible if the value is true, not null, not empty and not zero. Parameter "not" inverts.</summary>
public sealed class ShowIf : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c)
    {
        var on = value switch { null => false, bool b => b, string s => s.Length > 0, int i => i != 0, System.Collections.ICollection l => l.Count > 0, _ => true };
        return on != (parameter as string == "not") ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Turns a fraction and the available width into a bar width.</summary>
public sealed class BarWidth : IMultiValueConverter
{
    public object Convert(object[] v, Type t, object p, CultureInfo c) => v is [double f, double w] && w > 0 && f > 0 ? Math.Clamp(f, 0, 1) * w : 0d;
    public object[] ConvertBack(object v, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Light, ring and symbol colour for the state of the backup.</summary>
public sealed class ToneOf : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c) => Paint.Tone(value is Mood m ? m : Mood.Good);
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Cuts the corners of an element, also while it scrolls.</summary>
public static class Rounded
{
    public static readonly DependencyProperty CornersProperty = DependencyProperty.RegisterAttached("Corners", typeof(double), typeof(Rounded), new(0d, (o, e) =>
    {
        var element = (FrameworkElement)o;
        element.SizeChanged += (_, x) => element.Clip = new System.Windows.Media.RectangleGeometry(new(x.NewSize), (double)e.NewValue, (double)e.NewValue);
    }));
    public static double GetCorners(DependencyObject o) => (double)o.GetValue(CornersProperty);
    public static void SetCorners(DependencyObject o, double v) => o.SetValue(CornersProperty, v);
}

/// <summary>A drive that was just connected slides in.</summary>
public static class Pop
{
    public static readonly DependencyProperty InProperty = DependencyProperty.RegisterAttached("In", typeof(bool), typeof(Pop), new(false, (o, e) => { if ((bool)e.NewValue) Slide((UIElement)o, -10, .45); }));
    public static bool GetIn(DependencyObject o) => (bool)o.GetValue(InProperty);
    public static void SetIn(DependencyObject o, bool v) => o.SetValue(InProperty, v);

    public static void Slide(UIElement e, double from, double seconds)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        var time = TimeSpan.FromSeconds(seconds);
        var move = new System.Windows.Media.TranslateTransform();
        e.RenderTransform = move;
        move.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(from, 0, time) { EasingFunction = ease });
        e.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, time) { EasingFunction = ease });
    }
}
