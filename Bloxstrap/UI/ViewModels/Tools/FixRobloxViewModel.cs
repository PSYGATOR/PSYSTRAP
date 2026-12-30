using System.Windows;
using System.Windows.Input;

using CommunityToolkit.Mvvm.Input;

using Bloxstrap.Accounts;
using Bloxstrap.Diagnostics;

namespace Bloxstrap.UI.ViewModels.Tools
{
    public class FixStep : NotifyPropertyChangedViewModel
    {
        public enum State { Waiting, Busy, Good, Bad }

        public string Title { get; }
        public string Detail { get; private set; }
        public string Icon { get; private set; } = "Circle24";
        public string Colour { get; private set; } = "#7D9E80";

        public FixStep(string title, string detail)
        {
            Title = title;
            Detail = detail;
        }

        public void Set(State state, string? detail = null)
        {
            Detail = detail ?? Detail;
            (Icon, Colour) = state switch
            {
                State.Busy => ("ArrowClockwise24", "#E9B632"),
                State.Good => ("CheckmarkCircle24", "#5FE04C"),
                State.Bad => ("ErrorCircle24", "#F0203F"),
                _ => ("Circle24", "#7D9E80")
            };

            OnPropertyChanged(nameof(Detail));
            OnPropertyChanged(nameof(Icon));
            OnPropertyChanged(nameof(Colour));
        }
    }

    /// <summary>PSYstrap: the "Fix Roblox" window. Checks if Roblox is down, closes it, clears its cache, reinstalls it.</summary>
    public class FixRobloxViewModel : NotifyPropertyChangedViewModel
    {
        private const string LOG_IDENT = "FixRoblox";

        private readonly FixStep _status = new("Is Roblox down?", "Checking...");
        private readonly FixStep _close = new("Close Roblox", "Every window, so nothing is in use.");
        private readonly FixStep _cache = new("Clear its cache", "Downloaded game files and old logs. Games download theirs again the first time you open them.");
        private readonly FixStep _install = new("Reinstall Roblox", "A fresh copy of the newest version.");

        public List<FixStep> Steps { get; }

        public string Headline { get; private set; } = "Fix Roblox";
        public string Text { get; private set; } = "For when Roblox won't open, crashes on start, or acts weird. Your mods, PSYstrap settings and Roblox settings stay, and you stay signed in.";

        public bool CanFix { get; private set; } = true;
        public bool Busy { get; private set; }
        public Visibility OpenVisibility { get; private set; } = Visibility.Collapsed;

        public ICommand FixCommand => new AsyncRelayCommand(FixAsync);
        public ICommand OpenCommand => new RelayCommand(() => Process.Start(Paths.Process, "-player"));

        public FixRobloxViewModel() => Steps = new() { _status, _close, _cache, _install };

        /// <summary>Roblox's own status page. Null = couldn't be read.</summary>
        public async Task CheckStatusAsync()
        {
            _status.Set(FixStep.State.Busy, "Checking...");

            try
            {
                // what status.roblox.com itself shows (this address only works without https)
                using var doc = JsonDocument.Parse(await App.HttpClient.GetStringAsync("http://hostedstatus.com/1.0/status/59db90dbcdeb2f04dadcf16d"));
                var result = doc.RootElement.GetProperty("result");
                var overall = result.GetProperty("status_overall");

                if (overall.GetProperty("status_code").GetInt32() == 100)
                {
                    _status.Set(FixStep.State.Good, "No, Roblox says everything is working.");
                    return;
                }

                string incident = result.TryGetProperty("incidents", out var incidents) && incidents.GetArrayLength() > 0 && incidents[0].TryGetProperty("name", out var name) ? $" ({name.GetString()})" : "";
                _status.Set(FixStep.State.Bad, $"Roblox is having problems right now: {overall.GetProperty("status").GetString()}{incident}. Wait for that first, a reinstall won't fix it.");
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                _status.Set(FixStep.State.Bad, "Couldn't reach Roblox's status page. Is your internet working?");
            }
        }

        private async Task FixAsync()
        {
            if (Busy)
                return;

            // Studio shares the cache folder, and closing it could lose someone's work
            if (Process.GetProcessesByName(App.RobloxStudioAppName).Length > 0)
            {
                Say("Close Studio first", "Roblox Studio is open and uses the same files. Save your work, close it, then press Fix it again.");
                return;
            }

            var clients = MultiInstance.GetRobloxProcesses();

            if (clients.Count > 0 && Frontend.ShowMessageBox(clients.Count == 1 ? "This closes your Roblox window. Go ahead?" : $"This closes all {clients.Count} Roblox windows. Go ahead?",
                MessageBoxImage.Question, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                return;

            Busy = true;
            CanFix = false;
            OpenVisibility = Visibility.Collapsed;
            _close.Set(FixStep.State.Waiting);
            _cache.Set(FixStep.State.Waiting);
            _install.Set(FixStep.State.Waiting);
            Say("Fixing...", "Leave this window open. It takes a minute or two, depending on your internet.");

            var step = _close;

            try
            {
                step.Set(FixStep.State.Busy);
                await Task.Run(() => Parallel.ForEach(clients, client => ClientRejoin.CloseClient(client.Id)));
                step.Set(FixStep.State.Good, clients.Count == 0 ? "It wasn't open." : clients.Count == 1 ? "Closed." : $"Closed {clients.Count} windows.");

                step = _cache;
                step.Set(FixStep.State.Busy);
                var cleared = await Task.Run(() => RobloxCache.Clear(Path.Combine(Paths.LocalAppData, "Roblox"), Path.Combine(Path.GetTempPath(), "Roblox"), DateTime.Now.AddDays(-3)));
                App.Logger.WriteLine(LOG_IDENT, $"Cache: {cleared}");
                step.Set(FixStep.State.Good, $"Cleared {cleared.Bytes / 1024.0 / 1024:0} MB." + (cleared.Skipped > 0 ? $" {cleared.Skipped} files were in use and stayed." : ""));

                step = _install;
                step.Set(FixStep.State.Busy, "Installing. The loading window shows how far it is.");
                var started = DateTime.Now;

                using (var installer = Process.Start(Paths.Process, "-player -force -nolaunch"))
                    await installer.WaitForExitAsync();

                App.PlayerState.Load(false);
                var exe = new FileInfo(new AppData.RobloxPlayerData().ExecutablePath);

                if (!exe.Exists || exe.CreationTime < started.AddSeconds(-2))
                    throw new InvalidOperationException("The install didn't finish. Check your internet and press Fix it again.");

                step.Set(FixStep.State.Good, "Fresh copy installed.");
                Say("Done", "Try Roblox now. If it still won't open, turn your mods off on the Mods page to see if one of them is the problem.");
                OpenVisibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                step.Set(FixStep.State.Bad, ex.Message);
                Say("That didn't work", "The step with the red mark says what went wrong.");
            }
            finally
            {
                Busy = false;
                CanFix = true;
                OnPropertyChanged(nameof(Busy));
                OnPropertyChanged(nameof(CanFix));
                OnPropertyChanged(nameof(OpenVisibility));
            }
        }

        private void Say(string headline, string text)
        {
            Headline = headline;
            Text = text;

            foreach (string name in new[] { nameof(Headline), nameof(Text), nameof(CanFix), nameof(Busy), nameof(OpenVisibility) })
                OnPropertyChanged(name);
        }
    }
}
