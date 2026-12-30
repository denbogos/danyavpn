namespace DanyaVPN;

// Monotonic milliseconds. The caller serializes decisions on the UI thread.
internal sealed class FailoverPolicy {
    internal int failures;
    internal long nextChange;

    internal void reset() {
        nextChange = 0;
        networkChanged();
    }

    internal void networkChanged() {
        failures = 0;
    }

    internal bool failed(long now) {
        failures = Math.Min(2, failures + 1);
        return failures >= 2 && now >= nextChange;
    }

    internal void healthy() {
        failures = 0;
    }

    internal void restarted(long now) {
        failures = 0;
        nextChange = now + 60000;
    }
}
