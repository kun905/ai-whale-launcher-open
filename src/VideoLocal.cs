// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;
using FilePath=System.IO.Path;

namespace AIWhale {
    // One immutable selection per operation. Only the bytes checked here may
    // be sent after consent, even if the original path is replaced meanwhile.
    internal sealed class VideoLocal {
        internal readonly string Path,Kind,Mime,Sha256;
        internal readonly byte[] Bytes;
        VideoLocal(string path,string kind,string mime,byte[] bytes){
            Path=path;Kind=kind;Mime=mime;Bytes=bytes;Sha256=IO.Hash(bytes);
        }
        static Notice Invalid(){
            return new Notice("VIDEO_LOCAL_FILE · 无法读取该素材。请从本地磁盘选择普通文件，勿使用链接、配置目录或网络路径。");
        }
        static Notice FormatError(){
            return new Notice("VIDEO_LOCAL_FORMAT · 请检查素材类型、后缀及内容。支持 JPG、PNG、静态 WebP、MP4、WAV 和 MP3。");
        }
        static bool Under(string path,string root){
            return !String.IsNullOrWhiteSpace(root) &&
                path.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
        }
        static readonly Regex ProtectedName=new Regex(
            @"^(?:\.ssh|\.git|\.codex|\.gnupg|\.aws|\.azure|\.kube|\.config|\.env(?:\..*)?|(?:con|prn|aux|nul|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³]) *(?:\..*)?)$",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        static string LocalPath(string input){
            if(String.IsNullOrWhiteSpace(input) || input.Length>4096 || input.Trim()!=input ||
                input.Any(c=>Char.IsControl(c) || Char.GetUnicodeCategory(c)==UnicodeCategory.Format ||
                    c=='\u2028' || c=='\u2029'))throw Invalid();
            string path=input.Replace('/','\\');
            bool absolute=Regex.IsMatch(path,@"^[A-Za-z]:\\");
            if(path.StartsWith("\\",StringComparison.Ordinal) || path.IndexOf(':',absolute?2:0)>=0)throw Invalid();
            var project=absolute?null:VideoDownload.Project();
            path=FilePath.GetFullPath(absolute?path:FilePath.Combine(project+"\\",path));
            if(!Regex.IsMatch(path,@"^[A-Za-z]:\\") || !absolute && !Under(path,project) ||
               Under(path,IO.Root) || Under(path,Environment.GetEnvironmentVariable("CODEX_HOME")) ||
               Under(path,Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ||
               path.Split('\\').Any(s=>ProtectedName.IsMatch(s)))throw Invalid();
            var root=FilePath.GetPathRoot(path);
            var drive=new DriveInfo(root).DriveType;
            if(drive!=DriveType.Fixed && drive!=DriveType.Removable)throw Invalid();
            // Inspect ancestors from the drive down before touching a child.
            string current=root;
            foreach(string name in path.Substring(root.Length).Split('\\')){
                current=FilePath.Combine(current,name);
                var flags=File.GetAttributes(current);
                if((flags&(FileAttributes.ReparsePoint|FileAttributes.Device|FileAttributes.Offline))!=0 ||
                   current==path && (flags&FileAttributes.Directory)!=0)throw Invalid();
            }
            return path;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct FileIdentity {
            public uint Attr,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WrittenLow,WrittenHigh;
            public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        }
        [DllImport("kernel32.dll")]
        static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileIdentity info);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle file,StringBuilder path,uint length,uint flags);
        static byte[] Snapshot(string path,int maxMiB){
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan)){
                FileIdentity info;
                var final=new StringBuilder(8192);
                var count=GetFinalPathNameByHandleW(stream.SafeFileHandle,final,(uint)final.Capacity,0);
                if(count==0 || count>=final.Capacity || !String.Equals(final.ToString(),@"\\?\"+path,StringComparison.OrdinalIgnoreCase) ||
                    !GetFileInformationByHandle(stream.SafeFileHandle,out info) || info.Links!=1 ||
                    ((FileAttributes)info.Attr&(FileAttributes.Directory|FileAttributes.Device|FileAttributes.ReparsePoint))!=0)
                    throw Invalid();
                long size=stream.Length;
                if(size<=0)throw FormatError();
                if(size>maxMiB*1024*1024)throw new Notice("VIDEO_LOCAL_SIZE · 单个视频最多 50 MiB，单张图片或单个音频最多 10 MiB。");
                var bytes=new byte[(int)size];
                for(int offset=0;offset<bytes.Length;){
                    int n=stream.Read(bytes,offset,bytes.Length-offset);
                    if(n<=0)throw Invalid();
                    offset+=n;
                }
                return bytes;
            }
        }
        static string MediaType(string kind,string extension){
            if(kind=="image"){
                if(extension==".jpg" || extension==".jpeg")return "image/jpeg";
                if(extension==".png")return "image/png";
                if(extension==".webp")return "image/webp";
            }
            if(kind=="video" && extension==".mp4")return "video/mp4";
            if(kind=="audio" && extension==".wav")return "audio/wav";
            if(kind=="audio" && extension==".mp3")return "audio/mpeg";
            throw FormatError();
        }
        static bool At(byte[] b,int at,string tag){
            if(at<0 || at>b.Length-tag.Length)return false;
            for(int i=0;i<tag.Length;i++)if(b[at+i]!=tag[i])return false;
            return true;
        }
        static bool Riff(byte[] b,bool wave){
            if(!At(b,0,"RIFF") || !At(b,8,wave?"WAVE":"WEBP") || BitConverter.ToInt32(b,4)!=b.Length-8)return false;
            bool format=false,data=false;
            int pos=12;
            for(int i=0;pos<=b.Length-8 && i<4096;i++){
                int length=BitConverter.ToInt32(b,pos+4);
                if(length<0 || length>b.Length-pos-8)return false;
                if(wave){
                    if(At(b,pos,"fmt ") && length>=16){
                        int tag=BitConverter.ToUInt16(b,pos+8);
                        format=tag==1 || tag==3 || tag==65534;
                    }
                    if(At(b,pos,"data") && length>0)data=true;
                }else{
                    if(At(b,pos,"ANIM") || At(b,pos,"ANMF"))return false;
                    if(At(b,pos,"VP8 ") && length>=10 && At(b,pos+11,"\u009d\u0001\u002a") ||
                       At(b,pos,"VP8L") && length>=5 && b[pos+8]==0x2f)data=true;
                }
                pos+=8+length+(length&1);
            }
            return pos==b.Length && data && (!wave || format);
        }
        static bool Mp3(byte[] b){
            int offset=0;
            if(At(b,0,"ID3")){
                if(b[3]<2 || b[3]>4)return false;
                for(int i=6;i<10;i++){
                    if(b[i]>127)return false;
                    offset=(offset<<7)+b[i];
                }
                offset+=10+(b[3]==4 && (b[5]&16)!=0?10:0);
            }
            if(offset>b.Length-24 || b[offset]!=0xff || (b[offset+1]&0xe6)!=0xe2)return false;
            int rate=b[offset+2]>>4;
            return (b[offset+1]&24)!=8 && rate>0 && rate<15 && (b[offset+2]&12)!=12;
        }
        // Reject common extension mismatches before consent. The upload
        // service validates the complete format independently.
        static bool Matches(byte[] b,string mime){
            if(b.Length<24)return false;
            switch(mime){
                case "image/jpeg":return At(b,0,"\u00ff\u00d8\u00ff") && At(b,b.Length-2,"\u00ff\u00d9");
                case "image/png":return b.Length>=57 && At(b,0,"\u0089PNG\r\n\u001a\n") && At(b,12,"IHDR") && At(b,b.Length-8,"IEND");
                case "image/webp":return Riff(b,false);
                case "video/mp4":
                    using(var stream=new MemoryStream(b,false))return VideoDownload.Complete(stream);
                case "audio/wav":return Riff(b,true);
                case "audio/mpeg":return Mp3(b);
                default:return false;
            }
        }
        internal static VideoLocal Read(string path,string kind){
            try{
                string full=LocalPath(path);
                string mime=MediaType(kind,FilePath.GetExtension(full).ToLowerInvariant());
                var bytes=Snapshot(full,kind=="video"?50:10);
                if(!Matches(bytes,mime))throw FormatError();
                return new VideoLocal(full,kind,mime,bytes);
            }catch(Notice){throw;}
            catch(Exception){throw Invalid();} // Never return a path or OS diagnostic to the model.
        }
        static string SizeText(long n){
            if(n<1024)return n+" 字节";
            if(n<1048576)return (n/1024d).ToString("0.##")+" KiB";
            return (n/1048576d).ToString("0.##")+" MiB";
        }
        internal static Form Build(VideoLocal[] files,VideoUploadMode mode){
            float scale;
            using(var screen=Graphics.FromHwnd(IntPtr.Zero))scale=Math.Max(1f,screen.DpiX/96);
            Func<int,int> px=n=>(int)Math.Ceiling(n*scale);
            var area=Screen.FromPoint(Cursor.Position).WorkingArea;
            var blue=Color.FromArgb(28,92,211);
            var dialog=new Form{Text="AI Whale  ·  核对上传素材",BackColor=Color.White,ForeColor=Color.FromArgb(28,43,66),
                StartPosition=FormStartPosition.CenterScreen,AutoScaleMode=AutoScaleMode.None,
                MaximizeBox=false,MinimizeBox=false,TopMost=true,ShowIcon=false,AutoScroll=true,
                Font=new Font("Microsoft YaHei UI",10f),ClientSize=new Size(px(600),px(448))};
            dialog.Size=new Size(Math.Min(dialog.Width,area.Width-16),Math.Min(dialog.Height,area.Height-16));
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,
                Padding=new Padding(px(20)),MinimumSize=new Size(px(395),px(345))};
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            for(int i=0;i<5;i++)layout.RowStyles.Add(new RowStyle(i==2?SizeType.Percent:SizeType.AutoSize,100));
            string title="确认上传 "+files.Length+" 个本地素材？";
            var listing=new StringBuilder();
            for(int i=0;i<files.Length;i++){
                var file=files[i];
                string type=file.Kind=="image"?"图片":file.Kind=="video"?"视频":"音频";
                if(i!=0)listing.AppendLine().AppendLine();
                listing.Append(i+1).Append(".  ").Append(type).Append("   ·   ").Append(SizeText(file.Bytes.Length));
                listing.AppendLine().Append(file.Path);
            }
            layout.Controls.Add(new Label{Text=title,AutoSize=true,Font=new Font("Microsoft YaHei UI",14f,FontStyle.Bold)},0,0);
            layout.Controls.Add(new Label{Text="共 "+SizeText(files.Sum(f=>(long)f.Bytes.Length))+"，请核对每个文件的完整路径。",AutoSize=true,
                ForeColor=Color.DimGray,Dock=DockStyle.Top,Margin=new Padding(3,px(4),3,px(10))},0,1);
            layout.Controls.Add(new TextBox{Text=listing.ToString(),ReadOnly=true,AccessibleName="本次上传的文件类型、大小和完整路径",
                Multiline=true,WordWrap=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,
                BorderStyle=BorderStyle.FixedSingle,ForeColor=dialog.ForeColor,BackColor=Color.FromArgb(245,248,253),TabIndex=2},0,2);
            string notice=mode==VideoUploadMode.RunningHub?
                "确认后，AI Whale 会将原文件转交 RunningHub。本站凭据有效 30 分钟，官方链接约 1 天后失效。取消生成无法撤回已转交的文件。生成前另行确认费用。":
                "素材将上传到 AI Whale 的 Sub2API，临时保存最多 30 分钟。视频渠道可通过临时链接读取原文件。上传和询价免费，生成前会另行确认费用。";
            layout.Controls.Add(new Label{Text=notice,
                Dock=DockStyle.Top,AutoSize=true,Margin=new Padding(3,px(10),3,px(12))},0,3);
            var actions=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false};
            var yes=new Button{Text="确认上传",DialogResult=DialogResult.OK,Width=px(136),Height=px(40),
                FlatStyle=FlatStyle.Flat,BackColor=blue,ForeColor=Color.White,TabIndex=1};
            var no=new Button{Text="取消（90 秒）",DialogResult=DialogResult.Cancel,Width=px(136),Height=px(40),
                FlatStyle=FlatStyle.Flat,BackColor=Color.White,TabIndex=0};
            no.FlatAppearance.BorderColor=Color.Silver;
            actions.Controls.Add(yes);actions.Controls.Add(no);
            layout.Controls.Add(actions,0,4);
            dialog.Controls.Add(layout);
            dialog.CancelButton=no;
            dialog.ActiveControl=no;
            return dialog;
        }
        internal static bool Ask(VideoLocal[] files,VideoUploadMode mode,CancellationToken cancel){
            if((mode!=VideoUploadMode.Local && mode!=VideoUploadMode.RunningHub) ||
                files==null || files.Length==0 || cancel.IsCancellationRequested || !Environment.UserInteractive)return false;
            using(var dialog=Build(files,mode))
            using(var clock=new System.Windows.Forms.Timer{Interval=250}){
                var elapsed=Stopwatch.StartNew();
                var no=(Button)dialog.CancelButton;
                clock.Tick+=(s,e)=>{
                    int left=90-(int)elapsed.Elapsed.TotalSeconds;
                    if(left<=0 || cancel.IsCancellationRequested){dialog.DialogResult=DialogResult.Cancel;dialog.Close();}
                    else no.Text="取消（"+left+" 秒）";
                };
                dialog.Shown+=(s,e)=>{no.Focus();clock.Start();};
                return dialog.ShowDialog()==DialogResult.OK && !cancel.IsCancellationRequested && elapsed.Elapsed.TotalSeconds<90;
            }
        }
    }
}
