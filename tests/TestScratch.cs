// SPDX-License-Identifier: AGPL-3.0-only
// Test hosts only. Never infer ownership from IO.Root, CODEX_HOME or a temp scan.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

public sealed class TestScratch : IDisposable {
    readonly List<string> roots=new List<string>();

    // Unlike Directory.CreateDirectory, fail if the generated name already exists.
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern bool CreateDirectoryW(string path,IntPtr security);

    string Create(string prefix){
        string path=Path.Combine(Path.GetFullPath(Path.GetTempPath()),prefix+Guid.NewGuid().ToString("N"));
        if(!CreateDirectoryW(path,IntPtr.Zero))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        roots.Add(path);
        return path;
    }

    public string CreateRoot(){return Create("whale-qa-");}
    public string CreateOriginal(){return Create("whale-qa-original-");}
    public string CreateUpdateRoot(){return Create("whale-update-qa-");}

    // The tray host runs inside the parent's own scratch tree. After handoff
    // the guest profile must survive until the parent finishes both restarts.
    internal void HandOff(string path){
        if(!roots.Remove(path))throw new InvalidOperationException("Unknown test root");
    }

    // Chromium and the copied runtime can exceed MAX_PATH on .NET Framework.
    static string ExtendedPath(string path){
        if(path.StartsWith(@"\\?\",StringComparison.Ordinal))return path;
        return path.StartsWith(@"\\",StringComparison.Ordinal) ? @"\\?\UNC\"+path.Substring(2) : @"\\?\"+path;
    }

    static bool RemoveEntry(string path){
        try{
            var attributes=File.GetAttributes(path);
            if((attributes & FileAttributes.Directory)==0){
                File.Delete(path);
                return true;
            }
            // Unlink junctions without descending into their targets. A locked
            // cache file must not prevent cleanup of the rest of a big profile.
            if((attributes & FileAttributes.ReparsePoint)==0){
                bool empty=true;
                foreach(var child in Directory.GetFileSystemEntries(path))
                    if(!RemoveEntry(child))empty=false;
                if(!empty)return false;
            }
            Directory.Delete(path,false);
            return true;
        }catch(FileNotFoundException){return true;}
        catch(DirectoryNotFoundException){return true;}
        catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
    }

    public void Dispose(){
        // Browser subprocesses can keep handles briefly after their host exits.
        // Retry the unfinished trees together so the time budget is per run.
        for(int attempt=0;roots.Count!=0 && attempt<6;attempt++){
            if(attempt>0)Thread.Sleep(50 << (attempt-1));
            for(int i=roots.Count-1;i>=0;i--){
                string path=roots[i];
                if(RemoveEntry(ExtendedPath(path)))roots.RemoveAt(i);
                else if(attempt==5)Console.Error.WriteLine("Test cleanup incomplete: "+path);
            }
        }
    }
}
