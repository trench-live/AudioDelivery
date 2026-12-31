"""Build the locally paired APK and Windows receiver using the installed SDKs."""
import os
import argparse
import secrets
import shutil
import subprocess
import zipfile
import hashlib
import urllib.request
from pathlib import Path

root = Path(__file__).resolve().parent
parser = argparse.ArgumentParser()
targets = parser.add_mutually_exclusive_group()
targets.add_argument("--windows-only", action="store_true")
targets.add_argument("--android-only", action="store_true")
args = parser.parse_args()
os.chdir(root)
build = root / "build"
dist = root / "dist" / "v2.9.5"
classes = build / "v2.9.6-classes"
for directory in (build, dist):
    directory.mkdir(parents=True, exist_ok=True)

sdk = Path(os.getenv("ANDROID_HOME", r"C:\Program Files (x86)\Android\android-sdk"))
bt = sdk / "build-tools" / "32.0.0"
platform = sdk / "platforms" / "android-33" / "android.jar"
def run(*args):
    subprocess.run(list(map(str, args)), check=True)

if not args.android_only:
    package = build / "naudio.nupkg"
    if not package.exists():
        urllib.request.urlretrieve("https://api.nuget.org/v3-flatcontainer/naudio/1.10.0/naudio.1.10.0.nupkg", package)
    if hashlib.sha256(package.read_bytes()).hexdigest() != "e4a80eed41dad794695f9c114432de4667d20bdfa80825aa94d159708cf29217":
        raise ValueError("NAudio checksum mismatch")
    with zipfile.ZipFile(package) as archive:
        (dist / "NAudio.dll").write_bytes(archive.read("lib/net35/NAudio.dll"))
    shutil.copyfile(root / "third_party" / "NAudio-LICENSE.txt", dist / "NAudio-LICENSE.txt")
    run(Path(os.environ["WINDIR"])/"Microsoft.NET/Framework64/v4.0.30319/csc.exe",
        "/win32icon:"+str(root/"assets/app.ico"), "/resource:"+str(root/"assets/app.ico")+",app.ico", "/resource:"+str(root/"assets/app.png")+",app.png",
        "/nologo", "/optimize+", "/codepage:65001", "/target:winexe",
        "/r:System.Security.dll", "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll",
        "/r:"+str(dist/"NAudio.dll"),
        "/resource:"+str(dist/"NAudio.dll")+",NAudio.dll",
        "/resource:"+str(dist/"NAudio-LICENSE.txt")+",NAudio-LICENSE.txt", "/out:"+str(dist/"AudioDelivery.exe"),
        *Path("windows").resolve().glob("*.cs"))
if args.windows_only:
    raise SystemExit(0)
dist = root / "dist" / "v2.9.6"
for directory in (dist, classes):
    directory.mkdir(parents=True, exist_ok=True)
jdk = Path(shutil.which("javac")).resolve().parent
os.environ["JAVA_HOME"] = str(jdk.parent)
os.environ["PATH"] = str(jdk) + os.pathsep + os.environ["PATH"]

generated=build/"generated"
generated.mkdir(exist_ok=True)
run(bt/"aapt.exe","package","-f","-m","-M","android/AndroidManifest.xml","-S","android/res","-I",platform,"-J",generated)
run(jdk/"javac.exe", "-encoding","UTF-8","-source","8","-target","8","-bootclasspath",
    str(bt/"core-lambda-stubs.jar")+os.pathsep+str(platform),
    "-d",classes,*Path("android").glob("*.java"),*generated.rglob("*.java"))
run(jdk/"java.exe","-cp",bt/"lib/d8.jar","com.android.tools.r8.D8","--min-api","29",
    "--lib",platform,"--output",build,*classes.rglob("*.class"))
raw = build/"unsigned.apk"
run(bt/"aapt.exe","package","-f","-M","android/AndroidManifest.xml","-S","android/res","-I",platform,"-F",raw)
with zipfile.ZipFile(raw,"a",zipfile.ZIP_DEFLATED) as apk:
    apk.write(build/"classes.dex","classes.dex")
run(bt/"zipalign.exe","-f","4",raw,build/"aligned.apk")
store = build/"local.p12"
password = build/"signing-password"
if not store.exists():
    password.write_text(secrets.token_hex(24))
    run(jdk/"keytool.exe","-genkeypair","-keystore",store,"-storepass:file",password,
        "-alias","local","-keyalg","RSA","-keysize","2048","-validity","10000","-dname","CN=AudioDelivery Local")
signer = [jdk/"java.exe","-jar",bt/"lib/apksigner.jar"]
apk = dist/"AudioDelivery.apk"
run(*signer,"sign","--ks",store,"--ks-pass","file:"+str(password),"--v4-signing-enabled","false",
    "--out",apk,build/"aligned.apk")
run(*signer,"verify","--verbose",apk)
