import hashlib
import io
import json
import pathlib
import re
import sys
import zipfile
import subprocess

HERE = pathlib.Path(__file__).resolve().parent
BASE = pathlib.Path(sys.argv[1])
OUT = pathlib.Path(sys.argv[2])
WORK = OUT.parent / "verified-package"
sha = lambda b: hashlib.sha256(b).hexdigest()
assert sha(BASE.read_bytes()) == "c03f1d37cd2e88cbef77f697ddc192e9dcb50f81443f1baa55e8d58861491aa0", "Previous public release digest changed"
canonical = (HERE / "verified-files.sha256").read_bytes()
assert sha(canonical) == "056e242dacb071dd298fcb17c3602a119e37b0e2d525b8be5afafce560b77ecf", "Not the approved Windows artifact manifest"
expected = {}
for line in canonical.decode("ascii").splitlines():
    match = re.fullmatch(r"([a-f0-9]{64})  (.+)", line)
    assert match, line
    digest, name = match.groups()
    path = pathlib.PurePosixPath(name)
    assert not path.is_absolute() and ".." not in path.parts and "\\" not in name
    assert name not in expected and name not in {"SHA256SUMS.txt", "Payload/SourceBundle.zip"}
    expected[name] = digest
assert len(expected) == 180

payload = HERE / "release-payload"
delta = {p.relative_to(payload).as_posix(): p.read_bytes() for p in payload.rglob("*") if p.is_file()}
assert set(delta) <= set(expected) and len(delta) == 18
with zipfile.ZipFile(BASE) as previous:
    assert previous.testzip() is None
    assert len(previous.namelist()) == len(set(previous.namelist()))
    assert json.loads(previous.read("manifest.json"))["version"] == "14.9.60"
    files = {name: delta[name] if name in delta else previous.read(name) for name in expected}
for name, data in files.items():
    assert sha(data) == expected[name], f"Source differs from Windows-verified artifact: {name}"
assert json.loads(files["manifest.json"])["version"] == "14.9.61"

# Only archive metadata is rebuilt. All 180 ordinary files must match the
# successful Windows artifact, including the complete source and installer.
buf = io.BytesIO()
with zipfile.ZipFile(buf, "w", zipfile.ZIP_DEFLATED) as bundle:
    for name in sorted(files):
        if name.startswith("Source/"):
            bundle.writestr(name.removeprefix("Source/"), files[name])
files["Payload/SourceBundle.zip"] = buf.getvalue()
with zipfile.ZipFile(io.BytesIO(files["Payload/SourceBundle.zip"])) as bundle:
    assert bundle.testzip() is None
    source_files = {name.removeprefix("Source/"): data for name, data in files.items() if name.startswith("Source/")}
    assert set(bundle.namelist()) == set(source_files)
    assert all(bundle.read(name) == data for name, data in source_files.items())
files["SHA256SUMS.txt"] = ("\r\n".join(f"{sha(data)}  {name}" for name, data in sorted(files.items())) + "\r\n").encode("ascii")
assert len(files) == 182
assert not WORK.exists()
for name, data in files.items():
    p = WORK / name
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_bytes(data)
subprocess.run([sys.executable, str(WORK / "Tests/verify_package.py")], check=True, cwd=WORK)
with zipfile.ZipFile(OUT, "w", zipfile.ZIP_DEFLATED) as archive:
    for name, data in sorted(files.items()):
        archive.writestr(name, data)
with zipfile.ZipFile(OUT) as archive:
    assert archive.testzip() is None
    assert set(archive.namelist()) == set(files)
    assert all(archive.read(name) == data for name, data in files.items())
print(f"Verified 180 original file hashes, 181 package hashes; 182 files. SHA256: {sha(OUT.read_bytes())}")
