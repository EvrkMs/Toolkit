using System;
using System.Collections.Generic;

namespace Toolkit
{
    internal sealed class Cli
    {
        private readonly Dictionary<string, string> _options =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<string> _flags =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public string Verb = "";
        public string SubVerb = "";

        public static readonly string[] ValueOptions = new[]
        {
            "--config", "--explorer-restart", "--root", "--source", "--dest",
            "--recreate", "--include-programdata", "--include-program-files",
            "--resolution"
        };

        public static Cli Parse(string[] args)
        {
            Cli cli = new Cli();
            List<string> positional = new List<string>();

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.IsNullOrWhiteSpace(a)) continue;

                if (a.StartsWith("--", StringComparison.Ordinal) || a.StartsWith("-", StringComparison.Ordinal))
                {
                    if (IsValueOption(a))
                    {
                        if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i+1]) || args[i+1].StartsWith("-"))
                            throw new ArgumentException("Нет значения для " + a);
                        cli._options[Normalize(a)] = args[++i];
                    }
                    else
                    {
                        cli._flags.Add(Normalize(a));
                    }
                    continue;
                }

                positional.Add(a);
            }

            if (positional.Count > 0) cli.Verb = positional[0];
            if (positional.Count > 1) cli.SubVerb = positional[1];

            if (positional.Count > 2) throw new ArgumentException("Лишний аргумент: " + positional[2]);
            cli.Verb = cli.Verb.ToLowerInvariant();
            cli.SubVerb = cli.SubVerb.ToLowerInvariant();
            return cli;
        }

        public void Validate()
        {
            string command = (Verb + " " + SubVerb).Trim();
            switch (command)
            {
                case "run": case "boot": case "user": case "reg": case "nvidia":
                case "resolutions": case "scaling": case "audio": case "symlink":
                case "steam": case "steam icons": case "explorer restart":
                case "taskbar save": case "taskbar load": case "shortcuts save": case "shortcuts load":
                case "guard": case "guard install": case "guard remove": case "guard status": break;
                default: throw new ArgumentException("Неизвестная или неполная команда: " + command);
            }
            foreach (string flag in _flags)
            {
                if (flag == "--v" || flag == "--verbose" || flag == "--sandbox") continue;
                if (flag == "--dry-run" && Verb == "symlink") continue;
                throw new ArgumentException("Неизвестный ключ: " + flag);
            }
            foreach (string key in _options.Keys)
            {
                if (key == "--config") continue;
                if (key == "--explorer-restart" && Verb != "boot" &&
                    Matches(key, "auto|never|force")) continue;
                if (key == "--resolution" && Verb == "shortcuts" && Matches(key, "[1-9][0-9]*x[1-9][0-9]*")) continue;
                if (Verb == "symlink" && (key == "--root" || key == "--source" || key == "--dest" ||
                    ((key == "--recreate" || key.StartsWith("--include-")) && Matches(key, "true|false|1|0|yes|no|on|off")))) continue;
                throw new ArgumentException("Проверьте параметр " + key + " для " + command);
            }
            if (_options.ContainsKey("--source") != _options.ContainsKey("--dest"))
                throw new ArgumentException("--source и --dest задаются вместе");
        }

        private bool Matches(string key, string pattern)
        {
            return System.Text.RegularExpressions.Regex.IsMatch(_options[key], "^(" + pattern + ")$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        public string Option(string name, string fallback)
        {
            string value;
            if (_options.TryGetValue(Normalize(name), out value) && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
            return fallback;
        }

        public bool Flag(string name)
        {
            return _flags.Contains(Normalize(name));
        }

        public bool Bool(string name, bool fallback)
        {
            string raw = Option(name, null);
            if (string.IsNullOrWhiteSpace(raw)) return _flags.Contains(Normalize(name)) ? true : fallback;

            string v = raw.Trim().ToLowerInvariant();
            if (v == "1" || v == "true" || v == "yes" || v == "on") return true;
            if (v == "0" || v == "false" || v == "no" || v == "off") return false;
            return fallback;
        }

        private static bool IsValueOption(string arg)
        {
            string normalized = Normalize(arg);
            for (int i = 0; i < ValueOptions.Length; i++)
            {
                if (string.Equals(ValueOptions[i], normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static string Normalize(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "";
            return "--" + arg.TrimStart('-').ToLowerInvariant();
        }
    }
}
