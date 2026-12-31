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
    private ReceiverPanel receiverPanel;
    private Switch toggle;
    private SeekBar volume;
    private TextView volumeLabel;
    private TextView connection,diagnosticText,diagnosticState,diagnosticDetail;
    private boolean diagnosticsVisible;
    private long diagnosticRefresh;
    private android.widget.Button computer;
    private Devices devices;
    private boolean pairing;
    private boolean pending;
    private final Handler handler = new Handler();
    private final Runnable refresh = new Runnable() {
        public void run() {
            toggle.setChecked(pending || Stream.active);
            receiverPanel.refresh(!pending && !pairing && !Stream.active);
            toggle.setEnabled(!pending && ReceiveService.current==null);
            int level=getSharedPreferences("audio",0).getInt("volume",100);
            if(!volume.isPressed() && volume.getProgress()!=level){
                volume.setProgress(level);volumeLabel.setText("Громкость потока · "+level+"%");
            }
            toggle.setText("Передавать звук");
            ReceiveService receiving=ReceiveService.current;
            setChanged(connection,receiving!=null?receiving.status:Stream.active?Stream.status:"Готово к подключению");
            if(diagnosticsVisible && android.os.SystemClock.elapsedRealtime()-diagnosticRefresh>=1000){
                diagnosticRefresh=android.os.SystemClock.elapsedRealtime();
                ReceiveService receiver=ReceiveService.current;
                setChanged(diagnosticState,receiver!=null?receiver.status:Stream.active?Stream.status:"Передача выключена");
                String detail=Stream.active?"Громкость потока   "+Stream.volumePercent+"%"+
                    "\nПовторные подключения   "+Math.max(0,Stream.reconnects-1)+
                    "\nОшибки отправки   "+Stream.networkErrors:"Включите передачу на вкладке «Звук».";
                setChanged(diagnosticDetail,receiver==null?detail:receiver.diagnostic());
                setChanged(diagnosticText,Events.recent(Main.this));
            }
            handler.postDelayed(this, 250);
        }
    };

    public void onCreate(Bundle state) {
        super.onCreate(state);
        setVolumeControlStream(android.media.AudioManager.STREAM_MUSIC);
        pending = state != null && state.getBoolean("pending");
        getWindow().setStatusBarColor(0xfff6f8f5);
        getWindow().setNavigationBarColor(0xfff6f8f5);
        getWindow().getDecorView().setSystemUiVisibility(android.view.View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR|android.view.View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR);
        android.widget.ScrollView scroll=new android.widget.ScrollView(this);
        LinearLayout layout=column();layout.setPadding(dp(24),dp(28),dp(24),dp(28));layout.setBackgroundColor(0xfff6f8f5);
        scroll.addView(layout);
        LinearLayout brandRow=new LinearLayout(this);brandRow.setGravity(Gravity.CENTER_VERTICAL);
        android.widget.ImageView logo=new android.widget.ImageView(this);logo.setImageResource(R.drawable.app_icon);logo.setContentDescription("AudioDelivery");brandRow.addView(logo,new LinearLayout.LayoutParams(dp(48),dp(48)));
        TextView brand=text("AudioDelivery",26,true);brand.setPadding(dp(14),0,0,0);brandRow.addView(brand);layout.addView(brandRow);
        TextView subtitle=text("Ваш звук. На нужном устройстве.",14,false);subtitle.setPadding(0,dp(8),0,dp(28));layout.addView(subtitle);
        LinearLayout card=column();card.setPadding(dp(20),dp(20),dp(20),dp(20));card.setBackground(surface(0xffffffff));layout.addView(card,new LinearLayout.LayoutParams(-1,-2));
        connection=text("Готово к подключению",20,true);card.addView(connection);
        toggle=new Switch(this);toggle.setTextColor(0xff1b2c26);toggle.setTextSize(17);toggle.setPadding(0,dp(20),0,dp(20));
        android.content.res.ColorStateList tint=android.content.res.ColorStateList.valueOf(0xff1c533d);
        toggle.setThumbTintList(tint);card.addView(toggle,new LinearLayout.LayoutParams(-1,-2));
        devices=new Devices(this);computer=new android.widget.Button(this);styleButton(computer);card.addView(computer,new LinearLayout.LayoutParams(-1,dp(52)));
        updateComputer();computer.setOnClickListener(v->chooseComputer());
        receiverPanel=new ReceiverPanel(this);card.addView(receiverPanel);
        TextView label=volumeLabel=text("",14,false);label.setPadding(0,dp(28),0,dp(8));layout.addView(label);
        volume=new SeekBar(this);volume.setMax(100);volume.setProgressTintList(tint);volume.setThumbTintList(tint);volume.setContentDescription("Громкость потока");
        int saved=getSharedPreferences("audio",MODE_PRIVATE).getInt("volume",100);volume.setProgress(saved);label.setText("Громкость потока · "+saved+"%");
        volume.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener(){
            public void onProgressChanged(SeekBar bar,int level,boolean user){if(!user)return;QuickAccess.setVolume(Main.this,level);label.setText("Громкость потока · "+level+"%");}
            public void onStartTrackingTouch(SeekBar bar){} public void onStopTrackingTouch(SeekBar bar){QuickAccess.refreshVolume(Main.this);}
        });layout.addView(volume,new LinearLayout.LayoutParams(-1,dp(52)));
        TextView help=text("Громкость телефона можно менять отдельно.",13,false);layout.addView(help);
        android.widget.Button settings=new android.widget.Button(this);settings.setText("Настройки");styleButton(settings);
        LinearLayout.LayoutParams sp=new LinearLayout.LayoutParams(-1,dp(52));sp.topMargin=dp(32);layout.addView(settings,sp);settings.setOnClickListener(v->settings());
        LinearLayout root=column();root.setBackgroundColor(0xfff6f8f5);
        LinearLayout tabs=new LinearLayout(this);tabs.setPadding(dp(24),dp(12),dp(24),0);
        android.widget.Button audioTab=new android.widget.Button(this);audioTab.setText("Звук");styleButton(audioTab);
        android.widget.Button logTab=new android.widget.Button(this);logTab.setText("Диагностика");styleButton(logTab);
        LinearLayout.LayoutParams leftTab=new LinearLayout.LayoutParams(0,dp(48),1);leftTab.setMarginEnd(dp(10));
        tabs.addView(audioTab,leftTab);tabs.addView(logTab,new LinearLayout.LayoutParams(0,dp(48),1));root.addView(tabs);
        LinearLayout diagnostics=column();diagnostics.setPadding(dp(24),dp(20),dp(24),dp(12));
        LinearLayout overview=column();overview.setBackground(surface(0xffffffff));overview.setPadding(dp(16),dp(12),dp(16),dp(12));
        diagnosticState=text("",19,true);overview.addView(diagnosticState);
        diagnosticDetail=text("",14,false);diagnosticDetail.setPadding(0,dp(6),0,0);overview.addView(diagnosticDetail);
        diagnostics.addView(overview);
        TextView recent=text("Последние события",16,true);recent.setPadding(0,dp(14),0,dp(8));diagnostics.addView(recent);
        android.widget.Button save=new android.widget.Button(this);save.setText("Сохранить журнал");styleButton(save);
        save.setOnClickListener(v->startActivityForResult(new Intent(Intent.ACTION_CREATE_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("text/plain").putExtra(Intent.EXTRA_TITLE,"AudioDelivery-Android-"+new java.text.SimpleDateFormat("yyyyMMdd-HHmmss",java.util.Locale.ROOT).format(new java.util.Date())+".txt"),4));
        android.widget.ScrollView logScroll=new android.widget.ScrollView(this);diagnosticText=text("",13,false);diagnosticText.setTextIsSelectable(true);diagnosticText.setPadding(0,dp(16),0,0);diagnosticText.setPadding(dp(16),dp(12),dp(16),dp(12));logScroll.setBackground(surface(0xffffffff));logScroll.addView(diagnosticText);diagnostics.addView(logScroll,new LinearLayout.LayoutParams(-1,0,1));
        LinearLayout.LayoutParams exportRow=new LinearLayout.LayoutParams(-1,dp(48));exportRow.topMargin=dp(10);diagnostics.addView(save,exportRow);
        root.addView(scroll,new LinearLayout.LayoutParams(-1,0,1));root.addView(diagnostics,new LinearLayout.LayoutParams(-1,0,1));diagnostics.setVisibility(android.view.View.GONE);
        audioTab.setOnClickListener(v->{diagnosticsVisible=false;scroll.setVisibility(android.view.View.VISIBLE);diagnostics.setVisibility(android.view.View.GONE);});
        logTab.setOnClickListener(v->{diagnosticsVisible=true;diagnosticRefresh=0;scroll.setVisibility(android.view.View.GONE);diagnostics.setVisibility(android.view.View.VISIBLE);});
        setContentView(root);
        if(!Stream.active)QuickAccess.idle(this);
        toggle.setOnClickListener(v -> {
            if (!toggle.isChecked()) {
                stopService(new Intent(this, Stream.class));
                return;
            }
            beginTransmission();
        });
        if(state==null && android.os.Build.VERSION.SDK_INT>=33 &&
            !getSharedPreferences("audio",0).getBoolean("notificationPrompted",false) &&
            getSharedPreferences("audio",0).getBoolean("quick",true)){
            getSharedPreferences("audio",0).edit().putBoolean("notificationPrompted",true).apply();
            if(checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED)notifications();
        }
    }
    private void beginTransmission(){
        if(pending || Stream.active || pairing || ReceiveService.current!=null)return;
        if(devices.selected().isEmpty()) { toggle.setChecked(false); chooseComputer(); return; }
        pending = true;
        toggle.setEnabled(false);
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED)
            askCapture();
        else requestPermissions(new String[]{Manifest.permission.RECORD_AUDIO}, 1);
    }

    private static void setChanged(TextView view,String value){
        if(!android.text.TextUtils.equals(view.getText(),value))view.setText(value);
    }
    private int dp(int n){return Math.round(n*getResources().getDisplayMetrics().density);}
    private LinearLayout column(){LinearLayout l=new LinearLayout(this);l.setOrientation(LinearLayout.VERTICAL);return l;}
    private android.graphics.drawable.GradientDrawable surface(int color){android.graphics.drawable.GradientDrawable d=new android.graphics.drawable.GradientDrawable();d.setColor(color);d.setCornerRadius(dp(18));return d;}
    private TextView text(String value,int size,boolean bold){TextView t=new TextView(this);t.setText(value);t.setTextSize(size);t.setTextColor(bold?0xff1b2c26:0xff53635a);if(bold)t.setTypeface(null,android.graphics.Typeface.BOLD);return t;}
    private void styleButton(android.widget.Button b){b.setAllCaps(false);b.setTextSize(15);b.setTextColor(0xff1c533d);b.setBackground(surface(0xffe6eee8));}
    private void notifications(){
        if(android.os.Build.VERSION.SDK_INT>=33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED)
            requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS},3);
        else if(!getSystemService(android.app.NotificationManager.class).areNotificationsEnabled())
            startActivity(new Intent(android.provider.Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(android.provider.Settings.EXTRA_APP_PACKAGE,getPackageName()));
        else if(!Stream.active)QuickAccess.idle(this);
    }
    private void settings(){
        android.content.SharedPreferences prefs=getSharedPreferences("audio",0);
        LinearLayout box=column();box.setPadding(dp(24),dp(12),dp(24),dp(12));
        Switch quick=new Switch(this);quick.setText("Быстрый доступ в уведомлениях");quick.setChecked(prefs.getBoolean("quick",true));quick.setPadding(0,dp(12),0,dp(12));box.addView(quick);
        Switch boot=new Switch(this);boot.setText("После перезагрузки телефона");boot.setChecked(prefs.getBoolean("boot",true));boot.setPadding(0,dp(12),0,dp(12));box.addView(boot);
        boot.setEnabled(quick.isChecked());
        quick.setOnCheckedChangeListener((b,on)->{prefs.edit().putBoolean("quick",on).apply();boot.setEnabled(on);if(on)notifications();else getSystemService(android.app.NotificationManager.class).cancel(2);});
        boot.setOnCheckedChangeListener((b,on)->prefs.edit().putBoolean("boot",on).apply());
        new android.app.AlertDialog.Builder(this).setTitle("Настройки").setView(box).setPositiveButton("Готово",null)
            .setNeutralButton("Журнал",(d,w)->new android.app.AlertDialog.Builder(this).setTitle("События соединения").setMessage(Events.read(this)).setPositiveButton("Закрыть",null).show()).show();
    }
    private void updateComputer() {
        String id=devices.selected();
        computer.setText(id.isEmpty()?"Добавить устройство": "Приёмник: "+devices.info(id).optString("name"));
        computer.setEnabled(!pairing);
    }
    private void chooseComputer() {
        java.util.List<String> ids=devices.ids();
        if(ids.isEmpty()) { addReceiver(); return; }
        String[] labels=new String[ids.size()];
        for(int i=0;i<labels.length;i++) labels[i]=devices.label(ids.get(i),ids);
        new android.app.AlertDialog.Builder(this).setTitle("Сохранённые приёмники")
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
            }).setPositiveButton("Добавить устройство",(d,w)->addReceiver()).setNegativeButton("Закрыть",null).show();
    }
    private void addReceiver(){
        discover(null);
    }
    private void enterAddress(String previous){
        LinearLayout box=column();box.setPadding(dp(24),dp(8),dp(24),0);
        android.widget.EditText address=new android.widget.EditText(this);
        address.setHint("IP-адрес приёмника");address.setSingleLine(true);
        address.setKeyListener(android.text.method.DigitsKeyListener.getInstance("0123456789."));
        address.setFilters(new android.text.InputFilter[]{new android.text.InputFilter.LengthFilter(15)});
        address.setText(previous);address.setSelection(previous.length());box.addView(address);
        new android.app.AlertDialog.Builder(this).setTitle("По IP-адресу")
            .setMessage("Укажите адрес приёмника в этой сети.").setView(box)
            .setPositiveButton("Подключить",(d,w)->discover(address.getText().toString()))
            .setNegativeButton("Отмена",null).show();
    }
    private volatile int attempt;
    private android.app.AlertDialog progress;
    private void showProgress(String title,String message,int ticket) {
        if(progress!=null)progress.dismiss();
        progress=new android.app.AlertDialog.Builder(this).setTitle(title).setMessage(message)
            .setNegativeButton("Отмена",(d,w)->finishAttempt(ticket))
            .setOnCancelListener(d->finishAttempt(ticket)).show();
    }
    private void finishAttempt(int ticket) {
        if(ticket!=attempt)return;
        attempt++; pairing=false;
        if(progress!=null){progress.dismiss();progress=null;}
        updateComputer();
    }
    private void failed(int ticket,Exception e) {failed(ticket,e,null);}
    private void failed(int ticket,Exception e,String host) {
        runOnUiThread(()->{
            if(ticket!=attempt)return;
            finishAttempt(ticket);
            android.app.AlertDialog.Builder dialog=new android.app.AlertDialog.Builder(this).setTitle("Подключение не завершено")
                .setMessage(e.getLocalizedMessage()).setPositiveButton(host==null?"Повторить":"Исправить адрес",
                    (d,w)->{if(host==null)addReceiver();else enterAddress(host);})
                .setNegativeButton("Закрыть",null);
            if(host==null)dialog.setNeutralButton("По IP-адресу",(d,w)->enterAddress(""));
            dialog.show();
        });
    }
    private void error(Exception e){Toast.makeText(this,e.getLocalizedMessage(),Toast.LENGTH_LONG).show();}
    private void discover(String host) {
        int ticket=++attempt; pairing=true;updateComputer();
        java.util.List<Nearby.Pc> pcs=new java.util.ArrayList<>();
        android.widget.ArrayAdapter<String> rows=new android.widget.ArrayAdapter<>(this,android.R.layout.simple_list_item_1);
        if(host==null){
            progress=new android.app.AlertDialog.Builder(this).setTitle("Ищем приёмники…")
                .setAdapter(rows,(d,i)->{
                    if(ticket==attempt)pair(pcs.get(i),++attempt);
                })
                .setNeutralButton("По IP-адресу",(d,w)->{finishAttempt(ticket);enterAddress("");})
                .setNegativeButton("Отмена",(d,w)->finishAttempt(ticket))
                .setOnCancelListener(d->finishAttempt(ticket)).show();
        }else showProgress("Поиск приёмника","Проверяем адрес…",ticket);
        new Thread(()->{
            try(Nearby nearby=new Nearby(this,host==null)){
                nearby.discover(host,()->ticket!=attempt,pc->runOnUiThread(()->{
                    if(ticket!=attempt)return;
                    if(host!=null){pair(pc,ticket);return;}
                    pcs.add(pc);
                    boolean known=devices.info(pc.id).has("link");
                    rows.add(pc.name+(known?" · сопряжён":""));
                }));
                if(host==null)runOnUiThread(()->{
                    if(ticket==attempt)progress.setTitle("Выберите приёмник");
                });
            }catch(Exception e){failed(ticket,e,host);}
        },"Find computers").start();
    }
    private void pair(Nearby.Pc pc,int ticket){pair(pc,ticket,false);}
    private void pair(Nearby.Pc pc,int ticket,boolean renew) {
        showProgress(pc.name,"Устанавливаем соединение…",ticket);
        new Thread(()->{
            try(Nearby nearby=new Nearby(this)){
                String known=devices.info(pc.id).optString("link");
                if(!renew && !known.isEmpty()){
                    javax.crypto.SecretKey saved=devices.key(known);
                    if(saved!=null){
                        try{
                            SecureLink verified=SecureLink.connect(this,known,pc.host,saved,"pair");
                            runOnUiThread(()->{
                                if(ticket!=attempt)return;
                                if(!pc.id.equals(devices.selected()))stopService(new Intent(this,Stream.class));
                                devices.rememberHost(pc.id,verified.peer.getHostAddress());
                                devices.select(pc.id);finishAttempt(ticket);
                                Toast.makeText(this,"Устройство уже сопряжено",Toast.LENGTH_SHORT).show();
                            });
                            return;
                        }catch(java.net.SocketTimeoutException unavailable){
                            runOnUiThread(()->{
                                if(ticket!=attempt)return;
                                finishAttempt(ticket);
                                new android.app.AlertDialog.Builder(this).setTitle(pc.name)
                                    .setMessage("Приёмник не подтвердил сохранённую связь. Создать новое сопряжение?")
                                    .setNegativeButton("Отмена",null)
                                    .setPositiveButton("Сопрячь заново",(d,w)->{
                                        pairing=true;pair(pc,++attempt,true);
                                    }).show();
                            });return;
                        }
                    }
                }
                Nearby.Request request=nearby.begin(pc);
                runOnUiThread(()->{if(ticket==attempt)showProgress(request.digits.substring(0,3)+" "+request.digits.substring(3),
                    "Сверьте цифры в окне "+pc.name+" и нажмите «Подключить» на принимающем устройстве.",ticket);});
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
                if(ticket==attempt)throw new java.io.IOException("Запрос не подтверждён на принимающем устройстве.");
            }catch(Exception e){failed(ticket,e);}
        },"Pair computer").start();
    }
    protected void onDestroy(){attempt++; if(progress!=null)progress.dismiss();super.onDestroy();}
    private void askCapture() {
        startActivityForResult(getSystemService(MediaProjectionManager.class).createScreenCaptureIntent(), 2);
    }
    public void onRequestPermissionsResult(int code, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(code, permissions, results);
        if(code==3){if(!Stream.active)QuickAccess.idle(this);return;}
        if (code != 1) return;
        if (results.length > 0 && results[0] == PackageManager.PERMISSION_GRANTED) askCapture();
        else {
            pending = false;
            Toast.makeText(this, "Для передачи звука нужно разрешение на запись аудио", Toast.LENGTH_LONG).show();
        }
    }
    protected void onActivityResult(int code, int result, Intent data) {
        super.onActivityResult(code, result, data);
        if(code==4){
            if(result==RESULT_OK && data!=null && data.getData()!=null){
                android.net.Uri uri=data.getData();
                new Thread(()->{try(java.io.OutputStream out=getContentResolver().openOutputStream(uri,"wt")){
                    if(out==null)throw new java.io.IOException();
                    ReceiveService receiver=ReceiveService.current;
                    out.write(("AudioDelivery 2.9.7 · Android\n"+(receiver==null?Stream.diagnostic():receiver.diagnostic())+"\n\n"+Events.read(this)).getBytes(java.nio.charset.StandardCharsets.UTF_8));
                    runOnUiThread(()->Toast.makeText(this,"Журнал сохранён",Toast.LENGTH_SHORT).show());
                }catch(Exception e){runOnUiThread(()->Toast.makeText(this,"Не удалось сохранить журнал",Toast.LENGTH_LONG).show());}},"Export log").start();
            }return;
        }
        if (code != 2) return;
        pending = false;
        if (result == RESULT_OK && data != null) {
            startForegroundService(new Intent(this, Stream.class).putExtra("grant", data));
            if(android.os.Build.VERSION.SDK_INT>=33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED)
                requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS},3);
        }
    }
    protected void onSaveInstanceState(Bundle state) {
        super.onSaveInstanceState(state);
        state.putBoolean("pending", pending);
    }
    protected void onResume() { super.onResume(); updateComputer(); refresh.run(); }
    protected void onPause() { handler.removeCallbacks(refresh); super.onPause(); }
}
