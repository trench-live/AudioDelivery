using System;
using System.Threading;

// Keep test events out of the signed-in user's diagnostics log.
static class Diagnostics {
    public static void Add(string message){Console.Error.WriteLine(message);}
}

class Harness {
    static void Main(string[] args) {
        using(var r=new Receiver(args[0],43789)) {
            new Thread(r.Run){IsBackground=true}.Start();Console.WriteLine("ready");
            for(;;) {
                string cmd=Console.ReadLine();
                if(cmd=="digits")Console.WriteLine(r.Digits);
                else if(cmd.StartsWith("allow ")){r.Decide(cmd.Substring(6),true);Console.WriteLine("done");}
                else if(cmd=="choices")Console.WriteLine(r.Replacements(r.Pending).Length);
                else if(cmd.StartsWith("replace ")){
                    var old=Array.Find(r.Devices(),d=>d.Id==cmd.Substring(8));
                    Console.WriteLine(old!=null && r.Decide(r.Pending,true,old));
                }
                else if(cmd.StartsWith("level ")){
                    var f=cmd.Split(' ');
                    if(f.Length==3)r.SetVolume(f[1],int.Parse(f[2]));
                    Console.WriteLine(r.Volume(f[1]));
                }
                else if(cmd.StartsWith("has "))Console.WriteLine(Array.Exists(r.Devices(),d=>d.Id==cmd.Substring(4)));
                else if(cmd=="count")Console.WriteLine(r.Devices().Length);
                else if(cmd.StartsWith("volume ")){var f=cmd.Split(' ');r.SetVolume(r.Devices()[int.Parse(f[1])].Id,int.Parse(f[2]));Console.WriteLine("set");}
                else if(cmd.StartsWith("active "))Console.WriteLine(r.IsActive(r.Devices()[int.Parse(cmd.Substring(7))].Id));
                else if(cmd=="state")Console.WriteLine(r.Status);
                else if(cmd=="resume"){r.Resume();Console.WriteLine("done");}
                else if(cmd=="forget"){r.Forget(r.Devices()[0].Id);Console.WriteLine("forgot");}
                else break;
            }
        }
    }
}
