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
                else if(cmd.StartsWith("own ")){
                    r.SetLocalName(cmd=="own -"?null:DeviceNames.Decode(cmd.Substring(4)));
                    Console.WriteLine("saved");
                }
                else if(cmd.StartsWith("alias ")){
                    var fields=cmd.Split(' ');
                    r.SetAlias(fields[1],fields[2]=="-"?null:DeviceNames.Decode(fields[2]));
                    Console.WriteLine("saved");
                }
                else if(cmd.StartsWith("names ")){
                    var source=Array.Find(r.Devices(),d=>d.Id==cmd.Substring(6));
                    Console.WriteLine(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(source.Name))+" "+
                        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(source.Label)));
                }
                else if(cmd=="order")Console.WriteLine(string.Join(" ",Array.ConvertAll(r.Devices(),d=>d.Id)));
                else if(cmd=="reverse"){
                    var snapshot=r.Devices();
                    Array.Reverse(snapshot);
                    Console.WriteLine(r.Reorder(snapshot));
                }
                else if(cmd=="duplicate"){
                    var snapshot=r.Devices();
                    snapshot[1]=snapshot[0];
                    Console.WriteLine(r.Reorder(snapshot));
                }
                else if(cmd.StartsWith("player ") || cmd.StartsWith("seek ")){
                    string[] fields=cmd.Split(' ');
                    int position;
                    var state=r.Player(fields[1],out position);
                    if(fields[0]=="player")Console.WriteLine(state==null?"-":state.Title);
                    else Console.WriteLine(state!=null && r.Command(fields[1],state,MediaState.Seek,34000));
                }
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
