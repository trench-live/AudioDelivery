using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.Control;
using PlayerSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using PlayerStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

// GSMTC and all its callbacks stay off the UI and the five-millisecond audio loop.
// The link owns this bridge, so a reconnect cannot reuse a previous user's player.
sealed class MediaPlayerBridge : IDisposable {
    static readonly MediaState Empty=new MediaState(0,0,0,0,"","","");
    readonly Func<bool> share,allowControl;
    readonly Func<int> generation;
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly object gate=new object();
    volatile MediaState current=Empty;
    volatile int currentGeneration;
    volatile bool stopped;
    int nextTrack;
    Request pending;

    public MediaPlayerBridge(Func<bool> share,Func<bool> allowControl,Func<int> generation){
        this.share=share; this.allowControl=allowControl; this.generation=generation;
        var thread=new Thread(Run){Name="Media session",IsBackground=true};
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }
    public MediaState Current {
        get {
            int revision=currentGeneration;
            var value=current;
            long now=clock.ElapsedMilliseconds;
            if(stopped || value.Track==0 || !share() || revision!=generation() || now-value.Received>3000)return Empty;
            if((value.Flags & ~MediaState.Playing)!=0 && !allowControl())return Empty;
            // The wire timer and player sampling are independent. Refreshing a
            // snapshot between polls must not jump the receiver's slider back.
            if((value.Flags & MediaState.Playing)!=0 && value.Duration>0)
                return new MediaState(value.Track,value.Flags,value.PositionAt(now),value.Duration,
                    value.Title,value.Artist,value.App,null,now);
            return value;
        }
    }
    public void Dispose(){
        stopped=true;
        current=Empty;
        lock(gate){pending=null; Monitor.Pulse(gate);}
    }

    sealed class Request {
        public int Track,Action,Position;
        public readonly Stopwatch Age=Stopwatch.StartNew();
    }
    bool Valid(int track,int action,int position){
        var state=Current;
        return allowControl() && track==state.Track && MediaChannel.Valid(state,action,position);
    }
    public void Command(int track,int action,int position){
        if(!Valid(track,action,position))return;
        lock(gate){
            if(stopped)return;
            // Coalesce scrubbing and repeated taps while the system player is busy.
            pending=new Request{Track=track,Action=action,Position=position};
            Monitor.Pulse(gate);
        }
    }

    void Run(){
        // On older Windows the JIT can fail to load the WinRT types before
        // entering the method. Keep that failure outside the audio sender.
        try{MonitorSessions();}catch(Exception){current=Empty;}
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void MonitorSessions(){
        Player player=null;
        Request request=null;
        Stopwatch lastControl=null;
        while(!stopped){
            int delay=800;
            try{
                int revision=generation();
                if(!share()){
                    if(player!=null)player.Dispose();
                    player=null;
                    current=Empty;
                }else{
                    if(player==null)player=new Player();
                    // Re-read both the media item and capabilities before dispatching.
                    var state=player.Read(allowControl(),revision,ref nextTrack,clock);
                    if(stopped)break;
                    current=share()?state:Empty;
                    currentGeneration=revision;
                    if(request!=null && request.Age.ElapsedMilliseconds<1800 &&
                       (lastControl==null || lastControl.ElapsedMilliseconds>=200) &&
                       Valid(request.Track,request.Action,request.Position)){
                        lastControl=Stopwatch.StartNew();
                        player.Control(request);
                        delay=120;
                    }
                }
            }catch(Exception){
                // Missing API, refused access, a hung player or its disappearance
                // are all optional-metadata failures. Never log private titles.
                if(player!=null)player.Dispose();
                current=Empty; player=null; delay=3000;
            }
            lock(gate){
                if(!stopped && pending==null)Monitor.Wait(gate,delay);
                request=pending; pending=null;
            }
        }
        if(player!=null)player.Dispose();
    }

    // Never send a URL, a filesystem path or a raw packaged app identifier.
    internal static string Label(string text,int limit){
        if(String.IsNullOrWhiteSpace(text) || text.Contains("://"))return "";
        if(text.IndexOf('\\')>=0 || text.StartsWith("/") || text.Contains(":/"))
            text=text.Substring(Math.Max(text.LastIndexOf('/'),text.LastIndexOf('\\'))+1);
        var output=new StringBuilder();
        for(int i=0;i<text.Length && limit>0;i++){
            char c=text[i];
            if(Char.IsControl(c) || c=='\u2028' || c=='\u2029')c=' ';
            if((c>='\u202a' && c<='\u202e') || (c>='\u2066' && c<='\u2069'))continue;
            if(Char.IsSurrogate(c)){
                if(!Char.IsSurrogatePair(text,i))continue;
                if(limit<4)break;
                output.Append(c).Append(text[++i]); limit-=4;
            }else{
                limit-=c<128?1:c<2048?2:3;
                if(limit<0)break;
                output.Append(c);
            }
        }
        return output.ToString().Trim();
    }
    internal static string ApplicationLabel(string id){
        if(String.IsNullOrWhiteSpace(id))return "";
        int end=id.IndexOf('!');
        if(end>0)id=id.Substring(0,end).Split('_')[0];
        if(id.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))id=id.Substring(0,id.Length-4);
        id=Label(id,96);
        switch(id.ToLowerInvariant()){
            case "spotifyab.spotifymusic": case "spotify": return "Spotify";
            case "microsoft.zunemusic": case "microsoft.zunevideo": case "wmplayer": return "Медиаплеер";
            case "chrome": return "Google Chrome";
            case "firefox": return "Firefox";
            case "msedge": case "microsoft.microsoftedge": return "Microsoft Edge";
            case "vlc": return "VLC";
            default: return id;
        }
    }

