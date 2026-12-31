using System.Net.Http.Headers;

namespace Bloxstrap.Accounts
{
    /// <summary>
    /// PSYstrap: talks to roblox.com for saved accounts - who a session belongs to, and the one-time launch ticket the
    /// Roblox website itself uses when you press Play.
    ///
    /// Uses its own HttpClient without PSYstrap's request logging, so session cookies can never end up in a log file.
    /// </summary>
    public static class RobloxAuth
    {
        private const string CookieName = ".ROBLOSECURITY";

        private static readonly HttpClient Client = new(new HttpClientHandler { UseCookies = false, AutomaticDecompression = DecompressionMethods.All });

        public record AccountInfo(long Id, string Name, string DisplayName);

        private class AuthenticatedUser
        {
            [JsonPropertyName("id")] public long Id { get; set; }
            [JsonPropertyName("name")] public string Name { get; set; } = "";
            [JsonPropertyName("displayName")] public string DisplayName { get; set; } = "";
        }

        private static HttpRequestMessage NewRequest(HttpMethod method, string url, string session)
        {
            var request = new HttpRequestMessage(method, url);
            request.Headers.Add("Cookie", $"{CookieName}={session}");
            request.Headers.Referrer = new Uri("https://www.roblox.com/");
            request.Headers.UserAgent.ParseAdd($"{App.ProjectName}/{App.Version}");
            return request;
        }

        /// <summary>Who the session belongs to, or null if it's expired/invalid.</summary>
        public static async Task<AccountInfo?> GetAccountAsync(string session)
        {
            using var request = NewRequest(HttpMethod.Get, "https://users.roblox.com/v1/users/authenticated", session);
            using var response = await Client.SendAsync(request);

            if (!response.IsSuccessStatusCode)
                return null;

            var user = JsonSerializer.Deserialize<AuthenticatedUser>(await response.Content.ReadAsStringAsync());
            return user is null || user.Id == 0 ? null : new AccountInfo(user.Id, user.Name, user.DisplayName);
        }

        /// <summary>
        /// One-time ticket that starts a Roblox client signed in as this account (what roblox.com does for "Play").
        /// Roblox requires a CSRF token: the first POST is refused with one, the second uses it.
        /// </summary>
        public static async Task<string?> GetLaunchTicketAsync(string session)
        {
            const string url = "https://auth.roblox.com/v1/authentication-ticket/";
            string? csrf = null;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                using var request = NewRequest(HttpMethod.Post, url, session);
                request.Content = new StringContent("{}", Encoding.UTF8, "application/json");

                if (csrf is not null)
                    request.Headers.Add("x-csrf-token", csrf);

                using var response = await Client.SendAsync(request);

                if (response.Headers.TryGetValues("rbx-authentication-ticket", out var tickets))
                    return tickets.FirstOrDefault();

                if (response.Headers.TryGetValues("x-csrf-token", out var tokens))
                {
                    csrf = tokens.FirstOrDefault();
                    continue;
                }

                App.Logger.WriteLine("RobloxAuth::GetLaunchTicketAsync", $"Ticket request failed ({(int)response.StatusCode})");
                return null;
            }

            return null;
        }

        #region Friends (friend alerts)
        public record FriendPresence(long UserId, int Type, string Location, long PlaceId, long UniverseId, string? ServerId);

        /// <summary>GET with the session, as JSON. Null on any failure.</summary>
        private static async Task<JsonDocument?> GetJsonAsync(string url, string session)
        {
            using var request = NewRequest(HttpMethod.Get, url, session);
            using var response = await Client.SendAsync(request);

            return response.IsSuccessStatusCode ? JsonDocument.Parse(await response.Content.ReadAsStringAsync()) : null;
        }

        /// <summary>POST JSON with the session, doing the CSRF token dance. Null on any failure.</summary>
        private static async Task<JsonDocument?> PostJsonAsync(string url, string session, object body)
        {
            string json = JsonSerializer.Serialize(body);
            string? csrf = null;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                using var request = NewRequest(HttpMethod.Post, url, session);
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");

                if (csrf is not null)
                    request.Headers.Add("x-csrf-token", csrf);

                using var response = await Client.SendAsync(request);

                if (response.IsSuccessStatusCode)
                    return JsonDocument.Parse(await response.Content.ReadAsStringAsync());

                if (csrf is null && response.Headers.TryGetValues("x-csrf-token", out var tokens))
                {
                    csrf = tokens.FirstOrDefault();
                    continue;
                }

                App.Logger.WriteLine("RobloxAuth::PostJsonAsync", $"{new Uri(url).Host} answered {(int)response.StatusCode}");
                return null;
            }

