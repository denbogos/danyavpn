package cc.danya.vpn;

import android.Manifest;
import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.ImageFormat;
import android.graphics.Matrix;
import android.graphics.Paint;
import android.graphics.RectF;
import android.graphics.SurfaceTexture;
import android.hardware.camera2.CameraCaptureSession;
import android.hardware.camera2.CameraCharacteristics;
import android.hardware.camera2.CameraDevice;
import android.hardware.camera2.CameraManager;
import android.hardware.camera2.CaptureRequest;
import android.media.Image;
import android.media.ImageReader;
import android.os.Bundle;
import android.os.Handler;
import android.os.HandlerThread;
import android.view.Gravity;
import android.view.Surface;
import android.view.TextureView;
import android.view.View;
import android.widget.FrameLayout;
import android.widget.TextView;
import android.widget.Toast;

import com.google.zxing.BinaryBitmap;
import com.google.zxing.PlanarYUVLuminanceSource;
import com.google.zxing.Result;
import com.google.zxing.common.HybridBinarizer;
import com.google.zxing.qrcode.QRCodeReader;

import java.nio.ByteBuffer;
import java.util.Arrays;

/** Сканер QR-кода ссылки сервера или подписки. Камера включена только пока открыт этот экран. */
public final class QrActivity extends Activity {
    static final String EXTRA_TEXT = "text";
    private static final int W = 1280, H = 720;

