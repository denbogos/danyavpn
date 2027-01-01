package cc.danya.vpn;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.net.VpnService;
import android.os.SystemClock;

/** Restore after package replacement or confirmed process loss. Android owns always-on startup. */
public final class AutoStart extends BroadcastReceiver {
    @Override public void onReceive(Context c, Intent i) {
        if (Intent.ACTION_MY_PACKAGE_REPLACED.equals(i.getAction())) restore(c,false);
    }

    static boolean eligible(long update,long installed,long now,long uptime,long handled,boolean wanted) {
        long age=now-update;
        return wanted && update>installed && update!=handled && age>=0 && age<=uptime && age<86400000L;
    }

    static void markConnected(Context c) {
        try {
            long key=c.getPackageManager().getPackageInfo(c.getPackageName(),0).lastUpdateTime;
            c.getSharedPreferences("danyavpn",Context.MODE_PRIVATE).edit().putLong("handledUpdate",key).apply();
        } catch(android.content.pm.PackageManager.NameNotFoundException ignored){}
    }

    static boolean memoryEligible(long death, long update, long now, long uptime, long handled, boolean wanted) {
        return wanted && death > update && death > handled && death <= now && now - death <= uptime;
    }

    // Only on a cold foreground return. No alarm, scheduled worker or polling.
    private static boolean exitChecked;
    private static void restoreMemoryLoss(Context c, SharedPreferences sp, long update) {
        if (exitChecked || android.os.Build.VERSION.SDK_INT < 30) return;
        exitChecked = true;
        Prefs p = new Prefs(c);
        if (!p.wasOn() || DanyaVpnService.state != DanyaVpnService.State.OFF || p.link().isEmpty()) return;
        android.app.ActivityManager am = c.getSystemService(android.app.ActivityManager.class);
        if (am == null) return;
        for (android.app.ApplicationExitInfo exit : am.getHistoricalProcessExitReasons(c.getPackageName(), 0, 12)) {
            if (!c.getPackageName().equals(exit.getProcessName())) continue;
            // Do not look past a newer force-stop, crash, update or user-initiated exit.
            if (exit.getReason() != android.app.ApplicationExitInfo.REASON_LOW_MEMORY) return;
            long death = exit.getTimestamp();
            if (!memoryEligible(death, update, System.currentTimeMillis(), SystemClock.elapsedRealtime(),
                    sp.getLong("memoryRestore",0), p.wasOn()) || VpnService.prepare(c) != null) return;
            if (sp.edit().putLong("memoryRestore", death).commit()) DanyaVpnService.start(c);
            return;
        }
    }

    static synchronized void restore(Context c,boolean foreground) {
        try {
            android.content.pm.PackageInfo info=c.getPackageManager().getPackageInfo(c.getPackageName(),0);
            long key=info.lastUpdateTime;
            SharedPreferences sp=c.getSharedPreferences("danyavpn",Context.MODE_PRIVATE);
            if(sp.getLong("handledUpdate",0)==key) {
                if (foreground) restoreMemoryLoss(c,sp,key);
                return;
            }
            Prefs p=new Prefs(c);
            if(!eligible(key,info.firstInstallTime,System.currentTimeMillis(),SystemClock.elapsedRealtime(),
                    sp.getLong("handledUpdate",0),p.wasOn()) || p.link().isEmpty()
                    || DanyaVpnService.state!=DanyaVpnService.State.OFF || VpnService.prepare(c)!=null) {
                sp.edit().putLong("handledUpdate",key).commit();
                return;
            }
            String attempt=foreground?"foregroundUpdate":"backgroundUpdate";
            if(sp.getLong(attempt,0)==key)return;
            if(!sp.edit().putLong(attempt,key).commit())return;
            DanyaVpnService.start(c);
        } catch(Exception e) {
            android.util.Log.w("DanyaVPN","Update restore skipped: "+e.getClass().getSimpleName());
        }
    }
}
