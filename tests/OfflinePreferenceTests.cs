// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Threading;

namespace AIWhale {
    internal static partial class Suite {
        static void OfflinePreferenceTests(StoreApp desktop){
            string home=IO.Data("offline-preference"),other=IO.Data("offline-other");
            Provider.PrepareTools(home,false);
            Provider.PrepareTools(other,false);
            var config=new Provider(home);
            string manual="# original\n[desktop]\nlocaleOverride = \"zh-CN\"\nother = true\n";
            string original=manual.Replace("zh-CN","en-US");
            string cli=desktop.CLI;
            string missing=Path.Combine(home,"missing-cli.exe");
            IO.Write(config.FileName,IO.Utf8.GetBytes(manual));
            IO.Write(new Provider(other).FileName,IO.Utf8.GetBytes(manual));
            var prefs=Preferences.Load();
            Test(Language.Status(home).chinese && !Language.Status(home).offline &&
                Language.Status(home).result==null,"manual Chinese does not opt into offline support");

            Language.Queue(prefs,home,true,true);
            prefs=Preferences.Load();
            string record=IO.Data(prefs.pendingLanguage.homeKey);
            Test(Language.Status(home,prefs).pending=="offline" && !Language.Status(home,prefs).offline &&
                Language.Queued(prefs,other)==null && !Language.ApplyPending(missing,other,prefs.pendingLanguage) &&
                !File.Exists(record),"queued offline intent is private to one home and inactive until applied");
            Language.Queue(prefs,home,null);
            Test(Language.Status(home,Preferences.Load()).pending==null && !Language.Status(home).managed &&
                IO.Utf8.GetString(config.Read())==manual,"cancelled offline intent leaves the user's Chinese setting untouched");

            // No CLI is needed to opt in when the user already selected zh-CN.
            Language.Sync(missing,home,false,true,true);
            var active=Language.Status(home);
            Test(active.offline && active.originalChinese && active.result==null && IO.Utf8.GetString(config.Read())==manual,
                "manual Chinese opt-in does not rewrite config or claim rendering success");
            var digest=IO.HashFile(record);
            Language.Sync(missing,other,false,true,true);
            var first=FixtureInstallation(home,"program-a","26.12.1");
            var second=FixtureInstallation(home,"program-b","26.12.1");
            foreach(var app in new[]{first,second})FixtureArchive(Path.Combine(Path.GetDirectoryName(app.CLI),"webview.asar"),"webview","26.12.1");
            Language.SetResult(home,first,true);
            Language.SetResult(other,first,false);
            Test(Language.Status(home,prefs,first).result=="ready" && Language.Status(other,prefs,first).result=="unconfirmed" &&
                IO.HashFile(record)==digest,"offline launch feedback is ephemeral and separated per home");
            Test(!Language.Status(home,prefs,second).unsupported && Language.Status(home,prefs,second).result==null,
                "switching desktop paths does not reuse a previous language result");
            var updated=new StoreApp{PathName=first.PathName,Version="26.12.2.0"};
            Test(Language.Status(home,prefs,updated).result==null && !Language.Status(home,prefs,updated).unsupported,
                "upgraded desktop at the same path needs its own language confirmation");
            File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(second.CLI),"webview.asar"),new byte[0]);
            var legacy=Language.Status(home,prefs,second);
            Test(legacy.unsupported && legacy.managed && legacy.offline && legacy.result==null && IO.HashFile(record)==digest,
                "unsupported desktop retains the choice and never claims success");
            Language.DisableOffline(home);
            Test(!Language.Status(home).offline && !Language.Status(home).managed && !File.Exists(record) &&
                Language.Status(home,prefs,first).result==null && IO.Utf8.GetString(config.Read())==manual,
                "disabling offline support leaves pre-existing Chinese and releases ownership");
            Language.Sync(missing,home,false,true,true);
            Test(Language.Status(home,prefs,first).result==null,"re-enabling offline support clears stale launch results");
            Language.Queue(prefs,home,false);
            prefs=Preferences.Load();
            var restore=Language.Status(home,prefs);
            Test(restore.pending=="restore" && restore.originalChinese && restore.offline &&
                Language.ApplyPending(missing,home,prefs.pendingLanguage) && !Language.Status(home).managed &&
                IO.Utf8.GetString(config.Read())==manual,"queued restore keeps manually selected Chinese byte-for-byte");
            Language.Queue(prefs,home,null);

