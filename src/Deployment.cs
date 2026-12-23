// SPDX-License-Identifier: AGPL-3.0-only
// Adapted from Wangnov/Codex-App-Manager, codex-win-engine/src/sys.rs
// 61094c697f55a7acef5ac0de8d818bfdff3d4218, MIT.
// Only register signed, verified packages for the current Windows user.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace AIWhale {
    internal static partial class Packages {
        internal sealed class Deployment {
            public bool success {get;set;}
            public string code {get;set;}
            public bool already {get;set;}
            public bool whatIf {get;set;}
        }
        static string Pending {get{return Path.Combine(Root,"Codex-verified.msix");}}
        // Do not interpolate the path or relay raw localized error logs.
        const string RegisterScript=@"
$phase='module'
try {
    $cmd=Get-Command Add-AppxPackage -ErrorAction Stop
    $phase='query'
    $existing=Get-AppxPackage -Name OpenAI.Codex -ErrorAction SilentlyContinue |
        Where-Object { $_.PackageFamilyName -eq 'OpenAI.Codex_2p2nqsd0c76g0' } |
        Sort-Object -Property Version -Descending | Select-Object -First 1
    if (!$probe -and $existing -and [Version]$existing.Version -ge $wanted -and [string]$existing.Status -eq 'Ok') {
        @{success=$true;already=$true} | ConvertTo-Json -Compress
    } else {
        $params=@{ErrorAction='Stop'}
        if($cmd.Parameters.ContainsKey('LiteralPath')){$params.LiteralPath=$env:WHALE_PACKAGE_PATH}
        else{$params.Path=$env:WHALE_PACKAGE_PATH}
        if($existing -and [Version]$existing.Version -eq $wanted -and [string]$existing.Status -ne 'Ok' -and
            $cmd.Parameters.ContainsKey('ForceUpdateFromAnyVersion')){
            $params.ForceUpdateFromAnyVersion=$true
        }
        if($probe){
            if(!$cmd.Parameters.ContainsKey('WhatIf')){throw 'Dry run unavailable'}
            $params.WhatIf=$true
        }
        $phase='register'
        Add-AppxPackage @params | Out-Null
        @{success=$true;already=$false;whatIf=$probe} | ConvertTo-Json -Compress
    }
} catch {
    $msg=[string]$_.Exception.Message + ' ' + [string]$_ + ' ' + [string]$_.ErrorDetails.Message
    $codes=[regex]::Matches($msg,'(?i)0x8[0-9A-F]{7}')
    $code=if($codes.Count -gt 0){$codes[0].Value}else{('0x{0:X8}' -f $_.Exception.HResult)}
    if($phase -eq 'module'){$code='APPX_MODULE'}
    @{success=$false;code=$code} | ConvertTo-Json -Compress
}";
        internal static Deployment Register(string path,string version,bool probe){
            try{
                string script="$probe="+(probe?"$true":"$false")+";$wanted=[Version]'"+Numeric(version)+"';"+RegisterScript;
                string output=SystemQuery(path,script,probe?30000:300000);
                var parsed=IO.Parse<Deployment>(output.Substring(output.LastIndexOf('\n')+1).Trim());
                if(parsed!=null && (!probe || parsed.whatIf || !parsed.success))return parsed;
            }catch(TimeoutException){return new Deployment{code="APPX_TIMEOUT"};}
            catch(Exception){}
            return new Deployment{code="APPX_UNAVAILABLE"};
        }
        internal static string ExplainDeployment(string code){
            string message;
            switch((code??"").ToUpperInvariant()){
                case "0X80073D02":message="应用文件正在使用。请保存任务，完全退出 Codex 后重试。";break;
                case "0X80073D06":message="本机已有更高版本。请重新检测或选择现有 Codex。";break;
                case "0X80073CFB":message="Windows 已登记该版本。请重新检测或选择现有程序。";break;
                case "0X80073CF3":message="依赖、架构或已装版本冲突。请从 Microsoft Store 检查更新。";break;
                case "0X80073CFD":message="未满足安装要求。请检查 Windows 版本和系统架构。";break;
                case "0X80073CFF":case "0X80073D01":case "0X800704EC":message="系统策略限制安装，请从 Microsoft Store 安装或联系设备管理员。";break;
                case "0X80070005":message="Windows 拒绝安装，请检查当前用户的应用安装权限。";break;
                case "0X80073CF4":case "0X80070070":message="系统盘可用空间不足，请释放空间后重试。";break;
                case "0X80073CF0":case "0X80070020":message="Windows 无法打开文件。请关闭占用安装包的程序再试。";break;
                case "0X80073CF6":message="Windows 注册失败，请用系统安装程序查看详细原因。";break;
                case "APPX_MODULE":case "APPX_UNAVAILABLE":return "AppX 安装命令不可用，请尝试 Windows 应用安装程序。";
                case "APPX_TIMEOUT":return "系统注册超时。请先等待 Windows 完成，再重新检测。";
                case "APPX_PENDING":return "Windows 尚未确认安装完成。请稍候重新检测或选择已有程序。";
                default:message="Windows 没有完成应用注册，请用系统安装程序查看详情。";break;
            }
            return Regex.IsMatch(code??"",@"\A0[xX]8[0-9a-fA-F]{7}\z")?message+"（0x"+code.Substring(2).ToUpperInvariant()+"）":message;
        }
        internal static string PendingVersion(){
            if(!File.Exists(Pending))throw new Notice("没有可用的安装包，请重新下载。");
            Provider.CheckDirectory(Root);RejectLink(Pending);
            using(var file=new FileStream(Pending,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(file.Length>Maximum)throw new Notice("安装包大小异常，请重新下载。");
                VerifyPackage(Pending);
                using(var zip=new ZipArchive(file,ZipArchiveMode.Read,true))
                using(var manifest=zip.GetEntry("AppxManifest.xml").Open())return Identity(Net.Read(manifest,524288));
            }
        }
        internal static bool HasPending {get{return File.Exists(Pending);}}
        internal static void SystemInstaller(){
            StoreApp.RequireClosed();
            PendingVersion();
            try{
                using(var p=Process.Start(new ProcessStartInfo(Pending){UseShellExecute=true,Verb="open",WorkingDirectory=Root})){}
            }catch{throw new Notice("没有可用的 Windows 应用安装程序。请从 Microsoft Store 安装。");}
        }
        internal static string DeployVerified(string file,string version,CancellationToken token,IProgress<PackageStep> progress){
            Provider.CheckDirectory(Root);
            RejectLink(file);
            if(File.Exists(Pending)){
                RejectLink(Pending);
                File.Replace(file,Pending,null);
            }else File.Move(file,Pending);
            return ContinueDeployment(version,token,progress);
        }
        internal static string ContinueDeployment(string version,CancellationToken token,IProgress<PackageStep> progress){
            token.ThrowIfCancellationRequested();
            StoreApp.RequireClosed();
            progress.Report(new PackageStep("install","正在使用 Windows 注册 Codex，请勿退出",false));
            var registration=Register(Pending,version,false);
            progress.Report(new PackageStep("check","正在核对 Windows 登记的安装位置",false));
            for(int i=0;i<(registration.success?5:1);i++){
                if(i>0)Thread.Sleep(500);
                var candidates=StoreApp.Registrations(true).Where(r=>r.Number>=Numeric(version));
                Notice failure=null;
                foreach(var record in candidates){
                    var app=record.Resolve();
                    if(app==null)continue;
                    try{app.CheckReady();}
                    catch(Notice n){failure=n;continue;}
                    catch(Exception){failure=new Notice("Windows 已登记程序，但未能确认此安装可用。");continue;}
                    try{RejectLink(Pending);File.Delete(Pending);}catch{}
                    return (registration.already?"已识别现有 MSIX 版 · ":"MSIX 版已就绪 · ")+app.Version;
                }
                if(failure!=null && i==(registration.success?4:0))throw failure;
            }
            throw new Notice(ExplainDeployment(registration.success?"APPX_PENDING":registration.code));
        }
    }
}
