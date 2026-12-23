// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIWhale {
    internal sealed partial class MainForm {
        DiagnosticCatalog diagnosticCatalog;
        DiagnosticReport diagnosticResult;
        string diagnosticKey,reportPreview;
        internal Func<bool,string> ExportPicker {get;set;}
        bool diagnosticOpen;
        CancellationTokenSource diagnosticStop;

        void ClearDiagnostic(){
            diagnosticResult=null;
            diagnosticKey=reportPreview=null;
        }

        // Filenames never come from the bridge. The preview is the exact
        // snapshot which can be saved, bound to the last checked handle.
        async Task SaveDiagnostic(Request r,Action<string,object> reply){
            bool markdown=r.action=="diag-export";
            var catalog=diagnosticCatalog;
            var preview=reportPreview;
            if(catalog==null || String.IsNullOrEmpty(r.value) || !catalog.Choices.ContainsKey(r.value) ||
                (!markdown && (preview==null || diagnosticKey!=r.value))){
                reply("notice","请选择对话，保存报告前请先检查并预览。");
                return;
            }
            using(var stop=new CancellationTokenSource()){
                diagnosticStop=stop;
                try{
                    string path=ExportPicker==null?ExportFile.Pick(this,catalog.Home,markdown):ExportPicker(markdown);
                    if(path==null){reply("notice","已取消保存。");return;}
                    stop.CancelAfter(60000);
                    int number;
                    string summary;
                    if(markdown){
                        IProgress<string> progress=new Progress<string>(message=>{
                            if(diagnosticStop==stop && !stop.IsCancellationRequested)reply("progress",message);
                        });
                        var result=await Task.Run(()=>MarkdownExport.Save(catalog,r.value,path,progress.Report,stop.Token));
                        number=result.Number;
                        summary="已保存 Markdown，共 "+result.Count+" 条消息。"+
                            (result.Partial?"读取不全，详见文档开头。":"")+
                            (result.Attachments?"附件原件未导出。":"");
                    }else{
                        number=await Task.Run(()=>ExportFile.Save(catalog.Home,path,false,w=>w.Write(preview),stop.Token));
                        summary="已保存预览中的匿名报告。";
                    }
                    if(number>1)summary+="同名文件已保留，新文件名末尾加了 ("+number+")。";
                    reply("notice",summary);
                }catch(OperationCanceledException){reply("notice","已取消或超过保存时间上限，未生成文件。");}
                catch(ReadIssue issue){reply("notice","未保存。"+issue.Reason.TrimEnd('。')+"。");}
                catch(Exception){reply("notice","未保存。请检查本机文件夹、剩余空间和原始记录，重新选择后再试。");}
                finally{diagnosticStop=null;}
            }
        }

        // Only the native picker can supply an arbitrary original location.
        // The bridge receives opaque handles instead of accepting file paths.
        string DiagnosticHome(string key){
            if(key=="current")return SharedConfig.Home(false);
            if(key=="browse"){
                using(var picker=new FolderBrowserDialog{ShowNewFolderButton=false,
                    Description="选择本机 .codex、sessions 或 archived_sessions 文件夹。仅用于本次检查。"}){
                    if(picker.ShowDialog(this)!=DialogResult.OK)return null;
                    return HistorySources.Selected(picker.SelectedPath);
                }
            }
            if(key=="relay")return IO.Data("Relay");
            if(key=="official")return IO.Data("Official");
            int index;
            if(Int32.TryParse(key,out index) && index>=0 && index<prefs.profiles.Count)
                return Preferences.ProfileHome(prefs.profiles[index].id);
            throw new InvalidDataException();
        }
        async Task DiagnosticAction(Request r){
            Action<string,object> reply=(kind,body)=>{
                if(diagnosticOpen)Send("diagnostic",new{serial=r.serial,kind,body});
            };
            if(r.action=="diag-close"){
                diagnosticOpen=false;
                if(diagnosticStop!=null)diagnosticStop.Cancel();
                diagnosticCatalog=null;ClearDiagnostic();
                if(diagnosticOnly && !busy)Close();
                return;
            }
            if(r.action=="diag-stop"){
                if(diagnosticStop!=null)diagnosticStop.Cancel();
                return;
            }
            if(!initialized || busy){
                if(initialized)Send("diagnostic",new{serial=r.serial,kind="error",body="操作尚未结束，请稍后重试。"});
                return;
            }
            if(r.action=="diag-source")diagnosticOpen=true;
            if(!diagnosticOpen)return;
            busy=true;
            try{
                if(r.action=="diag-report"){
                    if(diagnosticResult==null || r.value!=diagnosticKey){reply("notice","请先检查所选对话。");return;}
                    reportPreview=AnonymousReport.Render(diagnosticResult);
                    reply("report",reportPreview);
                    return;
                }
                if(r.action=="diag-export" || r.action=="diag-save-report"){
                    await SaveDiagnostic(r,reply);
                    return;
                }
                if(r.action=="diag-copy"){
                    if(diagnosticResult==null)throw new InvalidDataException();
                    Clipboard.SetText(diagnosticResult.summary);
                    reply("notice","已复制匿名摘要。");
                    return;
                }
                if(r.action=="diag-path"){
                    if(diagnosticCatalog!=null)MessageBox.Show(this,diagnosticCatalog.Home,"本次检查的本机目录",
                        MessageBoxButtons.OK,MessageBoxIcon.Information);
                    reply("notice","已查看所选目录。");
                    return;
                }
                ClearDiagnostic();
                using(var stop=new CancellationTokenSource()){
                    diagnosticStop=stop;
                    if(r.action=="diag-source"){
                        diagnosticCatalog=null;
                        reply("profiles",prefs.profiles.Count);
                        var home=DiagnosticHome(r.value);
                        if(home==null){reply("error","已取消选择，请重新选择目录。");return;}
                        stop.CancelAfter(30000);
                        var list=await Task.Run(()=>new DiagnosticCatalog(home,stop.Token));
                        stop.Token.ThrowIfCancellationRequested();
                        if(!diagnosticOpen)return;
                        diagnosticCatalog=list;
                        reply("list",list.Page("",0));
                    }else if(r.action=="diag-page"){
                        var parts=r.value.Split(new[]{'|'},2);
                        var list=diagnosticCatalog;
                        int number=Int32.Parse(parts[0]);
                        reply("list",await Task.Run(()=>list.Page(parts[1],number)));
                    }else if(r.action=="diag-check"){
                        var list=diagnosticCatalog;
                        var target=desktop;
                        bool installed=Ready;
                        IProgress<string> progress=new Progress<string>(text=>{
                            if(diagnosticStop==stop && !stop.IsCancellationRequested)reply("progress",text);
                        });
                        var result=await Task.Run(()=>HistoryDiagnostics.Check(list,r.value,()=>{
                            if(diagnosticOnly){
                                target=StoreApp.FindPackage();
                                if(target==null || target.Portable || target.SeparateCli || target.Stamp()=="")return null;
                            }else if(!installed || target.Stamp()!=visibleStamp || target.SeparateCli || target.Portable)return null;
                            Packages.RequireTrusted(target);
                            return target.CLI;
                        },progress.Report,stop.Token));
                        stop.Token.ThrowIfCancellationRequested();
                        if(!diagnosticOpen)return;
                        diagnosticResult=result;
                        diagnosticKey=r.value;
                        reply("result",result);
                    }
                }
            }catch(OperationCanceledException){reply("error","已停止或达到读取时间上限，没有修改对话。");}
            catch(DirectoryNotFoundException){reply("error","本机没有找到这个目录，请选择其他目录。");}
            catch(Exception){reply("error",r.action=="diag-copy"?"剪贴板不可用，请稍后重试。":"无法读取，请重新选择本机目录，检查权限、目录链接和文件状态。");}
            finally{
                diagnosticStop=null;busy=false;
                if(diagnosticOnly && !diagnosticOpen)Close();
            }
        }
    }
}
