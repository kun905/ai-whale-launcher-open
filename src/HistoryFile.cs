// SPDX-License-Identifier: AGPL-3.0-only
// Port of the rollout scan and session_meta rewrite in
// BigPizzaV3/CodexPlusPlus crates/codex-plus-data/src/provider_sync.rs
// at 52538d963f30740ac0fb37fa6a0eccdf5168d210.
// Copyright (c) 2026 BigPizzaV3 and CodexPlusPlus contributors.
// AI Whale, 2026-12-19: validate multiple per-profile copies as streams,
// change only native provider fields in the destination, preserve record bytes.
using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Newtonsoft.Json;
using Microsoft.Win32.SafeHandles;

namespace AIWhale {
    internal sealed class HistoryFile {
        internal string Key,Home,PathName,Id,ReadOnlyRoot;
        internal long Length,Modified;
        internal bool Archived,Compressed;
        internal bool Target;
        internal string Name {get; private set;}
        internal long NameStamp {get; private set;}
        internal void SetName(string name,long at){
            if(at>NameStamp){NameStamp=at;Name=name;}
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FileIdentity {
            public uint Attr,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WrittenLow,WrittenHigh;
            public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileIdentity info);

        internal static void ValidatePath(string file,string readOnlyRoot=null){
            HistorySources.CheckDirectory(readOnlyRoot,Path.GetDirectoryName(file));
            try{
                var attr=File.GetAttributes(file);
                if((attr&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)throw new InvalidDataException();
            }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        }
        internal static FileStream Open(string file,bool allowReplace=false,string readOnlyRoot=null){
            if(allowReplace && readOnlyRoot!=null)throw new InvalidDataException();
            ValidatePath(file,readOnlyRoot);
            var stream=new FileStream(file,FileMode.Open,FileAccess.Read,allowReplace?FileShare.Read|FileShare.Delete:FileShare.Read,65536,FileOptions.SequentialScan);
            try{
                FileIdentity info;
                if(!GetFileInformationByHandle(stream.SafeFileHandle,out info) || info.Links!=1)throw new InvalidDataException();
                return stream;
            }catch{stream.Dispose();throw;}
        }
        internal void CheckUnchanged(){
            ValidatePath(PathName,ReadOnlyRoot);
            var info=new FileInfo(PathName);
            if(!info.Exists || info.Length!=Length || info.LastWriteTimeUtc.Ticks!=Modified)throw new IOException();
        }
        internal void Refresh(){
            ValidatePath(PathName,ReadOnlyRoot);
            var info=new FileInfo(PathName);
            Length=info.Length;
            Modified=info.LastWriteTimeUtc.Ticks;
        }
        // Keep line endings byte for byte. A final partial write is not a complete record.
        static IEnumerable<byte[]> Lines(Stream input,CancellationToken cancel){
            var bytes=new byte[65536];
            long total=0;
            using(var part=new MemoryStream()){
                int read;
                while((read=input.Read(bytes,0,bytes.Length))!=0){
                    cancel.ThrowIfCancellationRequested();
                    if((total+=read)>8L*1024*1024*1024)throw new InvalidDataException();
                    int start=0;
                    while(start<read){
                        int lf=Array.IndexOf(bytes,(byte)10,start,read-start);
                        int end=lf<0?read:lf+1;
                        if(part.Length+end-start>64*1024*1024)throw new InvalidDataException();
                        part.Write(bytes,start,end-start);start=end;
                        if(lf<0)break;
                        yield return part.ToArray();
                        part.SetLength(0);
                    }
                }
                if(total==0 || part.Length!=0)throw new InvalidDataException();
            }
        }
        internal IEnumerable<byte[]> Read(string provider,CancellationToken cancel){
            CheckUnchanged();
            using(var file=Open(PathName,false,ReadOnlyRoot))
            using(var decoder=Compressed?new HistoryZstd(file):null){
                bool first=true;
                foreach(var line in Lines((Stream)decoder??file,cancel)){
                    yield return Map(line,first,Id,provider,Target,ReadOnlyRoot!=null);
                    first=false;
                }
                if(first)throw new InvalidDataException();
            }
            CheckUnchanged();
        }

        // Never perform string substitution on message content, instructions,
        // user/creator IDs, tools or workspaces. Source JSON formatting matters:
        // Codex stores byte offsets into the local file for paginated threads.
        internal static byte[] Map(byte[] bytes,bool first,string id,string provider,bool target,bool original=false){
            if(original && target)throw new InvalidDataException();
            var text=IO.Utf8.GetString(bytes);
            string kind=null,subtype=null,metaId=null,settingsId=null;
            int metaAt=-1,settingsAt=-1,endPayload=-1;
            string old=null,restored=null;
            bool depends=false,closed=false;
            var seen=new HashSet<string>();
            using(var reader=new JsonTextReader(new StringReader(text))){
                reader.DateParseHandling=DateParseHandling.None;
                reader.MaxDepth=128;
                if(!reader.Read() || reader.TokenType!=JsonToken.StartObject)throw new InvalidDataException();
                while(reader.Read()){
                    if(reader.Depth==0 && reader.TokenType==JsonToken.EndObject)closed=true;
                    if(reader.Depth==1 && reader.TokenType==JsonToken.EndObject && reader.Path=="payload")endPayload=reader.LinePosition;
                    if(reader.TokenType==JsonToken.Comment || reader.TokenType==JsonToken.Undefined ||
                       reader.TokenType==JsonToken.StartConstructor)throw new InvalidDataException();
                    if(reader.TokenType!=JsonToken.PropertyName || reader.Depth>3)continue;
                    string name=(string)reader.Value;
                    if(name!="type" && name!="id" && name!="thread_id" && name!="model_provider" &&
                       name!="model_provider_id" && name!="history_base" && name!="thread_settings" && name!="payload")continue;
                    string field=reader.Path;
                    if(field!="type" && field!="payload" && field!="payload.type" && field!="payload.id" &&
                       field!="payload.thread_id" && field!="payload.thread_settings" && field!="payload.model_provider" &&
                       field!="payload.thread_settings.model_provider_id" && field!="payload.history_base")continue;
                    if(!seen.Add(field) || !reader.Read())throw new InvalidDataException();
                    string value=reader.TokenType==JsonToken.String?(string)reader.Value:null;
                    switch(field){
                        case "type":kind=value;break;
                        case "payload.type":subtype=value;break;
                        case "payload.id":metaId=value;break;
                        case "payload.thread_id":settingsId=value;break;
                        case "payload.history_base":depends=reader.TokenType!=JsonToken.Null;break;
                        case "payload.model_provider":old=value;metaAt=reader.LinePosition;break;
                        case "payload.thread_settings.model_provider_id":restored=value;settingsAt=reader.LinePosition;break;
                    }
                }
            }
            if(!closed || String.IsNullOrEmpty(kind) || first && kind!="session_meta")throw new InvalidDataException();
            if(kind=="session_meta"){
                // Reverts and inherited prefixes can refer to a different physical
                // rollout. Leave those graphs intact rather than flattening them.
                if(depends || !String.Equals(metaId,id,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
                if(metaAt<0){
                    // Some older local rollouts omitted the default provider.
                    // Add it only in our copy, never in the original file.
                    if(original && endPayload>0 && endPayload<=text.Length && text[endPayload-1]=='}' &&
                        (provider=="openai" || provider==Provider.Id))
                        return IO.Utf8.GetBytes(text.Insert(endPayload-1,",\"model_provider\":\""+provider+"\""));
                    if(provider=="openai")return bytes;
                    throw new InvalidDataException();
                }
                return Rewrite(bytes,text,metaAt,old,provider,target,original);
            }
            if(kind=="event_msg" && subtype=="thread_settings_applied"){
                if(settingsId!=null && !String.Equals(settingsId,id,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
                if(settingsAt<0)throw new InvalidDataException();
                return Rewrite(bytes,text,settingsAt,restored,provider,target,original);
            }
            return bytes;
        }
        static byte[] Rewrite(byte[] input,string text,int end,string before,string after,bool target,bool original){
            if(before!="openai" && before!=Provider.Id && !(original &&
                System.Text.RegularExpressions.Regex.IsMatch(before??"",@"\A[a-zA-Z0-9_.-]{1,96}\z")))throw new InvalidDataException();
            if(before==after)return input;
            if(target || (after!="openai" && after!=Provider.Id))throw new InvalidDataException();
            int start=end-before.Length-2;
            if(start<0 || end>text.Length || text.Substring(start,end-start)!="\""+before+"\"")throw new InvalidDataException();
            return IO.Utf8.GetBytes(text.Substring(0,start+1)+after+text.Substring(end-1));
        }
    }
}
