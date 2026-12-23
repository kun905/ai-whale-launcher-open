// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace AIWhale {
    // Ephemeral metadata only. Never persist paths, read auth files or open
    // SQLite through its engine while taking the preflight snapshot.
    internal sealed class SwitchPreflight {
        const long MiB=1024L*1024;
        readonly string home,target;
        readonly bool importing;
        readonly string[] profiles;
        readonly Func<string,long> free;
        readonly Snapshot inputs=new Snapshot(),sources=new Snapshot();
        long localBytes,launcherBytes,importBytes,stageBytes;
        string homeVolume,launcherVolume;
        internal string Description {get;private set;}

        SwitchPreflight(string home,string target,bool importing,IEnumerable<string> profileIds,Func<string,long> available){
            this.home=home;
            this.target=target;
            this.importing=importing;
            profiles=profileIds==null?null:profileIds.ToArray();
            free=available??FreeBytes;
        }

        internal static SwitchPreflight Inspect(string home,string target,bool importing,CancellationToken stop,
            IEnumerable<string> profileIds=null,Func<string,long> available=null){
            var plan=new SwitchPreflight(home,target,importing,profileIds,available);
            CheckErrors(()=>plan.Scan(home,target,stop,true));
            return plan;
        }

        internal void Recheck(string home,string target,CancellationToken stop){
            CheckErrors(()=>Scan(home,target,stop,false));
        }

        // The native target can legitimately change during the switch. The
        // previous launcher's source files must not change before import.
        internal void RecheckImportSources(CancellationToken stop){
            if(!importing)return;
            CheckErrors(()=>{
                stop.ThrowIfCancellationRequested();
                CheckLocation(home,target,false);
                var current=new Snapshot();
                current.Legacy(profiles,inputs.nativeIds,stop,false);
                sources.Compare(current);
                CheckSpace(homeVolume,launcherVolume,importBytes,stageBytes,free);
            });
        }

        static void CheckErrors(Action work){
            try{work();}
            catch(OperationCanceledException){throw;}
            catch(Notice){throw;}
            catch(UnauthorizedAccessException){throw Permissions();}
            catch(IOException e){
                int error=e.HResult&65535;
                if(error==32 || error==33)throw Locked();
                throw Unknown();
            }
            catch(Exception){throw Unknown();}
        }

        static Notice Changed(){return new Notice("预检后目录、通道或文件已变化，请重新操作。");}
        static Notice Locked(){return new Notice("本机文件正被占用，请保存工作并退出 Codex 和其他切换工具后重试。");}
        static Notice Permissions(){return new Notice("文件只读或无访问权限，请检查本机 Codex 和启动器目录。");}
        static Notice Unknown(){return new Notice("无法核定本机文件、备份或临时空间，已停止操作。请检查磁盘及目录权限。");}

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool GetVolumeNameForVolumeMountPoint(string root,StringBuilder name,int size);

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool GetDiskFreeSpaceEx(string root,out ulong available,out ulong total,out ulong unused);

        static long FreeBytes(string volume){
            ulong available,total,unused;
            if(!GetDiskFreeSpaceEx(volume,out available,out total,out unused))throw Unknown();
            return checked((long)available);
        }

        static string Volume(string path){
            // Junctions and volume mounts below a drive root are rejected by
            // CheckDirectory. Group drive aliases by their actual volume GUID.
            var name=new StringBuilder(64);
            var root=Path.GetPathRoot(path);
            if(!GetVolumeNameForVolumeMountPoint(root,name,name.Capacity) || name.Length==0)throw Unknown();
            return name.ToString();
        }

        void CheckLocation(string folder,string route,bool first){
            if((route!="openai" && route!=Provider.SharedId) || route!=target ||
                !String.Equals(home,folder,StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(home,HistorySources.SharedHome(),StringComparison.OrdinalIgnoreCase))throw Changed();
            HistorySources.CheckDirectory(IO.Root,IO.Root);
            if(!Directory.Exists(IO.Root))throw Unknown();
            string a=Volume(home),b=Volume(IO.Root);
            if(first){homeVolume=a;launcherVolume=b;}
            else if(homeVolume!=a || launcherVolume!=b)throw Changed();
        }

        static string Amount(long bytes){return Math.Ceiling(bytes/(double)MiB).ToString("0")+" MB";}

        internal static void CheckSpace(string homeVolume,string launcherVolume,long local,long app,Func<string,long> available){
            bool shared=String.Equals(homeVolume,launcherVolume,StringComparison.OrdinalIgnoreCase);
            long a=available(homeVolume),b=shared?a:available(launcherVolume);
            if(a<0 || b<0)throw Unknown();
            long missing=shared?Math.Max(0,checked(local+app)-a):Math.Max(0,local-a);
            if(missing!=0)throw new Notice("Codex 所在磁盘空间不足，还需至少 "+Amount(missing)+"。请腾出空间后重试。");
            if(!shared && b<app)throw new Notice("启动器数据所在磁盘空间不足，还需至少 "+Amount(app-b)+"。请腾出空间后重试。");
        }

        void Scan(string folder,string route,CancellationToken stop,bool first){
            stop.ThrowIfCancellationRequested();
            CheckLocation(folder,route,first);
            var current=first?inputs:new Snapshot();
            current.Native(home,importing,stop,first);
            if(!first)inputs.Compare(current);
            if(importing){
                var legacy=first?sources:new Snapshot();
                legacy.Legacy(profiles,inputs.nativeIds,stop,first);
                if(!first)sources.Compare(legacy);
            }
            if(first){
                checked{
                    // The SQLite online backup persists once. Only one file
                    // is replaced at a time. Keep room for WAL or rollback,
                    // global-state preimages, metadata backup and two copies
                    // of the atomically replaced compensation journal.
                    long db=inputs.database;
                    long indexChanges=inputs.count*32*1024;
                    long backup=db+inputs.global+inputs.headers;
                    long journal=inputs.headers+indexChanges+inputs.global;
                    long scratch=Math.Max(inputs.largest,Math.Max(inputs.config+8192,db+inputs.global));
                    localBytes=8*MiB+backup+Math.Max(2*journal,inputs.previousJournal)+scratch;
                    // DPAPI original + serialized JSON quoted snapshot,
                    // including its successor temporary file, and helpers.
                    launcherBytes=8*MiB+13*inputs.config+2*inputs.previousState;
                    if(importing){
                        importBytes=4*MiB;
                        long largest=0;
                        foreach(long bytes in sources.candidates.Values){
                            importBytes+=bytes+32768;
                            largest=Math.Max(largest,bytes);
                        }
                        stageBytes=largest+Math.Min(64*MiB,MiB+inputs.previousLedger+
                            4096*(inputs.count+sources.count));
                        localBytes+=importBytes;
                        launcherBytes+=stageBytes;
                    }
                    Description="备份和临时文件预计需 "+Amount(localBytes+launcherBytes);
                }
            }
            stop.ThrowIfCancellationRequested();
            CheckSpace(homeVolume,launcherVolume,localBytes,launcherBytes,free);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Identity {
            public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WrittenLow,WrittenHigh;
            public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Basic {
            public long Created,Accessed,Written,Changed;
            public uint Attributes;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFile(string path,uint access,FileShare share,IntPtr security,
            FileMode mode,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle,out Identity info);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out Basic info,int size);

        struct Stamp {
            public uint volume;
            public ulong id;
            public long created,modified,changed,length;
        }
        sealed class Snapshot {
            readonly Dictionary<string,Stamp> files=new Dictionary<string,Stamp>(StringComparer.OrdinalIgnoreCase);
            internal readonly HashSet<string> nativeIds=new HashSet<string>();
            internal readonly Dictionary<string,long> candidates=new Dictionary<string,long>();
            internal long database,global,config,headers,largest,count,previousState,previousLedger,previousJournal;
            readonly byte[] buffer=new byte[65536];

            internal void Compare(Snapshot next){
                if(files.Count!=next.files.Count)throw Changed();
                foreach(var item in files){
                    Stamp actual;
                    if(!next.files.TryGetValue(item.Key,out actual) || !item.Value.Equals(actual))throw Changed();
                }
            }

            // OPEN_EXISTING with no write rights. OPEN_REPARSE_POINT also
            // checks the final component if it changed after enumeration.
            // Exclusive reads probe sharing violations but do not hold locks
            // across the subsequent native backup or atomic replacement.
            long Probe(string path,bool directory,bool exclusive,Action<FileStream> inspect=null){
                const uint read=0x80000000,attributes=0x80,openLink=0x00200000,backupSemantics=0x02000000;
                using(var handle=CreateFile(path,directory?attributes:read,
                    directory?FileShare.ReadWrite|FileShare.Delete:exclusive?FileShare.None:FileShare.Read,
                    IntPtr.Zero,FileMode.Open,openLink|(directory?backupSemantics:0),IntPtr.Zero)){
                    if(handle.IsInvalid){
                        int error=Marshal.GetLastWin32Error();
                        if(error==2 || error==3)return -1;
                        if(error==32 || error==33)throw Locked();
                        if(error==5)throw Permissions();
                        throw Unknown();
                    }
                    Identity info;
                    Basic times;
                    if(!GetFileInformationByHandle(handle,out info) ||
                        !GetFileInformationByHandleEx(handle,0,out times,Marshal.SizeOf(typeof(Basic))))throw Unknown();
                    var flags=(FileAttributes)info.Attributes;
                    if((flags&FileAttributes.ReparsePoint)!=0 || ((flags&FileAttributes.Directory)!=0)!=directory ||
                        (!directory && info.Links!=1))throw new Notice("发现链接或异常文件，请核对本机目录后重试。");
                    if(exclusive && (flags&FileAttributes.ReadOnly)!=0)throw Permissions();
                    // A directory index can grow as the launcher installs
                    // its own helpers. Compare its identity, not its size.
                    long length=directory?0:((long)info.SizeHigh<<32)|info.SizeLow;
                    files.Add(path,new Stamp{volume=info.Volume,id=((ulong)info.IndexHigh<<32)|info.IndexLow,
                        created=times.Created,modified=directory?0:times.Written,changed=directory?0:times.Changed,length=length});
                    if(inspect!=null)using(var file=new FileStream(handle,FileAccess.Read))inspect(file);
                    return length;
                }
            }
            bool Folder(string path){return Probe(path,true,false)>=0;}
            long FileSize(string path,bool exclusive=true){return Math.Max(0,Probe(path,false,exclusive));}

            internal void Native(string root,bool importing,CancellationToken stop,bool sizeHeaders){
                if(!Folder(root) || !Folder(IO.Root))throw Changed();
                config=FileSize(Path.Combine(root,"config.toml"));
                global=checked(FileSize(Path.Combine(root,".codex-global-state.json"))+
                    FileSize(Path.Combine(root,".codex-global-state.json.bak")));
                previousState=FileSize(IO.Data("channel-"+HistorySources.Key(root.TrimEnd('\\'))+".dpapi"));
                if(importing){
                    FileSize(Path.Combine(root,"session_index.jsonl"));
                    var ledger=IO.Data("LocalHistory");
                    if(Folder(ledger)){
                        FileSize(Path.Combine(ledger,"sync.lock"));
                        previousLedger=FileSize(Path.Combine(ledger,"import-Native."+HistorySources.Key(root)+".dpapi"));
                    }
                }
                var temp=Path.Combine(root,"tmp");
                if(Folder(temp)){
                    FileSize(Path.Combine(temp,"provider-sync.lifecycle.lock"));
                    FileSize(Path.Combine(temp,"provider-sync-tombstones.json"),false);
                    var lockDir=Path.Combine(temp,"provider-sync.lock");
                    if(Folder(lockDir))FileSize(Path.Combine(lockDir,"owner.json"),false);
                }
                var backups=Path.Combine(root,"backups_state");
                var sync=Path.Combine(backups,"provider-sync");
                if(Folder(backups) && Folder(sync)){
                    foreach(string path in Directory.EnumerateDirectories(sync)){
                        stop.ThrowIfCancellationRequested();
                        if(!Folder(path))throw Changed();
                        var journal=Probe(Path.Combine(path,"recovery-journal.json"),false,false);
                        if(journal<0)continue;
                        previousJournal=Math.Max(previousJournal,journal);
                        FileSize(Path.Combine(path,"metadata.json"),false);
                    }
                }
                Database(Path.Combine(root,"state_5.sqlite"));
                string sqlite=Path.Combine(root,"sqlite");
                if(Folder(sqlite)){
                    foreach(string path in Directory.EnumerateFiles(sqlite)){
                        stop.ThrowIfCancellationRequested();
                        var ext=Path.GetExtension(path).ToLowerInvariant();
                        if(ext==".db" || ext==".sqlite" || ext==".sqlite3")Database(path);
                    }
                }
                foreach(var section in new[]{"sessions","archived_sessions"})
                    Rollouts(Path.Combine(root,section),null,stop,sizeHeaders,0);
            }

            void Database(string path){
                checked{
                    database+=FileSize(path)+FileSize(path+"-wal")+FileSize(path+"-journal");
                    FileSize(path+"-shm");
                }
            }

            internal void Legacy(string[] profiles,HashSet<string> existing,CancellationToken stop,bool measure){
                if(!Folder(IO.Root))throw Changed();
                var ids=profiles??Preferences.Load().profiles.Select(x=>x.id).ToArray();
                var roots=new List<string>{IO.Data("Official"),IO.Data("Relay")};
                if(ids.Length>0 && Folder(IO.Data("Profiles")))roots.AddRange(ids.Select(Preferences.ProfileHome));
                foreach(string root in roots){
                    stop.ThrowIfCancellationRequested();
                    if(!Folder(root))continue;
                    FileSize(Path.Combine(root,"session_index.jsonl"),false);
                    foreach(var section in new[]{"sessions","archived_sessions"})
                        Rollouts(Path.Combine(root,section),existing,stop,measure,0);
                }
            }

            void Rollouts(string folder,HashSet<string> existing,CancellationToken stop,bool sizeHeaders,int depth){
                if(depth>=96)throw Unknown();
                if(!Folder(folder))return;
                foreach(string path in Directory.EnumerateFileSystemEntries(folder)){
                    stop.ThrowIfCancellationRequested();
                    var attr=File.GetAttributes(path);
                    if((attr&FileAttributes.ReparsePoint)!=0)throw Unknown();
                    if((attr&FileAttributes.Directory)!=0){
                        Rollouts(path,existing,stop,sizeHeaders,depth+1);
                        continue;
                    }
                    string name=Path.GetFileName(path);
                    if(!name.StartsWith("rollout-",StringComparison.Ordinal))continue;
                    bool compressed=name.EndsWith(".jsonl.zst",StringComparison.Ordinal);
                    if(!compressed && !name.EndsWith(".jsonl",StringComparison.Ordinal))continue;
                    string id=HistorySync.FilePattern.Match(name).Groups["id"].Value;
                    count++;
                    if(existing!=null){
                        bool take=sizeHeaders && id!="" && !existing.Contains(id);
                        long expanded=0;
                        Action<FileStream> measure=null;
                        if(take && compressed)measure=file=>expanded=Expanded(file,stop);
                        long size=Probe(path,false,false,measure);
                        if(size<0)throw Changed();
                        if(!take)continue;
                        if(!compressed)expanded=size;
                        long previous;
                        candidates.TryGetValue(id,out previous);
                        candidates[id]=Math.Max(previous,checked(expanded+expanded/2+4096));
                    }else{
                        if(id!="")nativeIds.Add(id);
                        // Size the common first header once. The native scan
                        // measures all actual metadata before backup, including
                        // multiple headers in one rollout. A recheck only needs
                        // the file identity, change stamp, size and lock probe.
                        Action<FileStream> measure=null;
                        if(sizeHeaders && !compressed)
                            measure=file=>headers=checked(headers+2*Header(file,stop)+4*path.Length+1024);
                        long size=Probe(path,false,!compressed,measure);
                        if(size<0)throw Changed();
                        if(!compressed)largest=Math.Max(largest,size);
                    }
                }
            }

            long Header(Stream file,CancellationToken stop){
                long bytes=0;
                int read;
                while((read=file.Read(buffer,0,bytes==0?4096:buffer.Length))!=0){
                    stop.ThrowIfCancellationRequested();
                    int lf=Array.IndexOf(buffer,(byte)10,0,read);
                    if(lf>=0)return bytes+lf+1;
                    bytes+=read;
                }
                return bytes;
            }

            long Expanded(Stream file,CancellationToken stop){
                long bytes=0;
                using(var stream=new HistoryZstd(file)){
                    int read;
                    while((read=stream.Read(buffer,0,buffer.Length))!=0){
                        stop.ThrowIfCancellationRequested();
                        bytes+=read;
                        if(bytes>8L*1024*MiB)throw Unknown();
                    }
                }
                return bytes;
            }
        }
    }
}
