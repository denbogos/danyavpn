package cc.danya.vpn;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.net.Uri;
import android.os.Bundle;
import android.os.ParcelFileDescriptor;

import java.io.File;
import java.io.FileNotFoundException;
import java.io.FileOutputStream;
import java.util.List;

/** Отдаёт подписанному менеджеру только файлы его канала через активный сервер DanyaVPN. */
public final class ManagerUpdateProvider extends ContentProvider {
    private static final String CLIENT = "cc.danya.vpn.manager";
    private static final String PERMISSION = "cc.danya.vpn.permission.MANAGER_UPDATES";
    private static final String AUTHORITY = "cc.danya.vpn.manager-updates";

    @Override public boolean onCreate() { return true; }

    private void requireManager() {
        if (!BuildConfig.IS_PERSONAL) throw new SecurityException("Недоступно в публичной сборке");
        getContext().enforceCallingPermission(PERMISSION, "Доступен только DanyaVPN Manager");
        if (!CLIENT.equals(getCallingPackage())) throw new SecurityException("Неизвестное приложение");
    }

    static boolean isReleaseFile(String name) {
        return "version.json".equals(name)
            || (name != null && name.matches("DanyaVPN-Manager-[0-9]+\\.[0-9]+\\.[0-9]+-android\\.apk"));
    }

    @Override public Bundle call(String method, String arg, Bundle extras) {
        requireManager();
        if ("admin".equals(method) && arg != null && extras != null) {
            Bundle answer = new Bundle();
            try {
                answer.putString("reply", Updater.managerAdmin(arg, extras.getString("token", ""),
                        extras.getString("body")).toString());
            } catch (Exception error) {
                answer.putBoolean("hostkey", DanyaVpnService.activeUpdateCore() != null);
            }
            return answer;
        }
        if (!"status".equals(method)) throw new IllegalArgumentException("Неизвестная команда");
        Bundle answer = new Bundle();
        answer.putBoolean("hostkey", DanyaVpnService.activeUpdateCore() != null);
        return answer;
    }

    @Override public ParcelFileDescriptor openFile(Uri uri, String mode) throws FileNotFoundException {
        requireManager();
        List<String> parts = uri.getPathSegments();
        if (!"r".equals(mode) || !AUTHORITY.equals(uri.getAuthority()) || uri.getQuery() != null
            || uri.getFragment() != null || parts.size() != 1 || !isReleaseFile(parts.get(0))) {
            throw new FileNotFoundException("Файл не из канала менеджера");
        }
        File file = null;
        try {
            byte[] payload = Updater.getManagerRelease(parts.get(0));
            file = File.createTempFile("manager-release-", ".tmp", getContext().getCacheDir());
            try (FileOutputStream output = new FileOutputStream(file)) {
                output.write(payload);
            }
            return ParcelFileDescriptor.open(file, ParcelFileDescriptor.MODE_READ_ONLY);
        } catch (Exception error) {
            throw new FileNotFoundException("Не удалось получить файл через сервер DanyaVPN.");
        } finally {
            // Открытый дескриптор остаётся читаемым после удаления имени файла.
            if (file != null) file.delete();
        }
    }

    @Override public String getType(Uri uri) { return null; }
    @Override public Cursor query(Uri uri, String[] cols, String selection, String[] args, String order) {
        throw new UnsupportedOperationException();
    }
    @Override public Uri insert(Uri uri, ContentValues values) { throw new UnsupportedOperationException(); }
    @Override public int update(Uri uri, ContentValues values, String selection, String[] args) { throw new UnsupportedOperationException(); }
    @Override public int delete(Uri uri, String selection, String[] args) { throw new UnsupportedOperationException(); }
}
