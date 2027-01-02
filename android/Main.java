package local.audiodelivery;

import android.Manifest;
import android.app.Activity;
import android.animation.ValueAnimator;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.media.projection.MediaProjectionManager;
import android.os.Bundle;
import android.os.Handler;
import android.view.Gravity;
import android.view.View;
import android.widget.*;
import static local.audiodelivery.PlayerStyle.update;

public class Main extends Activity implements SharedPreferences.OnSharedPreferenceChangeListener {
    PlayerStyle ui;
    Sheet sheet;
    private TextView ownName;
    private SharedPreferences prefs;
    private ReceiverPanel receiverPanel;
    private LinearLayout sender,saved,activeRow,volumeBox,sharingBox;
    private ScrollView audio,diagnostics;
    private Button transmit,sendTab,receiveTab,add,access;
    private ImageButton menu,chart,gear;
    private ImageView wave;
    private Switch share,control;
    private SeekBar volume;
    private TextView volumeLabel,connection,deviceName,address,diagnosticText,diagnosticState,diagnosticDetail;
    private boolean diagnosticsVisible,receiving,paired,sending;
    private long diagnosticRefresh;
    private Devices devices;
    private boolean pairing,pending;
    private String link="",awaitingAccess;
    private final Handler handler = new Handler();
    private final Runnable refresh = new Runnable() {
        public void run() {
            ReceiveService receiver=ReceiveService.current;
            if(!receiving && receiver!=null)selectMode(true);
            if(receiving && Stream.active)selectMode(false);
            if(receiving)receiverPanel.refresh(!pending && !pairing && !Stream.active);
            receiveTab.setEnabled(!pending && !pairing && !Stream.active);
            sendTab.setEnabled(receiver==null);
            if(sending!=Stream.active)updateComputer();
            transmit.setEnabled(!pending && !pairing && receiver==null);
            update(connection,Stream.active?Stream.status:pending?"Запрашиваем доступ…":pairing?"Подключение…":
                paired?"Готово к передаче":"Выберите приёмник");
            int level=prefs.getInt("volume",100);
            if(!volume.isPressed() && volume.getProgress()!=level){
                volume.setProgress(level);volumeLabel.setText(level+" %");
            }
            if(diagnosticsVisible && android.os.SystemClock.elapsedRealtime()-diagnosticRefresh>=1000){
                diagnosticRefresh=android.os.SystemClock.elapsedRealtime();
                update(diagnosticState,receiver!=null?receiver.status:Stream.active?Stream.status:receiving?"Приём выключен":"Передача выключена");
                String detail=Stream.active?"Громкость передачи   "+Stream.volumePercent+" %"+
                    "\nПовторные подключения   "+Math.max(0,Stream.reconnects-1)+
                    "\nОшибки отправки   "+Stream.networkErrors+
                    (PlayerAccess.SUPPORTED?"\nПеремотка   "+Stream.lastSeek:""):
                    receiving?"Включите приём для просмотра источников.":"Включите передачу для просмотра статистики.";
                update(diagnosticDetail,receiver==null?detail:receiver.diagnostic());
                update(diagnosticText,Events.recent(Main.this));
            }
            handler.postDelayed(this,250);
        }
    };

