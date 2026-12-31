using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;

using CommunityToolkit.Mvvm.Input;

using Bloxstrap.Integrations;
using Bloxstrap.Integrations.Controller;
using Bloxstrap.Models.Persistable;

namespace Bloxstrap.UI.ViewModels.Overlay
{
    /// <summary>
    /// PSYstrap: the keyboard as a controller, for the in-game menu and the settings window. There's one setup for every game,
    /// and games can have their own. In a game this changes the one that game uses; in the settings window you pick one.
    /// </summary>
    public class ControllerOptionsViewModel : NotifyPropertyChangedViewModel
    {
        /// <summary>One button of the controller and the key for it.</summary>
        public class KeyRow : NotifyPropertyChangedViewModel
        {
            private readonly ControllerOptionsViewModel _owner;

            public KeyRow(PadInput input, string name, ControllerOptionsViewModel owner) => (Input, Name, _owner) = (input, name, owner);

            public PadInput Input { get; }

            public string Name { get; }

            /// <summary>Waiting for you to press the new key.</summary>
            public bool Listening { get; private set; }

            public string Key => KeyboardController.KeyFor(_owner.Setup, Input);

            public string Text => Listening ? "press a key" : Key == "" ? "none" : KeyRemapper.DisplayName(Key);

            public string Label => $"{Name}: {Text}"; // what screen readers say

            public void Refresh(bool listening)
            {
                Listening = listening;
                OnPropertyChanged(String.Empty);
            }
        }

        public record SetupChoice(long GameId, string Name)
        {
            public override string ToString() => Name;
        }

        private readonly bool _inGame;
        private KeyRow? _listening;
        private long _gameId, _placeId;
        private string _gameName = "";
        private long _editing; // settings window: whose setup is on the page, 0 = every game

        /// <param name="inGame">In the overlay's menu: saves straight away and follows the game you're in.</param>
        public ControllerOptionsViewModel(bool inGame)
        {
            _inGame = inGame;

            Rows = new List<KeyRow>
            {
                new(PadInput.LeftStickUp, "Walk forward", this), new(PadInput.RightStickUp, "Look up", this),
                new(PadInput.LeftStickDown, "Walk back", this), new(PadInput.RightStickDown, "Look down", this),
                new(PadInput.LeftStickLeft, "Walk left", this), new(PadInput.RightStickLeft, "Look left", this),
                new(PadInput.LeftStickRight, "Walk right", this), new(PadInput.RightStickRight, "Look right", this),
                new(PadInput.A, "A (jump)", this), new(PadInput.B, "B", this),
                new(PadInput.X, "X (use)", this), new(PadInput.Y, "Y", this),
                new(PadInput.LeftBumper, "Left bumper", this), new(PadInput.RightBumper, "Right bumper", this),
                new(PadInput.LeftTrigger, "Left trigger", this), new(PadInput.RightTrigger, "Right trigger", this),
                new(PadInput.LeftStickClick, "Left stick press", this), new(PadInput.RightStickClick, "Right stick press", this),
                new(PadInput.DPadUp, "D-pad up", this), new(PadInput.DPadDown, "D-pad down", this),
                new(PadInput.DPadLeft, "D-pad left", this), new(PadInput.DPadRight, "D-pad right", this),
                new(PadInput.Menu, "Menu button", this), new(PadInput.View, "View button", this)
            };

            RefreshSetups();
        }

        /// <summary>Raised after a change was saved, so it works right away.</summary>
        public event EventHandler? Changed;

        private static KeyboardControllerSettings Settings => App.Settings.Prop.Gameplay.KeyboardController;

        /// <summary>The one this page changes. Always looked up again: reloading the settings replaces all of them.</summary>
        private ControllerSetup Setup => _inGame ? Settings.For(_gameId) : Settings.Games.TryGetValue(_editing, out var game) ? game : Settings;

        #region Whose setup
        /// <summary>The game you're in, 0 if none.</summary>
        public void SetGame(long gameId, long placeId, string name)
        {
            if (gameId == _gameId && name == _gameName)
                return;

            (_gameId, _placeId, _gameName) = (gameId, placeId, name);

            // the name arrives a bit later than the game
            if (name != "" && Settings.Games.TryGetValue(gameId, out var saved) && saved.Name != name)
            {
                saved.Name = name;
                Save();
            }

            Refresh();
        }

