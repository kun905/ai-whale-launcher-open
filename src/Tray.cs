// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Security.AccessControl;
using System.Threading;
using System.Windows.Forms;

namespace AIWhale {
    internal sealed partial class MainForm {
        NotifyIcon trayIcon;
        ContextMenuStrip trayMenu;
        string trayWarning;
        EventWaitHandle trayWake;
        RegisteredWaitHandle trayWait;
        bool exiting;

        internal bool TrayEnabled {get{return trayIcon!=null && trayIcon.Visible;}}

        // The main mutex still decides who owns the launcher. A second copy
        // can only ask that window to show itself, never pass it commands.
        internal static bool RequestRestore(string name){
            try{
                EventWaitHandle signal;
                if(!EventWaitHandle.TryOpenExisting(name,EventWaitHandleRights.Modify,out signal))return false;
                using(signal)return signal.Set();
            }catch(UnauthorizedAccessException){return false;}
            catch(System.IO.IOException){return false;}
        }

        internal void EnableTray(string name){
            if(diagnosticOnly || previewOnly || TrayEnabled)return;
            trayMenu=new ContextMenuStrip{ShowImageMargin=false};
            trayMenu.Items.Add("显示启动器",null,(s,e)=>RestoreFromTray());
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("退出",null,(s,e)=>ExitFromTray());
            trayIcon=new NotifyIcon{Text=Text,Icon=Icon,ContextMenuStrip=trayMenu};
            trayIcon.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left)RestoreFromTray();};
            trayIcon.BalloonTipClicked+=(s,e)=>RestoreFromTray();
            Disposed+=(s,e)=>DisposeTray();
            trayIcon.Visible=true;
            // An unavailable wake signal must not prevent opening the UI.
            try{trayWake=new EventWaitHandle(false,EventResetMode.AutoReset,name);}
            catch(UnauthorizedAccessException){return;}
            catch(WaitHandleCannotBeOpenedException){return;}
            catch(System.IO.IOException){return;}
            trayWait=ThreadPool.RegisterWaitForSingleObject(trayWake,(state,expired)=>{
                // Shutdown can race the wake message after the form is gone.
                try{BeginInvoke(new Action(RestoreFromTray));}
                catch(InvalidOperationException){}
            },null,Timeout.Infinite,false);
        }

        void DisposeTray(){
            if(trayWait!=null){trayWait.Unregister(null);trayWait=null;}
            if(trayWake!=null){trayWake.Dispose();trayWake=null;}
            if(trayIcon!=null){trayIcon.Visible=false;trayIcon.Dispose();trayIcon=null;}
            if(trayMenu!=null){trayMenu.Dispose();trayMenu=null;}
        }

        // Only explicit exit, updater handoff and startup failure should end
        // the main window's lifetime. A cancelled exit is not permission for
        // the next click on the title bar to terminate the application.
        internal void ExitLauncher(){
            exiting=true;
            try{Close();}
            finally{exiting=false;}
        }

        internal void HideToTray(string warning=null){
            if(!TrayEnabled || IsDisposed || Disposing)return;
            Hide();
            if(!String.IsNullOrWhiteSpace(warning)){
                // Windows may suppress notifications. Keep the message ready
                // for the next restore even when the balloon never appears.
                trayWarning=warning;
                try{trayIcon.ShowBalloonTip(7000,Text,warning,ToolTipIcon.Warning);}
                catch(System.ComponentModel.Win32Exception){}
                catch(InvalidOperationException){}
            }
        }

        internal void RestoreFromTray(){
            if(!TrayEnabled || IsDisposed || Disposing)return;
            if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
            if(!Visible)Show();
            Activate();
            if(trayWarning!=null){Tip(trayWarning);trayWarning=null;}
        }

        void ExitFromTray(){
            // Keep existing close guards for writes, installs and updates.
            // A blocked exit should never leave the explanation hidden.
            ExitLauncher();
            if(!IsDisposed && !Disposing && !Visible)RestoreFromTray();
        }
    }
}
