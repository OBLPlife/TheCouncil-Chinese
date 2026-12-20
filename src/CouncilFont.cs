// The Council project: rebuild BMF v3 and DX10 BGRA textures from the player's
// own GUI package and CYF1 additions or CYF2 text faces. No filesystem or rendering API.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

internal static class CouncilFont {
    const int AtlasLimit = 8192;
    const int Stride = 20;
    const int DdsHeader = 148;
    static readonly UTF8Encoding Utf = new UTF8Encoding(false, true);
    static void Need(bool ok, string message) {
        if (!ok) throw new InvalidDataException("字形适配失败 " + message);
    }
    static int U16(byte[] b, int pos) { return BitConverter.ToUInt16(b, pos); }
    static int I32(byte[] b, int pos) { return BitConverter.ToInt32(b, pos); }
    static void Put16(byte[] b, int pos, int value) {
        Buffer.BlockCopy(BitConverter.GetBytes(checked((ushort)value)), 0, b, pos, 2);
    }
    static void Put32(byte[] b, int pos, int value) {
        Buffer.BlockCopy(BitConverter.GetBytes(value), 0, b, pos, 4);
    }

    static int Size(BinaryReader reader, int ceiling, bool empty) {
        int n = reader.ReadInt32();
        Need(n >= (empty ? 0 : 1) && n <= ceiling &&
             n <= reader.BaseStream.Length - reader.BaseStream.Position, "差分字段长度异常");
        return n;
    }
    static void Fill(BinaryReader reader, byte[] target, int offset, int count) {
        while (count > 0) {
            int n = reader.Read(target, offset, count);
            Need(n > 0, "差分截断");
            count -= n; offset += n;
        }
    }
    static byte[] Bytes(BinaryReader reader, int n) {
        var bytes = new byte[n];
        Fill(reader,bytes,0,n);
        return bytes;
    }
    static string Key(BinaryReader reader, int n) {
        var key = Utf.GetString(Bytes(reader,n));
        Need(key.Length > 0 && key.IndexOf('\0') == -1, "差分路径无效");
        return key;
    }