        public Visibility InGameVisibility => _inGame ? Visibility.Visible : Visibility.Collapsed;

        public Visibility SettingsVisibility => _inGame ? Visibility.Collapsed : Visibility.Visible;

        public bool HasGame => _gameId != 0;

        public string OwnSetupTitle => !HasGame ? "Own setup for one game" : _gameName == "" ? "Own setup for this game" : $"Own setup for {_gameName}";

        public string OwnSetupDetail => !HasGame ? "Join a game first."
            : OwnSetup ? "Everything on this page is only for this game. It comes back by itself every time you join it."
            : "You're changing the setup for every game. Turn this on to save one just for this game.";

        public bool OwnSetup
        {
            get => Settings.Games.TryGetValue(_gameId, out var game) && game.Use;
            set
            {
                if (_gameId == 0)
                    return;

                if (Settings.Games.TryGetValue(_gameId, out var game))
                {
                    game.Use = value; // turned off it's kept, for when you want it back
                }
                else if (value)
                {
                    game = new GameControllerSetup { Name = _gameName, PlaceId = _placeId };
                    game.CopyFrom(Settings);
                    Settings.Games[_gameId] = game;
                }

                Commit(!value ? "Back to the setup for every game. The one for this game is kept." : "Saved. From now on this game has its own setup.");
            }
        }

        public ObservableCollection<SetupChoice> Setups { get; } = new();

        /// <summary>Settings window: the setup on the page.</summary>
        public SetupChoice? Selected
        {
            get => Setups.FirstOrDefault(s => s.GameId == _editing);
            set
            {
                if (value is null || value.GameId == _editing)
                    return;

                _editing = value.GameId;
                Status = "";
                Refresh();
            }
        }

        public bool CanDelete => !_inGame && _editing != 0;

        public ICommand DeleteCommand => new RelayCommand(() =>
        {
            if (!CanDelete)
                return;

            Settings.Games.Remove(_editing);
            _editing = 0;
            Commit("Deleted. That game uses the setup for every game again.");
        });

        /// <summary>The other setups, to copy the keys from.</summary>
        public ObservableCollection<SetupChoice> CopyChoices { get; } = new();

        public Visibility CopyVisibility => CopyChoices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        public SetupChoice? CopySource
        {
            get => null; // it's a list of things to do, nothing stays picked
            set
            {
                if (value is null)
                    return;

                // a moment later, the list doesn't listen while it's telling us
                Application.Current.Dispatcher.BeginInvoke(() => OnPropertyChanged(nameof(CopySource)));

                ControllerSetup? from = value.GameId == 0 ? Settings : Settings.Games.TryGetValue(value.GameId, out var game) ? game : null;

                if (from is null)
                    return;

                bool on = Setup.Enabled;
                Setup.CopyFrom(from);
                Setup.Enabled = on;
                Commit($"Copied from {value.Name}.");
            }
        }

        private void RefreshSetups()
        {
            long current = _inGame ? (OwnSetup ? _gameId : 0) : _editing;
            var all = new List<SetupChoice> { new(0, "Every game") };
            all.AddRange(Settings.Games.Select(g => new SetupChoice(g.Key, g.Value.Name == "" ? $"Game {g.Key}" : g.Value.Name)).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase));

            Fill(Setups, all);
            Fill(CopyChoices, all.Where(c => c.GameId != current).ToList());

            static void Fill(ObservableCollection<SetupChoice> list, List<SetupChoice> wanted)
            {
                if (list.SequenceEqual(wanted))
                    return; // so an open dropdown isn't disturbed

                list.Clear();
                wanted.ForEach(list.Add);
            }
        }
        #endregion

        #region Options
        public bool Enabled { get => Setup.Enabled; set { Setup.Enabled = value; Commit(""); } }

        public bool Mouse { get => Setup.Mouse; set { Setup.Mouse = value; Commit(""); } }

        public int MouseSpeed
        {
            get => Setup.MouseSpeed;
            set
            {
                if (value == Setup.MouseSpeed)
                    return;

                Setup.MouseSpeed = value;
                Commit("");
            }
        }

