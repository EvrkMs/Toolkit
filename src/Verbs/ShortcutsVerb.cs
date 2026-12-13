using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Toolkit
{
    internal static class ShortcutsVerb
    {
        // .url (интернет-ярлыки) — обычные текстовые файлы, копируются как есть, как и .lnk.
        private static readonly string[] ShortcutPatterns = new[] { "*.lnk", "*.url" };

        // Профили до версии 2 .url не содержали: чистить по ним .url нельзя, иначе все
        // url-ярлыки на столе были бы удалены как «лишние».
        private const int ProfileVersion = 2;

        // Сколько максимум ждём докачки иконок Steam, чтобы не задерживать раскладку.
        private const int SteamIconsWaitMs = 30000;

        private static IEnumerable<string> ListShortcutFiles(string folder)
        {
            foreach (string pattern in ShortcutPatterns)
            {
                foreach (string file in Directory.GetFiles(folder, pattern, SearchOption.TopDirectoryOnly))
                {
                    // Маска "*.url" по правилам 8.3 может зацепить "*.urlx" — проверяем точно.
                    string ext = Path.GetExtension(file);
                    if (string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(ext, ".url", StringComparison.OrdinalIgnoreCase))
                    {
                        yield return file;
                    }
                }
            }
        }

        private static bool IsUrlFile(string fileName)
        {
            return string.Equals(Path.GetExtension(fileName), ".url", StringComparison.OrdinalIgnoreCase);
        }

        // Тестовый стол и профиль создаются заново, без чтения пользовательских файлов.
        public static int Sandbox(Cli cli)
        {
            string root = Path.Combine(Path.GetTempPath(), "Toolkit-" + Guid.NewGuid().ToString("N"));
            string desktop = Path.Combine(root, "Desktop");
            string file = Path.Combine(desktop, "Test.url");
            string profile = Path.Combine(root, "test.json");
            Directory.CreateDirectory(desktop);
            try
            {
                const string sample = "[InternetShortcut]\r\nURL=https://example.invalid/";
                File.WriteAllText(file, sample);
                Snapshot data = new Snapshot {
                    CreatedAt = DateTime.Now, Version = ProfileVersion,
                    Resolution = cli.Option("--resolution", "1920x1080"),
                    Shortcuts = new List<ShortcutData>(), IconPositions = new List<IconPosition>()
                };
                CaptureFromFolder(desktop, "user", data.Shortcuts);
                Json.Write(profile, data);
                Snapshot saved = Json.Read<Snapshot>(profile);
                if (saved.Shortcuts.Count != 1 || saved.Resolution != data.Resolution ||
                    !Bytes.Equal(File.ReadAllBytes(file), Convert.FromBase64String(saved.Shortcuts[0].ContentBase64)))
                    throw new InvalidDataException("shortcut snapshot mismatch");
                Console.WriteLine("SANDBOX save verified shortcuts=1 resolution=" + saved.Resolution);
                if (cli.SubVerb == "load")
                {
                    File.WriteAllText(file, "changed");
                    int failures = 0;
                    if (Restore(saved.Shortcuts, ref failures, desktop, desktop, false) != 1 ||
                        failures != 0 || File.ReadAllText(file) != sample) return 10;
                    Console.WriteLine("SANDBOX load verified restored=1");
                }
                return 0;
            }
            finally
            {
                File.Delete(file);
                File.Delete(profile);
                Directory.Delete(desktop);
                Directory.Delete(root);
            }
        }

        public static int Save(Cli cli)
        {
            Directory.CreateDirectory(Paths.ShortcutProfilesDir);

            IntPtr listView;
            List<DesktopItem> desktopItems;
            bool stabilized;

            // Снимок недостроенного стола записал бы профиль с половиной иконок,
            // и этот обрезанный профиль потом разъехался бы по всем машинам.
            if (!DesktopListView.TryGetStableItems(10000, out listView, out desktopItems, out stabilized))
            {
                Log.Write("SHORTCUT", "desktop ListView not found or empty");
                return 10;
            }

            if (!stabilized)
            {
                Log.Write("SHORTCUT", "ОТМЕНА save: рабочий стол не устоялся, профиль мог получиться неполным");
                return 10;
            }

            // Разрешение всегда берётся с текущего экрана; --resolution нужен только
            // чтобы сохранить тот же снимок под другим именем профиля.
            string actual = NativeMethods.GetScreenResolution();
            string target = cli == null ? actual : cli.Option("--resolution", actual);

            Snapshot snapshot = new Snapshot();
            snapshot.Version = ProfileVersion;
            snapshot.Resolution = target;
            snapshot.CreatedAt = DateTime.Now;
            snapshot.Shortcuts = CaptureShortcuts();
            // Счётчик Explorer иногда стабилен ещё до появления новых файлов.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var names = desktopItems.Select(i => NormalizeName(i.Name)).ToList();
                var missing = new List<string>();
                foreach (ShortcutData link in snapshot.Shortcuts)
                {
                    int index = names.FindIndex(n =>
                        string.Equals(n, NormalizeName(link.Name), StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(n, NormalizeName(link.FileName), StringComparison.OrdinalIgnoreCase));
                    if (index >= 0) names.RemoveAt(index);
                    else missing.Add(link.FileName);
                }
                if (missing.Count == 0) break;
                if (attempt == 2)
                {
                    // Системные и локализованные имена могут отличаться от имён файлов.
                    Log.Write("SHORTCUT", "WARN no matching display name: " + string.Join(", ", missing));
                    break;
                }
                foreach (ShortcutData link in snapshot.Shortcuts.Where(s => missing.Contains(s.FileName)))
                {
                    var folder = link.Source == "common" ? Environment.SpecialFolder.CommonDesktopDirectory
                        : Environment.SpecialFolder.DesktopDirectory;
                    DesktopListView.NotifyItem(Path.Combine(Environment.GetFolderPath(folder), link.FileName), false);
                }
                Thread.Sleep(400);
                if (!DesktopListView.TryGetStableItems(3000, out listView, out desktopItems, out stabilized)
                    || !stabilized)
                {
                    Log.Write("SHORTCUT", "ERROR unstable desktop, profile unchanged");
                    return 10;
                }
            }
            snapshot.IconPositions = CapturePositions(desktopItems);

            string path = ProfilePath(target);
            Json.Write(path, snapshot);

            Log.Write("SHORTCUT", "saved and verified " + path +
                                  " shortcuts=" + snapshot.Shortcuts.Count +
                                  " icons=" + snapshot.IconPositions.Count);

            if (!string.Equals(target, actual, StringComparison.OrdinalIgnoreCase))
            {
                Log.Write("SHORTCUT", "WARN снято на " + actual + ", сохранено как " + target +
                                      ": координаты остались пиксельными от " + actual);
            }

            return 0;
        }

        public static int Load(Cli cli)
        {
            Directory.CreateDirectory(Paths.ShortcutProfilesDir);

            string resolution = NativeMethods.GetScreenResolution();
            if (cli != null) resolution = cli.Option("--resolution", resolution);

            string profilePath = ProfilePath(resolution);
            Snapshot snapshot = TryReadProfile(profilePath);
            if (snapshot == null)
            {
                // Нет профиля под это разрешение или он битый: берём самый свежий читаемый.
                string own = profilePath;
                foreach (string candidate in Directory.GetFiles(Paths.ShortcutProfilesDir, "*.json")
                             .OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    if (string.Equals(candidate, own, StringComparison.OrdinalIgnoreCase)) continue;

                    snapshot = TryReadProfile(candidate);
                    if (snapshot != null)
                    {
                        profilePath = candidate;
                        break;
                    }
                }

                if (snapshot == null)
                {
                    Log.Write("SHORTCUT", "no usable profile for " + resolution + " and no fallback");
                    return 10;
                }

                Log.Write("SHORTCUT", "no usable profile for " + resolution + ", using fallback: " + profilePath);
            }

            List<ShortcutData> shortcuts = snapshot.Shortcuts;
            if (shortcuts == null || shortcuts.Any(item => item == null ||
                !ShortcutCheck.Valid(item.FileName, item.ContentBase64, false)) ||
                snapshot.IconPositions == null || snapshot.IconPositions.Any(p => p == null))
            {
                Log.Write("SHORTCUT", "ERROR invalid profile, desktop unchanged: " + profilePath);
                return 10;
            }

            int failures = 0;
            int removed = RemoveExtra(shortcuts, snapshot.Version >= ProfileVersion, ref failures);
            int restored = Restore(shortcuts, ref failures,
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));

            // Иконки качаются параллельно с обновлением рабочего стола, до раскладки иконок:
            // обновление после раскладки могло бы сдвинуть уже расставленные позиции.
            Task<int> iconJob = SteamIcons.EnsureAsync(new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            });

            if (removed > 0 || restored > 0)
            {
                Thread.Sleep(400);
            }

            int icons = 0;
            try
            {
                if (iconJob.Wait(SteamIconsWaitMs)) icons = iconJob.Result;
                else Log.Write("SHORTCUT", "WARN иконки Steam не докачались за " + (SteamIconsWaitMs / 1000) + " c, продолжаем без ожидания");
            }
            catch (Exception ex)
            {
                Log.Write("SHORTCUT", "WARN steam icons: " + ex.Message);
            }

            if (icons > 0)
            {
                Thread.Sleep(400);
            }

            bool positioned = ApplyPositions(snapshot.IconPositions ?? new List<IconPosition>());

            Log.Write("SHORTCUT", "loaded " + profilePath + " restored=" + restored + " removedExtra=" + removed + " failed=" + failures);
            return positioned && failures == 0 ? 0 : 10;
        }

        /// <summary>null, если профиля нет, он пуст или не разбирается; причина пишется в лог.</summary>
        private static Snapshot TryReadProfile(string path)
        {
            if (!File.Exists(path)) return null;

            try
            {
                if (new FileInfo(path).Length == 0)
                {
                    Log.Write("SHORTCUT", "WARN профиль пуст (0 байт), нужен повторный shortcuts save: " + path);
                    return null;
                }

                Snapshot snapshot = Json.Read<Snapshot>(path);
                if (snapshot == null) Log.Write("SHORTCUT", "WARN профиль не разобран: " + path);
                return snapshot;
            }
            catch (Exception ex)
            {
                Log.Write("SHORTCUT", "WARN профиль повреждён: " + path + " :: " + ex.Message);
                return null;
            }
        }

        private static string ProfilePath(string resolution)
        {
            return Path.Combine(Paths.ShortcutProfilesDir, resolution + ".json");
        }

        private static List<ShortcutData> CaptureShortcuts()
        {
            List<ShortcutData> result = new List<ShortcutData>();
            string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

            CaptureFromFolder(userDesktop, "user", result);
            if (!string.Equals(userDesktop, commonDesktop, StringComparison.OrdinalIgnoreCase))
            {
                CaptureFromFolder(commonDesktop, "common", result);
            }

            return result;
        }

        private static void CaptureFromFolder(string folder, string source, List<ShortcutData> result)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;

            foreach (string file in ListShortcutFiles(folder))
            {
                ShortcutData item = new ShortcutData();
                item.Name = Path.GetFileNameWithoutExtension(file);
                item.FileName = Path.GetFileName(file);
                item.Source = source;
                item.ContentBase64 = Convert.ToBase64String(File.ReadAllBytes(file));
                result.Add(item);
            }
        }

        private static int EnsureFile(string path, byte[] content, bool notify)
        {
            bool existed = File.Exists(path);
            bool changed = !existed || !Bytes.Equal(File.ReadAllBytes(path), content);
            if (changed)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (existed)
                {
                    FileAttributes attrs = File.GetAttributes(path);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
                }
                File.WriteAllBytes(path, content);
                ShortcutCheck.CheckBytes(path, content);
                if (notify) DesktopListView.NotifyItem(path, !existed);
                Log.Write("SHORTCUT", (existed ? "refreshed: " : "restored: ") + path);
            }
            ShortcutCheck.Inspect("SHORTCUT", path);
            return changed ? 1 : 0;
        }

        private static int Restore(List<ShortcutData> shortcuts, ref int failures,
            string userDesktop, string commonDesktop, bool notify = true)
        {
            int restored = 0;

            foreach (ShortcutData item in shortcuts)
            {
                bool common = string.Equals(item.Source, "common", StringComparison.OrdinalIgnoreCase);
                string primary = Path.Combine(common ? commonDesktop : userDesktop, item.FileName);
                try
                {
                    byte[] content = Convert.FromBase64String(item.ContentBase64);
                    try { restored += EnsureFile(primary, content, notify); }
                    catch (UnauthorizedAccessException)
                    {
                        // Никогда не подменяем личный ярлык одноимённым общим.
                        string fallback = Path.Combine(userDesktop, item.FileName);
                        if (!common || File.Exists(primary) || File.Exists(fallback) ||
                            shortcuts.Any(s => s.FileName.Equals(item.FileName, StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(s.Source, "common", StringComparison.OrdinalIgnoreCase))) throw;
                        Log.Write("SHORTCUT", "WARN fallback to user desktop: " + fallback);
                        restored += EnsureFile(fallback, content, notify);
                    }
                }
                catch (Exception ex)
                {
                    failures++;
                    Log.Write("SHORTCUT", "ERROR restore " + primary + ": " + ex.Message);
                }
            }
            return restored;
        }

        private static int RemoveExtra(List<ShortcutData> shortcuts, bool includeUrl, ref int failures)
        {
            string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

            HashSet<string> allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ShortcutData item in shortcuts)
            {
                if (!string.IsNullOrWhiteSpace(item.FileName)) allowed.Add(item.FileName);
            }

            int removed = RemoveExtraFrom(userDesktop, allowed, includeUrl, ref failures);
            if (!string.Equals(userDesktop, commonDesktop, StringComparison.OrdinalIgnoreCase))
            {
                removed += RemoveExtraFrom(commonDesktop, allowed, includeUrl, ref failures);
            }

            return removed;
        }

        private static int RemoveExtraFrom(string folder, HashSet<string> allowed, bool includeUrl, ref int failures)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return 0;

            int removed = 0;
            foreach (string file in ListShortcutFiles(folder))
            {
                if (!includeUrl && IsUrlFile(file)) continue;
                if (allowed.Contains(Path.GetFileName(file))) continue;

                try
                {
                    File.Delete(file);
                    removed++;
                    Log.Write("SHORTCUT", "removed extra: " + file);
                }
                catch (Exception ex)
                {
                    failures++;
                    Log.Write("SHORTCUT", "WARN remove failed: " + file + " :: " + ex.Message);
                }
            }

            return removed;
        }

        private static List<IconPosition> CapturePositions(List<DesktopItem> items)
        {
            List<IconPosition> result = new List<IconPosition>();
            foreach (DesktopItem item in items)
            {
                IconPosition p = new IconPosition();
                p.Index = item.Index;
                p.Name = item.Name;
                p.X = item.X;
                p.Y = item.Y;
                result.Add(p);
            }
            return result;
        }

        private static bool ApplyPositions(List<IconPosition> positions)
        {
            if (positions.Count == 0)
            {
                Log.Write("SHORTCUT", "applied positions: 0 (empty profile)");
                return true;
            }

            IntPtr listView;
            List<DesktopItem> readyItems;
            bool stabilized;

            // 20 c: после перезапуска explorer на холодной PXE-загрузке стол
            // наполняется заметно медленнее, чем в уже прогретой сессии.
            if (!DesktopListView.TryGetStableItems(20000, out listView, out readyItems, out stabilized))
            {
                Log.Write("SHORTCUT", "WARN desktop icons list empty, explorer desktop not ready");
                return false;
            }

            int itemCount = readyItems.Count;
            if (stabilized && VerifyPositions(positions, readyItems, false))
            {
                Log.Write("SHORTCUT", "positions unchanged");
                Log.Write("SHORTCUT", "verify positions: matched=" + positions.Count + "/" + positions.Count);
                return true;
            }

            bool wasAutoArrange = DesktopListView.DisableAutoArrange(listView);
            if (wasAutoArrange) Thread.Sleep(120);

            int nameCandidates = positions.Count(p => !string.IsNullOrWhiteSpace(p.Name));
            bool hasUsableName = nameCandidates > 0;
            int distinctIndexes = positions.Select(p => p.Index).Distinct().Count();
            bool hasUsableIndex = distinctIndexes > (positions.Count / 2);

            Log.Write("SHORTCUT", "apply input: positions=" + positions.Count +
                                  " desktopItems=" + itemCount +
                                  " settled=" + stabilized +
                                  " names=" + nameCandidates +
                                  " distinctIndexes=" + distinctIndexes +
                                  " autoArrangeWasOn=" + wasAutoArrange);

            int moved = 0;
            int movedByName = 0;
            int movedByIndex = 0;
            int skipped = 0;

            // Два прохода: после первого Explorer может пересортировать элементы,
            // и индексы, добытые до перемещения, успевают устареть.
            for (int pass = 1; pass <= 2; pass++)
            {
                try
                {
                    List<DesktopItem> currentItems;
                    if (!DesktopListView.TryGetItems(2500, out listView, out currentItems))
                    {
                        Thread.Sleep(220);
                        continue;
                    }

                    itemCount = currentItems.Count;
                    if (VerifyPositions(positions, currentItems, false)) break;
                    Dictionary<string, Queue<int>> nameToIndexes = BuildNameIndex(currentItems);

                    int passMoved = 0;
                    int passByName = 0;
                    int passByIndex = 0;
                    int passSkipped = 0;

                    foreach (IconPosition pos in positions)
                    {
                        int idx = -1;
                        bool byName = false;

                        if (hasUsableName)
                        {
                            idx = TakeIndexByName(nameToIndexes, pos.Name);
                            byName = idx >= 0;
                        }

                        if (idx < 0 && hasUsableIndex && string.IsNullOrWhiteSpace(pos.Name)) idx = pos.Index;

                        if (idx < 0 || idx >= itemCount)
                        {
                            passSkipped++;
                            continue;
                        }

                        if (DesktopListView.SetPosition(listView, idx, pos.X, pos.Y))
                        {
                            passMoved++;
                            if (byName) passByName++; else passByIndex++;
                        }
                    }

                    moved = passMoved;
                    movedByName = passByName;
                    movedByIndex = passByIndex;
                    skipped = passSkipped;

                    Thread.Sleep(180);
                }
                catch (Exception ex)
                {
                    Log.Write("SHORTCUT", "WARN apply pass failed: " + ex.Message);
                }
            }

            Log.Write("SHORTCUT", "applied positions: " + moved +
                                  " byName=" + movedByName +
                                  " byIndexFallback=" + movedByIndex +
                                  " skipped=" + skipped);

            return Verify(positions);
        }

        private static bool Verify(List<IconPosition> expected)
        {
            IntPtr listView;
            List<DesktopItem> current;
            if (!DesktopListView.TryGetItems(3000, out listView, out current))
            {
                Log.Write("SHORTCUT", "verify positions: matched=0/0");
                return false;
            }

            return VerifyPositions(expected, current);
        }

        private static bool VerifyPositions(List<IconPosition> expected, List<DesktopItem> current, bool report = true)
        {
            // На общем и личном столах могут быть одноимённые ярлыки.
            // Порядок перечисления Explorer после перемещения может измениться.
            var byName = current.ToLookup(item => NormalizeName(item.Name), StringComparer.OrdinalIgnoreCase);
            var used = new HashSet<DesktopItem>();

            int checkedCount = 0;
            int matched = 0;
            const int tolerance = 4;

            foreach (IconPosition pos in expected)
            {
                checkedCount++;
                IEnumerable<DesktopItem> candidates = string.IsNullOrWhiteSpace(pos.Name)
                    ? current.Where(i => i.Index == pos.Index) : byName[NormalizeName(pos.Name)];
                DesktopItem item = candidates
                    .Where(candidate => !used.Contains(candidate))
                    .OrderBy(candidate => Math.Max(Math.Abs((long)candidate.X - pos.X),
                                                   Math.Abs((long)candidate.Y - pos.Y)))
                    .FirstOrDefault();
                if (item != null && Math.Abs((long)item.X - pos.X) <= tolerance &&
                    Math.Abs((long)item.Y - pos.Y) <= tolerance)
                {
                    used.Add(item);
                    matched++;
                    continue;
                }
                if (!report) return false;
                Log.Write("SHORTCUT", "position mismatch: " + pos.Name +
                    " expected=(" + pos.X + "," + pos.Y + ") actual=" +
                    (item == null ? "missing" : "(" + item.X + "," + item.Y + ")"));
            }

            if (!report) return true;
            Log.Write("SHORTCUT", "verify positions: matched=" + matched + "/" + checkedCount);
            foreach (DesktopItem extra in current.Where(i => !used.Contains(i)))
                Log.Write("SHORTCUT", "unmatched desktop item: " + extra.Name);

            if (matched < checkedCount)
            {
                Log.Write("SHORTCUT", "WARN не подтверждены позиции иконок: " + (checkedCount - matched));
            }
            return matched == checkedCount;
        }

        private static Dictionary<string, Queue<int>> BuildNameIndex(List<DesktopItem> items)
        {
            Dictionary<string, Queue<int>> map = new Dictionary<string, Queue<int>>(StringComparer.OrdinalIgnoreCase);

            foreach (DesktopItem item in items)
            {
                string key = NormalizeName(item.Name);
                if (string.IsNullOrWhiteSpace(key)) continue;

                Queue<int> indexes;
                if (!map.TryGetValue(key, out indexes))
                {
                    indexes = new Queue<int>();
                    map[key] = indexes;
                }

                indexes.Enqueue(item.Index);
            }

            return map;
        }

        private static int TakeIndexByName(Dictionary<string, Queue<int>> map, string name)
        {
            if (map == null || string.IsNullOrWhiteSpace(name)) return -1;

            Queue<int> indexes;
            if (!map.TryGetValue(NormalizeName(name), out indexes)) return -1;
            if (indexes.Count == 0) return -1;

            return indexes.Dequeue();
        }

        private static string NormalizeName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            return value.Trim().TrimEnd('.');
        }

        [DataContract]
        internal sealed class Snapshot
        {
            [DataMember(Name = "version")]
            public int Version { get; set; }

            [DataMember(Name = "resolution")]
            public string Resolution { get; set; }

            [DataMember(Name = "createdAt")]
            public DateTime CreatedAt { get; set; }

            [DataMember(Name = "shortcuts")]
            public List<ShortcutData> Shortcuts { get; set; }

            [DataMember(Name = "iconPositions")]
            public List<IconPosition> IconPositions { get; set; }
        }

        [DataContract]
        internal sealed class ShortcutData
        {
            [DataMember(Name = "name")]
            public string Name { get; set; }

            [DataMember(Name = "fileName")]
            public string FileName { get; set; }

            [DataMember(Name = "source")]
            public string Source { get; set; }

            [DataMember(Name = "contentBase64")]
            public string ContentBase64 { get; set; }
        }

        [DataContract]
        internal sealed class IconPosition
        {
            [DataMember(Name = "index")]
            public int Index { get; set; }

            [DataMember(Name = "name")]
            public string Name { get; set; }

            [DataMember(Name = "x")]
            public int X { get; set; }

            [DataMember(Name = "y")]
            public int Y { get; set; }
        }
    }
}
