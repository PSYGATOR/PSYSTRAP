namespace Bloxstrap.Diagnostics
{
    /// <summary>
    /// Clears what Roblox downloads and builds up while playing. Only the things named here: it leaves the sign-in
    /// (LocalStorage), Roblox's own settings, and everything Studio keeps in the same folder alone.
    /// </summary>
    public static class RobloxCache
    {
        public record Result(long Bytes, int Files, int Skipped);

        /// <param name="robloxFolder">%LocalAppData%\Roblox</param>
        /// <param name="tempFolder">%Temp%\Roblox</param>
        public static Result Clear(string robloxFolder, string tempFolder, DateTime keepLogsAfter)
        {
            long bytes = 0;
            int files = 0, skipped = 0;

            void Delete(string path)
            {
                try
                {
                    var file = new FileInfo(path);
                    long size = file.Length;

                    if (file.IsReadOnly)
                        file.IsReadOnly = false;

                    file.Delete();
                    bytes += size;
                    files++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skipped++; // something still has it open
                }
            }

            void Empty(string folder, bool removeItself)
            {
                var info = new DirectoryInfo(folder);

                // a link leads somewhere else on the PC; what's in there isn't ours to delete
                if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return;

                foreach (string file in Directory.GetFiles(folder))
                    Delete(file);

                foreach (string sub in Directory.GetDirectories(folder))
                    Empty(sub, true);

                if (!removeItself)
                    return;

                try { Directory.Delete(folder); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            // the list of what's in the cache; if it's in use the cache itself has to stay too
            string database = Path.Combine(robloxFolder, "rbx-storage.db");
            int before = skipped;

            foreach (string part in new[] { database, database + "-wal", database + "-shm" })
                if (skipped == before && File.Exists(part))
                    Delete(part);

            if (skipped == before)
            {
                Empty(Path.Combine(robloxFolder, "rbx-storage"), false);
                Empty(Path.Combine(robloxFolder, "rbx-storage-sc"), false);
            }

            Empty(tempFolder, false);

            string logs = Path.Combine(robloxFolder, "logs");

            if (Directory.Exists(logs))
                foreach (string log in Directory.GetFiles(logs, "*.log"))
                    if (File.GetLastWriteTime(log) < keepLogsAfter)
                        Delete(log);

            return new Result(bytes, files, skipped);
        }
    }
}
