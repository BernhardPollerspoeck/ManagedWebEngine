using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ManagedWebEngine.Host.DevTools;

/// <summary>A model a view binds to: it raises <see cref="PropertyChanged"/> when a property changes.</summary>
public abstract class ObservableModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raises <see cref="PropertyChanged"/>; an empty name means "everything may have changed".</summary>
    protected void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Notify(name);
        return true;
    }
}
