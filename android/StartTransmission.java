package local.audiodelivery;

import android.Manifest;
import android.app.Activity;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.media.projection.MediaProjectionManager;
import android.os.Bundle;
import android.widget.Toast;

/** Hosts Android's consent prompt without bringing the main task to the foreground. */
public class StartTransmission extends Activity {
    private static final int RECORD_PERMISSION = 1, CAPTURE_PERMISSION = 2;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        if (Stream.active || ReceiveService.current!=null) { finish(); return; }
        if (new Devices(this).selected().isEmpty()) {
            Toast.makeText(this, "Сначала добавьте приёмник в AudioDelivery", Toast.LENGTH_LONG).show();
            finish();
            return;
        }
        if (state != null) return; // Android will deliver the pending permission result.
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED)
            requestCapture();
        else requestPermissions(new String[]{Manifest.permission.RECORD_AUDIO}, RECORD_PERMISSION);
    }

    private void requestCapture() {
        startActivityForResult(getSystemService(MediaProjectionManager.class).createScreenCaptureIntent(), CAPTURE_PERMISSION);
    }

    @Override public void onRequestPermissionsResult(int code, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(code, permissions, results);
        if (code != RECORD_PERMISSION) return;
        if (results.length > 0 && results[0] == PackageManager.PERMISSION_GRANTED) requestCapture();
        else {
            Toast.makeText(this, "Для передачи звука разрешите запись аудио", Toast.LENGTH_LONG).show();
            finish();
        }
    }

    @Override protected void onActivityResult(int code, int result, Intent data) {
        super.onActivityResult(code, result, data);
        if (code != CAPTURE_PERMISSION) return;
        if (result == RESULT_OK && data != null && !Stream.active)
            startForegroundService(new Intent(this, Stream.class).putExtra("grant", data));
        finish();
    }
}
