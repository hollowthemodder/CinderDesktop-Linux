$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root "dist"
$pub = Join-Path $dist "linux-x64"
$tgz = Join-Path $dist "CinderCode-linux-x64.tar.gz"

Write-Host "1/2 Publishing CinderCode (Release linux-x64)..."
if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }
dotnet publish (Join-Path $root "CinderCode.Linux\CinderCode.Linux.csproj") `
    -c Release -r linux-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None -p:DebugSymbols=false `
    -o $pub

Copy-Item (Join-Path $root "CinderCode.Linux\install.sh") (Join-Path $pub "install.sh") -Force
Copy-Item (Join-Path $root "CinderCode\Assets\icon.png") (Join-Path $pub "icon.png") -Force

Write-Host "2/2 Creating CinderCode-linux-x64.tar.gz..."
if (Test-Path $tgz) { Remove-Item $tgz -Force }
$py = Get-Command python -ErrorAction SilentlyContinue
if ($py) {
    @'
import io, os, sys, tarfile
pub, tgz = sys.argv[1], sys.argv[2]
exec_names = {"CinderCode", "install.sh"}
with tarfile.open(tgz, "w:gz") as tf:
    for name in sorted(os.listdir(pub)):
        full = os.path.join(pub, name)
        ti = tf.gettarinfo(full, arcname=name)
        ti.uid = 0
        ti.gid = 0
        ti.uname = "root"
        ti.gname = "root"
        if ti.isfile():
            ti.mode = 0o755 if name in exec_names else 0o644
            if name == "install.sh":
                data = open(full, "rb").read().replace(b"\r\n", b"\n")
                ti.size = len(data)
                tf.addfile(ti, io.BytesIO(data))
            else:
                with open(full, "rb") as f:
                    tf.addfile(ti, f)
        else:
            tf.addfile(ti)
'@ | & $py.Source - $pub $tgz
    if ($LASTEXITCODE -ne 0) { throw "Python tar creation failed with exit code $LASTEXITCODE" }
} else {
    tar -czf $tgz -C $pub .
}

Get-Item $tgz | Select-Object FullName, @{N="SizeMB";E={[math]::Round($_.Length / 1MB, 1)}}
