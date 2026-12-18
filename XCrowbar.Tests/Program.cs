using XCrowbar;

if (args is ["--scan"])
{
    var catalog = Task.Run(GameScanner.Scan).GetAwaiter().GetResult();
    Console.WriteLine($"{catalog.Games.Count} packaged apps, {catalog.Warnings.Count} scan warnings.");
    var detection = SteamClient.Detect();
    var profiles = detection.Profiles;
    Console.WriteLine($"Steam detection: {detection.Status}. {profiles.Length} Steam profiles.");
    var library = profiles.Length > 0 ? ShortcutFile.Open(profiles[0].FilePath) : new ShortcutFile(null);
    foreach (var g in catalog.Games.Where(g => g.Classified))
        Console.WriteLine($"{g.Title} | {g.Source} | icon={g.Icon != null} | trusted={g.Helper != null && Signature.Trusted(g.Helper)} | in library={library.Contains(g)}");
    var classified = catalog.Games.Where(g => g.Classified).ToArray();
    var preview = new ShortcutFile(library.Append(classified, Path.Combine(AppContext.BaseDirectory, "XCrowbar.exe")));
    if (!classified.All(preview.Contains)) throw new Exception("Preview failed.");
    Console.WriteLine($"In-memory preview would add {preview.Entries.Count - library.Entries.Count} shortcuts.");
    return;
}

int passed = 0;
void Check(bool value, string label)
{
    if (!value) throw new Exception("FAILED " + label);
    Console.WriteLine("PASS " + label);
    passed++;
}

void Throws<T>(Action test, string label) where T : Exception
{
    try { test(); }
    catch (T) { Check(true, label); return; }
    throw new Exception("Expected " + typeof(T).Name);
}