    public void onCreate(Bundle state) {
        ui=new PlayerStyle(this);
        if(ui.dark)setTheme(android.R.style.Theme_Material_NoActionBar);
        super.onCreate(state);
        setVolumeControlStream(android.media.AudioManager.STREAM_MUSIC);
        pending=state!=null && state.getBoolean("pending");
        awaitingAccess=state==null?null:state.getString("awaitingAccess");
        getWindow().setStatusBarColor(ui.paper);
        getWindow().setNavigationBarColor(ui.paper);
        getWindow().getDecorView().setSystemUiVisibility(ui.dark?0:View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR|View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR);
        devices=new Devices(this);prefs=getSharedPreferences("audio",MODE_PRIVATE);
        LinearLayout root=ui.column();root.setBackgroundColor(ui.paper);
        LinearLayout header=ui.row();header.setPadding(dp(20),dp(22),dp(20),dp(16));
        ImageView logo=new ImageView(this);logo.setImageResource(R.drawable.app_icon);
        header.addView(logo,dp(46),dp(46));
        LinearLayout identity=column();
        identity.setPadding(dp(10),0,dp(4),0);
        identity.setBackground(ui.button(0,12));
        identity.setOnClickListener(v->settings());
        TextView brand=ui.shortText("AudioDelivery",25,true);
        brand.setAutoSizeTextTypeUniformWithConfiguration(14,25,1,android.util.TypedValue.COMPLEX_UNIT_SP);
        ui.add(identity,brand,0);
        LinearLayout subtitle=ui.row();
        ownName=ui.shortText(Devices.ownName(this),13,false);
        // The pencil follows short names and remains visible with long ones.
        LinearLayout.LayoutParams nameSize=new LinearLayout.LayoutParams(-2,-2,1);
        nameSize.setMarginEnd(dp(6));
        subtitle.addView(ownName,nameSize);
        ImageView pencil=ui.symbol(R.drawable.ic_edit);
        pencil.setColorFilter(ui.muted);
        subtitle.addView(pencil,dp(15),dp(15));
        identity.addView(subtitle,-2,-2);
        ui.flex(header,identity);
        gear=ui.icon(R.drawable.ic_gear,"Настройки",false);gear.setOnClickListener(v->settings());
        chart=ui.icon(R.drawable.ic_chart,"Диагностика",true);chart.setOnClickListener(v->showLog(!diagnosticsVisible));
        header.addView(gear);header.addView(chart);ui.add(root,header,0);

        audio=new ScrollView(this);
        LinearLayout layout=column();layout.setPadding(dp(20),dp(4),dp(20),dp(28));audio.addView(layout);
        LinearLayout tabs=ui.row();tabs.setPadding(dp(3),dp(3),dp(3),dp(3));
        tabs.setContentDescription("Режим работы");
        sendTab=ui.action("Передача",false);receiveTab=ui.action("Приём",false);
        for(Button tab:new Button[]{sendTab,receiveTab}){
            tab.setMinimumHeight(dp(38));tab.setMinHeight(dp(38));tab.setTextSize(15);
            ui.flex(tabs,tab);
        }
        ui.prepareTabs(tabs,sendTab,receiveTab);
        sendTab.setOnClickListener(v->selectMode(false));receiveTab.setOnClickListener(v->selectMode(true));
        ui.add(layout,tabs,0);
        sender=column();buildSender();ui.add(layout,sender,20);
        receiverPanel=new ReceiverPanel(this);ui.add(layout,receiverPanel,20);
        root.addView(audio,new LinearLayout.LayoutParams(-1,0,1));
        buildDiagnostics();root.addView(diagnostics,new LinearLayout.LayoutParams(-1,0,1));
        selectMode(ReceiveService.current!=null || (!Stream.active && !pending && prefs.getBoolean("receiveTab",false)));
        showLog(state!=null && state.getBoolean("log"));
        setContentView(root);
        if(!Stream.active)QuickAccess.idle(this);
        if(state==null && android.os.Build.VERSION.SDK_INT>=33 &&
            !prefs.getBoolean("notificationPrompted",false) && prefs.getBoolean("quick",true)){
            prefs.edit().putBoolean("notificationPrompted",true).apply();
            if(checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED)notifications();
        }
    }

    private void selectMode(boolean receive){
        boolean changed=receiving!=receive;
        receiving=receive;
        ui.selectTab(receive,changed);
        sender.setVisibility(receive?View.GONE:View.VISIBLE);
        receiverPanel.setVisibility(receive?View.VISIBLE:View.GONE);
        if(receive)receiverPanel.refresh(!pending && !pairing && !Stream.active);
        if(changed)reveal(receive?receiverPanel:sender,receive?14:-14,0);
        prefs.edit().putBoolean("receiveTab",receive).apply();
    }

    private void reveal(View page,int dx,int dy){
        page.animate().cancel();
        if(!page.isShown() || !page.isAttachedToWindow() || !ValueAnimator.areAnimatorsEnabled()){
            page.setAlpha(1);page.setTranslationX(0);page.setTranslationY(0);
            return;
        }
        page.setAlpha(.45f);page.setTranslationX(dp(dx));page.setTranslationY(dp(dy));
        page.animate().alpha(1).translationX(0).translationY(0).setDuration(200)
            .setInterpolator(new android.view.animation.DecelerateInterpolator(1.6f)).start();
    }

