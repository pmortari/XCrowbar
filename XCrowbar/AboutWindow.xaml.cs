using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Navigation;

namespace XCrowbar;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
    }

    void OpenLink(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        if (!e.Uri.IsAbsoluteUri || e.Uri.Scheme is not ("https" or "mailto")) return;

        try
        {
            using var process = Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"Windows could not open this link.\n\n{e.Uri.OriginalString}",
                "About XCrowbar", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void CloseAbout(object sender, RoutedEventArgs e) => Close();
}
