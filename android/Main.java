package local.audiodelivery;

import android.Manifest;
import android.app.Activity;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.media.projection.MediaProjectionManager;
import android.os.Bundle;
import android.os.Handler;
import android.view.Gravity;
import android.widget.LinearLayout;
import android.widget.SeekBar;
import android.widget.TextView;
import android.widget.Switch;
import android.widget.Toast;

public class Main extends Activity {
    private Switch toggle;
    private boolean pending;
    private final Handler handler = new Handler();
    private final Runnable refresh = new Runnable() {
        public void run() {
            toggle.setChecked(pending || Stream.active);
            toggle.setEnabled(!pending);
            toggle.setText(Stream.active ? Stream.status : "Звук на ПК");
            handler.postDelayed(this, 250);
        }
    };

    public void onCreate(Bundle state) {
        super.onCreate(state);
        pending = state != null && state.getBoolean("pending");
        LinearLayout layout = new LinearLayout(this);
        layout.setOrientation(LinearLayout.VERTICAL);
        layout.setGravity(Gravity.CENTER);
        int padding = Math.round(28 * getResources().getDisplayMetrics().density);
        layout.setPadding(padding, 0, padding, 0);
        toggle = new Switch(this);
        toggle.setTextSize(22);
        toggle.setSwitchPadding((int)(16 * getResources().getDisplayMetrics().density));
        layout.addView(toggle, -2, -2);
        TextView label = new TextView(this);
        label.setPadding(0, padding, 0, 0);
        label.setGravity(Gravity.CENTER);
        layout.addView(label, -1, -2);
        SeekBar volume = new SeekBar(this);
        volume.setMax(100);
        volume.setContentDescription("Громкость на ПК");
        int saved = getSharedPreferences("audio", MODE_PRIVATE).getInt("volume", 100);
        volume.setProgress(saved);
        label.setText("Громкость на ПК · " + saved + "%");
        volume.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            public void onProgressChanged(SeekBar bar, int level, boolean fromUser) {
                if (!fromUser) return;
                Stream.volumePercent = level;
                label.setText("Громкость на ПК · " + level + "%");
                getSharedPreferences("audio", MODE_PRIVATE).edit().putInt("volume", level).apply();
            }
            public void onStartTrackingTouch(SeekBar bar) {}
            public void onStopTrackingTouch(SeekBar bar) {}
        });
        layout.addView(volume, -1, -2);
        setContentView(layout);
        toggle.setOnClickListener(v -> {
            if (!toggle.isChecked()) {
                stopService(new Intent(this, Stream.class));
                return;
            }
            pending = true;
            toggle.setEnabled(false);
            if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED)
                askCapture();
            else requestPermissions(new String[]{Manifest.permission.RECORD_AUDIO}, 1);
        });
    }
    private void askCapture() {
        startActivityForResult(getSystemService(MediaProjectionManager.class).createScreenCaptureIntent(), 2);
    }
    public void onRequestPermissionsResult(int code, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(code, permissions, results);
        if (code != 1) return;
        if (results.length > 0 && results[0] == PackageManager.PERMISSION_GRANTED) askCapture();
        else {
            pending = false;
            Toast.makeText(this, "Для передачи звука нужно разрешение на запись аудио", Toast.LENGTH_LONG).show();
        }
    }
    protected void onActivityResult(int code, int result, Intent data) {
        super.onActivityResult(code, result, data);
        if (code != 2) return;
        pending = false;
        if (result == RESULT_OK && data != null)
            startForegroundService(new Intent(this, Stream.class).putExtra("grant", data));
    }
    protected void onSaveInstanceState(Bundle state) {
        super.onSaveInstanceState(state);
        state.putBoolean("pending", pending);
    }
    protected void onResume() { super.onResume(); refresh.run(); }
    protected void onPause() { handler.removeCallbacks(refresh); super.onPause(); }
}
