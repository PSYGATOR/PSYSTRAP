using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

using Microsoft.Win32;

using Bloxstrap.Accounts;
using Bloxstrap.Integrations;
using Bloxstrap.Models.Persistable;

namespace Bloxstrap.Diagnostics
{
    public enum FindingLevel { Good, Hint, Problem }

    /// <summary>One thing the lag check found, in plain words, with a fix if PSYstrap can do one.</summary>
    /// <param name="Weight">How likely this is the main cause; the heaviest problem goes on top.</param>
    /// <param name="Fix">Does the fix and says what happened. Null when it was cancelled.</param>
    public record Finding(FindingLevel Level, int Weight, string Title, string Detail, string? FixText = null, Func<Task<string?>>? Fix = null);

    /// <summary>
    /// PSYstrap "Why am I lagging?": watches the PC for a few seconds while Roblox runs, then says what's slowing it down.
    /// Only looks at Windows' own numbers and Roblox's frame times from outside. It changes nothing until you press a fix.
    /// </summary>
    public sealed class LagCheck
    {
        private const string LOG_IDENT = "LagCheck";
        private const int Seconds = 8;

        private const string CounterCpu = @"\Processor(_Total)\% Processor Time";
        private const string CounterCpuSpeed = @"\Processor Information(_Total)\% Processor Performance";
        private const string CounterDisk = @"\PhysicalDisk(_Total)\% Idle Time";
        private const string CounterGpu = @"\GPU Engine(*engtype_3D)\Utilization Percentage";

        // Windows itself; closing these would break things, so they're never blamed or offered
        private static readonly HashSet<string> SystemApps = new(StringComparer.OrdinalIgnoreCase)
        {
            "Idle", "System", "Registry", "Memory Compression", "svchost", "csrss", "wininit", "winlogon", "services", "lsass", "smss", "dwm",
            "explorer", "sihost", "fontdrvhost", "ctfmon", "taskhostw", "RuntimeBroker", "conhost", "dllhost", "WmiPrvSE", "spoolsv", "audiodg",
            "SearchHost", "SearchIndexer", "StartMenuExperienceHost", "ShellExperienceHost", "ShellHost", "TextInputHost", "ApplicationFrameHost",
            "SecurityHealthService", "MsMpEng", "NisSrv", "LsaIso", "vmmem", "vmmemWSL", "WUDFHost", "SystemSettings", "Taskmgr"
        };

        private class AppUse
        {
            public string Name = "";
            public string Label = "";
            public double Cpu;
            public long Memory;
            public double Gpu;
            public bool HasWindow;
        }

        /// <summary>The Roblox window that was looked at; 0 when none is open.</summary>
        public int RobloxPid { get; }

        public double Fps { get; private set; }

        public LagCheck(int robloxPid)
        {
            var clients = MultiInstance.GetRobloxProcesses();

            if (clients.All(client => client.Id != robloxPid))
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out uint front);
                robloxPid = clients.FirstOrDefault(client => client.Id == front)?.Id ?? clients.FirstOrDefault(client => client.MainWindowHandle != IntPtr.Zero)?.Id ?? 0;
            }

