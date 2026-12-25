package cc.danya.vpn;

final class PingReport {
    private PingReport() {}

    static String completed(String scope, int answered, int measured, int total, String time, boolean canSort) {
        if (measured == 0) return scope + " · нет результатов проверки";
        String summary = answered == 0 ? "проверка не прошла" : "ответили " + answered + " из " + measured;
        if (measured < total) summary += " · проверено " + measured + " из " + total;
        return scope + " · " + summary + " · " + time + (canSort ? " · нажмите, чтобы упорядочить" : "");
    }
}
