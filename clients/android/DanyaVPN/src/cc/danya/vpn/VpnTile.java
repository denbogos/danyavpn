package cc.danya.vpn;

import android.content.Intent;
import android.net.VpnService;
import android.service.quicksettings.Tile;
import android.service.quicksettings.TileService;

/** Плитка в шторке: включить/выключить одним касанием. */
public final class VpnTile extends TileService {
    private final Runnable update = this::update;

    @Override public void onStartListening() { DanyaVpnService.listeners.add(update); update(); }

    @Override public void onStopListening() { DanyaVpnService.listeners.remove(update); }

    @Override public void onClick() {
        DanyaVpnService.State st = DanyaVpnService.state;
        if (st == DanyaVpnService.State.ON || st == DanyaVpnService.State.CONNECTING || DanyaVpnService.killSwitchBlocking) {
            DanyaVpnService.stop(this);
        } else if (VpnService.prepare(this) == null) {
            DanyaVpnService.start(this);
        } else {
            // Разрешение VPN ещё не выдано — открываем приложение
            Intent i = new Intent(this, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            startActivityAndCollapse(i);
        }
    }

    private void update() {
        Tile t = getQsTile();
        if (t == null) return;
        DanyaVpnService.State st = DanyaVpnService.state;
        boolean ksBlock = st == DanyaVpnService.State.ERROR && DanyaVpnService.killSwitchBlocking;
        t.setState(st == DanyaVpnService.State.ON || ksBlock ? Tile.STATE_ACTIVE : Tile.STATE_INACTIVE);
        t.setLabel("DanyaVPN");
        if (android.os.Build.VERSION.SDK_INT >= 29)
            t.setSubtitle(st == DanyaVpnService.State.ON ? DanyaVpnService.healthTitle()
                    : st == DanyaVpnService.State.CONNECTING ? "Подключаюсь…"
                    : ksBlock ? "Kill Switch · блокировка"
                    : st == DanyaVpnService.State.ERROR ? "Ошибка" : "Выключен");
        t.updateTile();
    }
}