            // A v0.4.6 record can restore the original language but cannot authorize the new feature.
            IO.Protect(record,IO.Utf8.GetBytes(IO.Serialize(new {appliedLocale=Language.Chinese,previousValue="en-US"})));
            Test(Language.Status(home).managed && !Language.Status(home).offline,
                "older managed Chinese records require explicit offline opt-in");
            Language.Sync(missing,home,false,true,true);
            Test(Language.Status(home).offline && !Language.Status(home).originalChinese,
                "upgrading an older record keeps the option to restore the non-Chinese language");
            Language.DisableOffline(home);
            Test(Language.Status(home).managed && !Language.Status(home).offline &&
                IO.Utf8.GetString(config.Read())==manual,"compatibility off retains standard language recovery");
            Language.Sync(missing,home,false,true,true);
            Language.Sync(cli,home,false,false);
            Test(!Language.Status(home).managed && IO.Utf8.GetString(config.Read())==original,
                "upgrading managed Chinese preserves the original non-Chinese language");

            Language.Queue(prefs,home,true,true);
            bool failed=false;
            try{Language.ApplyPending(missing,home,prefs.pendingLanguage);}
            catch(System.ComponentModel.Win32Exception){failed=true;}
            Test(failed && !Language.Status(home).managed && !Language.Status(home).offline &&
                Language.Status(home,Preferences.Load()).pending=="offline" && IO.Utf8.GetString(config.Read())==original,
                "failed locale write keeps pending intent without activating it");
            var edited=original.Replace("en-US","de-DE");
            string external="model_provider = \"other\"\n"+edited;
            IO.Write(config.FileName,IO.Utf8.GetBytes(external));
            Test(!Language.ApplyPending(missing,home,prefs.pendingLanguage) && IO.Utf8.GetString(config.Read())==external,
                "a manual locale change also wins when the provider changed while waiting");
            IO.Write(config.FileName,IO.Utf8.GetBytes(edited));
            Test(!Language.ApplyPending(cli,home,prefs.pendingLanguage) && !Language.Status(home).offline &&
                IO.Utf8.GetString(config.Read())==edited,"manual edit supersedes pending offline selection");
            Language.Queue(prefs,home,true,true);
            Test(Language.ApplyPending(cli,home,prefs.pendingLanguage) && Language.Status(home).offline,
                "guarded launch applies offline intent through the real CLI");
            Language.Queue(prefs,home,null);
            Language.SetResult(home,first,true);
            digest=IO.HashFile(record);
            foreach(var invalid in new[]{"desktop = true\n","[desktop]\nlocaleOverride = false\n"}){
                IO.Write(config.FileName,IO.Utf8.GetBytes(invalid));
                Test(Language.Status(home).unavailable && Denied(()=>Language.Sync(missing,home,false,false)) &&
                    IO.HashFile(record)==digest && IO.Utf8.GetString(config.Read())==invalid,
                    "unsupported desktop or locale type retains config and recovery record");
            }
            IO.Write(config.FileName,IO.Utf8.GetBytes(manual));
            Language.Queue(prefs,home,false);
            IO.Write(config.FileName,IO.Utf8.GetBytes(original));
            var changed=Language.Status(home,prefs,first);
            Test(changed.changed && !changed.originalChinese && !changed.offline && changed.result==null,
                "external locale change prevents offline activation and hides stale results");
            Test(!Language.ApplyPending(missing,home,Preferences.Load().pendingLanguage) && IO.HashFile(record)==digest &&
                IO.Utf8.GetString(config.Read())==original,"manual edit supersedes a queued restore");
            Language.Queue(prefs,home,null);
            Language.Sync(missing,home,false,false);
            Test(!Language.Status(home).managed && IO.Utf8.GetString(config.Read())==original,
                "restore respects the later external locale");

