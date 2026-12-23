// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIWhale {
    internal sealed partial class ProjectReader {
        internal static bool DefaultStorage(string home){
            var config=Path.Combine(home,"config.toml");
            HistoryFile.ValidatePath(config,home);
            if(File.Exists(config)){
                using(var input=HistoryFile.Open(config,false,home)){
                    var settings=Provider.Parse(IO.Utf8.GetString(Net.Read(input,4*1024*1024)));
                    if(settings.ContainsKey("sqlite_home") || settings.ContainsKey("experimental_thread_store"))return false;
                }
            }
            return String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME"));
        }
        // Read only identifiers, roles and offsets. No message JSON, attach,
        // migration, schema creation, or app-server on the original directory.
        internal static string DiagnoseIndex(string home,string id,HistoryDiagnostics.Segment source,
                                              DiagnosticReport report,CancellationToken token){
            if(!DefaultStorage(home)){
                report.index="检测到自定义存储，未读取默认库";
                return "INDEX_CUSTOM";
            }
            var path=Path.Combine(home,HistoryDatabase);
            HistoryFile.ValidatePath(path,home);
            if(!File.Exists(path)){
                report.index="所选目录未找到 v1 消息库";
                return "INDEX_ABSENT";
            }
            HistoryFile.ValidatePath(path+"-wal",home);
            if(File.Exists(path+"-wal") && new FileInfo(path+"-wal").Length!=0){
                report.index="数据库日志非空，已跳过。请保留日志文件";
                return "INDEX_WAL";
            }
            using(var db=new ProjectReader(path,home,token,true,true)){
                db.CheckHistorySchema("main");
                var turns=new Dictionary<string,string[]>();
                var items=new Dictionary<string,Dictionary<string,string>>();
                int users=0,answers=0;
                bool conflict=false,aligned=false;
                int absentTurns=0,absentItems=0,absentRefs=0;
                db.Read("SELECT turn_id,first_user_item_id,final_agent_item_id FROM thread_turns WHERE thread_id=?",
                    3,100000,row=>turns.Add(row[0],row),id);
                db.Read("SELECT turn_id,item_id,item_type FROM thread_items WHERE thread_id=? "+
                    "AND item_type IN ('userMessage','agentMessage')",3,200000,row=>{
                    Dictionary<string,string> byId;
                    if(!items.TryGetValue(row[0],out byId))items.Add(row[0],byId=new Dictionary<string,string>());
                    byId.Add(row[1],row[2]);
                    if(row[2]=="userMessage")users++;else answers++;
                    HistoryDiagnostics.Turn t;
                    string role;
                    if(!source.Turns.TryGetValue(row[0],out t) || !t.Items.TryGetValue(row[1],out role) ||
                       role!=row[2])conflict=true;
                },id);
                db.Read("SELECT next_rollout_byte_offset,next_rollout_ordinal FROM thread_history_projection_state "+
                    "WHERE thread_id=?",2,1,r=>aligned=Int64.Parse(r[0])==source.Bytes && Int64.Parse(r[1])==source.Next,id);
                report.index=HistoryDiagnostics.Format(turns.Count,users,answers);
                report.IndexedAnswers=answers!=0;
                report.RecordIndex(turns.Count,users,answers);
                if(!source.Comparable){
                    report.index+="；缺少可比标识";
                    return "INDEX_PARTIAL";
                }
                foreach(var key in turns.Keys)if(!source.Turns.ContainsKey(key))conflict=true;
                foreach(var pair in source.Turns){
                    token.ThrowIfCancellationRequested();
                    string[] refs;
                    if(!turns.TryGetValue(pair.Key,out refs))absentTurns++;
                    Dictionary<string,string> byId;
                    items.TryGetValue(pair.Key,out byId);
                    foreach(var item in pair.Value.Items)
                        if(byId==null || !byId.ContainsKey(item.Key))absentItems++;
                    if(refs==null)continue;
                    for(int i=1;i<=2;i++){
                        string role=i==1?"userMessage":"agentMessage";
                        int n=pair.Value.Count(role);
                        if(refs[i]==null){
                            // A partial or commentary response may have no final reference.
                            if(n>0 && i==1)absentRefs++;
                            if(n>0 && i==2)aligned=false;
                        }else{
                            string expected;
                            if(!pair.Value.Items.TryGetValue(refs[i],out expected) || expected!=role)conflict=true;
                            // A missing referenced item was counted above, once per stable ID.
                        }
                    }
                }
                if(conflict){report.index+="；引用不一致";return "INDEX_CONFLICT";}
                if(absentTurns+absentItems+absentRefs!=0){
                    report.RecordGaps(absentTurns,absentItems,absentRefs);
                    var gaps=new List<string>();
                    if(absentTurns!=0)gaps.Add(absentTurns+" 个轮次条目");
                    if(absentItems!=0)gaps.Add(absentItems+" 条消息");
                    if(absentRefs!=0)gaps.Add(absentRefs+" 个首问引用");
                    report.index+="；缺少 "+String.Join("、",gaps);
                    if(!aligned)report.index+="；进度或末条引用也需核对";
                    return "INDEX_GAP";
                }
                if(!aligned){report.index+="；进度或末条引用待核对";return "INDEX_PARTIAL";}
                report.index+="；引用相符";
                return "MATCH";
            }
        }
    }
}
