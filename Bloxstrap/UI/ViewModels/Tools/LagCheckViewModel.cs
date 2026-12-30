using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;

using CommunityToolkit.Mvvm.Input;

using Bloxstrap.Diagnostics;

namespace Bloxstrap.UI.ViewModels.Tools
{
    public class FindingRow : NotifyPropertyChangedViewModel
    {
        private readonly Finding _finding;

        public string Title => _finding.Title;
        public string Detail => _finding.Detail;
        public Visibility DetailVisibility => Detail == "" ? Visibility.Collapsed : Visibility.Visible;

        public string Colour => _finding.Level switch { FindingLevel.Problem => "#F0203F", FindingLevel.Hint => "#E9B632", _ => "#5FE04C" };
        public string Icon => _finding.Level switch { FindingLevel.Problem => "ErrorCircle24", FindingLevel.Hint => "Lightbulb24", _ => "CheckmarkCircle24" };

        public string FixText => _finding.FixText ?? "";
        public bool CanFix { get; private set; }
        public Visibility FixVisibility => CanFix ? Visibility.Visible : Visibility.Collapsed;

        public string Result { get; private set; } = "";
        public Visibility ResultVisibility => Result == "" ? Visibility.Collapsed : Visibility.Visible;

        public ICommand FixCommand { get; }

        public FindingRow(Finding finding)
        {
            _finding = finding;
            CanFix = finding.Fix is not null;
            FixCommand = new AsyncRelayCommand(FixAsync);
        }

        private async Task FixAsync()
        {
            string? result;

            try
            {
                result = await _finding.Fix!();
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("LagCheck::Fix", ex);
                result = $"That didn't work: {ex.Message}";
            }

            if (result is null)
                return; // changed their mind

            App.Logger.WriteLine("LagCheck::Fix", $"{_finding.FixText}: {result}");
            Result = result;
            CanFix = false;
            OnPropertyChanged(nameof(Result));
            OnPropertyChanged(nameof(ResultVisibility));
            OnPropertyChanged(nameof(FixVisibility));
        }
    }

    /// <summary>PSYstrap: the "Why am I lagging?" window.</summary>
    public class LagCheckViewModel : NotifyPropertyChangedViewModel
    {
        private readonly int _robloxPid;
        private readonly CancellationTokenSource _cancel = new();

        public ObservableCollection<FindingRow> Problems { get; } = new();
        public ObservableCollection<FindingRow> Fine { get; } = new();

        public string Verdict { get; private set; } = "Checking...";
        public string VerdictDetail { get; private set; } = "";
        public double Progress { get; private set; }
        public bool Running { get; private set; }

        public Visibility ProgressVisibility => Running ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ResultVisibility => Running ? Visibility.Collapsed : Visibility.Visible;
        public Visibility FineVisibility => !Running && Fine.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        public ICommand AgainCommand => new AsyncRelayCommand(RunAsync);

        public LagCheckViewModel(int robloxPid) => _robloxPid = robloxPid;

        public void Stop() => _cancel.Cancel();

        public async Task RunAsync()
        {
            if (Running)
                return;

            Running = true;
            Problems.Clear();
            Fine.Clear();
            Say("Checking...", "Keep playing, this takes about 10 seconds.", 0);

            try
            {
                var check = new LagCheck(_robloxPid);
                check.FocusRoblox();

                var findings = await Task.Run(() => check.RunAsync((done, text) =>
                    Application.Current.Dispatcher.BeginInvoke(() => Say("Checking...", $"{text} Keep playing, this takes about 10 seconds.", done * 100)), _cancel.Token));

                foreach (var finding in findings)
                    (finding.Level == FindingLevel.Good ? Fine : Problems).Add(new FindingRow(finding));

                var worst = findings.FirstOrDefault(f => f.Level == FindingLevel.Problem);

                Running = false;

                if (worst is not null)
                {
                    int count = findings.Count(f => f.Level == FindingLevel.Problem);
                    Say(count == 1 ? "Found it" : $"Found {count} things", count == 1 ? $"This is most likely it: {worst.Title}." : $"Start with the first one: {worst.Title}.", 100);
                }
                else if (check.RobloxPid == 0)
                    Say("Your PC looks fine", "Roblox isn't open though, so the game itself wasn't checked.", 100);
                else
                    Say("Your PC looks fine", "If the game still feels laggy, it's most likely the game or its server. Try another server.", 100);
            }
            catch (OperationCanceledException)
            {
                Running = false;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("LagCheckViewModel::RunAsync", ex);
                Running = false;
                Say("That didn't work", ex.Message, 100);
            }
        }

        private void Say(string verdict, string detail, double progress)
        {
            Verdict = verdict;
            VerdictDetail = detail;
            Progress = progress;

            foreach (string name in new[] { nameof(Verdict), nameof(VerdictDetail), nameof(Progress), nameof(Running), nameof(ProgressVisibility), nameof(ResultVisibility), nameof(FineVisibility) })
                OnPropertyChanged(name);
        }
    }
}
