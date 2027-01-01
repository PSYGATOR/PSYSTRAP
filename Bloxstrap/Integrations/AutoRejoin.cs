namespace Bloxstrap.Integrations
{
    /// <summary>
    /// PSYstrap: when Roblox drops you from a server (connection lost, server shut down...), opens it again in the same
    /// server. It reads Roblox's log to tell that apart from you leaving, closing Roblox, teleporting, or being kicked or
    /// banned (it never rejoins those). At most 3 rejoins every 10 minutes, so it can't loop.
    /// </summary>
    public sealed class AutoRejoin
    {
        private const string LOG_IDENT = "AutoRejoin";

        // disconnect reasons that mean "don't come back": you left (285), kicked (267), kicked for unexpected
        // client behaviour (268), same account joined elsewhere (264, 273), banned (600)
        private static readonly HashSet<int> NoRejoinReasons = new() { 264, 267, 268, 273, 285, 600 };

        private static readonly Regex[] ReasonPatterns =
        {
            new(@"Sending disconnect with reason: (\d+)"),
            new(@"Disconnection Notification\.? Reason: ?(\d+)", RegexOptions.IgnoreCase),
            new(@"\(ID = (\d+)\)"),
            new(@"Error Code: ?(\d+)", RegexOptions.IgnoreCase)
        };

        // Roblox mostly logs the reason as text ("Client has been disconnected with reason: ...")
        private static readonly Regex[] TextReasonPatterns =
        {
            new(@"disconnected with reason: ?(.+)$", RegexOptions.IgnoreCase),
            new(@"Lost connection with reason ?: ?(.+)$", RegexOptions.IgnoreCase)
        };

        private static readonly Regex NoRejoinText = new(@"another device|different device|kick|bann?ed|unexpected client|exploit|you left", RegexOptions.IgnoreCase);

        // the server is gone or full, or Roblox/the game was updated: rejoin, but into any server
        private static readonly Regex ServerGoneText = new(@"shut ?down|restart|server is full|no longer available|updat|out of date|newer version", RegexOptions.IgnoreCase);

        private static string HistoryFile => Path.Combine(Paths.Base, "Rejoins.txt");

        private readonly ActivityWatcher _activity;
        private readonly int _robloxPid;

        private DateTime _userLeftAt = DateTime.MinValue;
        private int? _lastReason;
        private string? _lastReasonText;
        private DateTime _lastReasonAt = DateTime.MinValue;

        public AutoRejoin(ActivityWatcher activity, int robloxPid)
        {
            _activity = activity;
            _robloxPid = robloxPid;

            activity.OnLogEntry += (_, line) => Inspect(line);
            activity.OnGameJoin += (_, _) => { _lastReason = null; _lastReasonText = null; };
            activity.OnGameLeave += (_, _) => _ = OnGameLeaveAsync();
            activity.OnAppClose += (_, _) => _userLeftAt = DateTime.Now;
            activity.OnJoinFailed += (_, failed) => _ = OnJoinFailedAsync(failed);
        }

        private void Inspect(string line)
        {
            if (line.Contains("leaveUGCGameInternal", StringComparison.Ordinal))
            {
                _userLeftAt = DateTime.Now;
                return;
            }

            foreach (var pattern in TextReasonPatterns)
            {
                var match = pattern.Match(line);

                if (!match.Success)
                    continue;

                string text = match.Groups[1].Value.Trim();

                if (text != _lastReasonText)
                    App.Logger.WriteLine(LOG_IDENT, $"Disconnect reason: {text.Substring(0, Math.Min(200, text.Length))}");

                _lastReasonText = text;
                _lastReasonAt = DateTime.Now;
                return;
            }

            foreach (var pattern in ReasonPatterns)
            {
                var match = pattern.Match(line);

                if (!match.Success || !int.TryParse(match.Groups[1].Value, out int reason))
                    continue;

                _lastReason = reason;
                _lastReasonAt = DateTime.Now;

                // keep the raw line - these formats aren't documented, so the log is how to tune this later
                App.Logger.WriteLine(LOG_IDENT, $"Disconnect reason {reason}: {line.Substring(0, Math.Min(200, line.Length))}");

                if (reason == 285)
                    _userLeftAt = DateTime.Now;

                return;
            }
        }

        private async Task OnGameLeaveAsync()
        {
            // the watcher has already cleared Data by now; the game we just left is the newest history entry
            var data = _activity.History.FirstOrDefault();

            if (data is null)
                return;

            long placeId = data.PlaceId;
            string serverId = data.JobId;
            string accessCode = data.AccessCode;
            bool isPrivate = data.ServerType == ServerType.Private;
            long userId = data.UserId;

            if (placeId == 0)
                return;

            // the game is moving you to another server (sub places, matches...): that isn't a lost connection, however long it takes
            if (data.LeftByTeleport && !await TeleportFailedAsync(data))
                return;

            // give Roblox a moment: closing the window, a teleport or leaving to the menu all show up in this time
            await Task.Delay(TimeSpan.FromSeconds(6));

            if ((DateTime.Now - _userLeftAt).TotalSeconds < 20)
            {
                App.Logger.WriteLine(LOG_IDENT, "You left the game yourself, not rejoining");
                return;
            }

            if (_lastReason is int reason && (DateTime.Now - _lastReasonAt).TotalSeconds < 30 && NoRejoinReasons.Contains(reason))
            {
                App.Logger.WriteLine(LOG_IDENT, $"Disconnect reason {reason} means kicked/left/banned, not rejoining");
                AfkLog.Add(AfkLog.Kind.Disconnected, data, $"code {reason}");
                return;
            }

            bool recentText = _lastReasonText is not null && (DateTime.Now - _lastReasonAt).TotalSeconds < 30;

            if (recentText && NoRejoinText.IsMatch(_lastReasonText!))
            {
                App.Logger.WriteLine(LOG_IDENT, $"Not rejoining: {_lastReasonText}");
                AfkLog.Add(AfkLog.Kind.Disconnected, data, _lastReasonText!);
                NotifyDisconnect(data, rejoining: false);
                return;
            }

            // that server is gone (shut down, restarted for a game or Roblox update...), so any server of the same game
            if (recentText && ServerGoneText.IsMatch(_lastReasonText!) && !isPrivate)
                serverId = "";

            if (_activity.InGame || _activity.Data.PlaceId != 0)
            {
                App.Logger.WriteLine(LOG_IDENT, "Already in or joining another server, not rejoining");
                return;
            }

            if (!RobloxRunning())
            {
                App.Logger.WriteLine(LOG_IDENT, "Roblox was closed, not rejoining");
                return;
            }

            AfkLog.Add(AfkLog.Kind.Disconnected, data, _lastReasonText ?? (_lastReason is int code ? $"code {code}" : ""));

            if (!App.Settings.Prop.Gameplay.AutoRejoin)
            {
                NotifyDisconnect(data, rejoining: false);
                return;
            }

            // no internet: wait for it instead of burning rejoin attempts that can't work
            if (App.Settings.Prop.Afk.WaitForInternet && !await InternetCheck.IsOnlineAsync())
            {
                var downSince = DateTime.Now;
                App.Logger.WriteLine(LOG_IDENT, "The internet is down, waiting for it before rejoining");
                AfkLog.Add(AfkLog.Kind.InternetDown, data);

                if (!await InternetCheck.WaitUntilOnlineAsync(TimeSpan.FromHours(3)) || !RobloxRunning() || _activity.InGame)
                    return;

                var downFor = DateTime.Now - downSince;
                App.Logger.WriteLine(LOG_IDENT, $"Internet is back after {downFor.TotalMinutes:0} min");
                AfkLog.Add(AfkLog.Kind.InternetBack, data, $"down {downFor.TotalMinutes:0} min");

                // give the router a moment to settle
                await Task.Delay(TimeSpan.FromSeconds(10));
            }

            if (!RecordAttempt())
            {
                if (App.Settings.Prop.Afk.RetryLater)
                {
                    App.Logger.WriteLine(LOG_IDENT, "Already rejoined 3 times in 10 minutes, trying once more in 5 minutes");
                    NotifyDisconnect(data, rejoining: false, note: " Already rejoined 3 times in 10 minutes, so it's trying once more in 5 minutes.");

                    await Task.Delay(TimeSpan.FromMinutes(5));

                    if (!RobloxRunning() || _activity.InGame)
                        return;
                }
                else
                {
                    App.Logger.WriteLine(LOG_IDENT, "Already rejoined 3 times in 10 minutes, giving up");
                    NotifyDisconnect(data, rejoining: false, note: " Already rejoined 3 times in 10 minutes, so it stopped trying.");
                    return;
                }
            }

            NotifyDisconnect(data, rejoining: true);

            string why = _lastReasonText ?? _lastReason?.ToString() ?? "unknown";
            App.Logger.WriteLine(LOG_IDENT, $"Lost the server ({why}), rejoining {placeId}/{(serverId.Length > 0 ? serverId : "any server")}");
            AfkLog.Add(AfkLog.Kind.Rejoined, data, serverId.Length > 0 ? "same server" : "another server");
            Accounts.ClientRejoin.RejoinServer(_robloxPid, placeId, serverId, accessCode, isPrivate, userId);
        }

        /// <summary>
        /// Waits for a teleport to get somewhere. True only if it clearly went wrong: Roblox gave a disconnect reason and
        /// nothing was joined after it, or it's been longer than the "stuck joining" limit (off = wait forever).
        /// </summary>
        private async Task<bool> TeleportFailedAsync(ActivityData left)
        {
            var leftAt = left.TimeLeft ?? DateTime.Now;
            int limit = App.Settings.Prop.Afk.StuckJoinMinutes;

            while (true)
            {
                await Task.Delay(1000);

                // a join that starts and then hangs is ClientCare's job
                if (_activity.InGame || _activity.Data.PlaceId != 0 || _activity.History.FirstOrDefault() != left)
                {
                    App.Logger.WriteLine(LOG_IDENT, "That was a teleport, not rejoining");
                    return false;
                }

                if (_activity.IsDisposed || _userLeftAt >= leftAt || !RobloxRunning())
                {
                    App.Logger.WriteLine(LOG_IDENT, "Left during a teleport, not rejoining");
                    return false;
                }

                if (_lastReasonAt >= leftAt.AddSeconds(-10) && DateTime.Now - _lastReasonAt > TimeSpan.FromSeconds(15))
                {
                    App.Logger.WriteLine(LOG_IDENT, "The teleport failed");
                    return true;
                }

                if (limit > 0 && DateTime.Now - leftAt > TimeSpan.FromMinutes(limit))
                {
                    App.Logger.WriteLine(LOG_IDENT, $"The teleport has been stuck for {limit} minutes");
                    return true;
                }
            }
        }

        /// <summary>
        /// A rejoin into a specific server didn't work (full, ended...). If that join was one of PSYstrap's rejoins, go
        /// to the emptiest server of the same game instead.
        /// </summary>
        private async Task OnJoinFailedAsync(ActivityData failed)
        {
            if (!App.Settings.Prop.Gameplay.AutoRejoin || !App.Settings.Prop.Afk.FallbackServer || failed.PlaceId == 0)
                return;

            var pending = Accounts.ClientRejoin.TakePendingRejoin(failed.PlaceId, failed.JobId);

            if (pending is null)
                return;

            App.Logger.WriteLine(LOG_IDENT, $"Couldn't get back into server {failed.JobId}, looking for another one");

            var server = await RobloxServers.FindSmallestAsync(failed.PlaceId, failed.JobId);

            if (!RobloxRunning() || _activity.InGame)
                return;

            AfkLog.Add(AfkLog.Kind.Rejoined, failed, server is null ? "old server gone, any server" : "old server gone, emptiest server");
            Accounts.ClientRejoin.RejoinServer(_robloxPid, failed.PlaceId, server?.Id ?? "", "", false, pending.UserId);
        }

        private bool RobloxRunning() => Utilities.GetProcessesSafe().Any(process => process.Id == _robloxPid);

        private void NotifyDisconnect(ActivityData data, bool rejoining, string note = "")
        {
            var hook = App.Settings.Prop.Gameplay.Webhook;
            string why = _lastReasonText ?? (_lastReason is int code ? $"code {code}" : "no reason given");
            string game = data.UniverseDetails?.Data.Name ?? $"place {data.PlaceId}";
            string who = Webhook.AccountSuffix(data.UserId);
            byte[]? picture = App.Settings.Prop.Afk.AlertScreenshots ? RobloxWindows.Capture(_robloxPid) : null;

            if (rejoining && hook.OnRejoin)
                Webhook.Send($"Rejoining {game}", $"Got disconnected{who} ({why}). Rejoining.", Webhook.Gold, picture);
            else if (!rejoining && hook.OnDisconnect)
                Webhook.Send($"Disconnected from {game}", $"Disconnected{who}: {why}.{note}", Webhook.Red, picture);
        }
        /// <summary>Keeps a small history across watcher restarts (each rejoin starts a new watcher).</summary>
        internal static bool RecordAttempt()
        {
            try
            {
                var cutoff = DateTime.Now.AddMinutes(-10);
                var recent = File.Exists(HistoryFile)
                    ? File.ReadAllLines(HistoryFile)
                        .Select(line => DateTime.TryParse(line, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time) ? time : DateTime.MinValue)
                        .Where(time => time > cutoff)
                        .ToList()
                    : new List<DateTime>();

                if (recent.Count >= 3)
                    return false;

                recent.Add(DateTime.Now);
                File.WriteAllLines(HistoryFile, recent.Select(time => time.ToString("o", CultureInfo.InvariantCulture)));
                return true;
            }
            catch
            {
                return true;
            }
        }
    }
}
