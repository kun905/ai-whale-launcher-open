// SPDX-License-Identifier: AGPL-3.0-only
// AI Whale contributors, 2026-12-19.
// Fixed project queries here, message index operations in TimelineStore.
// Never run Codex against the original home.
// SQLite is the Windows system library. No extension loading or user SQL.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace AIWhale {
    internal sealed partial class ProjectReader : IDisposable {
        const string Library="winsqlite3.dll";
        const int ReadOnly=1,ReadWrite=2,UriFlag=64,PrivateCache=0x40000,Row=100,Done=101;
        const int MaxField=8*1024*1024;
        [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_open_v2(byte[] file,out IntPtr db,int flags,IntPtr vfs);
        [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_close(IntPtr db);
        [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_prepare_v2(IntPtr db,byte[] sql,int len,out IntPtr stmt,IntPtr tail);
        [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_column_bytes(IntPtr stmt,int n);
        [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern IntPtr sqlite3_column_text(IntPtr stmt,int n);
        [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_limit(IntPtr db,int category,int value);
        [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_bind_text(IntPtr stmt,int column,byte[] value,int length,IntPtr copy);
        [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_changes(IntPtr db);

        IntPtr db;
        readonly List<FileStream> files=new List<FileStream>();
        readonly CancellationToken token;
        string scratch;
        // A WAL can contain the complete project list even after the CLI
        // exits. Read both locked files in a disposable directory in this
        // Windows profile. Do not create -wal, -shm or other source files.
        string Snapshot(FileStream main,FileStream wal){
            scratch=IO.Data(Path.Combine("LocalHistory","scan-"+Guid.NewGuid().ToString("N")));
            Provider.CheckDirectory(scratch);
            Directory.CreateDirectory(scratch);
            string file=Path.Combine(scratch,"state.sqlite");
            Copy(main,file);
            Copy(wal,file+"-wal");
            return file;
        }
        void Copy(FileStream input,string path){
            using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.SequentialScan)){
                byte[] buffer=new byte[65536];int n;
                while((n=input.Read(buffer,0,buffer.Length))!=0){
                    token.ThrowIfCancellationRequested();
                    stream.Write(buffer,0,n);
                }
            }
        }
        FileStream Hold(string path,string original,bool large=false){
            var file=HistoryFile.Open(path,false,original);
            files.Add(file);
            if(!large && file.Length>256L*1024*1024)throw new InvalidDataException();
            return file;
        }
        internal ProjectReader(string root,string original,bool desktop,CancellationToken cancel,bool preview=false)
            :this(Path.Combine(root,desktop?ProjectSidebar.Database:"state_5.sqlite"),original,cancel,false,preview){}
        ProjectReader(string path,string original,CancellationToken cancel,bool identityScan,bool diagnostic=false){
            token=cancel;
            try{
                var main=Hold(path,original,identityScan);
                string journal=path+"-journal";
                HistoryFile.ValidatePath(journal,original);
                if(File.Exists(journal) && new FileInfo(journal).Length!=0)throw new IOException();
                HistoryFile.ValidatePath(path+"-wal",original);
                var wal=File.Exists(path+"-wal")?Hold(path+"-wal",original):null;
                bool live=wal!=null && wal.Length>32;
                // Diagnostics never stage the full message database. Only a
                // quiescent store can be read with immutable=1 and no sidecars.
                if(diagnostic && wal!=null && wal.Length!=0)throw new IOException();
                if(live && main.Length>2L*1024*1024*1024)throw new InvalidDataException();
                // Immutable standalone reads avoid even a shared-memory write.
                string file=live?Snapshot(main,wal):path;
                var name=new Uri(Path.GetFullPath(file)).AbsoluteUri+"?mode=ro"+(live?"":"&immutable=1");
                if(sqlite3_open_v2(IO.Utf8.GetBytes(name+"\0"),out db,ReadOnly|UriFlag|PrivateCache,IntPtr.Zero)!=0)
                    throw new IOException();
                sqlite3_limit(db,0,MaxField+1024); // SQLITE_LIMIT_LENGTH
                Read("PRAGMA trusted_schema=OFF",0,0,(r)=>{});
                Read("PRAGMA query_only=ON",0,0,(r)=>{});
                Read("PRAGMA temp_store=MEMORY",0,0,(r)=>{});
            }catch{Dispose();throw;}
        }
        // An existing (or deliberately deleted) native conversation may no
        // longer have a conventional rollout filename. Protect identities in
        // all the known native indexes, including the separate local catalog.
        internal static void ExistingIdentities(string home,HashSet<string> ids,CancellationToken token){
            if(home!=HistorySources.SharedHome())throw new InvalidDataException();
            var files=new List<string>{Path.Combine(home,"state_5.sqlite"),Path.Combine(home,HistoryDatabase)};
            string sqlite=Path.Combine(home,"sqlite");
            HistorySources.CheckDirectory(home,sqlite);
            if(Directory.Exists(sqlite))
                foreach(var path in Directory.EnumerateFiles(sqlite)){
                    string ext=Path.GetExtension(path).ToLowerInvariant();
                    if(ext==".db" || ext==".sqlite" || ext==".sqlite3")files.Add(path);
                }
            foreach(string path in files){
                token.ThrowIfCancellationRequested();
                HistoryFile.ValidatePath(path,home);
                if(!File.Exists(path))continue;
                using(var db=new ProjectReader(path,home,token,true)){
                    var tables=new List<string>();
                    db.Read("SELECT name FROM sqlite_master WHERE type='table' AND name IN "+
                        "('threads','local_thread_catalog','thread_turns','thread_items','thread_history_projection_state')",
                        1,5,r=>tables.Add(r[0]));
                    foreach(string table in tables){
                        string field=table=="threads"?"id":"thread_id";
                        db.Read("SELECT DISTINCT "+field+" FROM "+table,1,500000,r=>{
                            if(!String.IsNullOrEmpty(r[0]))ids.Add(r[0]);
                        });
                    }
                }
            }
            string tombstones=Path.Combine(home,"tmp","provider-sync-tombstones.json");
            HistoryFile.ValidatePath(tombstones,home);
            if(File.Exists(tombstones))using(var input=HistoryFile.Open(tombstones,false,home)){
                var records=Newtonsoft.Json.JsonConvert.DeserializeObject<string[]>(IO.Utf8.GetString(Net.Read(input,1024*1024)));
                if(records==null)throw new InvalidDataException();
                ids.UnionWith(records);
            }
        }
        void Read(string query,int count,int limit,Action<string[]> add,params string[] args){
            token.ThrowIfCancellationRequested();
            IntPtr stmt;
            if(sqlite3_prepare_v2(db,IO.Utf8.GetBytes(query+"\0"),-1,out stmt,IntPtr.Zero)!=0)
                throw new InvalidDataException();
            try{
                for(int i=0;i<args.Length;i++){
                    byte[] text=IO.Utf8.GetBytes(args[i]);
                    if(text.Length>MaxField || sqlite3_bind_text(stmt,i+1,text,text.Length,new IntPtr(-1))!=0)
                        throw new InvalidDataException();
                }
                int status;
                while((status=sqlite3_step(stmt))==Row){
                    token.ThrowIfCancellationRequested();
                    if(--limit<0)throw new InvalidDataException();
                    var fields=new string[count];
                    for(int i=0;i<count;i++){
                        var text=sqlite3_column_text(stmt,i);
                        if(text==IntPtr.Zero)continue;
                        int length=sqlite3_column_bytes(stmt,i);
                        if(length<0 || length>(count==2 && i==1?MaxField:16384))throw new InvalidDataException();
                        var buffer=new byte[length];
                        Marshal.Copy(text,buffer,0,length);
                        fields[i]=IO.Utf8.GetString(buffer);
                    }
                    add(fields);
                }
                if(status!=Done)throw new InvalidDataException();
            }finally{sqlite3_finalize(stmt);}
        }
        internal bool HasTable(string table){
            bool found=false;
            Read("SELECT name FROM sqlite_master WHERE type='table' AND name IN ('projects','project_roots','threads','settings','thread_spawn_edges')",
                1,5,r=>{if(r[0]==table)found=true;});
            return found;
        }
        internal void CheckDesktopFormat(){
            // The desktop ignores v0 SQLite files. A newer format might
            // store its active list elsewhere. Never report false success.
            bool supported=false;
            Read("PRAGMA user_version",1,1,r=>supported=r[0]=="1");
            if(!supported || !HasTable("settings"))throw new InvalidDataException();
            var names=new List<string>();
            Read("PRAGMA table_info(settings)",6,3,r=>{
                if(!String.Equals(r[2],"TEXT",StringComparison.OrdinalIgnoreCase) || r[3]!="1")throw new InvalidDataException();
                names.Add(r[1]+"-"+r[5]);
            });
            if(String.Join("/",names)!="scope-1/key-2/value-0")throw new InvalidDataException();
        }
        internal void Projects(Action<string[]> collect){
            Read("SELECT p.id,p.name,r.path FROM projects p JOIN project_roots r ON p.id=r.project_id "+
                "ORDER BY p.position,p.id,r.position",3,16384,collect);
        }
        internal void Memberships(Action<string[]> collect){
            Read("SELECT id,project_id FROM threads WHERE project_id IS NOT NULL AND project_id<>''",
                2,200000,collect);
        }
        internal void PreviewThreads(Action<string[]> thread,Action<string[]> edge){
            if(HasTable("threads"))
                Read("SELECT id,cwd,archived FROM threads",3,50000,thread);
            if(HasTable("thread_spawn_edges"))
                Read("SELECT child_thread_id,parent_thread_id FROM thread_spawn_edges",2,50000,edge);
        }
        internal void Sidebar(Action<string[]> collect){
            Read("SELECT key,value FROM settings WHERE scope='global' AND key IN ("+
                "'local-projects','project-order','thread-project-assignments','thread-project-membership-host-ids',"+
                "'projectless-thread-ids','electron-saved-workspace-roots','electron-workspace-root-labels',"+
                "'thread-workspace-root-hints','app-server-project-id-by-legacy-project-id-by-host')",2,9,collect);
        }
        // Separate write path. No generic SQL, arbitrary database path,
        // CREATE flag, original profile or account-scoped writes.
        ProjectReader(CancellationToken cancel){token=cancel;}
        internal static void Commit(string home,Action<Dictionary<string,string>> check,
            Dictionary<string,string> changes,CancellationToken cancel){
            ProjectSidebar.CheckTarget(home);
            string file=Path.Combine(home,ProjectSidebar.Database);
            foreach(string ext in new[]{"","-shm","-wal","-journal"}){
                var item=file+ext;
                HistoryFile.ValidatePath(item);
                if(File.Exists(item))using(HistoryFile.Open(item)){}
            }
            using(var db=new ProjectReader(cancel)){
                if(sqlite3_open_v2(IO.Utf8.GetBytes(file+"\0"),out db.db,ReadWrite|PrivateCache,IntPtr.Zero)!=0)
                    throw new IOException();
                sqlite3_limit(db.db,0,MaxField+1024);
                db.Read("PRAGMA trusted_schema=OFF",0,0,null);
                db.Read("BEGIN IMMEDIATE",0,0,null);
                // A failed transaction is rolled back when the handle closes.
                db.CheckDesktopFormat();
                db.Read("SELECT 1 FROM sqlite_master WHERE type='trigger' AND lower(tbl_name)='settings' LIMIT 1",1,0,null);
                var current=new Dictionary<string,string>();
                db.Sidebar(r=>current.Add(r[0],r[1]));
                check(current);
                foreach(var pair in changes){
                    if(!ProjectSidebar.Allowed(pair.Key))throw new InvalidDataException();
                    if(current.ContainsKey(pair.Key))
                        db.Read("UPDATE settings SET value=? WHERE scope='global' AND key=?",0,0,null,pair.Value,pair.Key);
                    else db.Read("INSERT INTO settings (scope,value,key) VALUES ('global',?,?)",0,0,null,pair.Value,pair.Key);
                    if(sqlite3_changes(db.db)!=1)throw new IOException();
                }
                var after=new Dictionary<string,string>();
                db.Sidebar(r=>after.Add(r[0],r[1]));
                foreach(var change in changes)if(after[change.Key]!=change.Value)throw new IOException();
                db.Read("COMMIT",0,0,null);
            }
        }
        public void Dispose(){
            if(db!=IntPtr.Zero){sqlite3_close(db);db=IntPtr.Zero;}
            foreach(var file in files)file.Dispose();
            files.Clear();
            if(scratch==null)return;
            // Only these random, private, per-attempt snapshot files belong
            // to us. Do not recursively remove unexpected contents.
            foreach(var ext in new[]{"","-wal","-shm","-journal"}){
                string file=Path.Combine(scratch,"state.sqlite"+ext);
                if(File.Exists(file))File.Delete(file);
            }
            if(Directory.Exists(scratch))Directory.Delete(scratch);
            scratch=null;
        }
    }
}
