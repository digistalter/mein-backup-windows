using System.Windows;
using System.Windows.Input;

namespace LocalBackup.App;

public partial class TrayPopup
{
    private bool _closing;
    public TrayPopup()
    {
        InitializeComponent();
        Loaded += (_, _) => { var a = SystemParameters.WorkArea; Left = a.Right - ActualWidth - 2; Top = a.Bottom - ActualHeight - 2; Activate(); };
        Deactivated += (_, _) => Shut();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Shut(); };
        Closing += (_, _) => _closing = true;
    }
    private void Shut() { if (!_closing) Close(); }
    private void OnOpen(object sender, RoutedEventArgs e) { Shut(); ((App)Application.Current).Open(); }
    private void OnRun(object sender, RoutedEventArgs e) => Shut();
    private async void OnQuit(object sender, RoutedEventArgs e) { Shut(); await ((App)Application.Current).QuitAsync(); }
}
