"""Stage the pinned Windows port and its corresponding source for a launcher release."""

import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import zipfile


ROOT = Path(__file__).resolve().parents[1]
ENGINE = ROOT / "build/open-rfactor-081"
DIST = ENGINE / "dist/rfpc"
PC_BUILD = ENGINE / "build/pc/release"


def verified(path, digest):
    if hashlib.sha256(path.read_bytes()).hexdigest() != digest:
        raise ValueError(f"Unexpected contents of {path}")
    return path


def package(stage, source_zip):
    def install(path, relative):
        destination = stage / relative
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(path, destination)

    # Export only the PC build inputs from the upstream checkout. Local runs can contain
    # game profiles, captures and caches, even beside a previously built executable.
    inputs = subprocess.check_output([
        "git", "ls-files", "-z", "--", "VERSION", "LICENSE", "NOTICE", "README.md",
        "THIRD_PARTY_NOTICES.md", "game", "platforms/pc", "cmake", "themes", "packs",
        "docs/PORTING_PC.md",
    ], cwd=ENGINE).decode().split("\0")[:-1]
    with zipfile.ZipFile(source_zip, "x", zipfile.ZIP_DEFLATED, compresslevel=5) as archive:
        for name in inputs:
            path = ENGINE / name
            archive.write(path, "Open-rFactor/" + name)
            if name.startswith("packs/"):
                pack, relative = name.split("/", 2)[1:]
                if pack in ("pitcrew", "steering", "weather", "wheels"):
                    dest = "steeringpack" if pack == "steering" else pack
                    install(path, f"rfpc/{dest}/{relative}")
            elif name.startswith("themes/"):
                if path.name != "FONTS.txt":
                    install(path, "rfpc/" + name)
                    continue
                theme = path.parent.name
                for line in path.read_text().splitlines():
                    if not line.strip() or line.lstrip().startswith("#"):
                        continue
                    font, digest, _ = line.split()
                    cached = verified(PC_BUILD / "themefonts" / theme / font, digest)
                    install(cached, f"rfpc/themes/{theme}/fonts/{font}")
                    archive.write(cached, "Open-rFactor/" + cached.relative_to(ENGINE).as_posix())

        for name in ("rf1vr.h", "rf_scene.c", "rf_view.c", "rf_view.h", "rf_clouds.h", "rf_filter.h", "rf_filter_app.h", "rf_drive_apps.h", "rf_weather_app.h", "rf_filter_shader.h", "rf_air_shader.h", "rf_neural_gpu.h", "rf_xr.c", "rf_xr.h", "integration.patch", "README.md"):
            archive.write(ROOT / "openrfactor" / name, "openrfactor/" + name)
        for notice in ("GPL-3.0.txt", "Open-rFactor-0.8.0-NOTICE.txt"):
            archive.write(ROOT / "openrfactor" / notice, "openrfactor/" + notice)
            install(ROOT / "openrfactor" / notice, "rfpc/licenses/" + notice)
        archive.write(ROOT / "openrfactor/README.md", "README.md")
        archive.write(ROOT / "tools/build-openrfactor.ps1", "tools/build-openrfactor.ps1")
        sdk = ROOT / ".deps/OpenXR-SDK"
        receipt = json.loads((sdk.parent / "OpenXR-SDK.source.json").read_text(encoding="utf-8-sig"))
        for name, digest in receipt["files"].items():
            archive.write(verified(sdk / name, digest), ".deps/OpenXR-SDK/" + name)

        # CMake keeps the verified source archives for the four libraries linked into rfpc.
        for name, digest in (
            ("ffmpeg-7.1.5.tar.xz", "de668509caf9e35e3cd162473441fdb29538c6d96ed080292b3cf9e6fc5d558f"),
            ("SDL3-3.4.18.tar.gz", "9c75cf16330322c217dedd2e0609f1124f1b54b8633e763467b4684d0f4334a3"),
            ("zlib-1.3.2.tar.gz", "bb329a0a2cd0274d05519d61c667c062e06990d72e125ee2dfa8de64f0119d16"),
            ("lua-5.4.8.tar.gz", "4f18ddae154e793e46eeab727c59ef1c0c0c2b744e7b94219710d76f530629ae"),
        ):
            cached = next((PC_BUILD / "_deps").rglob(name))
            archive.write(verified(cached, digest), "Open-rFactor/" + cached.relative_to(ENGINE).as_posix())

    for name in ("rfpc.exe", "avcodec-61.dll", "avformat-61.dll", "avutil-59.dll", "glslang.dll", "openxr_loader.dll", "LICENSE", "NOTICE", "OpenXR-Loader-LICENSE.txt"):
        install(DIST / name, "rfpc/" + name)
    for notice in (DIST / "licenses").iterdir():
        if notice.is_file() and notice.suffix.lower() in (".txt", ".md", ".1"):
            install(notice, "rfpc/licenses/" + notice.name)
    # The upstream build preserves existing rfpc.ini files, including local test options.
    (stage / "rfpc/rfpc.ini").write_bytes(b"[rfpc]\r\nGameRoot=\r\nRunDir=run\r\nHeadless=0\r\n")
    install(ROOT / "openrfactor/README.md", "openrfactor/README.md")


if __name__ == "__main__":
    package(Path(sys.argv[1]), Path(sys.argv[2]))
