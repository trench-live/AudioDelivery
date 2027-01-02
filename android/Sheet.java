package local.audiodelivery;

import android.animation.ValueAnimator;
import android.app.Dialog;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.drawable.ColorDrawable;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.VelocityTracker;
import android.view.View;
import android.view.ViewConfiguration;
import android.view.Window;
import android.view.WindowManager;
import android.view.animation.DecelerateInterpolator;
import android.widget.*;

/** One scrollable, keyboard-safe sheet for app-owned prompts and editors. */
final class Sheet extends Dialog {
    private final Main owner;
    private final PlayerStyle ui;
    final LinearLayout body;
    private final LinearLayout actions;
    private final TextView heading;
    private final ProgressBar busy;
    private final Swipe swipe;
    private Button primary;

    Sheet(Main owner,String title) {
        this(owner,title,false);
    }

    Sheet(Main owner,String title,boolean draggable) {
        super(owner,owner.ui.dark?android.R.style.Theme_Material_Dialog_NoActionBar:
            android.R.style.Theme_Material_Light_Dialog_NoActionBar);
        this.owner=owner;
        ui=owner.ui;
        setOwnerActivity(owner);
        setCanceledOnTouchOutside(true);
        Window w=getWindow();
        w.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
        w.setGravity(Gravity.BOTTOM|Gravity.CENTER_HORIZONTAL);
        w.setDimAmount(ui.dark?0.58f:0.31f);
        w.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        w.setWindowAnimations(ValueAnimator.areAnimatorsEnabled()?R.style.SheetMotion:0);
        WindowManager.LayoutParams params=w.getAttributes();
        params.y=ui.dp(10);
        w.setAttributes(params);

        ScrollView scroll=new ScrollView(owner);
        scroll.setOverScrollMode(View.OVER_SCROLL_IF_CONTENT_SCROLLS);
        scroll.setBackground(ui.surface(ui.card,28));
        scroll.setClipToOutline(true);
        LinearLayout content=ui.column();
        content.setPadding(ui.dp(20),ui.dp(draggable?10:16),ui.dp(20),ui.dp(20));
        swipe=draggable?new Swipe(scroll):null;
        if(draggable){
            View grip=new View(owner);
            grip.setBackground(ui.surface(ui.muted,2));
            grip.setAlpha(.46f);
            LinearLayout.LayoutParams size=new LinearLayout.LayoutParams(ui.dp(36),ui.dp(4));
            size.gravity=Gravity.CENTER_HORIZONTAL;
            size.bottomMargin=ui.dp(6);
            content.addView(grip,size);
        }
        LinearLayout header=ui.row();
        heading=ui.text(title,21,true);
        heading.setPadding(0,0,ui.dp(6),0);
        heading.setAccessibilityHeading(true);
        ui.flex(header,heading);
        busy=new ProgressBar(owner,null,android.R.attr.progressBarStyleSmall);
        busy.setVisibility(View.GONE);
        busy.setIndeterminateTintList(ColorStateList.valueOf(ui.accent));
        LinearLayout.LayoutParams progress=new LinearLayout.LayoutParams(ui.dp(22),ui.dp(22));
        progress.setMarginEnd(ui.dp(12));
        header.addView(busy,progress);
        ImageButton close=ui.icon(R.drawable.ic_close,"Закрыть",true);
        close.setOnClickListener(v->cancel());
        header.addView(close,ui.dp(44),ui.dp(44));
        ui.add(content,header,0);
        body=ui.column();ui.add(content,body,0);
        actions=ui.column();ui.add(content,actions,0);
        scroll.addView(content);
        setContentView(scroll);
        // Respect split screen, large type and the resized area above the IME.
        int width=owner.getWindow().getDecorView().getWidth();
        if(width<=0)width=owner.getResources().getDisplayMetrics().widthPixels;
        w.setLayout(Math.min(ui.dp(490),width-ui.dp(20)),WindowManager.LayoutParams.WRAP_CONTENT);
        super.setTitle(title);
    }

    @Override public void show(){
        if(owner.isFinishing() || owner.isDestroyed())return;
        if(owner.sheet!=null && owner.sheet!=this)owner.sheet.dismiss();
        super.show();
        owner.sheet=this;
    }

    @Override public void onStop(){
        if(swipe!=null)swipe.stop();
        if(owner.sheet==this)owner.sheet=null;
        super.onStop();
    }

    @Override public boolean dispatchTouchEvent(MotionEvent event){
        return (swipe!=null && swipe.handle(event)) || super.dispatchTouchEvent(event);
    }

    // Track in fixed window coordinates while the entire scroll view follows the finger.
    private final class Swipe {
        final ScrollView panel;
        final int slop=ViewConfiguration.get(owner).getScaledTouchSlop();
        VelocityTracker velocity;
        float x,y;
        boolean dragging,settling;

        Swipe(ScrollView panel){this.panel=panel;}

