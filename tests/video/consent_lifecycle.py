# SPDX-License-Identifier: AGPL-3.0-only
"""Run real WinForms quote decisions without a launcher session, gateway or video order."""
import argparse
import os
from pathlib import Path
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--full", action="store_true", help="also wait for the real 90-second timer")
    args = parser.parse_args()
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    with tempfile.TemporaryDirectory(prefix="whale-consent-") as tmp:
        folder = Path(tmp).resolve()
        program = folder / "ConsentLifecycle.exe"
        original = (ROOT / "src/VideoConsent.cs").read_text("utf-8-sig")
        before = "var result=dialog.ShowDialog();"
        if original.count(before) != 1:
            raise RuntimeError("review the consent entry point before instrumenting it")
        # Only hook presentation (off-screen + scoped actions). Neither the actual
        # decision, the 90s clock nor any cancellation logic is changed.
        source = folder / "VideoConsent.cs"
        source.write_text(original.replace(before, "ConsentLifecycle.Observe(dialog);\n                "+before),
                          encoding="utf8")
        parts = [ROOT/"src"/(name+".cs") for name in ("Build","Common","VideoApi","VideoDownload")]
        subprocess.run([compiler, "/nologo", "/codepage:65001", "/platform:x64", "/warnaserror+",
                        "/r:System.Security.dll", "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll",
                        "/r:System.Web.Extensions.dll", "/out:"+str(program), source, HERE/"ConsentLifecycle.cs",
                        *parts], cwd=folder, check=True, timeout=25)
        subprocess.run([program, "full" if args.full else "quick"], cwd=folder, check=True, timeout=119)


if __name__ == "__main__":
    main()
