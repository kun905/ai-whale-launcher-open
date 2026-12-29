// SPDX-License-Identifier: AGPL-3.0-only
// Adapted from BigPizzaV3/CodexPlusPlus app_paths.rs, 52538d9 (AGPL-3.0-only)
// and Wangnov/Codex-App-Manager portable.rs, 61094c6 (MIT).
// Only the current user's packages, installed desktop candidates and an
// explicitly selected local desktop may be used. No bundled CLI-only app.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using Microsoft.Win32;

namespace AIWhale {
    internal static class LocalPicker {
        internal static string Directory(IWin32Window owner,string title,string start){
            using(var picker=new FolderBrowserDialog{Description=title,ShowNewFolderButton=false,SelectedPath=start}){
                return picker.ShowDialog(owner)==DialogResult.OK?picker.SelectedPath:null;
            }
        }
        internal static string Desktop(IWin32Window owner,bool file){
            if(!file)return Directory(owner,"选择 Codex 安装目录、app 文件夹或 resources 上一级目录",Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            using(var picker=new OpenFileDialog{Title="选择已安装的 Codex 桌面程序",
                Filter="Codex 桌面程序 (ChatGPT.exe, Codex.exe)|ChatGPT.exe;Codex.exe;ChatGPT (Beta).exe|应用程序或快捷方式|*.exe;*.lnk",
                CheckFileExists=true,Multiselect=false,RestoreDirectory=true,DereferenceLinks=true}){
                return picker.ShowDialog(owner)==DialogResult.OK?picker.FileName:null;
            }
        }
    }
    internal sealed partial class StoreApp {
        static readonly string[] Families={Family,"OpenAI.CodexBeta_2p2nqsd0c76g0","OpenAI.ChatGPT-Desktop_2p2nqsd0c76g0"};
        internal static IEnumerable<Packages.Registration> Registrations(bool stableOnly=false){
            var records=new List<Packages.Registration>();
            bool retry=false;
            foreach(var family in Families){
                if(stableOnly && family!=Family)continue;
                try{records.AddRange(RegisteredVersions(family));}
                catch(Exception){retry=true;}
            }
            if(retry || records.Count==0 || records.Any(x=>x.directory==null)){
                foreach(var fallback in Packages.QueryRegistered(stableOnly)){
                    if(records.Any(r=>String.Equals(r.directory,fallback.directory,StringComparison.OrdinalIgnoreCase)))continue;
                    records.RemoveAll(r=>r.directory==null && r.name==fallback.name && r.version==fallback.version);
                    records.Add(fallback);
                }
            }
            return records.OrderBy(x=>x.name!="OpenAI.Codex").ThenByDescending(x=>x.Number);
        }
        internal static StoreApp FindPackage(){return FindPackage(false);}
        internal static StoreApp FindPackage(bool stableOnly){
            return Packages.FirstPackage(Registrations(stableOnly));
        }
        internal bool RegisteredHere(){
            if(Portable || String.IsNullOrEmpty(PackageName))return false;
            return Registrations(PackageName=="OpenAI.Codex").Any(r=>r.issue==null && r.name==PackageName &&
                r.version==Version && Packages.SameDesktop(this,r.Resolve()));
        }
        // App Execution Aliases on restricted installations must belong to
        // this registered package. Do not resolve aliases via PATH or a shell.
        internal string PackageAlias(){
            try{return RegisteredAlias();}
            catch(Exception){return null;}
        }
        string RegisteredAlias(){
            if(Portable || PackageName!="OpenAI.Codex" ||
                !Packages.SameDesktop(this,FindPackage(true)))return null;
            const string name="chatgpt-desktop.exe";
            string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft","WindowsApps",Family);
            string path=Path.Combine(dir,name);
            if(!File.Exists(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0)return null;
            if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)return null;
            var alias=Packages.SystemQuery(null,@"$pkg=Get-AppxPackage -Name OpenAI.Codex |
                Where-Object { $_.PackageFamilyName -eq 'OpenAI.Codex_2p2nqsd0c76g0' -and [string]$_.Status -eq 'Ok' } |
                Sort-Object -Property Version -Descending | Select-Object -First 1
                $main=@((Get-AppxPackageManifest -Package $pkg.PackageFullName).Package.Applications.Application)[0]
                $main.Extensions.Extension | Where-Object { $_.Category -eq 'windows.appExecutionAlias' -and !$_.Executable } |
                ForEach-Object { $_.AppExecutionAlias.ExecutionAlias } | Where-Object Alias -eq 'chatgpt-desktop.exe' |
                Select-Object -First 1 -ExpandProperty Alias",10000);
            return alias==name?path:null;
        }
        internal static IEnumerable<string> RunningDesktops(){
            foreach(string name in new[]{"ChatGPT","Codex","ChatGPT (Beta)"}){
                Process[] list;
                try{list=Process.GetProcessesByName(name);}catch{continue;}
                foreach(var process in list){
                    string path=null;
                    using(process){
                        try{
                            if(process.SessionId==CurrentSession() && process.MainWindowHandle!=IntPtr.Zero)
                                path=process.MainModule.FileName;
                        }catch{}
                    }
                    if(path!=null)yield return path;
                }
            }
        }
        static int CurrentSession(){using(var proc=Process.GetCurrentProcess())return proc.SessionId;}
    }
    internal static partial class Packages {
        static readonly string[] Names={"ChatGPT.exe","Codex.exe","ChatGPT (Beta).exe"};
        // Codex++ app_paths.rs: a Store-managed desktop can keep a separately
        // executable CLI in a versioned per-user bin directory.
        internal static string DesktopCli(){
            try{
                var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OpenAI","Codex","bin");
                if(!Directory.Exists(root))return null;
                RejectLink(root);
                var dirs=new[]{root}.Concat(Directory.EnumerateDirectories(root).Take(64));
                foreach(var file in dirs.Select(dir=>Path.Combine(dir,"codex.exe")).Where(File.Exists)
                    .OrderByDescending(x=>File.GetLastWriteTimeUtc(x))){
                    try{
                        RejectLink(Path.GetDirectoryName(file));
                        RejectLink(file);
                        return file;
                    }catch{}
                }
            }catch{}
            return null;
        }
        internal static bool IsLocalAbsolute(string path){
            if(String.IsNullOrWhiteSpace(path) || path.Length<4 || !Char.IsLetter(path[0]) || path[1]!=':' ||
               (path[2]!='\\' && path[2]!='/') || path.IndexOf(':',2)>=0 || path.IndexOf('"')>=0)return false;
            try{
                var drive=new DriveInfo(Path.GetPathRoot(path));
                return drive.DriveType==DriveType.Fixed || drive.DriveType==DriveType.Removable;
            }catch{return false;}
        }
        static bool IsName(string path){return Names.Contains(Path.GetFileName(path),StringComparer.OrdinalIgnoreCase);}
        // The Windows shell binary may report the Chromium version. For a
        // loose desktop, display the bundled Codex app version instead.
        static string AppVersion(string archive){
            try{
                using(var reader=new BinaryReader(File.OpenRead(archive),IO.Utf8)){
                    if(reader.ReadUInt32()!=4)return null;
                    uint header=reader.ReadUInt32(),aligned=reader.ReadUInt32(),size=reader.ReadUInt32();
                    if(size<16 || size>4*1024*1024 || header!=aligned+4 || aligned<size+4 || aligned>size+7)return null;
                    var index=JObject.Parse(IO.Utf8.GetString(reader.ReadBytes((int)size)));
                    var entry=index["files"]["package.json"];
                    int length=(int)entry["size"];
                    long offset=(long)entry["offset"];
                    if(length<1 || length>524288 || offset<0 || offset>reader.BaseStream.Length-8-header-length)return null;
                    reader.BaseStream.Position=8L+header+offset;
                    var metadata=JObject.Parse(IO.Utf8.GetString(reader.ReadBytes(length)));
                    if((string)metadata["name"]!="openai-codex-electron" &&
                        !String.Equals((string)metadata["productName"],"Codex",StringComparison.OrdinalIgnoreCase))return null;
                    var main=((string)metadata["main"]??"").Replace('\\','/');
                    if(main.StartsWith("./",StringComparison.Ordinal))main=main.Substring(2);
                    var pieces=main.Split('/');
                    if(pieces.Any(piece=>piece=="" || piece==".." || piece=="."))return null;
                    // Recent Codex builds emit a flat ASAR index. Older
                    // Electron archives use nested objects for each path.
                    // Accept both layouts while keeping the path traversal
                    // restricted to the declared main script.
                    JToken script=null;
                    var files=index["files"] as JObject;
                    if(files!=null)script=files[main]??files[main.Replace('/','\\')];
                    if(script==null){
                        script=index;
                        foreach(var piece in pieces){
                            var children=script["files"];
                            script=children==null?null:children[piece];
                        }
                    }
                    if(script==null)return null;
                    var scriptLength=(long)script["size"];
                    var scriptOffset=(long)script["offset"];
                    if(scriptLength<1 || scriptOffset<0 || scriptLength>reader.BaseStream.Length ||
                        scriptOffset>reader.BaseStream.Length-8-header-scriptLength)return null;
                    var version=(string)metadata["version"];
                    // Electron build numbers can exceed the five-digit MSIX
                    // component limit. Keep the embedded value numeric and
                    // bounded, then let System.Version reject overflow.
                    if(!System.Text.RegularExpressions.Regex.IsMatch(version??"",@"\A\d{1,9}(\.\d{1,9}){2,3}\z"))return null;
                    Version embedded;
                    if(!Version.TryParse(version.Split('.').Length==3?version+".0":version,out embedded))return null;
                    return embedded.ToString();
                }
            }catch{return null;}
        }
        static string DeclaredEntry(string root){
            string manifest=Path.Combine(root,"AppxManifest.xml");
            if(!File.Exists(manifest) || new FileInfo(manifest).Length>524288)return null;
            RejectLink(manifest);
            var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=524288};
            using(var file=File.OpenRead(manifest))
            using(var reader=XmlReader.Create(file,settings)){
                foreach(var node in XDocument.Load(reader).Descendants().Where(x=>x.Name.LocalName=="Application")){
                    var value=((string)node.Attribute("Executable")??"").Replace('/','\\');
                    if(!IsName(value))continue;
                    var name=Path.GetFileName(value);
                    if(String.Equals(value,"app\\"+name,StringComparison.OrdinalIgnoreCase) || value==name)
                        return Path.Combine(root,value);
                }
            }
            return null;
        }
        internal static StoreApp InstalledAt(string input,string version=null,string registered=null,bool exactFile=false){
            try{
                if(!IsLocalAbsolute(input))return null;
                string dir=Path.GetFullPath(input).TrimEnd('\\','/');
                string selected=null;
                if(File.Exists(dir)){
                    if(!IsName(dir))return null;
                    RejectLink(dir);
                    if(exactFile && !String.Equals(Path.GetFileName(Path.GetDirectoryName(dir)),"resources",StringComparison.OrdinalIgnoreCase))
                        selected=dir;
                    dir=Path.GetDirectoryName(dir);
                }
                if(!Directory.Exists(dir))return null;
                if(String.Equals(Path.GetFileName(dir),"resources",StringComparison.OrdinalIgnoreCase))
                    dir=Path.GetDirectoryName(dir);
                if(String.Equals(Path.GetFileName(dir),"app",StringComparison.OrdinalIgnoreCase)
                    && File.Exists(Path.Combine(Path.GetDirectoryName(dir),"AppxManifest.xml")))
                    dir=Path.GetDirectoryName(dir);
                RejectLink(dir);
                string declared=null;
                try{declared=DeclaredEntry(dir);}
                catch(UnauthorizedAccessException){if(registered==null)throw;}
                foreach(string bin in new[]{Path.Combine(dir,"app"),dir}){
                    if(selected!=null && !String.Equals(Path.GetDirectoryName(selected),bin,StringComparison.OrdinalIgnoreCase))continue;
                    var resources=Path.Combine(bin,"resources");
                    var cli=Path.Combine(resources,"codex.exe");
                    var asar=Path.Combine(resources,"app.asar");
                    if(!File.Exists(asar))continue;
                    bool separate=registered!=null && !File.Exists(cli);
                    if(separate)cli=DesktopCli();
                    if(!File.Exists(cli))continue;
                    var exe=selected??(declared!=null && String.Equals(Path.GetDirectoryName(declared),bin,StringComparison.OrdinalIgnoreCase)
                        && File.Exists(declared)?declared:Names.Select(x=>Path.Combine(bin,x)).FirstOrDefault(File.Exists));
                    if(exe==null)continue;
                    foreach(var item in new[]{bin,resources,exe,asar,cli})RejectLink(item);
                    var number=version;
                    if(number==null){
                        var meta=FileVersionInfo.GetVersionInfo(exe);
                        number=AppVersion(asar)??String.Join(".",meta.FileMajorPart,meta.FileMinorPart,meta.FileBuildPart,meta.FilePrivatePart);
                        var xml=Path.Combine(dir,"AppxManifest.xml");
                        if(declared!=null && File.Exists(xml)){
                            try{number=Identity(File.ReadAllBytes(xml));}catch(Notice){}
                        }
                    }
                    var app=new StoreApp{Version=version==null?Version.Parse(number).ToString():Numeric(number).ToString(),PathName=exe,CLI=cli,SeparateCli=separate,
                        Portable=registered==null,External=registered==null && version==null,PackageName=registered};
                    if(app.Stamp()!="")return app;
                }
            }catch(Exception){}
            return null;
        }
        internal static StoreApp ResolveSelected(string value){
            var direct=InstalledAt(value);
            if(direct!=null)return direct;
            if(!IsLocalAbsolute(value))return null;
            if(File.Exists(value)){
                if(!IsName(value))return null;
                var bin=Path.GetDirectoryName(value);
                if(!String.Equals(Path.GetFileName(bin),"resources",StringComparison.OrdinalIgnoreCase))return null;
                return InstalledAt(bin);
            }
            if(!Directory.Exists(value))return null;
            // Some managers retain versioned folders. Inspect one level of
            // expected installation names, never arbitrary user directories.
            try{
                RejectLink(value);
                var versions=new List<StoreApp>();
                foreach(var path in VersionFolders(value)){
                    var app=InstalledAt(path);
                    if(app!=null)versions.Add(app);
                }
                return versions.OrderByDescending(x=>Version.Parse(x.Version)).FirstOrDefault();
            }catch{return null;}
        }
        internal static IEnumerable<string> VersionFolders(string value){
            RejectLink(value);
            return Directory.EnumerateDirectories(value).Where(p=>{
                var name=Path.GetFileName(p);
                return System.Text.RegularExpressions.Regex.IsMatch(name,@"\A(?:OpenAI\.Codex(?:Beta)?_|[Cc]odex[- ._]|app-\d|[0-9]+\.[0-9]+|[0-9a-f]{10,64}$)") ||
                    name.Equals("Codex",StringComparison.OrdinalIgnoreCase) || name.Equals("ChatGPT",StringComparison.OrdinalIgnoreCase);
            });
        }
        internal static IEnumerable<string> Locations(){
            foreach(var folder in new[]{Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}){
                var root=Environment.GetFolderPath(folder);
                if(String.IsNullOrEmpty(root))continue;
                foreach(var name in new[]{@"Programs\Codex",@"Programs\OpenAI\Codex",@"Programs\ChatGPT",@"Programs\OpenAI\ChatGPT",
                    @"OpenAI\Codex",@"OpenAI\Codex\bin",@"OpenAI\ChatGPT",@"Codex",@"ChatGPT",
                    @"Programs\Codex Portable",@"Programs\Codex App",@"Codex-App-Manager\Codex"}){
                    if(folder!=Environment.SpecialFolder.LocalApplicationData && name.StartsWith("Programs\\"))continue;
                    yield return Path.Combine(root,name);
                }
            }
            foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine}){
                foreach(var exe in Names){
                    string value=null;
                    try{
                        using(var key=hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\"+exe))
                            if(key!=null)value=key.GetValue(null) as string;
                    }catch{}
                    if(!String.IsNullOrWhiteSpace(value))yield return value.Trim('"');
                }
                foreach(var name in new[]{"Codex","OpenAI.Codex","CodexPortable","Codex App","ChatGPT"}){
                    string value=null;
                    try{
                        using(var key=hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\"+name))
                            if(key!=null)value=key.GetValue("InstallLocation") as string;
                    }catch{}
                    if(!String.IsNullOrWhiteSpace(value))yield return value.Trim('"');
                }
            }
        }
        internal static bool SameDesktop(StoreApp left,StoreApp right){
            return left!=null && right!=null && !String.IsNullOrEmpty(left.PathName) &&
                String.Equals(left.PathName,right.PathName,StringComparison.OrdinalIgnoreCase);
        }
        internal static StoreApp FindLocal(string favorite,StoreApp registered){
            var candidates=new[]{favorite}.Concat(StoreApp.RunningDesktops()).Concat(Locations());
            foreach(var root in candidates.Where(IsLocalAbsolute).Distinct(StringComparer.OrdinalIgnoreCase)){
                if(!File.Exists(root) && !Directory.Exists(root))continue;
                var app=ResolveSelected(root);
                if(app==null || SameDesktop(registered,app) ||
                    app.PathName.StartsWith(Root+"\\",StringComparison.OrdinalIgnoreCase))continue;
                return app;
            }
            return new StoreApp();
        }
        internal sealed class Registration {
            public string name {get;set;}
            public string directory {get;set;}
            public string version {get;set;}
            public string issue {get;set;}
            internal Version Number {get{Version v;return Version.TryParse(version,out v)?v:new Version();}}
            internal StoreApp Resolve(){return issue==null?InstalledAt(directory,version,name):null;}
        }
        internal static StoreApp RegisteredFallback(bool stableOnly){
            return FirstPackage(QueryRegistered(stableOnly));
        }
        internal static StoreApp FirstPackage(IEnumerable<Registration> registrations){
            foreach(var record in registrations){
                try{
                    var app=record.Resolve();
                    if(app==null)continue;
                    ValidateLayout(app);
                    return app;
                }catch{}
            }
            return new StoreApp();
        }
        internal static Registration[] QueryRegistered(bool stableOnly){
            try{
                var json=SystemQuery(null,@"$found=@(Get-AppxPackage -Name 'OpenAI.*' -ErrorAction Stop |
                    Where-Object { $_.PackageFamilyName -in @('OpenAI.Codex_2p2nqsd0c76g0','OpenAI.CodexBeta_2p2nqsd0c76g0','OpenAI.ChatGPT-Desktop_2p2nqsd0c76g0') } |
                    ForEach-Object {
                        $issue=$null
                        if ([string]$_.Status -ne 'Ok' -or [string]$_.Architecture -ne 'X64') {$issue='invalid'}
                        @{name=[string]$_.Name;version=[string]$_.Version;directory=[string]$_.InstallLocation;issue=$issue}
                    })
                    ConvertTo-Json -InputObject $found -Compress",12000);
                var items=IO.Parse<Registration[]>(json);
                foreach(var item in items)if(item.issue!=null)item.issue="Windows 报告此安装状态或架构不可用。";
                return items.Where(x=>!stableOnly || x.name=="OpenAI.Codex")
                    .OrderBy(x=>x.name!="OpenAI.Codex").ThenByDescending(x=>x.Number).ToArray();
            }catch{}
            return new Registration[0];
        }
        // Fixed in-process commands only. Never interpolate a user-provided
        // filename into script text. No profile, network query or elevation.
        internal static string SystemQuery(string path,string body,int timeout){
            var script="$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';"+
                "[Console]::OutputEncoding=[Text.Encoding]::UTF8;try{"+body+";exit 0}catch{exit 1}";
            var info=new ProcessStartInfo(PowerShell,"-NoLogo -NoProfile -NonInteractive -EncodedCommand "+
                Convert.ToBase64String(Encoding.Unicode.GetBytes(script))){
                WorkingDirectory=Environment.SystemDirectory,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8
            };
            info.EnvironmentVariables["PSModulePath"]=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\Modules");
            if(path!=null)info.EnvironmentVariables["WHALE_PACKAGE_PATH"]=path;
            using(var process=Process.Start(info)){
                var output=process.StandardOutput.ReadToEndAsync();
                process.BeginErrorReadLine();
                if(!process.WaitForExit(timeout)){
                    try{process.Kill();}catch{}
                    throw new TimeoutException();
                }
                if(process.ExitCode!=0 || !output.Wait(3000) || output.Result.Length>131072)
                    throw new InvalidOperationException();
                return output.Result.Trim('\uFEFF','\r','\n',' ');
            }
        }
    }
}
