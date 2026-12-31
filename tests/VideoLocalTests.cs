// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace AIWhale {
    internal static partial class Suite {
        static void VideoLocalChecks(){
            string fixture=SourceFolder(),project=FolderIn(fixture,"本地 参考 & 素材");
            string cwd=Directory.GetCurrentDirectory();
            try{
                Directory.SetCurrentDirectory(project);
                var png=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
                File.WriteAllBytes("照片.PNG",png);
                var image=VideoLocal.Read("./照片.PNG","image");
                var imagePath=Path.Combine(project,"照片.PNG");
                Test(image.Path==imagePath && image.Kind=="image" && image.Mime=="image/png" && image.Bytes.SequenceEqual(png) &&
                     image.Sha256==IO.Hash(png) && VideoLocal.Read(imagePath.Replace('\\','/'),"image").Sha256==image.Sha256,
                     "local image paths support project-relative paths, shell slashes and Unicode");
                File.WriteAllBytes(imagePath,new byte[100]);
                Test(Denied(()=>VideoLocal.Read(imagePath,"image")) && image.Bytes.SequenceEqual(png),
                     "file replacement cannot alter the immutable upload snapshot");
                File.WriteAllBytes("clip.mp4",ContainerBytes());
                var video=VideoLocal.Read("clip.mp4","video");
                Test(video.Mime=="video/mp4" && Denied(()=>VideoLocal.Read("clip.mp4","audio")),
                     "local video must match the requested role");
                var wav=new byte[]{
                    82,73,70,70,38,0,0,0,87,65,86,69,102,109,116,32,16,0,0,0,
                    1,0,1,0,64,31,0,0,128,62,0,0,2,0,16,0,100,97,116,97,2,0,0,0,0,0};
                File.WriteAllBytes("音频.wav",wav);
                var audio=VideoLocal.Read("音频.wav","audio");
                Test(audio.Mime=="audio/wav" && audio.Sha256==IO.Hash(wav),"local WAV reads a complete format and data chunk");
                var webp=Convert.FromBase64String("UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA==");
                File.WriteAllBytes("静态.webp",webp);
                Test(VideoLocal.Read("静态.webp","image").Mime=="image/webp","local static WebP accepted");
                var frame=new byte[417];
                frame[0]=0xff;frame[1]=0xfb;frame[2]=0x90;
                File.WriteAllBytes("sound.mp3",frame);
                Test(VideoLocal.Read("sound.mp3","audio").Mime=="audio/mpeg","MPEG Layer III frame has the correct MIME type");
                File.WriteAllBytes("sound.mp3",wav);
                File.WriteAllBytes("wrong.jpg",png);
                File.WriteAllBytes("truncated.mp4",ContainerBytes().Take(35).ToArray());
                File.WriteAllBytes("truncated.wav",wav.Take(44).ToArray());
                Test(Denied(()=>VideoLocal.Read("sound.mp3","audio")) && Denied(()=>VideoLocal.Read("wrong.jpg","image")) &&
                     Denied(()=>VideoLocal.Read("truncated.mp4","video")) && Denied(()=>VideoLocal.Read("truncated.wav","audio")),
                     "reject extension mismatches and incomplete media containers");
                foreach(var size in new[]{new {file="huge.png",kind="image",limit=10},new {file="huge.mp4",kind="video",limit=50},
                                           new {file="huge.wav",kind="audio",limit=10}}){
                    using(var stream=File.Create(size.file))stream.SetLength(size.limit*1024*1024+1);
                    string message="";
                    try{VideoLocal.Read(size.file,size.kind);}catch(Notice ex){message=ex.Message;}
                    Test(message.StartsWith("VIDEO_LOCAL_SIZE") && !message.Contains(size.file),"enforce byte limit before reading "+size.kind);
                }
                File.WriteAllBytes(Path.Combine(fixture,"outside.png"),png);
                File.WriteAllBytes(Path.Combine(FolderIn(project,".ssh"),"secret.png"),png);
                File.WriteAllBytes("图\u202e.png",png);
                Directory.CreateDirectory("directory.png");
                foreach(var path in new[]{null,"","../outside.png",@".ssh\secret.png","图\u202e.png","directory.png","文件\r\n.png",
                    "//server/share/foo.png",@"\\?\C:\temp\private.png","file:///C:/photo.png","C:picture.png",
                    imagePath+":extra.png","https://example.test/x.png",@"\\.\pipe\test.png","NUL.png","missing-sensitive-name.png"}){
                    string message="";
                    try{VideoLocal.Read(path,"image");}catch(Notice ex){message=ex.Message;}
                    Test(message.StartsWith("VIDEO_LOCAL_") && !message.Contains(fixture) &&
                        (String.IsNullOrEmpty(path) || !message.Contains(path)),"unsafe or missing input fails without exposing its path");
                }
                if(PreflightHardLink(Path.Combine(project,"copy.png"),Path.Combine(fixture,"outside.png"),IntPtr.Zero))
                    Test(Denied(()=>VideoLocal.Read("copy.png","image")),"hard links cannot disguise a different file");
                else Console.WriteLine("SKIP video hard links unavailable on fixture volume");
                var files=new[]{image,video,audio};
                Test(!VideoLocal.Ask(files,VideoUploadMode.Local,new CancellationToken(true)) &&
                     !VideoLocal.Ask(new VideoLocal[0],VideoUploadMode.RunningHub,CancellationToken.None) &&
                     !VideoLocal.Ask(files,VideoUploadMode.Disabled,CancellationToken.None),
                     "cancelled, disabled or empty selection never opens an upload prompt");
                foreach(var mode in new[]{VideoUploadMode.Local,VideoUploadMode.RunningHub})
                using(var form=VideoLocal.Build(files,mode)){
                    var panel=form.Controls.OfType<TableLayoutPanel>().Single();
                    var listing=panel.Controls.OfType<TextBox>().Single();
                    var notice=panel.Controls.OfType<Label>().Single(l=>l.Text.Contains("另行确认")).Text;
                    Test(mode==VideoUploadMode.RunningHub?
                        notice.Contains("RunningHub") && notice.Contains("1 天") && notice.Contains("无法撤回") && !notice.Contains("临时保存"):
                        notice.Contains("临时保存") && !notice.Contains("RunningHub"),
                        "upload consent identifies the actual destination and its retention policy: "+mode);
                    Test(listing.ReadOnly && listing.Multiline && listing.WordWrap && listing.ScrollBars==ScrollBars.Vertical &&
                        files.All(f=>listing.Text.Contains(f.Path)) && listing.Text.Contains("图片") &&
                        listing.Text.Contains("音频") && listing.Text.Contains("视频") && listing.Text.Contains("字节") &&
                        form.AcceptButton==null && form.CancelButton!=null &&
                        notice.Contains("30 分钟"),
                        "separate upload prompt lists full paths, types, sizes and retention with cancel as default");
                }
            }finally{Directory.SetCurrentDirectory(cwd);}
        }
    }
}
