using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Toolkit
{
    internal static class ShortcutCheck
    {
        public static bool Valid(string name, string data, bool pinned)
        {
            if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || string.IsNullOrWhiteSpace(data)) return false;
            string ext = Path.GetExtension(name).ToLowerInvariant();
            if (ext != ".lnk" && ext != ".url" && !(pinned && ext == ".website")) return false;
            try { return Convert.FromBase64String(data).Length > 0; }
            catch (FormatException) { return false; }
        }

        public static void CheckBytes(string path, byte[] expected)
        {
            if (!Bytes.Equal(File.ReadAllBytes(path), expected))
                throw new IOException("Shortcut verification failed: " + path);
        }

        // Недоступный диск или отсутствующая программа не мешают восстановлению файла.
        // Не запускаем цель и не обращаемся к сетевым ресурсам.
        public static void Inspect(string component, string path)
        {
            try
            {
                string target = Target(path);
                if (string.IsNullOrWhiteSpace(target))
                {
                    Log.Write(component, "target not resolved (possibly shell object): " + path);
                    return;
                }
                target = Environment.ExpandEnvironmentVariables(target);
                Uri uri;
                if (!Uri.TryCreate(target, UriKind.Absolute, out uri) || !uri.IsFile || uri.IsUnc) return;
                string local = uri.LocalPath;
                if (!File.Exists(local) && !Directory.Exists(local))
                    Log.Write(component, "WARN target missing: " + Path.GetFileName(path) + " -> " + local);
            }
            catch (Exception ex) { Log.Write(component, "WARN target check " + path + ": " + ex.Message); }
        }

        private static string Target(string path)
        {
            if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string line in File.ReadLines(path))
                    if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) return line.Substring(4).Trim();
                return null;
            }
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            object link = null;
            try
            {
                link = shell.CreateShortcut(path);
                return ((dynamic)link).TargetPath;
            }
            finally
            {
                if (link != null) Marshal.ReleaseComObject(link);
                Marshal.ReleaseComObject((object)shell);
            }
        }
    }
}
