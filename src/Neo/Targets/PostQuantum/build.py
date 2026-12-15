# Build the native CryptoLib verifiers for the current .NET SDK runtime.

import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import urllib.request
import zipfile


def unpack(work, repo, commit, sha256):
    archive = work.parent / (commit + ".zip")
    source_file = archive
    if not archive.exists():
        url = f"https://codeload.github.com/{repo}/zip/{commit}"
        source_file = work / archive.name
        with urllib.request.urlopen(url, timeout=90) as response, source_file.open("wb") as output:
            shutil.copyfileobj(response, output)
    if hashlib.sha256(source_file.read_bytes()).hexdigest() != sha256:
        raise ValueError(f"Unexpected SHA-256 for {archive}")
    if source_file != archive:
        source_file.replace(archive)
    with zipfile.ZipFile(archive) as source:
        source.extractall(work)
    return work / f"{repo.split('/')[1]}-{commit}"


def build_uov(work, output, arch):
    root = unpack(work, "r3e-network/uov-is-pkc", "3e88bb71457f446fac66a65e1e5c78a89c51b4d0",
                  "ff2990e483ceb1c02628f8856e6cfd43c9a4fd8df29b9673bbf42a0af13ef098")
    env = os.environ.copy()
    if sys.platform == "win32":
        # A gnullvm build links libunwind.dll, which is not part of Windows.
        target = {"x64": "x86_64", "arm64": "aarch64"}[arch]
        compiler = subprocess.check_output(
            ["rustup", "which", "--toolchain", f"stable-{target}-pc-windows-msvc", "rustc"], text=True)
        env["RUSTC"] = compiler.strip()
        env["PATH"] = str(Path(compiler.strip()).parent) + os.pathsep + env["PATH"]
    # Keep Cargo's nested object paths below the Windows linker's path limit.
    with tempfile.TemporaryDirectory() as target_dir:
        subprocess.run(["cargo", "build", "--lib", "--release", "--locked", "--target-dir", target_dir],
                       cwd=root, env=env, check=True)
        shutil.copyfile(Path(target_dir) / "release" / output.name, output)
    shutil.copyfile(root / "LICENSE", work / "UOV.LICENSE")


def build_sqisign(work, output, arch):
    root = unpack(work, "SQISign/the-sqisign", "6d017708db403bf83977fa70770fc4f7f9e9ff21",
                  "95308dd39f618e19ff8c9334989426f958a56e3dd64b829906e35c089865d07f")
    cpu = {"x64": "AMD64", "arm64": "ARM64"}[arch]
    flags = ["-O2", "-std=gnu11", "-DNDEBUG", "-DSQISIGN_BUILD_TYPE_REF", "-DSQISIGN_GF_IMPL_REF",
             "-DSQISIGN_VARIANT=p324_3", "-DRADIX_64", "-DHAVE_UINT128", "-DRANDOMBYTES_SYSTEM",
             f"-DTARGET_{cpu}", "-fno-strict-aliasing", "-fvisibility=hidden"]
    # Link the MinGW runtime (including winpthreads) into the DLL.
    flags += {"win32": ["-shared", "-static", "-Wl,--no-insert-timestamp"],
              "darwin": ["-dynamiclib", "-fPIC"], "linux": ["-shared", "-fPIC", "-Wl,-z,defs"]}[sys.platform]
    includes = ["include", "src/common/generic/include", "src/precomp/ref/p324_3/include", "src/common/ref/include"]
    sources = ["src/sqisign.c", str(Path(__file__).with_name("validate.c").resolve()),
               "src/gf/ref/p324_3/fp_p324_3.c", "src/precomp/ref/p324_3/e0_basis.c",
               "src/precomp/ref/p324_3/ec_params.c"]
    sources += [f"src/common/generic/{name}.c" for name in ("fips202", "mem", "prng", "randombytes_system")]
    for module in ("gf", "ec", "hd", "mp", "verification"):
        includes.append(f"src/{module}/ref/include")
        sources.extend(str(p.relative_to(root)) for p in sorted(root.glob(f"src/{module}/ref/lvlx/*.c")))
    compiler = os.environ.get("CC", "gcc" if sys.platform == "win32" else "cc")
    libraries = ["-ladvapi32"] if sys.platform == "win32" else ["-lm"]
    subprocess.run([compiler, *flags, *("-I" + inc for inc in includes), *sources, "-o", str(output), *libraries],
                   cwd=root, check=True)
    shutil.copyfile(root / "LICENSE", work / "SQIsign.LICENSE")
    # The reference implementation also includes a separate MIT-licensed entropy source.
    entropy = (root / "src/common/generic/randombytes_system.c").read_text(encoding="utf-8")
    notice = (root / "NOTICE").read_text(encoding="utf-8") + "\n" + entropy.split("#include", 1)[0]
    (work / "SQIsign.NOTICE").write_text(notice, encoding="utf-8")


def build(destination, rid):
    arch = rid.rsplit("-", 1)[-1]
    if arch not in ("x64", "arm64") or sys.byteorder != "little" or sys.maxsize <= 2**32:
        raise ValueError(f"Unsupported native runtime: {rid}")
    prefix, suffix = {"win32": ("", ".dll"), "darwin": ("lib", ".dylib"), "linux": ("lib", ".so")}[sys.platform]
    destination.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=destination.parents[2]) as temp:
        work = Path(temp).resolve()
        uov = work / (prefix + "uov_is_pkc" + suffix)
        sqi = work / (prefix + "neo_sqisign_i" + suffix)
        build_uov(work, uov, arch)
        build_sqisign(work, sqi, arch)
        for artifact in (uov, sqi, work / "UOV.LICENSE", work / "SQIsign.LICENSE", work / "SQIsign.NOTICE"):
            artifact.replace(destination / artifact.name)


if __name__ == "__main__":
    build(Path(sys.argv[1]).resolve(), sys.argv[2])
