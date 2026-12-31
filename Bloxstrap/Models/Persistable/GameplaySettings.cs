namespace Bloxstrap.Models.Persistable
{
    /// <summary>One key/mouse button remapped to a key, only while Roblox is focused.</summary>
    public class KeyRemap
    {
        /// <summary>A key name (E, Space, F1...) or a mouse button (MouseLeft, MouseRight, MouseMiddle, Mouse4, Mouse5).</summary>
        public string From { get; set; } = "";

        /// <summary>Same names as From.</summary>
        public string To { get; set; } = "";
    }

    /// <summary>How the keyboard pretends to be an Xbox controller.</summary>
    public class ControllerSetup
    {
        public bool Enabled { get; set; } = false;

        /// <summary>Only the changed ones, PadInput name to key name. Empty = no key.</summary>
        public Dictionary<string, string> Keys { get; set; } = new();

        /// <summary>The mouse is the camera stick, and its buttons are the triggers.</summary>
        public bool Mouse { get; set; } = false;

        /// <summary>1 to 20. 10 turns as fast as the mouse normally does.</summary>
        public int MouseSpeed { get; set; } = 10;

        public void CopyFrom(ControllerSetup other) =>
            (Enabled, Keys, Mouse, MouseSpeed) = (other.Enabled, new Dictionary<string, string>(other.Keys), other.Mouse, other.MouseSpeed);
    }

    /// <summary>One game's own setup.</summary>
    public class GameControllerSetup : ControllerSetup
    {
        public string Name { get; set; } = "";

        /// <summary>The place you join it with, to know it from a launch link.</summary>
        public long PlaceId { get; set; }

        /// <summary>Off: the game uses the normal one, but this is kept.</summary>
        public bool Use { get; set; } = true;
    }

    /// <summary>The setup for every game, and the games that have their own (by universe ID).</summary>
    public class KeyboardControllerSettings : ControllerSetup
    {
        public Dictionary<long, GameControllerSetup> Games { get; set; } = new();

        /// <summary>The one a game uses.</summary>
        public ControllerSetup For(long universeId) => Games.TryGetValue(universeId, out var game) && game.Use ? game : this;

        public ControllerSetup ForPlace(long placeId) => placeId != 0 && Games.Values.FirstOrDefault(g => g.Use && g.PlaceId == placeId) is { } game ? game : this;
    }

    /// <summary>Settings applied when a specific game is launched. Null/0 = use the normal setting.</summary>
    public class GameProfile
    {
        public string Name { get; set; } = "";

        public int FramerateCap { get; set; } = 0;

        public bool? PotatoMode { get; set; } = null;

        /// <summary>Mod profile to switch to for this game; empty = leave mods as they are.</summary>
        public string ModProfile { get; set; } = "";
    }

    /// <summary>PSYstrap everyday-gameplay options, stored in Settings.json under "Gameplay".</summary>
    public class GameplaySettings
    {
        public bool AutoRejoin { get; set; } = true;

        public bool AntiAfk { get; set; } = false;

        public int AntiAfkMinutes { get; set; } = 15;

        public bool MuteBackgroundWindows { get; set; } = true;

        public List<KeyRemap> Remaps { get; set; } = new();

        public KeyboardControllerSettings KeyboardController { get; set; } = new();

        /// <summary>Per-game profiles, keyed by place ID.</summary>
        public Dictionary<long, GameProfile> GameProfiles { get; set; } = new();

        public bool FriendAlerts { get; set; } = false;

        /// <summary>Saved account whose friends are watched. 0 = first saved account.</summary>
        public long FriendAlertsUserId { get; set; } = 0;

        /// <summary>Your own Discord application ID. Empty = Bloxstrap's.</summary>
        public string DiscordAppId { get; set; } = "";

        public bool DiscordShowServerInfo { get; set; } = true;

        /// <summary>Games shown on Discord as just "Roblox" (universe IDs).</summary>
        public List<long> DiscordHiddenGames { get; set; } = new();

        /// <summary>With several windows, Discord shows the one you used last (instead of the first one opened).</summary>
        public bool DiscordFollowFocusedWindow { get; set; } = true;

        // ---- added in 2.14 ----

        /// <summary>Close RobloxCrashHandler.exe as soon as it starts (one less process per window).</summary>
        public bool DisableCrashHandler { get; set; } = true;

        /// <summary>Minimizing Roblox hides it from the taskbar; click the PSYstrap tray icon to get it back.</summary>
        public bool MinimizeToTray { get; set; } = false;

        /// <summary>Reopen Roblox in the same game if it crashes or freezes.</summary>
        public bool CrashWatchdog { get; set; } = true;

        /// <summary>Popup with time played etc. when you leave a game.</summary>
        public bool SessionRecap { get; set; } = true;

        /// <summary>The game's icon on the Roblox window and its taskbar button instead of the Roblox logo.</summary>
        public bool GameIconOnWindow { get; set; } = true;

        /// <summary>Offer to join when you copy a Roblox game or private server link.</summary>
        public bool ClipboardJoin { get; set; } = false;

        /// <summary>Move Roblox screenshots into a folder per game.</summary>
        public bool OrganiseScreenshots { get; set; } = false;

        /// <summary>Tell Windows to run Roblox on the faster graphics card (PCs with two). Set by the lag check.</summary>
        public bool PreferFastGpu { get; set; } = false;

        public GameUpdateSettings GameUpdates { get; set; } = new();

        public BoosterSettings Booster { get; set; } = new();

        public WebhookSettings Webhook { get; set; } = new();
    }

    /// <summary>A game to watch for updates.</summary>
    public class WatchedGame
    {
        public long UniverseId { get; set; }

        public long PlaceId { get; set; }

        public string Name { get; set; } = "";
    }

    /// <summary>Alerts when a game on the list gets an update.</summary>
    public class GameUpdateSettings
    {
        public bool Enabled { get; set; } = false;

        public List<WatchedGame> Games { get; set; } = new();
    }

    /// <summary>High performance power plan (and closing apps you pick) while Roblox runs.</summary>
    public class BoosterSettings
    {
        public bool Enabled { get; set; } = false;

        public bool HighPerformancePower { get; set; } = true;

        /// <summary>Process names (no .exe) to close while Roblox runs.</summary>
        public List<string> CloseApps { get; set; } = new();
    }

    /// <summary>Messages to a Discord webhook (shows up on your phone).</summary>
    public class WebhookSettings
    {
        public string Url { get; set; } = "";

        public bool OnDisconnect { get; set; } = true;

        public bool OnRejoin { get; set; } = true;

        public bool OnCrash { get; set; } = true;

        public bool OnSmartMacro { get; set; } = false;

        public bool OnFriendJoin { get; set; } = false;

        public bool OnGameUpdate { get; set; } = true;

        public bool OnSchedule { get; set; } = true;
    }

    public enum LiveFpsLimitMode
    {
        Off = 0,

        // 1 was RivaTuner in a test build; it couldn't limit Roblox, so it was removed and reads as off

        /// <summary>PSYstrap holds Roblox near the limit by capping how much CPU it gets.</summary>
        Experimental = 2
    }

    /// <summary>An FPS limit that changes while Roblox is running.</summary>
    public class LiveFpsLimitSettings
    {
        public LiveFpsLimitMode Mode { get; set; } = LiveFpsLimitMode.Off;

        public int Limit { get; set; } = 60;
    }

    /// <summary>A pinned game or private server, optionally opened as one of the saved accounts.</summary>
    public class FavouriteGame
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];

        public string Name { get; set; } = "";

        public long PlaceId { get; set; }

        /// <summary>Private server link code (from a ...?privateServerLinkCode= link), empty for a public game.</summary>
        public string PrivateServerLinkCode { get; set; } = "";

        /// <summary>Saved account to open it as; 0 = whoever is signed in to Roblox.</summary>
        public long AccountUserId { get; set; }

        /// <summary>Open this when PSYstrap starts with Windows.</summary>
        public bool OpenAtStartup { get; set; }
    }

    /// <summary>Open a favourite at a time of day, and optionally close it after a while.</summary>
    public class ScheduledLaunch
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];

        public string FavouriteId { get; set; } = "";

        /// <summary>"HH:mm", local time.</summary>
        public string Time { get; set; } = "08:00";

        /// <summary>Close it after this many minutes; 0 = leave it open.</summary>
        public int StopAfterMinutes { get; set; }

        public bool Enabled { get; set; } = true;
    }

    /// <summary>PSYstrap: keeping AFK windows alive and knowing what they're doing. Settings.json "Afk".</summary>
    public class AfkSettings
    {
        /// <summary>When the internet is down, wait for it instead of using up rejoin attempts.</summary>
        public bool WaitForInternet { get; set; } = true;

        /// <summary>If the old server can't be joined, go to the emptiest server of the same game.</summary>
        public bool FallbackServer { get; set; } = true;

        /// <summary>After 3 rejoins in 10 minutes, try once more 5 minutes later instead of giving up.</summary>
        public bool RetryLater { get; set; } = true;

        /// <summary>Rejoin a window stuck joining a game for this many minutes. 0 = off.</summary>
        public int StuckJoinMinutes { get; set; } = 3;

        /// <summary>Restart (and rejoin) a window using more RAM than this, in MB. 0 = off.</summary>
        public int RamLimitMB { get; set; } = 0;

        /// <summary>Stop the PC going to sleep while Roblox is open.</summary>
        public bool KeepAwake { get; set; } = false;

        /// <summary>Minimize every Roblox window after this many minutes of not touching the PC, and bring them back after. 0 = off.</summary>
        public int AwayMinimizeMinutes { get; set; } = 0;

        /// <summary>Attach a screenshot of the window to disconnect/rejoin/freeze phone alerts.</summary>
        public bool AlertScreenshots { get; set; } = true;

        /// <summary>Send a status message to the webhook this often, in minutes. 0 = off.</summary>
        public int StatusReportMinutes { get; set; } = 0;

        public RemoteSettings Remote { get; set; } = new();
    }

    /// <summary>The phone remote: a small page on your home network, behind a PIN.</summary>
    public class RemoteSettings
    {
        public bool Enabled { get; set; } = false;

        public int Port { get; set; } = 8787;

        /// <summary>Made up the first time the remote is turned on.</summary>
        public string Pin { get; set; } = "";
    }

    /// <summary>PSYstrap launching options, stored in Settings.json under "Launching".</summary>
    public class LaunchingSettings
    {
        public List<FavouriteGame> Favourites { get; set; } = new();

        public List<ScheduledLaunch> Schedule { get; set; } = new();

        public bool StartWithWindows { get; set; } = false;
    }
}
