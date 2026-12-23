"""Compile unity/Assets/Scripts (runtime scripts, Editor folders excluded) with the C# compiler from the
.NET SDK and the references Unity wrote into unity/Assembly-CSharp.csproj, without starting Unity.

Use it while the Unity Editor is busy or closed, to catch compile errors before Unity imports the scripts.
It does not replace Unity's own compile or SereneBuild.Validate (Unity's analyzers and asmdef rules are not
applied). Needs: Python 3, the .NET SDK, and an Assembly-CSharp.csproj that Unity generated earlier.

    python tools/check-unity-compile.py
"""
import glob
import os
import re
import subprocess
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
UNITY = os.path.join(ROOT, "unity")
PACKAGE_ASSEMBLIES = ["VRM10", "SpringBoneJobs", "UniGLTF", "UniHumanoid", "UniGLTF.Utils"]


def find_csc():
    sdk = subprocess.run(["dotnet", "--list-sdks"], capture_output=True, text=True, check=True).stdout.strip().splitlines()
    version, base = re.match(r"(\S+) \[(.*)\]", sdk[-1]).groups()
    return os.path.join(base, version, "Roslyn", "bincore", "csc.dll")


def main():
    project = os.path.join(UNITY, "Assembly-CSharp.csproj")
    if not os.path.exists(project):
        print("unity/Assembly-CSharp.csproj is missing. Open the project in Unity once so it generates the file.")
        return 2
    text = open(project, encoding="utf-8-sig").read()
    references = [os.path.join(UNITY, path) for path in re.findall(r"<HintPath>([^<]*)</HintPath>", text)]
    references += [os.path.join(UNITY, "Library", "ScriptAssemblies", name + ".dll") for name in PACKAGE_ASSEMBLIES]
    sources = [path for path in glob.glob(os.path.join(UNITY, "Assets", "Scripts", "**", "*.cs"), recursive=True)
               if os.sep + "Editor" + os.sep not in path]
    with tempfile.TemporaryDirectory() as work:
        lines = ["-nologo", "-noconfig", "-nostdlib+", "-target:library", "-langversion:9.0", "-nowarn:0169,CS8632",
                 '-out:"%s"' % os.path.join(work, "check.dll"),
                 "-define:UNITY_EDITOR;ENABLE_INPUT_SYSTEM;UNITY_STANDALONE_WIN"]
        lines += ['-r:"%s"' % path for path in references] + ['"%s"' % path for path in sources]
        rsp = os.path.join(work, "args.rsp")
        with open(rsp, "w", encoding="utf-8") as handle:
            handle.write("\n".join(lines))
        result = subprocess.run(["dotnet", find_csc(), "-utf8output", "@" + rsp], capture_output=True, text=True,
                                encoding="utf-8", errors="replace")
    errors = sorted({line.strip() for line in result.stdout.splitlines() if ": error " in line})
    for line in errors:
        print(line)
    if result.returncode != 0 and not errors:
        print((result.stdout + result.stderr).strip()[-2000:])
    print("UNITY_COMPILE_CHECK %s (%d files, %d errors)" % ("OK" if result.returncode == 0 else "FAILED", len(sources), len(errors)))
    return 0 if result.returncode == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
