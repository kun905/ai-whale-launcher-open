using System;
using System.Windows.Forms;
using System.Drawing;

namespace AIWhale {
    static class Program {
        [STAThread]
        static void Main(string[] args) {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
            bool acquired;
            using(var mutex=new System.Threading.Mutex(true,@"Local\AIWhaleLauncher.Main",out acquired)){
                if(!acquired){MessageBox.Show("启动器已打开，请在任务栏查看。","AI Whale");return;}
                try{
                    System.IO.Directory.CreateDirectory(IO.Root);
                    Application.Run(new MainForm());
                }catch(Notice n){MessageBox.Show(n.Message,"AI Whale");}
                catch(Exception){MessageBox.Show("启动失败，请检查本机用户目录是否可用。","AI Whale");}
                finally { mutex.ReleaseMutex(); }
            }
        }
    }
}
