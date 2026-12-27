// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIWhale {
    internal sealed partial class MainForm {
        ProjectPreview previewCatalog;
        bool previewOpen,previewClosing;
        CancellationTokenSource previewStop;
        int? stopSerial;
        async Task PreviewAction(Request r){
            if(!initialized)return;
            if(r.action=="preview-close"){
                previewOpen=false;
                previewCatalog=null;
                if(previewStop!=null)previewStop.Cancel();
                else if(previewOnly)Close();
                return;
            }
            if(r.action=="preview-stop"){
                if(previewStop!=null){
                    stopSerial=r.serial;previewStop.Cancel();
                }else Send("preview",new{serial=r.serial,kind="error",body="已停止，请重新扫描。"});
                return;
            }
            if(busy){
                Send("preview",new{serial=r.serial,kind="error",body="其他操作还未结束，请稍后重新扫描。"});
                return;
            }
            if(r.action=="preview-source")previewOpen=true;
            if(!previewOpen)return;
            Action<string,object> reply=(kind,body)=>{
                if(previewOpen && !previewClosing)Send("preview",new{serial=stopSerial??r.serial,kind,body});
            };
            busy=true;
            try{
                using(var stop=new CancellationTokenSource()){
                    previewStop=stop;
                    var token=stop.Token;
                    var list=previewCatalog;
                    string kind="detail";
                    object body;
                    if(r.action=="preview-source"){
                        previewCatalog=null;
                        reply("profiles",prefs.profiles.Count);
                        var source=DiagnosticHome(r.value);
                        if(source==null){reply("error","已取消选择，请重新选择目录。");return;}
                        IProgress<string> progress=new Progress<string>(message=>{
                            if(previewStop==stop && !token.IsCancellationRequested)reply("progress",message);
                        });
                        stop.CancelAfter(60000);
                        list=await Task.Run(()=>new ProjectPreview(source,token,progress.Report));
                        body=await Task.Run(()=>list.Page("",0));
                        kind="list";
                    }else if(list==null)throw new InvalidDataException();
                    else if(r.action=="preview-path"){
                        MessageBox.Show(this,list.LocalPaths(r.value),"本机路径 · 只读预览",
                            MessageBoxButtons.OK,MessageBoxIcon.Information);
                        reply("notice","已查看本机路径。");
                        return;
                    }else if(r.action=="preview-pick"){
                        list.Require(r.value);
                        using(var picker=new FolderBrowserDialog{ShowNewFolderButton=false,
                            Description="选择要预览的新目录。不会移动文件或更改项目设置。"}){
                            if(picker.ShowDialog(this)!=DialogResult.OK){reply("notice","已取消选择，原有预览保持不变。");return;}
                            string path=picker.SelectedPath;
                            if(ProjectPreview.Clean(path)==null){
                                reply("notice","请选择盘符下的具体文件夹，原有预览保持不变。");
                                return;
                            }
                            stop.CancelAfter(30000);
                            body=await Task.Run(()=>list.Pick(r.value,path,token));
                        }
                    }else{
                        stop.CancelAfter(30000);
                        var parts=r.value.Split(new[]{'|'},2);
                        if(r.action=="preview-select")body=await Task.Run(()=>list.Select(r.value,token));
                        else if(r.action=="preview-threads")body=await Task.Run(()=>list.Detail(parts[0],Int32.Parse(parts[1]),token));
                        else if(r.action=="preview-page"){
                            body=await Task.Run(()=>list.Page(parts[1],Int32.Parse(parts[0])));
                            kind="list";
                        }else throw new InvalidDataException();
                    }
                    token.ThrowIfCancellationRequested();
                    if(!previewOpen)return;
                    previewCatalog=list;
                    reply(kind,body);
                }
            }catch(OperationCanceledException){previewCatalog=null;reply("error","已停止或达到读取时间上限，请重新扫描。");}
            catch(DirectoryNotFoundException){reply("error","本机没有找到这个目录，请选择其他来源。");}
            catch(Exception){previewCatalog=null;reply("error","预览未完成。请检查目录权限、链接和记录规模，再重新扫描。");}
            finally{
                previewStop=null;stopSerial=null;busy=false;
                if(previewClosing || (previewOnly && !previewOpen))ExitLauncher();
            }
        }
    }
}
