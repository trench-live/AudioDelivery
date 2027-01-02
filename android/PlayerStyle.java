package local.audiodelivery;

import android.animation.ObjectAnimator;
import android.animation.PropertyValuesHolder;
import android.animation.StateListAnimator;
import android.animation.ValueAnimator;
import android.content.res.ColorStateList;
import android.content.res.Configuration;
import android.graphics.Canvas;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.InsetDrawable;
import android.graphics.drawable.RippleDrawable;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.View;
import android.view.animation.DecelerateInterpolator;
import android.widget.*;

/** Shared iPhone-style surfaces, metrics and controls for the two modes. */
final class PlayerStyle {
    final Main owner;
    final boolean dark;
    final int paper,card,accent,contrast,soft,ink,muted,rule;
    static final int PINE=0xff173d33, MINT=0xffbff5cf;
    private Segments tabs;
    PlayerStyle(Main owner){
        this.owner=owner;
        dark=(owner.getResources().getConfiguration().uiMode&Configuration.UI_MODE_NIGHT_MASK)==Configuration.UI_MODE_NIGHT_YES;
        paper=dark?0xff0f1513:0xfff5f8f6;
        card=dark?0xff1d2421:0xffffffff;
        accent=dark?MINT:PINE;
        contrast=dark?PINE:MINT;
        soft=dark?0xff2b3731:0xffe6ece9;
        ink=dark?0xfff6f8f6:0xff161e1a;
        muted=dark?0xffb1bdb7:0xff63706b;
        rule=dark?0xff39433e:0xffe5e9e7;
    }
    int dp(int n){return Math.round(n*owner.getResources().getDisplayMetrics().density);}
    GradientDrawable surface(int color,int radius){
        GradientDrawable bg=new GradientDrawable();bg.setColor(color);bg.setCornerRadius(dp(radius));return bg;
    }
    RippleDrawable button(int color,int radius){
        return new RippleDrawable(ColorStateList.valueOf(0x40789f8c),surface(color,radius),surface(ink,radius));
    }
    LinearLayout column(){
        LinearLayout l=new LinearLayout(owner);l.setOrientation(LinearLayout.VERTICAL);return l;
    }
    LinearLayout card(){
        LinearLayout box=column();box.setBackground(surface(card,26));int p=dp(20);box.setPadding(p,p,p,p);
        return box;
    }
    LinearLayout row(){
        LinearLayout row=new LinearLayout(owner);row.setGravity(Gravity.CENTER_VERTICAL);return row;
    }
    void add(LinearLayout parent,View child,int margin){
        LinearLayout.LayoutParams params=new LinearLayout.LayoutParams(-1,-2);params.topMargin=dp(margin);parent.addView(child,params);
    }
    void flex(LinearLayout parent,View child){parent.addView(child,new LinearLayout.LayoutParams(0,-2,1));}
    void divider(LinearLayout parent,int margin){
        View line=new View(owner);line.setBackgroundColor(rule);
        LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(-1,Math.max(1,dp(1)/2));p.topMargin=dp(margin);parent.addView(line,p);
    }
    TextView text(String value,int size,boolean bold){
        TextView t=new TextView(owner);t.setText(value);t.setTextSize(size);t.setTextColor(bold?ink:muted);
        if(bold)t.setTypeface(null,Typeface.BOLD);
        return t;
    }
    TextView shortText(String value,int size,boolean bold){
        TextView t=text(value,size,bold);t.setMaxLines(1);t.setEllipsize(TextUtils.TruncateAt.END);return t;
    }
    static void update(TextView view,CharSequence value){if(!TextUtils.equals(view.getText(),value))view.setText(value);}
    ImageView symbol(int icon){
        ImageView image=new ImageView(owner);image.setImageResource(icon);image.setColorFilter(accent);
        image.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        return image;
    }
    void leading(LinearLayout row,int icon){
        LinearLayout.LayoutParams params=new LinearLayout.LayoutParams(dp(24),dp(24));params.setMarginEnd(dp(12));
        row.addView(symbol(icon),params);
    }
    private static ValueAnimator scale(View view,float value,int duration){
        return ObjectAnimator.ofPropertyValuesHolder(view,
            PropertyValuesHolder.ofFloat(View.SCALE_X,value),
            PropertyValuesHolder.ofFloat(View.SCALE_Y,value)).setDuration(duration);
    }
    private static void pressFeedback(View view,float pressed){
        if(!ValueAnimator.areAnimatorsEnabled()){view.setStateListAnimator(null);return;}
        StateListAnimator states=new StateListAnimator();
        states.addState(new int[]{android.R.attr.state_pressed,android.R.attr.state_enabled},scale(view,pressed,80));
        states.addState(new int[]{},scale(view,1f,145));
        view.setStateListAnimator(states);
    }
    ImageButton icon(int icon,String description,boolean circle){
        ImageButton b=new ImageButton(owner);b.setScaleType(ImageView.ScaleType.CENTER_INSIDE);
        b.setImageResource(icon);b.setColorFilter(accent);b.setContentDescription(description);
        b.setBackground(button(circle?soft:0,26));b.setPadding(dp(9),dp(9),dp(9),dp(9));
        b.setMinimumWidth(dp(46));b.setMinimumHeight(dp(46));
        pressFeedback(b,0.92f);return b;
    }
    Button action(String title,boolean primary){
        Button b=new Button(owner);b.setText(title);b.setGravity(Gravity.CENTER);b.setAllCaps(false);
        b.setTextSize(primary?17:15);b.setTextColor(primary?contrast:accent);b.setTypeface(null,Typeface.BOLD);
        pressFeedback(b,0.98f);b.setBackground(button(primary?accent:soft,17));
        b.setLetterSpacing(0);b.setMinimumWidth(0);b.setMinWidth(0);
        b.setMinHeight(dp(primary?54:46));b.setPadding(dp(10),dp(8),dp(10),dp(8));
        return b;
    }
    Switch toggle(String label){
        Switch sw=new Switch(owner);sw.setText(label);sw.setTextColor(ink);sw.setTextSize(16);
        sw.setSwitchPadding(dp(12));sw.setMinimumHeight(dp(54));
        // Keep native dragging, checked-state motion and accessibility semantics.
        sw.setShowText(false);sw.setSplitTrack(false);sw.setSwitchMinWidth(dp(52));
        GradientDrawable track=surface(0xffffffff,16);
        track.setSize(dp(52),dp(29));
        int gap=dp(2);
        track.setPadding(gap,gap,gap,gap);
        sw.setTrackDrawable(track);
        sw.setTrackTintList(new ColorStateList(new int[][]{{android.R.attr.state_checked},{}},
            new int[]{dark?0xff399369:PINE,dark?0xff515c56:0xffc9d2cd}));
        GradientDrawable thumb=surface(0xffffffff,14);
        thumb.setSize(dp(25),dp(25));thumb.setStroke(1,0x15173d33);
        sw.setThumbTintList(null);
        sw.setThumbDrawable(new InsetDrawable(thumb,0,gap,0,gap));
        return sw;
    }
    SeekBar slider(String name,int max){
        SeekBar s=new SeekBar(owner);s.setMax(max);s.setContentDescription(name);
        ColorStateList tint=ColorStateList.valueOf(accent);
        s.setProgressTintList(tint);s.setThumbTintList(tint);s.setProgressBackgroundTintList(ColorStateList.valueOf(rule));
        s.setMinimumHeight(dp(44));s.setPadding(dp(12),0,dp(12),0);return s;
    }
    void prepareTabs(LinearLayout row,Button send,Button receive){
        tabs=new Segments(send,receive);
        row.setBackground(tabs);
        for(Button tab:new Button[]{send,receive}){
            tab.setStateListAnimator(null);
            tab.setBackground(button(0,12));
            tab.setPadding(dp(6),dp(8),dp(6),dp(8));
        }
    }
    void selectTab(boolean receive,boolean animate){
        tabs.select(receive,animate);
    }

