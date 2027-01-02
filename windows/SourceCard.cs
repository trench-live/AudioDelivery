using System;
using System.Drawing;
using System.Windows.Forms;

// The receiver hands out immutable snapshots. Keep the current user gesture
// separate from incoming timeline updates so the thumb never jumps mid-drag.
sealed class SourceCard : Surface {
    const int Steps=10000;
    readonly Func<MediaState,int,int,bool> send;
    readonly Label label;
    readonly DeviceActions actions=new DeviceActions();
    readonly Label caption=UI.Text("",10),detail=UI.Text("",9);
    readonly Label elapsed=UI.Text("",9),duration=UI.Text("",9),percent=UI.Text("",10,true);
    readonly UiButton toggle=new UiButton {Glyph="chevron",Plain=true};
    readonly UiButton previous=new UiButton {Glyph="prev",AccessibleName="Предыдущий трек"};
    readonly UiButton play=new UiButton {Glyph="play",Primary=true};
    readonly UiButton next=new UiButton {Glyph="next",AccessibleName="Следующий трек"};
    readonly UiSlider volume=new UiSlider();
    readonly UiSlider seek=new UiSlider(Steps,100,""){AccessibleName="Позиция воспроизведения"};
    readonly UiGlyph wave=new UiGlyph("wave");
    readonly UiGlyph speaker=new UiGlyph("speaker");
    readonly UiMotion resize;
    int startHeight,endHeight;
    MediaState state,gesture;
    int position;
    bool expanded=true,active,initialized;
    DateTime errorUntil,previewUntil;

