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
            var found=InstalledAt(dir,version,null);
            if(found!=null)found.External=external;
            return found;
        }
        internal static StoreApp Portable(){
            var managed=Managed();
            if(managed.Version!=null)return managed;
            return FindLocal(null,new StoreApp());
        }
        internal static StoreApp Managed(){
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
            } catch(Exception){}
            return new StoreApp();
        }
        internal static IEnumerable<string> ManagedVersions(){
            if(!Directory.Exists(Root))yield break;
            RejectLink(Root);
            foreach(var path in Directory.EnumerateDirectories(Root)){
                var name=Path.GetFileName(path);
                if(Regex.IsMatch(name,@"\A\d{1,5}(\.\d{1,5}){3}-[a-f0-9]{10}\z"))
                    yield return path;
            }
        }
        internal static void ValidateLayout(StoreApp app){
            if(app==null || app.Stamp()=="" || !IsLocalAbsolute(app.PathName) || !IsName(app.PathName) ||
                !IsLocalAbsolute(app.CLI))throw new Notice("桌面程序、命令行组件或资源文件不完整。");
            var bin=Path.GetDirectoryName(app.PathName);
            var resources=Path.Combine(bin,"resources");
            var asar=Path.Combine(resources,"app.asar");
            if(!app.SeparateCli && !String.Equals(Path.Combine(resources,"codex.exe"),app.CLI,StringComparison.OrdinalIgnoreCase))
                throw new Notice("命令行组件与桌面程序不在同一安装目录。");
            foreach(var file in new[]{bin,app.PathName,resources,asar,app.CLI})RejectLink(file);
            var version=AppVersion(asar);
            if(version==null)throw new Notice("Codex 资源包或版本信息不完整，请重新安装。");
            if(!app.Portable || !app.External)Numeric(app.Version);
            var parent=Path.GetDirectoryName(bin);
            string root=String.Equals(Path.GetFileName(bin),"app",StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Path.Combine(parent,"AppxManifest.xml"))?parent:bin;
            var manifest=Path.Combine(root,"AppxManifest.xml");
            if(File.Exists(manifest)){
                RejectLink(root);
                if(!String.Equals(DeclaredEntry(root),app.PathName,StringComparison.OrdinalIgnoreCase))
                    throw new Notice("桌面程序与安装包的启动入口不一致。");
                var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=524288};
                using(var file=File.OpenRead(manifest))
                using(var reader=XmlReader.Create(file,settings)){
                    XNamespace ns="http://schemas.microsoft.com/appx/manifest/foundation/windows10";
                    var doc=XDocument.Load(reader);
                    var identity=doc.Root.Name==ns+"Package"?doc.Root.Element(ns+"Identity"):null;
                    if(identity==null || (string)identity.Attribute("Name")!=(app.PackageName??"OpenAI.Codex") ||
                        !String.Equals((string)identity.Attribute("Publisher"),Publisher,StringComparison.OrdinalIgnoreCase) ||
                        (string)identity.Attribute("ProcessorArchitecture")!="x64" ||
                        Numeric((string)identity.Attribute("Version")).ToString()!=app.Version)
                        throw new Notice("安装包的名称、发布者、架构或版本不匹配。");
                }
            }else if(!app.Portable)throw new Notice("Windows 登记的安装缺少有效的应用清单。");
            else if(app.External && version!=app.Version)throw new Notice("桌面端资源版本已变化，请重新检测。");
        }
        internal static void RequireTrusted(StoreApp app){
            ValidateLayout(app);
            if(!app.Portable && !app.RegisteredHere())throw new Notice("Windows 未确认此版本的包身份和安装位置，请重新检测。");
            if(app.SeparateCli && (!String.Equals(app.CLI,DesktopCli(),StringComparison.OrdinalIgnoreCase) ||
                !WindowsOperation(app.CLI,"$sig=Get-AuthenticodeSignature -LiteralPath $env:WHALE_PACKAGE_PATH;"+
                    "if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '^CN=\"OpenAI OpCo, LLC\", O=\"OpenAI OpCo, LLC\",'){exit 2}",60000)))
                throw new Notice("无法验证商店版命令行组件的签名。请从商店更新 Codex。");
            if(app.Portable && !VerifyPrograms(app))throw new Notice("未能确认桌面程序和命令行程序的 OpenAI 签名。请选用未修改的官方 Codex。");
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
        // An update consent applies to one newer official release. It cannot
        // authorize a local file or the first-install whole-package fallback.
        internal static void RequireUpdateTarget(string current,string local,string expectedVersion){
            if(expectedVersion==null)return;
            if(local==null && current!=null){
                try{
                    var target=Numeric(expectedVersion);
                    if(target.ToString()==expectedVersion && target>Numeric(current))return;
                }catch(Notice){}
            }
            throw new Notice("无法确认本次 Codex 更新的目标版本，请重新检查。");
        }
        internal static void RequirePackageVersion(string expected,string actual){
            if(expected==null)return;
            if(actual==null)throw new Notice("暂时无法核对 Codex 官方版本，请稍后重新检查。");
            if(actual!=expected)throw new Notice("Codex 安装包版本已变化，请重新检查更新。");
        }
        internal static string Install(bool portable,string current,string local,CancellationToken cancel,IProgress<PackageStep> progress,
            string expectedVersion=null,Remote confirmed=null) {
            RequireUpdateTarget(current,local,expectedVersion);
            if(confirmed!=null && expectedVersion==null)throw new Notice("请重新检查 Codex 更新。");
            Provider.CheckDirectory(Root);
            Directory.CreateDirectory(Root);
            RejectLink(Root);
            var stage=Path.Combine(Root,"stage-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try {
                Remote meta=confirmed;
                var file=Path.Combine(stage,"Codex.msix");
                if(local==null){
                    if(meta==null){
                        progress.Report(new PackageStep("prepare","正在查询 OpenAI 官方版本"));
                        try {meta=Latest(cancel);}
                        catch(Exception){cancel.ThrowIfCancellationRequested();}
                    }
                    RequirePackageVersion(expectedVersion,meta==null?null:meta.Version);
                    if(current!=null && meta!=null && Numeric(current)>=Numeric(meta.Version))return "已是最新版本 "+current+"。";
                    if(!portable && HasPending && meta!=null){
                        string cached=null;
                        try{cached=PendingVersion();}catch(Exception){/* obtain a fresh signed package below */}
                        if(cached!=null && cached==meta.Version)
                            return ContinueDeployment(cached,cancel,progress);
                    }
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
                string version;
                using(var source=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    VerifyPackage(file);
                    cancel.ThrowIfCancellationRequested();
                    using(var zip=new ZipArchive(source,ZipArchiveMode.Read,true)){
                        var manifest=zip.GetEntry("AppxManifest.xml");
                        if(manifest==null)throw new InvalidDataException();
                        using(var xml=manifest.Open())version=Identity(Net.Read(xml,524288));
                        RequirePackageVersion(expectedVersion??(meta==null?null:meta.Version),version);
                        if(current!=null && Numeric(current)>=Numeric(version))return "本机已有 "+current+"，已选择现有版本。";
                        if(portable){
                            string payload=Path.Combine(stage,"payload");
                            Directory.CreateDirectory(payload);
                            progress.Report(new PackageStep("extract","正在解压到本机独立目录"));
                            Extract(zip,payload,cancel,progress);
                            var candidate=At(payload,version,false);
                            if(candidate==null)throw new Notice("安装包缺少桌面端或 Codex 命令行程序。");
                            progress.Report(new PackageStep("check","正在检查 OpenAI 签名和命令行程序"));
                            candidate.CheckReady();
                            cancel.ThrowIfCancellationRequested();
                            if(expectedVersion!=null)StoreApp.RequireClosed();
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
                }
                // Release the ZipArchive and FileStream before handing the
                // package to Windows. AppXSVC must be free to reopen it.
                return DeployVerified(file,version,cancel,progress);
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
