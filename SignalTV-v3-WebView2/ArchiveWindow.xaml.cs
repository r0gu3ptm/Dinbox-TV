using System.Windows;
using System.Windows.Controls;

namespace SignalTV;

internal partial class ArchiveWindow : Window
{
    private readonly DinboxPortal portal;
    private ArchiveEntry[] entries = [];
    private int version;
    private bool loading;
    internal Channel? Station => Stations.SelectedItem as Channel;
    internal ArchiveEntry? Replay => Recordings.SelectedItem as ArchiveEntry;

    internal ArchiveWindow(Window owner, DinboxPortal portal, Channel[] channels, Channel selected)
    {
        InitializeComponent();
        Owner = owner;
        this.portal = portal;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Stations.ItemsSource = channels.Where(c => c.ServiceId != null && !c.ParentalControl).ToArray();
        Stations.SelectedItem = selected;
        if (Station == null) Stations.SelectedIndex = 0;
        Closed += (_, _) => version++;
    }

    private async void LoadChannel(object sender, SelectionChangedEventArgs e)
    {
        if (Station is not { } channel) return;
        int request = ++version;
        loading = true;
        Recordings.ItemsSource = null;
        Days.ItemsSource = null;
        Status.Text = $"Loading recordings for {channel.Name}…";
        Search.Clear();
        var result = await portal.ArchiveAsync(channel);
        if (request != version) return;
        entries = result ?? [];
        Days.ItemsSource = new[] { "All dates" }.Concat(entries.Select(t => t.Day).Distinct()).ToArray();
        Days.SelectedIndex = 0;
        loading = false;
        if (result == null)
        {
            Status.Text = "Dinbox couldn’t load this archive. Try another channel or reconnect.";
            return;
        }
        RefreshList();
    }

    private void Filter(object sender, RoutedEventArgs e)
    {
        if (Hint == null) return;
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!loading && Days.SelectedIndex >= 0) RefreshList();
    }

    private void RefreshList()
    {
        var rows = entries.Where(t => (Days.SelectedIndex == 0 || t.Day == Days.SelectedItem as string) &&
            t.Title.Contains(Search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToArray();
        Recordings.ItemsSource = rows;
        Status.Text = entries.Length == 0 ? "Dinbox lists no available recordings for this channel in the past seven days." :
            rows.Length == 0 ? "No matching recordings." : $"{rows.Length} recordings  ·  Local time  ·  Most recent first";
        if (rows.Length > 0)
        {
            Recordings.SelectedIndex = 0;
            Recordings.ScrollIntoView(rows[0]);
        }
    }

    private void SelectShow(object sender, SelectionChangedEventArgs e)
    {
        Watch.IsEnabled = Replay != null;
        TitleText.Text = Replay?.Title ?? "";
        Description.Text = Replay?.Description ?? "";
    }

    private void Play(object sender, RoutedEventArgs e)
    {
        if (Replay != null && Station != null && !loading) DialogResult = true;
    }
}
