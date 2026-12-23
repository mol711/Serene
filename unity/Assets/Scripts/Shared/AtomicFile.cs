#nullable disable
using System;
using System.IO;
using System.Text;
using System.Threading;

namespace Serene.Shared
{
    public static class AtomicFile
    {
        public static void WriteText(string path, string contents, bool backup = false)
        {
            WriteBytes(path, new UTF8Encoding(false).GetBytes(contents), backup);
        }

        public static void WriteBytes(string path, byte[] contents, bool backup = false)
        {
            string absolutePath = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(absolutePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            RejectReparsePoint(absolutePath);
            string backupPath = backup ? absolutePath + ".bak" : null;
            if (backupPath != null)
                RejectReparsePoint(backupPath);

            string temporary = absolutePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var fs = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (contents != null && contents.Length > 0)
                        fs.Write(contents, 0, contents.Length);
                    fs.Flush(true);
                }

                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        RejectReparsePoint(absolutePath);
                        if (File.Exists(absolutePath))
                            File.Replace(temporary, absolutePath, backupPath);
                        else
                            File.Move(temporary, absolutePath);
                        break;
                    }
                    catch (Exception ex) when (attempt < 3 && (ex is IOException || ex is FileNotFoundException))
                    {
                        Thread.Sleep(20);
                    }
                }
            }
            finally
            {
                // A cleanup failure must not replace the original write/replace exception.
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        static void RejectReparsePoint(string path)
        {
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing to overwrite a reparse point.");
        }
    }
}
