namespace SignalTV;

// The portal can report its main menu and catalogue in either order.
// A navigation may start later than Navigate(), leaving old callbacks queued.
internal sealed class LoginRefresh
{
    internal enum Action { Show, Reload, Wait }
    private enum Phase { Normal, Manual, Requested, Reconnecting }
    private Phase phase;

    internal bool Reconnecting => phase is Phase.Requested or Phase.Reconnecting;

    internal void ManualLoginShown()
    {
        if (phase == Phase.Normal) phase = Phase.Manual;
    }

    internal void NavigationStarted()
    {
        if (phase == Phase.Requested) phase = Phase.Reconnecting;
    }

    internal Action SignedIn(bool hasCatalogue)
    {
        if (phase == Phase.Manual)
        {
            phase = Phase.Requested;
            return Action.Reload;
        }
        if (phase == Phase.Requested || (phase == Phase.Reconnecting && !hasCatalogue))
            return Action.Wait;
        phase = Phase.Normal;
        return Action.Show;
    }
}
