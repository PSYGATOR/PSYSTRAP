namespace Bloxstrap.UI.ViewModels.Overlay
{
    /// <summary>One of the shaders in the menu.</summary>
    public record ShaderChoice(ShaderLook Look, string Detail)
    {
        public string Name => Look == ShaderLook.None ? "Normal" : Look.ToEnumName();

        public override string ToString() => Name; // what screen readers say
    }

    /// <summary>
    /// PSYstrap overlay options, shared by the Settings window page and the in-game menu.
    /// The Settings window saves through its own Save button; the in-game menu saves straight away.
    /// </summary>
    public class OverlayOptionsViewModel : NotifyPropertyChangedViewModel
    {
        private readonly bool _saveImmediately;

        /// <summary>Raised after any option changes, so the HUD can refresh.</summary>
        public event EventHandler? Changed;

        public OverlayOptionsViewModel(bool saveImmediately)
        {
            _saveImmediately = saveImmediately;
        }

        private static OverlaySettings Overlay => App.Settings.Prop.Overlay;

        public bool Enabled
        {
            get => Overlay.Enabled;
            set { Overlay.Enabled = value; Commit(nameof(Enabled)); }
        }

        public bool ShowFramerate
        {
            get => Overlay.ShowFramerate;
            set { Overlay.ShowFramerate = value; Commit(nameof(ShowFramerate)); }
        }

        public bool ShowClicksPerSecond
        {
            get => Overlay.ShowClicksPerSecond;
            set { Overlay.ShowClicksPerSecond = value; Commit(nameof(ShowClicksPerSecond)); }
        }

        public bool ShowMemory
        {
            get => Overlay.ShowMemory;
            set { Overlay.ShowMemory = value; Commit(nameof(ShowMemory)); }
        }

        public bool ShowSessionTime
        {
            get => Overlay.ShowSessionTime;
            set { Overlay.ShowSessionTime = value; Commit(nameof(ShowSessionTime)); }
        }

        public bool ShowClock
        {
            get => Overlay.ShowClock;
            set { Overlay.ShowClock = value; Commit(nameof(ShowClock)); }
        }

        public bool ShowServer
        {
            get => Overlay.ShowServer;
            set { Overlay.ShowServer = value; Commit(nameof(ShowServer)); }
        }

        public bool ShowPlaytime
        {
            get => Overlay.ShowPlaytime;
            set { Overlay.ShowPlaytime = value; Commit(nameof(ShowPlaytime)); }
        }


        /// <summary>Raised when the user wants the server browser for the current game.</summary>
        public event EventHandler? ServerBrowserRequested;

        public System.Windows.Input.ICommand ServerBrowserCommand => new CommunityToolkit.Mvvm.Input.RelayCommand(() => ServerBrowserRequested?.Invoke(this, EventArgs.Empty));

        public IEnumerable<OverlayCorner> Corners { get; } = Enum.GetValues<OverlayCorner>();

        public OverlayCorner Corner
        {
            get => Overlay.Corner;
            set { Overlay.Corner = value; Commit(nameof(Corner)); }
        }

        public IReadOnlyList<ShaderChoice> Shaders { get; } = new ShaderChoice[]
        {
            new(ShaderLook.None, "No shader, just Roblox."),
            new(ShaderLook.HandDrawn, "The PSYstrap look: wobbly marker lines and scribbled shadows."),
            new(ShaderLook.Reflective, "Wet, shiny ground that mirrors whatever stands on it. It guesses where the ground is, so walls in the same colour can shine too."),
            new(ShaderLook.Rtx, "Warm sun, light rays, soft shadows and lamps that glow, like in the videos. It's guessed from the picture, not real ray tracing."),
            new(ShaderLook.Neon, "Everything goes dark and the edges glow. One of the heaviest."),
            new(ShaderLook.Cinema, "Richer colours, sharper, and bright things glow."),
            new(ShaderLook.ComicBook, "Flat colours, thick ink and printed dots."),
            new(ShaderLook.Dream, "Soft pastel glow."),
            new(ShaderLook.Retro, "Big pixels on an old TV. The lightest one."),
            new(ShaderLook.OldHandheld, "Four shades of green. You can't read small text with it.")
        };

        public ShaderChoice? PickedShader
        {
            get => Shaders.FirstOrDefault(choice => choice.Look == Shader) ?? Shaders[0];
            set { if (value is not null) Shader = value.Look; }
        }

        public ShaderLook Shader
        {
            get => Overlay.Shader;
            set
            {
                if (value == Overlay.Shader)
                    return;

                Overlay.Shader = value;
                Commit(nameof(Shader));
                OnPropertyChanged(nameof(ShaderText));
                OnPropertyChanged(nameof(PickedShader));
            }
        }

        public bool ShadersSupported { get; } = Integrations.Shaders.ShaderOverlay.Supported;

        private const string NotSupported = "This needs Windows 10 version 2004 or newer.";

        public string ShaderText => ShadersSupported ? PickedShader!.Detail : NotSupported;

        #region Frame generator
        public bool MakeFrames
        {
            get => Overlay.MakeFrames;
            set { Overlay.MakeFrames = value; Commit(nameof(MakeFrames)); }
        }

        private string _framesStatus = "";

        /// <summary>What the frame generator is doing right now (in-game menu only).</summary>
        public string FramesStatus
        {
            get => _framesStatus;
            set
            {
                if (value == _framesStatus)
                    return;

                _framesStatus = value;
                OnPropertyChanged(nameof(FramesStatus));
            }
        }
        #endregion

        #region Window size
        private const string OwnSize = "off", CustomSize = "custom";

        private bool _customSizePicked;

        public IReadOnlyList<KeyValuePair<string, string>> WindowSizes { get; } = new List<KeyValuePair<string, string>>
        {
            new(OwnSize, "Normal"),
            new("320x180", "Tiny (320 x 180)"),
            new("640x360", "Small (640 x 360)"),
            new("960x540", "Medium (960 x 540)"),
            new("1280x720", "Big (1280 x 720)"),
            new("960x720", "Old TV (960 x 720)"),
            new("1600x450", "Wide (1600 x 450)"),
            new(CustomSize, "Custom")
        };

        public string WindowSize
        {
            get
            {
                if (!Overlay.OwnWindowSize)
                    return OwnSize;

                string size = $"{Overlay.WindowWidth}x{Overlay.WindowHeight}";
                return !_customSizePicked && WindowSizes.Any(choice => choice.Key == size) ? size : CustomSize;
            }
            set
            {
                if (value is null || value == WindowSize)
                    return;

                _customSizePicked = value == CustomSize;
                Overlay.OwnWindowSize = value != OwnSize;

                if (value is not (OwnSize or CustomSize))
                    SetWindowSize(value);

                Commit(nameof(WindowSize));
                OnPropertyChanged(nameof(CustomWindowSize));
                OnPropertyChanged(nameof(CustomWindowSizeVisibility));
            }
        }

        public System.Windows.Visibility CustomWindowSizeVisibility => Shown(WindowSize == CustomSize);

        /// <summary>"640 x 360", or any two numbers with something in between.</summary>
        public string CustomWindowSize
        {
            get => $"{Overlay.WindowWidth} x {Overlay.WindowHeight}";
            set
            {
                string before = CustomWindowSize;

                if (SetWindowSize(value) && CustomWindowSize != before)
                    Commit(nameof(CustomWindowSize));

                OnPropertyChanged(nameof(CustomWindowSize));
            }
        }

        private static bool SetWindowSize(string text)
        {
            var numbers = Regex.Match(text, @"^\s*(\d{1,5})\D+(\d{1,5})\s*$");

            if (!numbers.Success)
                return false;

            Overlay.WindowWidth = Math.Clamp(int.Parse(numbers.Groups[1].Value, CultureInfo.InvariantCulture), Integrations.WindowSizer.Smallest, Integrations.WindowSizer.Widest);
            Overlay.WindowHeight = Math.Clamp(int.Parse(numbers.Groups[2].Value, CultureInfo.InvariantCulture), Integrations.WindowSizer.Smallest, Integrations.WindowSizer.Tallest);
            return true;
        }

        public IReadOnlyList<KeyValuePair<int, string>> StretchChoices { get; } = new List<KeyValuePair<int, string>>
        {
            new(0, "Off"),
            new(50, "Most FPS"),
            new(67, "Balanced"),
            new(80, "Sharper")
        };

        /// <summary>How sharp the stretched picture is, 0 when it's off.</summary>
        public int Stretch
        {
            get => !Overlay.StretchWindow ? 0 : StretchChoices.Skip(1).MinBy(choice => Math.Abs(choice.Key - Overlay.StretchSharpness)).Key;
            set
            {
                if (value == Stretch)
                    return;

                Overlay.StretchWindow = value != 0;

                if (value != 0)
                    Overlay.StretchSharpness = value;

                Commit(nameof(Stretch));
                OnPropertyChanged(nameof(StretchVisibility));
                OnPropertyChanged(nameof(CanPickWindowSize));
            }
        }

        public System.Windows.Visibility StretchVisibility => Shown(Overlay.StretchWindow);

        /// <summary>Stretching picks the size by itself.</summary>
        public bool CanPickWindowSize => !Overlay.StretchWindow;

        public int StretchView
        {
            get => Overlay.StretchView;
            set
            {
                if (value == Overlay.StretchView)
                    return;

                Overlay.StretchView = value;
                Commit(nameof(StretchView));
                OnPropertyChanged(nameof(StretchViewText));
            }
        }

        public string StretchViewText
        {
            get
            {
                // Roblox shows 70 degrees up and down unless the game says something else
                var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
                double Sides(double percent) => Math.Atan(Math.Tan(35 * Math.PI / 180) * screen.Width / screen.Height * percent / 100) * 360 / Math.PI;
                int normal = (int)Math.Round(Sides(100)), now = (int)Math.Round(Sides(StretchView));

                return StretchView switch
                {
                    100 => $"Normal, about {normal} degrees to the sides.",
                    > 100 => $"About {now} degrees to the sides, normal is {normal}. You see more, and things look thinner.",
                    _ => $"About {now} degrees to the sides, normal is {normal}. You see less, and things look wider."
                };
            }
        }

        private string _windowSizeStatus = "";

        /// <summary>Why the window doesn't have that size right now (in-game menu only).</summary>
        public string WindowSizeStatus
        {
            get => _windowSizeStatus;
            set
            {
                if (value == _windowSizeStatus)
                    return;

                _windowSizeStatus = value;
                OnPropertyChanged(nameof(WindowSizeStatus));
            }
        }
        #endregion

        /// <summary>The Controller page (in-game menu only).</summary>
        public ControllerOptionsViewModel Controller { get; } = new(inGame: true);

        public IEnumerable<OverlayMenuKey> MenuKeys { get; } = Enum.GetValues<OverlayMenuKey>();

        public OverlayMenuKey MenuKey
        {
            get => Overlay.MenuKey;
            set { Overlay.MenuKey = value; Commit(nameof(MenuKey)); }
        }

        /// <summary>Tap the menu key for the menu, hold it for the wheel. Off: the key opens the menu right away.</summary>
        public bool HoldForWheel
        {
            get => Overlay.HoldForWheel;
            set { Overlay.HoldForWheel = value; Commit(nameof(HoldForWheel)); }
        }

        public bool PotatoMode
        {
            get => App.Settings.Prop.PotatoMode;
            set
            {
                App.Settings.Prop.PotatoMode = value;

                // the Settings window saves fast flags with its Save button; the in-game menu has to do it now,
                // reloading first so flags changed elsewhere since launch aren't overwritten
                if (_saveImmediately)
                    App.FastFlags.Load(false);

                Bloxstrap.PotatoMode.SetFlags(value);

                if (_saveImmediately)
                    App.FastFlags.Save();

                Commit(nameof(PotatoMode));
            }
        }

        public bool PotatoCapFramerate
        {
            get => App.Settings.Prop.PotatoCapFramerate;
            set { App.Settings.Prop.PotatoCapFramerate = value; Commit(nameof(PotatoCapFramerate)); }
        }

        public IReadOnlyList<KeyValuePair<int, string>> FramerateCaps => RobloxUserSettings.FramerateCapChoices;

        /// <summary>The list entry: a preset, or "Custom" for any other number.</summary>
        public int FramerateCap
        {
            get => RobloxUserSettings.ChoiceFor(App.Settings.Prop.FramerateCap);
            set
            {
                App.Settings.Prop.FramerateCap = value == RobloxUserSettings.CustomFramerate ? App.Settings.Prop.CustomFramerateCap : value;
                Commit(nameof(FramerateCap));
                OnPropertyChanged(nameof(CustomFramerate));
                OnPropertyChanged(nameof(CustomFramerateVisibility));
            }
        }

        public System.Windows.Visibility CustomFramerateVisibility =>
            FramerateCap == RobloxUserSettings.CustomFramerate ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

        /// <summary>The typed-in number for "Custom".</summary>
        public string CustomFramerate
        {
            get => App.Settings.Prop.CustomFramerateCap.ToString(CultureInfo.InvariantCulture);
            set
            {
                if (RobloxUserSettings.ParseCustomFramerate(value) is int fps)
                {
                    App.Settings.Prop.CustomFramerateCap = fps;

                    if (FramerateCap == RobloxUserSettings.CustomFramerate)
                        App.Settings.Prop.FramerateCap = fps;

                    Commit(nameof(CustomFramerate));
                }

                // shows the clamped number (or the old one if it wasn't a number)
                OnPropertyChanged(nameof(CustomFramerate));
            }
        }

        public string RobloxFramerateCapText
        {
            get
            {
                int? current = RobloxUserSettings.ReadFramerateCap();
                string started = current switch
                {
                    null => "Roblox hasn't saved a frame rate cap yet.",
                    -1 => "Roblox's current cap: default (60 FPS).",
                    0 => "Roblox's current cap: uncapped.",
                    _ => $"Roblox's current cap: {current} FPS."
                };

                return started;
            }
        }

        /// <summary>Raised when the user asks to restart Roblox so the frame rate cap takes effect.</summary>
        public event EventHandler? ApplyNowRequested;

        #region Live FPS limit
        private static LiveFpsLimitSettings LiveLimitSettings => App.Settings.Prop.LiveFpsLimit;

        public IReadOnlyList<KeyValuePair<LiveFpsLimitMode, string>> LiveLimitModes { get; } = new List<KeyValuePair<LiveFpsLimitMode, string>>
        {
            new(LiveFpsLimitMode.Off, "Off"),
            new(LiveFpsLimitMode.Experimental, "Experimental")
        };

        public LiveFpsLimitMode LiveLimitMode
        {
            // anything that isn't experimental (like RivaTuner from a test build) shows as off
            get => LiveLimitSettings.Mode == LiveFpsLimitMode.Experimental ? LiveFpsLimitMode.Experimental : LiveFpsLimitMode.Off;
            set
            {
                if (value == LiveLimitMode)
                    return;

                LiveLimitSettings.Mode = value;
                Commit(nameof(LiveLimitMode));

                foreach (string name in new[] { nameof(LiveLimitBoxVisibility), nameof(ExperimentalNoteVisibility) })
                    OnPropertyChanged(name);
            }
        }

        public string LiveLimit
        {
            get => LiveLimitSettings.Limit.ToString(CultureInfo.InvariantCulture);
            set
            {
                if (RobloxUserSettings.ParseCustomFramerate(value) is int fps)
                {
                    LiveLimitSettings.Limit = fps;
                    Commit(nameof(LiveLimit));
                }

                OnPropertyChanged(nameof(LiveLimit));
            }
        }

        public System.Windows.Visibility LiveLimitBoxVisibility => Shown(LiveLimitMode == LiveFpsLimitMode.Experimental);

        public System.Windows.Visibility ExperimentalNoteVisibility => Shown(LiveLimitMode == LiveFpsLimitMode.Experimental);

        private string _liveLimitStatus = "";

        /// <summary>What the limiter is doing right now (in-game menu only).</summary>
        public string LiveLimitStatus
        {
            get => _liveLimitStatus;
            set
            {
                if (value == _liveLimitStatus)
                    return;

                _liveLimitStatus = value;
                OnPropertyChanged(nameof(LiveLimitStatus));
                OnPropertyChanged(nameof(LiveLimitStatusVisibility));
            }
        }

        public System.Windows.Visibility LiveLimitStatusVisibility => Shown(_liveLimitStatus != "");

        private static System.Windows.Visibility Shown(bool visible) => visible ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        #endregion

        public System.Windows.Input.ICommand ApplyNowCommand =>new CommunityToolkit.Mvvm.Input.RelayCommand(() => ApplyNowRequested?.Invoke(this, EventArgs.Empty));

        /// <summary>Raised when the user asks to move to the emptiest public server of the current game.</summary>
        public event EventHandler? SmallestServerRequested;

        public System.Windows.Input.ICommand SmallestServerCommand => new CommunityToolkit.Mvvm.Input.RelayCommand(() => SmallestServerRequested?.Invoke(this, EventArgs.Empty));

        private string _serverHopStatus = "";

        /// <summary>Shown under the hop button (searching, no servers found, ...).</summary>
        public string ServerHopStatus
        {
            get => _serverHopStatus;
            set { _serverHopStatus = value; OnPropertyChanged(nameof(ServerHopStatus)); }
        }

        /// <summary>Raised by "Rejoin this server".</summary>
        public event EventHandler? RejoinRequested;

        public System.Windows.Input.ICommand RejoinCommand => new CommunityToolkit.Mvvm.Input.RelayCommand(() => RejoinRequested?.Invoke(this, EventArgs.Empty));

        /// <summary>Raised when the user wants the Instances window.</summary>
        public event EventHandler? InstancesRequested;

        public System.Windows.Input.ICommand InstancesCommand => new CommunityToolkit.Mvvm.Input.RelayCommand(() => InstancesRequested?.Invoke(this, EventArgs.Empty));

        /// <summary>Raised when the user wants all their alts in this server.</summary>
        public event EventHandler? BringAltsRequested;

        public System.Windows.Input.ICommand BringAltsCommand => new CommunityToolkit.Mvvm.Input.RelayCommand(() => BringAltsRequested?.Invoke(this, EventArgs.Empty));

        private string _bringAltsStatus = "";

        public string BringAltsStatus
        {
            get => _bringAltsStatus;
            set { _bringAltsStatus = value; OnPropertyChanged(nameof(BringAltsStatus)); OnPropertyChanged(nameof(BringAltsStatusVisibility)); }
        }

        public System.Windows.Visibility BringAltsStatusVisibility => Shown(_bringAltsStatus != "");

        /// <summary>Raised by "Why am I lagging?".</summary>
        public event EventHandler? LagCheckRequested;

        public System.Windows.Input.ICommand LagCheckCommand => new CommunityToolkit.Mvvm.Input.RelayCommand(() => LagCheckRequested?.Invoke(this, EventArgs.Empty));

        /// <summary>Raised when the user toggles hiding the current game from Discord.</summary>
        public event EventHandler? DiscordHideRequested;

        public System.Windows.Input.ICommand DiscordHideCommand => new CommunityToolkit.Mvvm.Input.RelayCommand(() => DiscordHideRequested?.Invoke(this, EventArgs.Empty));

        private string _discordHideText = "Hide this game from Discord";

        public string DiscordHideText
        {
            get => _discordHideText;
            set { _discordHideText = value; OnPropertyChanged(nameof(DiscordHideText)); }
        }

        #region What the menu shows about the game
        private string _gameName = "", _gameDetail = "", _altsText = "";
        private string? _gameIcon;

        public string GameName { get => _gameName; set { _gameName = value; OnPropertyChanged(nameof(GameName)); } }

        public string GameDetail { get => _gameDetail; set { _gameDetail = value; OnPropertyChanged(nameof(GameDetail)); } }

        public string? GameIcon { get => _gameIcon; set { _gameIcon = value; OnPropertyChanged(nameof(GameIcon)); } }

        /// <summary>Which accounts "Bring my alts" brings.</summary>
        public string AltsText { get => _altsText; set { _altsText = value; OnPropertyChanged(nameof(AltsText)); } }

        /// <summary>A saved account in the menu; switching it on means it comes along with "Bring my alts".</summary>
        public class AltChoice
        {
            private readonly Accounts.SavedAccount _account;
            private readonly Action _changed;

            public AltChoice(Accounts.SavedAccount account, Action changed)
            {
                _account = account;
                _changed = changed;
            }

            public string Name => _account.Username;

            public bool Comes
            {
                get => _account.BringAlong;
                set
                {
                    _account.BringAlong = value;
                    Accounts.AccountStore.SetBringAlong(_account.UserId, value);
                    _changed();
                }
            }
        }

        public IReadOnlyList<AltChoice> Alts { get; private set; } = Array.Empty<AltChoice>();

        public System.Windows.Visibility AltsVisibility => Shown(Alts.Count > 0);

        /// <summary>Reads the saved accounts again, leaving out the one that's playing in this window.</summary>
        public void RefreshAlts(long playing)
        {
            var accounts = Accounts.AccountStore.Load().Where(account => account.UserId != playing).ToList();

            void Describe()
            {
                var coming = accounts.Where(account => account.BringAlong).Select(account => account.Username).ToList();

                AltsText = coming.Count switch
                {
                    0 when accounts.Count == 0 => "None saved yet, add them in the Instances window",
                    0 => "Nobody picked, choose who comes below",
                    1 => coming[0],
                    2 => $"{coming[0]} and {coming[1]}",
                    _ => $"{coming[0]}, {coming[1]} and {coming.Count - 2} more"
                };
            }

            Alts = accounts.Select(account => new AltChoice(account, Describe)).ToList();
            Describe();
            OnPropertyChanged(nameof(Alts));
            OnPropertyChanged(nameof(AltsVisibility));
        }
        #endregion

        /// <summary>
        /// Raised with true right before one of our own dialogs opens and false once it's closed. The in-game menu covers
        /// all of Roblox and stays on top, so it has to step aside or the dialog would be stuck behind it.
        /// </summary>
        public event EventHandler<bool>? DialogOpen;

        private T WithDialog<T>(Func<T> show)
        {
            DialogOpen?.Invoke(this, true);

            try { return show(); }
            finally { DialogOpen?.Invoke(this, false); }
        }

        /// <summary>Raised when something opens in another program (the macros folder).</summary>
        public event EventHandler? LeftMenu;

        #region Macros
        public System.Collections.ObjectModel.ObservableCollection<string> MacroNames { get; } = new(Integrations.Macros.MacroStore.ListNames());

        public string SelectedMacro
        {
            get => Overlay.SelectedMacro;
            set { Overlay.SelectedMacro = value ?? ""; Commit(nameof(SelectedMacro)); OnPropertyChanged(nameof(SelectedMacroDetails)); }
        }

        public string SelectedMacroDetails
        {
            get
            {
                var macro = String.IsNullOrEmpty(SelectedMacro) ? null : Integrations.Macros.MacroStore.Load(SelectedMacro);

                return macro is null
                    ? "No macro yet. In Roblox, press F6 to start recording and F6 again to stop."
                    : $"{macro.Steps.Count} inputs, {macro.Duration.TotalSeconds:0.0} seconds long. Press F7 in Roblox to play, F7 again to stop.";
            }
        }

        public IReadOnlyList<KeyValuePair<int, string>> MacroRunChoices { get; } = new List<KeyValuePair<int, string>>
        {
            new(1, "Once"), new(5, "5 times"), new(10, "10 times"), new(50, "50 times"), new(0, "Until stopped")
        };

        public int MacroRuns
        {
            get => Overlay.MacroRuns;
            set { Overlay.MacroRuns = value; Commit(nameof(MacroRuns)); }
        }

        public IReadOnlyList<KeyValuePair<double, string>> MacroSpeedChoices { get; } = new List<KeyValuePair<double, string>>
        {
            new(0.5, "0.5x"), new(1.0, "1x"), new(1.5, "1.5x"), new(2.0, "2x")
        };

        public double MacroSpeed
        {
            get => Overlay.MacroSpeed;
            set { Overlay.MacroSpeed = value; Commit(nameof(MacroSpeed)); }
        }

        public System.Windows.Input.ICommand DeleteMacroCommand => new CommunityToolkit.Mvvm.Input.RelayCommand(() =>
        {
            if (String.IsNullOrEmpty(SelectedMacro))
                return;

            var answer = WithDialog(() => Frontend.ShowMessageBox($"Delete \"{SelectedMacro}\"? This can't be undone.",
                System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxButton.YesNo));

            if (answer != System.Windows.MessageBoxResult.Yes)
                return;

            Integrations.Macros.MacroStore.Delete(SelectedMacro);
            RefreshMacros();
            SelectedMacro = MacroNames.FirstOrDefault() ?? "";
        });

        public System.Windows.Input.ICommand OpenMacroFolderCommand => new CommunityToolkit.Mvvm.Input.RelayCommand(() =>
        {
            Directory.CreateDirectory(Integrations.Macros.MacroStore.Directory);
            LeftMenu?.Invoke(this, EventArgs.Empty);
            Process.Start("explorer.exe", Integrations.Macros.MacroStore.Directory);
        });

        #region Smart macros
        public System.Collections.ObjectModel.ObservableCollection<string> SmartMacroNames { get; } = new(Integrations.Macros.SmartMacroStore.ListNames());

        public string SelectedSmartMacro
        {
            get => Overlay.SelectedSmartMacro;
            set { Overlay.SelectedSmartMacro = value ?? ""; Commit(nameof(SelectedSmartMacro)); OnPropertyChanged(nameof(SelectedSmartMacroDetails)); }
        }

        public string SelectedSmartMacroDetails
        {
            get
            {
                var smart = String.IsNullOrEmpty(SelectedSmartMacro) ? null : Integrations.Macros.SmartMacroStore.Load(SelectedSmartMacro);

                return smart is null
                    ? "None yet. New opens the editor: screenshot Roblox, mark what to watch for, then add rules."
                    : $"{smart.Detectors.Count} detectors, {smart.Rules.Count} rules. F8 in Roblox starts/stops it.";
            }
        }

        public System.Windows.Input.ICommand NewSmartMacroCommand => new CommunityToolkit.Mvvm.Input.RelayCommand(() => OpenSmartEditor(null));

        public System.Windows.Input.ICommand EditSmartMacroCommand => new CommunityToolkit.Mvvm.Input.RelayCommand(() =>
        {
            if (!String.IsNullOrEmpty(SelectedSmartMacro))
                OpenSmartEditor(SelectedSmartMacro);
        });

        public System.Windows.Input.ICommand DeleteSmartMacroCommand => new CommunityToolkit.Mvvm.Input.RelayCommand(() =>
        {
            if (String.IsNullOrEmpty(SelectedSmartMacro))
                return;

            var answer = WithDialog(() => Frontend.ShowMessageBox($"Delete the smart macro \"{SelectedSmartMacro}\"? This can't be undone.",
                System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxButton.YesNo));

            if (answer != System.Windows.MessageBoxResult.Yes)
                return;

            Integrations.Macros.SmartMacroStore.Delete(SelectedSmartMacro);
            RefreshSmartMacros();
            SelectedSmartMacro = SmartMacroNames.FirstOrDefault() ?? "";
        });

        private void OpenSmartEditor(string? name)
        {
            var editor = new Elements.Macros.SmartMacroEditorWindow(name);

            if (WithDialog(() => editor.ShowDialog()) == true && editor.SavedName is not null)
            {
                RefreshSmartMacros();
                SelectedSmartMacro = editor.SavedName;

                // the editor saves its own files; make sure the selection itself is kept even from the Settings window
                if (!_saveImmediately)
                    SaveOverlayOnly();
            }
        }

        public void RefreshSmartMacros()
        {
            var names = Integrations.Macros.SmartMacroStore.ListNames();

            if (!names.SequenceEqual(SmartMacroNames))
            {
                SmartMacroNames.Clear();

                foreach (string name in names)
                    SmartMacroNames.Add(name);
            }

            OnPropertyChanged(nameof(SelectedSmartMacro));
            OnPropertyChanged(nameof(SelectedSmartMacroDetails));
        }
        #endregion

        /// <summary>
        /// Something changed on disk (another Roblox window's overlay, the Settings window, a macro added or deleted):
        /// reload the macro lists and refresh every binding so this menu shows the same thing everywhere.
        /// </summary>
        public void RefreshFromDisk()
        {
            RefreshMacros();
            RefreshSmartMacros();
            Controller.Refresh();
            OnPropertyChanged(String.Empty); // empty name = all properties changed
        }

        /// <summary>Called by the overlay after a recording is saved.</summary>
        public void SelectMacro(string name)
        {
            RefreshMacros();
            SelectedMacro = name;
        }

        public void RefreshMacros()
        {
            var names = Integrations.Macros.MacroStore.ListNames();

            // leave the list alone if nothing changed, so an open dropdown isn't disturbed
            if (!names.SequenceEqual(MacroNames))
            {
                MacroNames.Clear();

                foreach (string name in names)
                    MacroNames.Add(name);
            }

            OnPropertyChanged(nameof(SelectedMacro));
            OnPropertyChanged(nameof(SelectedMacroDetails));
        }
        #endregion

        private void Commit(string propertyName)
        {
            if (_saveImmediately)
                SaveOverlayOnly();

            OnPropertyChanged(propertyName);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// The in-game menu runs in the long-lived watcher process, whose copy of the settings is from launch time.
        /// Reload from disk first and only write our fields, so changes made in the Settings window since aren't undone.
        /// </summary>
        private static void SaveOverlayOnly()
        {
            var overlay = App.Settings.Prop.Overlay;
            int framerateCap = App.Settings.Prop.FramerateCap;
            int customCap = App.Settings.Prop.CustomFramerateCap;
            var liveLimit = App.Settings.Prop.LiveFpsLimit;
            bool potato = App.Settings.Prop.PotatoMode;
            bool potatoCap = App.Settings.Prop.PotatoCapFramerate;

            App.Settings.Load(false);
            App.Settings.Prop.Overlay = overlay;
            App.Settings.Prop.FramerateCap = framerateCap;
            App.Settings.Prop.CustomFramerateCap = customCap;
            App.Settings.Prop.LiveFpsLimit = liveLimit;
            App.Settings.Prop.PotatoMode = potato;
            App.Settings.Prop.PotatoCapFramerate = potatoCap;
            App.Settings.Save();
        }
    }
}
