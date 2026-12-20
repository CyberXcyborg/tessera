"""Builds the packages in dist/ with the .NET SDK and Python's standard library only."""
import io, os, plistlib, secrets, shutil, subprocess, sys, tarfile, time, zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
HERE, DIST, WORK = ROOT / "packaging", ROOT / "dist", ROOT / "dist" / ".work"
VERSION = "1.0.0"
ICU = " | ".join(f"libicu{n}" for n in (78, 77, 76, 74, 72, 70, 67))
SSL = "libssl3t64 | libssl3 | libssl1.1"
CLIENT_NEEDS = f"libc6, libgcc-s1, libstdc++6, libx11-6, libice6, libsm6, libxext6, libxi6, libxrandr2, libxcursor1, libfontconfig1, libsecret-1-0, {SSL}, {ICU}"


def publish(project, rid, *extra):
    out = WORK / f"{project}-{rid}"
    subprocess.run(["dotnet", "publish", ROOT / "src" / project, "-c", "Release", "-r", rid, "--self-contained", "-o", out, "-p:DebugType=none", "-p:PublishReadyToRun=true", "-nologo", "-v", "q", *extra], check=True)
    return out


SINGLE = ("-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:EnableCompressionInSingleFile=true")


# Everybody who gets a package also gets the licence of every part in it.
LICENSES = "\n\n".join(f"{'=' * 20} {f.name} {'=' * 20}\n\n{f.read_text(encoding='utf-8-sig')}" for f in [ROOT / "LICENSE", ROOT / "THIRD-PARTY.md", *sorted((ROOT / "licenses").iterdir())]).encode()


def zipped(name, files):
    with zipfile.ZipFile(DIST / name, "w", zipfile.ZIP_DEFLATED) as z:
        for path, inside in files:
            z.write(path, inside)
        z.writestr("LICENSES.txt", LICENSES)


def add(tar, name, data=b"", mode=0o644, link=None, folder=False):
    info = tarfile.TarInfo(name)
    info.mtime, info.uname, info.gname = int(time.time()), "root", "root"
    info.mode = 0o755 if folder else mode
    if folder: info.type = tarfile.DIRTYPE
    elif link: info.type, info.linkname = tarfile.SYMTYPE, link
    else: info.size = len(data)
    tar.addfile(info, io.BytesIO(data) if data else None)


def tree(source, target, program):
    """The published files as package entries; only the program itself is executable."""
    return [(f"{target}/{f.relative_to(source)}", f.read_bytes(), 0o755 if f.name == program or f.name == "createdump" else 0o644) for f in sorted(source.rglob("*")) if f.is_file()]


def tarball(name, folder, entries):
    with tarfile.open(DIST / name, "w:gz") as t:
        for path, data, mode in [*entries, ("LICENSES.txt", LICENSES, 0o644)]: add(t, f"{folder}/{path}", data, mode)


def deb(name, arch, needs, summary, entries, links=(), scripts=None, conffiles=(), recommends=""):
    entries = [*entries, (f"usr/share/doc/{name}/copyright", LICENSES, 0o644)]
    data = io.BytesIO()
    with tarfile.open(fileobj=data, mode="w:xz") as t:
        folders = set()
        for path in [e[0] for e in entries] + [l[0] for l in links]:
            parts = path.split("/")[:-1]
            folders.update("/".join(parts[:i + 1]) for i in range(len(parts)))
        for f in sorted(folders): add(t, "./" + f, folder=True)
        for path, content, mode in entries: add(t, "./" + path, content, mode)
        for path, to in links: add(t, "./" + path, link=to)
    size = sum(len(e[1]) for e in entries) // 1024
    control = (f"Package: {name}\nVersion: {VERSION}\nArchitecture: {arch}\nMaintainer: Tessera <noreply@example.invalid>\nInstalled-Size: {size}\nDepends: {needs}\n"
               + (f"Recommends: {recommends}\n" if recommends else "") + f"Section: utils\nPriority: optional\nDescription: {summary}\n")
    head = io.BytesIO()
    with tarfile.open(fileobj=head, mode="w:gz") as t:
        add(t, "./control", control.encode())
        if conffiles: add(t, "./conffiles", "".join(f"/{c}\n" for c in conffiles).encode())
        for script, text in (scripts or {}).items(): add(t, "./" + script, text.encode(), 0o755)
    with open(DIST / f"{name}_{VERSION}_{arch}.deb", "wb") as f:  # a .deb is an "ar" archive with these three members
        f.write(b"!<arch>\n")
        for member, content in (("debian-binary", b"2.0\n"), ("control.tar.gz", head.getvalue()), ("data.tar.xz", data.getvalue())):
            f.write(f"{member:<16}{int(time.time()):<12}{0:<6}{0:<6}{'100644':<8}{len(content):<10}`\n".encode() + content + (b"\n" if len(content) % 2 else b""))