        /// <summary>Without the driver there's nothing to turn on (off always works).</summary>
        public bool Available => VirtualPad.DriverInstalled || Enabled;

        public Visibility DriverVisibility => VirtualPad.DriverInstalled ? Visibility.Collapsed : Visibility.Visible;

        public ICommand GetDriverCommand => new RelayCommand(() => Utilities.ShellExecute(VirtualPad.DriverPage));

        private string _working = "";

        /// <summary>What it's doing right now (in-game menu only).</summary>
        public string Working
        {
            get => _working;
            set
            {
                if (value == _working)
                    return;

                _working = value;
                OnPropertyChanged(nameof(Working));
                OnPropertyChanged(nameof(WorkingVisibility));
            }
        }

        public Visibility WorkingVisibility => _working == "" ? Visibility.Collapsed : Visibility.Visible;
        #endregion

        #region Keys
        public IReadOnlyList<KeyRow> Rows { get; }

        /// <summary>The next key pressed goes to a button.</summary>
        public bool Listening => _listening is not null;

        public ICommand ListenCommand => new RelayCommand<KeyRow>(row =>
        {
            var before = _listening;
            StopListening();

            // a second click on the same one stops it
            if (row is null || row == before)
                return;

            _listening = row;
            row.Refresh(listening: true);
            Status = $"Press the key you want for {row.Name}. Esc keeps the old one.";
        });

        public ICommand ClearCommand => new RelayCommand<KeyRow>(row =>
        {
            StopListening();

            if (row is null)
                return;

            Setup.Keys[row.Input.ToString()] = "";
            Commit($"{row.Name} has no key now.");
        });

        public ICommand ResetCommand => new RelayCommand(() =>
        {
            StopListening();
            Setup.Keys.Clear();
            Commit("Back to the normal keys.");
        });

        public void StopListening()
        {
            var row = _listening;
            _listening = null;
            row?.Refresh(listening: false);

            if (row is not null)
                Status = "";
        }

        /// <summary>A key was pressed while a button is waiting for one.</summary>
        public void Press(Key key)
        {
            if (_listening is not KeyRow row)
                return;

            if (key == Key.Escape)
            {
                StopListening();
                return;
            }

            string name = KeyRemapper.NameOf(key);

            if (KeyRemapper.Parse(name) is not { IsMouse: false } id)
                return;

            if (key is Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
            {
                Status = "Windows needs that one to switch windows. Press another key, or Esc.";
                return;
            }

            if (KeyboardController.IsReserved(id.Code))
            {
                Status = $"PSYstrap already uses {KeyRemapper.DisplayName(name)}. Press another key, or Esc.";
                return;
            }

            // one key can only be one button, so the other one loses it
            var taken = Rows.FirstOrDefault(r => r != row && KeyRemapper.Parse(r.Key) == id);

            if (taken is not null)
                Setup.Keys[taken.Input.ToString()] = "";

            Setup.Keys[row.Input.ToString()] = name;
            StopListening();
            Commit(taken is null ? $"{row.Name} is {KeyRemapper.DisplayName(name)} now." : $"{row.Name} is {KeyRemapper.DisplayName(name)} now. {taken.Name} had it, so that one has no key anymore.");
        }

        private string _status = "";

        /// <summary>What just happened, next to the keys.</summary>
        public string Status
        {
            get => _status;
            private set
            {
                _status = value;
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(Hint));
            }
        }

        /// <summary>Above the keys: how it works, or what just happened.</summary>
        public string Hint => _status == "" ? "Click a button, then press the key you want for it. Right click takes the key off." : _status;
        #endregion

        private void Commit(string status)
        {
            if (_inGame)
                Save();

            Status = status;
            Refresh();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// This process has had its copy of the settings since Roblox started, so only the controller part is written, into
        /// what's on the disk now. The settings window saves with its own button.
        /// </summary>
        private void Save()
        {
            if (!_inGame)
                return;

            var mine = Settings;
            App.Settings.Load(false);
            App.Settings.Prop.Gameplay.KeyboardController = mine;
            App.Settings.Save();
        }

        /// <summary>The settings or the game changed.</summary>
        public void Refresh()
        {
            RefreshSetups();
            OnPropertyChanged(String.Empty);

            foreach (var row in Rows)
                row.Refresh(row == _listening);
        }
    }
}
