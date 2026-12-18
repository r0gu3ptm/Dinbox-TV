namespace SignalTV;

internal sealed record Show(string Title, int Minutes, string Description);
internal sealed record Channel(string Number, string Name, string Category, string Mark, string Colour, Show[] Shows,
    string? ServiceId = null, bool ParentalControl = false)
{
    internal string Key => ServiceId ?? "mock:" + Number;
}
internal sealed record Programme(Channel Channel, Show Show, DateTime Start, DateTime End,
    ArchiveEntry? Recording = null);
