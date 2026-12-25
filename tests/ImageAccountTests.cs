// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace AIWhale {
    internal static partial class Suite {
        const string ImageFirst="gpt-image-2.5-flare",ImageSecond="gpt-image-2";
        static Account ImageFixture(bool on=false){
            var data=new {
                name="user",email="f***@test",device_id=7,group_id=3,enabled=true,balance=2.5m,
                groups=new[]{new {id=3,rate=.15m,subscription=false}},
                image=new {
                    group_id=14,group_name="图片",billing="balance",mode="local",
                    available=true,enabled=on,can_poll=false,can_submit=on,
                    models=new[]{ImageFirst,ImageSecond,ImageFirst,"future-model"},
                    operations=new[]{"generate_image","edit_image","get_image_task"}
                }
            };
            var envelope=IO.Parse<APIReply<Dictionary<string,object>>>(IO.Serialize(new {code=0,data}));
            return ImageAccount.ReadStatus(envelope.data);
        }
        sealed class ImageFixtureApi:RelayApi {
            internal Account before=ImageFixture(),after=ImageFixture(true);
            internal int reads,writes;
            internal bool value,missingReceipt;
            internal override Account Status(string session){++reads;return writes==0?before:after;}
            internal override void SetImage(string session,bool enabled){
                ++writes;value=enabled;
                var reply=new Dictionary<string,object>();
                if(!missingReceipt)reply.Add("enabled",enabled);
                CheckImageReceipt(reply,enabled);
            }
        }
        static void ImageAccountChecks(){
            var off=ImageFixture();
            var on=ImageFixture(true);
            Test(ImageAccount.Available(off) && !ImageAccount.Enabled(off) && ImageAccount.Enabled(on) &&
                on.image.can_submit && !on.image.can_poll && ImageAccount.CanReadLocal(on) &&
                !ImageAccount.CanReadLocal(off) && on.groups.Single().id==3 && on.balance==2.5m &&
                ImageAccount.Models(off).SequenceEqual(new[]{ImageFirst,ImageSecond}),
                "image capability parsing preserves text wallet and ranks supported models");
            var full=ImageFixture(true);
            var priority=new[]{"gpt-image-2.6-sunburst","gpt-image-2.6-flare","gpt-image-2.5-sunburst",ImageFirst,ImageSecond};
            full.image.models=priority.Reverse().Concat(new[]{ImageFirst,"gpt-image-2.7"}).ToArray();
            Test(ImageAccount.Models(full).SequenceEqual(priority),"automatic model order is stable across old and new gateway lists");
            foreach(var m in priority){
                var testApi=new ImageFixtureApi{before=full};
                Test(ImageAccount.Change(testApi,"fixture",full,"image-model",m,()=>{})==full && testApi.writes==0,
                    "available image models can be selected locally "+m);
            }
            var exhausted=ImageFixture(true);
            exhausted.balance=0;
            exhausted.image.can_submit=false;
            Test(ImageAccount.CanReadLocal(exhausted),"insufficient balance does not block local task lookup");
            var old=ImageAccount.ReadStatus(IO.Parse<Dictionary<string,object>>(@"{""device_id"":7,""enabled"":true}"));
            Test(old.image==null && old.enabled && !ImageAccount.Available(old) && !ImageAccount.Enabled(null),
                "older gateways keep chat without provisioning an image key");
            var bad=ImageAccount.ReadStatus(IO.Parse<Dictionary<string,object>>(
                @"{""device_id"":7,""enabled"":true,""image"":{""enabled"":true,""models"":{}, ""group_id"":[]}}"));
            Test(bad.enabled && !ImageAccount.Available(bad) && ImageAccount.Enabled(bad),
                "invalid optional image fields still permit chat and explicit disable");
            foreach(var corrupt in new Action<ImageCapabilities>[]{
                c=>c.group_id=3,c=>c.group_id=6,c=>c.group_id=25,c=>c.group_id=0,
                c=>c.mode="async",c=>c.mode="sync",c=>c.billing="subscription",c=>c.available=false,
                c=>c.models=new[]{"future-model"},c=>c.operations=new[]{"edit_image"}
            }){
                var wrong=ImageFixture();
                corrupt(wrong.image);
                Test(!ImageAccount.Available(wrong),"unsupported image offer stays unavailable");
            }
            Test(ImageAccount.SameChoices(on,ImageFixture(true)) && !ImageAccount.SameChoices(off,on) &&
                !ImageAccount.SameChoices(old,on),"image permission changes invalidate old UI choices");
            foreach(string raw in new[]{"{}","{\"enabled\":null}","{\"enabled\":false}","{\"enabled\":\"true\"}","{\"enabled\":1}"}){
                Test(Denied(()=>RelayApi.CheckImageReceipt(IO.Parse<Dictionary<string,object>>(raw),true)),
                    "image changes require an explicit matching boolean receipt");
            }
            Test(Denied(()=>RelayApi.CheckImageReceipt(new Dictionary<string,object>(),false)),
                "missing off receipt cannot be mistaken for false");
            RelayApi.CheckImageReceipt(new Dictionary<string,object>{{"enabled",false}},false);
            RelayApi.CheckImageReceipt(new Dictionary<string,object>{{"enabled",true}},true);
            var api=new ImageFixtureApi();
            Action guard=()=>{};
            var legacy=ImageFixture(true);
            legacy.image.mode="async";
            Test(ImageAccount.Legacy(legacy) && !ImageAccount.CanReadLocal(legacy) &&
                Denied(()=>ImageAccount.Change(api,"fixture",legacy,"image-enable","",guard)) &&
                api.writes==0 && api.reads==0,"old async gateway cannot enable local images");
            var enabled=ImageAccount.Change(api,"fixture",off,"image-enable","",guard);
            Test(api.reads==2 && api.writes==1 && api.value && enabled.image.enabled && enabled.group_id==3,
                "enable automatically selects the model and verifies the resulting server status");
            api=new ImageFixtureApi{before=on};
            foreach(string action in new[]{"image-confirm","image-enable","image-model"}){
                var result=ImageAccount.Change(api,"fixture",on,action,"",guard);
                Test(result==on && api.writes==0,"already-enabled image selection only rechecks status");
            }
            var local=ImageAccount.Change(api,"fixture",on,"image-model",ImageFirst,guard);
            Test(api.reads==4 && api.writes==0 && local==on,"changing the model never provisions a key");
            foreach(string model in new[]{null," ","unlisted","gpt-image-2.5-sunburst"}){
                Test(Denied(()=>ImageAccount.Change(api,"fixture",on,"image-model",model,guard)),
                    "invalid or unavailable image model rejected");
            }
            foreach(var edit in new Action<Account>[]{
                a=>a.device_id++,a=>a.email="different",a=>a.image.group_id=15,
                a=>a.image.enabled=true,a=>a.image.models=new[]{ImageSecond},
                a=>a.image.available=false,a=>a.image.mode="async",a=>a.image=null
            }){
                api=new ImageFixtureApi();edit(api.before);
                Test(Denied(()=>ImageAccount.Change(api,"fixture",off,"image-enable","",guard)) && api.writes==0,
                    "stale device or image offer never changes server state");
            }
            api=new ImageFixtureApi();
            int checks=0;
            Test(Denied(()=>ImageAccount.Change(api,"fixture",off,"image-confirm",ImageFirst,()=>{
                if(++checks==2)throw new Notice("changed");
            })) && api.reads==1 && api.writes==0,"pairing change during preflight blocks image activation");
            api=new ImageFixtureApi{after=off};
            Test(Denied(()=>ImageAccount.Change(api,"fixture",off,"image-enable","",guard)) &&
                api.writes==1 && api.reads==2,"no retry after an unconfirmed image activation");
            api=new ImageFixtureApi();
            api.after.group_id=6;
            Test(Denied(()=>ImageAccount.Change(api,"fixture",off,"image-enable","",guard)) &&
                api.writes==1,"chat group changes during activation require a new account review");
            api=new ImageFixtureApi{before=ImageFixture(true),after=ImageFixture()};
            api.before.enabled=false;
            api.before.image=new ImageCapabilities{enabled=true};
            api.after.image=new ImageCapabilities{enabled=false};
            Test(!ImageAccount.Enabled(ImageAccount.Change(api,"fixture",on,"image-disable",null,guard)) &&
                !api.value && api.writes==1 && api.reads==2,
                "close images even with an unavailable image group and a disabled chat key");
            api=new ImageFixtureApi{before=ImageFixture(true),after=old};
            Test(Denied(()=>ImageAccount.Change(api,"fixture",on,"image-disable",null,guard)) && api.writes==1,
                "a missing image section cannot confirm deactivation");
            Func<string,Account> status=raw=>{
                var data=IO.Parse<Dictionary<string,object>>(IO.Serialize(ImageFixture(true)));
                data.Remove("image");
                if(raw!=null)data["image"]=IO.Parse<object>(raw);
                return ImageAccount.ReadStatus(data);
            };
            const string limited=@"{""enabled"":true,""available"":false,""can_submit"":false,""can_poll"":false}";
            var restricted=status(limited);
            var omitted=status(null);
            api=new ImageFixtureApi{before=status(limited),after=omitted};
            Test(ImageAccount.Change(api,"fixture",restricted,"image-disable",null,guard)==omitted &&
                api.writes==1 && !api.value && api.reads==2,
                "a disabled rollout device can lose its optional image section after an explicit off receipt");
            api=new ImageFixtureApi{before=restricted,after=omitted,missingReceipt=true};
            Test(Denied(()=>ImageAccount.Change(api,"fixture",restricted,"image-disable",null,guard)) &&
                api.writes==1 && api.reads==1,"a lost off receipt cannot be inferred from rollout membership");
            var wrongDevice=status(null);
            wrongDevice.device_id++;
            foreach(var invalid in new[]{wrongDevice,status("null"),status("{}"),status(limited)}){
                api=new ImageFixtureApi{before=restricted,after=invalid};
                Test(Denied(()=>ImageAccount.Change(api,"fixture",restricted,"image-disable",null,guard)),
                    "a different, malformed or still enabled device cannot confirm a restricted disable");
            }
            foreach(var ordinary in new[]{on,status(@"{""enabled"":true}"),status(limited.Replace("false","true"))}){
                api=new ImageFixtureApi{before=ordinary,after=omitted};
                Test(Denied(()=>ImageAccount.Change(api,"fixture",restricted,"image-disable",null,guard)),
                    "a changed or partial preflight cannot permit a missing status");
                api=new ImageFixtureApi{before=restricted,after=omitted};
                Test(Denied(()=>ImageAccount.Change(api,"fixture",ordinary,"image-disable",null,guard)),
                    "the originally confirmed device must already have the restricted off switch");
            }
        }
    }
}
