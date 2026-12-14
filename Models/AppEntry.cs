using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace NetStealth.Models;

public sealed class AppEntry : INotifyPropertyChanged
{
    private bool _isBlocked;
    public required string Name { get; init; }
    public required string ExecutablePath { get; init; }
    public required string FileName { get; init; }
    public ImageSource? Icon { get; init; }
    public bool IsBlocked { get => _isBlocked; set { if (_isBlocked == value) return; _isBlocked = value; OnPropertyChanged(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
