using System.Globalization;
using System.Windows;
using NtfyDesktop.Domain;
using NtfyDesktop.Features.Notifications;
using NtfyDesktop.Features.Settings;
using Wpf.Ui.Controls;

namespace NtfyDesktop.Features.Topics.Dialogs;

public partial class TopicEditorDialog : FluentWindow
{
    private readonly TopicEditorViewModel _vm;

    public TopicSettings? Result { get; private set; }

    public TopicEditorDialog(TopicSettings? existing, IReadOnlyList<ServerConfig> servers, Guid defaultServerId,
        IReadOnlyList<string> groups, string? initialName = null, Guid? initialServerId = null)
    {
        InitializeComponent();
        _vm = TopicEditorViewModel.FromTopic(existing, servers, defaultServerId, groups);
        if (initialServerId is { } serverId)
            _vm.SelectedServer = _vm.AvailableServers.FirstOrDefault(s => s.Id == serverId);
        if (!string.IsNullOrEmpty(initialName)) _vm.Name = initialName;
        DataContext = _vm;
        Title = existing is null ? "Add topic" : "Edit topic";

        StartBox.Text = _vm.ActiveHoursStart.ToString("HH:mm", CultureInfo.InvariantCulture);
        EndBox.Text   = _vm.ActiveHoursEnd.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private void OnPreviewSoundClicked(object sender, RoutedEventArgs e) =>
        TopicMedia.Play(_vm.SelectedSound);

    private void OnCustomSoundClicked(object sender, RoutedEventArgs e) => ImportMedia(sound: true);

    private void OnCustomIconClicked(object sender, RoutedEventArgs e) => ImportMedia(sound: false);

    private void ImportMedia(bool sound)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = sound ? "Sounds (*.wav)|*.wav" : "Images (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var choice = TopicMedia.Import(dialog.FileName, sound);
            var label = System.IO.Path.GetFileName(dialog.FileName);

            if (sound)
            {
                _vm.SoundChoices.Add(new MediaChoice(label, choice));
                _vm.SelectedSound = choice;
            }
            else
            {
                _vm.IconChoices.Add(new MediaChoice(label, choice));
                _vm.SelectedIcon = choice;
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "Import failed");
        }
    }

    private void OnCancelClicked(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnSaveClicked(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_vm.Name))
        {
            System.Windows.MessageBox.Show(this, "Topic name is required.", "Validation",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }

        if (_vm.SelectedServer is null)
        {
            System.Windows.MessageBox.Show(this, "Select a server for this topic.", "Validation",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }

        if (TimeOnly.TryParseExact(StartBox.Text, "HH:mm", out var start))
            _vm.ActiveHoursStart = start;
        if (TimeOnly.TryParseExact(EndBox.Text, "HH:mm", out var end))
            _vm.ActiveHoursEnd = end;

        Result = _vm.ToTopic();
        DialogResult = true;
        Close();
    }
}
