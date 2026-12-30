using Bloxstrap.UI.ViewModels.Tools;

namespace Bloxstrap.UI.Elements.Tools
{
    /// <summary>
    /// PSYstrap: "Why am I lagging?". Sits on top without taking the focus, so Roblox keeps running the way it does while
    /// you play.
    /// </summary>
    public partial class LagCheckWindow
    {
        public LagCheckWindow(int robloxPid)
        {
            var viewModel = new LagCheckViewModel(robloxPid);
            DataContext = viewModel;
            InitializeComponent();

            Loaded += async (_, _) => await viewModel.RunAsync();
            Closed += (_, _) => viewModel.Stop();
        }
    }
}
