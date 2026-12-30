package cc.danya.vpn;

// Monotonic milliseconds. The caller serializes decisions on the UI thread.
final class FailoverPolicy {
    int failures;
    long nextChange;

    void reset() {
        nextChange = 0;
        networkChanged();
    }

    void networkChanged() {
        failures = 0;
    }

    boolean failed(long now) {
        failures = Math.min(2, failures + 1);
        return failures >= 2 && now >= nextChange;
    }

    void healthy() {
        failures = 0;
    }

    void restarted(long now) {
        failures = 0;
        nextChange = now + 60000;
    }
}
