// SPDX-License-Identifier: AGPL-3.0-only
// This entry point is compiled into a separate WinExe, embedded in the
// launcher. It never receives a path, URL or a shell command from the caller.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIWhale {
    internal static class UpdateWorker {
        static byte[] Read(string dir,string file,int limit){
            using(var stream=UpdateTarget.Open(Path.Combine(dir,file)))return Net.Read(stream,limit);
        }
        static FileStream Package(string folder,string tag,bool portable){
            var manifest=Updates.VerifyManifest(Read(folder,"manifest.json",4096),Read(folder,"manifest.sig",1024),tag);
            var stream=UpdateTarget.Open(Path.Combine(folder,Updates.FileName(tag,portable)));
            try{
                if(stream.Length<=0 || stream.Length>Updates.Limit)throw new InvalidDataException();
                using(var hash=SHA256.Create()){
                    if(IO.Hex(hash.ComputeHash(stream))!=(portable?manifest.portable:manifest.setup))throw new InvalidDataException();
                }
                stream.Position=0;
                return stream;
            }catch{stream.Dispose();throw;}
        }
        static void Restart(string folder,string version,Mutex gate){
            string exe=Path.Combine(folder,UpdateTarget.Launcher);
            using(UpdateTarget.Open(exe)){
                UpdateTarget.RequireVersion(exe,version);
                gate.Dispose();
                using(var launched=Process.Start(new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=folder})){
                    if(launched==null)throw new Notice("新版已安装，请从安装目录重新打开 AI Whale 启动器。");
                }
            }
        }
        static void Apply(Process parent,string exe,string folder,string tag,bool portable,FileStream file,Mutex gate){
            if(!parent.WaitForExit(30000))throw new Notice("原启动器尚未退出，已停止更新。请关闭启动器后重试。");
            if(!String.Equals(folder,UpdateTarget.Destination(exe,portable),StringComparison.OrdinalIgnoreCase))
                throw new Notice("安装位置有变化，已停止更新。");
            string version=tag.Substring(1);
            Action restart=()=>Restart(folder,version,gate);
            if(portable)PortableUpdate.Apply(folder,file,version,restart);
            else InstalledUpdate.Apply(Path.GetDirectoryName(exe),folder,file.Name,version,restart);
        }
        static int WithWindow(string tag,Action apply){
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            int result=1;
            using(var form=new Form{
                Text="AI Whale 启动器",StartPosition=FormStartPosition.CenterScreen,ClientSize=new Size(370,105),
                FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ControlBox=false,
                Font=new Font("Microsoft YaHei UI",10),BackColor=Color.White,AutoScaleMode=AutoScaleMode.Dpi
            }){
                form.Controls.Add(new Label{Left=22,Top=19,Width=330,Height=30,Text="正在安装 "+tag+"，完成后自动打开启动器"});
                form.Controls.Add(new ProgressBar{Left=23,Top=60,Width=324,Height=9,Style=ProgressBarStyle.Marquee});
                bool finished=false;
                form.FormClosing+=(s,e)=>{if(!finished && e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
                form.Shown+=async (s,e)=>{
                    try{await Task.Run(apply);result=0;}
                    catch(Exception error){
                        var notice=error as Notice;
                        MessageBox.Show(form,notice==null?"更新未能完成，请检查目录权限、可用空间与程序占用后再打开启动器。":notice.Message,
                            "AI Whale 启动器",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                    }finally{finished=true;form.Close();}
                };
                Application.Run(form);
            }
            return result;
        }
        [STAThread]
        static int Main(string[] args){
            try{
                int pid;long start;
                if(args.Length!=5 || !Int32.TryParse(args[0],out pid) || !Int64.TryParse(args[1],out start) ||
                    !Updates.IsNewer(new Updates.Release{tag_name=args[2]},Build.Version) ||
                    (args[3]!="portable" && args[3]!="setup"))return 2;
                string tag=args[2],dir=AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                string id=Path.GetFileName(dir);
                bool portable=args[3]=="portable",created;
                if(!String.Equals(dir,UpdateTarget.Folder(id),StringComparison.OrdinalIgnoreCase))return 2;
                using(var gate=new Mutex(false,UpdateTarget.Gate,out created))
                using(var ready=EventWaitHandle.OpenExisting(UpdateTarget.Gate+id+".ready"))
                using(var commit=EventWaitHandle.OpenExisting(UpdateTarget.Gate+id+".commit"))
                using(var parent=Process.GetProcessById(pid)){
                    if(!created || parent.StartTime.ToUniversalTime().Ticks!=start || parent.HasExited)return 2;
                    string exe=parent.MainModule.FileName;
                    string folder=UpdateTarget.Destination(exe,portable);
                    if(IO.Hash(IO.Utf8.GetBytes(folder))!=args[4])return 2;
                    // Keep the verified file open without write/delete sharing
                    // from the second signature check until setup has finished.
                    int result;
                    using(var file=Package(dir,tag,portable)){
                        if(parent.HasExited || !ready.Set() || !commit.WaitOne(15000))return 2;
                        result=WithWindow(tag,()=>Apply(parent,exe,folder,tag,portable,file,gate));
                    }
                    if(result==0){
                        try{
                            UpdateTarget.Folder(id);
                            foreach(var name in new[]{Updates.FileName(tag,portable),"manifest.json","manifest.sig"})
                                File.Delete(Path.Combine(dir,name));
                        }catch(Exception){} // A locked cache is harmless.
                    }
                    return result;
                }
            }catch(Exception){return 2;} // Before commitment the parent remains open and reports the failure.
        }
    }
}
