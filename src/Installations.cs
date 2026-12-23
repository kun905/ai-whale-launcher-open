// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace AIWhale {
    internal sealed class Installation {
        internal StoreApp App;
        internal string Channel,PathName,Version,Issue="",ValidatedStamp="";
        internal bool Preferred;
        internal bool Valid {get{return App!=null && String.IsNullOrEmpty(Issue) && !String.IsNullOrEmpty(ValidatedStamp);}}
    }

    // Keep the complete list and its per-entry diagnostics local. Selection
    // never persists a fallback. Only an explicit user action may do that.
    internal sealed class Installations {
        internal readonly List<Installation> Items=new List<Installation>();
        internal Installation Active;
        static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;

        static Installation Candidate(StoreApp app){
            return new Installation{App=app,Channel=app.Channel,PathName=app.PathName,Version=app.Version};
        }
        static Installation Invalid(string channel,string path,string issue,string version=null){
            return new Installation{Channel=channel,PathName=path,Issue=issue,Version=version};
        }
        static string Explain(string path){
            if(!Packages.IsLocalAbsolute(path))return "请选择本机磁盘上的 Codex 文件或文件夹。";
            try{
                var root=Path.GetFullPath(path);
                if(File.Exists(root)){
                    var name=Path.GetFileName(root);
                    if(!new[]{"ChatGPT.exe","Codex.exe","ChatGPT (Beta).exe"}.Contains(name,Paths))
                        return "请选择 Codex 桌面程序，不能选择安装包或其他程序。";
                    root=Path.GetDirectoryName(root);
                }
                if(!Directory.Exists(root))return "此安装位置已失效或不可访问，请重新选择。";
                if(Paths.Equals(Path.GetFileName(root),"resources"))root=Path.GetDirectoryName(root);
                if(Directory.Exists(Path.Combine(root,"app","resources")))root=Path.Combine(root,"app");
                if(!File.Exists(Path.Combine(root,"resources","app.asar")))return "安装目录缺少 Codex 桌面资源包。";
                if(!File.Exists(Path.Combine(root,"resources","codex.exe")))return "未找到可用的 Codex 命令行组件。";
            }catch{}
            return "找不到可用的桌面入口，请检查程序、版本和访问权限。";
        }
        static void Check(Installation item,Action<StoreApp> verify){
            var app=item.App;
            if(app==null || !String.IsNullOrEmpty(item.Issue))return;
            try{
                var stamp=app.Stamp();
                if(stamp=="")throw new Notice("安装文件不完整或无法访问，请重新安装。");
                var oldCli=app.CLI;
                verify(app);
                if(oldCli!=app.CLI && app.SeparateCli){
                    stamp=app.Stamp();
                    Packages.RequireTrusted(app);
                }
                if(stamp=="" || stamp!=app.Stamp())throw new Notice("检查期间程序发生变化，请重新检测。");
                item.ValidatedStamp=stamp;
            }catch(Notice n){item.Issue=n.Message;}
            catch(UnauthorizedAccessException){item.Issue="Windows 拒绝访问此程序，请检查权限。";}
            catch(System.Xml.XmlException){item.Issue="应用清单已损坏，请修复安装。";}
            catch(Exception){item.Issue="无法核对程序或运行命令行组件，请检查安装。";}
        }
        static void AddFactory(List<Installation> list,Func<StoreApp> factory,string channel){
            try{
                var app=factory();
                if(app!=null && app.Version!=null)list.Add(Candidate(app));
            }catch{list.Add(Invalid(channel,null,"无法读取安装信息，请重新检测。"));}
        }
        static bool LooksLikeDesktop(string path){
            if(File.Exists(path))return true;
            foreach(var dir in new[]{path,Path.Combine(path,"app")}){
                if(File.Exists(Path.Combine(dir,"resources","app.asar")) ||
                   File.Exists(Path.Combine(dir,"ChatGPT.exe")) ||
                   File.Exists(Path.Combine(dir,"ChatGPT (Beta).exe")) ||
                   File.Exists(Path.Combine(dir,"Codex.exe")) && Directory.Exists(Path.Combine(dir,"resources")))
                    return true;
            }
            return false;
        }
        static void AddLocal(List<Installation> list,string path,bool explicitPath){
            if(!Packages.IsLocalAbsolute(path)){
                if(explicitPath)list.Add(Invalid("local",null,Explain(path)));
                return;
            }
            int before=list.Count;
            try{
                if(!File.Exists(path) && !Directory.Exists(path)){
                    if(explicitPath)list.Add(Invalid("local",path,Explain(path)));
                    return;
                }
                IEnumerable<string> roots=new[]{path};
                if(Directory.Exists(path) && !Paths.Equals(Path.GetFileName(path),"resources"))
                    roots=roots.Concat(Packages.VersionFolders(path));
                foreach(var root in roots){
                    if(!explicitPath && !LooksLikeDesktop(root))continue;
                    var app=Packages.InstalledAt(root,exactFile:explicitPath);
                    if(app!=null)list.Add(Candidate(app));
                    else if(LooksLikeDesktop(root))list.Add(Invalid("local",root,Explain(root)));
                }
            }catch{}
            if(explicitPath && before==list.Count)list.Add(Invalid("local",path,Explain(path)));
        }
        static Version Number(Installation entry){
            Version n;
            return Version.TryParse(entry.Version,out n)?n:new Version();
        }
        internal static Installations Evaluate(IEnumerable<Installation> candidates,string preferredChannel,
            string preferredPath,Action<StoreApp> verify){
            var result=new Installations();
            var entries=result.Items;
            var paths=candidates.GroupBy(item=>String.IsNullOrWhiteSpace(item.PathName)
                ?Guid.NewGuid().ToString("N"):item.PathName,Paths).ToList();
            var winners=new Installation[paths.Count];
            // Signature validation and CLI probes are independent. Keep the
            // work bounded even when many old portable builds are retained.
            Parallel.For(0,paths.Count,new ParallelOptions{MaxDegreeOfParallelism=2},index=>{
                var group=paths[index];
                // Retry stale metadata for the same source. A failed Store
                // identity must never be downgraded to a local installation.
                var first=group.OrderBy(i=>i.Channel=="msix"?0:i.Channel=="portable"?1:2).First();
                winners[index]=first;
                foreach(var item in group.Where(i=>i.Channel==first.Channel)){
                    Check(item,verify);
                    if(item.Valid){winners[index]=item;break;}
                }
            });
            entries.AddRange(winners);
            var preferred=entries.Where(x=>x.Channel==preferredChannel);
            Installation chosen;
            if(!String.IsNullOrWhiteSpace(preferredPath)){
                chosen=preferred.FirstOrDefault(x=>Paths.Equals(x.PathName,preferredPath));
                if(chosen==null){
                    chosen=Invalid(preferredChannel,Packages.IsLocalAbsolute(preferredPath)?preferredPath:null,
                        "上次选择的具体版本不可用，请重新选择。");
                    entries.Add(chosen);
                }
            }else chosen=preferred.FirstOrDefault(x=>x.Valid)??preferred.FirstOrDefault();
            if(chosen!=null)chosen.Preferred=true;
            result.Active=chosen!=null && chosen.Valid?chosen:entries.FirstOrDefault(x=>x.Valid);
            return result;
        }
        static Installation Registered(Packages.Registration record){
            var app=record.Resolve();
            if(app!=null)return Candidate(app);
            return Invalid("msix",record.directory,record.issue??Explain(record.directory),record.version);
        }
        static Installation Portable(string path){
            var version=Path.GetFileName(path).Split('-')[0];
            var app=Packages.InstalledAt(path,version);
            return app==null?Invalid("portable",path,Explain(path),version):Candidate(app);
        }
        static bool Within(string path,string root){
            return !String.IsNullOrEmpty(path) && !String.IsNullOrEmpty(root) &&
                (Paths.Equals(path,root) || path.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase));
        }
        static Installation ResolveOwner(Installation item,Packages.Registration[] records){
            if(String.IsNullOrEmpty(item.PathName))return item;
            var record=records.FirstOrDefault(r=>Within(item.PathName,r.directory));
            Installation owned;
            if(record!=null)owned=Registered(record);
            else if(Within(item.PathName,Packages.Root)){
                var path=Packages.ManagedVersions().FirstOrDefault(root=>Within(item.PathName,root));
                if(path==null)return Invalid("portable",item.PathName,"无法确认此便携版的安装目录。");
                owned=Portable(path);
            }else return item;
            if(item.App!=null && owned.App!=null && !Packages.SameDesktop(item.App,owned.App))
                return Invalid(owned.Channel,item.PathName,"选择的程序与安装包的启动入口不一致。");
            return owned;
        }
        internal static Installations Scan(Func<StoreApp> registered,Func<StoreApp> portable,
            bool autoDiscovery,string favorite,string preferredChannel,string preferredPath){
            var candidates=new List<Installation>();
            var records=autoDiscovery?StoreApp.Registrations().ToArray():new Packages.Registration[0];
            if(autoDiscovery)candidates.AddRange(records.Select(Registered));
            else AddFactory(candidates,registered,"msix");
            AddFactory(candidates,portable,"portable");
            if(autoDiscovery){
                try{candidates.AddRange(Packages.ManagedVersions().Select(Portable).OrderByDescending(Number));}
                catch{candidates.Add(Invalid("portable",null,"无法读取便携版安装目录。"));}
                if(!String.IsNullOrWhiteSpace(favorite))AddLocal(candidates,favorite,true);
                if(preferredChannel=="local" && !String.IsNullOrWhiteSpace(preferredPath) && !Paths.Equals(preferredPath,favorite))
                    AddLocal(candidates,preferredPath,true);
                try{
                    var found=new List<Installation>();
                    foreach(var path in StoreApp.RunningDesktops().Concat(Packages.Locations()).Distinct(Paths)){
                        if(!Packages.IsLocalAbsolute(path) || path.StartsWith(Packages.Root+"\\",StringComparison.OrdinalIgnoreCase))
                            continue;
                        AddLocal(found,path,false);
                    }
                    candidates.AddRange(found.OrderByDescending(Number));
                }catch{candidates.Add(Invalid("local",null,"部分本机安装位置无法读取。"));}
                candidates.RemoveAll(i=>i.Channel=="local" && (Within(i.PathName,Packages.Root) ||
                    records.Any(r=>Within(i.PathName,r.directory))));
            }
            return Evaluate(candidates,preferredChannel,preferredPath,app=>app.CheckReady());
        }
        internal static Installation Selected(string path){
            var list=new List<Installation>();
            AddLocal(list,path,true);
            if(list.Any(item=>item.App!=null)){
                var records=StoreApp.Registrations().ToArray();
                list=list.Select(item=>ResolveOwner(item,records)).ToList();
            }
            var result=Evaluate(list.OrderByDescending(Number),null,null,app=>app.CheckReady());
            return result.Active??result.Items.First();
        }
    }
}
