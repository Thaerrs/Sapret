using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Zapret.ViewModels;

namespace Zapret.Views;

public partial class MainWindow : Window
{
    public bool AllowClose { get; set; } = false;

    public MainWindow()
    {
        InitializeComponent();
    }

    private async void SelectArchive_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Выберите архив со сборкой Zapret",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Архивы Zapret")
                {
                    Patterns = new[] { "*.zip", "*.rar", "*.7z" }
                }
            }
        });

        var file = files.FirstOrDefault();
        if (file != null && DataContext is MainViewModel vm)
        {
            var path = file.Path.LocalPath;
            vm.SelectedArchivePath = path;
            vm.SelectedArchiveName = Path.GetFileName(path);
            vm.SettingsStatus = "Архив выбран. Нажмите «Установить».";
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!AllowClose && DataContext is MainViewModel vm && vm.MinimizeToTrayEnabled)
        {
            e.Cancel = true;
            ShowInTaskbar = false;
            Hide();
            return;
        }

        if (DataContext is MainViewModel viewModel)
        {
            viewModel.FullShutdown();
        }

        base.OnClosing(e);
    }
}
