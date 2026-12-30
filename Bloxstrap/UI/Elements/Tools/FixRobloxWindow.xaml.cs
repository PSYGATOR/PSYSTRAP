using Bloxstrap.UI.ViewModels.Tools;

namespace Bloxstrap.UI.Elements.Tools
{
    /// <summary>PSYstrap: closes Roblox, clears its cache and reinstalls it, with one button.</summary>
    public partial class FixRobloxWindow
    {
        public FixRobloxWindow()
        {
            var viewModel = new FixRobloxViewModel();
            DataContext = viewModel;
            InitializeComponent();

            Loaded += async (_, _) => await viewModel.CheckStatusAsync();

            // the install runs in its own window; closing this one halfway would only hide how it went
            Closing += (_, e) => e.Cancel = viewModel.Busy;
        }
    }
}
