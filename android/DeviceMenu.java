package local.audiodelivery;

import android.animation.ValueAnimator;
import android.view.Gravity;
import android.view.View;
import android.widget.*;

/** A compact, focusable action list anchored to the device's ellipsis. */
final class DeviceMenu implements View.OnAttachStateChangeListener {
    private final PlayerStyle ui;
    private final View anchor;
    private final LinearLayout list;
    private final PopupWindow window;

    DeviceMenu(Main owner,View anchor){
        ui=owner.ui;
        this.anchor=anchor;
        list=ui.column();
        int inset=ui.dp(6);
        list.setPadding(inset,inset,inset,inset);
        ScrollView scroll=new ScrollView(owner);
        scroll.addView(list);
        int available=owner.getWindow().getDecorView().getWidth()-ui.dp(24);
        window=new PopupWindow(scroll,Math.min(available,ui.dp(252)),-2,true);
        // A floating menu often covers a card of the same colour in dark mode.
        android.graphics.drawable.GradientDrawable surface=ui.surface(ui.dark?0xff29342f:ui.card,21);
        surface.setStroke(Math.max(1,ui.dp(1)/2),ui.dark?0xff425149:ui.rule);
        window.setBackgroundDrawable(surface);
        window.setOutsideTouchable(true);
        window.setIsClippedToScreen(true);
        window.setElevation(ui.dp(12));
        window.setAnimationStyle(ValueAnimator.areAnimatorsEnabled()?R.style.DeviceMenuMotion:0);
        window.setOnDismissListener(()->anchor.removeOnAttachStateChangeListener(this));
    }

    void add(String title,int icon,Runnable run){
        boolean forget=icon==R.drawable.ic_trash;
        if(forget)ui.divider(list,0);
        int color=forget?(ui.dark?0xffff8880:0xffba302d):ui.ink;
        LinearLayout row=ui.row();
        row.setMinimumHeight(ui.dp(48));
        row.setPadding(ui.dp(12),ui.dp(8),ui.dp(12),ui.dp(8));
        row.setBackground(ui.button(0,14));
        row.setFocusable(true);
        TextView text=ui.text(title,16,false);
        text.setTextColor(color);
        ui.flex(row,text);
        ImageView mark=ui.symbol(icon);
        mark.setColorFilter(forget?color:ui.accent);
        row.addView(mark,ui.dp(21),ui.dp(21));
        row.setOnClickListener(v->{
            window.dismiss();
            if(anchor.isAttachedToWindow() && anchor.isEnabled())run.run();
        });
        ui.add(list,row,0);
    }
    void show(){
        if(!anchor.isAttachedToWindow())return;
        anchor.addOnAttachStateChangeListener(this);
        window.showAsDropDown(anchor,0,ui.dp(2),Gravity.END);
    }
    @Override public void onViewAttachedToWindow(View view){}
    @Override public void onViewDetachedFromWindow(View view){window.dismiss();}
}