            return null;
        }

        /// <summary>User IDs of everyone on the account's friends list. Null if it couldn't be read.</summary>
        public static async Task<List<long>?> GetFriendIdsAsync(string session, long userId)
        {
            using var doc = await GetJsonAsync($"https://friends.roblox.com/v1/users/{userId}/friends", session);

            if (doc is null || !doc.RootElement.TryGetProperty("data", out var data))
                return null;

            return data.EnumerateArray()
                .Select(friend => friend.TryGetProperty("id", out var id) ? id.GetInt64() : 0)
                .Where(id => id != 0)
                .ToList();
        }

        /// <summary>Presence of each user (type: 0 offline, 1 online, 2 in game, 3 studio). Asked 50 at a time.</summary>
        public static async Task<List<FriendPresence>?> GetPresenceAsync(string session, IReadOnlyList<long> userIds)
        {
            var result = new List<FriendPresence>();

            for (int start = 0; start < userIds.Count; start += 50)
            {
                var chunk = userIds.Skip(start).Take(50).ToArray();
                using var doc = await PostJsonAsync("https://presence.roblox.com/v1/presence/users", session, new { userIds = chunk });

                if (doc is null || !doc.RootElement.TryGetProperty("userPresences", out var presences))
                    return null;

                foreach (var p in presences.EnumerateArray())
                {
                    static long Long(JsonElement e, string name) =>
                        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;

                    static string? Str(JsonElement e, string name) =>
                        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

                    result.Add(new FriendPresence(Long(p, "userId"), (int)Long(p, "userPresenceType"), Str(p, "lastLocation") ?? "",
                        Long(p, "rootPlaceId") is long root and not 0 ? root : Long(p, "placeId"), Long(p, "universeId"), Str(p, "gameId")));
                }
            }

            return result;
        }

        /// <summary>Display names (or usernames) by user ID.</summary>
        public static async Task<Dictionary<long, string>> GetDisplayNamesAsync(string session, IReadOnlyList<long> userIds)
        {
            var names = new Dictionary<long, string>();

            for (int start = 0; start < userIds.Count; start += 100)
            {
                var chunk = userIds.Skip(start).Take(100).ToArray();
                using var doc = await PostJsonAsync("https://users.roblox.com/v1/users", session, new { userIds = chunk, excludeBannedUsers = false });

                if (doc is null || !doc.RootElement.TryGetProperty("data", out var data))
                    continue;

                foreach (var user in data.EnumerateArray())
                {
                    string name = user.TryGetProperty("displayName", out var d) && d.GetString() is { Length: > 0 } display ? display
                        : user.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";

                    if (user.TryGetProperty("id", out var id))
                        names[id.GetInt64()] = name;
                }
            }

            return names;
        }

        /// <summary>
        /// Turns a roblox.com/share?code=...&amp;type=Server link into the place and private server link code it points at.
        /// </summary>
        public static async Task<(long PlaceId, string LinkCode)?> ResolveShareLinkAsync(string session, string code)
        {
            using var doc = await PostJsonAsync("https://apis.roblox.com/sharelinks/v1/resolve-link", session, new { linkId = code, linkType = "Server" });

            if (doc is null || !doc.RootElement.TryGetProperty("privateServerInviteData", out var invite) || invite.ValueKind != JsonValueKind.Object)
                return null;

            long placeId = invite.TryGetProperty("placeId", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt64() : 0;
            string linkCode = invite.TryGetProperty("linkCode", out var l) ? l.GetString() ?? "" : "";

            return placeId == 0 || linkCode.Length == 0 ? null : (placeId, linkCode);
        }

        public record PrivateServer(long Id, string Name, long PlaceId, string Game, string Owner, bool Active);

        /// <summary>
        /// Private servers this account owns or was let into, from the same list roblox.com shows. Null if it couldn't be read.
        /// </summary>
        public static async Task<List<PrivateServer>?> GetPrivateServersAsync(string session)
        {
            var result = new List<PrivateServer>();
            bool answered = false;

            foreach (string tab in new[] { "MyPrivateServers", "OtherPrivateServers" })
            {
                string cursor = "";

                for (int page = 0; page < 5; page++)
                {
                    using var doc = await GetJsonAsync($"https://games.roblox.com/v1/private-servers/my-private-servers?privateServersTab={tab}&itemsPerPage=100&cursor={Uri.EscapeDataString(cursor)}", session);

                    if (doc is null || !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                        break;

                    answered = true;

                    foreach (var server in data.EnumerateArray())
                    {
                        long id = Number(server, "privateServerId");

                        if (id != 0 && result.All(s => s.Id != id))
                            result.Add(new PrivateServer(id, Text(server, "name"), Number(server, "placeId"), Text(server, "universeName"), Text(server, "ownerName"),
                                !server.TryGetProperty("active", out var active) || active.ValueKind != JsonValueKind.False));
                    }

                    cursor = Text(doc.RootElement, "nextPageCursor");

                    if (cursor == "")
                        break;
                }
            }

            return answered ? result : null;
        }

        /// <summary>The code that lets this account into a private server (what the website's Join button uses).</summary>
        public static async Task<string?> GetPrivateServerCodeAsync(string session, long placeId, long privateServerId)
        {
            string cursor = "";

            for (int page = 0; page < 5; page++)
            {
                using var doc = await GetJsonAsync($"https://games.roblox.com/v1/games/{placeId}/private-servers?limit=100&cursor={Uri.EscapeDataString(cursor)}", session);

                if (doc is null || !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                    return null;

                foreach (var server in data.EnumerateArray())
                    if (Number(server, "vipServerId") == privateServerId && Text(server, "accessCode") is { Length: > 0 } code)
                        return code;

                cursor = Text(doc.RootElement, "nextPageCursor");

                if (cursor == "")
                    break;
            }

            return null;
        }

        private static long Number(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0;

        private static string Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

        /// <summary>Any number will do. Ours start with 7707, to tell a link for a saved account from one the website made.</summary>
        private static long NewTrackerId() => 770_700_000_000 + Random.Shared.NextInt64(100_000_000);

        /// <summary>PSYstrap made this link, to sign in as one of the saved accounts.</summary>
        public static bool IsForSavedAccount(string link) => System.Text.RegularExpressions.Regex.IsMatch(link, @"\+browsertrackerid:7707\d{8}(\+|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>The roblox-player: link for joining whatever server a friend is in (the website's "Join" button).</summary>
        public static string BuildFollowLink(string ticket, long friendUserId)
        {
            long browserTrackerId = NewTrackerId();
            string placeLauncher = $"https://assetgame.roblox.com/game/PlaceLauncher.ashx?request=RequestFollowUser&browserTrackerId={browserTrackerId}&userId={friendUserId}&isPlayTogetherGame=false";
            long launchTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            return $"roblox-player:1+launchmode:play+gameinfo:{ticket}+launchtime:{launchTime}" +
                   $"+placelauncherurl:{Uri.EscapeDataString(placeLauncher)}+browsertrackerid:{browserTrackerId}" +
                   "+robloxLocale:en_us+gameLocale:en_us+channel:+LaunchExp:InApp";
        }
        #endregion

        /// <summary>
        /// The roblox-player: link a browser launch uses. serverId joins that exact server; accessCode a private server;
        /// neither joins any public server of the place.
        /// </summary>
        public static string BuildLaunchLink(string ticket, long placeId, string? serverId = null, string? accessCode = null, string? linkCode = null)
        {
            long browserTrackerId = NewTrackerId();

            string placeLauncher = !String.IsNullOrEmpty(linkCode)
                ? $"https://assetgame.roblox.com/game/PlaceLauncher.ashx?request=RequestPrivateGame&browserTrackerId={browserTrackerId}&placeId={placeId}&linkCode={linkCode}&isPlayTogetherGame=false"
                : !String.IsNullOrEmpty(accessCode)
                ? $"https://assetgame.roblox.com/game/PlaceLauncher.ashx?request=RequestPrivateGame&browserTrackerId={browserTrackerId}&placeId={placeId}&accessCode={accessCode}&isPlayTogetherGame=false"
                : !String.IsNullOrEmpty(serverId)
                    ? $"https://assetgame.roblox.com/game/PlaceLauncher.ashx?request=RequestGameJob&browserTrackerId={browserTrackerId}&placeId={placeId}&gameId={serverId}&isPlayTogetherGame=false"
                    : $"https://assetgame.roblox.com/game/PlaceLauncher.ashx?request=RequestGame&browserTrackerId={browserTrackerId}&placeId={placeId}&isPlayTogetherGame=false";

            long launchTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            return $"roblox-player:1+launchmode:play+gameinfo:{ticket}+launchtime:{launchTime}" +
                   $"+placelauncherurl:{Uri.EscapeDataString(placeLauncher)}+browsertrackerid:{browserTrackerId}" +
                   "+robloxLocale:en_us+gameLocale:en_us+channel:+LaunchExp:InApp";
        }
    }
}
