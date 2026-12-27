// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AIWhale {
    // The browser receives only display metadata and ephemeral handles.
    // Neither a stale click nor a fabricated input can submit a path to run.
    internal sealed class ProgramChoices {
        readonly Dictionary<string,Installation> handles=new Dictionary<string,Installation>();
        readonly List<Installation> items;
        internal Installation Active {get;private set;}
        internal bool Required {get;private set;}
        internal bool AnyValid {get{return items.Any(item=>item.Valid);}}
        internal IEnumerable<Installation> Verified {get{return items.Where(item=>item.Valid);}}
        internal string Stamp {get;private set;}
        internal ProgramChoices(IEnumerable<Installation> found,Installation fallback,string channel,string path){
            items=found.ToList();
            foreach(var item in items)handles.Add(Guid.NewGuid().ToString("N"),item);
            Stamp=String.Join("\n",items.Select(item=>String.Join("|",item.Channel,item.PathName,
                item.Version,item.ValidatedStamp,item.Issue)));
            var preferred=items.Where(x=>x.Valid && x.Channel==channel);
            if(!String.IsNullOrEmpty(path))
                preferred=preferred.Where(x=>SamePath(x.PathName,path));
            Active=preferred.FirstOrDefault();
            Required=Active==null && (!String.IsNullOrEmpty(path) || !String.IsNullOrEmpty(channel));
            if(!Required && Active==null && fallback!=null && fallback.Valid && items.Contains(fallback))Active=fallback;
        }
        static bool SamePath(string a,string b){
            return !String.IsNullOrWhiteSpace(a) && String.Equals(a,b,StringComparison.OrdinalIgnoreCase);
        }
        internal Installation Find(string key){
            Installation result;
            if(String.IsNullOrEmpty(key) || !handles.TryGetValue(key,out result))
                throw new Notice("程序列表已更新，请重新选择。");
            return result;
        }
        internal Installation ForChannel(string channel){
            return items.FirstOrDefault(i=>i.Valid && i.Channel==channel);
        }
        internal StoreApp ProgramFor(string channel){
            var item=Active!=null && Active.Channel==channel?Active:ForChannel(channel);
            return item==null?new StoreApp():item.App;
        }
        internal static void Verify(Installation item){
            if(item==null)throw new Notice("尚未检测到可用的这个版本，请重新检测。");
            if(!item.Valid)throw new Notice(String.IsNullOrEmpty(item.Issue)?"此程序无法使用。":item.Issue);
            if(String.IsNullOrEmpty(item.ValidatedStamp) || item.App.Stamp()!=item.ValidatedStamp)
                throw new Notice("程序文件已变化，请重新检测后再选择。");
        }
        internal Installation Match(Installation selected){
            Verify(selected);
            return items.FirstOrDefault(i=>i.Valid && SamePath(i.PathName,selected.PathName))??selected;
        }
        internal void Choose(Installation picked,Preferences prefs){
            Verify(picked);
            prefs.ChooseProgram(picked.App);
            if(!items.Contains(picked)){
                // A formerly missing manually located app may now be valid.
                foreach(var key in handles.Where(pair=>SamePath(pair.Value.PathName,picked.PathName)).Select(p=>p.Key).ToArray()){
                    items.Remove(handles[key]);handles.Remove(key);
                }
                handles.Add(Guid.NewGuid().ToString("N"),picked);
                items.Add(picked);
            }
            Active=picked;Required=false;
        }
        internal string Issue {
            get{
                if(Active!=null)return "";
                if(Required && AnyValid)return "上次选择的 Codex 不可用，请从本机程序中选择一个可用版本。";
                var invalid=items.FirstOrDefault(i=>!i.Valid && !String.IsNullOrEmpty(i.Issue));
                return invalid==null?"":invalid.Issue;
            }
        }
        internal object[] View(){
            return handles.Select(pair=>{
                var item=pair.Value;
                return (object)new {key=pair.Key,channel=item.Channel,version=item.Version,
                    name=item.Valid?Path.GetFileName(item.App.PathName):"Codex",issue=item.Issue??"",
                    active=item==Active,preferred=Required?item.Preferred:item==Active,
                    hasPath=!String.IsNullOrWhiteSpace(item.PathName)};
            }).ToArray();
        }
    }
}
