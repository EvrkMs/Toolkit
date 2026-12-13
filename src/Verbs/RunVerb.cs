using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace Toolkit
{
    internal sealed class RunVerb
    {
        private readonly bool sandbox;
        private readonly Dictionary<string, Task<int>> jobs = new Dictionary<string, Task<int>>();

        private RunVerb(bool simulate) { sandbox = simulate; }

        // Зависимость задаёт порядок. Ошибка одного модуля не отменяет остальные.
        private void Add(string name, Func<int> action, params string[] after)
        {
            string[] dependencies = after.Where(jobs.ContainsKey).ToArray();
            if (sandbox)
            {
                Log.Write("SANDBOX", "PLAN " + name + " <- " +
                    (dependencies.Length == 0 ? "start" : string.Join(", ", dependencies)));
                // Планировщик отрабатывает с заглушками вместо системных операций.
                action = delegate { return 0; };
            }

            Task<int>[] prerequisites = dependencies.Select(key => jobs[key]).ToArray();
            jobs.Add(name, Task.WhenAll(prerequisites).ContinueWith(delegate(Task<int[]> completed)
            {
                Stopwatch timer = Stopwatch.StartNew();
                if (!sandbox) Log.Write(name, "START");
                int code;
                try { code = action(); }
                catch (Exception ex)
                {
                    Log.Write(name, "ERROR " + ex.Message);
                    code = 10;
                }
                if (!sandbox) Log.Write(name, "END code=" + code + " ms=" + timer.ElapsedMilliseconds);
                return code;
            }, TaskScheduler.Default));
        }

        public static int Run(ToolkitConfig cfg, string phase, bool sandbox)
        {
            RunVerb plan = new RunVerb(sandbox);
            if (phase != "user")
            {
                plan.Add(cfg.Guard.Enabled ? "GUARD" : "GUARD-REMOVE", () => GuardVerb.Ensure(cfg));
                if (cfg.Reg.Enabled) plan.Add("REG-BOOT", () => RegVerb.Run(cfg, true));
                if (cfg.Symlink.Enabled && phase == "boot" &&
                    (cfg.Symlink.IncludeProgramData != false || cfg.Symlink.IncludeProgramFiles == true))
                    plan.Add("LINK-SYSTEM", () => SymlinkVerb.Run(cfg, null, "boot"));
                if (cfg.Steam.Enabled)
                {
                    plan.Add("STEAM", () => SteamVerb.Run(cfg));
                    if (cfg.Steam.DownloadIcons)
                        plan.Add("STEAMICO", () => SteamVerb.DownloadIcons(cfg), "STEAM");
                }
            }

            if (phase != "boot")
            {
                if (cfg.Reg.Enabled) plan.Add("REG", () => RegVerb.Run(cfg), "REG-BOOT");
                if (cfg.Symlink.Enabled) plan.Add("LINK", () => SymlinkVerb.Run(cfg, null, phase));
                if (cfg.Audio.Enabled) plan.Add("AUDIO", () => AudioVerb.Run(cfg));
                bool checkOutputs = cfg.Audio.Enabled && cfg.Audio.UsbOnly == true;
                if (cfg.Resolutions.Enabled || cfg.Scaling.Enabled || cfg.Nvidia.Enabled || checkOutputs)
                    plan.Add("GPU", () => ResolutionsVerb.WaitForGpuDriverOnce(cfg) ? 0 : 10);
                if (checkOutputs)
                    plan.Add("AUDIO-OUTPUTS", AudioVerb.RefreshUsbOutputs, "GPU", "AUDIO");
                if (cfg.Nvidia.Enabled)
                    plan.Add("NVIDIA", () => NvidiaVerb.Run(cfg), "GPU");
                if (cfg.Resolutions.Enabled)
                    plan.Add("RES", () => ResolutionsVerb.Run(cfg), "GPU");
                if (cfg.Scaling.Enabled)
                    plan.Add("SCALE", () => ScalingVerb.Run(cfg), "GPU", "RES");
                if (cfg.Resolutions.Enabled)
                    plan.Add("HZ", () => ResolutionsVerb.EnsureMaxRefresh(cfg), "RES", "SCALE");

                if (cfg.Taskbar.Enabled)
                    plan.Add("TASKBAR", TaskbarVerb.Load, "REG", "LINK");
                plan.Add("EXPLORER", ExplorerRestart.Apply, "GUARD", "GUARD-REMOVE", "REG", "LINK", "TASKBAR");
                if (cfg.Shortcuts.Enabled)
                    plan.Add("SHORTCUT", () => ShortcutsVerb.Load(null), "EXPLORER", "SCALE", "HZ");
            }
            int result = Task.WhenAll(plan.jobs.Values).GetAwaiter().GetResult().Max();
            if (sandbox) Log.Write("MAIN", "SANDBOX simulated=" + plan.jobs.Count + " code=" + result);
            return result;
        }
    }
}
