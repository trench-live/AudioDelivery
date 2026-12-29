using System;
using System.Threading;
class Harness {
    static void Main(string[] args) {
        using(var r=new Receiver(args[0],43789)) {
            new Thread(r.Run){IsBackground=true}.Start();Console.WriteLine("ready");
            for(;;) {
                string cmd=Console.ReadLine();
                if(cmd=="digits")Console.WriteLine(r.Digits);
                else if(cmd.StartsWith("allow ")){r.Decide(cmd.Substring(6),true);Console.WriteLine("done");}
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
