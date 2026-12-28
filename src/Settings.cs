using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Syntax;

namespace AIWhale {
    internal sealed class Profile {
        public string id { get; set; }
        public string title { get; set; }
        public OfficialSummary summary {get;set;}
    }
    internal sealed class Preferences {
        public bool dark { get; set; }
        // Missing fields keep the animation and update defaults of earlier versions.
        public bool reduceMotion { get; set; }
        public bool manualUpdates { get; set; }
        public bool manualCodexUpdates {get;set;}
        public string deferredCodexVersion {get;set;}
        public long deferredCodexUntil {get;set;}
        public bool historySync { get; set; }
        public bool syncProjects { get; set; }
        public bool importOriginals { get; set; }
        public string historyFolder { get; set; }
        public string nativeSelection {get;set;}
        public Language.Pending pendingLanguage {get;set;}
        public string selected { get; set; }
        public string mode { get; set; }
        public string channel { get; set; }
        public string desktopPath { get; set; }
        // desktopPath keeps the most recent manually located program even
        // when another channel is chosen. programPath pins an explicit pick.
        public string programPath {get;set;}
        internal string PreferredProgram {
            get{return programPath??(channel=="local"?desktopPath:null);}
        }
        internal void ChooseProgram(StoreApp app){
            string priorChannel=channel,priorPath=programPath,priorLocal=desktopPath;
            channel=app.Channel;
            programPath=app.PathName;
            if(app.External)desktopPath=app.PathName;
            try{Save();}
            catch{channel=priorChannel;programPath=priorPath;desktopPath=priorLocal;throw;}
        }
        public OfficialSummary defaultSummary {get;set;}
        public List<Profile> profiles { get; set; }
        public Preferences() {
            // Older saved profiles lack this field. Explicit opt-outs survive upgrades.
            historySync=true;
            syncProjects=true;
            importOriginals=true;
            profiles=new List<Profile>();
            selected="";
            mode="direct";
        }
        internal static Preferences Load() {
            string path=IO.Data("prefs.dpapi");
            if (!File.Exists(path)) return new Preferences{dark=true,mode="relay"};
            Preferences prefs;
            try { prefs=IO.Parse<Preferences>(IO.Utf8.GetString(IO.Unprotect(path))); }
            catch(CryptographicException){
                throw new Notice("设置属于其他 Windows 用户，无法解密。请检查当前用户。");
            }
            if (prefs==null || prefs.profiles==null || prefs.profiles.Any(x=>x==null || !Regex.IsMatch(x.id??"", @"\A[a-f0-9]{32}\z"))) throw new Notice("本机设置无法读取。");
            if (!prefs.profiles.Any(x=>x.id==prefs.selected)) prefs.selected="";
            return prefs;
        }
        internal void Save() { IO.Protect(IO.Data("prefs.dpapi"), IO.Utf8.GetBytes(IO.Serialize(this))); }
        internal void SetHistorySync(bool enabled) {
            bool before=historySync;
            historySync=enabled;
            try {Save();} catch {historySync=before;throw;}
        }
        internal void SetHistorySource(bool enabled,string folder){
            bool old=importOriginals;
            var previous=historyFolder;
            importOriginals=enabled;historyFolder=folder;
            try{Save();}catch{importOriginals=old;historyFolder=previous;throw;}
        }
        internal void SetProjectSync(bool enabled){
            bool old=syncProjects;
            syncProjects=enabled;
            try{Save();}catch{syncProjects=old;throw;}
        }
        internal Profile Prepare(string name) {
            name=(name??"").Trim();
            if(name.Length==0){
                int seq=1;
                do { name="账号 "+seq++; } while(profiles.Any(x=>x.title==name));
            }
            if(name.Length==0 || name.Length>28 || name.Any(c=>char.IsControl(c)) || profiles.Count>=16)
                throw new Notice("请输入 1 至 28 个字的备注，最多添加 16 个账号。");
            if(profiles.Any(x=>x.title==name)) throw new Notice("请使用不同的账号备注。");
            return new Profile{id=Guid.NewGuid().ToString("N"),title=name};
        }
        internal void Add(Profile pending) {
            string previous=selected;
            profiles.Add(pending);
            selected=pending.id;
            try { Save(); }
            catch { profiles.Remove(pending); selected=previous;throw; }
        }
        internal void Select(string id){
            if(id==null || (id!="" && !profiles.Any(x=>x.id==id)))throw new Notice("此账号已不在列表中，请重新选择。");
            var previous=selected;
            selected=id;
            try{Save();}catch{selected=previous;throw;}
        }
        internal void Remember(OfficialSummary summary){
            var item=profiles.FirstOrDefault(x=>x.id==selected);
            var previous=item==null?defaultSummary:item.summary;
            if(IO.Serialize(previous)==IO.Serialize(summary))return;
            if(item==null)defaultSummary=summary;else item.summary=summary;
            try{Save();}catch{
                if(item==null)defaultSummary=previous;else item.summary=previous;
                throw;
            }
        }
        internal void Rename(string id,string name) {
            var item=profiles.FirstOrDefault(x=>x.id==id);
            name=(name??"").Trim();
            if(item==null || name.Length==0 || name.Length>28 || name.Any(c=>char.IsControl(c)) ||
                profiles.Any(x=>x!=item && x.title==name))throw new Notice("请输入 1 至 28 个字的不同备注。");
            item.title=name;
            Save();
        }
        internal void Remove(string id) {
            profiles.RemoveAll(x=>x.id==id);
            if(selected==id)selected="";
            Save();
        }
        internal static string ProfileHome(string id) {
            if(!Regex.IsMatch(id??"", @"\A[a-f0-9]{32}\z"))throw new Notice("账号目录无效，请重新选择。");
            return IO.Data(Path.Combine("Profiles",id));
        }
        internal string SelectedHome() {
            if(String.IsNullOrEmpty(selected))return IO.Data("Official");
            if(!profiles.Any(x=>x.id==selected))throw new Notice("账号目录无效，请重新选择。");
            return ProfileHome(selected);
        }
        internal string ActiveHome() {
            return mode=="relay"?IO.Data("Relay"):SelectedHome();
        }
    }

