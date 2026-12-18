namespace SignalTV;

// Each tune owns its own clock. A reconnect never extends the one-minute deadline.
internal sealed class LiveRecovery(long started)
{
    internal long Started { get; } = started;
    private long lastProgress = started, retryAt = started, deadline, restoredUntil, lastRetry;
    private bool hasPlayed, interrupted;
    private long? stableSince;
    private int attempts, moving;
    internal int Attempts => attempts;
    internal string Message { get; private set; } = "";
    internal bool HoldPicture { get; private set; }
    internal bool Exhausted { get; private set; }

    // The portal can send another URL while the external decoder plays.
    // The VLC clock can also repeat a value between two polls.
    internal bool KeepNativeDecoder(long now, int state, bool advancing) =>
        state == 4 || (state == 3 && (advancing || (hasPlayed && now - lastProgress < 6000)));

    internal void DelayForPrompt(long duration)
    {
        lastProgress += duration;
        retryAt += duration;
        if (deadline > 0) deadline += duration;
    }

    internal bool Sample(long now, bool advanced, bool paused, bool failed, bool refreshing = false)
    {
        if ((paused || advanced) && !failed)
        {
            HoldPicture = Exhausted = false;
            lastProgress = now;
            if (paused)
            {
                moving = 0;
                stableSince = null;
            }
            else stableSince ??= now;
            if (!paused) hasPlayed = true;
            if (paused || ++moving >= 2)
            {
                if (paused) restoredUntil = 0;
                else if (interrupted) restoredUntil = now + 2500;
                interrupted = false;
                attempts = 0;
                // A brief burst of video between outages must not keep
                // restarting the overall retry budget.
                if (paused || now - stableSince >= 12000)
                {
                    deadline = 0;
                    retryAt = now;
                }
            }
            Message = attempts > 0 ? "Checking the signal…" :
                !paused && now < restoredUntil ? "Live TV is back" : "";
            return false;
        }
        // VLC can publish the same timestamp across several fast recovery
        // polls. A single duplicate is not a stall or a reason to refreeze.
        if (!failed && hasPlayed && !HoldPicture && now - lastProgress < 2000)
        {
            if (attempts == 0 && now >= restoredUntil) Message = "";
            return false;
        }
        moving = 0;
        stableSince = null;
        restoredUntil = 0;
        var idle = now - lastProgress;
        HoldPicture = hasPlayed && (failed || idle >= 2000 || attempts > 0);
        // A new stream cannot be authorized until the refreshed catalogue is
        // ready. Keep the picture and don't spend a retry during navigation.
        if (refreshing)
        {
            Message = HoldPicture ? "Refreshing Dinbox…" : "";
            return false;
        }
        if (deadline != 0 && now >= deadline)
        {
            Exhausted = true;
            Message = "Couldn’t reconnect. Retry this channel or choose another.";
            return false;
        }
        if (attempts == 0 && !failed && idle < (hasPlayed ? 6000 : 15000))
        {
            Message = idle < 2000 ? "" : "Buffering…";
            return false;
        }
        // A failed request can be retried quickly. Allow a new decoder to
        // fill its buffer before interrupting a tune that's still starting.
        bool retry = now >= retryAt;
        if (retry)
        {
            if (deadline == 0) deadline = now + 60000;
            if (attempts == 0) interrupted = hasPlayed;
            attempts++;
            lastRetry = now;
            retryAt = now + 8000;
        }
        else if (failed && attempts > 0) retryAt = Math.Min(retryAt, Math.Max(lastRetry + 3000, now + 500));
        long seconds = (Math.Min(retryAt, deadline) - now + 999) / 1000;
        string next = retryAt < deadline ? $"Next try in {seconds} s" : $"{seconds} s remaining";
        Message = attempts == 0 ? $"Waiting for a stable signal…\n{next}" :
            $"Reconnecting live TV…\nAttempt {attempts}   ·   {next}";
        return retry;
    }
}
