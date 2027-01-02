using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

static class Diagnostics {
    public const string Version="0.5.6";
    static readonly object gate=new object();
    static readonly Queue<string> lines=new Queue<string>();
    static readonly string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AudioDelivery","events.log");
    static readonly Timer writer;
    static bool dirty;
    static readonly Queue<string> recent=new Queue<string>();
    static string preview;
    static void Remember(string line){
        int split=line.IndexOf(" · ",StringComparison.Ordinal);
        if(split<19)return;
        string message=line.Substring(split+3);
        if(message.StartsWith("Источник ",StringComparison.Ordinal))return;
        if(message.StartsWith("Сеанс завершён ·",StringComparison.Ordinal))message="Сеанс завершён";
        recent.Enqueue(line.Substring(11,8)+"   "+message);
        if(recent.Count>8)recent.Dequeue();
        preview=null;
    }
    public static string Recent(){lock(gate)return preview??(preview=string.Join("\n\n",recent.Reverse().ToArray()));}
    static Diagnostics(){
        try{if(File.Exists(path))foreach(var line in File.ReadAllLines(path).Reverse().Take(1000).Reverse()){lines.Enqueue(line);Remember(line);}}catch(IOException){}catch(UnauthorizedAccessException){}
        Add("Windows "+Version+" · запуск");writer=new Timer(_=>Flush(),null,5000,5000);
    }
    public static void Add(string message){lock(gate){string line=DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz")+" · "+message;lines.Enqueue(line);Remember(line);while(lines.Count>1000)lines.Dequeue();dirty=true;}}
    public static string Read(){lock(gate)return string.Join(Environment.NewLine,lines.ToArray());}
    public static void Flush(){string content;lock(gate){if(!dirty)return;content=string.Join(Environment.NewLine,lines.ToArray());dirty=false;}
        try{Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllText(path,content);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
