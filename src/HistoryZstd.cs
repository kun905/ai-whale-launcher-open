// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 AI Whale contributors.
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace AIWhale {
    // Windows x64 only. Bound the window, check the frame end and support
    // concatenated frames. The input file is never unpacked in the source home.
    internal sealed class HistoryZstd : Stream {
        [StructLayout(LayoutKind.Sequential)]
        struct BufferInfo { public IntPtr addr; public UIntPtr size,pos; }
        const string Dll="libzstd.dll";
        const DllImportSearchPath Paths=DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32;
        const string Digest="8f07e1112ed283e5cd2798833e9a3c32d8961381bc36da04af57a1b0ca9bd40b";
        static readonly Lazy<bool> Verified=new Lazy<bool>(()=>
            IO.HashFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,Dll))==Digest);
        [DefaultDllImportSearchPaths(Paths),DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]
        static extern IntPtr ZSTD_createDStream();
        [DefaultDllImportSearchPaths(Paths),DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]
        static extern UIntPtr ZSTD_freeDStream(IntPtr handle);
        [DefaultDllImportSearchPaths(Paths),DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]
        static extern UIntPtr ZSTD_initDStream(IntPtr handle);
        [DefaultDllImportSearchPaths(Paths),DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]
        static extern UIntPtr ZSTD_DCtx_setParameter(IntPtr handle,int param,int value);
        [DefaultDllImportSearchPaths(Paths),DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]
        static extern UIntPtr ZSTD_decompressStream(IntPtr handle,ref BufferInfo output,ref BufferInfo input);
        [DefaultDllImportSearchPaths(Paths),DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]
        static extern uint ZSTD_isError(UIntPtr result);
        [DefaultDllImportSearchPaths(Paths),DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]
        static extern IntPtr ZSTD_createCStream();
        [DefaultDllImportSearchPaths(Paths),DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]
        static extern UIntPtr ZSTD_initCStream(IntPtr handle,int compressionLevel);
        [DefaultDllImportSearchPaths(Paths),DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]
        static extern UIntPtr ZSTD_compressStream2(IntPtr handle,ref BufferInfo output,ref BufferInfo input,int directive);
        [DefaultDllImportSearchPaths(Paths),DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]
        static extern UIntPtr ZSTD_freeCStream(IntPtr handle);
        internal static void Pack(Stream source,Stream destination,System.Threading.CancellationToken cancel){
            if(!Verified.Value)throw new InvalidDataException();
            var ctx=ZSTD_createCStream();
            if(ctx==IntPtr.Zero)throw new InvalidDataException();
            GCHandle pinIn=new GCHandle(),pinOut=new GCHandle();
            try{
                Check(ZSTD_initCStream(ctx,3));
                var data=new byte[131072];var result=new byte[131072];
                pinIn=GCHandle.Alloc(data,GCHandleType.Pinned);
                pinOut=GCHandle.Alloc(result,GCHandleType.Pinned);
                while(true){
                    cancel.ThrowIfCancellationRequested();
                    int read=source.Read(data,0,data.Length);
                    var input=new BufferInfo{addr=pinIn.AddrOfPinnedObject(),size=(UIntPtr)(uint)read};
                    UIntPtr pending;
                    do{
                        var output=new BufferInfo{addr=pinOut.AddrOfPinnedObject(),size=(UIntPtr)(uint)result.Length};
                        pending=ZSTD_compressStream2(ctx,ref output,ref input,read==0?2:0);
                        Check(pending);
                        destination.Write(result,0,(int)output.pos.ToUInt32());
                    }while(input.pos!=input.size || (read==0 && pending!=UIntPtr.Zero));
                    if(read==0)break;
                }
            }finally{
                if(pinIn.IsAllocated)pinIn.Free();
                if(pinOut.IsAllocated)pinOut.Free();
                ZSTD_freeCStream(ctx);
            }
        }
        readonly Stream source;
        readonly byte[] data=new byte[128*1024];
        int used,count;
        IntPtr handle;
        bool frameEnd;
        static void Check(UIntPtr code){if(ZSTD_isError(code)!=0)throw new InvalidDataException();}
        internal HistoryZstd(Stream source){
            if(!Verified.Value)throw new InvalidDataException();
            this.source=source;
            handle=ZSTD_createDStream();
            if(handle==IntPtr.Zero)throw new InvalidDataException();
            try{
                Check(ZSTD_initDStream(handle));
                Check(ZSTD_DCtx_setParameter(handle,100,27)); // ZSTD_d_windowLogMax, 128 MiB
            }catch{Dispose();throw;}
        }
        public override int Read(byte[] buffer,int offset,int length){
            if(buffer==null || offset<0 || length<0 || offset>buffer.Length-length)throw new ArgumentException();
            if(handle==IntPtr.Zero)throw new ObjectDisposedException("zstd");
            if(length==0)return 0;
            while(true){
                if(used==count){
                    count=source.Read(data,0,data.Length);used=0;
                    if(count==0 && frameEnd)return 0;
                }
                var pinIn=GCHandle.Alloc(data,GCHandleType.Pinned);
                try{
                    var pinOut=GCHandle.Alloc(buffer,GCHandleType.Pinned);
                    try{
                        var input=new BufferInfo{addr=pinIn.AddrOfPinnedObject(),pos=(UIntPtr)(uint)used,size=(UIntPtr)(uint)count};
                        var output=new BufferInfo{addr=IntPtr.Add(pinOut.AddrOfPinnedObject(),offset),size=(UIntPtr)(uint)length};
                        var code=ZSTD_decompressStream(handle,ref output,ref input);
                        Check(code);
                        frameEnd=code==UIntPtr.Zero;
                        int from=used;
                        used=(int)input.pos.ToUInt32();
                        if(output.pos!=UIntPtr.Zero)return (int)output.pos.ToUInt32();
                        if(from==used)throw new InvalidDataException("Truncated compressed history");
                    }finally{pinOut.Free();}
                }finally{pinIn.Free();}
            }
        }
        protected override void Dispose(bool disposing){
            if(handle!=IntPtr.Zero){ZSTD_freeDStream(handle);handle=IntPtr.Zero;}
            base.Dispose(disposing);
        }
        public override bool CanRead { get{return true;} }
        public override bool CanWrite { get{return false;} }
        public override bool CanSeek { get{return false;} }
        public override long Length { get{throw new NotSupportedException();} }
        public override long Position { get{throw new NotSupportedException();} set{throw new NotSupportedException();} }
        public override void Flush(){}
        public override void SetLength(long length){throw new NotSupportedException();}
        public override long Seek(long offset,SeekOrigin origin){throw new NotSupportedException();}
        public override void Write(byte[] buffer,int offset,int length){throw new NotSupportedException();}
    }
}
