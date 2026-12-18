namespace XCrowbar;

public sealed record ImportResult(int Changed, string? Backup, string? RestartWarning = null);

public static class Importer
{
    public static ImportResult Run(ISteamClient steam, Profile profile, Game[] selection, string exe,
        bool restartApproved, string backupRoot) =>
        Execute(steam, profile, selection, exe, restartApproved, backupRoot);

    public static ImportResult UpdatePaths(ISteamClient steam, Profile profile, string exe,
        bool restartApproved, string backupRoot) =>
        Execute(steam, profile, null, exe, restartApproved, backupRoot);

    // A null selection updates existing targets only. An empty selection imports nothing.
    static ImportResult Execute(ISteamClient steam, Profile profile, Game[]? selection, string exe,
        bool restartApproved, string backupRoot)
    {
        using var gate = new Mutex(false, @"Local\XCrowbar.Import");
        try { if (!gate.WaitOne(0)) throw new InvalidOperationException("Another shortcut operation is running."); }
        catch (AbandonedMutexException) { }
        try
        {
            ShortcutFile.ValidatePath(exe);
            if (!File.Exists(exe)) throw new FileNotFoundException("Build the desktop app first.");
            var library = ShortcutFile.Open(profile.FilePath);
            if (selection == null ? library.PendingUpdates(exe).Length == 0 : selection.All(library.Contains))
                return new(0, null);
            bool restart = steam.Running;
            if (restart && !restartApproved) throw new InvalidOperationException("Steam opened during the operation. Confirm the restart and retry.");
            ImportResult result;
            string? warning = null;
            try
            {
                if (restart) steam.Stop();
                result = Save(steam, profile, selection, exe, backupRoot);
            }
            finally
            {
                if (restart && !steam.Running)
                {
                    try { steam.Start(); }
                    catch (Exception) { warning = "Steam could not restart. Open it manually."; }
                }
            }
            return result with { RestartWarning = warning };
        }
        finally { gate.ReleaseMutex(); }
    }

    static ImportResult Save(ISteamClient steam, Profile profile, Game[]? games, string exe, string backupRoot)
    {
        string path = profile.FilePath;
        if (steam.Running) throw new IOException("Steam is still running.");
        // Steam can flush changes during shutdown. Always merge from the last on-disk version.
        byte[]? original = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var current = new ShortcutFile(original);
        int changed;
        byte[] updated;
        if (games == null)
        {
            changed = current.PendingUpdates(exe).Length;
            if (changed == 0) return new(0, null);
            updated = current.UpdatePaths(exe);
            var parsed = new ShortcutFile(updated);
            if (parsed.PendingUpdates(exe).Length != 0 ||
                !parsed.Entries.Select(e => e.Id).SequenceEqual(current.Entries.Select(e => e.Id)))
                throw new InvalidDataException("Shortcut path verification failed.");
        }
        else
        {
            var pending = games.DistinctBy(g => g.Key).Where(g => !current.Contains(g)).ToArray();
            changed = pending.Length;
            if (changed == 0) return new(0, null);
            updated = current.Append(pending, exe);
            var parsed = new ShortcutFile(updated);
            if (parsed.Entries.Count != current.Entries.Count + changed || !pending.All(parsed.Contains))
                throw new InvalidDataException("Shortcut validation failed.");
        }
        string? backup = null;
        if (original != null)
        {
            string dir = Path.Combine(backupRoot, profile.Id);
            Directory.CreateDirectory(dir);
            backup = Path.Combine(dir, $"shortcuts-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.vdf");
            File.WriteAllBytes(backup, original);
            if (!File.ReadAllBytes(backup).SequenceEqual(original)) throw new IOException("Could not verify the backup.");
        }

        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(updated);
                file.Flush(true);
            }
            if (!updated.SequenceEqual(File.ReadAllBytes(temp))) throw new IOException("Temporary file verification failed.");
            if (steam.Running || (original != null && !original.SequenceEqual(File.ReadAllBytes(path))))
                throw new IOException("Steam or the library changed. Refresh and retry.");
            if (original == null) File.Move(temp, path);
            else File.Replace(temp, path, null);
            try
            {
                if (!updated.SequenceEqual(File.ReadAllBytes(path))) throw new IOException("Saved shortcut verification failed.");
            }
            catch
            {
                if (!steam.Running && backup != null)
                {
                    File.Copy(backup, temp);
                    File.Replace(temp, path, null);
                }
                throw;
            }
            return new(changed, backup);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
