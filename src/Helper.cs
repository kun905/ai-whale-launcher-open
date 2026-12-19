using System;
using System.Net;

namespace AIWhale {
    // Only for Codex's provider.auth.command. Never emit a desktop session or
    // anything other than a short-lived, inference-only token to the pipe.
    static class Helper {
        static int Main(string[] args) {
            try {
                if(args.Length!=1 || args[0]!="provider-token" || !Console.IsOutputRedirected ||
                   !String.Equals(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'),IO.Root.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)) return 2;
                ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
                Console.Out.WriteLine(Net.Credential());
                return 0;
            } catch(Exception) {
                Console.Error.WriteLine("AI Whale authorization unavailable. Open AI Whale Launcher to sign in.");
                return 1;
            }
        }
    }
}
