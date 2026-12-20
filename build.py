"""Build the standalone x64 WinForms installer with the .NET Framework compiler.
The public source tree is data-free. Unpack an authorized patch without running it,
or pass a private directory from a translation project. Requires Python 3.10+.
"""
import argparse
import base64
import io
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import tempfile
import zlib

ROOT = Path(__file__).resolve().parent
SRC = ROOT / "src"
MAGIC = b"TCZH-DELTAS-1\x1a"
LIMITS = [32 << 20, 65535, 192 << 20, 1 << 20]
NAMES = ["translations.jsonl", "labels.json", "font.cyf", "aliases.json"]
FILES = ["PatchWindow.cs", "Patch.cs", "Config.cs", "CouncilArchive.cs",
         "CouncilFont.cs", "CouncilLabels.cs", "Install.cs", "Payload.cs", "Translation.cs"]


def need(ok, detail):
    if not ok:
        raise ValueError(detail)


def integer(n):
    return struct.pack("<i", n)


def number(f):
    return struct.unpack("<i", f.read(4))[0]


def take(f, n, cap):
    need(0 <= n <= cap, "字段长度越界")
    b = f.read(n)
    need(len(b) == n, "数据被截断")
    return b


def field(b):
    return integer(len(b)) + b


def trans(rows):
    """Keep native keys and only the neighborhood of ambiguous keys. No source text."""
    out = io.BytesIO()
    out.write(integer(len(rows)))
    seen = set()
    for name, key, left, right, text in rows:
        need(name.startswith("data/localization/") and name.endswith("_loc_en_0.db"), "表路径无效")
        need(isinstance(left, list) and isinstance(right, list) and len(left) <= 3 and len(right) <= 3,
             "邻键数量异常")
        need(key and text.strip() and not any("\x00" in v or "\x1f" in v for v in [name, key, *left, *right, text]),
             "空字段或不允许的字符")
        loc = (name, key, "\x1f".join(left), "\x1f".join(right))
        need(loc not in seen, "定位键重复")
        seen.add(loc)
        for part in (*loc, text):
            out.write(field(part.encode()))
    return out.getvalue()


def read_trans(data):
    f = io.BytesIO(data)
    count = number(f)
    need(0 < count <= 500000, "译文数目异常")
    result = []
    for _ in range(count):
        row = [take(f, number(f), 1 << 22).decode() for _ in range(5)]
        for j in (2, 3):
            row[j] = row[j].split("\x1f") if row[j] else []
        result.append(row)
    need(f.read() == b"" and trans(result) == data, "译文复读不一致")
    return result