            Language.Queue(prefs,other,true,true);
            string foreign=IO.Data(prefs.pendingLanguage.homeKey);
            Language.Queue(prefs,other,null);
            IO.Write(config.FileName,IO.Utf8.GetBytes(manual));
            IO.Write(record,File.ReadAllBytes(foreign));
            Test(Language.Status(home).unavailable && !Language.Status(home).offline &&
                Language.Status(other).offline,"moving a valid encrypted opt-in cannot activate a different home");
            Language.DisableOffline(other);
            IO.Write(record,new byte[]{0,1,2,3});
            Test(Language.Status(home).unavailable && !Language.Status(home).offline,
                "corrupt encrypted locale record never activates offline support");

            string relay=IO.Data("offline-relay");
            Provider.PrepareHome(relay,true);
            Language.Sync(cli,relay,true,true,true);
            Test(Language.Status(relay).offline && new Provider(relay).State()=="relay",
                "offline preference preserves AI Whale routing");
            Language.Sync(cli,relay,true,false);
            Test(!Language.Status(relay).offline && !Language.Status(relay).managed &&
                !Language.Status(relay).chinese && new Provider(relay).State()=="relay",
                "restore removes only the added locale and preserves AI Whale routing");
            SharedLanguagePreference(cli);
        }

        static void SharedLanguagePreference(string cli){
            string previous=Environment.GetEnvironmentVariable("CODEX_HOME");
            string dbRoot=Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME");
            string root=IO.Root,scratch=SourceFolder(),home=FolderIn(scratch,"共享语言");
            try{
                IO.Root=FolderIn(scratch,"launcher");
                Environment.SetEnvironmentVariable("CODEX_HOME",home);
                Environment.SetEnvironmentVariable("CODEX_SQLITE_HOME",null);
                Test(SharedConfig.Home(false)==home,"shared language fixture uses only a disposable native home");
                var config=new Provider(home);
                const string original="# prefs\n[desktop]\nlocaleOverride = \"en-US\"\nother = true\n[analytics]\nenabled = false\n";
                string chinese=original.Replace("en-US","zh-CN");
                IO.Write(config.FileName,IO.Utf8.GetBytes(original));
                Func<bool,bool> switchRoute=relay=>SharedConfig.Apply(relay,false,()=>{},null,CancellationToken.None,true).ok;
                var prefs=Preferences.Load();
                Language.Queue(prefs,home,true,true);
                Test(switchRoute(true) && config.State()=="relay" && !Language.Status(home).offline,
                    "switching to AI Whale keeps the pending language inactive until applied");
                prefs=Preferences.Load();
                Test(Language.ApplyPending(cli,home,prefs.pendingLanguage) && Language.Status(home).offline &&
                    config.State()=="relay" && Provider.SharedPlain(IO.Utf8.GetString(config.Read()))==chinese,
                    "queued Chinese applies on shared AI Whale route without changing other settings");
                Language.Queue(prefs,home,null);
                Test(switchRoute(false) && config.State()=="direct" && Language.Status(home).offline &&
                    IO.Utf8.GetString(config.Read())==chinese,"Chinese survives switching back to the official route");
                Language.Queue(prefs,home,false);
                Language.Queue(prefs,home,null);
                Test(Language.Status(home,Preferences.Load()).pending==null && Language.Status(home).offline,
                    "cancelling a queued restore keeps Chinese active");
                Language.Queue(prefs,home,false);
                IO.Write(config.FileName,IO.Utf8.GetBytes(chinese.Replace("other = true","other = false")));
                Test(switchRoute(true) && Language.ApplyPending(cli,home,Preferences.Load().pendingLanguage) &&
                    config.State()=="relay" && !Language.Status(home).managed,
                    "queued restore follows the shared home after another route switch");
                Language.Queue(prefs,home,null);
                Test(switchRoute(false) && IO.Utf8.GetString(config.Read())==original.Replace("other = true","other = false"),
                    "restoring the original language preserves later non-language edits across both routes");
            }finally{
                IO.Root=root;
                Environment.SetEnvironmentVariable("CODEX_HOME",previous);
                Environment.SetEnvironmentVariable("CODEX_SQLITE_HOME",dbRoot);
            }
        }
    }
}