    // Store offsets into the original stream. Preserve all blocks (including kerning)
    // and their order, only changing the dimensions and the character block.
    sealed class Descriptor {
        internal readonly int common, chars, charsSize, stroke;
        internal readonly string texture;
        internal readonly HashSet<uint> codes = new HashSet<uint>();
        internal Descriptor(byte[] b, int w, int h) {
            Need(b.Length >= 4 && I32(b,0) == 0x03464d42, "BMF v3 文件头不符");
            var parts = new Dictionary<byte,int>();
            int pos = 4;
            while (pos < b.Length) {
                Need(b.Length - pos >= 5 && !parts.ContainsKey(b[pos]), "BMF 块重复或不完整");
                int length = I32(b,pos+1);
                Need(length >= 0 && length <= b.Length - pos - 5, "BMF 块越界");
                parts.Add(b[pos],pos+5);
                pos += 5+length;
            }
            for (byte id=1; id<=4; ++id) Need(parts.ContainsKey(id), "BMF 缺少必需块");
            common = parts[2]; chars = parts[4]; charsSize = I32(b,chars-4);
            int info = parts[1], pages = parts[3], size = I32(b,pages-4);
            Need(I32(b,info-4) >= 14 && I32(b,common-4) >= 15 && charsSize % Stride == 0, "BMF 基础块格式不符");
            Need(U16(b,common) > 0 && U16(b,common+2) <= U16(b,common) &&
                 U16(b,common+4) == w && U16(b,common+6) == h &&
                 U16(b,common+8) == 1, "原始图集大小或页数不匹配");
            stroke = b[info+13];
            Need(size > 1 && b[pages+size-1] == 0, "BMF 缺少纹理名");
            string name = Utf.GetString(b,pages,size).TrimEnd('\0').ToLowerInvariant();
            Need(name.EndsWith(".dds",StringComparison.Ordinal) && name.IndexOf('\0') < 0, "BMF 纹理绑定不符");
            texture = "data/gui/textures/" + name.Replace(".dds","_0.texture.dds");
            for (int i = chars; i < chars+charsSize; i += Stride) {
                Need(codes.Add(BitConverter.ToUInt32(b,i)) && b[i+18] == 0 &&
                     U16(b,i+4)+U16(b,i+8) <= w && U16(b,i+6)+U16(b,i+10) <= h, "原始字形重复或越界");
            }
        }
        internal byte[] Extend(byte[] old, byte[] records, int width, int height) {
            int end = chars+charsSize;
            byte[] next = new byte[checked(old.Length+records.Length)];
            Buffer.BlockCopy(old,0,next,0,end);
            Buffer.BlockCopy(records,0,next,end,records.Length);
            Buffer.BlockCopy(old,end,next,end+records.Length,old.Length-end);
            int shift = common > chars ? records.Length : 0;
            Put16(next,common+shift+4,width);
            Put16(next,common+shift+6,height);
            Put32(next,chars-4,charsSize+records.Length);
            var after = new Descriptor(next,width,height);
            Need(after.codes.SetEquals(codes) && after.texture == texture, "BMF 字形复读不符");
            return next;
        }
        // CYF2 only. The supplied records are newly rendered outlines, never copies
        // of the original artwork. Retain control slots and unsupported letters.
        internal byte[] Redraw(byte[] old, byte[] records, int width, int height) {
            var replace = new Dictionary<uint,int>();
            for (int i=0; i<records.Length; i+=Stride) replace.Add(BitConverter.ToUInt32(records,i),i);
            for (uint c=32;c<127;c++) Need(replace.ContainsKey(c),"正文缺少基础字形");
            var used = new HashSet<uint>();
            using (var dest = new MemoryStream())
            using (var stream = new BinaryWriter(dest)) {
                stream.Write(old,0,4);
                for (int start=4;start<old.Length;) {
                    int tag=old[start], size=I32(old,start+1), first=start+5, last=first+size;
                    stream.Write((byte)tag);
                    long address=dest.Position;
                    stream.Write(0);
                    if (tag==4) {
                        for (int j=first;j<last;j+=Stride) {
                            uint cp=BitConverter.ToUInt32(old,j);
                            int off;
                            if (replace.TryGetValue(cp,out off)) {
                                stream.Write(records,off,Stride); used.Add(cp);
                            } else stream.Write(old,j,Stride);
                        }
                        for (int j=0;j<records.Length;j+=Stride)
                            if (!used.Contains(BitConverter.ToUInt32(records,j))) stream.Write(records,j,Stride);
                    } else if (tag==5) {
                        Need(size%10==0,"字距记录残缺");
                        for (int j=first;j<last;j+=10) {
                            if (replace.ContainsKey(BitConverter.ToUInt32(old,j)) ||
                                replace.ContainsKey(BitConverter.ToUInt32(old,j+4))) continue;
                            stream.Write(old,j,10);
                        }
                    } else if (tag==2) {
                        stream.Write(old,first,4); stream.Write((ushort)width); stream.Write((ushort)height);
                        stream.Write(old,first+8,size-8);
                    } else stream.Write(old,first,size);
                    long end=dest.Position;
                    dest.Position=address;stream.Write(checked((int)(end-address-4)));dest.Position=end;
                    start=last;
                }
                byte[] next=dest.ToArray();var after=new Descriptor(next,width,height);
                Need(after.codes.SetEquals(codes) && after.texture==texture,"重绘字形复读不符");
                return next;
            }
        }
    }

    static void CheckDds(byte[] b, int w, int h) {
        Need(b.Length == DdsHeader+4*w*h && I32(b,0) == 0x20534444 && I32(b,4) == 124 &&
             I32(b,12) == h && I32(b,16) == w && I32(b,20) == w*4 &&
             I32(b,76) == 32 && I32(b,84) == 0x30315844 && I32(b,128) == 87 &&
             I32(b,132) == 3 && I32(b,140) == 1, "DDS 尺寸、通道格式或资源类型不符");
    }
    static byte[] ExtendTexture(BinaryReader data, byte[] original, int w, int h, int width, int height, int inputWidth) {
        CheckDds(original,w,h);
        int tail = checked(4*inputWidth*(height-h));
        Need(Size(data,tail,false) == tail, "图集像素长度不符");
        var next = new byte[checked(DdsHeader+4*width*height)];
        Buffer.BlockCopy(original,0,next,0,DdsHeader);
        Put32(next,12,height);
        Put32(next,16,width);
        Put32(next,20,4*width);
        for (int row = 0; row < h; ++row) {
            Buffer.BlockCopy(original,DdsHeader+4*row*w,next,DdsHeader+4*row*width,4*w);
        }
        if(width==inputWidth) Fill(data,next,DdsHeader+4*width*h,tail);
        else for(int row=h;row<height;row++) Fill(data,next,DdsHeader+4*width*row,4*inputWidth);
        CheckDds(next,width,height);
        return next;
    }

