using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

using Bloxstrap.UI.Elements.Overlay;
using Bloxstrap.UI.ViewModels.Overlay;

using Wpf.Ui.Common;

namespace Bloxstrap.Integrations
{
    /// <summary>
    /// PSYstrap in-game overlay. Lives in the watcher process alongside Roblox and draws separate windows on top of the
    /// Roblox window - nothing is injected into Roblox. Must be created and used on the WPF UI thread.
    ///
    /// Shows over windowed and borderless-fullscreen Roblox. Exclusive fullscreen (the Alt+Enter preset) draws
    /// over everything, so the overlay can't appear there.
    /// </summary>
    public sealed class OverlayController : IDisposable
    {
        private const string LOG_IDENT = "OverlayController";

        private readonly Process _roblox;
        private readonly DateTime _robloxStarted;
        private readonly FrameRateMonitor _frameRate;
        private readonly LiveFpsLimiter _liveLimit;
        private readonly InputHooks _hooks;
        private readonly KeyRemapper _remapper;
        private readonly Controller.KeyboardController _pad;
        private readonly Controller.RawMouse _rawMouse;
        private readonly OverlayWindow _hud;
        private readonly OverlayOptionsViewModel _options = new(saveImmediately: true);
        private readonly DispatcherTimer _timer;
        private readonly Stopwatch _sampleClock = Stopwatch.StartNew();

        private OverlayMenuWindow? _menu;
        private IntPtr _robloxWindow;
        private TimeSpan _lastSampleTime;
        private TimeSpan _nextMemorySample = TimeSpan.Zero;
        private DateTime _hintUntil = DateTime.MinValue;
        private bool _wasShowing;
        private bool _disposed;

        private const int VK_RECORD = 0x75; // F6
        private const int VK_PLAY = 0x76;   // F7
        private const int VK_SMART = 0x77;  // F8

        private readonly Macros.SmartMacroRunner _smartRunner;
        private readonly AntiAfk _antiAfk;

        /// <summary>Time played today in the current game (set by the watcher).</summary>
        public Func<TimeSpan?>? GetPlaytimeToday { get; init; }

        // server/playtime counters are looked up now and then, not every frame
        private string? _serverForInfo;
        private DateTime _nextServerLookup = DateTime.MinValue;
        private DateTime _nextPlaytimeLookup = DateTime.MinValue;
        private bool _serverLookupRunning;

        private readonly Macros.MacroRecorder _recorder;
        private readonly Macros.MacroPlayer _player;

        private readonly Func<ActivityData?> _getGame;
        private TimeSpan _nextFramerateLog = TimeSpan.FromSeconds(15);
        private bool _restarting;

        /// <param name="hearsControllers">Roblox was started so that it listens to controllers.</param>
        /// <param name="getGame">The game/server this client is in, or null when not in a game.</param>
        public OverlayController(int robloxProcessId, bool hearsControllers, Func<ActivityData?> getGame)
        {
            _getGame = getGame;

            _roblox = Process.GetProcessById(robloxProcessId);

            try { _robloxStarted = _roblox.StartTime; }
            catch { _robloxStarted = DateTime.Now; }

            _frameRate = new FrameRateMonitor(robloxProcessId);

            if (!_frameRate.Start())
                App.Logger.WriteLine(LOG_IDENT, $"FPS counter unavailable: {_frameRate.Error}");

            // live FPS limit (RivaTuner or the experimental CPU limit); the experimental one steers by the FPS counter
            _liveLimit = new LiveFpsLimiter(robloxProcessId, () => _frameRate.Running ? _frameRate.GetFrameRate() : null);

            _remapper = new KeyRemapper(IsRobloxFocusedThreadSafe);
            _pad = new Controller.KeyboardController(IsRobloxFocusedThreadSafe, () => Controller.KeyboardController.IsAnotherRobloxInFront(robloxProcessId), () => _antiAfk?.NoteActivity()) { NeedsRestart = !hearsControllers };
            _pad.FrameRate = () => _frameRate.Running ? _frameRate.GetFrameRate() : 0;
            _stretchMouse = new StretchMouse(() => IsRobloxFocusedThreadSafe() && !_pad.HasMouse, OnStretchedMove);
            _rawMouse = new Controller.RawMouse(_pad.AddMouse, () => _pad.HasMouse);
            _hooks = new InputHooks { ShouldCountClicks = IsRobloxFocused, Intercept = InterceptInput, KeepKey = KeepsKey };
            _hooks.KeyPressed += OnKeyPressed;
            _hooks.KeyReleased += OnKeyReleased;

            _hud = new OverlayWindow();
            _hud.ApplyVisibility(App.Settings.Prop.Overlay, _frameRate.Running);

            // macros: the player runs on its own thread, so it uses the thread-safe window helpers
            _recorder = new Macros.MacroRecorder(GetClientAreaThreadSafe, IsRobloxFocusedThreadSafe,
                key => key is VK_RECORD or VK_PLAY or VK_SMART || key == (int)App.Settings.Prop.Overlay.MenuKey);
            _player = new Macros.MacroPlayer(GetClientAreaThreadSafe, IsRobloxFocusedThreadSafe);
            _hooks.RawInput += _recorder.OnInput;

            // anti-AFK: any real input to this window resets its idle timer
            _antiAfk = new AntiAfk(GetRobloxWindow, () => _getGame() is not null);
            _hooks.RawInput += input =>
            {
                if (!input.Injected && IsRobloxFocusedThreadSafe())
                    _antiAfk.NoteActivity();

                if (input.Kind == Models.Macros.MacroStepKind.MouseMove)
                    _pad.NoteMouseMove();
            };

            // smart macros get their own player so they don't fight with F7 playback
            _smartRunner = new Macros.SmartMacroRunner(GetClientAreaThreadSafe, IsRobloxFocusedThreadSafe,
                new Macros.MacroPlayer(GetClientAreaThreadSafe, IsRobloxFocusedThreadSafe),
                () => Application.Current.Dispatcher.Invoke(() => RestartRoblox(_getGame())));

            _options.RejoinRequested += (_, _) => Rejoin();
            _options.InstancesRequested += (_, _) =>
            {
                CloseMenu(refocusRoblox: false);
                Process.Start(Paths.Process, "-instances");
            };
            _options.LeftMenu += (_, _) => CloseMenu(refocusRoblox: false);
            _options.DialogOpen += (_, open) => OnDialogOpen(open);
            _options.PropertyChanged += (_, e) => OnStatusChanged(e.PropertyName);
            _options.ApplyNowRequested += (_, _) => RestartRoblox(_getGame());
            _options.SmallestServerRequested += async (_, _) => await HopToSmallestServer();
            _options.DiscordHideRequested += (_, _) => ToggleDiscordHidden();
            _options.BringAltsRequested += async (_, _) => await BringAlts();
            _options.LagCheckRequested += (_, _) =>
            {
                CloseMenu(refocusRoblox: true); // measure it the way you play it: focused
                Process.Start(Paths.Process, $"-lagcheck {robloxProcessId}");
            };
            _options.ServerBrowserRequested += (_, _) =>
            {
                CloseMenu(refocusRoblox: false);
                Process.Start(Paths.Process, $"-servers {_getGame()?.PlaceId ?? 0}");
            };

            _options.Controller.Changed += (_, _) => Guard(() => UpdateController(IsRobloxFocused()));

            _options.Changed += (_, _) =>
            {
                Guard(UpdateShader); // right away, so you see it change while picking
                Guard(UpdateWindowSize);
                _hud.ApplyVisibility(App.Settings.Prop.Overlay, _frameRate.Running);
                _hintUntil = DateTime.Now.AddSeconds(5);
            };

            StartMacroWatcher();

            _holdTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(HoldMilliseconds) };
            _holdTimer.Tick += (_, _) => Guard(OnHeld);

