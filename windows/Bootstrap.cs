using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;

static class Bootstrap {
    [STAThread]
    static void Main(){RegisterDependencies();Launch();}
    internal static void RegisterDependencies(){
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,args)=>{
            if(new AssemblyName(args.Name).Name!="NAudio")return null;
            using(var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("NAudio.dll"))
            using(var buffer=new MemoryStream()){
                resource.CopyTo(buffer);return Assembly.Load(buffer.ToArray());
            }
        };
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Launch(){PanelWindow.Launch();}
}
