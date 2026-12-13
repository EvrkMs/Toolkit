using System;
using System.IO;
using System.Text;

namespace Toolkit
{
    internal static class Log
    {
        private static readonly object _lock = new object();
        private static string _path;
        private static bool _verbose;
        private static int _warnings;
        public static int Warnings { get { return _warnings; } }

        public static void Init(string baseDir, bool verbose, string command)
        {
            string directory = Path.Combine(baseDir, "logs");
            string name = "toolkit-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" +
                command + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".log";
            try
            {
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, name);
                using (FileStream file = File.Open(path, FileMode.CreateNew, FileAccess.Write)) { }
                _path = path;
            }
            catch (Exception ex) { Console.Error.WriteLine("WARN log: " + ex.Message); }
            _verbose = verbose;
        }

        public static void Write(string component, string message)
        {
            string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " +
                          (component ?? "").PadRight(8) + " " + message;

            lock (_lock)
            {
                if (message.StartsWith("WARN") || message.Contains(" FAIL ")) _warnings++;
                try
                {
                    if (_path != null) File.AppendAllText(_path, line + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                    // Логирование никогда не должно ронять полезную работу.
                }
            }

            if (_verbose || (!message.StartsWith("usbOnly ") && !message.StartsWith("agc endpoint ") &&
                !message.StartsWith("capture endpoint ")) || message.Contains("FAIL") || message.Contains("SKIP"))
            {
                Console.WriteLine(_verbose ? line : "[" + component + "] " + message);
            }
        }
    }
}
