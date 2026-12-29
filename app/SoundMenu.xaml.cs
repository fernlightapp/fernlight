// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fernlight;

public partial class SoundMenu : UserControl
{
    public SoundMenu() => InitializeComponent();

    async void Speaker_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Speaker { Chosen: false } speaker } && DataContext is Sound sound) await sound.ChooseAsync(speaker);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Volume.Value += Math.Sign(e.Delta) * 5;
        e.Handled = true;
    }
}
