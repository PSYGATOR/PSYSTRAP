namespace Bloxstrap.Models.Persistable
{
    /// <summary>
    /// PSYstrap in-game overlay ("mod menu"). Stored inside Settings.json under "Overlay".
    /// </summary>
    public class OverlaySettings
    {
        public bool Enabled { get; set; } = true;

        public OverlayMenuKey MenuKey { get; set; } = OverlayMenuKey.Insert;

        /// <summary>Holding the menu key opens the quick wheel; a tap opens the full menu.</summary>
        public bool HoldForWheel { get; set; } = true;

        /// <summary>The shader drawn over Roblox.</summary>
        public ShaderLook Shader { get; set; } = ShaderLook.None;

        /// <summary>Draws extra frames between the real ones, up to what the screen can show.</summary>
        public bool MakeFrames { get; set; } = false;

        /// <summary>PSYstrap keeps the Roblox window at the size below.</summary>
        public bool OwnWindowSize { get; set; } = false;

        /// <summary>Of the picture, without the title bar.</summary>
        public int WindowWidth { get; set; } = 640;

        public int WindowHeight { get; set; } = 360;

        /// <summary>PSYstrap picks a small window and stretches it over the whole screen. Goes over the size above.</summary>
        public bool StretchWindow { get; set; } = false;

        /// <summary>Percent of the screen's width and height that Roblox really draws.</summary>
        public int StretchSharpness { get; set; } = 67;

        /// <summary>Percent of the normal width you see to the sides. Over 100 shows more.</summary>
        public int StretchView { get; set; } = 100;

        public OverlayCorner Corner { get; set; } = OverlayCorner.BottomLeft;

        public bool ShowFramerate { get; set; } = true;

        public bool ShowClicksPerSecond { get; set; } = true;

        public bool ShowMemory { get; set; } = false;

        public bool ShowSessionTime { get; set; } = true;

        public bool ShowClock { get; set; } = false;

        /// <summary>Server region and player count (region needs "Query server location").</summary>
        public bool ShowServer { get; set; } = false;

        /// <summary>Time played in this game today.</summary>
        public bool ShowPlaytime { get; set; } = false;

        // macros: F6 records, F7 plays the selected one
        public string SelectedMacro { get; set; } = "";

        /// <summary>How many times F7 plays the macro; 0 = until stopped.</summary>
        public int MacroRuns { get; set; } = 1;

        public double MacroSpeed { get; set; } = 1.0;

        /// <summary>Smart macro F8 starts/stops.</summary>
        public string SelectedSmartMacro { get; set; } = "";
    }
}