var dir = Directory.CreateTempSubdirectory("XCrowbar.Tests-").FullName;
try
{
    void CheckUnavailable(string? path, SteamStatus expected, string label)
    {
        var result = SteamClient.Detect(path, null, null);
        Check(result.Status == expected && result.Client == null && result.Profiles.Length == 0, label);
    }
    CheckUnavailable(null, SteamStatus.NotFound, "No registered Steam installation");
    CheckUnavailable(Path.Combine(dir, "removed"), SteamStatus.NotFound, "Stale registry path");
    CheckUnavailable(dir, SteamStatus.Incomplete, "Installation missing steam.exe");
    string executable = Path.Combine(dir, "steam.exe");
    File.WriteAllBytes(executable, []);
    CheckUnavailable(dir, SteamStatus.NoProfiles, "First launch without userdata");
    Directory.CreateDirectory(Path.Combine(dir, "userdata"));
    CheckUnavailable(dir, SteamStatus.NoProfiles, "Empty userdata");
    Directory.CreateDirectory(Path.Combine(dir, "userdata", "0", "config"));
    Directory.CreateDirectory(Path.Combine(dir, "userdata", "999"));
    CheckUnavailable(dir, SteamStatus.NoProfiles, "Ignore invalid accounts and missing config folders");

    var avatarCache = Directory.CreateDirectory(Path.Combine(dir, "config", "avatarcache"));
    var avatar = Path.Combine(avatarCache.FullName, "76561197972611406.png");
    File.WriteAllBytes(avatar, []);
    foreach (string id in new[] { "12345678", "123", "0" })
        Directory.CreateDirectory(Path.Combine(dir, "userdata", id, "config"));
    var users = Path.Combine(dir, "config", "loginusers.vdf");
    Check(SteamClient.ReadProfiles(dir, null).All(p => p.Name == "Steam account"), "Missing profile metadata");
    File.WriteAllText(users, """
        "users"
        {
            "76561197960265851"
            {
                "AccountName" "private"
            }
            "76561197972611406"
            {
                "AccountName" "login"
                "PersonaName" "João \"Ace\""
            }
        }
        """);
    var detected = SteamClient.Detect(Path.Combine(dir, "config"), dir, "12345678");
    Check(detected.Status == SteamStatus.Ready && detected.Client != null, "Use valid machine installation after stale user registration");
    var accounts = detected.Profiles;
    File.Delete(executable);
    CheckUnavailable(dir, SteamStatus.Incomplete, "Refresh rejects leftover profiles after Steam removal");
    File.WriteAllBytes(executable, []);
    Check(SteamClient.Detect(dir, null, null).Profiles.Length == 2, "Refresh recovers after repair without an active account");
    Check(accounts.Length == 2 && accounts[0].Label == "João \"Ace\" (••••5678)  ·  Active",
        "Active profile uses the public name and masked account number");
    Check(accounts[0].AvatarPath == avatar && accounts[0].FilePath == Path.Combine(dir, "userdata", "12345678", "config", "shortcuts.vdf"),
        "Local avatar and unmodified shortcut destination");
    Check(accounts[1].AvatarPath == null && accounts[1].ToString() == "Steam account (••••)",
        "No login name or full short ID in fallback");
    File.WriteAllText(users, "broken");
    Check(SteamClient.ReadProfiles(dir, null).Length == 2, "Malformed metadata does not block discovery");

    var profile = new Profile("100", dir, true);
    string exe = Path.Combine(dir, "Test App.exe");
    File.WriteAllText(exe, "");
    var a = new Game("Game Ω", "Studio.A_123!Foo", "game", null, null, null, true);
    var b = a with { AppId = "Studio.B_123!Bar" };
    var c = b with { AppId = "Studio.C_123!Sample", Title = "New" };
    var steam = new FakeClient();
    ImportResult Add(bool approved, params Game[] set) => Importer.Run(steam, profile, set, exe, approved, dir);
    Check(ShortcutFile.ShortcutId("12345","6789") == 0xcbf43926u, "CRC32 reference vector");
    var first = Add(false, a, a);
    var original = File.ReadAllBytes(profile.FilePath);
    Check(first.Changed == 1 && first.Backup == null && !steam.Running, "First import and duplicate selection");
    Check(new ShortcutFile(original).Entries.Single().Name == a.Title, "UTF-8 round trip");
    steam.Running = true;
    Throws<InvalidOperationException>(() => Add(false, b), "Restart requires confirmation");
    Check(steam.Stops == 0 && Add(true, a).Changed == 0 && steam.Stops == 0, "No restart for repeat import");
    var added = Add(true, b, c);
    Check(steam.Starts == 1 && steam.Stops == 1 && steam.Running, "Restart after import");
    Check(File.ReadAllBytes(added.Backup!).SequenceEqual(original), "Exact backup");
    var merged = File.ReadAllBytes(profile.FilePath);
    Check(merged.AsSpan().StartsWith(original.AsSpan(0, original.Length - 2)), "Preserve existing records");
    var library = new ShortcutFile(merged);
    Check(library.Entries.Select(e => e.Id).Distinct().Count() == 3 && library.Contains(b), "Same title, different packages");
    Check(library.Append([a,b,c], exe).SequenceEqual(merged), "Idempotent merge");
    Throws<EndOfStreamException>(() => new ShortcutFile(merged[..^1]), "Reject truncated input");
    File.WriteAllBytes(profile.FilePath, [1,2,3]);
    Throws<InvalidDataException>(() => Add(true, a), "Reject malformed library");
    Check(File.ReadAllBytes(profile.FilePath).Length == 3 && steam.Stops == 1, "No changes for corrupt input");
    File.WriteAllBytes(profile.FilePath, original);
    steam.OnStop = () => File.WriteAllBytes(profile.FilePath, [1]);
    Throws<InvalidDataException>(() => Add(true, b), "Re-read file after shutdown");
    Check(steam.Starts == 2 && steam.Running, "Restart even after failure");
    steam.OnStop = null;
    File.WriteAllBytes(profile.FilePath, original);
    steam.OnStop = () => File.WriteAllBytes(profile.FilePath, merged);
    Check(Add(true,b).Changed == 0 && File.ReadAllBytes(profile.FilePath).SequenceEqual(merged),
        "Preserve changes Steam wrote on shutdown");
    steam.OnStop = null;
    steam.FailStart = true;
    Check(Add(true, a with { AppId = "Studio.D_123!App" }).RestartWarning != null, "Report a failed restart separately");

    string oldExe = @"C:\Old Folder\XCrowbar.exe";
    string newExe = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, "New build Ω")).FullName, "XCrowbar.exe");
    File.WriteAllBytes(newExe, []);
    var moved = new Profile("200", Directory.CreateDirectory(Path.Combine(dir, "moved")).FullName, false);
    var client = new FakeClient { Running = true };
    ImportResult Update(bool approved) => Importer.UpdatePaths(client, moved, newExe, approved, dir);
    Check(Update(false).Changed == 0 && !File.Exists(moved.FilePath), "No file created for an empty update");
    byte[] external = new ShortcutFile(null).Append([c], exe);
    byte[] before = new ShortcutFile(external).Append([a,b], oldExe);
    int lastPlayed = before.AsSpan().IndexOf("LastPlayTime\0"u8) + "LastPlayTime\0"u8.Length;
    lastPlayed += before.AsSpan(lastPlayed).IndexOf("LastPlayTime\0"u8) + "LastPlayTime\0"u8.Length;
    BitConverter.GetBytes(1750000000).CopyTo(before, lastPlayed);
    File.WriteAllBytes(moved.FilePath, before);
    Throws<InvalidOperationException>(() => Update(false), "Path updates require restart approval");
    Check(client.Stops == 0, "No shutdown without approval");
    var repair = Update(true);
    byte[] after = File.ReadAllBytes(moved.FilePath);
    var repaired = new ShortcutFile(after);
    Check(repair.Changed == 2 && client.Stops == 1 && client.Starts == 1, "Update multiple XCrowbar shortcuts and restart once");
    Check(File.ReadAllBytes(repair.Backup!).SequenceEqual(before), "Exact pre-update backup");
    Check(repaired.Entries.Skip(1).All(e => e.Exe == newExe) && repaired.PendingUpdates(newExe).Length == 0,
        "New path with spaces and Unicode");
    Check(repaired.Entries.Select(e => e.Id).SequenceEqual(new ShortcutFile(before).Entries.Select(e => e.Id)), "Keep original AppIDs");
    Check(after.AsSpan().StartsWith(external.AsSpan(0, external.Length - 2)), "Leave other launchers untouched");
    Check(repaired.UpdatePaths(oldExe).SequenceEqual(before), "Round trip preserves timestamps, tags, names and options byte for byte");
    Check(Update(false).Changed == 0 && client.Stops == 1, "No shutdown or duplicate entries when already up to date");
    var invalidOptions = before.ToArray();
    invalidOptions[invalidOptions.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(a.Options)) + 9] = (byte)'Z';
    Check(new ShortcutFile(invalidOptions).PendingUpdates(newExe).Length == 1, "Skip invalid XCrowbar launch keys");
    byte[] oldSingle = new ShortcutFile(null).Append([a], oldExe);
    int quote = oldSingle.AsSpan().IndexOf("\u0001exe\0"u8) + "\u0001exe\0"u8.Length;
    int closeQuote = quote + oldExe.Length + 1;
    byte[] unquoted = [.. oldSingle[..quote], .. oldSingle[(quote + 1)..closeQuote], .. oldSingle[(closeQuote + 1)..]];
    Check(new ShortcutFile(unquoted).UpdatePaths(oldExe).SequenceEqual(oldSingle), "Repair missing quotes for paths with spaces");
    int startDir = oldSingle.AsSpan().IndexOf("\u0001StartDir\0"u8);
    int nextField = oldSingle.AsSpan().IndexOf("\u0001icon\0"u8);
    byte[] missing = [.. oldSingle[..startDir], .. oldSingle[nextField..]];
    Check(new ShortcutFile(missing).UpdatePaths(oldExe).SequenceEqual(oldSingle), "Repair missing StartDir even when the target is correct");
    File.WriteAllBytes(moved.FilePath, before);
    client.OnStop = () => File.WriteAllBytes(moved.FilePath, oldSingle);
    Check(Update(true).Changed == 1 && new ShortcutFile(File.ReadAllBytes(moved.FilePath)).Entries.Count == 1,
        "Respect shortcut removals during Steam shutdown");
    client.OnStop = null;
    string BoundaryPath(int length) => @"C:\" + new string('x', length - @"C:\\XCrowbar.exe".Length) + @"\XCrowbar.exe";
    string limit = BoundaryPath(259);
    Check(new ShortcutFile(new ShortcutFile(oldSingle).UpdatePaths(limit)).Entries.Single().Exe == limit,
        "Accept 259-character executable path without truncation");
    Throws<PathTooLongException>(() => Importer.UpdatePaths(client, moved, BoundaryPath(260), true, dir), "Reject 260-character target before restart");
    Throws<PathTooLongException>(() => Importer.Run(client, moved, [a], BoundaryPath(260), true, dir), "Apply same limit to imports");
    Throws<ArgumentException>(() => ShortcutFile.ValidatePath(@"\\?\C:\XCrowbar.exe"), "Reject extended device paths");
    Throws<ArgumentException>(() => ShortcutFile.ValidatePath("XCrowbar.exe"), "Reject relative targets");
    Check(client.Stops == 2, "No Steam shutdown for rejected paths");

    string manifest = Path.Combine(dir, "AppxManifest.xml");
    File.WriteAllText(manifest, """<Package xmlns="urn:example"><Identity Name="Studio.A"/><Applications><Application Id="Foo" Executable="GameLaunchHelper.exe"/></Applications></Package>""");
    var apps = new Dictionary<string,string> { [a.AppId] = a.Title };
    Check(!GameScanner.ReadFolder(dir, apps, true).Any(), "Skip folders without a game config");
    string config = Path.Combine(dir, "MicrosoftGame.config");
    File.WriteAllText(config, "<Game><StoreId>Example</StoreId></Game>");
    Check(!GameScanner.ReadFolder(dir, apps, true).Any(), "Skip DLC without a playable target");
    File.WriteAllText(config, """<Game><ExecutableList><Executable Name="game.exe" Id="Foo"/></ExecutableList></Game>""");
    File.WriteAllText(Path.Combine(dir, "gamelaunchhelper.exe"), "");
    var discovered = GameScanner.ReadFolder(dir, apps, true).Single();
    Check(discovered.Key == a.Key && discovered.ProcessName == "game", "Resolve registered game");
    Check(!Signature.Trusted(discovered.Helper!), "Reject unsigned helper");
    File.Delete(config);
    File.WriteAllText(manifest, """<Package><Identity Name="Studio.A"/><Applications><Application Id="Foo" Executable="Arcade.exe"><Extensions><Protocol Name="ms-xbl-12345678"/></Extensions></Application></Applications></Package>""");
    var storeGame = GameScanner.ReadFolder(dir, apps, false).Single();
    Check(storeGame.Classified && storeGame.Helper == null && storeGame.ProcessName == "Arcade", "Store activation without an Xbox helper");
    var samples = new Queue<bool>([false, true, false, true, false, false, false]);
    Launcher.Monitor(samples.Dequeue, _ => {}, 2, 3);
    Check(samples.Count == 0, "Wait through process handoff and exit after three misses");
    Throws<TimeoutException>(() => Launcher.Monitor(() => false, _ => {}, 1, 3), "Launch timeout");
    Throws<ArgumentException>(() => Launcher.Launch("../file.exe"), "Reject arbitrary launch paths");
    Console.WriteLine($"{passed} checks passed.");
}
finally { Directory.Delete(dir, true); }

sealed class FakeClient : ISteamClient
{
    public bool Running { get; set; }
    public int Starts, Stops;
    public Action? OnStop;
    public bool FailStart;
    public void Stop() { Stops++; Running = false; OnStop?.Invoke(); }
    public void Start() { Starts++; if (FailStart) throw new IOException(); Running = true; }
}
