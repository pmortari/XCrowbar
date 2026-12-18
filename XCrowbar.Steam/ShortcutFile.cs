using System.Text;

namespace XCrowbar;

// Track byte offsets so a path update can preserve every unrelated field verbatim.
public sealed class ShortcutFile
{
    public sealed record Entry(string Name, string Exe, string Options, uint Id);
    readonly record struct Field(int Start, int End);
    readonly record struct Target(Entry Entry, Field Exe, Field Directory, string StartDir, bool Quoted);
    const string LaunchPrefix = "--launch ";
    readonly List<Target> targets = [];
    readonly List<Entry> entries = [];
    readonly HashSet<int> indices = [];
    readonly byte[] bytes;
    readonly int end;
    static readonly UTF8Encoding Utf = new(false, true);
    public IReadOnlyList<Entry> Entries => entries;

    public static ShortcutFile Open(string path) => new(File.Exists(path) ? File.ReadAllBytes(path) : null);

    public ShortcutFile(byte[]? content)
    {
        bytes = content ?? "\0shortcuts\0\b\b"u8.ToArray();
        using var stream = new MemoryStream(bytes, false);
        using var input = new BinaryReader(stream);
        string ReadText()
        {
            int start = (int)stream.Position;
            while (input.ReadByte() != 0) { }
            return Utf.GetString(bytes, start, (int)stream.Position - start - 1);
        }
        var fields = new Dictionary<string, Field>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> ReadObject(int depth)
        {
            if (depth > 32) throw new InvalidDataException("Too many nested VDF records.");
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            byte type;
            while ((type = input.ReadByte()) != 8)
            {
                var key = ReadText();
                if (depth == 0 && (key.Equals("exe", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("StartDir", StringComparison.OrdinalIgnoreCase)))
                {
                    if (type != 1 || fields.ContainsKey(key)) throw new InvalidDataException("Invalid shortcut path field.");
                    int start = (int)stream.Position;
                    values[key] = ReadText();
                    fields.Add(key, new(start, (int)stream.Position));
                    continue;
                }
                switch (type)
                {
                    case 0: ReadObject(depth + 1); break;
                    case 1: values[key] = ReadText(); break;
                    case 2: values[key] = input.ReadUInt32().ToString(); break;
                    case 3: case 4: case 6: input.ReadUInt32(); break;
                    case 7: case 10: input.ReadUInt64(); break;
                    default: throw new InvalidDataException("Unsupported Steam field type " + type);
                }
            }
            return values;
        }
        if (input.ReadByte() != 0 || ReadText() != "shortcuts") throw new InvalidDataException("Invalid Steam shortcut header.");
        byte tag;
        while ((tag = input.ReadByte()) != 8)
        {
            if (tag != 0 || !int.TryParse(ReadText(), out int index) || index < 0 || !indices.Add(index))
                throw new InvalidDataException("Invalid Steam shortcut index.");
            fields.Clear();
            var data = ReadObject(0);
            uint.TryParse(data.GetValueOrDefault("appid"), out uint id);
            entries.Add(new(data.GetValueOrDefault("appname", ""), data.GetValueOrDefault("exe", "").Trim('"'),
                data.GetValueOrDefault("launchoptions", ""), id));
            var entry = entries[^1];
            string options = entry.Options.Trim();
            if (id != 0 && Path.GetFileName(entry.Exe).Equals("XCrowbar.exe", StringComparison.OrdinalIgnoreCase)
                && options.Length == LaunchPrefix.Length + 64 && options.StartsWith(LaunchPrefix, StringComparison.Ordinal)
                && options[LaunchPrefix.Length..].All(Uri.IsHexDigit))
            {
                var exe = fields["exe"];
                targets.Add(new(entry, exe, fields.GetValueOrDefault("StartDir", new Field(exe.End, exe.End)),
                    data.GetValueOrDefault("StartDir", ""), data["exe"] == "\"" + entry.Exe + "\""));
            }
        }
        end = (int)stream.Position - 1;
        if (input.ReadByte() != 8 || stream.Position != stream.Length)
            throw new InvalidDataException("Unexpected Steam shortcut footer.");
    }

    public bool Contains(Game game) => entries.Any(e =>
        e.Options.Equals(game.Options, StringComparison.OrdinalIgnoreCase)
        || e.Options.Contains(game.AppId, StringComparison.OrdinalIgnoreCase)
        || (game.StoreId is { Length: >= 8 } && e.Options.Contains("ProductId=" + game.StoreId, StringComparison.OrdinalIgnoreCase))
        || (game.Helper != null && e.Exe.Equals(game.Helper, StringComparison.OrdinalIgnoreCase)));

    public static uint ShortcutId(string quotedPath, string name)
    {
        uint crc = uint.MaxValue;
        foreach (byte b in Utf.GetBytes(quotedPath + name))
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        }
        return ~crc | 0x80000000;
    }

