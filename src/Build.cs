using System.Reflection;
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle("AI Whale Launcher")]
[assembly: AssemblyProduct("AI Whale 启动器")]
[assembly: AssemblyCompany("AI Whale")]
[assembly: AssemblyCopyright("Copyright © 2026 AI Whale")]
[assembly: AssemblyVersion(AIWhale.Build.Numeric)]
[assembly: AssemblyFileVersion(AIWhale.Build.Numeric)]
namespace AIWhale {
    internal static class Build {
        internal const string Version="0.1.3-beta.4";
        internal const string Numeric="0.1.3.4";
        internal const string Source="https://github.com/kun905/ai-whale-launcher-open/tree/v"+Version;
    }
}
