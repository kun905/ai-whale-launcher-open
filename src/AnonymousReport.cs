// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace AIWhale {
    // Retain numbers only. No segment objects, item identifiers or public
    // properties which would extend the normal WebView diagnostic message.
    internal sealed partial class DiagnosticReport {
        internal bool ParentReadFailed;
        internal int? LocalTurns,LocalUsers,LocalReplies,LocalTools;
        internal int? ParentSegments,InheritedTurns,InheritedUsers,InheritedReplies;
        internal int? IndexTurns,IndexUsers,IndexReplies;
        internal int? MissingTurns,MissingItems,MissingRefs;

        static bool Countable(HistoryDiagnostics.Segment s){
            return !s.Uncertain && s.UnknownAt==0 && s.Unbound==0 && s.Turns.Count!=0;
        }
        internal void RecordSegments(List<HistoryDiagnostics.Segment> parts){
            var first=parts[0];
            // Omit legacy estimates and unbound response streams. A missing
            // measurement is different from a verified count of zero.
            if(Countable(first)){
                LocalTurns=first.Turns.Count;
                if(first.Users==first.UserItems)LocalUsers=first.UserItems;
                if(first.Replies==first.AgentItems)LocalReplies=first.AgentItems;
                LocalTools=first.Tools.Count;
            }
            if(parts.Count<2)return;
            ParentSegments=parts.Count-1;
            var parents=parts.Skip(1);
            if(ParentReadFailed || !parents.All(Countable))return;
            InheritedTurns=parents.Sum(s=>s.Turns.Count);
            if(parents.All(s=>s.Users==s.UserItems))InheritedUsers=parents.Sum(s=>s.UserItems);
            if(parents.All(s=>s.Replies==s.AgentItems))InheritedReplies=parents.Sum(s=>s.AgentItems);
        }
        internal void RecordIndex(int turns,int users,int replies){
            IndexTurns=turns;IndexUsers=users;IndexReplies=replies;
        }
        internal void RecordGaps(int turns,int items,int refs){
            MissingTurns=turns;MissingItems=items;MissingRefs=refs;
        }
    }

    internal static class AnonymousReport {
        // Exact, case-sensitive codes only. New or malformed status strings
        // never reach the saved text until explicitly classified here.
        static string Stage(string code,bool parent){
            switch(code){
                case "PARENT_MISSING":case "PARENT_LINK":case "PARENT_BOUNDARY":
                case "PARENT_DEPTH":case "PARENT_CYCLE":
                    return "核对父记录";
                case "RAW_AMBIGUOUS":case "RAW_EMPTY":case "RAW_TAIL":case "RAW_LIMIT":
                case "RAW_TIMEOUT":case "RAW_ACCESS":case "RAW_LOCKED":case "RAW_IO":
                case "RAW_ENCODING":case "RAW_JSON":case "RAW_PATH":case "RAW_FORMAT":
                case "RAW_INCOMPLETE":case "RAW_FIELD":case "RAW_TURN":case "RAW_ID":
                case "RAW_CONFLICT":case "RAW_ZSTD":case "RAW_HEADER":case "RAW_ORDINAL":
                case "RAW_UNSUPPORTED":case "RAW_PARTIAL":case "NO_REPLY":
                    return parent?"核对父记录":"读取原文";
                case "INDEX_UNKNOWN":case "INDEX_CUSTOM":case "INDEX_ABSENT":case "INDEX_WAL":
                case "INDEX_TIMEOUT":case "INDEX_SCHEMA":case "INDEX_CONFIG":case "INDEX_LOCKED":
                case "INDEX_ACCESS":case "INDEX_PARTIAL":case "INDEX_CONFLICT":case "INDEX_GAP":
                    return "核对索引";
                case "CHANGED":return "核对文件状态";
                case "PAGE_GAP":return "模拟分页";
                case "MATCH":return "检查完成";
                default:return null;
            }
        }

        static void Count(StringBuilder text,string label,int? count){
            if(count.HasValue && count.Value>=0)
                text.Append("\n").Append(label).Append("  ").Append(count.Value.ToString(CultureInfo.InvariantCulture));
        }

        // The preview and the saved file use the same string. Never parse
        // diagnostic prose, clipboard summaries, paths or exception messages.
        internal static string Render(DiagnosticReport report){
            if(report==null)throw new InvalidOperationException();
            string code=report.code;
            string stage=Stage(code,report.ParentReadFailed);
            var text=new StringBuilder();
            text.Append("启动器版本  ").Append(Build.Version)
                .Append("\n检查阶段  ").Append(stage??"对话检查")
                .Append("\n结果代码  ").Append(stage==null?"UNKNOWN":code);
            if(stage==null || code=="CHANGED")return text.ToString();
            Count(text,"本段轮次",report.LocalTurns);
            Count(text,"本段提问",report.LocalUsers);
            Count(text,"本段回复",report.LocalReplies);
            Count(text,"本段已识别工具调用",report.LocalTools);
            Count(text,"已核对父记录段数",report.ParentSegments);
            Count(text,"继承轮次",report.InheritedTurns);
            Count(text,"继承提问",report.InheritedUsers);
            Count(text,"继承回复",report.InheritedReplies);
            Count(text,"索引轮次",report.IndexTurns);
            Count(text,"索引提问",report.IndexUsers);
            Count(text,"索引回复",report.IndexReplies);
            Count(text,"缺少轮次条目",report.MissingTurns);
            Count(text,"缺少消息条目",report.MissingItems);
            Count(text,"缺少首问引用",report.MissingRefs);
            return text.ToString();
        }
    }
}
