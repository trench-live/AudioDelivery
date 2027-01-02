// Compile with MediaPlayerBridge, MediaChannel, Receiver, SecureReceiver, AudioSession,
// Diagnostics and /r:System.Security.dll. Deliberately omit the Windows.*.winmd files.
// No real media sessions, files, devices or playback are accessed by these tests.
using System;
using System.Threading;
using Windows.Media.Control;
using Manager=Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session=Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status=Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Windows.Foundation {
    enum AsyncStatus { Completed }
    interface IAsyncOperation<T> {
        Action<IAsyncOperation<T>,AsyncStatus> Completed {set;}
        void Cancel();
        T GetResults();
    }
    sealed class MockOperation<T> : IAsyncOperation<T> {
        readonly T result;
        public MockOperation(T value){result=value;}
        public Action<IAsyncOperation<T>,AsyncStatus> Completed {set{value(this,AsyncStatus.Completed);}}
        public void Cancel(){}
        public T GetResults(){return result;}
    }
}
namespace Windows.Media.Control {
    using Windows.Foundation;
    enum GlobalSystemMediaTransportControlsSessionPlaybackStatus { Playing, Paused }
    sealed class GlobalSystemMediaTransportControlsSessionPlaybackControls {
        public bool IsPlayEnabled=true,IsPauseEnabled=true,IsPlayPauseToggleEnabled=false;
        public bool IsNextEnabled=true,IsPreviousEnabled=true,IsPlaybackPositionEnabled=true;
    }
    sealed class SessionsChangedEventArgs {}
    sealed class GlobalSystemMediaTransportControlsSessionManager {
        public static readonly Manager Instance=new Manager();
        public static IAsyncOperation<Manager> RequestAsync(){return new MockOperation<Manager>(Instance);}
        public event Action<Manager,SessionsChangedEventArgs> SessionsChanged;
        Session[] sessions=new Session[0];
        public Session[] GetSessions(){return sessions;}
        public void Show(params Session[] items){
            sessions=items;
            var changed=SessionsChanged;
            if(changed!=null)changed(this,null);
        }
    }
    sealed class GlobalSystemMediaTransportControlsSession {
        public GlobalSystemMediaTransportControlsSessionPlaybackControls Controls=
            new GlobalSystemMediaTransportControlsSessionPlaybackControls();
        public volatile Status PlaybackStatus=Status.Paused;
        public string Title="One",Artist="Artist",AlbumTitle="Album",SourceAppUserModelId="vlc.exe";
        public int TrackNumber=1;
        public TimeSpan StartTime=TimeSpan.FromSeconds(10),EndTime=TimeSpan.FromSeconds(70),
            MinSeekTime=TimeSpan.FromSeconds(10),MaxSeekTime=TimeSpan.FromSeconds(70),Position=TimeSpan.FromSeconds(12);
        public DateTimeOffset LastUpdatedTime=DateTimeOffset.UtcNow;
        public double? PlaybackRate=1;
        public Session GetPlaybackInfo(){return this;}
        public Session GetTimelineProperties(){return this;}
        public IAsyncOperation<Session> TryGetMediaPropertiesAsync(){return new MockOperation<Session>(this);}
        public volatile string Last="";
        IAsyncOperation<bool> Act(string action){Last=action;return new MockOperation<bool>(true);}
        public IAsyncOperation<bool> TrySkipPreviousAsync(){return Act("previous");}
        public IAsyncOperation<bool> TrySkipNextAsync(){return Act("next");}
        public IAsyncOperation<bool> TryTogglePlayPauseAsync(){return Act("toggle");}
        public IAsyncOperation<bool> TryPlayAsync(){PlaybackStatus=Status.Playing;return Act("play");}
        public IAsyncOperation<bool> TryPauseAsync(){PlaybackStatus=Status.Paused;return Act("pause");}
        public IAsyncOperation<bool> TryChangePlaybackPositionAsync(long ticks){return Act("seek "+ticks);}
    }
}
static class MediaPlayerBridgeTest {
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    static void Await(Func<bool> test,string message){Check(SpinWait.SpinUntil(test,4000),message);}
    static volatile int access=1;
    static void Main(){
        Check(MediaPlayerBridge.Label("https://example.org/private",80)=="","URL");
        Check(MediaPlayerBridge.Label(@"C:\Music\sample.mp3",80)=="sample.mp3","file path");
        Check(MediaPlayerBridge.Label("Я🎧",5)=="Я","UTF-8 bound");
        var s=new Session { PlaybackStatus=Status.Playing };
        Manager.Instance.Show(s,new Session());
        var bridge=new MediaPlayerBridge(()=>(access&1)!=0,()=>(access&3)==3,()=>access);
        using(bridge){
            Await(()=>bridge.Current.Track>0,"active");
            var first=bridge.Current;
            Check(first.Title=="One" && first.App=="VLC" && first.Duration==60000,"metadata");
            Check(first.Flags==MediaState.Playing,"controls disabled");
            access=7;
            Await(()=>bridge.Current.Track>first.Track && bridge.Current.Supports(MediaState.Seek),"consent");
            int track=bridge.Current.Track;
            bridge.Command(track,MediaState.Pause,0);
            Await(()=>bridge.Current.Supports(MediaState.Play),"paused player retained");
            Check(s.Last=="pause" && bridge.Current.Track==track,"correct paused player");
            Thread.Sleep(210);
            bridge.Command(track,MediaState.Seek,1234);
            Await(()=>s.Last=="seek "+TimeSpan.FromMilliseconds(11234).Ticks,"relative seek");
            Thread.Sleep(210);
            s.Title="Two";
            bridge.Command(track,MediaState.Next,0);
            Await(()=>bridge.Current.Track>track,"track change");
            Check(s.Last.StartsWith("seek "),"stale track command");
            s.PlaybackStatus=Status.Playing;
            Manager.Instance.Show(s,new Session { PlaybackStatus=Status.Playing });
            Await(()=>bridge.Current.Track==0,"ambiguous players");
            Manager.Instance.Show(s);
            Await(()=>bridge.Current.Title=="Two","resumed");
            var active=bridge.Current;
            access=11; // stale commands invalidated even if controls were quickly re-enabled
            bridge.Command(active.Track,MediaState.Next,0);
            Await(()=>bridge.Current.Track>active.Track,"rapid permission change");
            Check(s.Last.StartsWith("seek "),"revoked command");
            access=12;
            Check(bridge.Current.Track==0,"opt out");
        }
        Console.WriteLine("PASS: mock Windows players, consent, conflicts, pause, seek and stale commands.");
    }
}
