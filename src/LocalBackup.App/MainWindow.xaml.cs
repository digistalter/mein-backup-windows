using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace LocalBackup.App;

public partial class MainWindow
{
    public event Action? DrivesChanged;
    /// <summary>Set when the app really ends; otherwise closing only hides the window.</summary>
    public bool AllowClose { get; set; }

    public MainWindow()
    {
        InitializeComponent();
        // On small or strongly scaled screens the window must still fit; the pages scroll then.
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        SourceInitialized += (_, _) =>
        {
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!;
            source.AddHook(Hook);
            Native.HideSystemButtons(source.Handle);
            ApplyStyle();
            Theme.Changed += ApplyStyle;
        };
    }

    private void ApplyStyle() => Native.StyleWindow(new WindowInteropHelper(this).Handle, Theme.Dark);

    private nint Hook(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        const int deviceChange = 0x219;
        if (msg == deviceChange && w is 0x8000 or 0x8004 or 0x0007) DrivesChanged?.Invoke();
        return 0;
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose) { e.Cancel = true; ((App)Application.Current).WindowClosing(); }
        base.OnClosing(e);
    }

    /// <summary>Pages glide in briefly, unless animations are switched off in Windows.</summary>
    private void OnPageShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if ((bool)e.NewValue && sender is UIElement page) Pop.Slide(page, 14, .18);
    }

    // The shadow is drawn by a twin behind the dialog, so the texts stay sharp.
    private void OnDialogSize(object sender, SizeChangedEventArgs e) => DialogShadow.Height = e.NewSize.Height;

    /// <summary>While a dialog is open, nothing behind it can be reached.</summary>
    private void OnDialog(object sender, DependencyPropertyChangedEventArgs e)
    {
        Body.IsHitTestVisible = !(bool)e.NewValue;
        if (!(bool)e.NewValue) return;
        DialogPassword.Clear();
        Dispatcher.BeginInvoke(() => Keyboard.Focus(DialogOk.DataContext switch
        {
            DialogModel { Danger: true } => DialogCancel, DialogModel { Login: true, User: "" } => DialogUser, DialogModel { Login: true } => DialogPassword, DialogModel { ByAddress: true } => DialogAddress, _ => (IInputElement)DialogOk
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    // Windows does not let passwords be bound.
    private void OnPassword(object sender, RoutedEventArgs e) { if (DialogPassword.DataContext is DialogModel d) d.Password = DialogPassword.Password; }
}
