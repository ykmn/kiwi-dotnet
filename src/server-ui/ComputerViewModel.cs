using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace Kiwi.Server.UI;

internal sealed class ComputerViewModel(string name, string wire) : INotifyPropertyChanged
{
    public string Name { get; } = name;
    public string Wire { get; private set; } = wire;
    public void UpdateWire(string value) => Wire = value;
    private bool online;
    private bool recording;
    private bool animationsEnabled = SystemParameters.ClientAreaAnimation;
    public Brush ConnectionBrush => online ? Brushes.Goldenrod : SystemColors.GrayTextBrush;
    public Brush RecordingBrush => online && recording ? Brushes.ForestGreen : SystemColors.GrayTextBrush;
    public bool PulseEnabled => online && recording && animationsEnabled;
    public string ConnectionText => online ? "Агент на связи" : "Нет свежих данных от агента";
    public string RecordingText => !online ? "Состояние записи неизвестно" : recording ? "Запись идёт" : "Запись не идёт";
    public string AccessibleStatus => Name + ": " + ConnectionText + "; " + RecordingText;
    public event PropertyChangedEventHandler PropertyChanged;

    public void SetStatus(bool connected, bool active)
    {
        bool animation = SystemParameters.ClientAreaAnimation;
        if (online == connected && recording == active && animationsEnabled == animation) return;
        online = connected;
        recording = active;
        animationsEnabled = animation;
        foreach (string property in new[] { nameof(ConnectionBrush), nameof(RecordingBrush), nameof(PulseEnabled), nameof(ConnectionText), nameof(RecordingText), nameof(AccessibleStatus) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
