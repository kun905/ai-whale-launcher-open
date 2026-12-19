// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 AI Whale contributors.
// Use the selected desktop's own project store. Do not copy project IDs,
// trust settings, account ownership, permissions, environments or file data.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace AIWhale {
    internal sealed partial class CodexAppServer {
        internal sealed class Folder {public string path {get;set;}}
        internal sealed class Project {
            public string id {get;set;}
            public string name {get;set;}
            public Folder[] roots {get;set;}
            internal LocalProject Local(){
                if(!HistorySync.ValidId(id) || roots==null || roots.Any(x=>x==null))return null;
                return LocalProject.Make(name,roots.Select(x=>x.path));
            }
        }
        sealed class ProjectList {public Project[] data {get;set;} public string nextCursor {get;set;}}
        sealed class OneProject {public Project project {get;set;}}
        internal List<Project> ListProjects(){
            var list=new List<Project>();
            var visited=new HashSet<string>();
            string cursor=null;
            do{
                var page=Call<ProjectList>("project/list",new {cursor,limit=50,sortKey="position",sortDirection="asc"});
                if(page.data==null || page.data.Any(x=>x==null))throw Unavailable();
                list.AddRange(page.data);
                cursor=page.nextCursor;
                if(list.Count>4096 || !visited.Add(cursor))throw Unavailable();
            }while(!String.IsNullOrEmpty(cursor));
            return list;
        }
        internal Project ImportProject(LocalProject item,string[] threads,string identity=null){
            var key=identity??Guid.NewGuid().ToString("D");
            var roots=item.Roots.Select(x=>new {path=x}).ToArray();
            var added=Call<OneProject>("project/import",new {idempotencyKey=key,name=item.Name,roots,threads},30000).project;
            var actual=added==null?null:added.Local();
            if(actual==null || actual.Key!=item.Key)throw Unavailable();
            return added;
        }
        internal IEnumerable<Conversation> ProjectThreads(IEnumerable<string> ids,bool archived,string provider){
            var list=ids.ToArray();
            for(int i=0;i<list.Length;i+=24){
                var requested=list.Skip(i).Take(24).ToArray();
                var page=Call<LocalList>("thread/list",new {includedThreadIds=requested,limit=24,archived,
                    modelProviders=new[]{provider},useStateDbOnly=true});
                if(page.data==null)throw Unavailable();
                foreach(var item in page.data)
                    if(item!=null && requested.Contains(item.id) && item.modelProvider==provider)yield return item;
            }
        }
        internal void AssignProject(string threadId,string projectId){
            if(!HistorySync.ValidId(threadId) || !HistorySync.ValidId(projectId))throw new InvalidDataException();
            var reply=Call<DialogRead>("thread/metadata/update",new {threadId,projectId}).thread;
            if(reply==null || reply.id!=threadId || reply.projectId!=projectId)throw Unavailable();
        }
    }
    internal sealed partial class HistorySync {
        // Stored in the existing DPAPI ledger. Keep a local deletion or a
        // manual unassignment from being undone when another profile is stale.
        sealed class ProjectRecord {
            public HashSet<string> roots=new HashSet<string>();
            public HashSet<string> assigned=new HashSet<string>();
            public HashSet<string> displayed=new HashSet<string>();
            public HashSet<string> loose=new HashSet<string>();
        }
        readonly HashSet<string> eligible=new HashSet<string>();
        readonly bool projectSync;
        void CheckCommit(){
            cancel.ThrowIfCancellationRequested();
            if(beforeCommit!=null)beforeCommit();
            cancel.ThrowIfCancellationRequested();
        }
        void SyncProjects(HashSet<string> seen){
            if(!projectSync)return;
            progress("正在检查项目文件夹…");
            var candidates=new Dictionary<string,LocalProject>();
            var sorted=new List<LocalProject>();
            var claimed=new Dictionary<string,string>();
            var skip=new HashSet<string>();
            foreach(var source in homes.Where(x=>x.Key!=key && seen.Contains(x.Key))
                       .OrderByDescending(x=>HistorySources.IsSource(x.Key))){
                cancel.ThrowIfCancellationRequested();
                if(!ProjectSource.Present(source.Value))continue;
                var orig=HistorySources.IsSource(source.Key)?source.Value:null;
                var plan=ProjectSource.Read(source.Value,orig,cancel);
                report.projectIssues+=plan.Issues;
                foreach(var item in plan.Projects){
                    if(candidates.ContainsKey(item.Key))continue;
                    candidates.Add(item.Key,item);
                    if(!item.Roots.All(r=>LocalProject.Usable(r,homes.Values))){report.missingProjects++;continue;}
                    sorted.Add(item);
                }
                foreach(var pair in plan.Assigned){
                    List<HistoryFile> files;
                    if(!eligible.Contains(pair.Key) || !copies.TryGetValue(pair.Key,out files) ||
                       !files.Any(f=>f.Key==source.Key))continue;
                    string old;
                    if(claimed.TryGetValue(pair.Key,out old) && old!=pair.Value)skip.Add(pair.Key);
                    else claimed[pair.Key]=pair.Value;
                }
                foreach(string id in plan.Loose){
                    List<HistoryFile> files;
                    if(copies.TryGetValue(id,out files) && files.Any(f=>f.Key==source.Key))skip.Add(id);
                }
                ProjectRecord priorSource;
                if(ledger.projects.TryGetValue(source.Key,out priorSource)){
                    foreach(string id in priorSource.loose.Concat(priorSource.assigned)){
                        List<HistoryFile> files;
                        bool detached=priorSource.assigned.Contains(id) && plan.HasNativeIndex && !plan.NativeMembers.Contains(id);
                        if((detached || !plan.Assigned.ContainsKey(id)) && copies.TryGetValue(id,out files) && files.Any(f=>f.Key==source.Key))
                            skip.Add(id);
                    }
                }
            }
            report.sourceProjects=candidates.Count;
            if(sorted.Count==0)return;
            ProjectRecord prior;
            if(!ledger.projects.TryGetValue(key,out prior))ledger.projects[key]=prior=new ProjectRecord();
            if(prior==null || prior.roots==null || prior.assigned==null)throw new InvalidDataException();
            CheckCommit();
            CheckHome(home,key=="Relay");
            var sidebar=new ProjectSidebar(home,cancel);
            if(server==null)server=new CodexAppServer(cli,home,cancel,true);
            var remote=server.ListProjects();
            var ids=new Dictionary<string,CodexAppServer.Project>();
            var projectKeys=new Dictionary<string,string>();
            var ambiguous=new HashSet<string>();
            foreach(var project in remote){
                var local=project.Local();
                if(local==null)continue;
                if(ids.ContainsKey(local.Key))ambiguous.Add(local.Key);
                else ids.Add(local.Key,project);
                projectKeys[project.id]=local.Key;
                prior.roots.Add(local.Key);
            }
            var active=new List<LocalProject>();
            foreach(var item in sorted){
                if(ambiguous.Contains(item.Key)){report.projectIssues++;continue;}
                if((!ids.ContainsKey(item.Key) && prior.roots.Contains(item.Key)) ||
                   (prior.displayed.Contains(item.Key) && !sidebar.HasFolder(item.Key))){
                    report.projectsRemoved++;continue;
                }
                active.Add(item);
            }
            if(active.Count==0)return;
            var desired=new Dictionary<string,string>();
            var sourceKeys=new HashSet<string>(active.Select(p=>p.Key));
            var nativeMembership=new HashSet<string>();
            foreach(string id in skip)if(eligible.Contains(id))prior.loose.Add(id);
            var pending=eligible.Where(id=>!prior.assigned.Contains(id) && !skip.Contains(id) &&
                (!prior.loose.Contains(id) || claimed.ContainsKey(id)) && !sidebar.HasAssignment(id)).ToArray();
            foreach(bool archive in new[]{false,true}){
                var subset=pending.Where(id=>copies[id].Any(f=>f.Target && f.Archived==archive));
                foreach(var t in server.ProjectThreads(subset,archive,provider)){
                    // Keep an existing membership even if the source moved.
                    var record=copies[t.id].First(x=>x.Target);
                    if(!CodexAppServer.MatchesFile(t,record.PathName))continue;
                    string match;
                    if(!String.IsNullOrEmpty(t.projectId)){
                        if(!projectKeys.TryGetValue(t.projectId,out match))continue;
                        nativeMembership.Add(t.id);
                    }else if(!claimed.TryGetValue(t.id,out match))
                        match=ProjectSource.BestMatch(sorted,t.cwd);
                    if(match!=null && sourceKeys.Contains(match))desired[t.id]=match;
                }
            }
            int i=0;
            var placed=new List<string>();
            var recorded=new List<string>();
            int added=0;
            foreach(var item in active){
                cancel.ThrowIfCancellationRequested();
                var members=desired.Where(k=>k.Value==item.Key).Select(k=>k.Key).ToArray();
                CodexAppServer.Project project;
                i++;
                if(!ids.TryGetValue(item.Key,out project)){
                    progress("正在恢复项目 "+i+" / "+active.Count+"…");
                    CheckCommit();
                    try{
                        project=server.ImportProject(item,new string[0],sidebar.LocalId(item));
                        ids[item.Key]=project;
                        prior.roots.Add(item.Key);
                        added++;
                    }catch(OperationCanceledException){throw;}
                    catch(Exception){report.projectIssues++;continue;}
                }
                string displayId;
                try{displayId=sidebar.Include(project);}
                catch(InvalidDataException){report.projectIssues++;continue;}
                recorded.Add(item.Key);
                foreach(string thread in members){
                    CheckCommit();
                    try{
                        if(!nativeMembership.Contains(thread))server.AssignProject(thread,project.id);
                        sidebar.Join(thread,displayId);
                        placed.Add(thread);
                    }catch(OperationCanceledException){throw;}
                    catch(Exception){report.projectIssues++;}
                }
            }
            sidebar.Commit(cancel,CheckCommit);
            prior.displayed.UnionWith(recorded);
            prior.assigned.UnionWith(placed);
            prior.loose.ExceptWith(placed);
            report.grouped=placed.Count;
            report.projectsAdded=added;
            report.projects=recorded.Count;
        }
    }
}
