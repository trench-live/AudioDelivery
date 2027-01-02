using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Compile with Theme.cs, PopupMenus.cs and the app.ico / app.png resources.
// Exercise the real WinForms modal loop without sending input to the desktop.
static class SettingsWindowTest {
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr handle);

    [STAThread]
    static void Main(){
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        using(var owner=new UiWindow("Main",480,708,true)){
            owner.StartPosition=FormStartPosition.Manual;
            owner.Location=new Point(-16000,-16000);
            owner.ShowInTaskbar=false;
            var minus=owner.Controls.OfType<UiButton>().Single(b=>b.Glyph=="minus");
            owner.Show();
            for(int x=minus.Left;x<minus.Right;x++){
                if(owner.GetChildAtPoint(new Point(x,minus.Top+minus.Height/2))!=minus)
                    throw new Exception("Minimize button is covered");
            }
            minus.PerformClick();
            if(owner.WindowState!=FormWindowState.Minimized)throw new Exception("Window did not minimize");
            owner.WindowState=FormWindowState.Normal;
            using(var settings=new UiWindow("Settings",420,384){DismissOnBackdrop=true}){
                settings.Shown+=(s,e)=>settings.BeginInvoke(new Action(()=>{
                    var shade=Array.Find(owner.OwnedForms,f=>f!=settings && f.Visible);
                    if(shade==null || !IsWindowEnabled(shade.Handle) || IsWindowEnabled(owner.Handle))
                        throw new Exception("Backdrop must be clickable and owner disabled");
                    typeof(Control).GetMethod("OnMouseClick",BindingFlags.NonPublic|BindingFlags.Instance)
                        .Invoke(shade,new object[]{new MouseEventArgs(MouseButtons.Left,1,16,16,0)});
                    if(settings.DialogResult==DialogResult.None)settings.DialogResult=DialogResult.Abort;
                }));
                if(settings.ShowDialog(owner)!=DialogResult.Cancel || !IsWindowEnabled(owner.Handle))
                    throw new Exception("Backdrop did not dismiss settings");
            }
            if(owner.OwnedForms.Length!=0)throw new Exception("Backdrop still open");
        }
        Console.WriteLine("PASS: minimize hit area, modal backdrop, cancellation and cleanup");
    }
}