def mac():
    for rid, arch in (("osx-arm64", "apple-silicon"), ("osx-x64", "intel")):
        out, stage = publish("Tessera", rid), WORK / f"dmg-{arch}"
        app = stage / "Tessera.app" / "Contents"
        shutil.copytree(out, app / "MacOS")
        (app / "Resources").mkdir()
        shutil.copy(HERE / "icons" / "tessera.icns", app / "Resources")
        (app / "Resources" / "LICENSES.txt").write_bytes(LICENSES)
        (app / "Info.plist").write_bytes(plistlib.dumps({
            "CFBundleName": "Tessera", "CFBundleDisplayName": "Tessera", "CFBundleIdentifier": "app.tessera.desktop", "CFBundleExecutable": "Tessera", "CFBundleIconFile": "tessera",
            "CFBundlePackageType": "APPL", "CFBundleVersion": VERSION, "CFBundleShortVersionString": VERSION, "LSMinimumSystemVersion": "12.0", "NSHighResolutionCapable": True,
            "LSApplicationCategoryType": "public.app-category.productivity", "NSLocalNetworkUsageDescription": "To reach your own Tessera Server on this network."}))
        # shortcut: signed for this computer only; other Macs ask for confirmation until it is signed with an Apple Developer ID.
        subprocess.run(["codesign", "--force", "--deep", "--sign", "-", stage / "Tessera.app"], check=True)
        (stage / "Applications").symlink_to("/Applications")
        subprocess.run(["hdiutil", "create", "-quiet", "-ov", "-volname", "Tessera", "-srcfolder", stage, "-format", "UDZO", DIST / f"Tessera-{VERSION}-mac-{arch}.dmg"], check=True)


def windows():
    for arch in ("x64", "arm64"):
        zipped(f"Tessera-{VERSION}-windows-{arch}.zip", [(publish("Tessera", f"win-{arch}", *SINGLE) / "Tessera.exe", "Tessera.exe")])


def linux():
    for rid, arch in (("linux-x64", "amd64"), ("linux-arm64", "arm64")):
        out = publish("Tessera", rid)
        files = tree(out, "opt/tessera", "Tessera")
        files.append(("usr/share/applications/tessera.desktop", (HERE / "tessera.desktop").read_bytes(), 0o644))
        files += [(f"usr/share/icons/hicolor/{n}x{n}/apps/tessera.png", (HERE / "icons" / f"tessera-{n}.png").read_bytes(), 0o644) for n in (16, 32, 48, 64, 128, 256, 512)]
        deb("tessera", arch, CLIENT_NEEDS, "Notes, tasks and databases in one place", files, [("usr/bin/tessera", "/opt/tessera/Tessera")], recommends="fonts-noto-color-emoji, fonts-dejavu-core")
        tarball(f"Tessera-{VERSION}-linux-{arch}.tar.gz", "tessera", tree(out, ".", "Tessera"))