    // Manage two exact, delimited TOML additions. Keep the user's bytes,
    // including comments, BOM, newlines and edits outside the owned additions.
    internal sealed partial class Provider {
        internal const string Id="ai-whale";
        internal const string SharedId="whale1";
        internal const string Start="# >>> AI Whale launcher / provider v1";
        internal const string End="# <<< AI Whale launcher / provider v1";
        internal const string SelectStart="# >>> AI Whale launcher / selection v1";
        internal const string SelectEnd="# <<< AI Whale launcher / selection v1";
        internal readonly string Home,FileName;
        internal static string DefaultHome() {
            var home=Environment.GetEnvironmentVariable("CODEX_HOME");
            if(string.IsNullOrWhiteSpace(home)) home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
            if(!Path.IsPathRooted(home) || home.StartsWith(@"\\"))throw new Notice("请先确认 CODEX_HOME 是本机完整目录。");
            return Path.GetFullPath(home);
        }
        internal Provider(string home){Home=home;FileName=Path.Combine(home,"config.toml");}
        internal static string LegacyState(){
            try { return new Provider(DefaultHome()).State(); }
            catch { return "external"; }
        }
        internal static void CheckDirectory(string home){
            if(HistorySources.IsShared(home)){
                var exact=HistorySources.Normalize(home);
                if(exact==null)throw new Notice("请选择与启动器目录分开的本机 Codex 目录。");
                HistorySources.CheckDirectory(exact,exact);
                return;
            }
            string root=Path.GetFullPath(IO.Root).TrimEnd('\\')+"\\";
            if(!Path.GetFullPath(home).StartsWith(root,StringComparison.OrdinalIgnoreCase))
                throw new Notice("启动器目录无效。");
            for(var d=new DirectoryInfo(home);d!=null;d=d.Parent){
                if(d.Exists && (d.Attributes&FileAttributes.ReparsePoint)!=0)
                    throw new Notice("启动器配置目录是链接，请更换本机目录。");
                if(String.Equals(d.FullName,IO.Root,StringComparison.OrdinalIgnoreCase))break;
            }
        }
        internal static void PrepareHome(string home,bool relay){
            CheckDirectory(home);
            Directory.CreateDirectory(home);
            var cfg=new Provider(home);
            if(relay) cfg.Set(true);
            else if(cfg.State()!="direct") throw new Notice("该独立账号的配置已更改。请添加新的官方账号，原配置已保留。");
        }
        internal static void PrepareTools(string home,bool relay){
            CheckDirectory(home);
            Directory.CreateDirectory(home);
            var cfg=new Provider(home);
            var state=cfg.State();
            if(relay && state=="external" && cfg.RelayHome){
                StoreApp.RequireClosed();
                cfg.Set(true);state=cfg.State();
            }
            if(state!="direct" && !(relay && state=="relay"))
                throw new Notice("当前目录含其他提供商配置，已停止写入。");
        }
        internal static string HelperPath { get { return IO.Data("WhaleAuth.exe"); } }
        internal static void InstallHelper(){
            var bytes=Embedded.Read("auth");
            if(File.Exists(HelperPath) && IO.HashFile(HelperPath)==IO.Hash(bytes))return;
            IO.Write(HelperPath,bytes);
        }
        internal static string Block(string providerId=Id){
            // Basic TOML strings escape backslashes and double quotes.
            var path=HelperPath.Replace("\\","\\\\").Replace("\"","\\\"");
            return Start+"\n[model_providers."+providerId+"]\nname = \"AI Whale\"\nbase_url = \""+Net.Site+"/v1\"\nwire_api = \"responses\"\nsupports_websockets = false\n\n[model_providers."+providerId+".auth]\ncommand = \""+path+"\"\nargs = [\"provider-token\"]\ntimeout_ms = 15000\nrefresh_interval_ms = 240000\n"+End;
        }
        internal byte[] Read(){
            if(!File.Exists(FileName))return new byte[0];
            if(new FileInfo(FileName).Length>4096*1024)throw new Notice("Codex 配置文件过大，请在客户端确认。");
            if((File.GetAttributes(FileName)&FileAttributes.ReparsePoint)!=0)throw new Notice("Codex 配置是链接，已保留原设置。");
            return File.ReadAllBytes(FileName);
        }
        internal static TomlTable Parse(string text) {
            try { return Toml.ToModel(text.TrimStart('\uFEFF')); }
            catch(Exception){throw new Notice("无法解析当前 config.toml，已保留原设置。请检查 TOML 语法。");}
        }
        internal static string Value(TomlTable t,string key){
            object v;
            return t!=null && t.TryGetValue(key,out v)?v as string:null;
        }
        internal static TomlTable Table(TomlTable t,string key){
            object v;
            return t!=null && t.TryGetValue(key,out v)?v as TomlTable:null;
        }
        internal static void VerifyOfficial(TomlTable t){
            var name=Value(t,"model_provider");
            var providers=Table(t,"model_providers");
            if((t.ContainsKey("model_provider") && name!="openai") || t.ContainsKey("openai_base_url") ||
                t.ContainsKey("chatgpt_base_url") || t.ContainsKey("profile") || t.ContainsKey("forced_login_method") && Value(t,"forced_login_method")!="chatgpt" ||
                (providers!=null && (providers.ContainsKey(Id) || providers.ContainsKey("openai"))))
                throw new Notice("此独立目录的提供商配置已被更改，已保留原设置。");
        }
        const string SelectLine="model_provider = \"ai-whale\"";
        const string Preserved="# AI Whale preserved: ";
        internal static string Restore(string text) {
            var parsed=Parse(text);
            if(!text.Contains(Start) && !text.Contains(SelectStart)) {VerifyOfficial(parsed);return text;}
            var conflict=new Notice("启动器写入的配置已被改动，已停止覆盖。请检查 config.toml 中 AI Whale 标记。");
            int index=text.IndexOf("\n"+Block(),StringComparison.Ordinal);
            if(index<0 || Value(parsed,"model_provider")!=Id)throw conflict;
            string line=text.Substring(index+1+Block().Length);
            if(!line.StartsWith("\n",StringComparison.Ordinal))throw conflict;
            string rest=text.Substring(0,index)+line.Substring(1);
            int at=rest.IndexOf(SelectStart+"\n"+SelectLine+"\n",StringComparison.Ordinal);
            int end=rest.IndexOf(SelectEnd+"\n",StringComparison.Ordinal);
            if(at<0 || end<=at)throw conflict;
            var mark=rest.Substring(at,end-at);
            var init=SelectStart+"\n"+SelectLine+"\n";
            var extra=mark.Substring(init.Length);
            string original="";
            if(extra!=""){
                if(!extra.StartsWith(Preserved,StringComparison.Ordinal) || !extra.EndsWith("\n",StringComparison.Ordinal)) throw conflict;
                original=IO.Utf8.GetString(Convert.FromBase64String(extra.Substring(Preserved.Length).TrimEnd('\n')));
                if(!IsOpenAiLine(original))throw conflict;
            }
            string restored=rest.Substring(0,at)+original+rest.Substring(end+SelectEnd.Length+1);
            if(restored.Contains(Start)||restored.Contains(SelectStart))throw conflict;
            VerifyOfficial(Parse(restored));
            return restored;
        }
        static bool IsOpenAiLine(string s) {
            return Regex.IsMatch(s,@"\A[ \t]*model_provider[ \t]*=[ \t]*(?:""openai""|'openai')[ \t]*(?:#[^\r\n]*)?(?:\r?\n)?\z");
        }
        internal static string Enable(string text){
            text=Restore(text);
            var root=Parse(text);
            var select=SelectStart+"\n"+SelectLine+"\n";
            if(root.ContainsKey("model_provider")){
                var match=Regex.Match(text,@"(?m)^[ \t]*model_provider[ \t]*=[^\r\n]*(?:\r?\n|\z)");
                if(!match.Success || !IsOpenAiLine(match.Value))throw new Notice("请在 Codex 配置中确认 model_provider 的位置。");
                select+=Preserved+Convert.ToBase64String(IO.Utf8.GetBytes(match.Value))+"\n"+SelectEnd+"\n";
                text=text.Substring(0,match.Index)+select+text.Substring(match.Index+match.Length);
            } else {
                int pos=text.StartsWith("\uFEFF",StringComparison.Ordinal)?1:0;
                text=text.Insert(pos,select+SelectEnd+"\n");
            }
            text+="\n"+Block()+"\n";
            var updated=Parse(text);
            var table=Table(Table(updated,"model_providers"),Id);
            if(Value(updated,"model_provider")!=Id || Value(table,"base_url")!=Net.Site+"/v1" || Value(Table(table,"auth"),"command")!=HelperPath)
                throw new Notice("新配置校验失败，原有设置未改动。");
            return text;
        }
        internal string State(){
            try {
                var text=IO.Utf8.GetString(Read());
                if(HistorySources.IsShared(Home))return SharedMode(text);
                Restore(text);
                return text.Contains(SelectStart)?"relay":"direct";
            } catch(Exception){return "external";}
        }
        bool RelayHome {
            get {return String.Equals(Path.GetFullPath(Home).TrimEnd('\\'),Path.GetFullPath(IO.Data("Relay")),StringComparison.OrdinalIgnoreCase);}
        }
        // An explicit in-app action, only offered after automatic repair failed.
        // Retain an encrypted snapshot even if Codex rewrites the new settings.
        static string RecoveryFile {get{return IO.Data("relay-recovery.dpapi");}}
        internal static bool CanUndo {get{return File.Exists(RecoveryFile);}}
        sealed class Recovery {
            public string before {get;set;}
            public string after {get;set;}
        }
        internal void Rebuild(string confirmed){
            CheckDirectory(Home);
            if(!RelayHome || String.IsNullOrEmpty(confirmed) || State()!="external")
                throw new Notice("没有需要重建的中转配置。");
            var input=Read();
            if(IO.Hash(input)!=confirmed)throw new Notice("设置已变化，请重新启动并检查。");
            var next=IO.Utf8.GetBytes(Enable(""));
            InstallHelper();
            var backup=IO.Data("relay-snapshot-"+IO.Hash(input)+".dpapi");
            IO.Protect(backup,input);
            if(!IO.Unprotect(backup).SequenceEqual(input))throw new Notice("备份未通过校验，已取消重建。");
            var record=new Recovery{before=IO.Hash(input),after=IO.Hash(next)};
            IO.Protect(RecoveryFile,IO.Utf8.GetBytes(IO.Serialize(record)));
            IO.Write(FileName,next,input);
        }
        internal void UndoRebuild(){
            CheckDirectory(Home);
            if(!RelayHome || !CanUndo)throw new Notice("未找到中转配置备份。");
            var record=IO.Parse<Recovery>(IO.Utf8.GetString(IO.Unprotect(RecoveryFile)));
            if(record==null || !Regex.IsMatch(record.before??"",@"\A[0-9a-f]{64}\z"))
                throw new Notice("中转配置备份异常。");
            var current=Read();
            if(IO.Hash(current)!=record.after)throw new Notice("重建后配置已变化，为避免覆盖，已保留备份和当前文件。");
            var original=IO.Unprotect(IO.Data("relay-snapshot-"+record.before+".dpapi"));
            if(IO.Hash(original)!=record.before)throw new Notice("备份未通过校验，未修改当前文件。");
            IO.Write(FileName,original,current);
            File.Delete(RecoveryFile);
        }
        static string KeyText(BareKeyOrStringValueSyntax part){
            var literal=part as StringValueSyntax;
            return literal==null?part.ToString().Trim():literal.Value;
        }
        static string[] KeyParts(KeySyntax name){
            var parts=new List<string>{KeyText(name.Key)};
            foreach(var part in name.DotKeys)parts.Add(KeyText(part.Key));
            return parts.ToArray();
        }
        static bool OwnedKey(string[] path,string owned=Id){
            return (path.Length==1 && path[0]=="model_provider") ||
                (path.Length>=2 && path[0]=="model_providers" && path[1]==owned);
        }
        static void StripMarkers(SyntaxNode node){
            if(node==null)return;
            foreach(var list in new[]{node.LeadingTrivia,node.TrailingTrivia}){
                if(list==null)continue;
                list.RemoveAll(t=>{
                    string comment=(t.Text??"").Trim();
                    return comment==Start || comment==End || comment==SelectStart || comment==SelectEnd ||
                        comment.StartsWith(Preserved,StringComparison.Ordinal);
                });
            }
            for(int i=0;i<node.ChildrenCount;i++)StripMarkers(node.GetChild(i));
        }
        static bool SameSettings(object a,object b){
            if(a==null || b==null || a.GetType()!=b.GetType())return Object.Equals(a,b);
            var table=a as TomlTable;
            if(table!=null){
                var other=(TomlTable)b;
                return table.Count==other.Count && table.All(x=>other.ContainsKey(x.Key) && SameSettings(x.Value,other[x.Key]));
            }
            if(!(a is string) && a is System.Collections.IEnumerable){
                var first=((System.Collections.IEnumerable)a).Cast<object>().ToArray();
                var second=((System.Collections.IEnumerable)b).Cast<object>().ToArray();
                return first.Length==second.Length && first.Select((x,i)=>SameSettings(x,second[i])).All(x=>x);
            }
            return a.Equals(b);
        }
        // A closed, inactive relay profile is never launched or repaired
        // during a read-only scan. Accept harmless desktop formatting changes
        // only when the parsed relay definition is still exactly ours.
        internal bool IsRelaySource(string text){
            if(!RelayHome)return false;
            var settings=Parse(text);
            var expected=Table(Table(Parse(Block()),"model_providers"),Id);
            if(Value(settings,"model_provider")!=Id ||
                !SameSettings(Table(Table(settings,"model_providers"),Id),expected))return false;
            VerifyOfficial(Parse(RepairManaged(text)));
            return true;
        }
        // Codex can move the trailing marker past [desktop], [projects] and
        // other user tables. Do not remove text between markers. Only replace
        // the private relay provider and its selector, identified by TOML keys.
        static string RepairManaged(string text,string owned=Id){
            bool bom=text.StartsWith("\uFEFF",StringComparison.Ordinal);
            var raw=text.TrimStart('\uFEFF');
            var expected=Parse(raw);
            expected.Remove("model_provider");
            var providers=Table(expected,"model_providers");
            if(providers!=null)providers.Remove(owned);
            var doc=Toml.Parse(raw);
            for(int i=doc.KeyValues.ChildrenCount-1;i>=0;i--){
                var item=(KeyValueSyntax)doc.KeyValues.GetChild(i);
                if(OwnedKey(KeyParts(item.Key),owned))doc.KeyValues.RemoveChildAt(i);
            }
            for(int i=doc.Tables.ChildrenCount-1;i>=0;i--){
                var table=(TableSyntaxBase)doc.Tables.GetChild(i);
                var parts=KeyParts(table.Name);
                if(OwnedKey(parts,owned)){doc.Tables.RemoveChildAt(i);continue;}
                if(parts.Length!=1 || parts[0]!="model_providers")continue;
                for(int j=table.Items.ChildrenCount-1;j>=0;j--){
                    var field=(KeyValueSyntax)table.Items.GetChild(j);
                    if(KeyParts(field.Key)[0]==owned)table.Items.RemoveChildAt(j);
                }
            }
            StripMarkers(doc);
            string plain=(bom?"\uFEFF":"")+doc.ToString();
            var actual=Parse(plain);
            if(providers!=null && providers.Count==0 && !actual.ContainsKey("model_providers"))
                expected.Remove("model_providers");
            // Compare all remaining settings before updating the registered
            // helper. A malformed or ambiguous document is never replaced.
            if(!SameSettings(actual,expected))
                throw new Notice("无法保留现有 Codex 设置，未更改文件。请检查中转账号的 config.toml。");
            return plain;
        }
        internal void Set(bool relay) {
            if(Directory.Exists(Home) && (File.GetAttributes(Home)&FileAttributes.ReparsePoint)!=0)
                throw new Notice("配置目录是链接，已保留原设置。");
            byte[] before=Read();
            string text=IO.Utf8.GetString(before);
            // Only remove our own settings. Third-party providers are left intact.
            string after;
            bool repaired=false;
            try{after=relay?Enable(text):Restore(text);}
            catch(Notice){
                if(!relay || !RelayHome)throw;
                CheckDirectory(Home);
                text=RepairManaged(text);
                after=Enable(text);
                repaired=true;
            }
            if(relay)InstallHelper();
            if(after==text)return;
            if(relay && Restore(after)!=Restore(text))throw new Notice("未通过配置恢复检查。");
            var next=IO.Utf8.GetBytes(after);
            if(repaired)IO.Protect(IO.Data("relay-before-repair.dpapi"),before);
            IO.Protect(IO.Data("config-before-"+IO.Hash(IO.Utf8.GetBytes(Home)).Substring(0,10)+".dpapi"),before);
            IO.Write(FileName,next,before);
            if(!Read().SequenceEqual(next))throw new Notice("其他进程修改了配置，请关闭 Codex 并重新检查。");
        }
    }
}
