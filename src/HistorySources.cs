// SPDX-License-Identifier: AGPL-3.0-only
// Local read-only import roots. The launcher never starts an app-server in
// one of these homes and never uses their configuration, login or database.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace AIWhale {
    internal static class HistorySources {
        internal static Func<IEnumerable<string>> DefaultRoots=Standard;
        static IEnumerable<string> Standard(){
            var profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if(!String.IsNullOrWhiteSpace(profile))yield return Path.Combine(profile,".codex");
            yield return Environment.GetEnvironmentVariable("CODEX_HOME");
            string saved=null;
            try{saved=Environment.GetEnvironmentVariable("CODEX_HOME",EnvironmentVariableTarget.User);}catch{}
            yield return saved;
        }
        internal static bool IsSource(string key){return key.StartsWith("Source.",StringComparison.Ordinal);}
        internal static bool IsShared(string home){
            return String.Equals(Path.GetFullPath(home).TrimEnd('\\'),Provider.DefaultHome().TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);
        }
        internal static string SharedHome(){
            string home=Normalize(Provider.DefaultHome());
            if(home==null || !IsShared(home) || !Directory.Exists(home))throw new Notice("请先确认本机 Codex 目录。");
            CheckDirectory(home,home);
            return home;
        }
        internal static string Key(string root){
            return "Source."+IO.Hash(IO.Utf8.GetBytes(root.ToUpperInvariant())).Substring(0,24);
        }
        internal static string Normalize(string value){
            if(String.IsNullOrWhiteSpace(value))return null;
            var path=Environment.ExpandEnvironmentVariables(value.Trim().Trim('"')).Replace('/','\\');
            if(!Regex.IsMatch(path,@"\A[a-zA-Z]:\\") || path.IndexOf(':',2)>=0)return null;
            path=Path.GetFullPath(path).TrimEnd('\\');
            if(path.Length<4 || new DriveInfo(Path.GetPathRoot(path)).DriveType==DriveType.Network)return null;
            var managed=Path.GetFullPath(IO.Root).TrimEnd('\\')+"\\";
            if((path+"\\").StartsWith(managed,StringComparison.OrdinalIgnoreCase) ||
               managed.StartsWith(path+"\\",StringComparison.OrdinalIgnoreCase))return null;
            return path;
        }
        internal static void CheckDirectory(string root,string folder){
            if(root==null){Provider.CheckDirectory(folder);return;}
            string path=Path.GetFullPath(folder).TrimEnd('\\');
            if(!(path+"\\").StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
            for(var item=new DirectoryInfo(path);item!=null;item=item.Parent){
                if(item.Exists && (item.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
            }
        }
        internal static string Selected(string input){
            try{
                var name=Path.GetFileName(input.TrimEnd('\\'));
                if(String.Equals(name,"sessions",StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(name,"archived_sessions",StringComparison.OrdinalIgnoreCase))
                    input=Path.GetDirectoryName(input.TrimEnd('\\'));
                var root=Normalize(input);
                if(root!=null && Directory.Exists(root)){
                    CheckDirectory(root,root);
                    foreach(var dir in new[]{"sessions","archived_sessions"}){
                        var path=Path.Combine(root,dir);
                        if(Directory.Exists(path)){CheckDirectory(root,path);return root;}
                    }
                    if(ProjectSource.Present(root))return root;
                }
            }catch(Exception){}
            throw new Notice("请选择原来的 .codex 或含有对话、项目记录的目录。请勿选择 Codex 安装目录。");
        }
        internal static Dictionary<string,string> Roots(Preferences prefs){
            var result=new Dictionary<string,string>();
            if(!prefs.historySync || !prefs.importOriginals)return result;
            foreach(string input in DefaultRoots().Concat(new[]{prefs.historyFolder})){
                try{
                    var root=Normalize(input);
                    if(root==null)continue;
                    result[Key(root)]=root;
                }catch(Exception){}
            }
            return result;
        }
        internal sealed class Summary {
            public int roots {get;set;}
            public int found {get;set;}
            public int skipped {get;set;}
            public int projects {get;set;}
            public int projectIssues {get;set;}
        }
        internal static Summary Inspect(Preferences prefs,CancellationToken token){
            var summary=new Summary();
            var unique=new HashSet<string>();
            var projects=new HashSet<string>();
            foreach(var item in Roots(prefs)){
                try{
                    var root=item.Value;
                    CheckDirectory(root,root);
                    if(!Directory.Exists(root))continue;
                    summary.roots++;
                    if(prefs.syncProjects && ProjectSource.Present(root)){
                        var source=ProjectSource.Read(root,root,token);
                        foreach(var project in source.Projects)projects.Add(project.Key);
                        summary.projectIssues+=source.Issues;
                    }
                    foreach(var file in HistorySync.Discover(root,root,token)){
                        var parsed=HistorySync.FilePattern.Match(Path.GetFileName(file));
                        if(parsed.Success)unique.Add(parsed.Groups["id"].Value);
                    }
                }catch(OperationCanceledException){throw;}
                catch(Exception){summary.skipped++;}
            }
            summary.found=unique.Count;
            summary.projects=projects.Count;
            return summary;
        }
    }
}