    // Animate only the backing pill. The two buttons never move or lose focus.
    private final class Segments extends GradientDrawable {
        private final Button send,receive;
        private final GradientDrawable pill=surface(dark?0xff46554d:card,12);
        private final GradientDrawable shadow=surface(0x12173d33,12);
        private final ValueAnimator motion=new ValueAnimator();
        private final int inset=dp(3),drop=dp(1);
        private float fraction;
        Segments(Button send,Button receive){
            this.send=send;this.receive=receive;
            setColor(soft);setCornerRadius(dp(15));
            motion.setDuration(205);
            motion.setInterpolator(new DecelerateInterpolator(1.6f));
            motion.addUpdateListener(a->{fraction=(float)a.getAnimatedValue();invalidateSelf();});
        }
        void select(boolean receiving,boolean animate){
            if((receiving?receive:send).isSelected())return;
            send.setSelected(!receiving);receive.setSelected(receiving);
            send.setTextColor(receiving?muted:ink);receive.setTextColor(receiving?ink:muted);
            send.setTypeface(null,receiving?Typeface.NORMAL:Typeface.BOLD);
            receive.setTypeface(null,receiving?Typeface.BOLD:Typeface.NORMAL);
            motion.cancel();
            float target=receiving?1f:0f;
            if(animate && send.isLaidOut() && send.isShown() && ValueAnimator.areAnimatorsEnabled()){
                motion.setFloatValues(fraction,target);
                motion.start();
            }else{
                fraction=target;invalidateSelf();
            }
        }
        @Override public void draw(Canvas canvas){
            super.draw(canvas);
            int left=Math.round(send.getLeft()+(receive.getLeft()-send.getLeft())*fraction);
            int right=Math.round(send.getRight()+(receive.getRight()-send.getRight())*fraction);
            int bottom=getBounds().bottom-inset;
            shadow.setBounds(left,inset+drop,right,bottom+drop);shadow.draw(canvas);
            pill.setBounds(left,inset,right,bottom);pill.draw(canvas);
        }
    }
}
