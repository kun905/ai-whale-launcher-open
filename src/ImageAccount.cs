// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace AIWhale {
    // The website owns the picture group and the per-device billing key.
    // The optional model preference stays on this computer.
    internal static class ImageAccount {
        internal const string LocalMode="local";
        internal const string UpgradeNotice="请升级生图网关以支持本机直存。";
        // Never depend on server order. Older clients still expect Image 2 first.
        static readonly string[] Supported={"gpt-image-2.6-sunburst","gpt-image-2.6-flare",
            "gpt-image-2.5-sunburst","gpt-image-2.5-flare","gpt-image-2"};
        internal static bool Supports(string model){return Supported.Contains(model);}
        static readonly string[] Required={"generate_image","edit_image","get_image_task"};

        static string[] Strings(object raw){
            var values=raw as IList;
            return values!=null && values.Count<=64 && values.Cast<object>().All(v=>v is string)
                ?values.Cast<string>().ToArray():new string[0];
        }
        static object Field(IDictionary<string,object> item,string name){
            object value;
            return item.TryGetValue(name,out value)?value:null;
        }

        // A malformed optional image section must not prevent reading a valid
        // text account. Preserve an explicit enabled=true so it can be disabled.
        internal static Account ReadStatus(Dictionary<string,object> data){
            var video=Field(data,"video") as IDictionary<string,object>;
            data=data.Where(p=>!String.Equals(p.Key,"video",StringComparison.OrdinalIgnoreCase))
                .ToDictionary(p=>p.Key,p=>p.Value);
            var raw=Field(data,"image") as IDictionary<string,object>;
            var text=data.Where(p=>!String.Equals(p.Key,"image",StringComparison.OrdinalIgnoreCase))
                .ToDictionary(p=>p.Key,p=>p.Value);
            var account=IO.Json().ConvertToType<Account>(text);
            if(video!=null && Field(video,"enabled") is bool){
                var group=Field(video,"group_id");
                account.video=new VideoCapabilities{
                    enabled=(bool)video["enabled"],
                    available=Object.Equals(Field(video,"available"),true),
                    can_submit=Object.Equals(Field(video,"can_submit"),true),
                    can_poll=Object.Equals(Field(video,"can_poll"),true),
                    group_id=group is int || group is long?Convert.ToInt64(group):0,
                    mode=Field(video,"mode") as string,reference_mode=Field(video,"reference_mode") as string,
                    upload_mode=Field(video,"upload_mode") as string,models=Strings(Field(video,"models"))
                };
            }
            // When a device leaves the rollout, status offers only the off
            // switch until the user disables it, then omits image altogether.
            // A null or malformed field must never count as that omission.
            if(text.Count==data.Count)account.ImageShape=ImageResponseShape.Omitted;
            if(raw==null || !(Field(raw,"enabled") is bool))return account;
            if(text.Count+1==data.Count && raw.Count==4 && (bool)raw["enabled"] &&
                Object.Equals(Field(raw,"available"),false) && Object.Equals(Field(raw,"can_submit"),false) &&
                Object.Equals(Field(raw,"can_poll"),false))account.ImageShape=ImageResponseShape.DisableOnly;
            var id=Field(raw,"group_id");
            account.image=new ImageCapabilities{
                enabled=(bool)raw["enabled"],
                available=Object.Equals(Field(raw,"available"),true),
                can_submit=Object.Equals(Field(raw,"can_submit"),true),
                can_poll=Object.Equals(Field(raw,"can_poll"),true),
                group_id=id is long || id is int?Convert.ToInt64(id):0,
                group_name=Field(raw,"group_name") as string,
                billing=Field(raw,"billing") as string,
                mode=Field(raw,"mode") as string,
                models=Strings(Field(raw,"models")),
                operations=Strings(Field(raw,"operations"))
            };
            return account;
        }

        internal static string[] Models(Account account){
            if(account==null || account.image==null || account.image.models==null)return new string[0];
            return Supported.Where(m=>account.image.models.Contains(m)).ToArray();
        }
        internal static bool Enabled(Account account){
            return account!=null && account.image!=null && account.image.enabled;
        }
        internal static bool Available(Account account){
            return ValidOffer(account) && account.image.available;
        }
        internal static bool Legacy(Account account){
            return account!=null && account.image!=null && account.image.mode=="async";
        }
        // Polling is entirely local. A paired device can still inspect its own
        // results after the gateway stops accepting new paid submissions.
        internal static bool CanReadLocal(Account account){
            return ValidOffer(account) && account.image.enabled;
        }
        static bool ValidOffer(Account account){
            if(account==null || account.device_id<=0 || account.image==null)return false;
            var i=account.image;
            return i.group_id>0 && !Group.IsTier(i.group_id) &&
                i.billing=="balance" && i.mode==LocalMode && i.operations!=null &&
                Required.All(op=>i.operations.Contains(op)) && Models(account).Length>0;
        }
        static bool SameOffer(Account before,Account after){
            var a=before.image;
            var b=after.image;
            return a.available==b.available && a.group_id==b.group_id && a.group_name==b.group_name &&
                a.billing==b.billing && a.mode==b.mode && Models(before).SequenceEqual(Models(after)) &&
                (a.operations??new string[0]).SequenceEqual(b.operations??new string[0]);
        }
        internal static bool SameChoices(Account before,Account after){
            if(before==null || after==null)return before==after;
            if(before.ImageShape!=after.ImageShape)return false;
            var a=before.image;
            var b=after.image;
            if(a==null || b==null)return a==b;
            return SameOffer(before,after) && a.enabled==b.enabled && a.can_submit==b.can_submit;
        }
        static Notice Changed(){return new Notice("设备、生图权限或模型已变化，请刷新账户后重新确认。");}

        static Account CheckStatus(RelayApi api,string session,Account expected,bool off,Action guard,bool allowOmitted=false){
            guard();
            var current=api.Status(session);
            guard();
            if(current==null || current.device_id!=expected.device_id || current.image==null &&
                !(allowOmitted && current.ImageShape==ImageResponseShape.Omitted && current.groups!=null))
                throw Changed();
            if(!off && (expected.name!=current.name || expected.email!=current.email ||
                expected.group_id!=current.group_id || expected.enabled!=current.enabled))throw Changed();
            return current;
        }

        internal static Account Change(RelayApi api,string session,Account expected,string action,string model,Action guard,
            Action beforeEnable=null){
            bool off=action=="image-disable",local=action=="image-model";
            if(!off && !local && action!="image-enable" && action!="image-confirm")throw Changed();
            if(expected==null || expected.device_id<=0 || expected.image==null ||
                String.IsNullOrEmpty(session) || guard==null)throw Changed();
            if(!off){
                if(Legacy(expected))throw new Notice(UpgradeNotice);
                if(!Available(expected) || (local && !Enabled(expected)))throw Changed();
                if(model==null || (model!="" && !Models(expected).Contains(model)))
                    throw new Notice("请选择当前设备可用的图片模型。");
            }
            var current=CheckStatus(api,session,expected,off,guard);
            // Allow disabling even on an old gateway or a disabled route.
            if(!off && Legacy(current))throw new Notice(UpgradeNotice);
            if(!off && !SameChoices(expected,current))throw Changed();
            if(local || Enabled(current)==!off)return current;
            guard();
            if(!off && beforeEnable!=null)beforeEnable();
            api.SetImage(session,!off);
            // SetImage validates the explicit boolean receipt. Only after
            // that receipt and two matching disable-only views may status
            // drop the optional section for this same device.
            bool allowOmitted=off && expected.ImageShape==ImageResponseShape.DisableOnly &&
                current.ImageShape==ImageResponseShape.DisableOnly;
            var fresh=CheckStatus(api,session,expected,off,guard,allowOmitted);
            if(Enabled(fresh)!=!off || (!off && !SameOffer(expected,fresh)))
                throw new Notice("生图设置未能核实，请刷新账户查看实际状态。",502);
            return fresh;
        }
    }
}
