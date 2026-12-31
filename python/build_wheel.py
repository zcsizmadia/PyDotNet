"""Builds the pydotnet wheel: the loader package plus the managed files it starts.

Standard library only, like the package. Run from anywhere, with the .NET SDK on PATH:

    python -I python/build_wheel.py --out dist

The wheel is py3-none-any. It holds no native code: the loader finds hostfxr in the
installed .NET, and everything in pydotnet/_runtime is managed. The runtime files come
from `dotnet publish src/PyDotNet.Embedding` for the oldest framework PyDotNet targets, set
to roll forward to the newest installed major version, so the wheel runs on any .NET from
that one on.
"""

import argparse
import base64
import hashlib
import io
import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PACKAGE = os.path.join(ROOT, "python", "pydotnet")
EMBEDDING = os.path.join(ROOT, "src", "PyDotNet.Embedding")

# The import package, and the distribution that installs it. They differ because "pydotnet"
# on PyPI belongs to an unrelated 2017 project: `pip install pydotnet-host`, `import pydotnet`.
NAME = "pydotnet"
DISTRIBUTION = "pydotnet-host"
# The distribution name as wheel file names and .dist-info folders spell it (PEP 427).
WHEEL_NAME = DISTRIBUTION.replace("-", "_")
FRAMEWORK = "net10.0"
REQUIRES_PYTHON = ">=3.11"

# Fixed, so the same sources give the same wheel byte for byte. The earliest a zip can say.
TIMESTAMP = (1980, 1, 1, 0, 0, 0)

# What the runtime folder needs: the assemblies, deps.json and runtimeconfig.json.
RUNTIME_FILES = re.compile(r".*\.(dll|json)$", re.IGNORECASE)


def version():
    """The version PyDotNet's packages carry, from Directory.Build.props."""
    with open(os.path.join(ROOT, "Directory.Build.props"), encoding="utf-8-sig") as handle:
        match = re.search(r"<Version>([^<]+)</Version>", handle.read())
    if not match:
        raise SystemExit("build_wheel: no <Version> in Directory.Build.props")
    return match.group(1).strip()


def pep440(ver):
    """The PEP 440 spelling of a NuGet version: 2.0.0-rc.1 becomes 2.0.0rc1.

    A wheel's file name and metadata need PEP 440; NuGet's prerelease suffixes aren't.
    """
    release, _, prerelease = ver.partition("-")
    if not prerelease:
        return release
    match = re.fullmatch(r"(alpha|beta|rc|preview)\.?(\d*)", prerelease, re.IGNORECASE)
    if not match:
        raise SystemExit(f"build_wheel: no PEP 440 form for prerelease '{prerelease}'")
    label = {"alpha": "a", "beta": "b", "rc": "rc", "preview": ".dev"}[match.group(1).lower()]
    return f"{release}{label}{match.group(2) or 0}"


def publish(configuration, output):
    """Publishes PyDotNet.Embedding into output."""
    subprocess.run(
        [
            "dotnet", "publish", EMBEDDING,
            "-c", configuration,
            "-f", FRAMEWORK,
            "-o", output,
            "-p:RollForward=LatestMajor",
            "-p:GenerateDocumentationFile=false",
            "-p:DebugType=none",
        ],
        check=True)


def package_files(runtime):
    """(archive name, bytes) for each file in the wheel's pydotnet package."""
    files = []
    for name in sorted(os.listdir(PACKAGE)):
        if name.endswith(".py"):
            with open(os.path.join(PACKAGE, name), "rb") as handle:
                files.append((f"{NAME}/{name}", handle.read()))

    runtime_names = sorted(n for n in os.listdir(runtime) if RUNTIME_FILES.match(n))
    if "PyDotNet.Embedding.dll" not in runtime_names:
        raise SystemExit(f"build_wheel: PyDotNet.Embedding.dll not in {runtime}")
    for name in runtime_names:
        with open(os.path.join(runtime, name), "rb") as handle:
            files.append((f"{NAME}/_runtime/{name}", handle.read()))

    return files


