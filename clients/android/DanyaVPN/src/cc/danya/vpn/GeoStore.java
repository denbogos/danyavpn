package cc.danya.vpn;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.StandardCopyOption;
import java.util.List;
import java.util.UUID;

final class GeoStore {
    static final String[] FILES = {"geoip.dat", "geosite.dat"};
    private static final String ACTIVE = "geo-active";
    enum Source { APK, HOSTKEY, RUNETFREEDOM, LOYALSOLDIER, CUSTOM }

    interface AssetSource {
        InputStream open(String name) throws IOException;
    }

    private static final class Pair {
        final File directory;
        final String version;

        Pair(File directory, String version) {
            this.directory = directory;
            this.version = version;
        }
    }

    private GeoStore() {}

    private static boolean complete(File directory) {
        for (String name : FILES) {
            File file = new File(directory, name);
            if (!file.isFile() || file.length() == 0) return false;
        }
        return true;
    }

    private static Pair active(File root) throws IOException {
        File pointer = new File(root, ACTIVE);
        if (!pointer.isFile() || pointer.length() > 256) return null;
        List<String> lines;
        try {
            lines = Files.readAllLines(pointer.toPath(), StandardCharsets.UTF_8);
        } catch (java.nio.charset.MalformedInputException | java.nio.file.NoSuchFileException invalid) {
            return null;
        }
        if (lines.size() != 2 || !lines.get(0).matches("geo-[0-9a-f-]{36}") ||
                !validVersion(lines.get(1))) return null;
        File directory = new File(root, lines.get(0));
        return complete(directory) ? new Pair(directory, lines.get(1)) : null;
    }

    private static boolean validVersion(String version) {
        return version.matches("server-([0-9]{12}|[0-9a-f]{64})|apk-[0-9]+|(rf|ls|custom)-[0-9a-f]{16,64}");
    }

    static synchronized boolean hasServerPair(File root, String version) throws IOException {
        Pair pair = active(root);
        return pair != null && pair.version.equals("server-" + version);
    }

    static synchronized boolean hasVersion(File root, String version) throws IOException {
        Pair pair = active(root);
        return pair != null && pair.version.equals(version);
    }

    static synchronized boolean isRunetfreedomActive(File root) {
        try {
            Pair pair = active(root);
            return pair != null && pair.version.startsWith("rf-");
        } catch (IOException ignored) {
            return false;
        }
    }

    private static boolean isExternalVersion(String version) {
        return version.startsWith("server-") || version.startsWith("rf-")
                || version.startsWith("ls-") || version.startsWith("custom-");
    }

    static synchronized Source source(File root, String legacyServerVersion) throws IOException {
        Pair pair = active(root);
        if (pair != null) {
            if (pair.version.startsWith("rf-")) return Source.RUNETFREEDOM;
            if (pair.version.startsWith("ls-")) return Source.LOYALSOLDIER;
            if (pair.version.startsWith("custom-")) return Source.CUSTOM;
            if (pair.version.startsWith("server-")) return Source.HOSTKEY;
            return Source.APK;
        }
        return !legacyServerVersion.isEmpty() && complete(root) ? Source.HOSTKEY : Source.APK;
    }

    static File stage(File root) throws IOException {
        Files.createDirectories(root.toPath());
        File pair = new File(root, "geo-" + UUID.randomUUID());
        Files.createDirectory(pair.toPath());
        return pair;
    }

    static synchronized void activate(File root, File pair, String version) throws IOException {
        if (!root.equals(pair.getParentFile()) || !pair.getName().matches("geo-[0-9a-f-]{36}") ||
                !validVersion(version) || !complete(pair)) {
            throw new IOException("Комплект баз неполный или имеет неверную версию");
        }

        File pending = File.createTempFile("geo-pointer-", ".tmp", root);
        try {
            try (FileOutputStream out = new FileOutputStream(pending)) {
                out.write((pair.getName() + "\n" + version + "\n").getBytes(StandardCharsets.UTF_8));
                out.getFD().sync();
            }
            Files.move(pending.toPath(), new File(root, ACTIVE).toPath(),
                    StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
            pruneOld(root, pair, 2);
        } finally {
            pending.delete();
        }
    }

    private static void pruneOld(File root, File activeDir, int keep) {
        File[] children = root.listFiles();
        if (children == null) return;
        java.util.List<File> dirs = new java.util.ArrayList<>();
        for (File f : children) {
            if (f.isDirectory() && f.getName().matches("geo-[0-9a-f-]{36}")) dirs.add(f);
        }
        java.util.Collections.sort(dirs, (a, b) -> Long.compare(b.lastModified(), a.lastModified()));
        java.util.Set<String> kept = new java.util.HashSet<>();
        kept.add(activeDir.getName());
        for (File d : dirs) {
            if (kept.size() >= keep) break;
            kept.add(d.getName());
        }
        for (File d : dirs) {
            if (!kept.contains(d.getName())) discard(d);
        }
    }

    static void discard(File pair) {
        for (String name : FILES) new File(pair, name).delete();
        pair.delete();
    }

    static synchronized File prepare(File root, long apkVersion, String legacyServerVersion,
                                     AssetSource source) throws IOException {
        String version = "apk-" + apkVersion;
        Pair active = active(root);
        if (active != null && (isExternalVersion(active.version) || active.version.equals(version))) {
            return active.directory;
        }
        if (active == null && complete(root) &&
                (!legacyServerVersion.isEmpty() || new File(root, "stamp-" + apkVersion).isFile())) {
            return root;
        }

        File pair = stage(root);
        boolean committed = false;
        try {
            byte[] buffer = new byte[1 << 16];
            for (String name : FILES) {
                try (InputStream in = source.open(name);
                     FileOutputStream out = new FileOutputStream(new File(pair, name))) {
                    int count;
                    while ((count = in.read(buffer)) != -1) out.write(buffer, 0, count);
                    out.getFD().sync();
                }
            }
            activate(root, pair, version);
            committed = true;
            return pair;
        } finally {
            if (!committed) discard(pair);
        }
    }
}