    public SourceCard(string name,int level,Action rename,Action forget,Action<int> change,Func<MediaState,int,int,bool> send){
        this.send=send;
        resize=new UiMotion(this,t=>{
            Height=startHeight+(int)Math.Round((endHeight-startHeight)*t);
        });
        Width=432;
        Margin=new Padding(0,0,0,12);
        label=UI.Text(name,12,true);
        label.SetBounds(48,13,276,24);
        wave.SetBounds(12,13,32,28);
        toggle.SetBounds(328,10,36,36);
        actions.SetBounds(375,10,36,36);
        actions.Bind(rename,forget);
        caption.SetBounds(48,38,356,23);
        detail.SetBounds(48,61,356,20);
        toggle.Click+=(s,e)=>{expanded=!expanded;LayoutContent(true);};
        caption.Click+=(s,e)=>{if(toggle.Visible)toggle.PerformClick();};
        detail.Click+=(s,e)=>{if(toggle.Visible)toggle.PerformClick();};
        percent.TextAlign=ContentAlignment.MiddleRight;
        percent.ForeColor=UI.Ink;
        SetLabel(name);
        volume.Value=level;
        percent.Text=volume.Value+" %";
        speaker.Symbol=volume.Value==0?"muted":"speaker";
        volume.ValueChanged+=(s,e)=>{
            percent.Text=volume.Value+" %";
            speaker.Symbol=volume.Value==0?"muted":"speaker";
            change(volume.Value);
        };
        duration.TextAlign=ContentAlignment.MiddleRight;
        seek.MouseDown+=(s,e)=>{if(e.Button==MouseButtons.Left)gesture=state;};
        seek.MouseUp+=(s,e)=>{if(e.Button==MouseButtons.Left){Seek(gesture);gesture=null;}};
        seek.MouseCaptureChanged+=(s,e)=>{if(!seek.Capture)gesture=null;};
        seek.KeyDown+=(s,e)=>{
            if(e.KeyCode==Keys.Left || e.KeyCode==Keys.Right || e.KeyCode==Keys.Home || e.KeyCode==Keys.End)
                Seek(state);
        };
        seek.ValueChanged+=(s,e)=>{
            if(gesture!=null)elapsed.Text=Timestamp(ToMillis(gesture));
        };
        Bind(previous,MediaState.Previous);Bind(next,MediaState.Next);Bind(play,0);
        Controls.AddRange(new Control[]{label,wave,speaker,caption,detail,actions,toggle,volume,percent,elapsed,duration,seek,previous,play,next});
        UpdateContent(false,null,0);
    }
    public void SetLabel(string name){
        if(label.Text==name && actions.AccessibleName!=null)return;
        label.Text=name;
        actions.AccessibleName="Настройки источника "+name;
        volume.AccessibleName="Громкость "+name;
    }
    public void EnableReorder(Action<Control> bind){
        label.AccessibleDescription="Перетащите, чтобы изменить порядок источников";
        label.Cursor=wave.Cursor=Cursors.SizeNS;
        bind(label);
        bind(wave);
    }
    void Bind(UiButton button,int action){
        MediaState pressed=null;
        button.MouseDown+=(s,e)=>{if(e.Button==MouseButtons.Left)pressed=state;};
        button.MouseUp+=(s,e)=>pressed=null;
        button.Click+=(s,e)=>{
            var target=pressed??state;
            if(target==null || !target.SameTrack(state))return;
            int choice=action!=0?action:(target.Flags&MediaState.Playing)!=0?MediaState.Pause:MediaState.Play;
            if(target.Supports(choice))Issue(target,choice,0);
        };
    }
    static string Timestamp(int value){
        int total=value/1000;
        return (total>=3600?total/3600+":"+((total/60)%60).ToString("00"):(total/60).ToString())+":"+(total%60).ToString("00");
    }
    int ToMillis(MediaState track){return (int)((long)seek.Value*track.Duration/Steps);}
    void Seek(MediaState track){
        if(track!=null && track.SameTrack(state) && track.Supports(MediaState.Seek)){
            Issue(track,MediaState.Seek,ToMillis(track));
            previewUntil=DateTime.UtcNow.AddSeconds(1);
            elapsed.Text=Timestamp(ToMillis(track));
        }
    }
    void Issue(MediaState track,int action,int value){
        if(!send(track,action,value))errorUntil=DateTime.UtcNow.AddSeconds(2);
    }
    public void UpdateContent(bool streaming,MediaState current,int currentMs){
        bool changed=!initialized || active!=streaming || state!=current;
        initialized=true;
        if(current==null || !current.SameTrack(state))previewUntil=DateTime.MinValue;
        active=streaming;state=current;
        position=currentMs;
        if(changed)LayoutContent();
        if(DateTime.UtcNow<errorUntil)caption.Text="Команда недоступна";
        else if(state==null)caption.Text=active?"Название неизвестно":"Не в сети";
        else caption.Text=state.Title.Length==0?"Название неизвестно":state.Artist.Length==0?state.Title:state.Artist+" — "+state.Title;
        if(state!=null && expanded && state.Duration>0 && !seek.Capture && DateTime.UtcNow>=previewUntil)UpdatePosition();
    }
    void UpdatePosition(){
        elapsed.Text=Timestamp(position);
        duration.Text=Timestamp(state.Duration);
        seek.Value=(int)((long)position*Steps/state.Duration);
        seek.AccessibleDescription=elapsed.Text+" из "+duration.Text;
    }
    void LayoutContent(bool animate=false){
        SuspendLayout();
        wave.ForeColor=active?UI.Ink:UI.Muted;
        bool hasDuration=state!=null && state.Duration>0;
        bool playing=state!=null && (state.Flags&MediaState.Playing)!=0;
        bool canPlay=state!=null && state.Supports(playing?MediaState.Pause:MediaState.Play);
        bool canPrevious=state!=null && state.Supports(MediaState.Previous);
        bool canNext=state!=null && state.Supports(MediaState.Next);
        int keys=(canPlay?1:0)+(canPrevious?1:0)+(canNext?1:0);
        bool hasTransport=keys>0;
        bool disclose=hasTransport || hasDuration;
        toggle.Visible=disclose;
        caption.Cursor=detail.Cursor=disclose?Cursors.Hand:Cursors.Default;
        toggle.Glyph=expanded?"up":"chevron";
        toggle.AccessibleName=expanded?"Свернуть плеер":"Развернуть плеер";
        toggle.Invalidate();
        caption.ForeColor=state!=null && state.Title.Length>0?UI.TextColor:UI.Muted;
        string secondary=state==null?"":state.App;
        if(state!=null && state.Title.Length==0 && state.Artist.Length>0)secondary=state.Artist+(secondary.Length==0?"":" · "+secondary);
        if(state!=null && (state.Flags&MediaState.Playing)==0)secondary="На паузе"+(secondary.Length==0?"":" · "+secondary);
        detail.Text=secondary;
        detail.Visible=secondary.Length!=0 && (expanded||!disclose);
        int y=secondary.Length!=0 && (expanded||!disclose)?86:64;
        elapsed.Visible=duration.Visible=seek.Visible=expanded && hasDuration;
        seek.Enabled=state!=null && state.Supports(MediaState.Seek);
        if(expanded && hasDuration){
            elapsed.SetBounds(20,y,62,34);duration.SetBounds(350,y,62,34);
            seek.SetBounds(82,y,268,34);
            if(!seek.Capture && DateTime.UtcNow>=previewUntil)UpdatePosition();
            y+=38;
        }
        play.AccessibleName=playing?"Пауза":"Воспроизвести";
        play.Glyph=playing?"pause":"play";
        play.Invalidate();
        previous.Visible=expanded && canPrevious;
        play.Visible=expanded && canPlay;
        next.Visible=expanded && canNext;
        if(expanded && hasTransport){
            int center=216-(keys-1)*33;
            if(canPrevious){previous.SetBounds(center-18,y+3,36,36);center+=66;}
            if(canPlay){play.SetBounds(center-21,y,42,42);center+=66;}
            if(canNext)next.SetBounds(center-18,y+3,36,36);
            y+=48;
        }
        speaker.SetBounds(14,y,28,36);
        volume.SetBounds(44,y,305,36);
        percent.SetBounds(349,y,62,36);
        int nextHeight=y+48;
        if(animate || endHeight!=nextHeight){
            startHeight=Height;
            endHeight=nextHeight;
            resize.Start(animate?185:0);
        }
        ResumeLayout(false);
    }
}
