package cc.danya.vpn;

import java.util.function.BooleanSupplier;

final class PingMeasure {
    interface Request {
        long run(String url) throws Exception;
    }

    private PingMeasure() {}

    /** Положительное число — задержка, -1 — оба адреса не ответили, 0 — замер не завершён. */
    static long measure(Request request, String primary, String fallback, BooleanSupplier hasTime) {
        if (!hasTime.getAsBoolean()) return 0;
        long delay = tryAddress(request, primary);
        if (!hasTime.getAsBoolean()) return 0;
        if (delay > 0) return delay;

        delay = tryAddress(request, fallback);
        if (!hasTime.getAsBoolean()) return 0;
        return delay > 0 ? delay : -1;
    }

    private static long tryAddress(Request request, String url) {
        try {
            return request.run(url);
        } catch (Exception failed) {
            return -1;
        }
    }
}