    private TextureView preview;
    private HandlerThread thread;
    private Handler bg;
    private CameraDevice camera;
    private CameraCaptureSession session;
    private ImageReader reader;
    private final QRCodeReader qr = new QRCodeReader();
    private volatile boolean done;

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        FrameLayout root = new FrameLayout(this);
        root.setBackgroundColor(Color.BLACK);
        preview = new TextureView(this);
        root.addView(preview);
        root.addView(new Frame(this));
        TextView hint = new TextView(this);
        hint.setText("Наведите камеру на QR-код сервера или подписки");
        hint.setTextColor(Color.WHITE);
        hint.setTextSize(15);
        hint.setGravity(Gravity.CENTER);
        FrameLayout.LayoutParams hp = new FrameLayout.LayoutParams(-1, -2, Gravity.BOTTOM);
        hp.bottomMargin = (int) (64 * getResources().getDisplayMetrics().density);
        root.addView(hint, hp);
        setContentView(root);
        getWindow().setStatusBarColor(Color.BLACK);
        getWindow().setNavigationBarColor(Color.BLACK);
    }

    @Override protected void onResume() {
        super.onResume();
        if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[]{Manifest.permission.CAMERA}, 1);
            return;
        }
        start();
    }

    @Override public void onRequestPermissionsResult(int req, String[] p, int[] r) {
        if (r.length > 0 && r[0] == PackageManager.PERMISSION_GRANTED) start();
        else { Toast.makeText(this, "Без доступа к камере QR не прочитать", Toast.LENGTH_LONG).show(); finish(); }
    }

    @Override protected void onPause() { stop(); super.onPause(); }

    private void start() {
        if (thread != null) return;
        thread = new HandlerThread("danya-qr");
        thread.start();
        bg = new Handler(thread.getLooper());
        if (preview.isAvailable()) open();
        else preview.setSurfaceTextureListener(new TextureView.SurfaceTextureListener() {
            @Override public void onSurfaceTextureAvailable(SurfaceTexture s, int w, int h) { open(); }
            @Override public void onSurfaceTextureSizeChanged(SurfaceTexture s, int w, int h) { }
            @Override public boolean onSurfaceTextureDestroyed(SurfaceTexture s) { return true; }
            @Override public void onSurfaceTextureUpdated(SurfaceTexture s) { }
        });
    }

    private void open() {
        try {
            CameraManager cm = getSystemService(CameraManager.class);
            String id = null;
            for (String c : cm.getCameraIdList()) {
                Integer f = cm.getCameraCharacteristics(c).get(CameraCharacteristics.LENS_FACING);
                if (f != null && f == CameraCharacteristics.LENS_FACING_BACK) { id = c; break; }
            }
            if (id == null) { Toast.makeText(this, "Нет задней камеры", Toast.LENGTH_LONG).show(); finish(); return; }
            reader = ImageReader.newInstance(W, H, ImageFormat.YUV_420_888, 2);
            reader.setOnImageAvailableListener(this::onFrame, bg);
            fitPreview();
            cm.openCamera(id, new CameraDevice.StateCallback() {
                @Override public void onOpened(CameraDevice d) { camera = d; session(); }
                @Override public void onDisconnected(CameraDevice d) { d.close(); }
                @Override public void onError(CameraDevice d, int e) { d.close(); }
            }, bg);
        } catch (Exception e) {
            Toast.makeText(this, "Камера недоступна", Toast.LENGTH_LONG).show();
            finish();
        }
    }

    /** Кадр камеры альбомный (1280×720), экран портретный — поворачиваем и растягиваем без искажений. */
    private void fitPreview() {
        preview.getSurfaceTexture().setDefaultBufferSize(W, H);
        float vw = preview.getWidth(), vh = preview.getHeight();
        if (vw <= 0 || vh <= 0) return;
        // Экран портретный: картинка повёрнута системой, её пропорции — H:W. Заполняем экран без искажений.
        float content = (float) H / W, view = vw / vh;
        Matrix m = new Matrix();
        if (view < content) m.setScale(content / view, 1f, vw / 2, vh / 2);
        else m.setScale(1f, view / content, vw / 2, vh / 2);
        preview.setTransform(m);
    }

    private void session() {
        try {
            Surface view = new Surface(preview.getSurfaceTexture());
            CaptureRequest.Builder rb = camera.createCaptureRequest(CameraDevice.TEMPLATE_PREVIEW);
            rb.addTarget(view);
            rb.addTarget(reader.getSurface());
            rb.set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_PICTURE);
            camera.createCaptureSession(Arrays.asList(view, reader.getSurface()), new CameraCaptureSession.StateCallback() {
                @Override public void onConfigured(CameraCaptureSession s) {
                    session = s;
                    try { s.setRepeatingRequest(rb.build(), null, bg); } catch (Exception ignored) { }
                }
                @Override public void onConfigureFailed(CameraCaptureSession s) { }
            }, bg);
        } catch (Exception ignored) { }
    }

    private long lastDecode;

    private void onFrame(ImageReader r) {
        Image img = r.acquireLatestImage();
        if (img == null) return;
        try {
            long now = System.currentTimeMillis();
            if (done || now - lastDecode < 150) return; // ~6 кадров в секунду достаточно и экономит батарею
            lastDecode = now;
            Image.Plane y = img.getPlanes()[0];
            ByteBuffer bb = y.getBuffer();
            int stride = y.getRowStride(), w = img.getWidth(), h = img.getHeight();
            byte[] data = new byte[stride * h];
            bb.get(data, 0, Math.min(data.length, bb.remaining()));
            PlanarYUVLuminanceSource src = new PlanarYUVLuminanceSource(data, stride, h, 0, 0, w, h, false);
            Result res;
            try { res = qr.decode(new BinaryBitmap(new HybridBinarizer(src))); }
            catch (Exception e) { res = null; }
            finally { qr.reset(); }
            if (res != null && res.getText() != null && !done) {
                done = true;
                String text = res.getText();
                runOnUiThread(() -> { setResult(RESULT_OK, new Intent().putExtra(EXTRA_TEXT, text)); finish(); });
            }
        } finally {
            img.close();
        }
    }

    private void stop() {
        try { if (session != null) session.close(); } catch (Exception ignored) { }
        session = null;
        try { if (camera != null) camera.close(); } catch (Exception ignored) { }
        camera = null;
        try { if (reader != null) reader.close(); } catch (Exception ignored) { }
        reader = null;
        if (thread != null) { thread.quitSafely(); thread = null; }
    }

    /** Рамка прицела. */
    private static final class Frame extends View {
        private final Paint p = new Paint(Paint.ANTI_ALIAS_FLAG), dim = new Paint();
        Frame(Context c) {
            super(c);
            p.setStyle(Paint.Style.STROKE);
            p.setColor(0xFF2FD59A);
            p.setStrokeWidth(4 * c.getResources().getDisplayMetrics().density);
            dim.setColor(0x66000000);
        }
        @Override protected void onDraw(Canvas c) {
            float s = Math.min(getWidth(), getHeight()) * 0.66f, l = (getWidth() - s) / 2, t = (getHeight() - s) / 2.4f;
            float r = 24 * getResources().getDisplayMetrics().density;
            c.drawRect(0, 0, getWidth(), t, dim);
            c.drawRect(0, t + s, getWidth(), getHeight(), dim);
            c.drawRect(0, t, l, t + s, dim);
            c.drawRect(l + s, t, getWidth(), t + s, dim);
            c.drawRoundRect(new RectF(l, t, l + s, t + s), r, r, p);
        }
    }
}