    private void buildSender(){
        LinearLayout card=ui.card();
        LinearLayout heading=ui.row();connection=ui.text("",21,true);ui.flex(heading,connection);
        wave=ui.symbol(R.drawable.ic_wave);heading.addView(wave,dp(24),dp(24));ui.add(card,heading,0);
        activeRow=ui.row();ui.leading(activeRow,R.drawable.ic_speaker);
        LinearLayout selected=column();deviceName=ui.shortText("",17,true);address=ui.shortText("",14,false);
        ui.add(selected,deviceName,0);ui.add(selected,address,2);ui.flex(activeRow,selected);
        menu=ui.icon(R.drawable.ic_more,"Настройки приёмника",false);
        menu.setOnClickListener(v->receiverMenu(v,devices.selected()));activeRow.addView(menu);
        ui.add(card,activeRow,16);
        transmit=ui.action("",true);transmit.setOnClickListener(v->{
            if(Stream.active)stopService(new Intent(this,Stream.class));else beginTransmission();
        });
        ui.add(card,transmit,16);
        saved=column();ui.add(card,saved,0);
        add=ui.action("Добавить приёмник",false);
        add.setOnClickListener(v->addReceiver());ui.add(card,add,16);
        ui.add(sender,card,0);

        volumeBox=ui.card();LinearLayout volumeRow=ui.row();
        ui.flex(volumeRow,ui.text("Громкость передачи",17,true));
        volumeLabel=ui.text("",16,false);volumeLabel.setTextColor(ui.accent);
        volumeLabel.setFontFeatureSettings("tnum");volumeRow.addView(volumeLabel);
        ui.add(volumeBox,volumeRow,0);
        volume=ui.slider("Громкость передачи",100);
        int level=prefs.getInt("volume",100);volume.setProgress(level);volumeLabel.setText(level+" %");
        volume.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener(){
            public void onProgressChanged(SeekBar bar,int n,boolean user){
                if(user){QuickAccess.setVolume(Main.this,n);volumeLabel.setText(n+" %");}
            }
            public void onStartTrackingTouch(SeekBar bar){}
            public void onStopTrackingTouch(SeekBar bar){QuickAccess.refreshVolume(Main.this);}
        });ui.add(volumeBox,volume,8);ui.add(sender,volumeBox,18);

