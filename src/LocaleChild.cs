// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace AIWhale {
    // The only peer is the new child. No endpoint name, TCP listener or lookup
    // of existing applications. Inheritance is limited to the two child handles
    // and a zero-access lifetime reference to this one pipe.
    internal sealed class LocaleChild : IDisposable {
        const int ExtendedStartupInfo=0x80000, UnicodeEnvironment=0x400, HandleList=0x20002;
        [StructLayout(LayoutKind.Sequential)]
        struct Startup {
            internal int size;
            internal IntPtr reserved,desktop,title;
            internal int x,y,width,height,cols,rows,fill,flags;
            internal short show,reservedLength;
            internal IntPtr reservedBytes,input,output,error,attributes;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Child {
            internal IntPtr process,thread;
            internal int pid,tid;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool InitializeProcThreadAttributeList(IntPtr list,int count,int flags,ref IntPtr size);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool UpdateProcThreadAttribute(IntPtr list,int flags,IntPtr key,
            IntPtr value,IntPtr bytes,IntPtr previous,IntPtr length);
        [DllImport("kernel32.dll")]
        static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        static extern bool CreateProcessW(string file,StringBuilder command,IntPtr processSecurity,IntPtr threadSecurity,
            bool inherit,int flags,IntPtr environment,string cwd,ref Startup startup,out Child child);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool DuplicateHandle(IntPtr sourceProcess,SafePipeHandle source,IntPtr destinationProcess,
            out SafePipeHandle copy,uint access,bool inherit,uint options);
        [DllImport("kernel32.dll")]
        static extern bool PeekNamedPipe(SafePipeHandle pipe,IntPtr buf,int size,IntPtr read,out int count,IntPtr left);

        AnonymousPipeServerStream send,receive;
        internal Process Process {get;private set;}
        bool spawned;
        internal static LocaleChild TryStart(ProcessStartInfo info){
            var launch=new LocaleChild();
            try {
                launch.Create(info);
            }catch(Exception){
                if(!launch.spawned){
                    launch.Dispose();
                    return null; // Ordinary launch is safe only before CreateProcess succeeded.
                }
            }
            return launch;
        }
        void Create(ProcessStartInfo info){
            if(info.UseShellExecute || String.IsNullOrEmpty(info.FileName) || info.FileName.Contains("\""))
                throw new InvalidDataException();
            var env=new StringBuilder();
            foreach(string key in info.EnvironmentVariables.Keys.Cast<string>().OrderBy(k=>k,StringComparer.OrdinalIgnoreCase))
                env.Append(key).Append('=').Append(info.EnvironmentVariables[key]).Append('\0');
            env.Append('\0');
            var startup=new Startup{size=Marshal.SizeOf(typeof(Startup))};
            var length=IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero,1,0,ref length);
            if(length.ToInt64()<=0 || length.ToInt64()>65536)throw new IOException();
            startup.attributes=Marshal.AllocHGlobal(length);
            var handles=IntPtr.Zero;
            SafePipeHandle lifetime=null;
            var pin=new GCHandle();
            bool active=false;
            try{
                if(!InitializeProcThreadAttributeList(startup.attributes,1,0,ref length))throw new IOException();
                active=true;
                pin=GCHandle.Alloc(env.ToString(),GCHandleType.Pinned);
                handles=Marshal.AllocHGlobal(3*IntPtr.Size);
                send=new AnonymousPipeServerStream(PipeDirection.Out,HandleInheritability.Inheritable,65536);
                receive=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable,65536);
                // This desktop treats an EOF on its command input as a request
                // to close all windows. Keep the pipe object alive for the
                // lifetime of the new child, without granting a reader or
                // writer. The launcher can still close both active endpoints
                // and exit. No process is opened or changed after launch.
                var self=GetCurrentProcess();
                if(!DuplicateHandle(self,send.SafePipeHandle,self,out lifetime,0,true,0))throw new IOException();
                Marshal.WriteIntPtr(handles,send.ClientSafePipeHandle.DangerousGetHandle());
                Marshal.WriteIntPtr(handles,IntPtr.Size,receive.ClientSafePipeHandle.DangerousGetHandle());
                Marshal.WriteIntPtr(handles,2*IntPtr.Size,lifetime.DangerousGetHandle());
                if(!UpdateProcThreadAttribute(startup.attributes,0,(IntPtr)HandleList,handles,
                   (IntPtr)(3*IntPtr.Size),IntPtr.Zero,IntPtr.Zero))throw new IOException();
                var command=new StringBuilder("\""+info.FileName+"\" --lang=zh-CN --remote-debugging-pipe "+
                    "--remote-debugging-io-pipes="+send.GetClientHandleAsString()+","+receive.GetClientHandleAsString()+" "+info.Arguments);
                Child child;
                int flags=ExtendedStartupInfo|UnicodeEnvironment;
                if(info.CreateNoWindow)flags|=0x08000000;
                if(!CreateProcessW(info.FileName,command,IntPtr.Zero,IntPtr.Zero,true,flags,
                    pin.AddrOfPinnedObject(),info.WorkingDirectory,ref startup,out child))throw new IOException();
                spawned=true;
                try{
                    Process=System.Diagnostics.Process.GetProcessById(child.pid);
                    // Keep the original process object alive before releasing the creation handle.
                    if(Process.Handle==IntPtr.Zero || Process.HasExited)throw new IOException();
                }finally{CloseHandle(child.thread);CloseHandle(child.process);}
            }finally{
                if(active)DeleteProcThreadAttributeList(startup.attributes);
                Marshal.FreeHGlobal(startup.attributes);
                if(handles!=IntPtr.Zero)Marshal.FreeHGlobal(handles);
                if(pin.IsAllocated)pin.Free();
                if(lifetime!=null)lifetime.Dispose();
                if(send!=null)send.DisposeLocalCopyOfClientHandle();
                if(receive!=null)receive.DisposeLocalCopyOfClientHandle();
            }
        }
        readonly byte[] block=new byte[8192];
        int offset,count,remaining=2*1024*1024;
        internal void WriteFrame(string json){
            var bytes=IO.Utf8.GetBytes(json+"\0");
            if(bytes.Length>8192)throw new InvalidDataException();
            send.Write(bytes,0,bytes.Length);
        }
        internal string ReadFrame(Stopwatch clock,int until){
            using(var result=new MemoryStream()){
                while(clock.ElapsedMilliseconds<until){
                    if(offset>=count){
                        int n;
                        if(Process.HasExited || !PeekNamedPipe(receive.SafePipeHandle,IntPtr.Zero,0,IntPtr.Zero,out n,IntPtr.Zero))
                            throw new EndOfStreamException();
                        if(n==0){Thread.Sleep(10);continue;}
                        offset=0;
                        count=receive.Read(block,0,Math.Min(block.Length,n));
                        remaining-=count;
                        if(count<=0 || remaining<0)throw new InvalidDataException();
                    }
                    int end=Array.IndexOf<byte>(block,0,offset,count-offset);
                    int size=(end<0?count:end)-offset;
                    if(result.Length+size>256*1024)throw new InvalidDataException();
                    result.Write(block,offset,size);
                    offset+=size;
                    if(end>=0){offset++;return IO.Utf8.GetString(result.ToArray());}
                }
                throw new TimeoutException();
            }
        }
        internal void Disconnect(){
            if(send!=null)send.Dispose();
            if(receive!=null)receive.Dispose();
            send=receive=null;
        }
        public void Dispose(){
            Disconnect();
            if(Process!=null)Process.Dispose();
        }
    }
}
