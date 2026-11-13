"""Build the locally paired APK and Windows receiver using the installed SDKs."""
import os
import argparse
import ipaddress
import secrets
import shutil
import subprocess
import zipfile
from pathlib import Path

root = Path(__file__).resolve().parent
parser = argparse.ArgumentParser()
parser.add_argument("--android-only", action="store_true")
parser.add_argument("--receiver-ip", type=ipaddress.IPv4Address, action="append", default=[])
args = parser.parse_args()
os.chdir(root)
build = root / "build"
dist = root / "dist"
classes = build / "classes"
for directory in (build, dist, classes):
    directory.mkdir(exist_ok=True)

sdk = Path(os.getenv("ANDROID_HOME", r"C:\Program Files (x86)\Android\android-sdk"))
bt = sdk / "build-tools" / "32.0.0"
platform = sdk / "platforms" / "android-33" / "android.jar"
jdk = Path(shutil.which("javac")).resolve().parent
os.environ["JAVA_HOME"] = str(jdk.parent)
os.environ["PATH"] = str(jdk) + os.pathsep + os.environ["PATH"]

def run(*args):
    subprocess.run(list(map(str, args)), check=True)

keyfile = build / "pair.txt"
if not keyfile.exists():
    keyfile.write_text(secrets.token_hex(16))
key = keyfile.read_text().strip()
hints = ", ".join('"'+str(ip)+'"' for ip in args.receiver_ip)
(build/"Pair.java").write_text('package local.audiodelivery; class Pair { static final String KEY="'+key+'"; static final String[] HOSTS={'+hints+'}; }')
(build/"Pair.cs").write_text('static class Pair { public const string Key="'+key+'"; }')
if not args.android_only:
    run(Path(os.environ["WINDIR"])/"Microsoft.NET/Framework64/v4.0.30319/csc.exe",
    "/nologo", "/optimize+", "/codepage:65001", "/out:"+str(dist/"AudioDelivery.exe"),
    root/"windows/Receiver.cs", build/"Pair.cs")
run(jdk/"javac.exe", "-encoding","UTF-8","-source","8","-target","8","-bootclasspath",
    str(bt/"core-lambda-stubs.jar")+os.pathsep+str(platform), "-d",classes,*Path("android").glob("*.java"),build/"Pair.java")
run(jdk/"java.exe","-cp",bt/"lib/d8.jar","com.android.tools.r8.D8","--min-api","29",
    "--lib",platform,"--output",build,*classes.rglob("*.class"))
raw = build/"unsigned.apk"
run(bt/"aapt.exe","package","-f","-M","android/AndroidManifest.xml","-I",platform,"-F",raw)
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
