// SPDX-License-Identifier: AGPL-3.0-only
// Based on the add-only, current-first state merge from
// BigPizzaV3/CodexPlusPlus crates/codex-plus-core/src/codex_app_state.rs
// eea63e0369d20677ef600727d78433bc6a170e4f, AGPL-3.0-only.
// Copyright (c) 2026 BigPizzaV3 and CodexPlusPlus contributors.
// AI Whale, 2026-12-19: reconcile the two project IDs per managed home.
// Write five project fields only. Keep credentials, selections, permission
// grants, account scopes, renderer atoms, queues and unknown values intact.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal sealed class ProjectSidebar {
        internal const string Database=".codex-global-state.sqlite";
        internal const string JsonFile=".codex-global-state.json";
        const string Local="local-projects",Order="project-order",Assigned="thread-project-assignments",
            Host="thread-project-membership-host-ids",Map="app-server-project-id-by-legacy-project-id-by-host";
        static readonly HashSet<string> Fields=new HashSet<string>{Local,Order,Assigned,Host,Map};
        internal static bool Allowed(string key){return Fields.Contains(key);}
        readonly string home,host;
        readonly bool sql;
        readonly byte[] before;
        readonly JObject all=new JObject(),initial=new JObject();
        readonly JObject local,assigned,hosts,links,maps;
        readonly JArray order;
        readonly HashSet<string> unassigned=new HashSet<string>();
        readonly Dictionary<string,string> byKey=new Dictionary<string,string>();
        readonly Dictionary<string,string> byNative=new Dictionary<string,string>();
        readonly HashSet<string> collision=new HashSet<string>();
        internal static void CheckTarget(string home){
            Provider.CheckDirectory(home);
            if(home==IO.Data("Relay") || home==IO.Data("Official"))return;
            string id=Path.GetFileName(home);
            if(!Regex.IsMatch(id,@"\A[a-f0-9]{32}\z") || home!=Preferences.ProfileHome(id))throw new InvalidDataException();
        }
        static T Field<T>(JObject doc,string name) where T:JToken,new(){
            if(doc[name]==null)return new T();
            var token=doc[name] as T;
            if(token==null)throw new InvalidDataException();
            return token;
        }
        internal ProjectSidebar(string home,CancellationToken cancel){
            CheckTarget(home);
            this.home=home;
            host="local:"+home;
            string side=Path.Combine(home,Database),json=Path.Combine(home,JsonFile);
            HistoryFile.ValidatePath(side);
            sql=File.Exists(side);
            if(sql){
                using(var db=new ProjectReader(home,null,true,cancel)){
                    db.CheckDesktopFormat();
                    db.Sidebar(row=>all.Add(row[0],ProjectSource.Parse(row[1])));
                }
            }else{
                HistoryFile.ValidatePath(json);
                before=new byte[0];
                if(File.Exists(json)){
                    using(var f=HistoryFile.Open(json))before=Net.Read(f,32*1024*1024);
                    all=ProjectSource.Parse(IO.Utf8.GetString(before).TrimStart('\uFEFF')) as JObject;
                    if(all==null)throw new InvalidDataException();
                }
            }
            foreach(var f in Fields)if(all[f]!=null)initial[f]=all[f].DeepClone();
            local=Field<JObject>(all,Local);
            order=Field<JArray>(all,Order);
            assigned=Field<JObject>(all,Assigned);
            hosts=Field<JObject>(all,Host);
            maps=Field<JObject>(all,Map);
            links=Field<JObject>(maps,host);
            if(assigned.Count>0 && all[Local]==null && all[Map]==null)throw new InvalidDataException();
            foreach(var item in Field<JArray>(all,"projectless-thread-ids"))
                if(item.Type==JTokenType.String)unassigned.Add((string)item);
            foreach(var item in local.Properties()){
                var obj=item.Value as JObject;
                if(obj==null)throw new InvalidDataException();
                var roots=obj["rootPaths"] as JArray;
                if(roots==null || roots.Any(value=>value.Type!=JTokenType.String))continue;
                var p=LocalProject.Make(null,roots.Values<string>());
                if(p==null)continue;
                if(byKey.ContainsKey(p.Key))collision.Add(p.Key);
                else byKey.Add(p.Key,item.Name);
            }
            foreach(var entry in links.Properties()){
                if(entry.Value.Type!=JTokenType.String)continue;
                var id=(string)entry.Value;
                if(!byNative.ContainsKey(id))byNative.Add(id,entry.Name);
            }
        }
        internal bool HasFolder(string key){return byKey.ContainsKey(key);}
        internal bool HasAssignment(string thread){
            var h=hosts[thread];
            return unassigned.Contains(thread) || assigned[thread]!=null ||
                (h!=null && (h.Type!=JTokenType.String || (string)h!="local"));
        }
        internal string LocalId(LocalProject project){
            string id;
            if(collision.Contains(project.Key))throw new InvalidDataException();
            if(byKey.TryGetValue(project.Key,out id))return id;
            // Stable per-profile import identity. The desktop uses this UUID
            // as the app-server idempotency key during its own migration.
            var str=LocalProject.Digest("ai-whale-project\n"+home.ToUpperInvariant()+"\n"+project.Key);
            return str.Substring(0,8)+"-"+str.Substring(8,4)+"-4"+str.Substring(13,3)+"-8"+
                str.Substring(17,3)+"-"+str.Substring(20,12);
        }
        internal string Include(CodexAppServer.Project project){
            var item=project.Local();
            if(item==null)throw new InvalidDataException();
            string id;
            if(!byNative.TryGetValue(project.id,out id))id=LocalId(item);
            if(String.IsNullOrEmpty(id) || id.Length>512 || (links[id]!=null &&
                (links[id].Type!=JTokenType.String || (string)links[id]!=project.id)))throw new InvalidDataException();
            string match;
            if(byKey.TryGetValue(item.Key,out match) && match!=id)throw new InvalidDataException();
            if(local[id]==null){
                long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                local.Add(id,new JObject{{"id",id},{"name",item.Name},{"rootPaths",new JArray(item.Roots)},
                    {"createdAt",now},{"updatedAt",now}});
                byKey[item.Key]=id;
            }else if(!byKey.ContainsKey(item.Key))throw new InvalidDataException();
            if(!order.Any(x=>x.Type==JTokenType.String && (string)x==id))order.Add(id);
            if(links[id]==null)links.Add(id,project.id);
            byNative[project.id]=id;
            return id;
        }
        internal void Join(string thread,string id){
            if(!HistorySync.ValidId(thread) || local[id]==null)throw new InvalidDataException();
            if(HasAssignment(thread))return;
            assigned.Add(thread,new JObject{{"projectKind","local"},{"projectId",id}});
            if(hosts[thread]==null)hosts.Add(thread,"local");
        }
        internal void Commit(CancellationToken cancel,Action guard){
            if(links.Count>0 && maps[host]==null)maps.Add(host,links);
            var next=new Dictionary<string,JToken>{{Local,local},{Order,order},{Assigned,assigned},{Host,hosts},{Map,maps}};
            var changes=new Dictionary<string,string>();
            foreach(var item in next){
                if(!item.Value.HasValues || JToken.DeepEquals(initial[item.Key],item.Value))continue;
                changes.Add(item.Key,item.Value.ToString(Formatting.None));
                if(all[item.Key]==null)all.Add(item.Key,item.Value);
            }
            if(changes.Count==0)return;
            CheckTarget(home);
            cancel.ThrowIfCancellationRequested();
            if(guard!=null)guard();
            string previous=IO.Data(Path.Combine("LocalHistory","before-projects-"+LocalProject.Digest(home).Substring(0,16)+".dpapi"));
            HistoryFile.ValidatePath(previous);
            var bytes=IO.Utf8.GetBytes(initial.ToString(Formatting.None));
            IO.Protect(previous,bytes);
            if(!IO.Unprotect(previous).SequenceEqual(bytes))throw new IOException();
            cancel.ThrowIfCancellationRequested();
            if(sql){
                ProjectReader.Commit(home,latest=>{
                    foreach(var key in Fields){
                        string raw;
                        if(latest.TryGetValue(key,out raw)){
                            if(!JToken.DeepEquals(ProjectSource.Parse(raw),initial[key]))throw new IOException();
                        }else if(initial[key]!=null)throw new IOException();
                    }
                    var prior=all["projectless-thread-ids"];
                    string value;
                    if(latest.TryGetValue("projectless-thread-ids",out value)?
                        !JToken.DeepEquals(ProjectSource.Parse(value),prior):prior!=null)throw new IOException();
                },changes,cancel);
            }else{
                var path=Path.Combine(home,JsonFile);
                HistoryFile.ValidatePath(path);
                if(File.Exists(Path.Combine(home,Database)) || (before.Length==0 && File.Exists(path)))throw new IOException();
                var data=IO.Utf8.GetBytes(all.ToString(Formatting.None));
                if(data.Length>32*1024*1024)throw new InvalidDataException();
                IO.Write(path,data,before);
            }
        }
    }
}