def android():
    # Android installs an update only when it is signed with the same key as before, so the key is made once and has to be kept.
    key, password = HERE / "android.keystore", HERE / "android.password"
    if not key.exists():
        password.write_text(secrets.token_urlsafe(24))
        password.chmod(0o600)
        subprocess.run([Path(os.environ["JAVA_HOME"]) / "bin" / "keytool", "-genkeypair", "-keystore", key, "-storetype", "PKCS12", "-storepass:file", password, "-alias", "tessera", "-keyalg", "RSA", "-keysize", "4096",
                        "-validity", "18250", "-dname", "CN=Tessera"], check=True)
        key.chmod(0o600)
    out = WORK / "android"
    (WORK / "LICENSES.txt").parent.mkdir(exist_ok=True)
    (WORK / "LICENSES.txt").write_bytes(LICENSES)
    subprocess.run(["dotnet", "publish", ROOT / "src" / "Tessera.Android", "-c", "Release", "-r", "android-arm64", "-p:RuntimeIdentifiers=android-arm64", "-o", out, "-p:DebugType=none", "-nologo", "-v", "q", f"-p:Licenses={WORK / 'LICENSES.txt'}", "-p:AndroidKeyStore=true", f"-p:AndroidSigningKeyStore={key}",
                    "-p:AndroidSigningKeyAlias=tessera", "-p:AndroidSigningStorePass=env:TESSERA_KEY", "-p:AndroidSigningKeyPass=env:TESSERA_KEY"], check=True, env={**os.environ, "TESSERA_KEY": password.read_text()})
    apk = next(out.glob("*-Signed.apk"))
    # After a failed run the build can hand out an unsigned file under this name.
    subprocess.run([max((Path(os.environ["ANDROID_HOME"]) / "build-tools").glob("*/apksigner")), "verify", apk], check=True)
    shutil.copy(apk, DIST / f"Tessera-{VERSION}-android.apk")


# The command for people uses the same data and settings as the service.
COMMAND = """#!/bin/sh
set -a
[ -r /etc/default/tessera-server ] && . /etc/default/tessera-server
: "${TESSERA_DATA:=/var/lib/tessera-server}"
exec /opt/tessera-server/tessera-server "$@"
"""
SERVER_SCRIPTS = {
    "postinst": "#!/bin/sh\nset -e\nif [ -d /run/systemd/system ]; then\n  systemctl daemon-reload\n  systemctl enable tessera-server\n  systemctl restart tessera-server\n  echo 'Tessera Server is running. The setup code for the first account: sudo journalctl -u tessera-server'\nfi\n",
    "prerm": "#!/bin/sh\nset -e\nif [ -d /run/systemd/system ] && [ \"$1\" = remove ]; then systemctl disable --now tessera-server; fi\n",
    "postrm": "#!/bin/sh\nset -e\nif [ -d /run/systemd/system ]; then systemctl daemon-reload; fi\n",  # the data in /var/lib stays
}


def server():
    for rid, arch in (("linux-x64", "amd64"), ("linux-arm64", "arm64")):
        out = publish("Tessera.Server", rid)
        files = tree(out, "opt/tessera-server", "tessera-server")
        files += [("usr/bin/tessera-server", COMMAND.encode(), 0o755), ("usr/lib/systemd/system/tessera-server.service", (HERE / "tessera-server.service").read_bytes(), 0o644),
                  ("etc/default/tessera-server", (HERE / "tessera-server.default").read_bytes(), 0o644)]
        deb("tessera-server", arch, f"libc6, libgcc-s1, libstdc++6, {SSL}", "Keeps Tessera workspaces of a team in step", files, scripts=SERVER_SCRIPTS, conffiles=["etc/default/tessera-server"])
        tarball(f"tessera-server-{VERSION}-linux-{arch}.tar.gz", "tessera-server", [*tree(out, ".", "tessera-server"), ("tessera-server.service", (HERE / "tessera-server.service").read_bytes(), 0o644)])


DIST.mkdir(exist_ok=True)
shutil.rmtree(WORK, ignore_errors=True)
for part in sys.argv[1:] or ["mac", "windows", "linux", "android", "server"]: {"mac": mac, "windows": windows, "linux": linux, "android": android, "server": server}[part]()
shutil.rmtree(WORK)
for f in sorted(DIST.iterdir()): print(f"{f.stat().st_size / 1e6:7.1f} MB  {f.name}")
