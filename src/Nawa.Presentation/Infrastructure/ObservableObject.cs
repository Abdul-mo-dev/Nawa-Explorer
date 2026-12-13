using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Nawa.Presentation.Infrastructure;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(property);
        return true;
    }
    public void Raise([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));
    protected void RaiseAll() => PropertyChanged?.Invoke(this, new(null));
}

public static class ObservableCollections
{
    public static void ReplaceWith<T>(this System.Collections.ObjectModel.ObservableCollection<T> target, IEnumerable<T> values)
    {
        var snapshot = values.ToArray();
        target.Clear();
        foreach (var item in snapshot) target.Add(item);
    }
}
