using System.Windows.Forms;

using Bloxstrap.Models.Persistable;

namespace Bloxstrap.Integrations
{
    /// <summary>
    /// PSYstrap: tells you when a game on your list gets an update. Windows' Task Scheduler starts "-gameupdates" every
    /// 15 minutes; it asks Roblox once for all games, shows a popup if something changed and quits, so nothing stays
    /// running in between. Roblox only gives the time of the last update, not how big it was.
    /// </summary>
    public static class GameUpdates
    {
        private const string LOG_IDENT = "GameUpdates";

        public const int MaxGames = 50; // what Roblox answers in one request

        private static readonly TimeSpan QuietTime = TimeSpan.FromHours(3);

        private static GameUpdateSettings Settings => App.Settings.Prop.Gameplay.GameUpdates;

        public class Seen
        {
            public DateTime Updated { get; set; }

            public DateTime LastAlert { get; set; }
        }

        public record GameInfo(long UniverseId, string Name, DateTime Updated);

        private static string FilePath => Path.Combine(Paths.Base, "GameUpdates.json");

        /// <summary>Is there anything for the scheduled check to do?</summary>
        public static bool Wanted => Settings.Enabled && Settings.Games.Count > 0;

        /// <summary>Name and last update of each game (public, no sign-in). Empty if Roblox didn't answer.</summary>
        public static async Task<List<GameInfo>> GetInfoAsync(IEnumerable<long> universeIds)
        {
            var result = new List<GameInfo>();
            var ids = universeIds.Distinct().Take(MaxGames).ToList();

            if (ids.Count == 0)
                return result;

            try
            {
                using var games = JsonDocument.Parse(await App.HttpClient.GetStringAsync($"https://games.roblox.com/v1/games?universeIds={String.Join(",", ids)}"));

                foreach (var game in games.RootElement.GetProperty("data").EnumerateArray())
                    result.Add(new GameInfo(game.GetProperty("id").GetInt64(), game.GetProperty("name").GetString() ?? "", game.GetProperty("updated").GetDateTime().ToUniversalTime()));
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }

            return result;
        }

        /// <summary>
        /// Compares with last time and returns the games worth an alert: updated since, and none in the last 3 hours (games
        /// often push a few fixes right after an update). A game seen for the first time is only remembered.
        /// </summary>
        public static List<GameInfo> FindUpdated(Dictionary<long, Seen> seen, IEnumerable<GameInfo> games, DateTime now)
        {
            var updated = new List<GameInfo>();

            foreach (var game in games)
            {
                if (!seen.TryGetValue(game.UniverseId, out var last))
                {
                    seen[game.UniverseId] = new Seen { Updated = game.Updated };
                    continue;
                }

                if (game.Updated <= last.Updated)
                    continue;

                last.Updated = game.Updated;

                if (now - last.LastAlert < QuietTime)
                    continue;

                last.LastAlert = now;
                updated.Add(game);
            }

            return updated;
        }

        /// <summary>"-gameupdates". Has to be called on the UI thread, the popup needs it.</summary>
        public static async Task RunAsync()
        {
            if (!Wanted)
                return;

            var seen = Load();
            var games = await GetInfoAsync(Settings.Games.Select(g => g.UniverseId));

            if (games.Count == 0)
                return;

            var updated = FindUpdated(seen, games, DateTime.UtcNow);

            // games taken off the list start fresh if they're added again
            foreach (long old in seen.Keys.Where(id => Settings.Games.All(g => g.UniverseId != id)).ToList())
                seen.Remove(old);

            // saved before the alert, so a crash can't make it repeat every 15 minutes
            File.WriteAllText(FilePath, JsonSerializer.Serialize(seen, new JsonSerializerOptions { WriteIndented = true }));

            if (updated.Count == 0)
                return;

            string title = updated.Count == 1 ? $"{updated[0].Name} got an update" : $"{updated.Count} of your games got updates";
            string text = updated.Count == 1 ? $"{Ago(updated[0].Updated)}. Click to play." : String.Join(", ", updated.Select(g => g.Name));

            if (App.Settings.Prop.Gameplay.Webhook.OnGameUpdate && Webhook.IsValidUrl(App.Settings.Prop.Gameplay.Webhook.Url))
                await Webhook.SendAsync(App.Settings.Prop.Gameplay.Webhook.Url.Trim(), title, updated.Count == 1 ? $"{Ago(updated[0].Updated)}." : text);

            await ShowPopupAsync(title, text, updated.Count == 1 ? Settings.Games.First(g => g.UniverseId == updated[0].UniverseId).PlaceId : 0);
        }

        private static async Task ShowPopupAsync(string title, string text, long placeId)
        {
            using var icon = new NotifyIcon { Icon = Properties.Resources.IconBloxstrap, Text = App.ProjectName, Visible = true };
            var done = new TaskCompletionSource();

            icon.BalloonTipClicked += (_, _) =>
            {
                if (placeId != 0)
                    Process.Start(Paths.Process, $"-player \"roblox://experiences/start?placeId={placeId}\"");

                done.TrySetResult();
            };

            // Windows cuts these off at 63 and 255 characters by throwing
            icon.ShowBalloonTip(20000, title.Length > 60 ? title[..59] + "…" : title, text.Length > 250 ? text[..249] + "…" : text, ToolTipIcon.None);

            // the popup goes away with the icon, so stay around for a bit
            await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(30)));
        }

        public static string Ago(DateTime utc)
        {
            var ago = DateTime.UtcNow - utc;

            return ago.TotalMinutes < 2 ? "Updated just now"
                : ago.TotalMinutes < 90 ? $"Updated {ago.TotalMinutes:0} minutes ago"
                : ago.TotalHours < 36 ? $"Updated {ago.TotalHours:0} hours ago"
                : $"Updated {ago.TotalDays:0} days ago";
        }

        private static Dictionary<long, Seen> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<Dictionary<long, Seen>>(File.ReadAllText(FilePath)) ?? new();
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }

            return new();
        }
    }
}
