"""重新打包 SCF 代码包：index.js + scf_bootstrap（后者必须带可执行位）。

Windows 上压缩工具容易把换行改成 CRLF、把权限位丢掉，云函数启动就报
"Permission denied" —— 这里显式写死 LF 与 0o755。

用法：python build-zip.py
"""
import pathlib
import zipfile

root = pathlib.Path(__file__).resolve().parent
out = root / "index.zip"

with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for name, mode in (("scf_bootstrap", 0o755), ("index.js", 0o644)):
        info = zipfile.ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0))
        info.external_attr = (0o100000 | mode) << 16
        info.compress_type = zipfile.ZIP_DEFLATED
        data = (root / name).read_bytes().replace(b"\r\n", b"\n")
        z.writestr(info, data)

print(f"{out.name}: {out.stat().st_size} bytes")
with zipfile.ZipFile(out) as z:
    for i in z.infolist():
        print(f"  {i.filename:<16} {i.file_size:>6}  mode={oct(i.external_attr >> 16)}")
