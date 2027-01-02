using System;
using System.Reflection;
using System.Windows.Forms;

// Compile with Theme.cs, PopupMenus.cs and the app.ico / app.png resources. Exercise the
// actual WinForms events on an STA thread without showing a window or menu.
static class UiSelectTest {
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);}
    static void Raise(object target,string method,object args){
        target.GetType().GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance)
            .Invoke(target,new object[]{args});
    }
    static Control Option(ToolStripDropDown popup,int index){
        Check(popup.Items.Count==1,"one control host");
        var host=(ToolStripControlHost)popup.Items[0];
        return ((ScrollArea)host.Control).Content.Controls[index];
    }
    [STAThread]
    static void Main(){
        var select=new UiSelect();
        select.SetItems(new[]{"A","B"},"A");
        var menu=select.PrepareMenu();
        var stale=Option(menu,1);
        Raise(menu,"OnClosed",new ToolStripDropDownClosedEventArgs(ToolStripDropDownCloseReason.AppClicked));
        Check(!menu.IsDisposed,"Closed must not dispose its sender");
        select.SetItems(new[]{"C","D"},"C");
        Raise(stale,"OnClick",EventArgs.Empty);
        Check((string)select.SelectedItem=="C","stale option ignored");
        Check(select.PrepareMenu()==menu && stale.IsDisposed,"replace old rows only between openings");
        int changes=0;
        select.SelectedIndexChanged+=(s,e)=>{changes++;select.SetItems(new[]{"D"},"D");};
        Raise(Option(menu,1),"OnClick",EventArgs.Empty);
        Check(changes==1 && (string)select.SelectedItem=="D","refresh from selection handler");
        for(int i=0;i<20;i++){
            Check(select.PrepareMenu()==menu && Option(menu,0).Text=="D","menu reuse");
            Raise(menu,"OnClosed",new ToolStripDropDownClosedEventArgs(ToolStripDropDownCloseReason.Keyboard));
        }
        select.Dispose();
        Check(menu.IsDisposed,"released by owner");
        var dialog=new UiWindow("Test",380,300);
        select=new UiSelect();
        dialog.Controls.Add(select);
        select.SetItems(new[]{"A","B"},"A");
        menu=select.PrepareMenu();
        select.SelectedIndexChanged+=(s,e)=>dialog.Dispose();
        Raise(Option(menu,1),"OnClick",EventArgs.Empty);
        Check(dialog.IsDisposed && select.IsDisposed && menu.IsDisposed,"dialog close from selection");
        Console.WriteLine("PASS: dropdown close, reuse, refresh, stale selection and dialog disposal");

        using(var choices=new UiSelect {Width=344}){
            choices.SetItems(new[]{"A","B","C"},"B");
            menu=choices.PrepareMenu();
            var area=(ScrollArea)((ToolStripControlHost)menu.Items[0]).Control;
            Check(area.Content.Width==area.Width && Option(menu,1).Right==area.Width,"short list fits");
            Check(Option(menu,1).AccessibleDescription!=null && Option(menu,0).AccessibleDescription==null,"selected option");
            choices.SetItems(new[]{"A","B","C","D","E","F","G"},"B");
            menu=choices.PrepareMenu();
            area=(ScrollArea)((ToolStripControlHost)menu.Items[0]).Control;
            Check(area.Content.Width<area.Width && Option(menu,6).Right==area.Content.Width,"scrollbar clearance");
            Raise(menu,"ProcessDialogKey",Keys.End);
            Check(area.Content.Bottom==area.Height,"last option visible");
            Raise(menu,"ProcessDialogKey",Keys.Home);
            Check(area.Content.Top==0 && (string)choices.SelectedItem=="B","navigation does not commit");
        }
        var input=new TextBox {Text="Test",ReadOnly=true};
        EditMenu.Bind(input);
        input.SelectAll();
        var edit=input.ContextMenuStrip;
        Raise(edit,"OnOpening",new System.ComponentModel.CancelEventArgs());
        Check(edit.Items[2].Enabled && !edit.Items[1].Enabled && !edit.Items[3].Enabled,"read-only actions");
        input.Dispose();
        Check(edit.IsDisposed,"text menu lifetime");
        Console.WriteLine("PASS: menu geometry, keyboard scrolling, text actions and disposal");
    }
}
