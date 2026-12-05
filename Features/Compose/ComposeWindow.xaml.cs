using System.Windows;
using NtfyDesktop.Features.Settings;
using Wpf.Ui.Controls;

namespace NtfyDesktop.Features.Compose;

public partial class ComposeWindow : FluentWindow
{
    private readonly ComposeViewModel _vm;

    public ComposeWindow(AppSettings settings, PublishClient client)
    {
        InitializeComponent();
        _vm = new ComposeViewModel(settings, client);
        DataContext = _vm;
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

    private async void OnSendClicked(object sender, RoutedEventArgs e) =>
        await _vm.SendCommand.ExecuteAsync(null);
}
