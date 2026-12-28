using System.Windows.Threading;

namespace LocalBackup.App.Pages;

public partial class HomePage
{
    public HomePage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => { if (e.NewValue is MainViewModel vm) vm.EnteredApp += () => Dispatcher.BeginInvoke(() => Panel.Unfold(572), DispatcherPriority.Loaded); };
    }
}
