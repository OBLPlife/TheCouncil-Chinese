"""用外部提供的 NotoSansSC-VF.ttf 重绘 CYF2 增量图集。仅依赖 Python 和 Pillow。

在源码根目录运行
    python -B tools/redraw_font.py --template data/font.cyf --font NotoSansSC-VF.ttf --aliases data/aliases.json --output rebuilt.cyf --verify

aliases.json 是 UTF-8 的单字映射，例如 {"0xe100":"字"}。模板提供各字体的
字表、字距、尺寸、坐标和通道。旧像素仅供 --verify 对照。工具不增删字符。
省略 --output 可只校验。不同字体版本或 Pillow、FreeType 版本可能导致像素差异。
"""

import argparse
import io
import json
import re
import struct
import sys
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageFont


LENGTH = struct.Struct("<I")
DIMENSIONS = struct.Struct("<4I")
GLYPH = struct.Struct("<I4H3h2B")

# 从未加边的行高取得基线。相同字号的两套字体可能使用不同的行高。
BASELINES = {
    25: 20, 26: 21, 28: 23, 30: 24, 34: 27, 41: 33,
    48: 39, 69: 56, 83: 67, 152: 122, 234: 188,
}
OUTLINE = [x // 2 for x in range(256)]
FILL = [0] + [128 + x // 2 for x in range(1, 256)]


def require(condition, message):
    if not condition:
        raise ValueError(message)


def parse_aliases(data):
    def mapping(pairs):
        result = {}
        for key, value in pairs:
            require(re.fullmatch(r"0[xX][0-9a-fA-F]{4}", key), f"无效的映射键 {key!r}")
            code = int(key, 16)
            require(0xE000 <= code <= 0xF8FF and code not in result,
                    f"映射键不在私用区或有重复 {key}")
            require(isinstance(value, str) and len(value) == 1 and value.isprintable()
                    and not value.isspace(), f"{key} 应映射到一个可见字符")
            result[code] = value
        return result

    aliases = json.loads(data, object_pairs_hook=mapping)
    require(isinstance(aliases, dict), "映射文件应为 JSON 对象")
    return aliases


def faces(data):
    """按顺序读取各组元数据，返回新像素区间。文件内的路径只作标签。"""
    require(data[:4] == b"CYF2", "需要 CYF2 模板")
    view = memoryview(data)
    pos = 4
    labels = set()

    def field(limit, empty=False):
        nonlocal pos
        require(pos + 4 <= len(view), "字段长度截断")
        size, = LENGTH.unpack_from(view, pos)
        pos += 4
        require((size or empty) and size <= limit and pos + size <= len(view),
                f"字段大小异常，偏移 {pos - 4}")
        pos += size
        return view[pos-size:pos]

    while True:
        name = bytes(field(512, empty=True)).decode("utf-8")
        if not name:
            require(labels and pos == len(view), "空模板或结束标记后有多余数据")
            return
        texture = bytes(field(512)).decode("utf-8")
        require(name.endswith(".fnt"), "字体标签无效")
        for label in (name, texture):
            require("\0" not in label and label not in labels, f"无效或重复的标签 {label!r}")
            labels.add(label)
        dims = field(DIMENSIONS.size)
        require(len(dims) == DIMENSIONS.size, "图集尺寸字段缺损")
        old_w, old_h, width, height = DIMENSIONS.unpack(dims)
        require(0 < old_w <= width <= 8192 and 0 < old_h < height <= 8192,
                f"{name} 图集尺寸越界")
        records = field(0x110000 * GLYPH.size)
        require(len(records) % GLYPH.size == 0, f"{name} 字形记录缺损")
        size = (height - old_h) * width * 4
        require(len(field(size)) == size, f"{name} 增量像素区长度不符")
        yield name.rsplit("/", 1)[-1], width, old_h, records, pos - size, pos


def load_face(font_data, size, weight, stroke):
    # 使用单字基本布局，避免按机器上可用的复杂排版库切换渲染路径。
    font = ImageFont.truetype(io.BytesIO(font_data), size, layout_engine=ImageFont.Layout.BASIC)
    font.set_variation_by_axes([weight])
    # 用未分配码点的缺字框检查意外的字体缺字。
    missing, _ = font.getmask2("\U0010ffff", mode="L", anchor="ls", stroke_width=stroke)
    return font, (missing.size, missing.getbbox(), bytes(missing))


def render_cell(face, char, width, height, baseline, stroke):
    font, missing = face
    mask, (dx, dy) = font.getmask2(char, mode="L", anchor="ls", stroke_width=stroke)
    ink = mask.getbbox()
    tile = Image.new("L", (width, height))
    if not ink:
        require(char.isspace(), f"U+{ord(char):04X} 没有可见笔画")
        return tile
    if mask.size == missing[0] and ink == missing[1] and bytes(mask) == missing[2]:
        raise ValueError(f"字体缺少 U+{ord(char):04X}")

    # 先检查完整字形，再将基线原点平移到四边各留一个像素的范围内。
    x0, y0, x1, y1 = ink
    require(x1 - x0 <= width - 2 and y1 - y0 <= height - 2,
            f"U+{ord(char):04X} 超出字格")
    x = min(width - 1 - x1 - dx, max(stroke + 1, 1 - x0 - dx))
    y = min(height - 1 - y1 - dy, max(stroke + baseline - 1, 1 - y0 - dy))
    ImageDraw.Draw(tile).text((x, y), char, font=font, anchor="ls", fill=255,
                              stroke_width=stroke, stroke_fill=255)
    box = tile.getbbox()
    require(box and box[0] > 0 and box[1] > 0 and box[2] < width and box[3] < height
            and box[2] - box[0] == x1 - x0 and box[3] - box[1] == y1 - y0,
            f"U+{ord(char):04X} 笔画裁切")
    if stroke:
        # 选项字体在同一通道内用 1–127 表示描边，128–255 表示填充。
        body = Image.new("L", tile.size)
        ImageDraw.Draw(body).text((x, y), char, font=font, anchor="ls", fill=255)
        require(body.getbbox(), f"U+{ord(char):04X} 缺少填充")
        tile = ImageChops.lighter(tile.point(OUTLINE), body.point(FILL))
    return tile


def redraw(template, font_data, aliases, overrides=None):
    """返回重绘的完整 CYF2 和每组所用的字号、基线及记录数。"""
    overrides = dict(overrides or {})
    result = bytearray()
    summary = []
    used = set()
    for name, stride, old_h, records, start, end in faces(template):
        result.extend(memoryview(template)[len(result):start])
        pixels = bytearray(end - start)
        width, height, xoff, yoff = GLYPH.unpack_from(records)[3:7]
        stroke = -yoff
        require(stroke in (0, 3) and xoff == -1 - stroke, f"{name} 未知描边参数")
        line_height = height - 2 * stroke - 2
        size, baseline = overrides.pop(name, (width - 2 * stroke - 4, BASELINES.get(line_height)))
        require(0 < size <= width and baseline is not None and 0 < baseline <= line_height,
                f"{name} 字号或基线无效，请用 --face 指定")
        weights = (400 if stroke else 500, 900)
        fonts = [load_face(font_data, size, weight, stroke) for weight in weights]
        codes, slots = set(), set()
        for i, record in enumerate(GLYPH.iter_unpack(records)):
            code, x, y, w, h, left, top, advance, page, mask = record
            y -= old_h
            channel = i % 4
            require(32 <= code <= 0x10FFFF and not 0xD800 <= code <= 0xDFFF
                    and code not in codes, f"{name} 码点无效或重复 U+{code:04X}")
            require((w, h, left, top) == (width, height, xoff, yoff) and advance >= 0
                    and x + w <= stride and y >= 0 and (y + h) * stride * 4 <= len(pixels)
                    and page == 0 and mask == 1 << channel and (x, y, channel) not in slots,
                    f"{name} U+{code:04X} 的字格、页或通道无效")
            slots.add((x, y, channel))
            codes.add(code)
            title = 0xE000 <= code <= 0xF8FF
            if title:
                require(code in aliases, f"缺少映射 0x{code:04x}")
                used.add(code)
            char = aliases[code] if title else chr(code)
            tile = render_cell(fonts[title], char, w, h, baseline, stroke)
            raw = tile.tobytes()
            for row in range(h):
                pos = ((y + row) * stride + x) * 4 + channel
                pixels[pos:pos + 4*w:4] = raw[row*w:(row+1)*w]
        require(codes.issuperset(range(32, 127)), f"{name} 缺少基础字符")
        result.extend(pixels)
        summary.append(dict(face=name, size=size, baseline=baseline, stroke=stroke,
                            glyphs=len(codes), pixel_bytes=len(pixels)))
    require(not overrides, f"未找到指定的字体 {', '.join(overrides)}")
    require(used == aliases.keys(), "映射文件包含模板未使用的私用码点")
    result.extend(LENGTH.pack(0))
    return result, summary


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--template", type=Path, required=True, help="已有的 CYF2 文件")
    parser.add_argument("--font", type=Path, required=True, help="外部提供的 NotoSansSC-VF.ttf")
    parser.add_argument("--aliases", type=Path, required=True, help="标题私用码点映射文件")
    parser.add_argument("--face", nargs=3, action="append", default=[], metavar=("NAME", "PX", "BASE"),
                        help="可选，按 .fnt 文件名指定像素字号和基线，可重复")
    parser.add_argument("--output", help="新 CYF2 文件，指定 - 可将二进制写到标准输出")
    parser.add_argument("--verify", action="store_true", help="逐字节比对模板，仅在一致时输出")
    args = parser.parse_args()
    if not args.output and not args.verify:
        parser.error("至少指定 --output 或 --verify")
    try:
        target = Path(args.output) if args.output and args.output != "-" else None
        if target and target.exists():
            raise ValueError(f"输出文件已存在 {target}")
        overrides = {}
        for name, size, baseline in args.face:
            require(name not in overrides, f"重复的字体参数 {name}")
            overrides[name] = int(size), int(baseline)
        template = args.template.read_bytes()
        aliases = parse_aliases(args.aliases.read_bytes())
        result, summary = redraw(template, args.font.read_bytes(), aliases, overrides)
        if args.verify:
            require(result == template, "重绘结果与模板不同，请检查映射、字体文件和渲染库版本")
        if target:
            with target.open("xb") as output:
                output.write(result)
        elif args.output == "-":
            sys.stdout.buffer.write(result)
        count = sum(row["glyphs"] for row in summary)
        status = "，逐字节校验一致" if args.verify else ""
        print(f"{len(summary)} 套字体，{count} 个字形，{len(result)} 字节{status}", file=sys.stderr)
    except (OSError, ValueError, struct.error) as error:
        parser.exit(1, f"重绘失败  {error}\n")


if __name__ == "__main__":
    main()
