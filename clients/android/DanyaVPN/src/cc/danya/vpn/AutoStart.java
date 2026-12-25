package cc.danya.vpn;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.net.VpnService;

/**
 * После обновления приложения — включить VPN обратно, если он был включён.
 * После перезагрузки телефона НЕ включаем: пользователь запускает сам.
 */
public final class AutoStart extends BroadcastReceiver {
    @Override
    public void onReceive(Context c, Intent i) {
        if (!Intent.ACTION_MY_PACKAGE_REPLACED.equals(i.getAction())) return;
        if (!new Prefs(c).wasOn()) return;
        if (VpnService.prepare(c) != null) return; // разрешение VPN отозвано — ждём пользователя
        DanyaVpnService.start(c);
    }
}
