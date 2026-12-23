// SPDX-License-Identifier: AGPL-3.0-only
// Write only to a local destination supplied by the native save dialog.
using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace AIWhale {
    internal static class ExportFile {
        static string Validate(string source,string path,bool markdown){
            string extension=markdown?".md":".txt";
            string full=LocalProject.Normalize(path);
            if(full==null || !String.Equals(full,path,StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetExtension(full),extension,StringComparison.OrdinalIgnoreCase) ||
                String.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(full)) ||
                LocalProject.Inside(full,source) || LocalProject.Inside(full,IO.Root))
                throw new InvalidDataException();
            string dir=Path.GetDirectoryName(full);
            var drive=new DriveInfo(Path.GetPathRoot(dir));
            if(drive.DriveType!=DriveType.Fixed && drive.DriveType!=DriveType.Removable)
                throw new InvalidDataException();
            for(var current=new DirectoryInfo(dir);current!=null;current=current.Parent){
                if(!current.Exists || (current.Attributes&FileAttributes.ReparsePoint)!=0 ||
                    current.Name.Equals(".codex",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
            }
            return dir;
        }
        internal static string Pick(IWin32Window owner,string source,bool markdown){
            using(var dialog=new SaveFileDialog{
                Title=markdown?"导出对话 · 包含私人正文，同名自动编号":"保存已预览的匿名报告 · 同名自动编号",
                Filter=markdown?"Markdown 文档 (*.md)|*.md":"文本文件 (*.txt)|*.txt",
                DefaultExt=markdown?"md":"txt",AddExtension=true,CheckPathExists=true,
                RestoreDirectory=true,OverwritePrompt=false,DereferenceLinks=false,
                FileName=markdown?"Codex 对话.md":"AI Whale 匿名报告.txt"}){
                dialog.FileOk+=(sender,e)=>{
                    try{Validate(source,dialog.FileName,markdown);}
                    catch(Exception){
                        e.Cancel=true;
                        MessageBox.Show(owner,"请选择本机普通文件夹，避开 Codex 和启动器数据目录，文件名应以 "+
                            (markdown?".md":".txt")+" 结尾。","选择保存位置",MessageBoxButtons.OK,MessageBoxIcon.Information);
                    }
                };
                return dialog.ShowDialog(owner)==DialogResult.OK?dialog.FileName:null;
            }
        }
        // A same-directory move publishes the complete file without replacing
        // an existing destination, including one created during the export.
        internal static int Save(string source,string path,bool markdown,Action<TextWriter> write,CancellationToken stop){
            stop.ThrowIfCancellationRequested();
            string dir=Validate(source,path,markdown);
            string temp=Path.Combine(dir,".whale-"+Guid.NewGuid().ToString("N")+".tmp");
            bool owned=false;
            try{
                using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536)){
                    owned=true;
                    using(var text=new StreamWriter(file,IO.Utf8,65536,true))write(text);
                    file.Flush(true);
                }
                Validate(source,path,markdown);
                for(int n=1;n<=1000;n++){
                    stop.ThrowIfCancellationRequested();
                    var name=n==1?path:Path.Combine(dir,Path.GetFileNameWithoutExtension(path)+" ("+n+")"+Path.GetExtension(path));
                    try{File.Move(temp,name);}
                    catch(IOException ex){
                        int error=ex.HResult&65535;
                        if(error==80 || error==183)continue;
                        throw;
                    }
                    owned=false;
                    return n;
                }
                throw new IOException();
            }finally{if(owned)File.Delete(temp);}
        }
    }
}