        if(PlayerAccess.SUPPORTED)buildSharing();
        updateComputer();
    }

    private void buildSharing(){
        sharingBox=ui.card();
        ui.add(sharingBox,ui.text("Плеер",18,true),0);
        share=ui.toggle("Показывать название");control=ui.toggle("Разрешить управление");
        ui.add(sharingBox,share,4);ui.divider(sharingBox,0);ui.add(sharingBox,control,0);
        ui.add(sharingBox,ui.text("Только для выбранного приёмника. Доступны команды, которые поддерживает ваш плеер.",13,false),6);
        access=ui.action("Настроить доступ",false);
        access.setOnClickListener(v->requestPlayerAccess());
        ui.add(sharingBox,access,10);
        share.setOnClickListener(v->{
            if(share.isChecked() && !PlayerAccess.allowed(this)){
                share.setChecked(false);requestPlayerAccess();return;
            }
            setSharing(share.isChecked());
        });
        control.setOnClickListener(v->{
            if(control.isChecked()){
                control.setChecked(false);
                String selectedLink=link;
                new Sheet(this,"Разрешить управление?")
                    .message("Во время передачи на «"+deviceName.getText()+"» с этого устройства можно будет ставить воспроизведение на паузу, переключать треки и перематывать их.")
                    .confirm("Разрешить",()->{
                        if(link.equals(selectedLink) && share.isChecked() && PlayerAccess.allowed(this)){
                            prefs.edit().putBoolean("controls."+link,true).apply();
                            refreshSharing();
                        }
                    }).alternate("Отмена",null).show();
            }else prefs.edit().remove("controls."+link).apply();
        });
        ui.add(sender,sharingBox,18);
    }

    private void setSharing(boolean enabled){
        SharedPreferences.Editor change=prefs.edit().putBoolean("share."+link,enabled);
        if(!enabled)change.remove("controls."+link);
        change.apply();refreshSharing();
    }

    private void refreshSharing(){
        if(!paired || sharingBox==null)return;
        boolean allowed=PlayerAccess.allowed(this);
        boolean sharing=allowed && prefs.getBoolean("share."+link,false);
        share.setChecked(sharing);control.setEnabled(sharing);control.setAlpha(sharing?1f:0.5f);
        control.setChecked(sharing && prefs.getBoolean("controls."+link,false));
        access.setVisibility(!allowed && prefs.getBoolean("share."+link,false)?View.VISIBLE:View.GONE);
    }

    private void requestPlayerAccess(){
        new Sheet(this,"Доступ к плееру")
            .message("Android требует доступ к уведомлениям для получения данных о треке. AudioDelivery использует сведения плеера и не читает текст уведомлений. Передача звука работает и без этого доступа.")
            .confirm("Настройки",()->{
                awaitingAccess=link;
                if(!PlayerAccess.openSettings(this)){
                    awaitingAccess=null;
                    Toast.makeText(this,"Настройки доступа к уведомлениям недоступны",Toast.LENGTH_LONG).show();
                }
            }).alternate("Отмена",null).show();
    }

    private void buildDiagnostics(){
        diagnostics=new ScrollView(this);
        LinearLayout body=column();body.setPadding(dp(20),dp(4),dp(20),dp(24));
        ui.add(body,ui.text("Диагностика",23,true),0);
        LinearLayout overview=ui.card();diagnosticState=ui.text("",18,true);ui.add(overview,diagnosticState,0);
        diagnosticDetail=ui.text("",14,false);ui.add(overview,diagnosticDetail,8);ui.add(body,overview,16);
        ui.add(body,ui.text("Последние события",18,true),18);
        LinearLayout events=ui.card();diagnosticText=ui.text("",14,false);diagnosticText.setTextIsSelectable(true);
        ui.add(events,diagnosticText,0);ui.add(body,events,12);
        Button save=ui.action("Сохранить журнал",false);
        save.setOnClickListener(v->startActivityForResult(new Intent(Intent.ACTION_CREATE_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
            .setType("text/plain").putExtra(Intent.EXTRA_TITLE,"AudioDelivery-Android-"+new java.text.SimpleDateFormat("yyyyMMdd-HHmmss",java.util.Locale.ROOT).format(new java.util.Date())+".txt"),4));
        ui.add(body,save,12);
        TextView version=ui.text("AudioDelivery · "+Events.version(this),13,false);version.setGravity(Gravity.CENTER);ui.add(body,version,16);
        diagnostics.addView(body);
    }

    private void showLog(boolean open){
        boolean changed=diagnosticsVisible!=open;
        diagnosticsVisible=open;diagnosticRefresh=0;
        chart.setImageResource(open?R.drawable.ic_close:R.drawable.ic_chart);
        chart.setContentDescription(open?"Закрыть диагностику":"Диагностика");
        audio.setVisibility(open?View.GONE:View.VISIBLE);diagnostics.setVisibility(open?View.VISIBLE:View.GONE);
        if(changed)reveal(open?diagnostics:audio,0,open?14:-10);
    }

    @Override public void onBackPressed(){if(diagnosticsVisible)showLog(false);else super.onBackPressed();}
    private void beginTransmission(){
        if(pending || Stream.active || pairing || ReceiveService.current!=null)return;
        if(devices.selected().isEmpty()) { addReceiver(); return; }
        pending = true;
        transmit.setEnabled(false);
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED)
            askCapture();
        else requestPermissions(new String[]{Manifest.permission.RECORD_AUDIO}, 1);
    }

    private int dp(int n){return ui.dp(n);}
    private LinearLayout column(){return ui.column();}
    private void notifications(){
        if(android.os.Build.VERSION.SDK_INT>=33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED)
            requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS},3);
        else if(!getSystemService(android.app.NotificationManager.class).areNotificationsEnabled())
            startActivity(new Intent(android.provider.Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(android.provider.Settings.EXTRA_APP_PACKAGE,getPackageName()));
        else if(!Stream.active)QuickAccess.idle(this);
    }
    private EditText entry(Sheet dialog,String value,String placeholder,String description){
        LinearLayout row=ui.row();
        row.setMinimumHeight(dp(54));
        row.setBackground(ui.surface(ui.soft,16));
        row.setPadding(dp(15),0,dp(4),0);
        EditText input=new EditText(this);
        input.setSingleLine(true);input.setHint(placeholder);input.setText(value);
        input.setBackground(null);input.setTextColor(ui.ink);input.setHintTextColor(ui.muted);
        input.setPadding(0,dp(12),0,dp(12));input.setTextSize(17);
        input.setSelectAllOnFocus(true);
        input.setImeOptions(android.view.inputmethod.EditorInfo.IME_ACTION_DONE);
        input.setContentDescription(description);
        ui.flex(row,input);
        ImageButton clear=ui.icon(R.drawable.ic_close,"Очистить",false);
        clear.setColorFilter(ui.muted);
        clear.setOnClickListener(v->{input.setText("");input.requestFocus();});
        clear.setVisibility(input.length()==0?View.INVISIBLE:View.VISIBLE);
        input.addTextChangedListener(new android.text.TextWatcher(){
            public void beforeTextChanged(CharSequence s,int start,int count,int after){}
            public void onTextChanged(CharSequence s,int start,int before,int count){
                clear.setVisibility(s.length()==0?View.INVISIBLE:View.VISIBLE);
            }
            public void afterTextChanged(android.text.Editable s){}
        });
        row.addView(clear);
        row.setOnClickListener(v->input.requestFocus());
        ui.add(dialog.body,row,10);
        input.setOnEditorActionListener((v,action,event)->{
            if(action!=android.view.inputmethod.EditorInfo.IME_ACTION_DONE)return false;
            if(dialog.primary().isEnabled())dialog.primary().performClick();
            return true;
        });
        return input;
    }

    private void nameEditor(Sheet dialog,String current,String original,boolean shared,java.util.function.Consumer<String> save){
        String label=shared?"Имя устройства":"Имя только на этом телефоне";
        String hint=shared?"Это имя видно при поиске и подключении.":"Это имя видно только на этом телефоне.";
        EditText input=entry(dialog,current,original,label);
        TextView note=ui.text(hint,14,false);
        note.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        ui.add(dialog.body,note,8);
        dialog.confirm("Готово",null);
        Button done=dialog.primary();
        input.addTextChangedListener(new android.text.TextWatcher(){
            public void beforeTextChanged(CharSequence s,int start,int count,int after){}
            public void onTextChanged(CharSequence s,int start,int before,int count){
                boolean valid=DeviceNames.edit(s.toString())!=null;
                note.setTextColor(valid?ui.muted:ui.dark?0xffff8880:0xffba302d);
                update(note,valid?hint:"До 32 символов без переносов и управляющих знаков");
                done.setEnabled(valid);
                done.setAlpha(valid?1f:.45f);
            }
            public void afterTextChanged(android.text.Editable s){}
        });
        done.setOnClickListener(v->{
            String name=DeviceNames.edit(input.getText().toString());
            if(name==null)return;
            save.accept(name);
            dialog.dismiss();
        });
        if(!shared && !current.isEmpty()){
            Button reset=ui.action("Вернуть «"+original+"»",false);
            reset.setBackground(ui.button(0,14));
            reset.setGravity(Gravity.START|Gravity.CENTER_VERTICAL);
            reset.setPadding(0,dp(8),0,dp(8));
            reset.setOnClickListener(v->{save.accept("");dialog.dismiss();});
            ui.add(dialog.body,reset,0);
        }
        if(!shared){
            dialog.getWindow().setSoftInputMode(android.view.WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_VISIBLE|
                android.view.WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
            input.requestFocus();
        }
    }

    void rename(Devices list,String id){
        String original=list.info(id).optString("name");
        Sheet dialog=new Sheet(this,"Переименовать");
        nameEditor(dialog,list.alias(id),original,false,name->list.setAlias(id,name));
        dialog.show();
    }

    private void settings(){
        Sheet dialog=new Sheet(this,"Настройки",true);
        ui.add(dialog.body,ui.text("Имя устройства",16,true),16);
        nameEditor(dialog,prefs.getString(Devices.SELF_NAME,""),Devices.defaultName(),true,value->{
            prefs.edit().putString(Devices.SELF_NAME,value.isEmpty()?null:value).apply();
            update(ownName,Devices.ownName(this));
        });
        LinearLayout group=column();group.setBackground(ui.surface(ui.paper,18));
        group.setPadding(dp(14),dp(2),dp(14),dp(2));
        Switch quick=ui.toggle("Управление в шторке");
        quick.setChecked(prefs.getBoolean("quick",true));
        quick.setPadding(0,dp(12),0,dp(12));ui.add(group,quick,0);
        ui.divider(group,0);
        Switch boot=ui.toggle("После перезагрузки");
        boot.setChecked(prefs.getBoolean("boot",true));
        boot.setPadding(0,dp(12),0,dp(12));ui.add(group,boot,0);
        boot.setEnabled(quick.isChecked());boot.setAlpha(quick.isChecked()?1f:.45f);
        quick.setOnCheckedChangeListener((b,on)->{
            prefs.edit().putBoolean("quick",on).apply();
            boot.setEnabled(on);boot.setAlpha(on?1f:.45f);
            if(on)notifications();else getSystemService(android.app.NotificationManager.class).cancel(2);
        });
        boot.setOnCheckedChangeListener((b,on)->prefs.edit().putBoolean("boot",on).apply());
        ui.add(dialog.body,group,18);
        dialog.option(R.drawable.ic_journal,"Журнал событий",null,()->{
            Sheet log=new Sheet(this,"События соединения");
            TextView history=ui.text(Events.read(this),14,false);
            history.setTextIsSelectable(true);
            history.setLineSpacing(dp(2),1);
            ui.add(log.body,history,12);
            log.show();
        });
        dialog.option(R.drawable.ic_privacy,"Конфиденциальность",null,this::privacy);
        dialog.show();
    }

    // The same plain Markdown document is bundled offline and linked from the store.
    private void privacy(){
        Sheet dialog=new Sheet(this,"Ваши данные",true);
        try(java.io.BufferedReader reader=new java.io.BufferedReader(new java.io.InputStreamReader(
                getResources().openRawResource(R.raw.privacy),java.nio.charset.StandardCharsets.UTF_8))){
            for(String line;(line=reader.readLine())!=null;){
                if(line.isEmpty())continue;
                boolean heading=line.startsWith("#");
                TextView text=ui.text(heading?line.replaceFirst("^#+ ",""):line,heading?17:15,heading);
                text.setLineSpacing(dp(2),1);
                if(line.startsWith("https://")){
                    text.setLinkTextColor(ui.accent);
                    android.text.util.Linkify.addLinks(text,android.text.util.Linkify.WEB_URLS);
                }
                ui.add(dialog.body,text,heading?18:8);
            }
        }catch(java.io.IOException error){
            dialog.message("Не удалось открыть документ. Свяжитесь с разработчиком через страницу AudioDelivery в RuStore.");
        }
        dialog.show();
    }
    private void updateComputer(){
        String id=devices.selected();
        org.json.JSONObject receiver=devices.info(id);
        link=receiver.optString("link");paired=!link.isEmpty();sending=Stream.active;
        boolean idle=!pairing && !sending && !pending;
        java.util.List<String> ids=devices.ids();
        deviceName.setText(devices.label(id,ids));
        address.setText(receiver.optString("hosts"));
        activeRow.setVisibility(paired?View.VISIBLE:View.GONE);
        menu.setEnabled(!pairing && !pending);
        volumeBox.setVisibility(paired?View.VISIBLE:View.GONE);
        if(sharingBox!=null)sharingBox.setVisibility(paired?View.VISIBLE:View.GONE);
        transmit.setVisibility(paired?View.VISIBLE:View.GONE);
        transmit.setText(sending?"Остановить":"Передавать звук");
        transmit.setCompoundDrawablesRelativeWithIntrinsicBounds(sending?R.drawable.ic_stop:R.drawable.ic_play,0,0,0);
        transmit.setCompoundDrawableTintList(android.content.res.ColorStateList.valueOf(ui.contrast));
        transmit.setCompoundDrawablePadding(dp(6));
        wave.setVisibility(sending?View.VISIBLE:View.GONE);
        add.setVisibility(idle?View.VISIBLE:View.GONE);
        add.setCompoundDrawablesRelativeWithIntrinsicBounds(R.drawable.ic_plus,0,0,0);
        add.setCompoundDrawableTintList(android.content.res.ColorStateList.valueOf(ui.accent));
        add.setCompoundDrawablePadding(dp(6));
        saved.removeAllViews();
        if(idle && ids.size()>(paired?1:0)){
            ui.divider(saved,18);
            ui.add(saved,ui.text(paired?"Другие приёмники":"Сохранённые приёмники",14,false),12);
            for(String other:ids)if(!other.equals(id)){
                LinearLayout row=ui.row();
                ui.flex(row,ui.shortText(devices.label(other,ids),16,true));
                ImageButton more=ui.icon(R.drawable.ic_more,"Настройки приёмника "+devices.display(other),false);
                more.setOnClickListener(v->receiverMenu(v,other));row.addView(more);
                row.setMinimumHeight(dp(44));row.setBackground(ui.button(0,12));
                row.setOnClickListener(v->{
                    if(Stream.active || pending || pairing)return;
                    devices.select(other);updateComputer();
                });
                ui.add(saved,row,0);
            }
        }
        refreshSharing();
    }
    private void receiverMenu(View anchor,String id){
        DeviceMenu options=new DeviceMenu(this,anchor);
        options.add("Переименовать",R.drawable.ic_edit,()->rename(devices,id));
        if(!Stream.active && !pending && !pairing)options.add("Забыть устройство",R.drawable.ic_trash,()->
            new Sheet(this,"Забыть приёмник?").message(devices.label(id,devices.ids())+
                "\nДля подключения потребуется снова сверить код.")
                .destructive("Забыть",()->{
                    if(Stream.active || pending || pairing)return;
                    try{devices.forget(id);updateComputer();}catch(Exception e){error(e);}
                }).alternate("Отмена",null).show());
        options.show();
    }
    private void addReceiver(){
        discover(null);
    }
    private void enterAddress(String previous){
        Sheet dialog=new Sheet(this,"По IP-адресу").message("Укажите адрес приёмника в этой сети.");
        EditText address=entry(dialog,previous,"IP-адрес приёмника","IP-адрес приёмника");
        address.setKeyListener(android.text.method.DigitsKeyListener.getInstance("0123456789."));
        address.setFilters(new android.text.InputFilter[]{new android.text.InputFilter.LengthFilter(15)});
        address.setSelectAllOnFocus(false);address.setSelection(previous.length());
        dialog.confirm("Подключить",()->discover(address.getText().toString()));
        dialog.getWindow().setSoftInputMode(android.view.WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_VISIBLE|
            android.view.WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        address.requestFocus();dialog.show();
    }
    private volatile int attempt;
    private Sheet progress;
    private void showProgress(String title,String message,int ticket){
        showProgress(title,message,ticket,null);
    }
    private void showProgress(String title,String message,int ticket,String digits){
        if(progress!=null)progress.dismiss();
        progress=new Sheet(this,title).busy(digits==null).onCancel(()->finishAttempt(ticket));
        if(digits!=null)progress.code(digits);
        progress.message(message).show();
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
            Sheet dialog=new Sheet(this,"Подключение не завершено").message(e.getLocalizedMessage())
                .confirm(host==null?"Повторить":"Исправить адрес",
                    ()->{if(host==null)addReceiver();else enterAddress(host);});
            if(host==null)dialog.alternate("По IP-адресу",()->enterAddress(""));
            dialog.show();
        });
    }
    private void error(Exception e){Toast.makeText(this,e.getLocalizedMessage(),Toast.LENGTH_LONG).show();}
    private void discover(String host) {
        int ticket=++attempt; pairing=true;updateComputer();
        if(host==null){
            progress=new Sheet(this,"Ищем приёмники…").busy(true)
                .alternate("По IP-адресу",()->{finishAttempt(ticket);enterAddress("");})
                .onCancel(()->finishAttempt(ticket));
            progress.show();
        }else showProgress("Поиск приёмника","Проверяем адрес…",ticket);
        new Thread(()->{
            try(Nearby nearby=new Nearby(this,host==null)){
                nearby.discover(host,()->ticket!=attempt,pc->runOnUiThread(()->{
                    if(ticket!=attempt)return;
                    if(host!=null){pair(pc,ticket);return;}
                    boolean known=devices.info(pc.id).has("link");
                    progress.option(R.drawable.ic_speaker,known?devices.label(pc.id,devices.ids()):pc.name,
                        known?"Сопряжён":null,()->{if(ticket==attempt)pair(pc,++attempt);});
                }));
                if(host==null)runOnUiThread(()->{
                    if(ticket==attempt)progress.busy(false).heading("Выберите приёмник");
                });
            }catch(Exception e){failed(ticket,e,host);}
        },"Find computers").start();
    }
    private void pair(Nearby.Pc pc,int ticket){pair(pc,ticket,false);}
    private void pair(Nearby.Pc pc,int ticket,boolean renew) {
        showProgress(!renew && devices.info(pc.id).has("link")?devices.display(pc.id):pc.name,"Устанавливаем соединение…",ticket);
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
                                devices.rememberVerified(pc.id,known,verified.peer.getHostAddress(),verified.receiverName);
                                devices.select(pc.id);finishAttempt(ticket);
                                Toast.makeText(this,"Устройство уже сопряжено",Toast.LENGTH_SHORT).show();
                            });
                            return;
                        }catch(java.net.SocketTimeoutException unavailable){
                            runOnUiThread(()->{
                                if(ticket!=attempt)return;
                                finishAttempt(ticket);
                                new Sheet(this,pc.name)
                                    .message("Приёмник не подтвердил сохранённую связь. Создать новое сопряжение?")
                                    .confirm("Сопрячь заново",()->{
                                        pairing=true;pair(pc,++attempt,true);
                                    }).alternate("Отмена",null).show();
                            });return;
                        }
                    }
                }
                Nearby.Request request=nearby.begin(pc);
                runOnUiThread(()->{if(ticket==attempt)showProgress("Сверьте код",
                    "Сверьте цифры в окне "+pc.name+" и нажмите «Подключить» на принимающем устройстве.",ticket,
                    request.digits.substring(0,3)+" "+request.digits.substring(3));});
                long until=android.os.SystemClock.elapsedRealtime()+46000;
                while(ticket==attempt && android.os.SystemClock.elapsedRealtime()<until){
                    SecureLink verified;
                    try {verified=SecureLink.connect(this,request.link,pc.host,request.key,"pair");}
                    catch(java.net.SocketTimeoutException wait){continue;}
                    if(ticket!=attempt)return;
                    devices.save(pc.id,request.link,verified.receiverName==null?pc.name:verified.receiverName,verified.peer.getHostAddress(),request.root);
                    stopService(new Intent(this,Stream.class));
                    runOnUiThread(()->{if(ticket==attempt){finishAttempt(ticket);Toast.makeText(this,"Подключён "+devices.display(pc.id),Toast.LENGTH_SHORT).show();}});
                    return;
                }
                if(ticket==attempt)throw new java.io.IOException("Запрос не подтверждён на принимающем устройстве.");
            }catch(Exception e){failed(ticket,e);}
        },"Pair computer").start();
    }
    protected void onDestroy(){attempt++; if(sheet!=null)sheet.dismiss();super.onDestroy();}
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
                    out.write(("AudioDelivery "+Events.version(this)+" · Android\n"+(receiver==null?Stream.diagnostic():receiver.diagnostic())+"\n\n"+Events.read(this)).getBytes(java.nio.charset.StandardCharsets.UTF_8));
                    runOnUiThread(()->Toast.makeText(this,"Журнал сохранён",Toast.LENGTH_SHORT).show());
                }catch(Exception e){runOnUiThread(()->Toast.makeText(this,"Не удалось сохранить журнал",Toast.LENGTH_LONG).show());}},"Export log").start();
            }return;
        }
        if (code != 2) return;
        pending = false;
        if (result == RESULT_OK && data != null) {
            startForegroundService(new Intent(this, Stream.class).putExtra("grant", data));
        }
    }
    protected void onSaveInstanceState(Bundle state) {
        super.onSaveInstanceState(state);
        state.putBoolean("pending", pending);
        state.putString("awaitingAccess",awaitingAccess);
        state.putBoolean("log",diagnosticsVisible);
    }
    protected void onResume() {
        super.onResume();
        devices.prefs.registerOnSharedPreferenceChangeListener(this);
        updateComputer();
        if(awaitingAccess!=null){
            if(paired && awaitingAccess.equals(link) && PlayerAccess.allowed(this))setSharing(true);
            awaitingAccess=null;
        }
        refresh.run();
    }
    @Override public void onSharedPreferenceChanged(SharedPreferences storage,String key){
        if(key!=null && (key.startsWith("pc.") || key.startsWith("alias.")))updateComputer();
    }
    protected void onPause() {
        devices.prefs.unregisterOnSharedPreferenceChangeListener(this);
        handler.removeCallbacks(refresh);super.onPause();
    }
}