    public static void ValidatePath(string executable)
    {
        // Steam may launch via a Win32 API that still applies MAX_PATH including the terminator.
        if (executable.Length >= 260)
            throw new PathTooLongException($"The XCrowbar path is {executable.Length} characters long. Move the entire build folder to a shorter path (259 characters or fewer including XCrowbar.exe), then reopen XCrowbar.");
        if (!Path.IsPathFullyQualified(executable) || string.IsNullOrEmpty(Path.GetFileName(executable)) ||
             executable.Contains('"') || executable.Contains('\0')
            || executable.StartsWith(@"\\?\") || executable.StartsWith(@"\\.\"))
            throw new ArgumentException("Open XCrowbar from a standard absolute Windows path.");
    }

    static string WorkingDirectory(string executable)
    {
        string dir = Path.GetDirectoryName(executable)!;
        return Path.EndsInDirectorySeparator(dir) ? dir : dir + "\\";
    }

    IEnumerable<Target> Outdated(string executable)
    {
        ValidatePath(executable);
        string directory = WorkingDirectory(executable);
        return targets.Where(t => !t.Quoted || !t.Entry.Exe.Equals(executable, StringComparison.OrdinalIgnoreCase)
            || !Path.TrimEndingDirectorySeparator(t.StartDir.Trim('"')).Equals(
                Path.TrimEndingDirectorySeparator(directory), StringComparison.OrdinalIgnoreCase));
    }

    public Entry[] PendingUpdates(string executable) => Outdated(executable).Select(t => t.Entry).ToArray();

    public byte[] UpdatePaths(string executable)
    {
        var edits = new List<(Field Field, string Value)>();
        foreach (var t in Outdated(executable))
        {
            edits.Add((t.Exe, "\"" + executable + "\""));
            edits.Add((t.Directory, WorkingDirectory(executable)));
        }

        using var output = new MemoryStream();
        int position = 0;
        foreach (var (field, value) in edits.OrderBy(e => e.Field.Start))
        {
            output.Write(bytes, position, field.Start - position);
            // A missing StartDir is inserted immediately after the executable.
            if (field.Start == field.End) output.Write("\u0001StartDir\0"u8);
            output.Write(Utf.GetBytes(value));
            output.WriteByte(0);
            position = field.End;
        }
        output.Write(bytes, position, bytes.Length - position);
        return output.ToArray();
    }

    public byte[] Append(IEnumerable<Game> games, string executable)
    {
        ValidatePath(executable);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Text(string s)
        {
            if (s.Contains('\0')) throw new InvalidDataException("Unexpected null character.");
            writer.Write(Utf.GetBytes(s));
            writer.Write((byte)0);
        }
        void Header(byte kind, string key) { writer.Write(kind); Text(key); }
        void Str(string key, string s) { Header(1, key); Text(s); }
        void Num(string key, uint n = 0) { Header(2, key); writer.Write(n); }
        void End() => writer.Write((byte)8);

        writer.Write(bytes, 0, end);
        string quoted = "\"" + executable + "\"";
        var used = entries.Select(e => e.Id).ToHashSet();
        int index = 0;
        foreach (var g in games.DistinctBy(g => g.Key).Where(g => !Contains(g)))
        {
            while (indices.Contains(index)) index++;
            uint id = ShortcutId(quoted, g.Title);
            while (!used.Add(id)) id = (id + 1) | 0x80000000u;
            Header(0, (index++).ToString());
            Num("appid", id);
            Str("appname", g.Title);
            Str("exe", quoted);
            Str("StartDir", WorkingDirectory(executable));
            Str("icon", g.Icon ?? "");
            Str("ShortcutPath", "");
            Str("LaunchOptions", g.Options);
            Num("IsHidden"); Num("AllowDesktopConfig", 1); Num("AllowOverlay", 1);
            Num("OpenVR"); Num("Devkit"); Str("DevkitGameID", ""); Num("DevkitOverrideAppID");
            Num("LastPlayTime"); Str("FlatpakAppID", ""); Str("sortas", "");
            Header(0, "tags"); Str("0", "Xbox"); End(); End();
        }
        End(); End();
        return stream.ToArray();
    }
}
