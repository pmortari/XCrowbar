using Microsoft.Win32;
using System.Diagnostics;

namespace XCrowbar;

public sealed record Profile(string Id, string Config, bool Active)
{
    public string Name { get; init; } = "Steam account";
    public string? AvatarPath { get; init; }
    public string MaskedId => "••••" + (Id.Length > 4 ? Id[^4..] : "");
    public string Suffix => $"({MaskedId})" + (Active ? "  ·  Active" : "");
    public string Label => $"{Name} {Suffix}";
    public override string ToString() => Label;
    public string FilePath => Path.Combine(Config, "shortcuts.vdf");
}

public interface ISteamClient
{
    bool Running { get; }
    void Stop();
    void Start();
}

public enum SteamStatus { Ready, NotFound, Incomplete, NoProfiles, Unavailable }

public sealed record SteamDetection(SteamStatus Status, SteamClient? Client, Profile[] Profiles)
{
    public SteamDetection(SteamStatus status) : this(status, null, []) { }
}

public sealed class SteamClient : ISteamClient
{
    const string Key = @"HKEY_CURRENT_USER\Software\Valve\Steam";
    static object? Value(string key, string name) => Registry.GetValue(key, name, null);
    string SteamExe { get; }
    SteamClient(string root) => SteamExe = Path.Combine(root, "steam.exe");

    public static SteamDetection Detect()
    {
        try
        {
            return Detect(Value(Key, "SteamPath") as string,
                Value(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath") as string,
                Value(Key + @"\ActiveProcess", "ActiveUser")?.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new(SteamStatus.Unavailable);
        }
    }

    public static SteamDetection Detect(string? userPath, string? machinePath, string? active)
    {
        bool incomplete = false;
        foreach (var path in new[] { userPath, machinePath })
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !Directory.Exists(path))
                continue;
            if (!File.Exists(Path.Combine(path, "steam.exe")))
            {
                incomplete = true;
                continue;
            }

            string root = Path.GetFullPath(path);
            var profiles = ReadProfiles(root, active);
            return profiles.Length == 0
                ? new(SteamStatus.NoProfiles)
                : new(SteamStatus.Ready, new SteamClient(root), profiles);
        }
        return new(incomplete ? SteamStatus.Incomplete : SteamStatus.NotFound);
    }
    public static Profile[] ReadProfiles(string root, string? active)
    {
        string userdata = Path.Combine(root, "userdata");
        if (!Directory.Exists(userdata)) return [];
        var names = ProfileNames.Read(Path.Combine(root, "config", "loginusers.vdf"));
        return Directory.EnumerateDirectories(userdata)
            .Select(path => new Profile(Path.GetFileName(path), Path.Combine(path, "config"), Path.GetFileName(path) == active))
            .Where(p => uint.TryParse(p.Id, out var id) && id != 0 && Directory.Exists(p.Config))
            .Select(p =>
            {
                ulong steamId = 76561197960265728UL + uint.Parse(p.Id);
                var avatar = Path.Combine(root, "config", "avatarcache", $"{steamId}.png");
                return p with
                {
                    Name = names.GetValueOrDefault(steamId, "Steam account"),
                    AvatarPath = File.Exists(avatar) ? avatar : null
                };
            })
            .OrderByDescending(p => p.Active).ThenBy(p => p.Id).ToArray();
    }

    public bool Running => Process.GetProcessesByName("steam").Any();
    public void Stop()
    {
        if (Value(Key, "RunningAppID") is int id && id != 0 ||
            Process.GetProcessesByName("gameoverlayui").Any() || Process.GetProcessesByName("gameoverlayui64").Any())
            throw new InvalidOperationException("Close your running Steam game first.");
        using var apps = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\Apps");
        if (apps != null && apps.GetSubKeyNames().Any(n => Value(Key + @"\Apps\" + n, "Running") is 1))
            throw new InvalidOperationException("Close your running Steam game first.");
        using var process = Process.Start(new ProcessStartInfo(SteamExe, "-shutdown") { UseShellExecute = false });
        var timer = Stopwatch.StartNew();
        while (Running)
        {
            if (timer.Elapsed.TotalSeconds > 60)
                throw new TimeoutException("Steam did not exit. Close it manually and retry. Your shortcuts were not changed.");
            Thread.Sleep(400);
        }
    }
    public void Start()
    {
        using var process = Process.Start(new ProcessStartInfo(SteamExe) { UseShellExecute = true });
    }
}
