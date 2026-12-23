// SPDX-License-Identifier: AGPL-3.0-only
// Ports normalize_desktop_path, dedupe_paths, looks_like_truncated_state
// and the project-key selection in BigPizzaV3/CodexPlusPlus
// crates/codex-plus-core/src/codex_app_state.rs at eea63e0369d20677ef600727d78433bc6a170e4f.
// Copyright (c) 2026 BigPizzaV3 and CodexPlusPlus contributors.
// AI Whale, 2026-12-19: read project-only data from independent homes,
// reconcile local roots and IDs. Do not transfer an account's renderer state.
// AI Whale, 2026-12-23: optional read-only preview with conflict reporting.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal sealed class LocalProject {
        public string Name;
        public string[] Roots;
        public string Key;
        internal static string Normalize(string value){
            if(String.IsNullOrWhiteSpace(value) || value.Length>4096 || value.Any(Char.IsControl))return null;
            string path=value.Trim().Replace('/','\\');
            if(path.StartsWith(@"\\?\",StringComparison.Ordinal))path=path.Substring(4);
            if(!Regex.IsMatch(path,@"\A[a-zA-Z]:\\") || path.IndexOf(':',2)>=0)return null;
            path=path.TrimEnd('\\');
            if(path.Length<=3 || path.Substring(3).Split('\\').Any(x=>x=="" || x.EndsWith(".") || x.EndsWith(" ") ||
                Regex.IsMatch(x,@"(?i)^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\..*)?$")))return null;
            try{return Path.GetFullPath(path);}
            catch(Exception){return null;}
        }
        internal static string Digest(string value){return IO.Hash(IO.Utf8.GetBytes(value));}
        internal static bool Inside(string path,string dir){
            return !String.IsNullOrEmpty(dir) && (path+"\\").StartsWith(dir.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
        }
        internal static bool Usable(string path,IEnumerable<string> homes){
            try{
                var drive=new DriveInfo(Path.GetPathRoot(path));
                if(drive.DriveType!=DriveType.Fixed && drive.DriveType!=DriveType.Removable)return false;
                if(Inside(path,IO.Root) || Inside(path,Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ||
                   path.Equals(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),StringComparison.OrdinalIgnoreCase) ||
                   homes.Any(h=>Inside(path,h)) || !Directory.Exists(path))return false;
                for(var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent)
                    if((dir.Attributes&FileAttributes.ReparsePoint)!=0)return false;
                return true;
            }catch(Exception){return false;}
        }
        internal static LocalProject Make(string name,IEnumerable<string> paths,bool preview=false){
            var ordered=new List<string>();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string value in paths){
                string clean=preview?ProjectPreview.Clean(value):Normalize(value);
                // Never silently broaden access or change the primary folder
                // by dropping an unsupported secondary root.
                if(clean==null || ordered.Count>=128)return null;
                if(seen.Add(clean))ordered.Add(clean);
            }
            if(ordered.Count==0)return null;
            if(String.IsNullOrWhiteSpace(name) || name.Length>240 || name.Any(Char.IsControl))
                name=Path.GetFileName(ordered[0]);
            var id=String.Join("\n",ordered.Select(x=>x.ToUpperInvariant()).OrderBy(x=>x,StringComparer.Ordinal));
            return new LocalProject{Name=name.Trim(),Roots=ordered.ToArray(),Key=Digest(id)};
        }
    }

    internal sealed class ProjectSource {
        internal readonly List<LocalProject> Projects=new List<LocalProject>();
        internal readonly Dictionary<string,string> Assigned=new Dictionary<string,string>();
        internal readonly HashSet<string> Loose=new HashSet<string>();
        internal readonly HashSet<string> NativeMembers=new HashSet<string>();
        internal bool HasNativeIndex;
        ProjectPreview preview;
        internal int Issues;
        readonly Dictionary<string,string> ids=new Dictionary<string,string>();
        readonly HashSet<string> known=new HashSet<string>();
        readonly Dictionary<string,string> aliases=new Dictionary<string,string>();
        readonly HashSet<string> deleted=new HashSet<string>();
        internal static bool Present(string home){
            return new[]{"state_5.sqlite",".codex-global-state.sqlite",".codex-global-state.json"}.Any(n=>File.Exists(Path.Combine(home,n)));
        }
        internal static ProjectSource Read(string home,string original,CancellationToken token,ProjectPreview preview=null){
            var result=new ProjectSource{preview=preview};
            if(!Directory.Exists(home))return result;
            token.ThrowIfCancellationRequested();
            HistorySources.CheckDirectory(original,home);
            var state=Path.Combine(home,"state_5.sqlite");
            try{
                if(preview!=null)HistoryFile.ValidatePath(state,original);
                if(preview!=null && !ProjectReader.DefaultStorage(home)){preview.CustomStorage();result.Issues++;}
                else if(File.Exists(state) && new FileInfo(state).Length>=512)result.ReadNative(home,original,token);
                else if(preview!=null && File.Exists(state)){preview.Skipped("state_5.sqlite");result.Issues++;}
            }catch(OperationCanceledException){throw;}
            catch(Exception){if(preview!=null)preview.Skipped("state_5.sqlite");result.Issues++;}
            try{
                var desktop=Path.Combine(home,ProjectSidebar.Database);
                var json=Path.Combine(home,ProjectSidebar.JsonFile);
                JObject fields=null;
                if(File.Exists(desktop)){
                    fields=new JObject();
                    using(var db=new ProjectReader(home,original,true,token,preview!=null)){
                        db.CheckDesktopFormat();
                        db.Sidebar(r=>fields[r[0]]=Parse(r[1]));
                    }
                }else if(File.Exists(json)){
                    using(var input=HistoryFile.Open(json,false,original))
                    using(var reader=new StreamReader(input,IO.Utf8)){
                        if(input.Length>32*1024*1024)throw new InvalidDataException();
                        fields=Parse(reader.ReadToEnd()) as JObject;
                        if(fields==null)throw new InvalidDataException();
                    }
                }
                if(fields!=null)result.ReadSidebar(fields,home,token);
            }catch(OperationCanceledException){throw;}
            catch(Exception){if(preview!=null)preview.Skipped(ProjectSidebar.Database);result.Issues++;}
            return result;
        }
        internal static JToken Parse(string text){
            using(var reader=new JsonTextReader(new StringReader(text))){
                reader.MaxDepth=48;reader.DateParseHandling=DateParseHandling.None;
                var result=JToken.Load(reader,new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error});
                if(reader.Read())throw new InvalidDataException();
                return result;
            }
        }
        void Add(string id,string name,IEnumerable<string> paths){
            if(String.IsNullOrWhiteSpace(id) || id.Length>4096 || ids.ContainsKey(id))return;
            var proj=LocalProject.Make(name,paths,preview!=null);
            if(proj==null){Issues++;return;}
            if(Projects.Count>=2048)throw new InvalidDataException();
            ids[id]=proj.Key;
            if(known.Add(proj.Key))Projects.Add(proj);
        }
        void ReadNative(string home,string original,CancellationToken token){
            using(var db=new ProjectReader(home,original,false,token,preview!=null)){
                if(preview!=null)db.PreviewThreads(preview.IndexThread,preview.IndexEdge);
                if(!db.HasTable("projects") || !db.HasTable("project_roots"))return;
                var paths=new List<string>();
                string id=null,name=null;
                db.Projects(row=>{
                    if(row[0]!=id){
                        if(id!=null)Add(id,name,paths);
                        id=row[0];name=row[1];paths.Clear();
                    }
                    paths.Add(row[2]);
                });
                if(id!=null)Add(id,name,paths);
                if(db.HasTable("threads")){
                    db.Memberships(r=>{
                        string key;
                        if(HistorySync.ValidId(r[0]) && r[1]!=null && ids.TryGetValue(r[1],out key)){
                            Assigned[r[0]]=key;
                            NativeMembers.Add(r[0]);
                        }else if(preview!=null)Issues++;
                    });
                    HasNativeIndex=true;
                }
            }
        }
        static string Text(JToken t){return t!=null && t.Type==JTokenType.String?(string)t:null;}
        static IEnumerable<string> Strings(JToken array){
            return (array as JArray??new JArray()).Select(Text).Where(s=>!String.IsNullOrWhiteSpace(s));
        }
        void ReadSidebar(JObject fields,string home,CancellationToken token){
            var local=fields["local-projects"] as JObject;
            var assignments=fields["thread-project-assignments"] as JObject;
            var order=Strings(fields["project-order"]).ToList();
            var oldRoots=Strings(fields["electron-saved-workspace-roots"]).ToList();
            if(local==null && assignments!=null && assignments.HasValues && oldRoots.Count==0 && Projects.Count==0)
                throw new InvalidDataException();
            // The native and renderer IDs usually differ. A moved profile
            // may have a map for its previous home. Match only known IDs.
            var maps=fields["app-server-project-id-by-legacy-project-id-by-host"] as JObject;
            if(maps!=null)foreach(var host in maps.Properties().Where(x=>x.Name.StartsWith("local:",StringComparison.Ordinal))
                .OrderByDescending(x=>String.Equals(x.Name,"local:"+home,StringComparison.OrdinalIgnoreCase))){
                var map=host.Value as JObject;
                if(map==null)continue;
                foreach(var item in map.Properties()){
                    string key;var id=Text(item.Value);
                    if(id!=null && ids.TryGetValue(id,out key) && !aliases.ContainsKey(item.Name))aliases.Add(item.Name,key);
                    else if(HasNativeIndex && HistorySync.ValidId(id) &&
                        String.Equals(host.Name,"local:"+home,StringComparison.OrdinalIgnoreCase) && !ids.ContainsKey(id))
                        deleted.Add(item.Name);
                }
            }
            if(local!=null){
                foreach(var id in order.Concat(local.Properties().Select(x=>x.Name)).Distinct()){
                    token.ThrowIfCancellationRequested();
                    if(deleted.Contains(id))continue;
                    var item=local[id] as JObject;
                    if(item==null || item["rootPaths"]==null)continue;
                    string key;
                    var paths=item["rootPaths"] as JArray;
                    if(aliases.TryGetValue(id,out key) || (preview!=null && ids.TryGetValue(id,out key))){
                        if(preview!=null){
                            var sidebar=paths==null?null:LocalProject.Make(null,paths.Select(Text),true);
                            if(sidebar==null || sidebar.Key!=key)preview.DisputedProject(key);
                        }
                        ids[id]=key;continue;
                    }
                    if(paths==null || paths.Any(t=>Text(t)==null)){Issues++;continue;}
                    if(paths.Count>0)Add(id,Text(item["name"]),paths.Select(Text));
                }
            }else if(oldRoots.Count>0){
                var labels=fields["electron-workspace-root-labels"] as JObject;
                Func<string,string> normalize=LocalProject.Normalize;
                if(preview!=null)normalize=ProjectPreview.Clean;
                var validRoots=new HashSet<string>(oldRoots.Select(normalize),StringComparer.OrdinalIgnoreCase);
                if(preview!=null && validRoots.Contains(null))Issues++;
                foreach(string path in order.Concat(oldRoots).Distinct(StringComparer.OrdinalIgnoreCase)){
                    string root=normalize(path);
                    if(root!=null && validRoots.Contains(root))
                        Add(path,labels==null?null:Text(labels[path]),new[]{root});
                }
            }
            foreach(string id in Strings(fields["projectless-thread-ids"])){
                if(!HistorySync.ValidId(id))continue;
                if(!Assigned.ContainsKey(id))Loose.Add(id);
                else if(preview!=null)preview.DisputedMember(id);
            }
            var hosts=fields["thread-project-membership-host-ids"] as JObject;
            if(assignments!=null)foreach(var entry in assignments.Properties()){
                string thread=entry.Name;
                var assignment=entry.Value as JObject;
                if(!HistorySync.ValidId(thread) || Loose.Contains(thread) || assignment==null)continue;
                var host=hosts==null?null:Text(hosts[thread]);
                string project,refId=Text(assignment["projectId"]);
                bool remote=Text(assignment["projectKind"])!="local" || (host!=null && host!="local");
                if(Assigned.ContainsKey(thread)){
                    if(preview!=null && (remote || refId==null || !ids.TryGetValue(refId,out project) ||
                        project!=Assigned[thread]))preview.DisputedMember(thread);
                    continue;
                }
                if(remote){Loose.Add(thread);continue;}
                if(refId!=null && ids.TryGetValue(refId,out project))Assigned[thread]=project;
                else Loose.Add(thread);
            }
            var hints=fields["thread-workspace-root-hints"] as JObject;
            if(hints!=null)foreach(var hint in hints.Properties()){
                if(!HistorySync.ValidId(hint.Name) || Assigned.ContainsKey(hint.Name) || Loose.Contains(hint.Name))continue;
                var key=BestMatch(Projects,Text(hint.Value));
                if(key!=null)Assigned[hint.Name]=key;
            }
        }
        internal static string BestMatch(IEnumerable<LocalProject> projects,string value){
            var path=LocalProject.Normalize(value);
            if(path==null)return null;
            string match=null;int longest=0;
            foreach(var item in projects)foreach(string root in item.Roots){
                if(root.Length<longest || !LocalProject.Inside(path,root))continue;
                if(root.Length==longest && item.Key!=match){match=null;continue;}
                match=item.Key;longest=root.Length;
            }
            return match;
        }
    }
}