def font_blocks(data, unpack=False):
    """Transpose BGRA into four planes for better compression. Reference identical faces once."""
    f = io.BytesIO(data)
    need(f.read(4) == (b"PLN2" if unpack else b"CYF2"), "字形差分格式不符")
    out = io.BytesIO()
    if unpack:
        size = number(f)
        need(0 < size <= LIMITS[2], "图集越界")
        out.write(b"CYF2")
    else:
        out.write(b"PLN2" + integer(len(data)))
    prior = []
    while True:
        n = number(f)
        if not n:
            break
        need(len(prior) < 64, "图集项过多")
        key = take(f, n, 512)
        path = take(f, number(f), 512)
        dims = take(f, number(f), 16)
        rec = take(f, number(f), 20 * 0x110000)
        w, h, width, height = struct.unpack("<4I", dims)
        need(0 < w <= width <= 8192 and 0 < h < height <= 8192 and rec and len(rec) % 20 == 0,
             "图集参数无效")
        need(key.endswith(b".fnt") and path.endswith(b".texture.dds"), "图集资源名错误")
        for b in (key, path, dims, rec):
            out.write(field(b))
        length = 4 * width * (height-h)
        n = number(f)
        if unpack:
            need(out.tell() + 4 + length <= size, "图集长度异常")
            if n < 0:
                need(0 <= -1-n < len(prior), "无效图集引用")
                pixels = prior[-1-n]
            else:
                need(n == length, "通道尺寸不匹配")
                pixels = bytearray(n)
                for ch in range(4):
                    pixels[ch::4] = take(f, n//4, n)
            need(len(pixels) == length, "图集引用不一致")
            out.write(integer(length))
            out.write(pixels)
        else:
            need(n == length, "图集尺寸不匹配")
            pixels = take(f, n, LIMITS[2])
            if pixels in prior:
                out.write(integer(-1-prior.index(pixels)))
            else:
                out.write(integer(n))
                for ch in range(4):
                    out.write(pixels[ch::4])
        prior.append(pixels)
    out.write(integer(0))
    need(prior and not f.read(1) and (not unpack or out.tell() == size), "图集尾部异常")
    return out.getvalue()


def compress(raw):
    z = zlib.compressobj(8, zlib.DEFLATED, -15)
    return z.compress(raw) + z.flush()


def payload(data):
    for name in NAMES:
        need((data/name).is_file(), "缺少构建输入 " + name)
    lines = [json.loads(t) for t in (data/NAMES[0]).read_text(encoding="utf-8-sig").splitlines()]
    labels = json.loads((data/NAMES[1]).read_bytes())
    pairs = b"".join(b"\t".join(base64.b64encode(x.encode()) for x in r) + b"\n" for r in labels)
    raw = (data/NAMES[2]).read_bytes()
    planes = font_blocks(raw)
    legend = (data/NAMES[3]).read_bytes()
    need(isinstance(json.loads(legend), dict) and font_blocks(planes, True) == raw, "字体往返检查失败")
    values = [trans(lines), pairs, planes, legend]
    need(read_trans(values[0]) == lines, "文本往返检查失败")
    out = io.BytesIO()
    out.write(MAGIC)
    for raw, limit in zip(values, LIMITS, strict=True):
        need(0 < len(raw) <= limit, "载荷大小异常")
        out.write(integer(len(raw)) + field(compress(raw)))
    return out.getvalue()


def from_exe(exe):
    # Read our data envelope only. Never start or load an input executable as code.
    need(0 < exe.stat().st_size <= 256 << 20, "输入文件大小异常")
    b = exe.read_bytes()
    need(b.startswith(b"MZ") and b.count(MAGIC) == 1, "无法识别补丁数据")
    start = b.index(MAGIC)
    f = io.BytesIO(b[start+len(MAGIC):])
    sections = []
    for limit in LIMITS:
        n = number(f)
        need(0 < n <= limit, "不支持的资源长度")
        packed = take(f, number(f), limit+65536)
        d = zlib.decompressobj(-15)
        chunk = d.decompress(packed, n+1)
        need(d.eof and not d.unused_data and len(chunk) == n, "资源解压失败")
        sections.append(chunk)
    return sections, b[start:start + len(MAGIC) + f.tell()]


def unpack_data(exe, output):
    (changes, pairs, planes, legend), _ = from_exe(exe)
    rows = read_trans(changes)
    labels = [[base64.b64decode(v, validate=True).decode() for v in t.split(b"\t")] for t in pairs.splitlines()]
    need(all(len(t) == 2 for t in labels) and isinstance(json.loads(legend), dict), "元数据不完整")
    values = ["".join(json.dumps(t, ensure_ascii=False, separators=(",", ":"))+"\n" for t in rows).encode(),
              (json.dumps(labels, ensure_ascii=False, indent=2)+"\n").encode(), font_blocks(planes, True), legend]
    output.mkdir(parents=True, exist_ok=False)
    for name, raw in zip(NAMES, values, strict=True):
        (output/name).write_bytes(raw)
    print("已导出可编辑的差分数据", output, len(rows))


def build(data, dest):
    version = re.search(r'const string Version = "([0-9.]+)";', (SRC/"Config.cs").read_text(encoding="utf8"))[1]
    exe = dest / ("TheCouncil_CN_ZH_v" + version + ".exe")
    dest.mkdir(parents=True, exist_ok=True)
    compiler = Path(os.environ.get("WINDIR", r"C:\Windows")) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    need(compiler.is_file(), "需要 Windows x64 自带的 .NET Framework 4.x 编译器")
    bundle = payload(data)
    with tempfile.TemporaryDirectory(dir=dest) as tmp:
        stage = Path(tmp).resolve()
        (stage/"data.bin").write_bytes(bundle)
        args = [str(compiler), "/nologo", "/optimize+", "/target:winexe", "/platform:x64", "/codepage:65001",
                "/out:"+exe.name, "/resource:data.bin,TCZH", "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll",
                "/win32manifest:"+str(SRC/"app.manifest"),
                "/resource:"+str(ROOT/"LICENSE")+",LICENSE",
                "/resource:"+str(ROOT/"NotoSansSC-OFL.txt")+",NotoSansSC-OFL.txt",
                "/resource:"+str(ROOT/"NOTICE.md")+",NOTICE.md", *[str(SRC/f) for f in FILES]]
        subprocess.run(args, cwd=stage, check=True)
        got = stage/exe.name
        need(from_exe(got)[1] == bundle, "生成文件的内嵌资源不一致")
        need(all((ROOT/f).read_bytes() in got.read_bytes() for f in ("LICENSE","NotoSansSC-OFL.txt","NOTICE.md")),
             "缺少署名或许可")
        got.replace(exe)
    print(exe, exe.stat().st_size, "bytes")


def main():
    cli = argparse.ArgumentParser(description="The Council 简体中文补丁构建工具")
    sub = cli.add_subparsers(dest="mode", required=True)
    make = sub.add_parser("build", help="从获准的中文差分数据生成 EXE")
    make.add_argument("--data", type=Path, default=ROOT/"data")
    make.add_argument("--out", type=Path, default=ROOT/"dist")
    take = sub.add_parser("unpack", help="从本项目的补丁中提取可编辑差分，不运行 EXE")
    take.add_argument("exe", type=Path)
    take.add_argument("--out", type=Path, default=ROOT/"data")
    args = cli.parse_args()
    if args.mode == "unpack":
        unpack_data(args.exe, args.out)
    else:
        build(args.data, args.out)


if __name__ == "__main__":
    main()
