// SPDX-License-Identifier: AGPL-3.0-only
// All rollouts, export locations and report inputs are disposable fixtures.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal static partial class Suite {
        static string ExportKey(DiagnosticCatalog list,string id){
            return list.Choices.Single(p=>p.Value==id).Key;
        }
        static string ExportText(string home,string id,string target,out MarkdownExport result){
            var token=CancellationToken.None;
            var list=new DiagnosticCatalog(home,token);
            result=MarkdownExport.Save(list,ExportKey(list,id),target,s=>{
                if(s.Contains(home) || s.Contains("private") || s.Contains(id))throw new Exception("Unsafe progress");
            },token);
            return File.ReadAllText(target,IO.Utf8).Replace("\r\n","\n");
        }
        static void ExportTests(){
            var scratch=SourceFolder();
            var data=FolderIn(scratch,"sources");
            var output=FolderIn(scratch,"文档 🐋");
            var token=CancellationToken.None;
            var root=FolderIn(data,"family");
            var first=Segment(SampleId,"openai",scratch,1,3);
            var appended=Segment(SampleId,"openai",scratch,1,4);
            var branch=Segment(OtherId,"openai",scratch,9,1,19,SampleId,IO.Utf8.GetByteCount(first));
            var third=Guid.NewGuid().ToString("D");
            WriteHistory(HistoryPath(root,SampleId,false,true),IO.Utf8.GetBytes(appended));
            WriteHistory(HistoryPath(root,OtherId,true),IO.Utf8.GetBytes(branch));
            WriteHistory(HistoryPath(root,third,true,true),IO.Utf8.GetBytes(
                Segment(third,"openai",scratch,12,1,26,OtherId,IO.Utf8.GetByteCount(branch))));
            string missing=FolderIn(data,"missing"),invalid=FolderIn(data,"invalid"),broken=FolderIn(data,"broken");
            WriteHistory(HistoryPath(missing,OtherId),IO.Utf8.GetBytes(branch));
            WriteHistory(HistoryPath(invalid,SampleId),IO.Utf8.GetBytes(appended));
            WriteHistory(HistoryPath(invalid,OtherId),IO.Utf8.GetBytes(
                Segment(OtherId,"openai",scratch,9,1,19,SampleId,IO.Utf8.GetByteCount(first)-1)));
            WriteHistory(HistoryPath(broken,SampleId),IO.Utf8.GetBytes(first+"{\"private\":\"truncated"));
            string legacy=FolderIn(data,"legacy");
            WriteHistory(HistoryPath(legacy,SampleId),Example(SampleId,"openai","你好，鲸鱼 🐳"));
            string blocks=FolderIn(data,"blocks");
            var fence=new string((char)96,4);
            string code=fence+"js\n  if (a < 8) {\n    // "+new string('中',120000)+"\n  }\n"+fence;
            string header=TestLine("session_meta",new{id=SampleId,cwd=scratch,history_mode="paginated",
                base_instructions=new{text="private system prompt"}},0);
            string raw=header+
                TestLine("response_item",new{type="message",role="user",content=new[]{new{type="input_text",text="<environment_context>private</environment_context>"}}},1)+
                TestLine("response_item",new{type="message",role="developer",content=new[]{new{type="input_text",text="private policy"}}},2)+
                TestLine("response_item",new{type="function_call_output",output="private tools"},3)+
                TestLine("event_msg",new{type="task_started",turn_id="turn1"},4)+
                TestLine("response_item",new{type="message",role="user",content=new object[]{
                    new{type="input_text",text="请保留缩进"},new{type="input_image",image_url="data:image/png;base64,private"}}},5)+
                TestLine("event_msg",new{type="user_message",message="请保留缩进",local_images=new[]{@"D:\private\secret.png"}},6)+
                TestLine("event_msg",new{type="item_completed",item=new{type="UserMessage",id="u",content=new[]{new{type="text",text="请保留缩进"}}}},7)+
                TestLine("response_item",new{type="reasoning",summary="private reasoning"},8)+
                TestLine("event_msg",new{type="item_completed",item=new{type="agentMessage",id="a",text=code}},9)+
                TestLine("event_msg",new{type="item_completed",item=new{type="agentMessage",id="a",text=code}},10)+
                TestLine("event_msg",new{type="task_complete",last_agent_message=code},11)+
                TestLine("event_msg",new{type="turn_started",turn_id="turn2"},12)+
                TestLine("event_msg",new{type="user_message",message="请保留缩进"},13)+
                TestLine("event_msg",new{type="turn_complete",last_agent_message="收到"},14);
            WriteHistory(HistoryPath(blocks,SampleId),IO.Utf8.GetBytes(raw));
            var plain=FolderIn(data,"plain");
            var response=header+
                TestLine("response_item",new{type="message",role="user",content=new object[]{
                    new{type="input_text",text="原问题"},new{type="input_file",file_id="private-file"}}},1)+
                TestLine("response_item",new{type="message",role="assistant",content=new[]{new{type="output_text",text="回答 <img> ![图](https://example.invalid)"}}},2);
            WriteHistory(HistoryPath(plain,SampleId),IO.Utf8.GetBytes(response));
            WatchPreview(data,()=>{
                MarkdownExport meta;
                var md=ExportText(root,third,Path.Combine(output,"分支.md"),out meta);
                Test(meta.Count==10 && !meta.Partial && md.Contains("2 段继承记录") && md.Contains("归档") &&
                    md.IndexOf("Whale reply 3",StringComparison.Ordinal)<md.IndexOf("Whale question 9",StringComparison.Ordinal) &&
                    md.IndexOf("Whale reply 9",StringComparison.Ordinal)<md.IndexOf("Whale question 12",StringComparison.Ordinal) &&
                    !md.Contains("Whale question 4") && !md.Contains("Whale reply 4"),"M6.1 nested compressed branch exports exact verified parent prefixes only");
                Test(!md.Contains(SampleId) && !md.Contains(OtherId) && !md.Contains("whale-qa") && !md.Contains("model_provider") &&
                    md.Split(new[]{"### 助手\n"},StringSplitOptions.None).Length==6,"M6.1 metadata omitted and response mirrors not duplicated");
                md=ExportText(missing,OtherId,Path.Combine(output,"父记录缺失.md"),out meta);
                Test(meta.Partial && meta.Count==2 && md.Contains("读取不全") && md.Contains("父记录") && md.Contains("Whale reply 9"),
                    "M6.1 missing parent preserves a labelled local section");
                md=ExportText(invalid,OtherId,Path.Combine(output,"偏移异常.md"),out meta);
                Test(meta.Partial && !md.Contains("Whale reply 1") && md.Contains("Whale reply 9"),
                    "M6.1 bad boundary discards unverified inherited text");
                md=ExportText(broken,SampleId,Path.Combine(output,"不完整.md"),out meta);
                Test(meta.Partial && meta.Count==6 && md.Contains("读取不全") && !md.Contains("private") && md.Contains("Whale reply 3"),
                    "M6.1 broken tail marked and partial JSON omitted");
                md=ExportText(legacy,SampleId,Path.Combine(output,"中文.md"),out meta);
                Test(meta.Count==2 && !meta.Partial && md.Contains("你好，鲸鱼 🐳") && md.Contains("hello"),
                    "M6.1 legacy response fallbacks and UTF-8 Chinese");
                md=ExportText(blocks,SampleId,Path.Combine(output,"长代码.md"),out meta);
                Test(!meta.Partial && meta.Count==4 && md.Contains(code) && md.Contains("收到") &&
                    md.Split(new[]{"请保留缩进"},StringSplitOptions.None).Length==3,
                    "M6.1 long fenced code and repeated genuine messages survive, duplicate item IDs collapse");
                Test(meta.Attachments && md.Contains("原件未导出") && !md.Contains("private") && !md.Contains("base64"),
                    "M6.1 missing attachments marked without payload, paths, tools, instructions or reasoning");
                md=ExportText(plain,SampleId,Path.Combine(output,"普通.md"),out meta);
                Test(meta.Count==2 && meta.Attachments && md.Contains("原问题") && md.Contains("回答") &&
                    !md.Contains("<img>") && !md.Contains("![图]") && !md.Contains("private-file"),
                    "M6.1 response-only text, attachment placeholder and inert inline media");
            });
            ExportFormatTests(data,output,header);
            ExportFailureTests(data,output,header);
            ExportSaveTests(data,output);
        }
        static void ExportFormatTests(string data,string output,string header){
            string home=FolderIn(data,"image-annotations");
            var input=new object[]{
                new{type="input_text",text="查看图片"},
                new{type="input_text",text="<image name=[Image #1] path=\"D:\\private.png\">"},
                new{type="input_image",image_url="data:image/png;base64,private"},
                new{type="input_text",text="</image>"},
                new{type="input_text",text="Codex could not read the local image at private.png"},
                new{type="input_text",text="<audio name=[Audio #1] path=\"D:\\private.mp3\">"},
                new{type="input_audio",data="private"},
                new{type="input_text",text="</audio>"}
            };
            var lines=header+
                TestLine("response_item",new{type="message",role="user",content=input},1)+
                TestLine("event_msg",new{type="item_completed",item=new{type="AgentMessage",id="a",text="进度更新"}},2)+
                TestLine("event_msg",new{type="task_complete",last_agent_message="单独保存的最终答复"},3);
            WriteHistory(HistoryPath(home,SampleId),IO.Utf8.GetBytes(lines));
            string legacy=FolderIn(data,"id-only-parent");
            var meta=JObject.Parse(header);
            meta["payload"]["forked_from_id"]=OtherId;
            var fork=meta.ToString(Newtonsoft.Json.Formatting.None)+"\n"+
                TestLine("event_msg",new{type="user_message",message="提问",file_ids=new[]{"private"}},1)+
                TestLine("event_msg",new{type="agent_message_delta",delta="private"},2);
            WriteHistory(HistoryPath(legacy,SampleId),IO.Utf8.GetBytes(fork));
            WriteHistory(HistoryPath(legacy,OtherId),IO.Utf8.GetBytes(Segment(OtherId,"openai",data,1,2)));
            string many=FolderIn(data,"attachments");
            var turn=header+
                TestLine("event_msg",new{type="item_completed",item=new{type="UserMessage",id="1",text="第一条"}},1)+
                TestLine("event_msg",new{type="item_completed",item=new{type="UserMessage",id="2",text="第二条",images=new[]{"private"}}},2);
            WriteHistory(HistoryPath(many,SampleId),IO.Utf8.GetBytes(turn));
            WatchPreview(data,()=>{
                MarkdownExport result;
                string md=ExportText(home,SampleId,Path.Combine(output,"附件.md"),out result);
                Test(result.Attachments && !md.Contains("private") && !md.Contains("base64") && md.Contains("查看图片"),
                    "M6.1 input text image and audio wrappers and attachment errors cannot leak paths");
                Test(result.Count==3 && md.Contains("进度更新") && md.Contains("单独保存的最终答复"),
                    "M6.1 a separate final response survives an earlier progress message");
                md=ExportText(legacy,SampleId,Path.Combine(output,"旧分支.md"),out result);
                Test(result.Partial && !md.Contains("Whale question") && md.Contains("继承范围") &&
                    result.Attachments && md.Contains("流式片段") && !md.Contains("private"),
                    "M6.1 ID-only forks, file IDs and incomplete streams flagged without following unbounded parents");
                md=ExportText(many,SampleId,Path.Combine(output,"多个提问.md"),out result);
                Test(md.Split(new[]{"此条消息有附件"},StringSplitOptions.None).Length==2 &&
                    md.IndexOf("第二条",StringComparison.Ordinal)<md.IndexOf("此条消息有附件",StringComparison.Ordinal),
                    "M6.1 attachment markers stay on the correct same-role item");
            });
        }
        static void ExportFailureTests(string data,string output,string header){
            var token=CancellationToken.None;
            var path=Path.Combine(output,"不得生成.md");
            var home=FolderIn(data,"failure");
            string file=HistoryPath(home,SampleId);
            string partial=header+TestLine("event_msg",new{type="user_message",message="private"},1);
            Action<string,string> blocked=(expected,reason)=>{
                var catalog=new DiagnosticCatalog(home,token);
                string code="";
                try{MarkdownExport.Save(catalog,ExportKey(catalog,SampleId),path,p=>{},token);}
                catch(ReadIssue issue){code=issue.Code;}
                Test(code==expected && !File.Exists(path),reason);
            };
            WriteHistory(file,IO.Utf8.GetBytes(header));
            blocked("NO_TEXT","M6.1 empty transcript cannot generate misleading blank output");
            WriteHistory(file,IO.Utf8.GetBytes(partial+TestLine("event_msg",new{type="thread_rolled_back",num_turns=1},2)));
            blocked("ROLLBACK","M6.1 rollback cannot leak withdrawn messages");
            WriteHistory(file,IO.Utf8.GetBytes(partial.Replace(SampleId,OtherId)));
            blocked("RAW_ID","M6.1 header must match handle");
            WriteHistory(file,IO.Utf8.GetBytes(partial+
                TestLine("event_msg",new{type="item_completed",item=new{type="agentMessage",id="a",text="one"}},2)+
                TestLine("event_msg",new{type="item_completed",item=new{type="agentMessage",id="a",text="two"}},3)));
            blocked("RAW_CONFLICT","M6.1 conflicting message identity cannot be silently chosen");
            WriteHistory(file,IO.Utf8.GetBytes(partial));
            var inventory=new DiagnosticCatalog(home,token);
            File.AppendAllText(file," ");
            bool changed=false;
            try{MarkdownExport.Save(inventory,ExportKey(inventory,SampleId),path,p=>{},token);}
            catch(ReadIssue issue){changed=issue.Code=="CHANGED";}
            Test(changed && !File.Exists(path),"M6.1 stale choice rejected after rescan required");
            WriteHistory(HistoryPath(home,SampleId,true),IO.Utf8.GetBytes(partial));
            blocked("RAW_AMBIGUOUS","M6.1 duplicate live/archive records never guessed");
            inventory=new DiagnosticCatalog(Path.Combine(data,"family"),token);
            using(var stop=new CancellationTokenSource()){
                bool cancelled=false;
                try{MarkdownExport.Save(inventory,ExportKey(inventory,OtherId),path,p=>stop.Cancel(),stop.Token);}
                catch(OperationCanceledException){cancelled=true;}
                Test(cancelled && !File.Exists(path),"M6.1 cancellation before reading leaves no file");
            }
            bool rejected=false;
            try{MarkdownExport.Save(inventory,file,path,p=>{},token);}
            catch(InvalidDataException){rejected=true;}
            Test(rejected && !File.Exists(path),"M6.1 bridge cannot supply a source path");
        }
        static void ExportSaveTests(string data,string output){
            var token=CancellationToken.None;
            string path=Path.Combine(output,"同名.md");
            File.WriteAllText(path,"preserve");
            int suffix=ExportFile.Save(data,path,true,w=>w.Write("另存"),token);
            Test(suffix==2 && File.ReadAllText(path)=="preserve" && File.ReadAllText(Path.Combine(output,"同名 (2).md"))=="另存",
                "M6.1 same name creates a numbered sibling without overwriting");
            var report=Path.Combine(output,"报告.txt");
            var sample=AnonymousReport.Render(new DiagnosticReport());
            suffix=ExportFile.Save(data,report,false,w=>{
                w.Write(sample);
                File.WriteAllText(report,"other");
            },token);
            Test(suffix==2 && File.ReadAllText(report)=="other" &&
                File.ReadAllBytes(Path.Combine(output,"报告 (2).txt")).SequenceEqual(IO.Utf8.GetBytes(sample)),
                "M6.1 competing file preserved and preview bytes exactly match anonymous report");
            var interrupted=Path.Combine(output,"停止.md");
            using(var stop=new CancellationTokenSource()){
                bool cancelled=false;
                try{ExportFile.Save(data,interrupted,true,w=>{w.Write("partial");stop.Cancel();},stop.Token);}
                catch(OperationCanceledException){cancelled=true;}
                Test(cancelled && !File.Exists(interrupted) && !Directory.EnumerateFiles(output,"*.tmp").Any(),
                    "M6.1 cancellation before publication cleans staged private bytes");
            }
            bool failure=false;
            try{ExportFile.Save(data,interrupted,true,w=>{w.Write("partial");throw new IOException();},token);}
            catch(IOException){failure=true;}
            Test(failure && !File.Exists(interrupted) && !Directory.EnumerateFiles(output,"*.tmp").Any(),
                "M6.1 simulated write fault leaves no output or staging file");
            foreach(var dest in new[]{Path.Combine(data,"unsafe.md"),Path.Combine(output,"unsafe.txt"),
                IO.Data("unsafe.md"),Path.Combine(output,"bad.md:stream"),@"\\private-server.invalid\share\demo.md"}){
                bool invalid=false;
                try{ExportFile.Save(data,dest,true,w=>{throw new Exception("Unexpected file creation");},token);}
                catch(InvalidDataException){invalid=true;}
                Test(invalid,"M6.1 source, launcher, extension, stream and network restrictions");
            }
        }
    }
}