    static bool TextSlot(int code) {
        return (code>=32 && code<=126) || (code>=160 && code<=0x24f && code!=173)
            || (code>=0x2000 && code<=0x206f) || (code>=0x20a0 && code<=0x20cf);
    }
    static void VerifyNew(Descriptor f, byte[] records, byte[] texture, int oldHeight, int width, int height, bool redraw) {
        var slots = new HashSet<long>();
        var seen = new HashSet<int>();
        for (int i = 0; i < records.Length; i += Stride) {
            int code = I32(records,i);
            int x = U16(records,i+4), y = U16(records,i+6);
            int cw = U16(records,i+8), ch = U16(records,i+10);
            int page = records[i+18], mask = records[i+19], channel = (i / Stride) % 4;
            Need(seen.Add(code) && code <= 0x10ffff && (code < 0xd800 || code > 0xdfff) &&
                 ((code>127 && f.codes.Add((uint)code)) ||
                 (redraw && TextSlot(code) && f.codes.Contains((uint)code))), "字形无效或与保留字形冲突");
            Need(cw > 0 && ch > 0 && x+cw <= width && y >= oldHeight && y+ch <= height &&
                 page == 0 && mask == (1<<channel) &&
                 slots.Add(((long)y*width+x)*4+channel), "新增字形页、通道或坐标异常");
            Need(BitConverter.ToInt16(records,i+12) == -1-f.stroke &&
                 BitConverter.ToInt16(records,i+14) == -f.stroke &&
                 BitConverter.ToInt16(records,i+16) >= 0, "新增字形度量与原字体不匹配");
            bool ink = Char.IsWhiteSpace(Char.ConvertFromUtf32(code),0);
            for (int row=0; !ink && row<ch; ++row) {
                int start = DdsHeader+4*((y+row)*width+x)+channel;
                for (int col=0; col<cw; ++col) if (texture[start+4*col] != 0) { ink=true; break; }
            }
            Need(ink, "新增字形没有有效像素");
        }
    }
    // Use a reversible byte projection; this layout contains single-byte accents
    // even in the release whose XML declaration says UTF-8. No XML serialization.
    internal static byte[] SubtitleWidth(byte[] raw) {
        if (raw.Length>4194304) return raw;
        var encoding=Encoding.GetEncoding(28591);
        var s=encoding.GetString(raw);
        if (s.Contains("<!") || s.IndexOf('\0')>=0) return raw;
        var doc=new System.Xml.XmlDocument();
        doc.XmlResolver=null;
        try {
            var settings=new System.Xml.XmlReaderSettings();
            settings.DtdProcessing=System.Xml.DtdProcessing.Prohibit;
            settings.XmlResolver=null;
            using(var xml=System.Xml.XmlReader.Create(new StringReader(s),settings)) doc.Load(xml);
        } catch(System.Xml.XmlException) { return raw; }
        System.Xml.XmlNodeList hosts=doc.SelectNodes("//Child[@name='content_subtitle']");
        if(hosts.Count!=1 || ((System.Xml.XmlElement)hosts[0]).GetAttribute("proto")!="Dummy") return raw;
        var host=hosts[0];
        var backs=host.SelectNodes(".//Child[@name='fond_subtitle']");
        if(backs.Count!=1 || backs[0].ParentNode!=host || ((System.Xml.XmlElement)backs[0]).GetAttribute("proto")!="Image")return raw;
        var subs=backs[0].SelectNodes(".//Child[@name='subtitles']");
        if(subs.Count!=1 || subs[0].ParentNode!=backs[0] || ((System.Xml.XmlElement)subs[0]).GetAttribute("proto")!="Label")return raw;
        var sub=subs[0];
        if(!Number(host,"Anchor","scale_x",0.5) || !Number(host,"Position","scale_x",0.5)
           || !Number(host,"Size","scale_x",0) || !Number(sub,"Size","scale_x",-1)
           || Attr(sub,"Font","value")!="montserat_25" || Attr(sub,"HorizontalAlignment","value")!="CENTER")return raw;
        var old=Attr(host,"Size","offset_x");
        if(!System.Text.RegularExpressions.Regex.IsMatch(old,@"\A[1-9][0-9]{1,3}(?:[.][0-9]{1,8})?\z")
           || Double.Parse(old,System.Globalization.CultureInfo.InvariantCulture)>=1240)return raw;
        const string mark="name=\"content_subtitle\"";
        int start=s.IndexOf(mark,StringComparison.Ordinal);
        if (start<0 || start!=s.LastIndexOf(mark,StringComparison.Ordinal))return raw;
        start+=mark.Length;
        int end=s.IndexOf("<Child",start,StringComparison.Ordinal);
        if(end<0)return raw;
        var found=System.Text.RegularExpressions.Regex.Matches(s.Substring(start,end-start),
            "<Size\\s+[^<>]*?\\boffset_x=\"([0-9.]+)\"");
        if(found.Count!=1 || found[0].Groups[1].Value!=old)return raw;
        int pos=start+found[0].Groups[1].Index;
        return encoding.GetBytes(s.Substring(0,pos)+"1240.000000"+s.Substring(pos+old.Length));
    }
    static string Attr(System.Xml.XmlNode node,string name,string key) {
        var nodes=node.SelectNodes(name);
        return nodes.Count==1?((System.Xml.XmlElement)nodes[0]).GetAttribute(key):"";
    }
    static bool Number(System.Xml.XmlNode node,string name,string key,double target) {
        double x;
        return Double.TryParse(Attr(node,name,key),System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,out x) && x==target;
    }
    internal static Dictionary<string,byte[]> Rebuild(CouncilArchive gui, BinaryReader data) {
        try {
            Need(BitConverter.IsLittleEndian && data.BaseStream.CanSeek, "字形流不可用");
            uint header=data.ReadUInt32();
            bool redraw=header==0x32465943;
            Need(header==0x31465943 || redraw,"CYF 文件头不符");
            var edits = new Dictionary<string,byte[]>(StringComparer.Ordinal);
            for (;;) {
                int n = Size(data,512,true);
                if (n == 0) break;
                string key = Key(data,n), path = Key(data,Size(data,512,false));
                Need(key.EndsWith(".fnt",StringComparison.Ordinal)
                     && !edits.ContainsKey(key) && !edits.ContainsKey(path), "字体对象缺失或重复");
                Need(Size(data,16,false) == 16, "图集元数据长度不符");
                int w=data.ReadInt32(), h=data.ReadInt32(), width=data.ReadInt32(), height=data.ReadInt32();
                Need(w>0 && h>0 && width>=w && height>h && width<=AtlasLimit && height<=AtlasLimit,
                     "图集尺寸无效");
                int z = Size(data,Stride*0x110000,false);
                Need(z%Stride == 0, "新增字形记录缺损");
                byte[] records = Bytes(data,z);
                if(!gui.Contains(key) && !gui.Contains(path)) {
                    int skip=checked(4*width*(height-h));
                    Need(Size(data,skip,false)==skip,"缺失字体的字形数据长度不符");
                    data.BaseStream.Position+=skip;
                    continue;
                }
                // Rebase appended rows on the player's original page, preserving all local pixels.
                byte[] font=gui.Read(key), original=gui.Read(path);
                Need(original.Length>=DdsHeader,"缺少原纹理头");
                int localW=I32(original,16),localH=I32(original,12),inputWidth=width;
                Need(localW>0 && localW<=AtlasLimit && localH>0 && localH<=AtlasLimit,"本机纹理尺寸异常");
                var desc=new Descriptor(font,localW,localH);
                Need(desc.texture==path,"差分和原字体的纹理引用不匹配");
                width=Math.Max(width,localW);
                height=localH+(height-h);
                Need(height<=AtlasLimit,"扩展后超出图集容量");
                if(h!=localH) for(int j=6;j<records.Length;j+=Stride)
                    Put16(records,j,U16(records,j)-h+localH);
                byte[] texture=ExtendTexture(data,original,localW,localH,width,height,inputWidth);
                VerifyNew(desc,records,texture,localH,width,height,redraw);
                edits.Add(key,redraw?desc.Redraw(font,records,width,height):desc.Extend(font,records,width,height));
                edits.Add(path,texture);
            }
            Need(edits.Count > 0 && data.BaseStream.Position == data.BaseStream.Length, "差分为空或末尾有未读取数据");
            const string layout="data/gui/layouts/ingame_new_0.layout";
            if(redraw && gui.Contains(layout)) {
                byte[] original=gui.Read(layout), adjusted=SubtitleWidth(original);
                if(!Object.ReferenceEquals(original,adjusted)) edits.Add(layout,adjusted);
            }
            return edits;
        } catch (EndOfStreamException) {
            throw new InvalidDataException("字形差分异常截断。");
        } catch (DecoderFallbackException) {
            throw new InvalidDataException("字形路径不是有效 UTF-8。");
        }
    }
}
