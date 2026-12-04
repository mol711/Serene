#nullable disable
using System;
using System.IO;
using System.Text;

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
            Directory.CreateDirectory(Path.GetDirectoryName(absolutePath));
            string temporary = absolutePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, contents);
                if (File.Exists(absolutePath))
                    File.Replace(temporary, absolutePath, backup ? absolutePath + ".bak" : null);
                else
                    File.Move(temporary, absolutePath);
            }
            finally
            {
                // A cleanup failure must not replace the original write/replace exception.
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
