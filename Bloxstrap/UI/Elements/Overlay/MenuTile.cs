using System.Windows;
using System.Windows.Controls;

using Wpf.Ui.Common;

namespace Bloxstrap.UI.Elements.Overlay
{
    /// <summary>PSYstrap: a big button in the in-game menu, with an icon, a title and a line about what it does.</summary>
    public class MenuTile : Button
    {
        public static readonly DependencyProperty SymbolProperty = DependencyProperty.Register(nameof(Symbol), typeof(SymbolRegular), typeof(MenuTile), new PropertyMetadata(SymbolRegular.Empty));
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(MenuTile), new PropertyMetadata(""));
        public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(nameof(Detail), typeof(string), typeof(MenuTile), new PropertyMetadata(""));
        public static readonly DependencyProperty MainProperty = DependencyProperty.Register(nameof(Main), typeof(bool), typeof(MenuTile), new PropertyMetadata(false));

        public SymbolRegular Symbol { get => (SymbolRegular)GetValue(SymbolProperty); set => SetValue(SymbolProperty, value); }
        public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
        public string Detail { get => (string)GetValue(DetailProperty); set => SetValue(DetailProperty, value); }

        /// <summary>The main thing on its page: filled with green marker hatching.</summary>
        public bool Main { get => (bool)GetValue(MainProperty); set => SetValue(MainProperty, value); }
    }
}
