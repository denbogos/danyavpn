package cc.danya.vpn;

// Monotonic milliseconds. The caller serializes decisions on the UI thread.
final class FailoverPolicy {
    boolean backup, retried;
    int failures, confirmations;
    long nextChange, nextSample;

    void reset() {
        backup = retried = false;
        nextChange = nextSample = 0;
        networkChanged();
    }

    void networkChanged() {
        failures = confirmations = 0;
    }

    boolean failed(long now) {
        if (!backup) confirmations = 0;
        failures = Math.min(2, failures + 1);
        return failures >= 2 && now >= nextChange;
    }

    void healthy() {
        failures = 0;
        retried = false;
    }

    void restarted(long now) {
        failures = 0;
        retried = true;
        nextChange = now + 60000;
    }

    void switched(boolean useBackup, long now) {
        backup = useBackup;
        retried = false;
        networkChanged();
        nextChange = now + 180000;
        nextSample = now + 60000;
    }

    boolean sample(boolean ok, long now) {
        if (!backup || now < nextSample) return false;
        nextSample = now + 60000;
        confirmations = ok ? confirmations + 1 : 0;
        return confirmations >= 3 && now >= nextChange;
    }
}