            // made ahead of time: building it takes a moment, and the menu key arrives in a hook that must answer quickly
            _prepareTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(3) };
            _prepareTimer.Tick += (_, _) =>
            {
                _prepareTimer.Stop();
                Guard(() => GetMenu());
            };
            _prepareTimer.Start();

            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Normal, (_, _) => SafeTick(), Application.Current.Dispatcher);
            _timer.Start();

            App.Logger.WriteLine(LOG_IDENT, $"Started for PID {robloxProcessId} (fps={_frameRate.Running})");
        }

        #region Window tracking
        private IntPtr GetRobloxWindow()
        {
            if (_robloxWindow == IntPtr.Zero || !IsWindow(_robloxWindow))
            {
                try
                {
                    _roblox.Refresh();
                    _robloxWindow = _roblox.HasExited ? IntPtr.Zero : _roblox.MainWindowHandle;
                }
                catch
                {
                    _robloxWindow = IntPtr.Zero;
                }
            }

            return _robloxWindow;
        }

        private bool IsRobloxFocused()
        {
            IntPtr window = GetRobloxWindow();
            return window != IntPtr.Zero && GetForegroundWindow() == window;
        }

        private bool IsMenuFocused() => _menu is not null && _menu.IsVisible && GetForegroundWindow() == _menu.Handle;

        // Used from the macro player thread: only reads the cached window handle (refreshed by the UI thread's Tick).
        private bool IsRobloxFocusedThreadSafe()
        {
            IntPtr window = _robloxWindow;
            return window != IntPtr.Zero && GetForegroundWindow() == window;
        }

        private Macros.ScreenRect? GetClientAreaThreadSafe()
        {
            IntPtr window = _robloxWindow;

            if (window == IntPtr.Zero || IsIconic(window) || !GetClientRect(window, out var rect))
                return null;

            var topLeft = new POINT { X = 0, Y = 0 };
            ClientToScreen(window, ref topLeft);
            return new Macros.ScreenRect(topLeft.X, topLeft.Y, rect.Right, rect.Bottom);
        }

        /// <summary>Where you see the game: Roblox's client area, or the whole screen when it's stretched.</summary>
        private bool TryGetRobloxClientRect(out RECT rect, out double scale)
        {
            if (!TryGetGameRect(out rect, out scale))
                return false;

            if (Stretching(GetRobloxWindow()) is RECT screen)
                rect = screen;

            return true;
        }

        /// <summary>Roblox's client area in screen pixels, plus its DPI scale.</summary>
        private bool TryGetGameRect(out RECT rect, out double scale)
        {
            rect = default;
            scale = 1;

            IntPtr window = GetRobloxWindow();

            if (window == IntPtr.Zero || IsIconic(window) || !GetClientRect(window, out rect))
                return false;

            var topLeft = new POINT { X = rect.Left, Y = rect.Top };
            ClientToScreen(window, ref topLeft);

            rect = new RECT { Left = topLeft.X, Top = topLeft.Y, Right = topLeft.X + rect.Right, Bottom = topLeft.Y + rect.Bottom };
            scale = GetDpiForWindow(window) / 96.0;
            return rect.Right > rect.Left && rect.Bottom > rect.Top;
        }
        #endregion

        private int _tickErrors;

        /// <summary>
        /// The watcher process also runs Discord presence and app auto-close, so an overlay bug must never crash it:
        /// errors are logged, and the overlay switches itself off if they keep happening.
        /// </summary>
        private void SafeTick()
        {
            try
            {
                Tick();
                _tickErrors = 0;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);

                if (++_tickErrors >= 5)
                {
                    App.Logger.WriteLine(LOG_IDENT, "Too many errors, stopping the overlay");
                    _timer.Stop();
                    _hud.Hide();
                }
            }
        }

        private readonly WindowSizer _windowSizer = new();
        private readonly StretchMouse _stretchMouse;

        /// <summary>The screen Roblox is stretched over, or null when it isn't.</summary>
        private RECT? Stretching(IntPtr window)
        {
            var overlay = App.Settings.Prop.Overlay;

            if (!overlay.StretchWindow || _shaderFailed || window == IntPtr.Zero || _windowSizer.Status != "" || IsIconic(window))
                return null;

            var screen = System.Windows.Forms.Screen.FromHandle(window).Bounds;
            return new RECT { Left = screen.Left, Top = screen.Top, Right = screen.Right, Bottom = screen.Bottom };
        }

        private long _movedAt;

        /// <summary>For macros and anti-AFK. They don't need all of a mouse that reports a thousand times a second.</summary>
        private void OnStretchedMove(int x, int y)
        {
            if (Environment.TickCount64 - _movedAt < 15)
                return;

            _movedAt = Environment.TickCount64;
            Application.Current?.Dispatcher.BeginInvoke(() => Guard(() => _hooks.MouseMovedTo(x, y)));
        }

        private void UpdateWindowSize()
        {
            var overlay = App.Settings.Prop.Overlay;
            IntPtr window = GetRobloxWindow();

            _windowSizer.Update(window, overlay.StretchWindow ? WindowSizer.ForScreen(window, overlay.StretchSharpness, overlay.StretchView)
                : overlay.OwnWindowSize ? (overlay.WindowWidth, overlay.WindowHeight) : null, wholeOnScreen: overlay.StretchWindow);

            _options.WindowSizeStatus = overlay.StretchWindow && _shaderFailed ? "Can't stretch on this PC right now." : _windowSizer.Status;
            _stretchMouse.Update(IsRobloxFocused() && Stretching(window) is not null ? window : IntPtr.Zero);
        }

        #region Shaders
        private Shaders.ShaderOverlay? _shader;
        private IntPtr _shaderWindow;
        private bool _shaderFailed;
        private bool _macroIsLooking;
        private bool _playingHere = true;
        private IntPtr _lastForeground;

        /// <summary>
        /// Starts, changes or stops the shader to match the settings. With several Roblox windows open only the one being
        /// played gets it: the others would just be using up the graphics card.
        /// </summary>
        private void UpdateShader()
        {
            if (_disposed)
                return;

            var look = App.Settings.Prop.Overlay.Shader;
            IntPtr window = GetRobloxWindow();
            bool focused = IsRobloxFocused() || IsMenuFocused();
            IntPtr foreground = GetForegroundWindow();

            if (focused)
                _playingHere = true;
            else if (foreground != _lastForeground && IsRobloxWindow(foreground))
                _playingHere = false;

            _lastForeground = foreground;

            bool makeFrames = App.Settings.Prop.Overlay.MakeFrames;

            bool stretch = Stretching(window) is not null;

            if (look == ShaderLook.None && !makeFrames && !stretch)
                _shaderFailed = false; // turning it on again gives it another go

            if (look == ShaderLook.None && !makeFrames && !stretch || !_playingHere || _shaderFailed || window == IntPtr.Zero || !Shaders.ShaderOverlay.Supported)
            {
                StopShader();
                return;
            }

            if (_shader is null || _shaderWindow != window || _shader.Stretch != stretch)
            {
                StopShader();
                _shader = new Shaders.ShaderOverlay(window, look, makeFrames, stretch);
                _shader.Failed += message => Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    _shaderFailed = true;
                    Say(message, 6);
                });
                _shaderWindow = window;
            }
            else
            {
                if (_shader.Look != look)
                    _shader.Look = look;

                if (_shader.MakeFrames != makeFrames)
                    _shader.MakeFrames = makeFrames;
            }

            _shader.Slow = !focused;
            _shader.HiddenFromCapture = _macroIsLooking || _smartRunner.Running || Shaders.ShaderOverlay.CaptureWanted;
        }

        private void StopShader()
        {
            var shader = _shader;
            _shader = null;
            _shaderWindow = IntPtr.Zero;

            if (shader is not null)
                Task.Run(shader.Dispose); // waits for its thread, which the menu shouldn't
        }

        private string DescribeFrames()
        {
            if (!App.Settings.Prop.Overlay.MakeFrames)
                return "";

            if (_shaderFailed)
                return "It doesn't work on this PC right now.";

            if (_shader?.Frames is not { Real: > 0 } frames)
                return "Waiting for Roblox to draw something.";

            if (frames.Working)
                return $"Working: Roblox makes {frames.Real:0} FPS, you see {frames.Shown:0}."
                    + (frames.Before - frames.Real > Math.Max(4, frames.Before * .08) ? $" Without it Roblox made about {frames.Before:0}, so it takes a few real ones here." : "");

            return frames.Real < 20
                ? $"Roblox only makes {frames.Real:0} FPS right now. That's too few to fill in."
                : $"Nothing to add right now: Roblox is already about as fast as your {frames.Screen:0} Hz screen. It starts by itself under {frames.Screen * .8:0} FPS, or set the FPS cap to 60 to try it.";
        }

        private static bool IsRobloxWindow(IntPtr window)
        {
            try
            {
                if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out int pid) == 0)
                    return false;

                using var process = Process.GetProcessById(pid);
                return process.ProcessName == "RobloxPlayerBeta";
            }
            catch
            {
                return false; // it closed in the meantime
            }
        }
        #endregion

        #region Sync between Roblox windows
        // Every Roblox window has its own overlay process with its own copy of the settings and macro list.
        // These keep them in step: a macro recorded, deleted or selected in one window (or in the Settings app)
        // shows up in all the others within about a second.

        private FileSystemWatcher? _macroWatcher;
        private volatile bool _macrosChanged;
        private DateTime _nextSettingsCheck = DateTime.MinValue;

        private void StartMacroWatcher()
        {
            try
            {
                Directory.CreateDirectory(Macros.MacroStore.Directory);

                _macroWatcher = new FileSystemWatcher(Macros.MacroStore.Directory)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                };

                FileSystemEventHandler changed = (_, _) => _macrosChanged = true;
                _macroWatcher.Created += changed;
                _macroWatcher.Changed += changed;
                _macroWatcher.Deleted += changed;
                _macroWatcher.Renamed += (_, _) => _macrosChanged = true;
                _macroWatcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
        }

        private void SyncFromDisk()
        {
            bool refresh = false;

            if (_macrosChanged)
            {
                _macrosChanged = false;
                refresh = true;
            }

            if (DateTime.Now >= _nextSettingsCheck)
            {
                _nextSettingsCheck = DateTime.Now.AddSeconds(1);

                if (TryReloadSettings())
                    refresh = true;
            }

            if (refresh)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Synced from disk: {_options.MacroNames.Count} macro(s) -> {Macros.MacroStore.ListNames().Count}, selected '{App.Settings.Prop.Overlay.SelectedMacro}'");
                _options.RefreshFromDisk();
                _hud.ApplyVisibility(App.Settings.Prop.Overlay, _frameRate.Running);
            }
        }

        /// <summary>
        /// Reloads Settings.json if another process saved it. Only reloads once the file parses: a half-written file
        /// would make the settings manager fall back to re-saving this process's older copy over it.
        /// </summary>
        private static bool TryReloadSettings()
        {
            try
            {
                if (!App.Settings.HasFileOnDiskChanged())
                    return false;

                string json = File.ReadAllText(App.Settings.FileLocation);

                if (JsonSerializer.Deserialize<Models.Persistable.Settings>(json) is null)
                    return false;

                return App.Settings.Load(false);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return false; // mid-save or locked - try again next second
            }
        }
        #endregion

        private void Tick()
        {
            if (_disposed)
                return;

            SyncFromDisk();

            // a running macro is input too; otherwise nudge the window before Roblox's 20 minute idle kick
            if (_player.Playing || _smartRunner.Running)
                _antiAfk.NoteActivity();
            else
                _antiAfk.Tick();

            var settings = App.Settings.Prop.Overlay;
            bool robloxFocused = IsRobloxFocused();
            bool macroActive = _recorder.Recording || _player.Playing || DateTime.Now < _macroMessageUntil;

            // macro status always shows while a macro is recording/playing, even with the counters switched off
            _hud.SetCountersVisible(settings.Enabled);
            UpdateMacroStatus();
            UpdateController(robloxFocused);
            UpdateShader();

            UpdateWindowSize();
            KeepMenuInPlace(robloxFocused);

            // a yes/no question must not get lost behind the game
            if (_dialogOpen && FindDialog() is UI.Elements.Dialogs.FluentMessageBox { Topmost: false } question)
                question.Topmost = true;

            UpdateToast(robloxFocused);

            // the full menu covers the corners too, so the counters only stay up next to it while they're being set up
            bool show = (settings.Enabled || macroActive || _pad.Enabled) && (robloxFocused || (IsMenuFocused() && _menu!.ShowsCounters)) && TryGetRobloxClientRect(out _, out _);

            if (!show)
            {
                if (_hud.IsVisible)
                    _hud.Hide();

                _wasShowing = false;
                return;
            }

            if (!_wasShowing)
            {
                // first time the HUD appears this session (or after alt-tabbing back): remind the user about the menu key
                if (_hintUntil == DateTime.MinValue)
                    _hintUntil = DateTime.Now.AddSeconds(10);

                _wasShowing = true;
            }

            UpdateValues(settings);
            _hud.ShowMenuHint(DateTime.Now < _hintUntil);

            if (!_hud.IsVisible)
                _hud.Show();

            PositionHud(settings.Corner);
        }

        private void UpdateValues(OverlaySettings settings)
        {
            var now = _sampleClock.Elapsed;

            if (_frameRate.Running && now - _lastSampleTime >= TimeSpan.FromMilliseconds(500))
            {
                double fps = _frameRate.GetFrameRate();
                if (_shader is not null)
                    _shader.RobloxRate = fps;

                _hud.SetFramerate(fps, _shader?.Frames is { Working: true } frames ? frames.Shown : null);

                // a periodic line in the log makes frame rate / cap problems diagnosable after the fact
                if (now >= _nextFramerateLog)
                {
                    App.Logger.WriteLine(LOG_IDENT, $"FPS {fps:0}{(_shader?.Frames is { Working: true } made ? $" -> {made.Shown:0}" : "")} (Roblox cap {RobloxUserSettings.ReadFramerateCap()?.ToString() ?? "?"}; per swapchain: {_frameRate.DescribeSwapChains()})");
                    _nextFramerateLog = now + TimeSpan.FromSeconds(15);
                }

                _lastSampleTime = now;
            }

            _options.LiveLimitStatus = _liveLimit.Status;
            _options.FramesStatus = DescribeFrames();

            if (settings.ShowClicksPerSecond)
            {
                var (left, right) = _hooks.GetClicksPerSecond();
                _hud.SetClicks(left, right);
            }

            if (settings.ShowMemory && now >= _nextMemorySample)
            {
                try
                {
                    _roblox.Refresh();
                    _hud.SetMemory(_roblox.WorkingSet64);
                }
                catch { }

                _nextMemorySample = now + TimeSpan.FromSeconds(1);
            }

            if (settings.ShowSessionTime)
                _hud.SetSession(DateTime.Now - _robloxStarted);

            if (settings.ShowClock)
                _hud.SetClock(DateTime.Now);

            if (settings.ShowPlaytime && DateTime.Now >= _nextPlaytimeLookup)
            {
                _nextPlaytimeLookup = DateTime.Now.AddSeconds(15);
                _hud.SetPlaytime(GetPlaytimeToday?.Invoke());
            }

            if (settings.ShowServer)
                UpdateServerInfo();
        }


        /// <summary>
        /// Region (only with "Query server location" on, which sends the server address to ipinfo.io like Bloxstrap
        /// does) and player count (from Roblox's public server list). Refreshed every minute.
        /// </summary>
        private void UpdateServerInfo()
        {
            var game = _getGame();

            if (game is null)
            {
                _hud.SetServer(null);
                _serverForInfo = null;
                return;
            }

            if (_serverLookupRunning || (game.JobId == _serverForInfo && DateTime.Now < _nextServerLookup))
                return;

            _serverForInfo = game.JobId;
            _nextServerLookup = DateTime.Now.AddMinutes(1);
            _serverLookupRunning = true;

            _ = Task.Run(async () =>
            {
                try
                {
                    string? region = App.Settings.Prop.ShowServerDetails && game.MachineAddressValid ? await game.QueryServerLocation() : null;
                    var server = game.ServerType == ServerType.Public ? await RobloxServers.FindServerAsync(game.PlaceId, game.JobId) : null;

                    string text = String.Join("  ·  ", new[]
                    {
                        region,
                        server is null ? null : $"{server.Playing}/{server.MaxPlayers} players"
                    }.Where(part => !String.IsNullOrEmpty(part)));

                    Application.Current.Dispatcher.Invoke(() => _hud.SetServer(String.IsNullOrEmpty(text) ? "?" : text));
                }
                catch (Exception ex)
                {
                    App.Logger.WriteException(LOG_IDENT, ex);
                }
                finally
                {
                    _serverLookupRunning = false;
                }
            });
        }

        private void PositionHud(OverlayCorner corner)
        {
            if (!TryGetRobloxClientRect(out var client, out double scale) || _hud.Handle == IntPtr.Zero)
                return;

            // smaller in a small window, or there's nothing left of the game
            double shrink = Math.Clamp(Math.Min((client.Right - client.Left) / (640 * scale), (client.Bottom - client.Top) / (430 * scale)), .45, 1);
            _hud.Shrink(shrink);
            scale *= shrink;

            GetWindowRect(_hud.Handle, out var hudRect);
            int width = hudRect.Right - hudRect.Left;
            int height = hudRect.Bottom - hudRect.Top;

            int margin = (int)(12 * scale);
            int topMargin = (int)(64 * scale); // clear of Roblox's top bar buttons

            int x = corner is OverlayCorner.TopLeft or OverlayCorner.BottomLeft ? client.Left + margin : client.Right - width - margin;
            int y = corner is OverlayCorner.TopLeft or OverlayCorner.TopRight ? client.Top + topMargin : client.Bottom - height - margin;

            SetWindowPos(_hud.Handle, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        }

        #region Menu
        private void OnKeyPressed(int virtualKey)
        {
            if (virtualKey is VK_RECORD or VK_PLAY or VK_SMART)
            {
                try
                {
                    HandleMacroKey(virtualKey);
                }
                catch (Exception ex)
                {
                    App.Logger.WriteException(LOG_IDENT, ex);
                }

                return;
            }

            if (virtualKey == Controller.KeyboardController.PauseKey && IsPauseKey())
            {
                _pad.TogglePause();
                Guard(() => UpdateController(true));
                return;
            }

            if (virtualKey != (int)App.Settings.Prop.Overlay.MenuKey)
                return;

            Guard(OnMenuKeyDown);
        }

        /// <summary>F6 starts/stops recording, F7 plays/stops the selected macro. Only for the focused client.</summary>
        private void HandleMacroKey(int virtualKey)
        {
            if (virtualKey == VK_SMART)
            {
                if (_smartRunner.Running)
                {
                    _smartRunner.Stop();
                    HideFromCapture(false);
                    _hud.SetMacroStatus("Smart macro stopped");
                    _macroMessageUntil = DateTime.Now.AddSeconds(3);
                    return;
                }

                if (_recorder.Recording || _player.Playing || !IsRobloxFocused())
                    return;

                string name = App.Settings.Prop.Overlay.SelectedSmartMacro;
                var smart = String.IsNullOrEmpty(name) ? null : Macros.SmartMacroStore.Load(name);

                if (smart is null || smart.Rules.Count == 0)
                {
                    _hud.SetMacroStatus(smart is null ? "No smart macro selected (Settings → Macros)" : $"{smart.Name} has no rules yet");
                    _macroMessageUntil = DateTime.Now.AddSeconds(4);
                    return;
                }

                HideFromCapture(true);
                _smartRunner.Start(smart);
                return;
            }

            if (_smartRunner.Running)
                return; // F8 stops the smart macro first

            if (virtualKey == VK_RECORD)
            {
                if (_recorder.Recording)
                {
                    var macro = _recorder.Stop();

                    if (macro is null)
                    {
                        _hud.SetMacroStatus("Nothing recorded");
                        _macroMessageUntil = DateTime.Now.AddSeconds(3);
                        return;
                    }

                    macro.Name = Macros.MacroStore.NextFreeName();
                    Macros.MacroStore.Save(macro);
                    _options.SelectMacro(macro.Name);

                    App.Logger.WriteLine(LOG_IDENT, $"Recorded '{macro.Name}' ({macro.Steps.Count} steps, {macro.Duration.TotalSeconds:0.0}s)");
                    _hud.SetMacroStatus($"Saved {macro.Name}  ·  F7 to play");
                    _macroMessageUntil = DateTime.Now.AddSeconds(4);
                }
                else if (!_player.Playing && IsRobloxFocused())
                {
                    _recorder.Start();
                }

                return;
            }

            // F7
            if (_player.Playing)
            {
                _player.Stop();
                return;
            }

            if (_recorder.Recording || !IsRobloxFocused())
                return;

            var settings = App.Settings.Prop.Overlay;
            var selected = String.IsNullOrEmpty(settings.SelectedMacro) ? null : Macros.MacroStore.Load(settings.SelectedMacro);

            if (selected is null)
            {
                _hud.SetMacroStatus("No macro selected  ·  F6 to record one");
                _macroMessageUntil = DateTime.Now.AddSeconds(4);
                return;
            }

            App.Logger.WriteLine(LOG_IDENT, $"Playing '{selected.Name}' x{(settings.MacroRuns == 0 ? "∞" : settings.MacroRuns.ToString())} at {settings.MacroSpeed}x");
            _player.Play(selected, settings.MacroRuns, settings.MacroSpeed);
        }

        private DateTime _macroMessageUntil = DateTime.MinValue;

        private bool _rotationActive;
        private DateTime _nextRotationCheck = DateTime.MinValue;

        /// <summary>True while turn-taking runs (its marker file exists and the process that wrote it is alive).</summary>
        private bool IsRotationActive()
        {
            if (DateTime.Now < _nextRotationCheck)
                return _rotationActive;

            _nextRotationCheck = DateTime.Now.AddSeconds(1);

            try
            {
                string marker = Macros.RotationRunner.MarkerFile;
                _rotationActive = File.Exists(marker)
                    && int.TryParse(File.ReadAllText(marker), out int pid)
                    && Utilities.GetProcessesSafe().Any(process => process.Id == pid);
            }
            catch
            {
                _rotationActive = false;
            }

            return _rotationActive;
        }

        /// <summary>Smart macros and turn-taking look at the screen: they should see Roblox, not our own things on top of it.</summary>
        private void HideFromCapture(bool hidden)
        {
            _hud.SetHiddenFromCapture(hidden);
            _macroIsLooking = hidden;

            if (_shader is not null)
                _shader.HiddenFromCapture = hidden || Shaders.ShaderOverlay.CaptureWanted;
        }

        private void UpdateMacroStatus()
        {
            if (_smartRunner.Running)
            {
                _hud.SetMacroStatus(_smartRunner.Paused
                    ? $"❚❚ {_smartRunner.MacroName} paused (Roblox not focused)"
                    : $"◆ {_smartRunner.MacroName}: {_smartRunner.Status}  ·  F8 to stop", paused: _smartRunner.Paused);
                return;
            }

            // turn-taking (run from the Instances window) screenshots this client too
            HideFromCapture(IsRotationActive());

            if (_recorder.Recording)
                _hud.SetMacroStatus($"● REC {_recorder.Elapsed:m\\:ss}  ·  F6 to stop", recording: true);
            else if (_player.Playing)
            {
                string runs = _player.Runs == 0 ? $"{_player.Run}/∞" : $"{_player.Run}/{_player.Runs}";
                _hud.SetMacroStatus(_player.Paused
                    ? $"❚❚ {_player.MacroName} paused (Roblox not focused)"
                    : $"▶ {_player.MacroName}  {runs}  ·  F7 to stop", paused: _player.Paused);
            }
            else if (DateTime.Now >= _macroMessageUntil)
                _hud.SetMacroStatus(null);
        }

        /// <summary>A key that belongs to the controller isn't remapped as well.</summary>
        private bool InterceptInput(InputHooks.RawInputEvent input) => _pad.Intercept(input, _hooks.IsKeyDown) || _remapper.Intercept(input);

        private bool _padWasFocused;
        private CursorCover? _cursorCover;

        private void UpdateController(bool robloxFocused)
        {
            var game = _getGame();
            _pad.Refresh(game is not null || !App.Settings.Prop.EnableActivityTracking, // without tracking there's no telling
                App.Settings.Prop.Gameplay.KeyboardController.For(game?.UniverseId ?? 0));
            _options.Controller.SetGame(game?.UniverseId ?? 0, game?.RootActivity?.PlaceId ?? game?.PlaceId ?? 0, game?.UniverseDetails?.Data.Name ?? "");

            _pad.SetMenuOpen(_menu is { IsVisible: true });

            // the release of a key can get lost while another window is in front
            if (_padWasFocused && !robloxFocused)
                _pad.LetGo();

            _padWasFocused = robloxFocused;

            bool hasMouse = _pad.HasMouse;

            if (hasMouse && TryGetGameRect(out var client, out _))
            {
                int x = (client.Left + client.Right) / 2, y = (client.Top + client.Bottom) / 2;
                (_cursorCover ??= new CursorCover()).ShowAt(x, y);
            }
            else if (_cursorCover is { IsVisible: true })
            {
                _cursorCover.Hide();
            }

            _rawMouse.On = hasMouse;

            string? status = !_pad.Enabled ? null
                : _pad.NeedsRestart ? "rejoin first, see the menu"
                : _pad.Problem is not null ? "not working, see the menu"
                : _pad.Paused ? "paused  ·  F2 to go on"
                : _pad.Connected ? (hasMouse ? "on  ·  F2 for your mouse and to type" : "on  ·  F2 to type") : "starts in a game";

            _hud.SetControllerStatus(status, _pad.Connected && !_pad.Paused);
            _options.Controller.Working = !_pad.Enabled ? ""
                : _pad.NeedsRestart ? "Roblox has to start again before it listens to a controller. Press \"Rejoin this server\" on the Server page."
                : _pad.Problem ?? (_pad.Paused ? "Paused. Press F2 to go on." : !_pad.Connected ? "It starts when you join a game." : _pad.HasMouse ? "On, with the mouse. Press F2 in the game to get your mouse and keyboard back." : "On. Press F2 in the game to pause it, so you can type. If your keys do nothing, press F2 and rejoin.");
        }

        /// <summary>Puts the current game on (or takes it off) the Discord hidden list. Every window picks it up.</summary>
        private void ToggleDiscordHidden()
        {
            if (_getGame() is not ActivityData game || game.UniverseId == 0)
            {
                _options.DiscordHideText = "Join a game first";
                return;
            }

            var hidden = App.Settings.Prop.Gameplay.DiscordHiddenGames;

            if (!hidden.Remove(game.UniverseId))
                hidden.Add(game.UniverseId);

            App.Settings.Save();
            UpdateDiscordHideText();
        }

        private void UpdateDiscordHideText()
        {
            bool hidden = _getGame() is ActivityData game && App.Settings.Prop.Gameplay.DiscordHiddenGames.Contains(game.UniverseId);
            _options.DiscordHideText = hidden ? "Show this game on Discord again" : "Hide this game from Discord";
        }

        // Tap the menu key: full menu. Hold it: the wheel opens, and letting go picks what the mouse points at.
        private const int HoldMilliseconds = 210;

        private enum MenuPress { None, Waiting, Wheel }

        private readonly DispatcherTimer _holdTimer;
        private readonly DispatcherTimer _prepareTimer;
        private MenuPress _press;
        private bool _dialogOpen;
        private POINT _mouseBefore;

        private static void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
        }

        private void OnMenuKeyDown()
        {
            if (_leaving is not null)
            {
                // "press it to stay"
                _leaving.Cancel();
                return;
            }

            if (_menu is not null && _menu.IsVisible)
            {
                CloseMenu();
                return;
            }

            if (_dialogOpen)
            {
                RaiseDialog();
                return;
            }

            if (!IsRobloxFocused())
                return;

            if (!App.Settings.Prop.Overlay.HoldForWheel)
            {
                OpenMenu();
                return;
            }

            _press = MenuPress.Waiting;
            _holdTimer.Stop();
            _holdTimer.Start();
        }

        private void OnKeyReleased(int virtualKey)
        {
            if (virtualKey == (int)App.Settings.Prop.Overlay.MenuKey)
                Guard(OnMenuKeyUp);
        }

        private void OnMenuKeyUp()
        {
            var press = _press;
            _press = MenuPress.None;
            _holdTimer.Stop();

            if (press == MenuPress.Waiting && IsRobloxFocused())
                OpenMenu();
            else if (press == MenuPress.Wheel && _menu is { IsVisible: true, IsWheel: true })
                PickFromWheel();
        }

        /// <summary>The key has been down long enough to count as holding it.</summary>
        private void OnHeld()
        {
            _holdTimer.Stop();

            if (_press != MenuPress.Waiting)
                return;

            _press = MenuPress.None;

            if (IsRobloxFocused() && IsMenuKeyDown())
                OpenWheel();
        }

        private bool IsMenuKeyDown() => _hooks.IsKeyDown((int)App.Settings.Prop.Overlay.MenuKey);

        /// <summary>Roblox doesn't get to see the menu key: Right Shift would flip shift lock every time the menu opens.</summary>
        private bool KeepsKey(int virtualKey) =>
            virtualKey == (int)App.Settings.Prop.Overlay.MenuKey && (IsRobloxFocused() || IsMenuFocused())
            || virtualKey == Controller.KeyboardController.PauseKey && IsPauseKey();

        private bool IsPauseKey() => _pad.Enabled && IsRobloxFocused();

        private OverlayMenuWindow GetMenu()
        {
            if (_menu is not null)
                return _menu;

            UI.Elements.Base.WpfUiWindow.ApplyAppTheme();

            _menu = new OverlayMenuWindow(_options);
            _menu.Prepare();
            _menu.CloseRequested += (_, _) => Guard(() => CloseMenu());
            _menu.WheelClicked += (_, _) => Guard(PickFromWheel);

            // it covers all of Roblox and stays on top, so it must never be left over another program
            _menu.Deactivated += (_, _) => CloseMenu(refocusRoblox: false);

            return _menu;
        }

        /// <summary>Where the menu goes: over Roblox's picture, or past its edges if that's too small to read anything.</summary>
        private static RECT MenuArea(RECT client, double scale)
        {
            int width = Math.Max(client.Right - client.Left, (int)(900 * scale)), height = Math.Max(client.Bottom - client.Top, (int)(580 * scale));

            if (width == client.Right - client.Left && height == client.Bottom - client.Top)
                return client;

            var screen = System.Windows.Forms.Screen.FromRectangle(System.Drawing.Rectangle.FromLTRB(client.Left, client.Top, client.Right, client.Bottom)).WorkingArea;
            int left = Math.Max(screen.Left, Math.Min((client.Left + client.Right - width) / 2, screen.Right - width));
            int top = Math.Max(screen.Top, Math.Min((client.Top + client.Bottom - height) / 2, screen.Bottom - height));
            return new RECT { Left = left, Top = top, Right = left + width, Bottom = top + height };
        }

        /// <summary>Puts the menu over Roblox's picture.</summary>
        private void PlaceMenu(OverlayMenuWindow menu, bool activate)
        {
            if (!TryGetRobloxClientRect(out var client, out double scale))
                return;

            client = MenuArea(client, scale);

            // already there: leave the window order alone, or it would keep jumping in front of the counters
            if (!activate && menu.IsVisible && GetWindowRect(menu.Handle, out var now)
                && now.Left == client.Left && now.Top == client.Top && now.Right == client.Right && now.Bottom == client.Bottom)
                return;

            SetWindowPos(menu.Handle, HWND_TOPMOST, client.Left, client.Top, client.Right - client.Left, client.Bottom - client.Top, activate ? 0 : SWP_NOACTIVATE);
        }

        private void ShowMenu(OverlayMenuWindow menu)
        {
            PlaceMenu(menu, activate: false);
            menu.Show();
            PlaceMenu(menu, activate: true); // showing it can move it back to where WPF last had it
            menu.Activate();
            SetForegroundWindow(menu.Handle);

            if (GetForegroundWindow() != menu.Handle)
                TakeFocus(menu.Handle);

            if (GetForegroundWindow() != menu.Handle)
                App.Logger.WriteLine(LOG_IDENT, "Windows didn't give the menu the focus");

            Guard(() => UpdateController(robloxFocused: false)); // gives the mouse back right away
        }

        /// <summary>Windows sometimes says no to a program that wants to come to the front. Not if it's working together with the one that is.</summary>
        private static void TakeFocus(IntPtr window)
        {
            int front = GetWindowThreadProcessId(GetForegroundWindow(), out int _), own = GetCurrentThreadId();

            if (front == 0 || front == own || !AttachThreadInput(own, front, true))
                return;

            try { SetForegroundWindow(window); }
            finally { AttachThreadInput(own, front, false); }
        }

        private void OpenMenu()
        {
            UpdateDiscordHideText();
            UpdateMenuInfo();

            // what happened last time isn't news anymore
            if (!_bringing)
                _options.BringAltsStatus = "";

            _options.ServerHopStatus = "";

            var menu = GetMenu();
            menu.UseMenu();
            ShowMenu(menu);
            menu.FocusMenu();
        }

        private void OpenWheel()
        {
            var menu = GetMenu();
            _wheel = BuildWheel();
            menu.UseWheel(_wheel);
            GetCursorPos(out _mouseBefore);
            ShowMenu(menu);

            // start from the middle, so any direction is the same small flick away
            var center = menu.WheelCenter;
            SetCursorPos((int)center.X, (int)center.Y);
            _press = MenuPress.Wheel;
        }

        private void CloseMenu(bool refocusRoblox = true)
        {
            if (_menu is null || !_menu.IsVisible)
                return;

            bool wheel = _menu.IsWheel;
            _press = MenuPress.None;
            _menu.HideMenu();

            if (wheel && refocusRoblox)
                SetCursorPos(_mouseBefore.X, _mouseBefore.Y);

            if (refocusRoblox)
            {
                IntPtr window = GetRobloxWindow();

                if (window != IntPtr.Zero)
                    SetForegroundWindow(window);
            }

            Guard(() => UpdateController(IsRobloxFocused()));
        }

        /// <summary>Follows Roblox when it's moved or resized, and gets out of the way if another program came up.</summary>
        private void KeepMenuInPlace(bool robloxFocused)
        {
            if (_menu is null || !_menu.IsVisible)
                return;

            if (!robloxFocused && !IsMenuFocused())
                CloseMenu(refocusRoblox: false);
            else
            {
                PlaceMenu(_menu, activate: false);

                // Windows sometimes keeps the focus on Roblox the first time around; ask again
                if (robloxFocused)
                {
                    _menu.Activate();
                    SetForegroundWindow(_menu.Handle);
                }
            }
        }

        /// <summary>Steps aside for a dialog of ours and comes back when it's done.</summary>
        private void OnDialogOpen(bool open)
        {
            if (open)
            {
                _dialogOpen = _menu is { IsVisible: true };

                if (_dialogOpen)
                    CloseMenu(refocusRoblox: false);
            }
            else if (_dialogOpen)
            {
                _dialogOpen = false;

                if (GetRobloxWindow() != IntPtr.Zero)
                    Guard(OpenMenu);
            }
        }

        private Window? FindDialog() =>
            Application.Current.Windows.OfType<Window>().LastOrDefault(window => window.IsVisible && window != _hud && window != _toast && window != _menu);

        /// <summary>
        /// Clicking the game puts the macro editor behind it, and the menu waits for it to close: put it on top again.
        /// Windows may not let us take the focus from Roblox, but moving our own window up is always allowed.
        /// </summary>
        private void RaiseDialog()
        {
            if (FindDialog() is not Window dialog)
                return;

            if (dialog.WindowState == System.Windows.WindowState.Minimized)
                dialog.WindowState = System.Windows.WindowState.Normal;

            IntPtr handle = new System.Windows.Interop.WindowInteropHelper(dialog).Handle;
            const uint flags = SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE;
            SetWindowPos(handle, HWND_TOPMOST, 0, 0, 0, 0, flags);

            if (!dialog.Topmost)
                SetWindowPos(handle, HWND_NOTOPMOST, 0, 0, 0, 0, flags);

            dialog.Activate();
            SetForegroundWindow(handle);
        }

        private void UpdateMenuInfo()
        {
            var game = _getGame();
            _options.RefreshAlts(game?.UserId ?? 0);

            if (game is null)
            {
                _options.GameName = "Not in a game";
                _options.GameDetail = "Join one to use these";
                _options.GameIcon = null;
                return;
            }

            ShowGame(game);

            if (game.UniverseDetails is null && game.UniverseId != 0)
                _ = LoadGameAsync(game);
        }

        private void ShowGame(ActivityData game)
        {
            _options.GameName = game.UniverseDetails?.Data.Name ?? "Your game";
            _options.GameIcon = game.UniverseDetails?.Thumbnail?.ImageUrl;
            _options.GameDetail = (game.ServerType switch
            {
                ServerType.Private => "Private server",
                ServerType.Reserved => "Special server",
                _ => "Public server"
            }) + $", joined at {game.TimeJoined:t}";
        }

        private async Task LoadGameAsync(ActivityData game)
        {
            try
            {
                await UniverseDetails.FetchSingle(game.UniverseId);
                game.UniverseDetails = UniverseDetails.LoadFromCache(game.UniverseId);

                if (_getGame() == game)
                    ShowGame(game);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
        }
        #endregion

        #region Wheel
        private IReadOnlyList<WheelItem> _wheel = Array.Empty<WheelItem>();

        private IReadOnlyList<WheelItem> BuildWheel()
        {
            bool inGame = _getGame() is { PlaceId: > 0 };
            string server(string text) => inGame ? text : "Join a game first";
            string selected = App.Settings.Prop.Overlay.SelectedMacro;
            bool potato = App.Settings.Prop.PotatoMode;

            return new WheelItem[]
            {
                new("alts", SymbolRegular.PeopleAdd24, "Bring alts", server("Your alts join this server"), inGame),
                new("hop", SymbolRegular.ArrowShuffle24, "Hop server", server("Go to the emptiest one"), inGame),
                new("pick", SymbolRegular.Globe24, "Pick server", server("See them all and choose"), inGame),
                new("lag", SymbolRegular.Gauge24, "Lag check", "Finds out why it's slow"),
                new("potato", SymbolRegular.Food24, "Potato mode", potato ? "It's on. Pick to turn it off" : "It's off. Pick to turn it on"),
                _recorder.Recording
                    ? new("record", SymbolRegular.RecordStop24, "Stop recording", "Saves your macro")
                    : new("record", SymbolRegular.Record24, "Record", "Records a new macro. F6 stops it", !_player.Playing && !_smartRunner.Running),
                _player.Playing
                    ? new("play", SymbolRegular.Stop24, "Stop macro", _player.MacroName ?? "")
                    : new("play", SymbolRegular.Play24, "Play macro", selected == "" ? "No macro yet, record one first" : selected, selected != "" && !_recorder.Recording && !_smartRunner.Running),
                new("rejoin", SymbolRegular.ArrowClockwise24, "Rejoin", server("Restarts Roblox, same server"), inGame),
            };
        }

        private async void PickFromWheel()
        {
            if (_menu is null || !_menu.IsWheel)
                return;

            _menu.TrackMouse();
            int picked = _menu.Picked;

            if (picked == WheelMenu.Hub)
            {
                // straight on to the full menu; the key that's maybe still held doesn't count for it anymore
                _press = MenuPress.None;
                SetCursorPos(_mouseBefore.X, _mouseBefore.Y);
                OpenMenu();
                return;
            }

            var item = _wheel[picked];
            CloseMenu();
            App.Logger.WriteLine(LOG_IDENT, $"Wheel: {item.Id} (available={item.Available})");

            try
            {
                if (!item.Available)
                {
                    Say(item.Detail is "Join a game first" or "No macro yet, record one first" ? item.Detail : "Stop the macro that's running first");
                    return;
                }

                switch (item.Id)
                {
                    case "alts":
                        await BringAlts();
                        break;

                    case "hop":
                        if (await StillLeaving("Going to the emptiest server"))
                            await HopToSmallestServer();
                        break;

                    case "rejoin":
                        if (await StillLeaving("Rejoining"))
                            Rejoin();
                        break;

                    case "pick":
                        _options.ServerBrowserCommand.Execute(null);
                        break;

                    case "lag":
                        _options.LagCheckCommand.Execute(null);
                        break;

                    case "potato":
                        _options.PotatoMode = !_options.PotatoMode;
                        Say(_options.PotatoMode ? "Potato mode is on. Rejoin to see it." : "Potato mode is off. Rejoin to get your graphics back.");
                        break;

                    case "record":
                    case "play":
                        // both only work with Roblox in front, and getting it back there takes a moment
                        for (int i = 0; i < 25 && !IsRobloxFocused(); i++)
                            await Task.Delay(20);

                        HandleMacroKey(item.Id == "record" ? VK_RECORD : VK_PLAY);
                        break;
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
        }

        private CancellationTokenSource? _leaving;

        /// <summary>A flick is easy to get wrong and these close your game, so there are 3 seconds to change your mind.</summary>
        private async Task<bool> StillLeaving(string what)
        {
            if (_leaving is not null)
                return false;

            string key = App.Settings.Prop.Overlay.MenuKey.ToEnumName();
            var leaving = _leaving = new CancellationTokenSource();

            try
            {
                for (int left = 3; left > 0; left--)
                {
                    Say($"{what} in {left}. Press {key} to stay.", 1.5);
                    await Task.Delay(1000, leaving.Token);
                }

                _toast?.Clear();
                return true;
            }
            catch (OperationCanceledException)
            {
                Say("OK, staying here", 2);
                return false;
            }
            finally
            {
                _leaving = null;
                leaving.Dispose();
            }
        }

        private void Rejoin()
        {
            if (_getGame() is not { PlaceId: > 0 } game)
            {
                _options.ServerHopStatus = "Join a game first.";
                return;
            }

            RestartRoblox(game);
        }
        #endregion

        #region Messages
        private OverlayToast? _toast;

        private void Say(string text, double seconds = 4)
        {
            _toast ??= new OverlayToast();
            _toast.Say(text, seconds);
            UpdateToast(IsRobloxFocused());
        }

        /// <summary>The menu shows these itself; with it closed (picked from the wheel) they pop up over the game instead.</summary>
        private void OnStatusChanged(string? property)
        {
            string text = property switch
            {
                nameof(OverlayOptionsViewModel.BringAltsStatus) => _options.BringAltsStatus,
                nameof(OverlayOptionsViewModel.ServerHopStatus) => _options.ServerHopStatus,
                _ => ""
            };

            if (text != "" && _menu is not { IsVisible: true })
                Say(text, 6);
        }

        private void UpdateToast(bool robloxFocused)
        {
            if (_toast is null)
                return;

            if (DateTime.Now >= _toast.Until || !robloxFocused || !TryGetRobloxClientRect(out var client, out _))
            {
                if (_toast.IsVisible)
                    _toast.Hide();

                return;
            }

            if (!_toast.IsVisible)
                _toast.Show();

            // low in the middle, above where games keep their hotbar
            _toast.UpdateLayout();
            GetWindowRect(_toast.Handle, out var size);
            int x = (client.Left + client.Right - (size.Right - size.Left)) / 2;
            int y = client.Bottom - (client.Bottom - client.Top) / 5 - (size.Bottom - size.Top);
            SetWindowPos(_toast.Handle, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        }
        #endregion

        /// <summary>
        /// Applies a new frame rate cap: closes Roblox (letting it save its settings), then launches it again through
        /// PSYstrap - which writes the cap before Roblox starts - straight back into the same server when in a game.
        /// </summary>
        private bool _bringing;

        private async Task BringAlts()
        {
            if (_bringing)
                return;

            _bringing = true;

            try
            {
                var game = _getGame();

                if (game is null || game.PlaceId == 0)
                {
                    _options.BringAltsStatus = "Join a game first, then bring them to your server.";
                    return;
                }

                var here = new Accounts.LiveSessions.Session
                {
                    PlaceId = game.PlaceId,
                    ServerId = game.JobId,
                    AccessCode = game.AccessCode,
                    IsPrivate = game.ServerType == ServerType.Private,
                    IsReserved = game.ServerType == ServerType.Reserved,
                    UserId = game.UserId
                };

                _options.BringAltsStatus = await Accounts.AltTools.BringAsync(here, text => _options.BringAltsStatus = text);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                _options.BringAltsStatus = "Something went wrong bringing them (check the log).";
            }
            finally
            {
                _bringing = false;
            }
        }

        private async Task HopToSmallestServer()
        {
            var game = _getGame();

            if (game is null || game.PlaceId == 0)
            {
                _options.ServerHopStatus = "Join a game first - this hops within the game you're in.";
                return;
            }

            _options.ServerHopStatus = "Looking for the smallest server...";
            var server = await RobloxServers.FindSmallestAsync(game.PlaceId, game.JobId);

            if (server is null)
            {
                _options.ServerHopStatus = "Couldn't find another public server with space (or Roblox didn't answer).";
                return;
            }

            _options.ServerHopStatus = $"Joining a server with {server.Playing}/{server.MaxPlayers} players...";
            RestartRoblox(game, server.Id);
        }

        /// <summary>
        /// The link that puts this window back in a game as the account it's signed in to now. Roblox itself only remembers
        /// the last account that was opened, so with alts running a plain link comes back as one of those (and kicks it).
        /// </summary>
        private static async Task<string> GetReturnLinkAsync(ActivityData game, string? serverId)
        {
            bool isPrivate = serverId is null && game.ServerType == ServerType.Private;

            try
            {
                var account = Accounts.AccountStore.Load().FirstOrDefault(a => a.UserId == game.UserId);
                string? session = account is null ? null : Accounts.AccountStore.GetSession(account);
                string? ticket = session is null ? null : await Accounts.RobloxAuth.GetLaunchTicketAsync(session);

                if (ticket is not null)
                    return Accounts.RobloxAuth.BuildLaunchLink(ticket, game.PlaceId, isPrivate ? null : serverId ?? game.JobId, isPrivate ? game.AccessCode : null);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }

            return serverId is null ? game.GetInviteDeeplink(false) : RobloxServers.GetJoinLink(game.PlaceId, serverId);
        }

        /// <param name="game">The game to come back to; null just reopens Roblox.</param>
        /// <param name="serverId">Another server of that game to go to instead of the one we're in.</param>
        private async void RestartRoblox(ActivityData? game, string? serverId = null)
        {
            if (_restarting)
                return;

            _restarting = true;

            try
            {
                string? rejoinLink = game is null ? null : await GetReturnLinkAsync(game, serverId);
                App.Logger.WriteLine(LOG_IDENT, $"Restarting Roblox (join link={(rejoinLink is not null)})");

                CloseMenu(refocusRoblox: false);

                // a normal close lets Roblox write its settings file first; ours is applied on the next launch
                _roblox.CloseMainWindow();

                bool exited = await Task.Run(() => _roblox.WaitForExit(10000));

                if (!exited)
                {
                    App.Logger.WriteLine(LOG_IDENT, "Roblox didn't close in time, ending it");
                    _roblox.Kill();
                    await Task.Run(() => _roblox.WaitForExit(5000));
                }

                string args = rejoinLink is null ? "-player" : $"-player \"{rejoinLink}\"";
                Process.Start(Paths.Process, args);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                _restarting = false;
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            // releases any keys/buttons a playing macro is holding
            try { _smartRunner.Stop(); } catch (Exception ex) { App.Logger.WriteException(LOG_IDENT, ex); }
            try { _player.Stop(); } catch (Exception ex) { App.Logger.WriteException(LOG_IDENT, ex); }

            try { _pad.Dispose(); } catch (Exception ex) { App.Logger.WriteException(LOG_IDENT, ex); }
            try { _shader?.Dispose(); } catch (Exception ex) { App.Logger.WriteException(LOG_IDENT, ex); }

            void Cleanup()
            {
                _timer.Stop();
                _macroWatcher?.Dispose();
                _hooks.Dispose();
                _rawMouse.Dispose();
                _stretchMouse.Dispose();
                _cursorCover?.Close();
                _holdTimer.Stop();
                _prepareTimer.Stop();
                _leaving?.Cancel();
                _toast?.Close();
                _hud.Close();
                _menu?.ForceClose();
            }

            try
            {
                if (Application.Current.Dispatcher.CheckAccess())
                    Cleanup();
                else
                    Application.Current.Dispatcher.Invoke(Cleanup);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }

            // takes the experimental CPU limit off before the FPS counter it steers by goes away
            try { _liveLimit.Dispose(); } catch (Exception ex) { App.Logger.WriteException(LOG_IDENT, ex); }

            // stops the ETW session; must happen even if the UI cleanup failed
            _frameRate.Dispose();
            _roblox.Dispose();
        }

        #region Native
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(int thread, int to, bool attach);
        [DllImport("kernel32.dll")] private static extern int GetCurrentThreadId();
        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new(-2);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr hWnd, out int processId);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
        #endregion
    }
}
