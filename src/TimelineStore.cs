// SPDX-License-Identifier: AGPL-3.0-only
// AI Whale contributors, 2026-12-19. Inspired by the cross-checks and
// non-destructive insert strategy in BigPizzaV3/CodexPlusPlus eea63e0
// crates/codex-plus-data/src/session_index_repair.rs.
// Input is an official CLI's private rebuild of a verified local copy.
// Never attach the user's original DB, copy another thread, or replace
// existing message JSON. Only fill missing rows and advance checked cursors.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace AIWhale {
    internal sealed partial class ProjectReader {
        internal const string HistoryDatabase="thread_history_1.sqlite";
        const string Turns="thread_id,turn_id,rollout_ordinal,status,error_json,started_at,completed_at,duration_ms,"+
            "first_user_item_id,final_agent_item_id,rollout_byte_offset,rollout_end_ordinal,rollout_end_byte_offset,root_turn_id,client_turn_id";
        const string Items="thread_id,turn_id,item_id,rollout_ordinal,created_at_ms,item_json,item_type,updated_at_ordinal,started_at_ms,completed_at_ms";
        const string Projection="thread_id,next_rollout_byte_offset,next_rollout_ordinal,items_revision,items_revision_byte_offset";
        static string CheckedStore(string folder,string sharedRoot=null){
            string file=Path.Combine(folder,HistoryDatabase);
            foreach(var ext in new[]{"","-shm","-wal","-journal"}){
                string path=file+ext;
                HistoryFile.ValidatePath(path,sharedRoot);
                if(ext=="" || File.Exists(path))using(var f=HistoryFile.Open(path,false,sharedRoot)){
                    if(ext=="-journal" && f.Length!=0)throw new IOException();
                }
            }
            return file;
        }
        internal static ProjectReader OpenHistory(string home,bool write,CancellationToken cancel,bool legacyImport=false){
            if(legacyImport){
                if(home!=HistorySources.SharedHome())throw new InvalidDataException();
            }else ProjectSidebar.CheckTarget(home);
            string path=CheckedStore(home,legacyImport?home:null);
            var store=new ProjectReader(cancel);
            try{
                if(sqlite3_open_v2(IO.Utf8.GetBytes(path+"\0"),out store.db,
                    (write?ReadWrite:ReadOnly)|PrivateCache|UriFlag,IntPtr.Zero)!=0)throw new IOException();
                sqlite3_limit(store.db,0,80*1024*1024);
                store.Read("PRAGMA trusted_schema=OFF",0,0,null);
                store.Read("PRAGMA temp_store=MEMORY",0,0,null);
                if(!write)store.Read("PRAGMA query_only=ON",0,0,null);
                store.CheckHistorySchema("main");
                return store;
            }catch{store.Dispose();throw;}
        }
        void CheckHistorySchema(string schema){
            if(schema!="main" && schema!="rebuilt")throw new InvalidDataException();
            // Known v1 layout only. The native realtime cleanup trigger fires
            // on DELETE; this transaction never deletes or replaces a row.
            Read("SELECT name,sql FROM "+schema+".sqlite_master WHERE type='trigger' AND "+
                "lower(tbl_name) IN ('thread_items','thread_turns','thread_history_projection_state')",2,1,row=>{
                    string known="CREATE TRIGGER thread_realtime_items_projection_cleanup AFTER DELETE ON "+
                        "thread_history_projection_state BEGIN DELETE FROM thread_realtime_items WHERE thread_id = OLD.thread_id; END";
                    if(row[0]!="thread_realtime_items_projection_cleanup" ||
                       System.Text.RegularExpressions.Regex.Replace(row[1]??"",@"\s+"," ").Trim()!=known)
                        throw new InvalidDataException();
                });
            CheckColumns(schema,"thread_turns",Turns);
            CheckColumns(schema,"thread_items",Items);
            CheckColumns(schema,"thread_history_projection_state",Projection);
        }
        void CheckColumns(string schema,string table,string expected){
            var names=new List<string>();
            Read("SELECT name FROM "+schema+".sqlite_master WHERE type='table' AND name=? AND lower(sql) LIKE 'create table%'",
                1,1,row=>names.Add(row[0]),table);
            if(names.Count!=1)throw new InvalidDataException();
            names.Clear();
            Read("PRAGMA "+schema+".table_info("+table+")",6,32,row=>names.Add(row[1]));
            if(String.Join(",",names)!=expected)throw new InvalidDataException();
        }
        internal void AttachRebuilt(TimelineWorkspace workspace){
            TimelineWorkspace.CheckRoot(workspace.Root);
            string path=CheckedStore(workspace.Root);
            string uri=new Uri(Path.GetFullPath(path)).AbsoluteUri+"?mode=ro";
            Read("ATTACH DATABASE ? AS rebuilt",0,0,null,uri);
            CheckHistorySchema("rebuilt");
        }
        bool Covers(HistoryFile file,bool scratch,long size){
            string schema=scratch?"rebuilt.":"main.";
            var shape=file.Shape;
            bool complete=false;
            Read("SELECT next_rollout_byte_offset,next_rollout_ordinal,"+
                "(SELECT COUNT(*) FROM "+schema+"thread_turns WHERE thread_id=?1),"+
                "(SELECT COUNT(*) FROM "+schema+"thread_items WHERE thread_id=?1 AND item_type='userMessage'),"+
                "(SELECT COUNT(*) FROM "+schema+"thread_items WHERE thread_id=?1 AND item_type='agentMessage') "+
                "FROM "+schema+"thread_history_projection_state WHERE thread_id=?1",5,1,row=>{
                    long pos=Int64.Parse(row[0]),next=Int64.Parse(row[1]);
                    complete=pos==size && (scratch?next>=shape.ordinal:next==shape.ordinal) &&
                        Int32.Parse(row[2])>=shape.turns && Int32.Parse(row[3])>=shape.users &&
                        Int32.Parse(row[4])>=shape.answers;
                },file.Id);
            return complete;
        }
        internal bool Covered(HistoryFile file){
            return Covers(file,false,file.Shape.bytes);
        }
        internal void FillTimeline(HistoryFile file,long scratchBytes,Action check){
            if(!file.Target || file.ReadOnlyRoot!=null || !HistorySync.ValidId(file.Id))throw new InvalidDataException();
            string id=file.Id;
            string size=file.Shape.bytes.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string next=file.Shape.ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Read("BEGIN IMMEDIATE",0,0,null);
            try{
                CheckHistorySchema("main");
                CheckHistorySchema("rebuilt");
                if(!Covers(file,true,scratchBytes))throw new InvalidDataException();
                // Refuse stale, conflicting or unrelated indexes. Our offline
                // suffix may only contain settings, never turns or messages.
                Read("SELECT 1 FROM rebuilt.thread_turns WHERE thread_id=?1 AND (rollout_ordinal>=CAST(?2 AS INTEGER) "+
                     "OR rollout_byte_offset>=CAST(?3 AS INTEGER) OR rollout_end_byte_offset>CAST(?3 AS INTEGER)) LIMIT 1",
                     1,0,null,id,next,size);
                Read("SELECT 1 FROM rebuilt.thread_items i WHERE thread_id=?1 AND (rollout_ordinal>=CAST(?2 AS INTEGER) "+
                     "OR NOT EXISTS(SELECT 1 FROM rebuilt.thread_turns t WHERE t.thread_id=?1 AND t.turn_id=i.turn_id)) LIMIT 1",
                     1,0,null,id,next);
                Read("SELECT 1 FROM main.thread_history_projection_state WHERE thread_id=?1 AND "+
                     "(next_rollout_byte_offset>CAST(?2 AS INTEGER) OR next_rollout_ordinal>CAST(?3 AS INTEGER)) LIMIT 1",1,0,null,id,size,next);
                Read("SELECT 1 FROM main.thread_turns t WHERE thread_id=?1 AND NOT EXISTS "+
                     "(SELECT 1 FROM rebuilt.thread_turns r WHERE r.thread_id=?1 AND r.turn_id=t.turn_id "+
                     "AND r.rollout_ordinal=t.rollout_ordinal) LIMIT 1",1,0,null,id);
                Read("SELECT 1 FROM main.thread_items i WHERE thread_id=?1 AND NOT EXISTS "+
                     "(SELECT 1 FROM rebuilt.thread_items r WHERE r.thread_id=?1 AND r.turn_id=i.turn_id "+
                     "AND r.item_id=i.item_id AND r.rollout_ordinal=i.rollout_ordinal AND r.item_type=i.item_type) LIMIT 1",1,0,null,id);
                Read("INSERT INTO main.thread_turns("+Turns+") SELECT "+Turns+" FROM rebuilt.thread_turns r WHERE thread_id=?1 "+
                     "AND NOT EXISTS(SELECT 1 FROM main.thread_turns t WHERE t.thread_id=?1 AND t.turn_id=r.turn_id)",0,0,null,id);
                Read("INSERT INTO main.thread_items("+Items+") SELECT "+Items+" FROM rebuilt.thread_items r WHERE thread_id=?1 "+
                     "AND NOT EXISTS(SELECT 1 FROM main.thread_items i WHERE i.thread_id=?1 AND i.turn_id=r.turn_id "+
                     "AND i.item_id=r.item_id)",0,0,null,id);
                Read("INSERT INTO main.thread_history_projection_state("+Projection+") "+
                     "SELECT thread_id,CAST(?2 AS INTEGER),CAST(?3 AS INTEGER),items_revision,CAST(?2 AS INTEGER) "+
                     "FROM rebuilt.thread_history_projection_state WHERE thread_id=?1 "+
                     "ON CONFLICT(thread_id) DO UPDATE SET next_rollout_byte_offset=excluded.next_rollout_byte_offset,"+
                     "next_rollout_ordinal=excluded.next_rollout_ordinal,items_revision=excluded.items_revision,"+
                     "items_revision_byte_offset=excluded.items_revision_byte_offset",0,0,null,id,size,next);
                if(sqlite3_changes(db)!=1 || !Covered(file))throw new InvalidDataException();
                check();
                file.CheckUnchanged();
                Read("COMMIT",0,0,null);
            }catch{
                // Cancellation also closes this handle; SQLite rolls back any
                // still-open transaction on close without committing it.
                if(!token.IsCancellationRequested)Read("ROLLBACK",0,0,null);
                throw;
            }
        }
    }
}
