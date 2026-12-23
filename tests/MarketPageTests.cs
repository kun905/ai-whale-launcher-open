// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;

namespace AIWhale {
    internal static partial class Suite {
        static void MarketPageTests(){
            const string empty="{\"marketplaces\":[]}";
            Test(MarketPages.Parse(empty).Length==0,"market CLI accepts a complete empty list");
            var rows=Enumerable.Range(1,37).Select(i=>new {name="example"+i,root=@"C:\market"+i}).ToArray();
            var full=IO.Serialize(new {marketplaces=rows,nextCursor=(string)null,hasMore=false,total=rows.Length});
            var repeated=IO.Serialize(new {marketplaces=rows.Concat(rows).ToArray()});
            Test(MarketPages.Parse(full).Select(x=>x.name).SequenceEqual(rows.Select(x=>x.name)) &&
                MarketPages.Parse(repeated).Select(x=>x.name).SequenceEqual(rows.Select(x=>x.name)),
                "market rows remain in CLI order, identical repeats collapse before UI paging");
            var partial=new[]{
                IO.Serialize(new {marketplaces=rows,nextCursor="private-cursor"}),
                IO.Serialize(new {marketplaces=rows,next_cursor="private-cursor"}),
                IO.Serialize(new {marketplaces=rows,nextPageToken="private-cursor"}),
                IO.Serialize(new {marketplaces=rows,has_more=true}),
                IO.Serialize(new {marketplaces=rows,total=38}),
                IO.Serialize(new {marketplaces=rows,pages=new[]{rows,rows}}),
                full+full,full.Substring(0,full.Length-1),
                "{\"marketplaces\":[],\"marketplaces\":[]}",
                "{\"marketplaces\":[null]}", "{\"marketplaces\":[{\"name\":\"private-cursor\",\"root\":4}]}",
                IO.Serialize(new {marketplaces=Enumerable.Repeat(rows[0],MarketPages.Limit+1).ToArray()})
            };
            Test(partial.All(json=>{
                try{MarketPages.Parse(json);return false;}
                catch(Notice notice){return !notice.Message.Contains("private-cursor") && !notice.Message.Contains(@"C:\market");}
            }),"market continuation, repeats, truncation and invalid rows fail without exposing CLI data");
            var conflicting=new[]{new {name="example1",root=@"C:\different"},new {name="EXAMPLE1",root=rows[0].root}};
            Test(conflicting.All(row=>Denied(()=>MarketPages.Parse(IO.Serialize(new {marketplaces=new[]{rows[0],row}})))),
                "case collisions and different roots never silently choose a source");
            Test(Denied(()=>MarketPages.Read(new MemoryStream(new byte[2*1024*1024+1]),false)) &&
                 Denied(()=>MarketPages.Read(new MemoryStream(new byte[128*1024+1]),true)),
                "CLI stdout and stderr have independent hard limits");
            const string failure="warning\r\nError: failed to load marketplace(s):\r\n- local invalid manifest";
            Test(MarketPages.MissingManifest(1,"",failure) && !MarketPages.MissingManifest(2,"",failure) &&
                 !MarketPages.MissingManifest(1,full,failure) && !MarketPages.MissingManifest(1,"","unrelated error"),
                "only a recognized manifest load failure permits local diagnosis");

            string home=IO.Data("market-pages"),root=Path.Combine(home,".tmp","marketplaces","demo");
            string dir=Path.Combine(root,".agents","plugins");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir,"marketplace.json"),"{\"name\":\"demo\",\"plugins\":[]}",IO.Utf8);
            const string git="https://example.invalid/fixture.git";
            string config=Path.Combine(home,"config.toml");
            Func<string,string> table=name=>"[marketplaces.'"+name+"']\nsource_type='git'\nsource='"+git+"'\n";
            File.WriteAllText(config,table("demo")+table("missing")+table("-flag")+table("openai-curated"),IO.Utf8);
            var good=MarketPages.Parse(IO.Serialize(new {marketplaces=new[]{
                new {name="demo",root=root,marketplaceSource=new { sourceType="git",source=git }}
            }}));
            var list=Markets.Describe(home,good);
            var jsonList=IO.Serialize(list);
            Test(list.Single(m=>m.name=="demo").repair && list.Single(m=>m.name=="demo").ok &&
                list.Single(m=>m.name=="missing").repair && list.Count(m=>m.repair && !m.curated)==2 &&
                !jsonList.Contains("example.invalid") && !jsonList.Contains("market-pages"),
                "only configured Git sources at expected roots are actionable, UI hides paths and URLs");
            var degraded=Markets.Describe(home,null);
            Test(degraded.Any(m=>m.name=="Codex CLI" && !m.ok) && degraded.Single(m=>m.repair).curated &&
                Markets.Describe(home,new MarketEntry[0]).Single(m=>m.name=="missing").repair,
                "manifest errors disable every Git upgrade, distinct from a complete empty list");
            Func<string[],string[],string[],string> response=(names,roots,errors)=>
                IO.Serialize(new {selectedMarketplaces=names,upgradedRoots=roots,errors=errors});
            var selected=new[]{"demo"};var expected=new[]{root};var none=new string[0];
            var current=response(selected,none,none);
            MarketPages.ConfirmUpgrade(response(selected,expected,none),home,"demo",false);
            MarketPages.ConfirmUpgrade(current,home,"demo",true);
            Test(Denied(()=>MarketPages.ConfirmUpgrade(current,home,"demo",false)) &&
                new[]{response(new[]{"other"},expected,none),response(selected,new[]{root+"-wrong"},none),
                    response(selected,expected,new[]{"failed"}),response(selected,new[]{root,root},none),
                    response(new[]{"demo","other"},expected,none),current+current,"{}"}
                .All(value=>Denied(()=>MarketPages.ConfirmUpgrade(value,home,"demo",true))),
                "Git CLI must confirm one selected source, exact upgrade target or an existing unchanged manifest");
            var blocked=new[]{
                new MarketEntry{name="demo",root=root,sourceType="git",source=git+"-changed"},
                new MarketEntry{name="demo",root=root},
                new MarketEntry{name="demo",root=root+"-remote",sourceType="git",source=git},
                new MarketEntry{name="openai-curated",root=Path.Combine(home,".tmp","plugins-remote"),sourceType="git",source=git}
            };
            Test(blocked.All(row=>Markets.Describe(home,new[]{row}).Count(m=>m.name==row.name && !m.ok && !m.repair)==1),
                "local shadows, changed Git sources and wrong catalog roots cannot be upgraded by name");
            File.AppendAllText(config,table("DEMO"),IO.Utf8);
            Test(Denied(()=>Markets.Describe(home,good)),"ambiguous configuration keys stop marketplace repair");
        }
    }
}
