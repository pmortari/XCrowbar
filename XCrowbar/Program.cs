using System.IO;
using System.Windows;

namespace XCrowbar;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0) return new Application().Run(new MainWindow());
            if (args is ["--launch", var key]) { Launcher.Launch(key); return 0; }
            throw new ArgumentException("Run XCrowbar without arguments to open the library.");
        }
        catch (Exception e)
        {
            MessageBox.Show(e.GetBaseException().Message, "XCrowbar", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }
}
