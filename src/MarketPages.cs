// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    // The bundled CLI lists a single snapshot, without a cursor argument.
    // Only the UI pages through it. Never upgrade from a partial snapshot.
    internal static class MarketPages {
        internal const int Limit=2048;
        internal static string Read(Stream stream,bool errors){
            byte[] bytes=Net.Read(stream,errors?128*1024:2*1024*1024);
            return (errors?Encoding.UTF8:IO.Utf8).GetString(bytes).TrimStart('\uFEFF');
        }
        internal static bool MissingManifest(int exitCode,string output,string errors){
            // A broken catalog prevents the CLI from listing *any* sources.
            // Allow a local diagnosis only for this specific failure.
            return exitCode==1 && String.IsNullOrWhiteSpace(output) &&
                Regex.IsMatch(errors,@"(?m)^Error: failed to load marketplace\(s\):\r?$");
        }
        internal static void ConfirmUpgrade(string text,string home,string name,bool wasPresent){
            try{
                var result=(JObject)ProjectSource.Parse(text);
                var selected=result["selectedMarketplaces"] as JArray;
                var roots=result["upgradedRoots"] as JArray;
                var errors=result["errors"] as JArray;
                if(result.Count==3 && selected!=null && selected.Count==1 && selected[0].Type==JTokenType.String &&
                    (string)selected[0]==name && errors!=null && errors.Count==0 && roots!=null){
                    // No new commit: both supported CLIs report upgradedRoots=[].
                    string root=roots.Count==1 && roots[0].Type==JTokenType.String?(string)roots[0]:
                        roots.Count==0 && wasPresent?Path.Combine(home,".tmp","marketplaces",name):null;
                    if(root!=null && CuratedMarket.GitTarget(home,name,root) && CuratedMarket.HasManifest(root))return;
                }
            }catch(Exception){}
            throw new Notice("无法确认 Git 市场刷新结果，请重新检测并核对来源。");
        }
        static bool Complete(JProperty field,int count){
            var value=field.Value;
            switch(field.Name){
                case "marketplaces":return true;
                case "total":return value.Type==JTokenType.Integer && (long)value==count;
                case "hasMore":case "has_more":
                    return value.Type==JTokenType.Boolean && !(bool)value;
                case "nextCursor":case "next_cursor":case "nextPageToken":case "next_page_token":
                    return value.Type==JTokenType.Null || value.Type==JTokenType.String && (string)value=="";
                default:return false;
            }
        }
        static string Text(JObject row,string key){
            var value=row[key];
            if(value==null || value.Type!=JTokenType.String || String.IsNullOrWhiteSpace((string)value) ||
                ((string)value).Length>4096 || ((string)value).Any(Char.IsControl))throw new InvalidDataException();
            return (string)value;
        }
        internal static MarketEntry[] Parse(string text){
            try{
                var document=ProjectSource.Parse(text) as JObject;
                var rows=document==null?null:document["marketplaces"] as JArray;
                if(rows==null)throw new InvalidDataException();
                if(rows.Count>Limit || document.Properties().Any(p=>!Complete(p,rows.Count)))
                    throw new Notice("插件市场列表不完整或超出限制，已停止操作。请更新 Codex 后重新检测。");
                var entries=new List<MarketEntry>();
                var seen=new Dictionary<string,JObject>(StringComparer.OrdinalIgnoreCase);
                foreach(JObject row in rows){
                    var name=Text(row,"name");
                    if(!Regex.IsMatch(name,@"\A[A-Za-z0-9_-]{1,255}\z"))throw new InvalidDataException();
                    JObject previous;
                    if(seen.TryGetValue(name,out previous)){
                        if(JToken.DeepEquals(row,previous))continue;
                        throw new Notice("检测到同名插件市场的来源不一致，已停止操作。请检查 Codex 配置。");
                    }
                    seen.Add(name,row);
                    var item=new MarketEntry{name=name,root=Text(row,"root")};
                    var source=row["marketplaceSource"];
                    if(source!=null && source.Type!=JTokenType.Null){
                        item.sourceType=Text((JObject)source,"sourceType");
                        if(item.sourceType=="git")item.source=Text((JObject)source,"source");
                    }
                    entries.Add(item);
                }
                return entries.ToArray();
            }catch(Notice){throw;}
            catch(Exception){throw new Notice("Codex 返回的插件市场列表有误，已停止操作。请重新检测。");}
        }
    }
}