    sealed class Player : IDisposable {
        readonly GlobalSystemMediaTransportControlsSessionManager manager=
            Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
        readonly List<PlayerSession> sessions=new List<PlayerSession>();
        volatile bool changed=true;
        PlayerSession active;
        string title,artist,album;
        int trackNumber,track,generation;
        bool consent;
        TimeSpan start;
        GlobalSystemMediaTransportControlsSessionPlaybackControls controls;

        public Player(){manager.SessionsChanged+=SessionsChanged;}
        void SessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender,SessionsChangedEventArgs args){
            changed=true;
        }
        public void Dispose(){
            try{manager.SessionsChanged-=SessionsChanged;}catch(Exception){}
        }

        static T Wait<T>(IAsyncOperation<T> operation){
            var signal=new TaskCompletionSource<AsyncStatus>();
            operation.Completed=(op,status)=>signal.TrySetResult(status);
            if(!signal.Task.Wait(1500)){operation.Cancel(); throw new TimeoutException();}
            return operation.GetResults();
        }
        PlayerSession Select(){
            // Hold the exact objects while the Windows session list is stable.
            if(changed){
                changed=false;
                sessions.Clear();
                sessions.AddRange(manager.GetSessions());
            }
            PlayerSession selected=null,paused=null;
            foreach(var session in sessions){
                var info=session.GetPlaybackInfo();
                if(info==null)continue;
                if(info.PlaybackStatus==PlayerStatus.Playing){
                    if(selected!=null)return null; // No single player explains the mix.
                    selected=session;
                }else if(info.PlaybackStatus==PlayerStatus.Paused && session==active){
                    // Don't expose unrelated paused history when a new stream starts.
                    paused=session;
                }
            }
            return selected??paused;
        }
        public MediaState Read(bool enabled,int revision,ref int serial,Stopwatch clock){
            var session=Select();
            if(session==null){active=null;return Empty;}
            var media=Wait(session.TryGetMediaPropertiesAsync());
            if(media==null){active=null;return Empty;}
            var info=session.GetPlaybackInfo();
            bool playing=info.PlaybackStatus==PlayerStatus.Playing;
            if(!playing && (info.PlaybackStatus!=PlayerStatus.Paused || active!=session)){
                active=null;return Empty;
            }
            if(active!=session || generation!=revision || consent!=enabled || title!=media.Title || artist!=media.Artist ||
               album!=media.AlbumTitle || trackNumber!=media.TrackNumber){
                active=session; generation=revision; consent=enabled; title=media.Title; artist=media.Artist;
                album=media.AlbumTitle; trackNumber=media.TrackNumber;
                serial=serial==Int32.MaxValue?1:serial+1;
                track=serial;
            }
            var timeline=session.GetTimelineProperties();
            int duration=0,position=0;
            if(timeline!=null){
                start=timeline.StartTime;
                double length=(timeline.EndTime-start).TotalMilliseconds;
                if(length>0 && length<=Int32.MaxValue){
                    duration=(int)length;
                    double offset=(timeline.Position-start).TotalMilliseconds;
                    double elapsed=(DateTimeOffset.UtcNow-timeline.LastUpdatedTime).TotalMilliseconds;
                    double rate=info.PlaybackRate??1;
                    if(playing && elapsed>0 && elapsed<length && rate>0 && rate<=16)offset+=elapsed*rate;
                    position=(int)Math.Max(0,Math.Min(duration,offset));
                }
            }
            controls=info.Controls;
            int actions=playing?MediaState.Playing:0;
            if(enabled && controls!=null){
                if(!playing && (controls.IsPlayEnabled || controls.IsPlayPauseToggleEnabled))actions|=MediaState.Play;
                if(playing && (controls.IsPauseEnabled || controls.IsPlayPauseToggleEnabled))actions|=MediaState.Pause;
                if(controls.IsPreviousEnabled)actions|=MediaState.Previous;
                if(controls.IsNextEnabled)actions|=MediaState.Next;
                if(duration>0 && controls.IsPlaybackPositionEnabled)actions|=MediaState.Seek;
            }
            return new MediaState(track,actions,position,duration,Label(title,320),Label(artist,180),
                                  ApplicationLabel(session.SourceAppUserModelId),null,clock.ElapsedMilliseconds);
        }
        public void Control(Request request){
            if(changed)return;
            switch(request.Action){
                case MediaState.Play: Wait(controls.IsPlayEnabled?active.TryPlayAsync():active.TryTogglePlayPauseAsync());break;
                case MediaState.Pause: Wait(controls.IsPauseEnabled?active.TryPauseAsync():active.TryTogglePlayPauseAsync());break;
                case MediaState.Previous: Wait(active.TrySkipPreviousAsync());break;
                case MediaState.Next: Wait(active.TrySkipNextAsync());break;
                case MediaState.Seek:
                    var time=start+TimeSpan.FromMilliseconds(request.Position);
                    var timeline=active.GetTimelineProperties();
                    if(timeline==null || time<timeline.MinSeekTime ||
                       (timeline.MaxSeekTime>timeline.MinSeekTime && time>timeline.MaxSeekTime))return;
                    Wait(active.TryChangePlaybackPositionAsync(time.Ticks));break;
            }
        }
    }
}
