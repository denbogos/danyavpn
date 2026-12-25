package cc.danya.vpn;

final class UpdateCheckState {
    private boolean running;
    private boolean manualRequested;
    private String result;

    synchronized boolean begin(boolean manual) {
        manualRequested |= manual;
        if (running) return false;
        running = true;
        return true;
    }

    synchronized void finish(String message, boolean announceAutomatically) {
        if (manualRequested || announceAutomatically) result = message;
        manualRequested = false;
        running = false;
    }

    synchronized String takeResult() {
        String message = result;
        result = null;
        return message;
    }
}