def metadata(ver):
    """The METADATA file, with python/README.md as the long description."""
    with open(os.path.join(ROOT, "python", "README.md"), encoding="utf-8") as handle:
        readme = handle.read()
    headers = [
        "Metadata-Version: 2.1",
        f"Name: {DISTRIBUTION}",
        f"Version: {ver}",
        "Summary: Call C# classes from Python: starts .NET in this process and loads PyDotNet into it.",
        "Home-page: https://github.com/zcsizmadia/PyDotNet",
        "Project-URL: Documentation, https://zcsizmadia.github.io/PyDotNet/guides/exports.html",
        "Project-URL: Source, https://github.com/zcsizmadia/PyDotNet",
        "Project-URL: Changelog, https://github.com/zcsizmadia/PyDotNet/blob/main/CHANGELOG.md",
        "Author: Zoltan Csizmadia",
        "License: MIT",
        f"Requires-Python: {REQUIRES_PYTHON}",
        "Classifier: License :: OSI Approved :: MIT License",
        "Classifier: Programming Language :: Python :: 3",
        "Classifier: Programming Language :: C#",
        "Classifier: Operating System :: OS Independent",
        "Description-Content-Type: text/markdown",
    ]
    return ("\n".join(headers) + "\n\n" + readme).encode("utf-8")


def wheel_file():
    return (
        "Wheel-Version: 1.0\n"
        "Generator: pydotnet build_wheel.py\n"
        "Root-Is-Purelib: true\n"
        "Tag: py3-none-any\n").encode("utf-8")


def record_line(name, data):
    digest = base64.urlsafe_b64encode(hashlib.sha256(data).digest()).rstrip(b"=").decode("ascii")
    return f"{name},sha256={digest},{len(data)}"


def write_wheel(out, ver, runtime):
    dist_info = f"{WHEEL_NAME}-{ver}.dist-info"
    with open(os.path.join(ROOT, "LICENSE"), "rb") as handle:
        license_text = handle.read()

    files = package_files(runtime) + [
        (f"{dist_info}/METADATA", metadata(ver)),
        (f"{dist_info}/WHEEL", wheel_file()),
        (f"{dist_info}/licenses/LICENSE", license_text),
    ]
    record = "\n".join([record_line(n, d) for n, d in files] + [f"{dist_info}/RECORD,,"]) + "\n"
    files.append((f"{dist_info}/RECORD", record.encode("utf-8")))

    os.makedirs(out, exist_ok=True)
    path = os.path.join(out, f"{WHEEL_NAME}-{ver}-py3-none-any.whl")
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED) as archive:
        for name, data in files:
            info = zipfile.ZipInfo(name, TIMESTAMP)
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o644 << 16
            archive.writestr(info, data)
    with open(path, "wb") as handle:
        handle.write(buffer.getvalue())
    return path


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--out", default=os.path.join(ROOT, "dist"), help="where to write the wheel")
    parser.add_argument("--configuration", default="Release")
    parser.add_argument("--version", help="override the version from Directory.Build.props")
    parser.add_argument(
        "--print-version", action="store_true",
        help="print the wheel version (PEP 440) for --version or Directory.Build.props, and exit")
    args = parser.parse_args(argv)

    ver = pep440(args.version or version())
    if args.print_version:
        print(ver)
        return 0

    if shutil.which("dotnet") is None:
        raise SystemExit("build_wheel: the .NET SDK (dotnet) is not on PATH")

    with tempfile.TemporaryDirectory(prefix="pydotnet-wheel-") as runtime:
        publish(args.configuration, runtime)
        path = write_wheel(os.path.abspath(args.out), ver, runtime)
    print(path)
    return 0


if __name__ == "__main__":
    sys.exit(main())
