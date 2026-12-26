using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using TiaSync.App.ViewModels;

namespace TiaSync.App;

public partial class MainWindow : Window, IUiServices
{
    private readonly MainViewModel _vm;

    public MainWindow() : this(load: true) { }

    public MainWindow(bool load)
    {
        InitializeComponent();
        _vm = new MainViewModel(this);
        DataContext = _vm;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.LogText))
                LogBox.CaretIndex = LogBox.Text?.Length ?? 0;
        };
        if (load) Opened += (_, _) => _vm.LoadDefault();
    }

    public MainViewModel ViewModel => _vm;

    private void OnCellClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: MatrixCell cell }) _vm.SelectCell(cell);
    }

    // ---------- IUiServices ----------

    private static readonly FilePickerFileType TiaProject = new("TIA-Portal-Projekt") { Patterns = new[] { "*.ap20", "*.ap21", "*.ap19" } };
    private static readonly FilePickerFileType Json = new("Anlagenliste") { Patterns = new[] { "*.json" } };

    public async Task<string?> PickProjectAsync(string title)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = false, FileTypeFilter = new[] { TiaProject },
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    public async Task<string?> PickConfigAsync(bool save)
    {
        if (save)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Anlagenliste speichern", SuggestedFileName = "anlagen.json", DefaultExtension = "json", FileTypeChoices = new[] { Json },
            });
            return file?.TryGetLocalPath();
        }
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Anlagenliste öffnen", AllowMultiple = false, FileTypeFilter = new[] { Json },
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    public void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { _vm.Log("Öffnen fehlgeschlagen: " + ex.Message); }
    }

    public Task<bool> ConfirmAsync(string title, string text, string yes)
    {
        var dialog = new Window
        {
            Title = title, Width = 760, Height = 520, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = true, ShowInTaskbar = false,
        };
        var yesButton = new Button { Content = yes, Classes = { "danger" }, MinWidth = 110 };
        var noButton = new Button { Content = "Abbrechen", MinWidth = 110, IsDefault = true, IsCancel = true };
        yesButton.Click += (_, _) => dialog.Close(true);
        noButton.Click += (_, _) => dialog.Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 10, 0, 0) };
        buttons.Children.Add(noButton);
        buttons.Children.Add(yesButton);
        var body = new TextBox
        {
            Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.NoWrap,
            FontFamily = new Avalonia.Media.FontFamily("Consolas, Cascadia Mono, Courier New, monospace"), FontSize = 12,
        };
        var panel = new DockPanel { Margin = new(14) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(body);
        dialog.Content = panel;
        return dialog.ShowDialog<bool>(this);
    }
}
