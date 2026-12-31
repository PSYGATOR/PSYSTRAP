using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Bloxstrap.UI.ViewModels.Overlay;

namespace Bloxstrap.UI.Elements.Overlay
{
    public partial class ControllerOptionsControl : UserControl
    {
        public ControllerOptionsControl()
        {
            InitializeComponent();

            // the menu was closed or another page opened while a button was still waiting for its key
            IsVisibleChanged += (_, _) => { if (!IsVisible) Model?.StopListening(); };
        }

        private ControllerOptionsViewModel? Model => DataContext as ControllerOptionsViewModel;

        // Preview: before Tab, the arrows, Space and Esc do what they normally do in a window
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (Model is { Listening: true } model)
            {
                e.Handled = true;

                if (!e.IsRepeat)
                    model.Press(e.Key == Key.System ? e.SystemKey : e.Key); // Alt and F10 come as "System"
            }

            base.OnPreviewKeyDown(e);
        }

        private void Key_RightClick(object sender, MouseButtonEventArgs e)
        {
            Model?.ClearCommand.Execute(((FrameworkElement)sender).DataContext);
            e.Handled = true;
        }
    }
}