            RobloxPid = robloxPid;
        }

        /// <param name="progress">0 to 1, and what it's doing.</param>
        public async Task<List<Finding>> RunAsync(Action<double, string> progress, CancellationToken token)
        {
            var findings = new List<Finding>();
            using var counters = new PerfCounters(CounterCpu, CounterCpuSpeed, CounterDisk, CounterGpu);

            var session = LiveSessions.List().FirstOrDefault(s => s.ProcessId == RobloxPid);
            var serverTask = CheckServerAsync(session);
            var networkTask = MeasureNetworkAsync(token);

            FrameRateMonitor? frames = null;

            if (RobloxPid != 0)
            {
                frames = new FrameRateMonitor(RobloxPid, "PSYstrap-LagCheck-");

                if (!frames.Start())
                {
                    frames.Dispose();
                    frames = null;
                }
            }

            var fps = new List<double>();
            var gaps = new List<double>();
            var cpu = new List<double>();
            var speed = new List<double>();
            var disk = new List<double>();
            var gpuTotal = new List<double>();
            var gpuByProcess = new Dictionary<int, double>();
            var gpuOfRoblox = new Dictionary<string, double>();
            var before = ReadCpuTimes();
            var clock = Stopwatch.StartNew();

            try
            {
                for (int i = 0; i < Seconds; i++)
                {
                    progress((double)i / Seconds, RobloxPid != 0 ? "Watching Roblox run..." : "Watching your PC...");
                    await Task.Delay(1000, token);
                    counters.Sample();

                    if (counters.ReadOne(CounterCpu) is double c) cpu.Add(c);
                    if (counters.ReadOne(CounterCpuSpeed) is double s) speed.Add(s);
                    if (counters.ReadOne(CounterDisk) is double d) disk.Add(100 - Math.Clamp(d, 0, 100));

                    double total = 0;

                    foreach (var (instance, value) in counters.Read(CounterGpu))
                    {
                        total += value;
                        var match = Regex.Match(instance, @"pid_(\d+)_(luid_0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+)");

                        if (!match.Success)
                            continue;

                        int pid = int.Parse(match.Groups[1].Value);
                        gpuByProcess[pid] = gpuByProcess.GetValueOrDefault(pid) + value / Seconds;

                        if (pid == RobloxPid)
                            gpuOfRoblox[match.Groups[2].Value] = gpuOfRoblox.GetValueOrDefault(match.Groups[2].Value) + value;
                    }

                    gpuTotal.Add(Math.Min(100, total));

                    // the counter gets its frames about a second late
                    if (frames is not null && i >= 2)
                    {
                        fps.Add(frames.GetFrameRate());
                        gaps.Add(frames.GetWorstGap());
                    }
                }
            }
            finally
            {
                frames?.Dispose();
            }

            progress(1, "Working out what it means...");

            double elapsed = clock.Elapsed.TotalSeconds;
            var apps = GroupApps(before, ReadCpuTimes(), elapsed, gpuByProcess);
            var clients = MultiInstance.GetRobloxProcesses();
            double cpuAverage = Average(cpu);
            double gpuAverage = Average(gpuTotal);
            Fps = Average(fps);

            App.Logger.WriteLine(LOG_IDENT, $"PID {RobloxPid}: fps {Fps:0.0} (worst gap {(gaps.Count > 0 ? gaps.Max() : 0):0} ms), CPU {cpuAverage:0}%, CPU speed {Average(speed):0}%, GPU {gpuAverage:0}%, disk {Average(disk):0}%, {clients.Count} clients");

            findings.AddRange(CheckCpu(cpuAverage, Average(speed), apps, clients.Count));
            findings.AddRange(CheckGpu(gpuAverage, apps, gpuOfRoblox));
            findings.AddRange(CheckMemory(apps));
            findings.AddRange(CheckDisk(Average(disk)));
            findings.AddRange(CheckPower());
            findings.AddRange(CheckRoblox(fps, gaps, cpuAverage, gpuAverage, clients.Count));
            findings.AddRange(await networkTask);

            if (await serverTask is Finding server)
                findings.Add(server);

            foreach (var finding in findings)
                App.Logger.WriteLine(LOG_IDENT, $"{finding.Level} ({finding.Weight}): {finding.Title}");

            return findings.OrderByDescending(f => f.Level).ThenByDescending(f => f.Weight).ToList();
        }

        private static double Average(List<double> values) => values.Count > 0 ? values.Average() : 0;

        private static string Gb(long bytes) => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB";

        #region CPU, GPU and apps
        private static Dictionary<int, TimeSpan> ReadCpuTimes()
        {
            var times = new Dictionary<int, TimeSpan>();

            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    if (MultiInstance.GetCpuTime(process.Id) is TimeSpan time)
                        times[process.Id] = time;
                }
            }

            return times;
        }

        private static List<AppUse> GroupApps(Dictionary<int, TimeSpan> before, Dictionary<int, TimeSpan> after, double seconds, Dictionary<int, double> gpu)
        {
            var apps = new Dictionary<string, AppUse>(StringComparer.OrdinalIgnoreCase);

            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        if (!apps.TryGetValue(process.ProcessName, out var app))
                            apps[process.ProcessName] = app = new AppUse { Name = process.ProcessName, Label = Label(process) };

                        app.Memory += process.WorkingSet64;
                        app.HasWindow |= process.MainWindowHandle != IntPtr.Zero;
                        app.Gpu += gpu.GetValueOrDefault(process.Id);

                        if (after.TryGetValue(process.Id, out var end))
                            app.Cpu += (end - before.GetValueOrDefault(process.Id, end)).TotalSeconds / seconds / Environment.ProcessorCount * 100;
                    }
                    catch { } // closed in the meantime
                }
            }

            return apps.Values.ToList();
        }

        /// <summary>"Google Chrome" instead of "chrome", when the exe says so.</summary>
        private static string Label(Process process)
        {
            try
            {
                if (MultiInstance.GetProcessPath(process.Id) is string path
                    && FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 and < 40 } description)
                    return description.Trim();
            }
            catch { }

            return process.ProcessName;
        }

        private static bool IsOther(AppUse app) =>
            !SystemApps.Contains(app.Name) && !app.Name.StartsWith("Roblox", StringComparison.OrdinalIgnoreCase) && app.Name != App.ProjectName;

        private static Finding CloseFinding(FindingLevel level, int weight, string title, string detail, AppUse app) =>
            app.HasWindow
                ? new Finding(level, weight, title, detail, $"Close {app.Label}", () => CloseAppAsync(app))
                : new Finding(level, weight, title, detail);

        private static Task<string?> CloseAppAsync(AppUse app)
        {
            var answer = Frontend.ShowMessageBox($"Close {app.Label}?\n\nSave anything you have open in it first.", System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxButton.YesNo);

            if (answer != System.Windows.MessageBoxResult.Yes)
                return Task.FromResult<string?>(null);

            return Task.Run<string?>(() =>
            {
                // only asks it to close, the way its X button does, so it can still save or say no
                foreach (var process in Process.GetProcessesByName(app.Name))
                {
                    using (process)
                    {
                        try { process.CloseMainWindow(); } catch { }
                    }
                }

                for (int i = 0; i < 16; i++)
                {
                    Thread.Sleep(500);
                    var left = Process.GetProcessesByName(app.Name);
                    bool windows = left.Any(process => process.MainWindowHandle != IntPtr.Zero);

                    foreach (var process in left)
                        process.Dispose();

                    if (left.Length == 0)
                        return $"Closed {app.Label}.";

                    if (!windows && i >= 6)
                        return $"Closed {app.Label}'s window, but it's still running in the background. Right click its icon by the clock to quit it.";
                }

                return $"{app.Label} didn't close. It might be asking you something.";
            });
        }

        private static IEnumerable<Finding> CheckCpu(double cpu, double speed, List<AppUse> apps, int clients)
        {
            var hog = apps.Where(IsOther).OrderByDescending(app => app.Cpu).FirstOrDefault();
            double roblox = apps.Where(app => app.Name == MultiInstance.RobloxProcessName).Sum(app => app.Cpu);
            bool full = cpu >= 85;

            if (hog is { Cpu: >= 15 })
                yield return CloseFinding(full || hog.Cpu >= 35 ? FindingLevel.Problem : FindingLevel.Hint, full ? 90 : 55, $"{hog.Label} is using {hog.Cpu:0}% of your CPU",
                    full ? "Your CPU is maxed out, and this is the biggest thing on it besides Roblox." : "That's a lot for something running next to a game.", hog);
            else if (full)
                yield return new Finding(FindingLevel.Problem, 85, "Your CPU is maxed out",
                    clients > 1 ? $"{clients} Roblox windows are using {roblox:0}% of it together. Closing one helps the most." : $"It's at {cpu:0}% and Roblox is using {roblox:0}%. The game is asking for a lot; potato mode takes some off.",
                    clients > 1 || App.Settings.Prop.PotatoMode ? null : "Turn on potato mode", clients > 1 || App.Settings.Prop.PotatoMode ? null : PotatoOnAsync);
            else
                yield return new Finding(FindingLevel.Good, 0, $"CPU has room ({cpu:0}% used)", "");

            // busy but running well under its normal speed: heat or a power limit
            if (cpu >= 40 && speed is > 0 and < 70)
                yield return new Finding(FindingLevel.Problem, 80, $"Your CPU is running at {speed:0}% of its normal speed",
                    "It slows itself down when it gets too hot or doesn't get enough power. Plug the charger in, make sure the vents aren't blocked and the fans aren't full of dust.");
        }

        private static IEnumerable<Finding> CheckGpu(double gpu, List<AppUse> apps, Dictionary<string, double> ofRoblox)
        {
            var hog = apps.Where(IsOther).OrderByDescending(app => app.Gpu).FirstOrDefault();

            if (hog is { Gpu: >= 20 })
                yield return CloseFinding(gpu >= 85 ? FindingLevel.Problem : FindingLevel.Hint, gpu >= 85 ? 88 : 45, $"{hog.Label} is using {hog.Gpu:0}% of your graphics card",
                    "Videos, streams and recordings share the graphics card with Roblox.", hog);
            else if (gpu >= 85 && App.Settings.Prop.Overlay.Shader != ShaderLook.None)
                yield return new Finding(FindingLevel.Problem, 84, "Your graphics card is maxed out, and a shader is on",
                    "Shaders use the same graphics card as Roblox. Retro and Old handheld are the lightest ones, Neon is the heaviest.", "Turn it off", () =>
                    {
                        SaveSettings(settings => settings.Overlay.Shader = ShaderLook.None);
                        return Task.FromResult<string?>("Turned off. It goes away in a second.");
                    });
            else if (gpu >= 85 && App.Settings.Prop.Overlay.MakeFrames)
                yield return new Finding(FindingLevel.Problem, 83, "Your graphics card is maxed out, and the frame generator is on",
                    "It uses the same graphics card as Roblox. When that's full, it takes real frames away to make fake ones.", "Turn it off", () =>
                    {
                        SaveSettings(settings => settings.Overlay.MakeFrames = false);
                        return Task.FromResult<string?>("Turned off. It goes away in a second.");
                    });
            else if (gpu >= 90)
                yield return new Finding(FindingLevel.Problem, 78, "Your graphics card is maxed out",
                    App.Settings.Prop.PotatoMode ? "Potato mode is already on, so this game is just heavy. A smaller Roblox window helps too." : "Lower the graphics level in Roblox's settings (Esc), or let potato mode turn everything down.",
                    App.Settings.Prop.PotatoMode ? null : "Turn on potato mode", App.Settings.Prop.PotatoMode ? null : PotatoOnAsync);
            else
                yield return new Finding(FindingLevel.Good, 0, $"Graphics card has room ({gpu:0}% used)", "");

            // two graphics cards, and Roblox is on the slow one
            var gpus = GpuInfo.List();

            if (gpus.Count < 2 || ofRoblox.Count == 0)
                yield break;

            string usedLuid = ofRoblox.OrderByDescending(pair => pair.Value).First().Key;
            var used = gpus.FirstOrDefault(g => g.Luid.Equals(usedLuid, StringComparison.OrdinalIgnoreCase));
            var best = gpus.OrderByDescending(g => g.DedicatedMemory).First();

            if (used is not null && used != best && best.DedicatedMemory > 1_500_000_000 && best.DedicatedMemory > used.DedicatedMemory * 1.5)
                yield return new Finding(FindingLevel.Problem, 95, $"Roblox isn't using your good graphics card",
                    $"It's running on the {used.Name}, but this PC also has a {best.Name}.", "Use the good one", () => Task.FromResult<string?>(UseFastGpu(best.Name)));
        }

        private static string UseFastGpu(string name)
        {
            SaveSettings(settings => settings.Gameplay.PreferFastGpu = true);
            return GpuInfo.PreferFastGpu(new AppData.RobloxPlayerData().ExecutablePath, overwrite: true)
                ? $"Done. Roblox uses the {name} from the next time it opens."
                : "Windows wouldn't save that. You can set it in Settings > Display > Graphics.";
        }
        #endregion

        #region RAM and disk
        private static IEnumerable<Finding> CheckMemory(List<AppUse> apps)
        {
            var status = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };

            if (!GlobalMemoryStatusEx(ref status))
                yield break;

            long free = (long)status.AvailPhys;
            var hogs = apps.Where(IsOther).OrderByDescending(app => app.Memory).Take(3).ToList();
            string list = String.Join(", ", hogs.Select(app => $"{app.Label} {Gb(app.Memory)}"));

            if (status.MemoryLoad >= 88 || free < 1024L * 1024 * 1024)
                yield return CloseFinding(FindingLevel.Problem, status.MemoryLoad >= 94 ? 92 : 76, $"You're almost out of RAM ({status.MemoryLoad}% used)",
                    $"Windows starts using the disk instead, which makes everything freeze for a moment. Biggest besides Roblox: {list}.", hogs[0]);
            else
                yield return new Finding(FindingLevel.Good, 0, $"Enough RAM ({Gb(free)} free)", "");
        }

        private static IEnumerable<Finding> CheckDisk(double busy)
        {
            DriveInfo? drive = null;
            try { drive = new DriveInfo(Path.GetPathRoot(Paths.Base) ?? "C:"); } catch { }

            if (drive is not null && drive.AvailableFreeSpace < 5L * 1024 * 1024 * 1024)
                yield return new Finding(FindingLevel.Hint, 50, $"Only {Gb(drive.AvailableFreeSpace)} left on {drive.Name.TrimEnd('\\')}",
                    "Windows and Roblox both need some space to work with.", "Open Windows' cleanup", () => OpenSettings("ms-settings:storagesense"));

            if (busy >= 90)
                yield return new Finding(FindingLevel.Problem, 65, "Your disk can't keep up",
                    "It was busy the whole time. Something is installing, updating or scanning. Give it a few minutes, or look at the Disk column in Task Manager.");
            else
                yield return new Finding(FindingLevel.Good, 0, "Disk is keeping up", "");
        }
        #endregion

        #region Power and screen
        private static readonly Guid PowerSaverPlan = new("a1841308-3541-4fab-bc81-f71556f20b4a");
        private static readonly Guid BalancedPlan = new("381b4222-f694-41f0-9685-ff5bb260df2e");
        private static readonly Guid BetterBatteryMode = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
        private static readonly Guid BestPerformanceMode = new("ded574b5-45a0-4f42-8737-46345c09c238");

        private IEnumerable<Finding> CheckPower()
        {
            var problems = new List<Finding>();

            if (GetSystemPowerStatus(out var power))
            {
                if (power.BatterySaver == 1)
                    problems.Add(new Finding(FindingLevel.Problem, 89, "Battery saver is on", "It slows the whole PC down to make the battery last.", "Open battery settings", () => OpenSettings("ms-settings:batterysaver")));
                else if (power.PluggedIn == 0)
                    problems.Add(new Finding(FindingLevel.Problem, 70, "You're running on battery", "Laptops run games a lot slower when they're not plugged in. Plug the charger in."));
            }

            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr pointer) == 0)
            {
                var plan = Marshal.PtrToStructure<Guid>(pointer);
                LocalFree(pointer);

                if (plan == PowerSaverPlan)
                    problems.Add(new Finding(FindingLevel.Problem, 87, "Windows is on the Power saver plan", "Your CPU isn't allowed to run at full speed.", "Switch to Balanced",
                        () => Task.FromResult<string?>(PowerSetActiveScheme(IntPtr.Zero, BalancedPlan) == 0 ? "Switched to the Balanced plan." : "Windows wouldn't switch the plan.")));
            }

            try
            {
                if (PowerGetEffectiveOverlayScheme(out var mode) == 0 && mode == BetterBatteryMode)
                    problems.Add(new Finding(FindingLevel.Problem, 72, "Windows' power mode is set to save energy", "Your CPU holds back to save power.", "Set it to best performance",
                        () => Task.FromResult<string?>(PowerSetActiveOverlayScheme(BestPerformanceMode) == 0 ? "Set to best performance. You can change it back in Settings > System > Power." : "Windows wouldn't change it.")));
            }
            catch (EntryPointNotFoundException) { } // older Windows 10

            // screen running slower than it can
            IntPtr window = RobloxPid == 0 ? IntPtr.Zero : WindowOf(RobloxPid);
            var info = new MONITORINFOEX { Size = Marshal.SizeOf<MONITORINFOEX>() };

            if (GetMonitorInfoW(MonitorFromWindow(window, 1), ref info))
            {
                var now = NewDevMode();

                if (EnumDisplaySettingsW(info.Device, -1, ref now))
                {
                    uint best = now.Frequency;
                    var mode = NewDevMode();

                    for (int i = 0; EnumDisplaySettingsW(info.Device, i, ref mode); i++)
                        if (mode.Width == now.Width && mode.Height == now.Height)
                            best = Math.Max(best, mode.Frequency);

                    _screenHz = (int)now.Frequency;

                    if (best >= now.Frequency + 10)
                        problems.Add(new Finding(FindingLevel.Problem, 60, $"Your screen is at {now.Frequency} Hz but can do {best} Hz", "You don't see more frames than that, no matter how fast Roblox runs.", "Open screen settings",
                            () => OpenSettings("ms-settings:display-advanced")));
                }
            }

            // Xbox Game Bar's "record what happened"
            using (var dvr = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\GameDVR"))
            {
                if (dvr?.GetValue("HistoricalCaptureEnabled") is 1 && dvr.GetValue("AppCaptureEnabled") is not 0)
                    problems.Add(new Finding(FindingLevel.Hint, 58, "Windows is recording your game in the background", "Xbox Game Bar keeps the last bit of gameplay ready to save, and that costs frames.", "Turn that off", () =>
                    {
                        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\GameDVR");
                        key.SetValue("HistoricalCaptureEnabled", 0);
                        return Task.FromResult<string?>("Turned off. You can still record by hand with Win+Alt+R.");
                    }));
            }

            if (problems.Count == 0)
                problems.Add(new Finding(FindingLevel.Good, 0, "Power and screen settings are fine", ""));

            return problems;
        }

        private int _screenHz = 60;

        private static Task<string?> OpenSettings(string page)
        {
            Utilities.ShellExecute(page);
            return Task.FromResult<string?>("Opened it. Check again when you're done.");
        }
        #endregion

        #region Roblox
        private IEnumerable<Finding> CheckRoblox(List<double> fps, List<double> gaps, double cpu, double gpu, int clients)
        {
            var result = new List<Finding>();

            if (RobloxPid == 0)
            {
                result.Add(new Finding(FindingLevel.Hint, 0, "Roblox isn't open", "This only looked at your PC. Run it again while you're in the laggy game (Insert menu > Why am I lagging?) to check that too."));
                return result;
            }

            bool limiter = App.Settings.Prop.LiveFpsLimit.Mode != LiveFpsLimitMode.Off;

            if (limiter)
                result.Add(new Finding(FindingLevel.Problem, 98, $"The live FPS limit is on ({App.Settings.Prop.LiveFpsLimit.Limit} FPS)", "It holds Roblox back on purpose, and it makes the frames uneven.", "Turn it off", () =>
                {
                    SaveSettings(settings => settings.LiveFpsLimit.Mode = LiveFpsLimitMode.Off);
                    return Task.FromResult<string?>("Turned off. Roblox speeds up again in a second or two.");
                }));

            int cap = RobloxUserSettings.ReadFramerateCap() is int value and > 0 ? value : 60;
            double average = Average(fps);

            if (fps.Count > 0 && average > 0 && !limiter)
            {
                if (average >= cap * 0.93)
                {
                    if (cap < Math.Min(_screenHz, 240) - 5)
                        result.Add(new Finding(FindingLevel.Problem, 62, $"Roblox is capped at {cap} FPS", $"It's reaching that easily, and your screen can show {_screenHz}.", $"Raise the cap to {_screenHz}", () =>
                        {
                            SaveSettings(settings => { settings.FramerateCap = RobloxUserSettings.ChoiceFor(_screenHz); settings.CustomFramerateCap = _screenHz; });
                            return Task.FromResult<string?>("Done. Roblox reads it when it starts, so restart it from the Insert menu.");
                        }));
                    else
                        result.Add(new Finding(FindingLevel.Good, 0, $"Roblox is running at {average:0} FPS", ""));
                }
                else if (average >= Math.Min(_screenHz, 60) * 0.92)
                    result.Add(new Finding(FindingLevel.Good, 0, $"Roblox is running at {average:0} FPS", ""));
                else if (cpu < 85 && gpu < 90)
                    result.Add(new Finding(FindingLevel.Problem, 48, $"Roblox only gets {average:0} FPS", "Your PC still has power left, so it's most likely this game: Roblox does most of its work on one CPU core, and a busy game fills that up."
                        + (App.Settings.Prop.PotatoMode ? "" : " Potato mode gives it less to do."), App.Settings.Prop.PotatoMode ? null : "Turn on potato mode", App.Settings.Prop.PotatoMode ? null : PotatoOnAsync));
                else
                    result.Add(new Finding(FindingLevel.Hint, 20, $"Roblox is at {average:0} FPS", "The problem above is what's holding it back."));

                double worst = gaps.Count > 0 ? gaps.Max() : 0;

                if (worst >= 150 && average >= 25)
                    result.Add(new Finding(FindingLevel.Hint, 46, $"Roblox froze for {worst / 1000:0.0} seconds while I watched", "Single freezes usually come from the game loading things in, or from low RAM. They mostly go away once everything has loaded."));
            }
            else if (fps.Count == 0)
            {
                result.Add(new Finding(FindingLevel.Hint, 5, "Couldn't measure your FPS", "Windows only lets PSYstrap count frames as admin or in the Performance Log Users group. Everything else was still checked."));
            }

            // Roblox grows over long sessions
            try
            {
                using var process = Process.GetProcessById(RobloxPid);

                if (process.WorkingSet64 > 4L * 1024 * 1024 * 1024 && MultiInstance.GetStartTime(RobloxPid) is DateTime started && DateTime.Now - started > TimeSpan.FromHours(1))
                    result.Add(new Finding(FindingLevel.Problem, 64, $"Roblox itself is using {Gb(process.WorkingSet64)} of RAM", $"It's been open for {(int)(DateTime.Now - started).TotalHours}h and it slowly eats more. A restart puts you back in the same server.",
                        "Restart Roblox", () => Task.Run<string?>(() => { ClientRejoin.Rejoin(RobloxPid); return "Restarting, you'll be back in the same server in a moment."; })));
            }
            catch (ArgumentException) { }

            if (clients > 1 && !App.Settings.Prop.MultiInstanceOptions.EfficiencyModeBackground)
                result.Add(new Finding(FindingLevel.Problem, 66, $"{clients} Roblox windows are all running at full speed", "Efficiency mode slows down the ones you're not using, so the one you play gets the power.", "Turn on efficiency mode", () =>
                {
                    SaveSettings(settings => settings.MultiInstanceOptions.EfficiencyModeBackground = true);
                    return Task.FromResult<string?>("Turned on.");
                }));

            return result;
        }

        private static Task<string?> PotatoOnAsync()
        {
            SaveSettings(settings => settings.PotatoMode = true);
            return Task.FromResult<string?>("Potato mode is on. It kicks in the next time Roblox opens (there's a restart button in the Insert menu).");
        }

        private static async Task<Finding?> CheckServerAsync(LiveSessions.Session? session)
        {
            if (session is null || session.PlaceId == 0 || session.IsPrivate || session.IsReserved)
                return null;

            try
            {
                // Roblox reports how fast each public server is running; a healthy one does 60
                var server = (await RobloxServers.ListAsync(session.PlaceId, 5)).FirstOrDefault(s => s.Id == session.ServerId);

                if (server?.Fps is not double serverFps || serverFps <= 0)
                    return null;

                if (serverFps < 45)
                    return new Finding(FindingLevel.Problem, 82, "The game's server is lagging", $"It's running at {serverFps:0} instead of 60, so everyone in there feels it. Your PC can't fix that, but another server can. Use \"Hop to the smallest server\" in the Insert menu.");

                return new Finding(FindingLevel.Good, 0, "The game's server is running fine", "");
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                return null;
            }
        }
        #endregion

        #region Network
        private static async Task<List<Finding>> MeasureNetworkAsync(CancellationToken token)
        {
            var result = new List<Finding>();

            try
            {
                // the adapter that has the internet: up, with a gateway
                var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)));

                if (adapter is null)
                {
                    result.Add(new Finding(FindingLevel.Problem, 96, "No internet connection found", "Check your Wi-Fi or cable."));
                    return result;
                }

                var gateway = adapter.GetIPProperties().GatewayAddresses.First(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Address;
                bool wifi = adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                long bytesBefore = adapter.GetIPStatistics().BytesReceived + adapter.GetIPStatistics().BytesSent;
                var clock = Stopwatch.StartNew();

                // the router and a well known server, side by side: tells bad Wi-Fi apart from a bad internet line
                var routerTask = PingAsync(gateway, token);
                var internetTask = PingAsync(IPAddress.Parse("1.1.1.1"), token);
                var router = await routerTask;
                var internet = await internetTask;
                double megabits = (adapter.GetIPStatistics().BytesReceived + adapter.GetIPStatistics().BytesSent - bytesBefore) * 8 / 1_000_000.0 / clock.Elapsed.TotalSeconds;

                App.Logger.WriteLine(LOG_IDENT, $"Network ({(wifi ? "Wi-Fi" : "cable")}): router {router}, internet {internet}, {megabits:0.0} Mbit/s");

                // some routers don't answer pings at all; then only the internet side counts
                bool routerBad = router.Answered > 0 && (router.LostPercent >= 8 || router.Jitter >= 25 || router.Median >= 30);
                bool internetBad = internet.Answered > 0 && (internet.LostPercent >= 8 || internet.Jitter >= 40 || internet.Median >= 120);

                if (routerBad)
                    result.Add(new Finding(FindingLevel.Problem, 84, wifi ? "Your Wi-Fi is unstable" : "Your connection to the router is unstable",
                        Describe(router) + (wifi ? " Sit closer to the router, use its 5 GHz network, or plug in a cable." : " Try another cable or restart the router.")));
                else if (internetBad)
                    result.Add(new Finding(FindingLevel.Problem, 77, "Your internet is unstable", Describe(internet) + (router.Answered > 0 ? $" The way to your router is fine, so it's the line or someone else using it a lot." : " Check if someone's downloading, or restart the router.")));
                else if (internet.Answered == 0)
                    result.Add(new Finding(FindingLevel.Hint, 10, "Couldn't measure your ping", "Your network blocks the test, so this part wasn't checked."));
                else
                    result.Add(new Finding(FindingLevel.Good, 0, $"Internet is steady ({internet.Median:0} ms ping)", ""));

                if (megabits >= 40)
                    result.Add(new Finding(FindingLevel.Hint, 52, $"Something is using your internet ({megabits:0} Mbit/s)", "A download or update is running on this PC. Pause it while you play."));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }

            return result;
        }

        private static string Describe(PingResult ping) =>
            ping.LostPercent >= 8 ? $"{ping.LostPercent:0}% of the test messages got lost." : ping.Jitter >= 25 ? $"The ping jumps around by {ping.Jitter:0} ms." : $"The ping is {ping.Median:0} ms.";

        private record PingResult(int Answered, double LostPercent, double Median, double Jitter)
        {
            public override string ToString() => Answered == 0 ? "no answer" : $"{Median:0} ms, jitter {Jitter:0} ms, {LostPercent:0}% lost";
        }

        private static async Task<PingResult> PingAsync(IPAddress address, CancellationToken token)
        {
            const int count = 25;
            var pings = new List<Task<long?>>();

            for (int i = 0; i < count; i++)
            {
                pings.Add(Task.Run(async () =>
                {
                    try
                    {
                        using var ping = new Ping();
                        var reply = await ping.SendPingAsync(address, 1000);
                        return reply.Status == IPStatus.Success ? reply.RoundtripTime : (long?)null;
                    }
                    catch (PingException) { return null; }
                }));

                await Task.Delay(250, token);
            }

            var times = (await Task.WhenAll(pings)).Where(t => t is not null).Select(t => (double)t!.Value).OrderBy(t => t).ToList();

            if (times.Count == 0)
                return new PingResult(0, 100, 0, 0);

            // how far the slow ones are from the usual, ignoring the single worst
            double median = times[times.Count / 2];
            double slow = times[Math.Max(0, (int)(times.Count * 0.92) - 1)];
            return new PingResult(times.Count, (count - times.Count) * 100.0 / count, median, slow - median);
        }
        #endregion

        /// <summary>Reload first, so changes made in another window aren't overwritten.</summary>
        private static void SaveSettings(Action<Settings> change)
        {
            App.Settings.Load(false);
            change(App.Settings.Prop);
            App.Settings.Save();
        }

        /// <summary>Puts the Roblox window in front, so it's measured the way it's played.</summary>
        public void FocusRoblox()
        {
            IntPtr window = RobloxPid == 0 ? IntPtr.Zero : WindowOf(RobloxPid);

            if (window == IntPtr.Zero)
                return;

            if (IsIconic(window))
                ShowWindow(window, 9);

            SetForegroundWindow(window);
        }

        private static IntPtr WindowOf(int processId)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                return process.MainWindowHandle;
            }
            catch { return IntPtr.Zero; }
        }

        #region Native
        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint Length, MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte PluggedIn, BatteryFlag, BatteryPercent, BatterySaver;
            public uint BatteryLifeTime, BatteryFullLifeTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX
        {
            public int Size;
            public int MonitorLeft, MonitorTop, MonitorRight, MonitorBottom, WorkLeft, WorkTop, WorkRight, WorkBottom;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public ushort SpecVersion, DriverVersion, Size, DriverExtra;
            public uint Fields;
            public int PositionX, PositionY;
            public uint Orientation, FixedOutput;
            public short Color, Duplex, YResolution, TTOption, Collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
            public ushort LogPixels;
            public uint BitsPerPel, Width, Height, DisplayFlags, Frequency;
            public uint IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
        }

        private static DEVMODE NewDevMode() => new() { DeviceName = "", FormName = "", Size = (ushort)Marshal.SizeOf<DEVMODE>() };

        [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
        [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, [MarshalAs(UnmanagedType.LPStruct)] Guid scheme);
        [DllImport("powrprof.dll")] private static extern uint PowerGetEffectiveOverlayScheme(out Guid scheme);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveOverlayScheme(Guid scheme);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string device, int mode, ref DEVMODE result);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFOEX info);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        #endregion
    }
}
