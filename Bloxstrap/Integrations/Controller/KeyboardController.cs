using System.Runtime.InteropServices;

using Bloxstrap.Models.Macros;
using Bloxstrap.Models.Persistable;

namespace Bloxstrap.Integrations.Controller
{
    /// <summary>
    /// PSYstrap: play with the keyboard while Roblox sees an Xbox controller (Settings > Gameplay). The keyboard hook only notes
    /// which keys are down; a thread of its own keeps the controller up to date.
    /// The mouse can be the camera stick, but only if you turn that on too: some shooters help controllers aim.
    /// </summary>
    public sealed class KeyboardController : IDisposable
    {
        private const string LOG_IDENT = "KeyboardController";

        /// <summary>F2: pause it, to type in the chat for example.</summary>
        public const int PauseKey = 0x71;

        /// <summary>Which key does what if you haven't changed it.</summary>
        public static readonly IReadOnlyDictionary<PadInput, string> DefaultKeys = new Dictionary<PadInput, string>
        {
            [PadInput.LeftStickUp] = "W", [PadInput.LeftStickDown] = "S", [PadInput.LeftStickLeft] = "A", [PadInput.LeftStickRight] = "D",
            [PadInput.RightStickUp] = "Up", [PadInput.RightStickDown] = "Down", [PadInput.RightStickLeft] = "Left", [PadInput.RightStickRight] = "Right",
            [PadInput.A] = "Space", [PadInput.B] = "C", [PadInput.X] = "E", [PadInput.Y] = "R",
            [PadInput.LeftBumper] = "Q", [PadInput.RightBumper] = "F", [PadInput.LeftTrigger] = "X", [PadInput.RightTrigger] = "RightCtrl",
            [PadInput.LeftStickClick] = "LeftShift", [PadInput.RightStickClick] = "V",
            [PadInput.DPadUp] = "1", [PadInput.DPadRight] = "2", [PadInput.DPadDown] = "3", [PadInput.DPadLeft] = "4",
            [PadInput.Menu] = "Tab", [PadInput.View] = "B"
        };

        private readonly Func<bool> _isTargetFocused;
        private readonly Func<bool> _otherRobloxFocused;
        private readonly Action _noteActivity;
        private readonly AutoResetEvent _wake = new(false);
        private readonly Thread _thread;
        private readonly HashSet<int> _held = new();
        private readonly HashSet<MacroMouseButton> _heldButtons = new();
        private readonly MouseStick _mouseStick = new();

        private ControllerSetup _setup = new();
        private ControllerSetup? _source;
        private int _sourceStamp;
        private Dictionary<int, PadInput> _map = new();

        private volatile int _pressed; // one bit per PadInput
        private volatile bool _menuOpen, _enabled, _paused, _inGame, _stop, _mouse;
        private volatile int _mouseSpeed = 10;
        private long _mouseMoved, _joined;

