using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using FrostNova.Core.Wpf.Theming;

namespace FrostNova.Core.Wpf.Controls.Sample;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        darkSwitch.IsChecked = FrostNovaTheme.IsOsDark();
        FrostNovaTheme.Attach(this);
    }

    private void OnDarkSwitched(object sender, RoutedEventArgs e)
    {
        FrostNovaTheme.Mode = darkSwitch.IsChecked == true ? FrostNovaThemeMode.Dark : FrostNovaThemeMode.Light;
        FrostNovaTheme.ApplyToApplication();
    }
}