namespace Bloxstrap.Models
{
    internal class WatcherData
    {
        public int ProcessId { get; set; }

        public string? LogFile { get; set; }

        public List<int>? AutoclosePids { get; set; }

        /// <summary>PSYstrap: started in a way that makes Roblox listen to controllers (see KeyboardController.LaunchArguments).</summary>
        public bool HearsControllers { get; set; }
    }
}
