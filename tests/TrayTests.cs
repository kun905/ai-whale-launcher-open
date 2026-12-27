// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace AIWhale {
    internal sealed partial class MainForm {
        internal void ShowTrayFixture(string signal){
            // Exercise the actual form, menu and notification icon without
            // loading an account, probing Codex or opening a WebView session.
            Shown-=Open;
            ShowInTaskbar=false;
            StartPosition=FormStartPosition.Manual;
            Location=new Point(-9000,-9000);
            EnableTray(signal);
            Show();
        }
        internal void CloseCaptionForTest(){
            var command=Message.Create(Handle,0x0112,new IntPtr(0xf060),IntPtr.Zero);
            WndProc(ref command);
        }
        internal void TrayCommandForTest(bool exit,bool writing=false){
            toolProgress=writing?"protected operation":"";
            try{trayMenu.Items[exit?2:0].PerformClick();}
            finally{toolProgress="";}
        }
    }

    internal static partial class Suite {
        // This opt-in suite uses its own wake signal. It never wakes a real
        // launcher or displays a notification during a regular build.
        static void TrayChecks(){
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string signal=@"Local\AIWhale.TrayTest."+Guid.NewGuid().ToString("N");
            foreach(bool diagnostic in new[]{true,false}){
                using(var special=new MainForm(diagnostic,!diagnostic)){
                    special.ShowTrayFixture(signal);
                    Test(!special.TrayEnabled && !MainForm.RequestRestore(signal),
                        "standalone diagnostic and preview windows have no tray or wake signal");
                    special.CloseCaptionForTest();
                    Test(special.IsDisposed,"standalone caption close still exits");
                }
            }
            using(var host=new MainForm()){
                host.ShowTrayFixture(signal);
                host.CloseCaptionForTest();
                Test(host.TrayEnabled && !host.Visible && !host.IsDisposed,
                    "caption close or Alt+F4 hides the main window without disposing it");
                host.TrayCommandForTest(false);
                Test(host.Visible,"tray menu shows the existing window");
                host.Close();
                Test(!host.Visible && !host.IsDisposed,"ordinary close requests also go to the tray");
                host.RestoreFromTray();
                host.HideToTray();
                Test(!host.Visible && MainForm.RequestRestore(signal),"launch hide allows a second copy to request restore");
                for(int i=0;i<200 && !host.Visible;i++){
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Test(host.Visible && !host.IsDisposed,"second launcher wakes the original window");
                host.HideToTray();
                host.TrayCommandForTest(true,true);
                Test(host.Visible && host.TrayEnabled,"a protected write blocks exit and reveals the window");
                host.CloseCaptionForTest();
                host.TrayCommandForTest(true);
                Test(host.IsDisposed && !host.TrayEnabled,"tray exit closes the form and disposes the notification icon");
            }
            using(var update=new MainForm()){
                update.ShowTrayFixture(signal+".update");
                update.HideToTray();
                update.ExitLauncher();
                Test(update.IsDisposed && !update.TrayEnabled,"programmatic close still exits for update and startup failure");
            }
        }
    }
}
