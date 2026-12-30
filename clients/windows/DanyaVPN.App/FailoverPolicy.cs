namespace DanyaVPN;

// Monotonic milliseconds. The caller serializes decisions on the UI thread.
internal sealed class FailoverPolicy {
    internal bool backup, retried;
    internal int failures, confirmations;
    internal long nextChange, nextSample;

    internal void reset() {
        backup = retried = false;
        nextChange = nextSample = 0;
        networkChanged();
    }

    internal void networkChanged() {
        failures = confirmations = 0;
    }

    internal bool failed(long now) {
        if (!backup) confirmations = 0;
        failures = Math.Min(2, failures + 1);
        return failures >= 2 && now >= nextChange;
    }

    internal void healthy() {
        failures = 0;
        retried = false;
    }

    internal void restarted(long now) {
        failures = 0;
        retried = true;
        nextChange = now + 60000;
    }

    internal void switched(bool useBackup, long now) {
        backup = useBackup;
        retried = false;
        networkChanged();
        nextChange = now + 180000;
        nextSample = now + 60000;
    }

    internal bool sample(bool ok, long now) {
        if (!backup || now < nextSample) return false;
        nextSample = now + 60000;
        confirmations = ok ? confirmations + 1 : 0;
        return confirmations >= 3 && now >= nextChange;
    }
}