        boolean handle(MotionEvent event){
            if(settling)return true;
            int action=event.getActionMasked();
            if(action==MotionEvent.ACTION_DOWN){
                release();
                if(panel.canScrollVertically(-1))return false;
                x=event.getX();y=event.getY();
                velocity=VelocityTracker.obtain();
            }
            if(velocity==null)return false;
            velocity.addMovement(event);
            float dy=event.getY()-y;
            if(action==MotionEvent.ACTION_MOVE){
                if(!dragging){
                    float dx=Math.abs(event.getX()-x);
                    if(Math.max(dx,Math.abs(dy))<=slop)return false;
                    if(dy<=dx || panel.canScrollVertically(-1)){release();return false;}
                    // A switch or button under the finger must not receive the eventual tap.
                    MotionEvent cancel=MotionEvent.obtain(event);
                    cancel.setAction(MotionEvent.ACTION_CANCEL);
                    Sheet.super.dispatchTouchEvent(cancel);
                    cancel.recycle();
                    dragging=true;
                }
                panel.setTranslationY(Math.max(0,dy-slop));
            }else if(action==MotionEvent.ACTION_UP || action==MotionEvent.ACTION_CANCEL ||
                     action==MotionEvent.ACTION_POINTER_DOWN){
                boolean claimed=dragging;
                if(claimed){
                    velocity.computeCurrentVelocity(1000);
                    boolean far=dy-slop>=Math.min(panel.getHeight()*.25f,ui.dp(120));
                    boolean flick=dy>2*slop && velocity.getYVelocity()>ui.dp(800);
                    settle(action==MotionEvent.ACTION_UP && (far || flick));
                }
                release();
                return claimed;
            }
            return dragging;
        }

        void settle(boolean close){
            settling=true;
            float target=close?panel.getHeight():0;
            Runnable finish=()->{
                settling=false;
                if(close && isShowing()){
                    getWindow().setWindowAnimations(0);
                    cancel();
                }
            };
            if(ValueAnimator.areAnimatorsEnabled()){
                panel.animate().translationY(target).setDuration(close?155:190)
                    .setInterpolator(new DecelerateInterpolator()).withEndAction(finish).start();
            }else{
                panel.setTranslationY(target);
                finish.run();
            }
        }

        void release(){
            if(velocity!=null){velocity.recycle();velocity=null;}
            dragging=false;
        }

        void stop(){
            release();
            panel.animate().cancel();
            panel.setTranslationY(0);
            settling=false;
        }
    }

    Sheet busy(boolean waiting){
        busy.setVisibility(waiting?View.VISIBLE:View.GONE);
        return this;
    }

    void heading(String text){
        heading.setText(text);
        setTitle(text);
    }

    Sheet message(String text){
        TextView note=ui.text(text,16,false);
        note.setLineSpacing(ui.dp(2),1);
        ui.add(body,note,12);
        return this;
    }

    void code(String digits){
        TextView code=ui.text(digits,38,true);
        code.setGravity(Gravity.CENTER);
        code.setFontFeatureSettings("tnum");
        code.setTextColor(ui.accent);
        code.setBackground(ui.surface(ui.soft,16));
        code.setPadding(0,ui.dp(12),0,ui.dp(12));
        ui.add(body,code,14);
    }

    Sheet onCancel(Runnable action){
        setOnCancelListener(d->action.run());
        return this;
    }

    Sheet confirm(String title,Runnable run){
        primary=ui.action(title,true);
        primary.setOnClickListener(v->{
            dismiss();
            if(run!=null)run.run();
        });
        ui.add(actions,primary,20);
        return this;
    }

    Button primary(){return primary;}

    Sheet destructive(String title,Runnable run){
        confirm(title,run);
        primary.setBackground(ui.button(ui.dark?0xffba3c39:0xffbf3232,17));
        primary.setTextColor(Color.WHITE);
        return this;
    }

    Sheet alternate(String title,Runnable run){
        Button action=ui.action(title,false);
        action.setOnClickListener(v->{
            dismiss();
            if(run!=null)run.run();
        });
        ui.add(actions,action,actions.getChildCount()==0?16:10);
        return this;
    }

    // Each discovery result owns a stable click target even as more results arrive.
    void option(int icon,String text,String detail,Runnable selected){
        LinearLayout option=ui.row();
        option.setMinimumHeight(ui.dp(56));
        option.setBackground(ui.button(ui.soft,15));
        option.setPadding(ui.dp(14),ui.dp(10),ui.dp(14),ui.dp(10));
        ui.leading(option,icon);
        LinearLayout labels=ui.column();
        ui.add(labels,ui.text(text,16,true),0);
        if(detail!=null)ui.add(labels,ui.text(detail,13,false),2);
        ui.flex(option,labels);
        option.addView(ui.symbol(R.drawable.ic_chevron),ui.dp(20),ui.dp(20));
        option.setOnClickListener(v->{dismiss();selected.run();});
        ui.add(body,option,10);
    }

    void choose(String[] names,java.util.function.IntConsumer onConfirm){
        if(names.length==1){
            message(names[0]);
            confirm("Заменить",()->onConfirm.accept(0)).alternate("Отмена",null);
            return;
        }
        int[] selected={-1};
        confirm("Заменить",()->{if(selected[0]>=0)onConfirm.accept(selected[0]);});
        alternate("Отмена",null);
        primary.setEnabled(false);
        primary.setAlpha(.45f);
        Button[] rows=new Button[names.length];
        for(int i=0;i<names.length;i++){
            int index=i;
            Button row=rows[i]=ui.action(names[i],false);
            row.setGravity(Gravity.START|Gravity.CENTER_VERTICAL);
            row.setCompoundDrawableTintList(ColorStateList.valueOf(ui.accent));
            row.setCompoundDrawablePadding(ui.dp(10));
            row.setOnClickListener(v->{
                selected[0]=index;
                for(Button item:rows){
                    boolean checked=item==row;
                    item.setSelected(checked);
                    item.setBackground(ui.button(checked?ui.soft:ui.paper,15));
                    item.setCompoundDrawablesRelativeWithIntrinsicBounds(0,0,checked?R.drawable.ic_check:0,0);
                }
                primary.setEnabled(true);
                primary.setAlpha(1f);
            });
            row.setBackground(ui.button(ui.paper,15));
            ui.add(body,row,8);
        }
    }
}
