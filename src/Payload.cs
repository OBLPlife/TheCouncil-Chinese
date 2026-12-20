// Compressed translation edits and new glyphs only. No embedded game files.
using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.IO.Compression;
using System.Reflection;

internal partial class Patch {
    static void Fill(Stream data, byte[] dest, int offset, int count) {
        while (count>0) {
            int n=data.Read(dest,offset,count);
            Check(n>0,"差分数据不完整。");
            offset+=n; count-=n;
        }
    }

    static byte[] Section(int which) {
        int[] limits={32<<20,65535,192<<20,1<<20};
        using (var src=Assembly.GetExecutingAssembly().GetManifestResourceStream("TCZH"))
        using (var r=new BinaryReader(src)) {
            const string magic="TCZH-DELTAS-1\u001a";
            Check(Encoding.ASCII.GetString(r.ReadBytes(magic.Length))==magic,"无法识别补丁数据。");
            for(int i=0;i<limits.Length;i++) {
                int raw=r.ReadInt32(), length=r.ReadInt32();
                Check(raw>0 && raw<=limits[i] && length>0 && length<=limits[i]+65536 &&
                      length<=src.Length-src.Position,"差分长度异常。");
                if(i!=which) {src.Position+=length;continue;}
                using(var mem=new MemoryStream(r.ReadBytes(length),false))
                using(var z=new DeflateStream(mem, CompressionMode.Decompress)) {
                    var bytes=new byte[raw];
                    Fill(z,bytes,0,raw);
                    Check(z.ReadByte()==-1,"差分末尾异常。");
                    return bytes;
                }
            }
            throw new InvalidDataException("缺少差分。");
        }
    }

    // Invert planar storage and references to identical glyph sets before parsing CYF2.
    static MemoryStream GlyphData() {
        var arr=Section(2);
        using(var src=new MemoryStream(arr,false))
        using(var r=new BinaryReader(src)) {
            Check(r.ReadInt32()==0x324e4c50,"不支持的字形压缩格式。");
            int size=r.ReadInt32();
            Check(size>8 && size<=(192<<20),"图集容量异常。");
            var expanded=new byte[size];
            var stream=new MemoryStream(expanded,true);
            var offsets=new List<int>(); var lengths=new List<int>();
            using(var dst=new BinaryWriter(stream,Utf,true)) {
                dst.Write(0x32465943);
                for(;;) {
                    int n=r.ReadInt32();
                    dst.Write(n);
                    if(n==0) break;
                    Check(offsets.Count<64,"字库数量异常。");
                    for(int field=0;field<4;field++) {
                        if(field>0) {n=r.ReadInt32();dst.Write(n);}
                        int cap=field<2 ? 512 : (field==2 ? 16 : 20*0x110000);
                        Check(n>0 && n<=cap && n<=src.Length-src.Position,"字形记录越界。");
                        dst.Write(r.ReadBytes(n));
                    }
                    int code=r.ReadInt32(), item=code<0 ? -(code+1) : -1;
                    Check(code!=0 && item<offsets.Count,"图集引用超出范围。");
                    int bytes=code<0 ? lengths[item] : code;
                    Check(bytes%4==0 && bytes<=size-stream.Position-4,"图集字节数异常。");
                    dst.Write(bytes);
                    int start=(int)stream.Position;
                    if(code<0) Buffer.BlockCopy(expanded,offsets[item],expanded,start,bytes);
                    else {
                        Check(bytes<=src.Length-src.Position,"图集截断。");
                        int p=(int)src.Position;
                        for(int c=0;c<4;c++)
                            for(int j=start+c;j<start+bytes;j+=4) expanded[j]=arr[p++];
                        src.Position+=bytes;
                    }
                    offsets.Add(start);lengths.Add(bytes);stream.Position+=bytes;
                }
                Check(stream.Position==size && src.Position==src.Length,"图集长度不符。");
            }
            stream.Position=0;
            return stream;
        }
    }
}
