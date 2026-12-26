using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace TiaSync.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name!);
        return true;
    }

    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Befehl für Schaltflächen; asynchrone Befehle sperren sich selbst, solange sie laufen.</summary>
public sealed class RelayCommand : ICommand
{
    private readonly Func<Task> _run;
    private readonly Func<bool>? _canRun;
    private bool _running;

    public RelayCommand(Func<Task> run, Func<bool>? canRun = null) { _run = run; _canRun = canRun; }
    public RelayCommand(Action run, Func<bool>? canRun = null) : this(() => { run(); return Task.CompletedTask; }, canRun) { }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => !_running && (_canRun?.Invoke() ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;
        _running = true;
        Refresh();
        try { await _run(); }
        finally { _running = false; Refresh(); }
    }

    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
