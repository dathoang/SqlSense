using System;
using System.IO;
using System.Text;

namespace SqlSense.App
{
    /// <summary>
    /// A file written in one step: a temporary file next to it, moved into its place once everything is written.
    /// Settings, the window state and exported results are all written this way.
    /// </summary>
    internal static class AtomicFile
    {
        /// <summary>Text as UTF-8 without a byte order mark; the directory is made when it is not there (the app's own files).</summary>
        /// <exception cref="IOException" />
        /// <exception cref="UnauthorizedAccessException" />
        public static void Write(string path, string text) => Write(path, file =>
        {
            var bytes = new UTF8Encoding(false).GetBytes(text);
            file.Write(bytes, 0, bytes.Length);
        }, createDirectory: true);

        /// <summary>
        /// The file that is replaced keeps its permissions (a file made private stays private, from the first byte
        /// written), and a path that is a link stays one: the file it points to is what is replaced. A failure,
        /// whatever <paramref name="write"/> throws included, leaves the old file as it was and no temporary file
        /// behind. Where no file can be created next to the target (a directory one may not write to) the target
        /// itself is written, which is the one case that is not all-or-nothing.
        /// </summary>
        /// <exception cref="IOException" />
        /// <exception cref="UnauthorizedAccessException" />
        public static void Write(string path, Action<Stream> write, bool createDirectory = false)
        {
            var target = Target(Path.GetFullPath(path));
            var directory = Path.GetDirectoryName(target) ?? "";
            if (createDirectory && directory.Length > 0) Directory.CreateDirectory(directory);
            var exists = File.Exists(target);
            var temp = Path.Combine(directory, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");

            FileStream file;
            try
            {
                file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (UnauthorizedAccessException) when (exists)
            {
                using (var direct = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                    write(direct);
                return;
            }

            try
            {
                using (file)
                {
                    if (exists && !OperatingSystem.IsWindows()) File.SetUnixFileMode(file.SafeFileHandle, File.GetUnixFileMode(target));
                    write(file);
                }
                File.Move(temp, target, overwrite: true);
            }
            catch
            {
                try
                {
                    File.Delete(temp);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // The failure that matters is the one already on its way to the caller.
                }
                throw;
            }
        }

        /// <summary>The file a path leads to: itself, or what the last link of a chain of links points to.</summary>
        private static string Target(string path)
        {
            var info = new FileInfo(path);
            return info.LinkTarget == null ? path : info.ResolveLinkTarget(true)?.FullName ?? path;
        }
    }
}
