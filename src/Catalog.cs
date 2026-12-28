using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace AIWhale {
    // Version comparison, MSIX identity and publisher checks ported from
    // Wangnov/Codex-App-Manager 1d3da7d (MIT, licenses/Codex-App-Manager.txt).
    internal static partial class Packages {
        internal const string Publisher="CN=50BDFD77-8903-4850-9FFE-6E8522F64D5B";
        internal const string Source="https://persistent.oaistatic.com/codex-app-prod/ChatGPT-x64.msix";
        internal const int Maximum=1800*1024*1024;
        internal static Version Numeric(string value){
            Version v;
            if(!Regex.IsMatch(value??"",@"\A[0-9]{1,5}(\.[0-9]{1,5}){3}\z") || !Version.TryParse(value,out v) ||
                new[]{v.Major,v.Minor,v.Build,v.Revision}.Any(n=>n>65535))throw new Notice("安装包版本号无效。");
            return v;
        }
        internal static string Identity(byte[] raw){
            var options=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=512*1024};
            using(var xml=XmlReader.Create(new MemoryStream(raw),options)){
                var doc=XDocument.Load(xml);
                XNamespace ns="http://schemas.microsoft.com/appx/manifest/foundation/windows10";
                var node=doc.Root.Name==ns+"Package"?doc.Root.Element(ns+"Identity"):null;
                if(node==null || (string)node.Attribute("Name")!="OpenAI.Codex" ||
                    !String.Equals((string)node.Attribute("Publisher"),Publisher,StringComparison.OrdinalIgnoreCase) ||
                    (string)node.Attribute("ProcessorArchitecture")!="x64")
                    throw new Notice("请选择 OpenAI 官方 Windows x64 版 Codex 安装包。");
                return Numeric((string)node.Attribute("Version")).ToString();
            }
        }
        internal sealed class Remote {
            internal long Length;
            internal string Tag,Version;
        }
        static HttpWebRequest Request(){
            var req=Net.Request(Source,45000);
            req.Accept="*/*";
            req.AutomaticDecompression=DecompressionMethods.None;
            req.ServicePoint.ConnectionLimit=Math.Max(req.ServicePoint.ConnectionLimit,5);
            return req;
        }
        static byte[] Range(Remote package,long from,int length,CancellationToken cancel) {
            if(from<0 || length<1 || length>8*1024*1024 || from+length>package.Length)throw new InvalidDataException();
            var req=Request();
            req.AddRange(from,from+length-1);
            req.Headers[HttpRequestHeader.IfMatch]=package.Tag;
            using(cancel.Register(req.Abort))
            using(var response=(HttpWebResponse)req.GetResponse()){
                if(response.StatusCode!=HttpStatusCode.PartialContent || response.Headers[HttpResponseHeader.ETag]!=package.Tag ||
                    response.Headers[HttpResponseHeader.ContentRange]!="bytes "+from+"-"+(from+length-1)+"/"+package.Length)
                    throw new InvalidDataException();
                var bytes=Net.Read(response.GetResponseStream(),length);
                if(bytes.Length!=length)throw new InvalidDataException();
                return bytes;
            }
        }
        // Inspect the small manifest in the tail of the MSIX. Metadata is only
        // a download hint. Never install until the complete signature verifies.
        internal static Remote Latest(CancellationToken cancel){
            var head=Request();head.Method="HEAD";
            var remote=new Remote();
            using(cancel.Register(head.Abort))
            using(var response=(HttpWebResponse)head.GetResponse()){
                remote.Length=response.ContentLength;
                remote.Tag=response.Headers[HttpResponseHeader.ETag];
                if(remote.Length<131072 || remote.Length>Maximum || String.IsNullOrEmpty(remote.Tag))throw new InvalidDataException();
            }
            var tail=Range(remote,remote.Length-131072,131072,cancel);
            for(int at=tail.Length-62;at>=0;at--){
                if(tail[at]!=80 || BitConverter.ToUInt32(tail,at)!=0x02014b50 || BitConverter.ToUInt16(tail,at+28)!=16 ||
                   Encoding.ASCII.GetString(tail,at+46,16)!="AppxManifest.xml") continue;
                int size=BitConverter.ToInt32(tail,at+20);
                if(size<=0 || size>262144)throw new InvalidDataException();
                long offset=BitConverter.ToUInt32(tail,at+42);
                var data=Range(remote,offset,Math.Min((int)(remote.Length-offset),size+4096),cancel);
                if(BitConverter.ToUInt32(data,0)!=0x04034b50)throw new InvalidDataException();
                int begin=30+BitConverter.ToUInt16(data,26)+BitConverter.ToUInt16(data,28);
                using(var input=new MemoryStream(data,begin,size))
                using(Stream stream=BitConverter.ToUInt16(data,8)==8?(Stream)new DeflateStream(input,CompressionMode.Decompress):input)
                    remote.Version=Identity(Net.Read(stream,524288));
                return remote;
            }
            throw new InvalidDataException();
        }
        internal static string Check(CancellationToken cancel){
            return Latest(cancel).Version;
        }
        static void Download(Remote meta,string output,CancellationToken cancel,IProgress<PackageStep> progress) {
            long got=0;
            using(var f=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                if(meta==null){
                    var req=Request();
                    using(cancel.Register(req.Abort))
                    using(var response=(HttpWebResponse)req.GetResponse()){
                        if(response.StatusCode!=HttpStatusCode.OK || response.ContentLength>Maximum)throw new InvalidDataException();
                        var stream=response.GetResponseStream();
                        var buf=new byte[65536];int n;
                        while((n=stream.Read(buf,0,buf.Length))>0){
                            cancel.ThrowIfCancellationRequested();
                            if(got+n>Maximum)throw new InvalidDataException();
                            f.Write(buf,0,n);got+=n;
                            if(got/1048576!=(got-n)/1048576)progress.Report(PackageStep.Download(got,response.ContentLength));
                        }
                        if(response.ContentLength>=0 && got!=response.ContentLength)throw new InvalidDataException();
                        progress.Report(PackageStep.Download(got,got));
                    }
                }else{
                    const int chunk=2*1024*1024;
                    var options=new ParallelOptions{CancellationToken=cancel,MaxDegreeOfParallelism=4};
                    Parallel.For(0,(int)((meta.Length+chunk-1)/chunk),options,i=>{
                        byte[] block=null;
                        long start=(long)i*chunk;
                        for(int attempt=0;attempt<3;attempt++){
                            cancel.ThrowIfCancellationRequested();
                            try {block=Range(meta,start,(int)Math.Min(chunk,meta.Length-start),cancel);break;}
                            catch(WebException){if(attempt==2)throw;}
                            catch(IOException){if(attempt==2)throw;}
                        }
                        lock(f){
                            f.Position=start;f.Write(block,0,block.Length);got+=block.Length;
                            progress.Report(PackageStep.Download(got,meta.Length));
                        }
                    });
                    if(got!=meta.Length)throw new InvalidDataException();
                }
                f.Flush(true);
            }
        }
    }
}
