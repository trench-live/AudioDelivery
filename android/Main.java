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
    private android.widget.Button computer;
    private Devices devices;
    private boolean pairing;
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
        devices=new Devices(this);
        computer=new android.widget.Button(this);
        layout.addView(computer,-2,-2);
        updateComputer();
        computer.setOnClickListener(v->chooseComputer());
        setContentView(layout);
        toggle.setOnClickListener(v -> {
            if (!toggle.isChecked()) {
                stopService(new Intent(this, Stream.class));
                return;
            }
            if(devices.selected().isEmpty()) { toggle.setChecked(false); chooseComputer(); return; }
            pending = true;
            toggle.setEnabled(false);
            if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED)
                askCapture();
            else requestPermissions(new String[]{Manifest.permission.RECORD_AUDIO}, 1);
        });
    }
    private void updateComputer() {
        String id=devices.selected();
        computer.setText(id.isEmpty()?"Добавить ПК":"ПК: "+devices.info(id).optString("name"));
        computer.setEnabled(!pairing);
    }
    private void chooseComputer() {
        java.util.List<String> ids=devices.ids();
        if(ids.isEmpty()) { discover(); return; }
        String[] labels=new String[ids.size()];
        for(int i=0;i<labels.length;i++) labels[i]=devices.info(ids.get(i)).optString("name");
        new android.app.AlertDialog.Builder(this).setTitle("Сохранённые ПК")
            .setSingleChoiceItems(labels,ids.indexOf(devices.selected()),(dialog,index)->{
                dialog.dismiss();String id=ids.get(index);
                new android.app.AlertDialog.Builder(this).setTitle(labels[index])
                    .setPositiveButton("Выбрать",(d,w)->{
                        if(!id.equals(devices.selected())) stopService(new Intent(this,Stream.class));
                        devices.select(id);updateComputer();
                    }).setNeutralButton("Забыть",(d,w)->{
                        if(id.equals(devices.selected())) stopService(new Intent(this,Stream.class));
                        try {devices.forget(id);updateComputer();} catch(Exception e){error(e);}
                    }).setNegativeButton("Отмена",null).show();
            }).setPositiveButton("Добавить ПК",(d,w)->discover()).setNegativeButton("Закрыть",null).show();
    }
    private volatile int attempt;
    private android.app.AlertDialog progress;
    private void showProgress(String title,String message,int ticket) {
        if(progress!=null)progress.dismiss();
        progress=new android.app.AlertDialog.Builder(this).setTitle(title).setMessage(message)
            .setNegativeButton("Отмена",(d,w)->finishAttempt(ticket)).create();
        progress.setOnCancelListener(d->finishAttempt(ticket));
        progress.show();
    }
    private void finishAttempt(int ticket) {
        if(ticket!=attempt)return;
        attempt++; pairing=false;
        if(progress!=null){progress.dismiss();progress=null;}
        updateComputer();
    }
    private void failed(int ticket,Exception e) {
        runOnUiThread(()->{
            if(ticket!=attempt)return;
            finishAttempt(ticket);
            new android.app.AlertDialog.Builder(this).setTitle("Подключение не завершено")
                .setMessage(e.getLocalizedMessage()).setPositiveButton("Повторить",(d,w)->discover())
                .setNegativeButton("Закрыть",null).show();
        });
    }
    private void error(Exception e){Toast.makeText(this,e.getLocalizedMessage(),Toast.LENGTH_LONG).show();}
    private void discover() {
        int ticket=++attempt; pairing=true;updateComputer();
        showProgress("Поиск компьютера","Ищем приёмник в вашей сети…",ticket);
        new Thread(()->{
            try(Nearby nearby=new Nearby(this)){
                java.util.List<Nearby.Pc> pcs=nearby.discover();
                runOnUiThread(()->{
                    if(ticket!=attempt)return;
                    if(pcs.size()==1){pair(pcs.get(0),ticket);return;}
                    progress.dismiss();
                    String[] names=new String[pcs.size()];
                    for(int i=0;i<names.length;i++)names[i]=pcs.get(i).name;
                    progress=new android.app.AlertDialog.Builder(this).setTitle("Выберите компьютер")
                        .setItems(names,(d,i)->pair(pcs.get(i),ticket)).setOnCancelListener(d->finishAttempt(ticket)).show();
                });
            }catch(Exception e){failed(ticket,e);}
        },"Find computers").start();
    }
    private void pair(Nearby.Pc pc,int ticket) {
        showProgress(pc.name,"Устанавливаем соединение…",ticket);
        new Thread(()->{
            try(Nearby nearby=new Nearby(this)){
                Nearby.Request request=nearby.begin(pc);
                runOnUiThread(()->{if(ticket==attempt)showProgress(request.digits.substring(0,3)+" "+request.digits.substring(3),
                    "Сверьте цифры в окне "+pc.name+" и нажмите «Подключить» на компьютере.",ticket);});
                long until=android.os.SystemClock.elapsedRealtime()+46000;
                while(ticket==attempt && android.os.SystemClock.elapsedRealtime()<until){
                    try {SecureLink.connect(this,request.link,pc.host,request.key,"pair");}
                    catch(java.net.SocketTimeoutException wait){continue;}
                    if(ticket!=attempt)return;
                    devices.save(pc.id,request.link,pc.name,pc.host,request.root);
                    stopService(new Intent(this,Stream.class));
                    runOnUiThread(()->{if(ticket==attempt){finishAttempt(ticket);Toast.makeText(this,"Подключён "+pc.name,Toast.LENGTH_SHORT).show();}});
                    return;
                }
                if(ticket==attempt)throw new java.io.IOException("Запрос не подтверждён на компьютере.");
            }catch(Exception e){failed(ticket,e);}
        },"Pair computer").start();
    }
    protected void onDestroy(){attempt++; if(progress!=null)progress.dismiss();super.onDestroy();}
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
    protected void onResume() { super.onResume(); updateComputer(); refresh.run(); }
    protected void onPause() { handler.removeCallbacks(refresh); super.onPause(); }
}
