// SPDX-License-Identifier: AGPL-3.0-only
// No real shell links, registry writes, installed software or setup package.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace AIWhale {
    internal static partial class InstalledUpdate {
        static Registration Sample(string folder,string version,bool beta=false){
            return new Registration{
                Folder=folder,Version=version,Icon=Path.Combine(folder,UpdateTarget.Launcher),
                Uninstaller="\""+Path.Combine(folder,"Uninstall.exe")+"\"",
                Publisher="AI Whale",Title=Name+(beta?" 测试版":"")
            };
        }
        static void SampleFiles(string folder,string version,int revision=0){
            Directory.CreateDirectory(Path.Combine(folder,"licenses"));
            foreach(string name in Payload.Skip(1))File.WriteAllText(Path.Combine(folder,name),version);
            var identity=new AssemblyName("AIWhaleLauncher"){Version=new Version(version+"."+revision)};
            var builder=AppDomain.CurrentDomain.DefineDynamicAssembly(identity,AssemblyBuilderAccess.Save,folder);
            builder.DefineDynamicModule("sample",UpdateTarget.Launcher);
            builder.DefineVersionInfoResource(Name,identity.Version.ToString(),"AI Whale","","");
            builder.Save(UpdateTarget.Launcher);
        }
        internal static void VerifyInstalledUpdate(Action<bool,string> test,Func<Action,bool> denied){
            string root=Directory.CreateDirectory(IO.Data("installed-update")).FullName;
            bool testBeta=Build.Version.Contains("-beta.");
            string checkDir=Path.Combine(root,"独立安装目录"),nextDir=checkDir+"-2";
            var checkInfo=Sample(checkDir,Build.Version,testBeta);
            test(CheckPackageDirectory(checkDir,testBeta,null,null,false)==checkDir && !Directory.Exists(checkDir),
                "setup validates an empty location without creating it");
            SampleFiles(checkDir,PackageVersion(Build.Version,testBeta).ToString(3),1);
            if(testBeta){
                var currentBeta=PackageVersion(Build.Version,true);
                var series=currentBeta.ToString(3)+"-beta.";
                if(currentBeta.Revision>1)test(CheckPackageDirectory(checkDir,true,
                    Sample(checkDir,series+(currentBeta.Revision-1),true),null,false)==checkDir,
                    "previous beta in the same series accepts the next installer");
                test(denied(()=>CheckPackageDirectory(checkDir,true,Sample(checkDir,series+(currentBeta.Revision+1),true),null,false)),
                    "same-series beta downgrade rejected");
            }
            test(CheckPackageDirectory(checkDir,testBeta,checkInfo,null,false)==checkDir &&
                CheckPackageDirectory(checkDir,testBeta,checkInfo,null,true)==checkDir,
                "same-channel in-place setup and matching uninstall");
            test(denied(()=>CheckPackageDirectory(nextDir,testBeta,checkInfo,null,false)) &&
                denied(()=>CheckPackageDirectory(checkDir,testBeta,null,null,false)) &&
                denied(()=>CheckPackageDirectory(checkDir,testBeta,null,null,true)),
                "no registration takeover, unregistered overwrite or orphan uninstall");
            foreach(string collision in new[]{checkDir,Path.Combine(checkDir,"child"),root})
                test(denied(()=>CheckPackageDirectory(checkDir,testBeta,checkInfo,Sample(collision,"0.1.2",!testBeta),false)),
                    "other channel same or nested location rejected");
            test(CheckPackageDirectory(checkDir,testBeta,checkInfo,Sample(nextDir,"0.1.2",!testBeta),false)==checkDir,
                "sibling with a common name prefix remains independent");
            test(denied(()=>CheckPackageDirectory(checkDir,testBeta,Sample(checkDir,"90.0.0"+(testBeta?"-beta.1":""),testBeta),null,false)) &&
                denied(()=>CheckPackageDirectory(checkDir,testBeta,Sample(checkDir,"0.1.0",testBeta),null,true)),
                "newer copy and stale uninstaller protected");
            File.WriteAllText(Path.Combine(checkDir,"portable.txt"),"portable");
            test(denied(()=>CheckPackageDirectory(checkDir,testBeta,checkInfo,null,false)),
                "setup never replaces a portable installation");
            var current=Directory.CreateDirectory(Path.Combine(root,"测试版")).FullName;
            var initial=Path.Combine(root,"正式版 默认目录");
            var custom=Path.Combine(root,"正式版 自定义目录");
            var beta=Sample(current,Build.Version,true);
            File.WriteAllText(Path.Combine(current,"Uninstall.exe"),"beta");
            test(Choose(current,true,initial,beta,null)==initial && !Directory.Exists(initial),
                "beta selects the separate stable default without creating it");
            Directory.CreateDirectory(initial);
            string foreign=Path.Combine(initial,"other.txt");
            File.WriteAllText(foreign,"mine");
            test(denied(()=>Choose(current,true,initial,beta,null)) && File.ReadAllText(foreign)=="mine" &&
                denied(()=>Choose(current,true,Path.Combine(current,"inside"),beta,null)),
                "fresh install rejects nonempty and overlapping targets");
            var stable=Sample(custom,"1.2.3");
            // Stable releases such as 0.2.0 also carried a Windows build revision.
            SampleFiles(custom,stable.Version,2);
            test(Choose(current,true,initial,beta,stable)==custom,
                "beta respects existing stable custom install and nonzero file revision");
            var wrong=Sample(custom,stable.Version);
            wrong.Icon=Path.Combine(root,"other.exe");
            test(denied(()=>Choose(current,true,initial,beta,wrong)) &&
                denied(()=>Choose(current,true,initial,beta,Sample(custom,"1.2.4"))) &&
                denied(()=>Choose(current,false,initial,null,null)),
                "stale registration, version, and missing install rejected");
            string setup=Path.Combine(root,"setup.exe");
            var command=SetupCommand(setup,custom);
            test(command.FileName==setup && command.Arguments=="/S /D="+custom &&
                !command.UseShellExecute && command.WorkingDirectory==root,
                "silent NSIS uses the validated path as its complete last argument");
            int starts=0,opens=0,reverts=0;
            string exe=Path.Combine(custom,UpdateTarget.Launcher),dll=Path.Combine(custom,"Tomlyn.dll");
            var before=IO.HashFile(exe);
            string user=Path.Combine(custom,"personal.txt");
            File.WriteAllText(user,"preserve");
            Func<bool> fail=()=>{starts++;File.WriteAllText(dll,"incomplete");return false;};
            Action open=()=>opens++;
            Action revert=()=>reverts++;
            test(denied(()=>Install(custom,stable,"1.2.2",fail,()=>stable,revert,open)) && starts==0,
                "never downgrade an existing newer stable install");
            using(var occupied=new FileStream(dll,FileMode.Open,FileAccess.Read,FileShare.None)){
                test(denied(()=>Install(custom,stable,"1.2.4",fail,()=>stable,revert,open)) && starts==0,
                    "occupied files stop setup before any overwrite");
            }
            test(denied(()=>Install(custom,stable,"1.2.4",fail,()=>stable,revert,open)) &&
                reverts==1 && opens==0 && IO.HashFile(exe)==before && File.ReadAllText(dll)==stable.Version,
                "partial NSIS failure restores program files before reporting failure");
            var next=Sample(custom,"1.2.4");
            test(denied(()=>Install(custom,stable,next.Version,()=>true,()=>next,revert,open)) &&
                reverts==2 && opens==0 && IO.HashFile(exe)==before,
                "success exit and matching registry cannot hide a stale executable");
            Func<bool> install=()=>{SampleFiles(custom,next.Version);return true;};
            test(denied(()=>Install(custom,stable,next.Version,install,()=>stable,revert,open)) &&
                reverts==3 && opens==0 && IO.HashFile(exe)==before,
                "missing post-install registration restores old installation");
            Install(custom,stable,next.Version,install,()=>next,revert,open);
            test(opens==1 && File.ReadAllText(dll)==next.Version && File.ReadAllText(user)=="preserve" &&
                File.ReadAllText(Path.Combine(current,"Uninstall.exe"))=="beta" &&
                Directory.GetDirectories(custom,"whale-before-*").Length==0,
                "verified install starts once and leaves unrelated files and beta intact");
            test(denied(()=>Install(custom,next,"1.2.5",()=>{
                    var backup=Directory.GetDirectories(custom,"whale-before-*").Single();
                    File.WriteAllText(Path.Combine(backup,"Tomlyn.dll"),"changed");
                    return false;
                },()=>next,revert,open)) && opens==1 && File.ReadAllText(dll)==next.Version &&
                Directory.GetDirectories(custom,"whale-before-*").Length==1,
                "changed backup never replaces installed files or triggers restart");
        }
    }
    internal static partial class Suite {
        static void InstalledUpdateTests(){
            InstalledUpdate.VerifyInstalledUpdate(Test,Denied);
        }
    }
}