        /// <param name="otherRobloxFocused">Another Roblox window is in front, so that one gets its own controller.</param>
        /// <param name="noteActivity">Called for every press, because nothing else on the PC sees these keys.</param>
        public KeyboardController(Func<bool> isTargetFocused, Func<bool> otherRobloxFocused, Action noteActivity)
        {
            _isTargetFocused = isTargetFocused;
            _otherRobloxFocused = otherRobloxFocused;
            _noteActivity = noteActivity;
            _thread = new Thread(Run) { IsBackground = true, Name = LOG_IDENT, Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        public bool Enabled => _enabled;

        /// <summary>How many frames Roblox makes a second, 0 if that isn't known.</summary>
        public Func<double> FrameRate { get; set; } = () => 0;

        /// <summary>This Roblox was started while the switch was off, so it probably wouldn't listen.</summary>
        public bool NeedsRestart { get; init; }

        private static bool IsGameLink(string launch) => launch.StartsWith("roblox", StringComparison.OrdinalIgnoreCase);

        /// <summary>Is it on for the game this link opens?</summary>
        private static bool IsOnFor(string launch) => App.Settings.Prop.Gameplay.KeyboardController.ForPlace(RobloxImages.PlaceIdFromLaunchArgs(launch)).Enabled;

        /// <summary>Will Roblox listen to a controller if it's started with this? Without a game link it starts on its home page, and that's fine.</summary>
        public static bool HearsControllers(string launch) => !IsGameLink(launch) || IsOnFor(launch);

        /// <summary>
        /// Roblox has a bug: started straight into a game from a link, it mostly ignores every controller until it's closed, real
        /// ones too (devforum.roblox.com/t/4771800). Joining from its home page always works, so with this on the bootstrapper
        /// opens Roblox without a link and hands it over after that. Not for saved accounts: the home page is signed in as
        /// whoever played last, so an alt could join as someone else.
        /// </summary>
        public static bool GoesThroughHomePage(string launch) =>
            IsGameLink(launch) && IsOnFor(launch) && !Accounts.RobloxAuth.IsForSavedAccount(launch);

        /// <summary>For the others. --app makes Roblox pass its home page very quickly, which works about half the time.</summary>
        public static string LaunchArguments(string launch) =>
            IsGameLink(launch) && IsOnFor(launch) ? "--app " + launch : launch;

        public bool Paused => _paused;

        /// <summary>Roblox has the controller right now.</summary>
        public bool Connected { get; private set; }

        /// <summary>Why it isn't working, or null.</summary>
        public string? Problem { get; private set; }

        /// <summary>Call now and then on the UI thread: picks up changed settings, and if you're in a game.</summary>
        /// <param name="settings">The setup for this game.</param>
        public void Refresh(bool inGame, ControllerSetup settings)
        {
            _setup = settings;

            // only in a game: it's no use on the home page
            if (!inGame)
                _joined = 0;
            else if (_joined == 0)
                _joined = Environment.TickCount64;

            _inGame = inGame && Environment.TickCount64 - _joined > 1000;

            _mouseSpeed = Math.Clamp(settings.MouseSpeed, 1, 20);

            if (_mouse != settings.Mouse)
            {
                _mouse = settings.Mouse;
                LetGo();
            }

            bool enabled = settings.Enabled;

            if (enabled == _enabled)
                return;

            _enabled = enabled;
            _paused = false;
            Problem = null;
            LetGo();
        }

        /// <summary>Our own menu needs the mouse and the keys, even if Windows says Roblox still has the focus.</summary>
        public void SetMenuOpen(bool open)
        {
            if (open == _menuOpen)
                return;

            _menuOpen = open;
            LetGo();
        }

        public void TogglePause()
        {
            _paused = !_paused;
            LetGo();
        }

        /// <summary>The mouse belongs to the controller right now.</summary>
        public bool HasMouse => _mouse && _enabled && !_paused && !_menuOpen && Connected && _isTargetFocused();

        /// <summary>For <see cref="RawMouse"/>.</summary>
        public void AddMouse(float x, float y, bool correction)
        {
            if (!HasMouse)
                return;

            _mouseStick.Add(x, y, correction);
            _noteActivity();
            _wake.Set();
        }

        private bool InterceptButton(MacroMouseButton button, bool down)
        {
            if (button is not (MacroMouseButton.Left or MacroMouseButton.Right))
                return false;

            if (down ? !HasMouse : !_heldButtons.Contains(button))
                return false;

            if (down)
                _heldButtons.Add(button);
            else
                _heldButtons.Remove(button);

            UpdatePressed();
            _noteActivity();
            return true;
        }

        /// <summary>For <see cref="InputHooks.Intercept"/>: true = this key belongs to the controller, nothing else gets it.</summary>
        public bool Intercept(InputHooks.RawInputEvent input, Func<int, bool> isKeyDown)
        {
            if (input.Kind is MacroStepKind.MouseDown or MacroStepKind.MouseUp)
                return InterceptButton(input.Button, input.Kind == MacroStepKind.MouseDown);

            if (input.Kind == MacroStepKind.KeyUp)
            {
                if (!_held.Remove(input.Key))
                    return false;

                UpdatePressed();
                return true;
            }

            if (input.Kind != MacroStepKind.KeyDown || !_enabled || _paused || _menuOpen || !Connected || !_isTargetFocused())
                return false;

            if (_held.Contains(input.Key))
                return true;

            RefreshMap();

            // Alt+Tab, Win+D and so on still have to work
            if (!_map.ContainsKey(input.Key) || isKeyDown(0xA4) || isKeyDown(0xA5) || isKeyDown(0x5B) || isKeyDown(0x5C))
                return false;

            _held.Add(input.Key);
            UpdatePressed();
            _noteActivity();
            return true;
        }

        public void NoteMouseMove() => Volatile.Write(ref _mouseMoved, Environment.TickCount64);

        /// <summary>Forget every held key. Their releases then go to Roblox, which doesn't care about them.</summary>
        public void LetGo()
        {
            _held.Clear();
            _heldButtons.Clear();
            _mouseStick.Clear();
            UpdatePressed();
        }

        private void UpdatePressed()
        {
            int pressed = 0;

            foreach (int key in _held)
                if (_map.TryGetValue(key, out var input))
                    pressed |= 1 << (int)input;

            if (_heldButtons.Contains(MacroMouseButton.Left))
                pressed |= 1 << (int)PadInput.RightTrigger;

            if (_heldButtons.Contains(MacroMouseButton.Right))
                pressed |= 1 << (int)PadInput.LeftTrigger;

            _pressed = pressed;
            _wake.Set();
        }

        #region Keys
        private void RefreshMap()
        {
            var settings = _setup;
            int stamp = (int)App.Settings.Prop.Overlay.MenuKey;

            foreach (var (name, key) in settings.Keys)
                stamp = unchecked(stamp + HashCode.Combine(name, key));

            if (ReferenceEquals(settings, _source) && stamp == _sourceStamp)
                return;

            var map = new Dictionary<int, PadInput>();

            foreach (var input in Enum.GetValues<PadInput>())
                if (KeyRemapper.Parse(KeyFor(settings, input)) is { IsMouse: false } key && !IsReserved(key.Code))
                    map[key.Code] = input;

            (_map, _source, _sourceStamp) = (map, settings, stamp);
        }

        public static string KeyFor(ControllerSetup settings, PadInput input) =>
            settings.Keys.TryGetValue(input.ToString(), out string? key) ? key : DefaultKeys[input];

        /// <summary>Keys PSYstrap or Roblox needs: the menu key, pause, the macro keys and Esc.</summary>
        public static bool IsReserved(int key) => key is PauseKey or 0x75 or 0x76 or 0x77 or 0x1B || key == (int)App.Settings.Prop.Overlay.MenuKey;
        #endregion

        #region The controller
        private void Run()
        {
            VirtualPad? pad = null;
            var last = default(PadState);
            long turningSince = 0, retryAt = 0;
            bool wiggle = false, fast = false;
            float frame = 1 / 60f;
            long frameAt = 0;
            using var clock = new PreciseWait();

            while (!_stop)
            {
                bool focused = _isTargetFocused();

                try
                {
                    // with alts open there should only be one, for the window you're playing
                    if (pad is not null && (!_enabled || !_inGame || !focused && _otherRobloxFocused()))
                    {
                        pad.Dispose();
                        pad = null;
                        Connected = false;
                        App.Logger.WriteLine(LOG_IDENT, "Controller unplugged");
                    }

                    if (pad is null && _enabled && !NeedsRestart && _inGame && focused && Environment.TickCount64 >= retryAt)
                    {
                        pad = new VirtualPad();
                        // It starts with its sticks a bit off centre, and the driver skips a report that's all zero because it
                        // thinks nothing changed. So change something first.
                        pad.Update(new PadState { LeftX = 1, LeftY = 1, RightX = 1, RightY = 1 });
                        last = default;
                        pad.Update(last);
                        Connected = true;
                        Problem = null;
                        App.Logger.WriteLine(LOG_IDENT, "Controller plugged in");
                    }

                    if (pad is not null)
                    {
                        int pressed = focused && !_paused && !_menuOpen ? _pressed : 0;
                        bool turning = (pressed & RightStick) != 0;

                        if (!turning)
                            turningSince = 0;
                        else if (turningSince == 0)
                            turningSince = Environment.TickCount64;

                        wiggle = !wiggle;
                        // Moving the mouse makes Roblox switch to keyboard and mouse. A stick that isn't perfectly still brings the
                        // controller back, but not while the mouse is really being used.
                        bool mouseBusy = Environment.TickCount64 - Volatile.Read(ref _mouseMoved) < 600;
                        var state = StateOf(pressed, turning ? (Environment.TickCount64 - turningSince) / 1000f : 0, wiggle && !mouseBusy);

                        if (Environment.TickCount64 >= frameAt)
                        {
                            double rate = FrameRate();
                            frame = rate > 1 ? (float)(1 / rate) : 1 / 60f;
                            frameAt = Environment.TickCount64 + 250;
                        }

                        var (mouseX, mouseY) = _mouseStick.Next(MouseStick.Now, _mouseSpeed / 10f, frame);

                        bool mouseTurns = focused && !_paused && !_menuOpen && _mouseStick.Moving;

                        if (mouseTurns)
                            state = state with { RightX = (short)(mouseX * short.MaxValue), RightY = (short)(mouseY * short.MaxValue) };

                        fast = mouseTurns;

                        if (state != last)
                        {
                            pad.Update(state);
                            last = state;
                        }
                    }
                }
                catch (Exception ex)
                {
                    App.Logger.WriteException(LOG_IDENT, ex);
                    pad?.Dispose();
                    pad = null;
                    Connected = false;
                    Problem = VirtualPad.DriverInstalled ? $"Couldn't make the controller: {ex.Message}" : "The ViGEmBus driver isn't installed.";
                    retryAt = Environment.TickCount64 + 5000;
                }

                bool sticks = pad is not null && focused && (_pressed & (LeftStick | RightStick)) != 0;

                if (fast && pad is not null)
                    clock.Wait(.002); // often enough for 240 FPS
                else
                    _wake.WaitOne(!_enabled ? 1000 : sticks ? 16 : 100);
            }

            pad?.Dispose();
            Connected = false;
        }

        private const int LeftStick = 0b1111, RightStick = 0b1111_0000;

        /// <param name="turned">Seconds the camera keys have been down.</param>
        private static PadState StateOf(int pressed, float turned, bool wiggle)
        {
            bool Has(PadInput input) => (pressed & 1 << (int)input) != 0;
            int Axis(PadInput plus, PadInput minus) => (Has(plus) ? 1 : 0) - (Has(minus) ? 1 : 0);

            int buttons = 0;

            foreach (var (input, bit) in ButtonBits)
                if (Has(input))
                    buttons |= bit;

            // a tap turns a little, holding it gets faster
            var (leftX, leftY) = Stick(Axis(PadInput.LeftStickRight, PadInput.LeftStickLeft), Axis(PadInput.LeftStickUp, PadInput.LeftStickDown), 1, wiggle);
            var (rightX, rightY) = Stick(Axis(PadInput.RightStickRight, PadInput.RightStickLeft), Axis(PadInput.RightStickUp, PadInput.RightStickDown), Math.Min(1, .45f + turned * 1.4f), wiggle);

            return new PadState((ushort)buttons, (byte)(Has(PadInput.LeftTrigger) ? 255 : 0), (byte)(Has(PadInput.RightTrigger) ? 255 : 0), leftX, leftY, rightX, rightY);
        }

        private static (short, short) Stick(int x, int y, float how, bool wiggle)
        {
            if (x == 0 && y == 0)
                return (0, 0);

            float length = how / MathF.Sqrt(x * x + y * y) * (wiggle ? .98f : 1);
            return ((short)(x * length * short.MaxValue), (short)(y * length * short.MaxValue));
        }

        private static readonly (PadInput, int)[] ButtonBits =
        {
            (PadInput.DPadUp, 0x1), (PadInput.DPadDown, 0x2), (PadInput.DPadLeft, 0x4), (PadInput.DPadRight, 0x8),
            (PadInput.Menu, 0x10), (PadInput.View, 0x20), (PadInput.LeftStickClick, 0x40), (PadInput.RightStickClick, 0x80),
            (PadInput.LeftBumper, 0x100), (PadInput.RightBumper, 0x200),
            (PadInput.A, 0x1000), (PadInput.B, 0x2000), (PadInput.X, 0x4000), (PadInput.Y, 0x8000)
        };
        #endregion

        /// <summary>Is the window in front a Roblox other than this one?</summary>
        public static bool IsAnotherRobloxInFront(int processId)
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint front);

            if (front == 0 || front == processId)
                return false;

            try
            {
                using var process = Process.GetProcessById((int)front);
                return process.ProcessName.StartsWith("RobloxPlayer", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                return false; // just closed
            }
        }

        public void Dispose()
        {
            _stop = true;
            _wake.Set();
            _thread.Join(1000);
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    }
}
