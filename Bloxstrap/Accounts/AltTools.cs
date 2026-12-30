namespace Bloxstrap.Accounts
{
    /// <summary>PSYstrap: things done with several saved accounts at once.</summary>
    public static class AltTools
    {
        private const string LOG_IDENT = "AltTools";

        public record AccountTicket(SavedAccount Account, string? Ticket);

        /// <summary>Launch tickets for several accounts, asked for at the same time. Null ticket = Roblox refused it.</summary>
        public static async Task<List<AccountTicket>> GetTicketsAsync(IEnumerable<SavedAccount> accounts)
        {
            var tasks = accounts.Select(async account =>
            {
                try
                {
                    string? session = AccountStore.GetSession(account);
                    return new AccountTicket(account, session is null ? null : await RobloxAuth.GetLaunchTicketAsync(session));
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine(LOG_IDENT, $"No launch ticket for account {account.UserId}: {ex.Message}");
                    return new AccountTicket(account, null);
                }
            });

            return (await Task.WhenAll(tasks)).ToList();
        }

        /// <summary>
        /// Sends every saved account ticked "comes along" to the server this session is in. Accounts already there stay,
        /// ones in another server get their window closed and reopened here, the rest get a new window. Returns what happened,
        /// in words for the user.
        /// </summary>
        public static async Task<string> BringAsync(LiveSessions.Session target, Action<string>? progress = null)
        {
            if (target.PlaceId == 0 || String.IsNullOrEmpty(target.ServerId))
                return "Join a game first, then bring them to your server.";

            if (target.IsReserved)
                return "The game put you in a special server nobody can be sent to from outside. Go back to a normal server first.";

            var alts = AccountStore.Load().Where(a => a.BringAlong && a.UserId != target.UserId).ToList();

            if (alts.Count == 0)
                return "No alts to bring. Add them in the Instances window and tick \"Comes with Bring my alts\".";

            var sessions = LiveSessions.List();
            var here = alts.Where(a => sessions.Any(s => s.UserId == a.UserId && s.ServerId == target.ServerId)).ToList();
            var coming = alts.Except(here).ToList();

            if (coming.Count == 0)
                return here.Count == 1 ? $"{here[0].Username} is already here." : "They're all here already.";

            var leftOut = new List<SavedAccount>();

            // public servers have a player list we can look up; for private ones Roblox decides
            if (!target.IsPrivate)
            {
                progress?.Invoke("Checking how much space this server has...");

                if (await RobloxServers.FindServerAsync(target.PlaceId, target.ServerId) is RobloxServers.ServerInfo server)
                {
                    int free = Math.Max(0, server.MaxPlayers - server.Playing);
                    leftOut = coming.Skip(free).ToList();
                    coming = coming.Take(free).ToList();

                    if (coming.Count == 0)
                        return $"This server is full ({server.Playing}/{server.MaxPlayers}), so nobody fits.";
                }
            }

            progress?.Invoke($"Signing in {coming.Count} account{(coming.Count == 1 ? "" : "s")}...");

            var tickets = await GetTicketsAsync(coming);
            var ready = tickets.Where(t => t.Ticket is not null).ToList();
            var refused = tickets.Where(t => t.Ticket is null).Select(t => t.Account).ToList();

            if (ready.Count > 0)
            {
                Launching.EnsureMultiInstance();

                // only close windows of accounts we know can come back
                var moving = sessions.Where(s => ready.Any(t => t.Account.UserId == s.UserId)).ToList();

                if (moving.Count > 0)
                {
                    progress?.Invoke("Closing their old windows...");
                    await Task.WhenAll(moving.Select(s => Task.Run(() => ClientRejoin.CloseClient(s.ProcessId))));
                }

                App.Logger.WriteLine(LOG_IDENT, $"Bringing {ready.Count} accounts to place {target.PlaceId} ({moving.Count} moved, {leftOut.Count} don't fit)");

                await Launching.StartClientsAsync(ready.Select(t => RobloxAuth.BuildLaunchLink(t.Ticket!, target.PlaceId,
                    target.IsPrivate ? null : target.ServerId, target.IsPrivate ? target.AccessCode : null)).ToList());
            }

            var text = new List<string>();

            if (ready.Count > 0)
                text.Add($"Bringing {Names(ready.Select(t => t.Account))}.");
            if (leftOut.Count > 0)
                text.Add($"No space for {Names(leftOut)}.");
            if (refused.Count > 0)
                text.Add($"Couldn't sign in {Names(refused)}, remove and add {(refused.Count == 1 ? "it" : "them")} again.");

            return String.Join(" ", text);
        }

        private static string Names(IEnumerable<SavedAccount> accounts) => String.Join(", ", accounts.Select(a => a.Username));
    }
}
