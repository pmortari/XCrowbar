using Microsoft.Win32;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace XCrowbar;

public static class GameScanner
{
    const string Packages = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
    static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    // Use the current user's localized app names and registered launch identifiers.
    static Dictionary<string, string> Installed()
    {
        var result = new Dictionary<string, string>(IgnoreCase);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
        foreach (dynamic item in shell.NameSpace("shell:AppsFolder").Items())
        {
            string? id = item.Path;
            if (id != null && id.Contains('!') && !id.Contains('\\') && id.Contains('_'))
                result[id] = item.Name;
        }
        return result;
    }

    static IEnumerable<string> Roots(DriveInfo drive)
    {
        var root = drive.RootDirectory.FullName;
        yield return Path.Combine(root, "XboxGames");
        string file = Path.Combine(root, ".GamingRoot");
        if (!File.Exists(file) || new FileInfo(file).Length is < 10 or > 4096) yield break;
        var bytes = File.ReadAllBytes(file);
        if (!bytes.AsSpan(0, 4).SequenceEqual("RGBX"u8)) yield break;
        string relative = Encoding.Unicode.GetString(bytes, 8, bytes.Length - 8).TrimEnd('\0').Trim('\\');
        if (relative.Length > 0 && !Path.IsPathRooted(relative) && !relative.Contains(".."))
            yield return Path.Combine(root, relative);
    }

    public static Catalog Scan()
    {
        var apps = Installed();
        var warnings = new List<string>();
        var titles = new Dictionary<string, Game>(IgnoreCase);
        var seen = new HashSet<string>(IgnoreCase);
        void Read(string folder, bool xbox)
        {
            if (!seen.Add(folder)) return;
            try
            {
                foreach (var game in ReadFolder(folder, apps, xbox))
                    titles.TryAdd(game.AppId, game);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException or ArgumentException)
            {
                if (xbox) warnings.Add("Could not read " + folder);
            }
        }

        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable))
        {
            try
            {
                if (!drive.IsReady) continue;
                foreach (var root in Roots(drive).Distinct(IgnoreCase))
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (var dir in Directory.EnumerateDirectories(root))
                        Read(Path.Combine(dir, "Content"), true);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                warnings.Add("Could not scan " + drive.Name);
            }
        }

        using var packages = Registry.CurrentUser.OpenSubKey(Packages);
        if (packages != null)
        {
            foreach (string fullName in packages.GetSubKeyNames())
            {
                var fields = fullName.Split('_');
                if (fields.Length < 5) continue;
                var prefix = fields[0] + "_" + fields[^1] + "!";
                if (!apps.Keys.Any(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) continue;
                try
                {
                    using var key = packages.OpenSubKey(fullName);
                    if (key?.GetValue("PackageRootFolder") is string folder) Read(folder, false);
                }
                catch (UnauthorizedAccessException) { warnings.Add("Package access denied for " + fields[0]); }
            }
        }
        else warnings.Add("The Windows package catalog is unavailable.");
        return new Catalog(titles.Values.OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(), warnings);
    }

    static XElement Load(string path)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4_000_000 });
        return XElement.Load(reader);
    }

    static string? Asset(string folder, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains("..") || relative.Contains(':')
            || Path.IsPathRooted(relative)) return null;
        string path = Path.Combine(folder, relative);
        if (File.Exists(path)) return path;
        string? dir = Path.GetDirectoryName(path);
        if (!Directory.Exists(dir)) return null;
        return Directory.EnumerateFiles(dir, Path.GetFileNameWithoutExtension(path) + ".*.png").FirstOrDefault();
    }

    public static IEnumerable<Game> ReadFolder(string folder, IReadOnlyDictionary<string,string> apps, bool xbox)
    {
        string manifest = Path.Combine(folder, "AppxManifest.xml");
        if (!File.Exists(manifest)) yield break;
        var package = Load(manifest);
        var identity = package.Elements().FirstOrDefault(n => n.Name.LocalName == "Identity");
        string? name = (string?)identity?.Attribute("Name");
        if (string.IsNullOrEmpty(name)) yield break;
        string configFile = Path.Combine(folder, "MicrosoftGame.config");
        XElement? config = File.Exists(configFile) ? Load(configFile) : null;
        if (xbox && config == null) yield break;
        string? store = config?.Descendants().FirstOrDefault(x => x.Name.LocalName == "StoreId")?.Value;
        foreach (var app in package.Descendants().Where(x => x.Name.LocalName == "Application"))
        {
            var id = (string?)app.Attribute("Id");
            if (string.IsNullOrWhiteSpace(id)) continue;
            var match = apps.FirstOrDefault(p => p.Key.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase)
                && p.Key.EndsWith("!" + id, StringComparison.OrdinalIgnoreCase));
            if (match.Key == null) continue;
            var visual = app.Elements().FirstOrDefault(x => x.Name.LocalName == "VisualElements");
            if ((string?)visual?.Attribute("AppListEntry") == "none") continue;

            var exe = config?.Descendants().FirstOrDefault(x => x.Name.LocalName == "Executable"
                && string.Equals((string?)x.Attribute("Id"), id, StringComparison.OrdinalIgnoreCase)
                && !string.Equals((string?)x.Attribute("IsDevOnly"), "true", StringComparison.OrdinalIgnoreCase));
            if (config != null && exe == null) continue;
            string? target = (string?)exe?.Attribute("Name") ?? (string?)app.Attribute("Executable");
            string process = Path.GetFileNameWithoutExtension(target) ?? "";
            if (process.Length == 0 || IgnoreCase.Equals(process, "gamelaunchhelper")) continue;
            string? helper = Path.Combine(folder, "gamelaunchhelper.exe");
            if (exe == null || !File.Exists(helper)) helper = null;
            bool game = exe != null || package.Descendants().Any(x => x.Name.LocalName == "Protocol" &&
                ((string?)x.Attribute("Name"))?.StartsWith("ms-xbl-", StringComparison.OrdinalIgnoreCase) == true)
                || package.Descendants().Any(x => x.Name.LocalName == "Category" && x.Value == "games");
            string? logo = Asset(folder, (string?)visual?.Attribute("Square150x150Logo"))
                ?? Asset(folder, (string?)visual?.Attribute("Square44x44Logo"));
            yield return new Game(match.Value, match.Key, process, helper, logo, store, game);
        }
    }
}
