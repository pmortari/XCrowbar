using System.Diagnostics;
using System.Runtime.InteropServices;

namespace XCrowbar;

public static class Launcher
{
    static readonly int Session = Process.GetCurrentProcess().SessionId;

    static bool Running(string processName)
    {
        bool found = false;
        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                try { found |= process.SessionId == Session; }
                catch (InvalidOperationException) { }
            }
        }
        return found;
    }

    public static void Launch(string key)
    {
        if (key.Length != 64 || !key.All(Uri.IsHexDigit)) throw new ArgumentException("Invalid game key.");
        using var gate = new Mutex(true, @"Local\XCrowbar." + key.ToUpperInvariant(), out bool created);
        if (!created) return;
        var game = GameScanner.Scan().Games.FirstOrDefault(g => g.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException("Game not found. Check the installation and refresh XCrowbar.");
        if (!Running(game.ProcessName)) Start(game);
        Monitor(() => Running(game.ProcessName), Thread.Sleep, 120, 3);
        GC.KeepAlive(gate);
    }

    static void Start(Game game)
    {
        if (game.Helper != null && Signature.Trusted(game.Helper))
        {
            try
            {
                using var helper = Process.Start(new ProcessStartInfo(game.Helper) {
                    WorkingDirectory = Path.GetDirectoryName(game.Helper)!, UseShellExecute = true });
                return;
            }
            catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode != 1223) { }
        }
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"), true)!;
            var manager = (IActivationManager)Activator.CreateInstance(type)!;
            try { manager.ActivateApplication(game.AppId, "", 0, out _); }
            finally { Marshal.ReleaseComObject(manager); }
        }
        catch (COMException)
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
            start.ArgumentList.Add(@"shell:AppsFolder\" + game.AppId);
            using var process = Process.Start(start);
        }
    }

    public static void Monitor(Func<bool> running, Action<int> delay, int startSeconds, int missedChecks)
    {
        while (!running())
        {
            if (startSeconds-- <= 0) throw new TimeoutException("The game process was not detected. Check the Xbox app.");
            delay(1000);
        }
        int misses = 0;
        while (misses < missedChecks)
        {
            delay(2000);
            misses = running() ? 0 : misses + 1;
        }
    }

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivationManager
    {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out uint pid);
    }
}
