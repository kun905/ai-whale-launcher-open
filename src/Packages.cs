using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace AIWhale {
    // Progress is scoped to a single phase. Windows registration and signing
    // do not expose a percentage, so the UI shows an indeterminate indicator.
    internal sealed class PackageStep {
        public string phase {get;private set;}
        public string detail {get;private set;}
        public int? percent {get;private set;}
        public bool cancellable {get;private set;}
        internal PackageStep(string phase,string detail,bool cancellable=true,long done=0,long total=0){
            this.phase=phase;
            this.detail=detail;
            this.cancellable=cancellable;
            if(total>0)percent=(int)(100*Math.Max(0,Math.Min(total,done))/total);
        }
        internal static PackageStep Download(long received,long total){
            string size=(received/1048576)+(total>0?" / "+(total/1048576):"")+" MB";
            return new PackageStep("download",size,true,received,total);
        }
    }
    internal static partial class Packages {
        internal static string Root { get {return IO.Data("Codex");} }
        static string Pointer {get {return Path.Combine(Root,"current.txt");}}
        static string PowerShell {get {return Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");}}
        static bool WindowsOperation(string path,string body,int timeout) {
            string script="$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';try{"+body+";exit 0}catch{exit 1}";
            var info=new ProcessStartInfo(PowerShell,"-NoLogo -NoProfile -NonInteractive -EncodedCommand "+
                Convert.ToBase64String(Encoding.Unicode.GetBytes(script))) {
                WorkingDirectory=Environment.SystemDirectory,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true
            };
            info.EnvironmentVariables["WHALE_PACKAGE_PATH"]=path;
            info.EnvironmentVariables["PSModulePath"]=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\Modules");
            using(var p=Process.Start(info)){
                p.BeginOutputReadLine();p.BeginErrorReadLine();
                if(!p.WaitForExit(timeout)){try{p.Kill();}catch{}return false;}
                return p.ExitCode==0;
            }
        }
        internal static void VerifyPackage(string path) {
            if(!WindowsOperation(path,
                "$s=Get-AuthenticodeSignature -LiteralPath $env:WHALE_PACKAGE_PATH;"+
                "if($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -ne '"+Publisher+"' -or "+
                "$s.SignerCertificate.Issuer -notmatch '(^|,\\s*)CN=Microsoft Marketplace CA[^,]*(,|$)' -or "+
                "$s.SignerCertificate.Issuer -notmatch '(^|,\\s*)O=Microsoft Corporation(,|$)'){exit 2}",120000))
                throw new Notice("Windows 无法确认安装包的官方签名，请检查网络或通过 Microsoft Store 安装。");
        }
        internal static bool VerifyPrograms(StoreApp app){
            return WindowsOperation(app.PathName,
                "$exe=$env:WHALE_PACKAGE_PATH;$cli=Join-Path (Split-Path -LiteralPath $exe) 'resources\\codex.exe';"+
                "foreach($f in @($exe,$cli)){$sig=Get-AuthenticodeSignature -LiteralPath $f;"+
                "if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '^CN=\"OpenAI OpCo, LLC\", O=\"OpenAI OpCo, LLC\",'){exit 2}}",60000);
        }
        static void RejectLink(string file){
            if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new Notice("安装位置包含链接，请检查本机目录。");
        }
        static StoreApp At(string dir,string version,bool external){
            if(!Directory.Exists(dir))return null;
            RejectLink(dir);
            string bin=Path.Combine(dir,"app");
            if(!Directory.Exists(bin))return null;
            RejectLink(bin);
            var exe=new[]{"ChatGPT.exe","Codex.exe"}.Select(n=>Path.Combine(bin,n)).FirstOrDefault(File.Exists);
            string cli=Path.Combine(bin,"resources","codex.exe");
            if(exe==null || !File.Exists(cli) || !File.Exists(Path.Combine(bin,"resources","app.asar")))return null;
            RejectLink(exe);RejectLink(cli);RejectLink(Path.GetDirectoryName(cli));RejectLink(Path.Combine(bin,"resources","app.asar"));
            if(external){
                var manifest=Path.Combine(dir,"AppxManifest.xml");
                if(File.Exists(manifest) && new FileInfo(manifest).Length<524288)version=Identity(File.ReadAllBytes(manifest));
                else {
                    var meta=FileVersionInfo.GetVersionInfo(exe);
                    version=String.Join(".",meta.FileMajorPart,meta.FileMinorPart,meta.FileBuildPart,meta.FilePrivatePart);
                }
            }
            return new StoreApp{Version=Numeric(version).ToString(),PathName=exe,CLI=cli,Portable=true,External=external};
        }
        internal static StoreApp Portable(){
            try {
                if(File.Exists(Pointer)){
                    RejectLink(Root);RejectLink(Pointer);
                    if(new FileInfo(Pointer).Length>100)return new StoreApp();
                    var name=File.ReadAllText(Pointer,IO.Utf8).Trim();
                    if(Regex.IsMatch(name,@"\A\d{1,5}(\.\d{1,5}){3}-[a-f0-9]{10}\z")){
                        var owned=At(Path.Combine(Root,name),name.Split('-')[0],false);
                        if(owned!=null)return owned;
                    }
                }
                var cam=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Codex");
                var other=At(cam,null,true);
                if(other!=null)return other;
            } catch(Exception){}
            return new StoreApp();
        }
        internal static void RequireTrusted(StoreApp app){
            if(app.Portable && !VerifyPrograms(app))throw new Notice("未能验证便携版的 OpenAI 签名，请用官方 MSIX 重新安装。");
        }
        // MSIX stores URI-escaped names in the ZIP. BlockMap contains the
        // logical Windows paths (e.g. @oai). Ported from Codex App Manager.
        internal static string LogicalName(string entry){
            if(entry.Length>4096 || Regex.IsMatch(entry,@"%(?![0-9a-fA-F]{2})|%(?:2[fF]|5[cC]|00)"))
                throw new Notice("安装包内存在无效的文件名编码。");
            string name=Uri.UnescapeDataString(entry).Replace('/','\\');
            if(!name.StartsWith("app\\",StringComparison.Ordinal) || name.Length>2048 ||
                name.Split('\\').Any(x=>x.Length==0 || x.EndsWith(".") || x.EndsWith(" ") ||
                    x.Length>255 || x.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || Regex.IsMatch(x,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",RegexOptions.IgnoreCase)))
                throw new Notice("安装包内存在无法安全解压的文件名。");
            return name;
        }
        // Extended paths work even when system-wide long paths are disabled.
        // Apply the prefix only to fully validated, absolute file names.
        internal static string Extended(string path) {
            if(path.StartsWith(@"\\?\",StringComparison.Ordinal))return path;
            if(path.StartsWith(@"\\",StringComparison.Ordinal))return @"\\?\UNC\"+path.Substring(2);
            return @"\\?\"+path;
        }
        internal static string SafeTarget(string root,string entry){
            return Target(root,LogicalName(entry));
        }
        static string Target(string root,string name){
            string result=Path.GetFullPath(Path.Combine(root,name));
            if(!result.StartsWith(Path.GetFullPath(root)+"\\",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
            return Extended(result);
        }
        static Dictionary<string,long> AppFiles(ZipArchive zip){
            var blockMap=zip.GetEntry("AppxBlockMap.xml");
            if(blockMap==null || blockMap.Length>32*1024*1024)throw new InvalidDataException();
            var files=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
            var options=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=32*1024*1024};
            using(var stream=blockMap.Open())
            using(var xml=XmlReader.Create(stream,options)){
                XNamespace ns="http://schemas.microsoft.com/appx/2010/blockmap";
                var root=XDocument.Load(xml).Root;
                if(root.Name!=ns+"BlockMap")throw new InvalidDataException();
                foreach(var item in root.Elements(ns+"File")){
                    var name=(string)item.Attribute("Name");
                    if(name!=null && name.StartsWith("app\\",StringComparison.Ordinal))
                        files.Add(name,(long)item.Attribute("Size"));
                }
            }
            if(files.Count==0 || files.Count>50000)throw new InvalidDataException();
            return files;
        }
        static void Extract(ZipArchive zip,string dir,CancellationToken cancel,IProgress<PackageStep> progress){
            var files=AppFiles(zip);
            int count=files.Count;
            long bytes=0;
            int n=0;
            foreach(var item in zip.Entries){
                cancel.ThrowIfCancellationRequested();
                var path=item.FullName.Replace('\\','/');
                if(!path.StartsWith("app/",StringComparison.Ordinal) || path.EndsWith("/"))continue;
                if((bytes+=item.Length)>5L*1024*1024*1024 || ++n>50000)throw new InvalidDataException();
                var logical=LogicalName(path);
                long expected;
                if(!files.TryGetValue(logical,out expected) || expected!=item.Length || !files.Remove(logical))
                    throw new Notice("安装包的文件与官方清单不一致。");
                var target=Target(dir,logical);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                using(var input=item.Open())
                using(var dest=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    input.CopyTo(dest);
                    if(dest.Length!=item.Length)throw new InvalidDataException();
                }
                if(n%30==0 || n==count)progress.Report(new PackageStep("extract",n+" / "+count+" 个文件",true,n,count));
            }
            if(files.Count!=0)throw new Notice("安装包缺少官方清单中的文件。");
        }
        static void CleanStage(string stage) {
            try{
                if(Directory.Exists(stage) && Path.GetDirectoryName(Path.GetFullPath(stage))==Path.GetFullPath(Root) &&
                   Regex.IsMatch(Path.GetFileName(stage),@"\Astage-[0-9a-f]{32}\z")){
                    RejectLink(Root);RejectLink(stage);
                    Directory.Delete(Extended(Path.GetFullPath(stage)),true);
                }
            }catch{}
        }
        internal static string Install(bool portable,string current,string local,CancellationToken cancel,IProgress<PackageStep> progress) {
            Directory.CreateDirectory(Root);
            RejectLink(Root);
            var stage=Path.Combine(Root,"stage-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try {
                Remote meta=null;
                var file=Path.Combine(stage,"Codex.msix");
                if(local==null){
                    progress.Report(new PackageStep("prepare","正在查询 OpenAI 官方版本"));
                    try {meta=Latest(cancel);}
                    catch(Exception){cancel.ThrowIfCancellationRequested();}
                    if(current!=null && meta!=null && Numeric(current)>=Numeric(meta.Version))return "已是最新版本 "+current+"。";
                    progress.Report(PackageStep.Download(0,meta==null?0:meta.Length));
                    Download(meta,file,cancel,progress);
                }else{
                    if(!String.Equals(Path.GetExtension(local),".msix",StringComparison.OrdinalIgnoreCase) || new FileInfo(local).Length>Maximum)
                        throw new Notice("请选择官方 x64 MSIX 文件。");
                    // Portable extraction reads the same locked package that
                    // Windows verifies. Do not copy, move or delete the input.
                    if(portable){
                        file=Path.GetFullPath(local);
                        RejectLink(file);
                    }else File.Copy(local,file,false);
                }
                cancel.ThrowIfCancellationRequested();
                progress.Report(new PackageStep("verify","正在核对发布者和 Windows 数字签名"));
                using(var source=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    VerifyPackage(file);
                    cancel.ThrowIfCancellationRequested();
                    using(var zip=new ZipArchive(source,ZipArchiveMode.Read,true)){
                        string version;
                        var manifest=zip.GetEntry("AppxManifest.xml");
                        if(manifest==null)throw new InvalidDataException();
                        using(var xml=manifest.Open())version=Identity(Net.Read(xml,524288));
                        if(meta!=null && meta.Version!=version)throw new Notice("下载期间版本已变化，请重新检查。");
                        if(current!=null && Numeric(current)>=Numeric(version))return "本机版本已达到或高于 "+version+"。";
                        if(!portable){
                            StoreApp.RequireClosed();cancel.ThrowIfCancellationRequested();
                            progress.Report(new PackageStep("install","Windows 正在注册 MSIX 应用，请勿退出",false));
                            if(!WindowsOperation(file,"Add-AppxPackage -Path $env:WHALE_PACKAGE_PATH -ErrorAction Stop",300000))
                                throw new Notice("Windows 未能完成 MSIX 安装，请检查应用安装权限，或选择 Microsoft Store 或便携版。");
                            var app=StoreApp.FindPackage();
                            if(app.Version==null || Numeric(app.Version)<Numeric(version))throw new Notice("还未检测到新版本，请在 Windows 中检查安装状态。");
                            return "MSIX 版已安装 · "+app.Version;
                        }
                        string payload=Path.Combine(stage,"payload");
                        Directory.CreateDirectory(payload);
                        progress.Report(new PackageStep("extract","正在解压到本机独立目录"));
                        Extract(zip,payload,cancel,progress);
                        var candidate=At(payload,version,false);
                        if(candidate==null)throw new Notice("安装包缺少桌面端或 Codex 命令行程序。");
                        progress.Report(new PackageStep("check","正在检查 OpenAI 签名和命令行程序"));
                        candidate.CheckReady();
                        cancel.ThrowIfCancellationRequested();
                        progress.Report(new PackageStep("check","正在启用已验证的便携版",false));
                        string id=version+"-"+Guid.NewGuid().ToString("N").Substring(0,10);
                        var destination=Path.Combine(Root,id);
                        Directory.Move(payload,destination);
                        // Only publish the new pointer after staging has fully succeeded.
                        // Previous installs and user-created files are kept intact.
                        IO.Write(Pointer,IO.Utf8.GetBytes(id));
                        return "便携版已安装 · "+version;
                    }
                }
            } catch(Notice){throw;}
            catch(PathTooLongException){throw new Notice("Windows 无法处理安装目录的长度。请改用 MSIX 版或 Microsoft Store 安装。");}
            catch(Exception){
                cancel.ThrowIfCancellationRequested();
                throw new Notice("安装未完成。请检查下载网络和磁盘空间，或选择本地官方 MSIX 文件。");
            }finally{
                // On-access scanning can hold a large downloaded MSIX for
                // minutes. The completed installation must not wait on it.
                if(File.Exists(Path.Combine(stage,"Codex.msix")))
                    ThreadPool.QueueUserWorkItem(_=>CleanStage(stage));
                else CleanStage(stage);
            }
        }
    }
}
