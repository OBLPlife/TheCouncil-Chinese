// Original CyaTech adapter for the game-specific GLM project.
// No game archive, executable or unmodified font asset is embedded.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

internal sealed class CouncilArchive {
    const int Header = 520, Step = 524;
    internal static readonly UTF8Encoding Utf = new UTF8Encoding(false, true);
    readonly byte[] bytes;
    readonly List<string> order = new List<string>();
    readonly Dictionary<string,string> localNames = new Dictionary<string,string>(StringComparer.Ordinal);
    readonly Dictionary<string, Segment> spans = new Dictionary<string, Segment>(StringComparer.Ordinal);
    struct Segment {
        internal int pos, size;
        internal Segment(int start, int count) {pos = start; size = count;}
    }
    internal IEnumerable<string> Names { get { return order.AsReadOnly(); } }
    internal bool Contains(string key) { return spans.ContainsKey(key); }
    internal static void Need(bool ok, string why) {
        if (!ok) throw new InvalidDataException(why);
    }
    internal CouncilArchive(byte[] blob) {
        bytes = blob;
        Need(BitConverter.IsLittleEndian && bytes.Length >= Header && BitConverter.ToUInt32(blob, 0) == 0x01439855, "CPK 文件头不符");
        int n = BitConverter.ToInt32(blob, 4);
        Need(n > 0 && n <= 100000 && n <= (blob.Length - Header) / Step, "CPK 目录长度异常");
        int cur = Header + n * Step;
        for (int i = 0; i < n; ++i) {
            int p = Header + i * Step;
            int size = BitConverter.ToInt32(blob, p);
            long off = BitConverter.ToInt64(blob, p + 4);
            int start = p + 12, end = Array.IndexOf<byte>(blob, 0, start, 512);
            string localName = Utf.GetString(blob, start, end < 0 ? 512 : end - start);
            string path = localName.Replace('\\','/').ToLowerInvariant();
            Need(off == cur && size >= 0 && size <= blob.Length - cur, "CPK 条目越界或不连续 " + path);
            Need(path.Length > 0 && !spans.ContainsKey(path), "CPK 路径为空或重复 " + path);
            // Internal names never become operating-system paths.
            spans.Add(path, new Segment(cur, size));
            localNames.Add(path,localName);
            order.Add(path);
            cur += size;
        }
        Need(cur == blob.Length, "CPK 尾部出现未识别数据");
    }
    internal byte[] Read(string name) {
        Segment s;
        Need(spans.TryGetValue(name, out s), "CPK 找不到成员 " + name);
        var b = new byte[s.size];
        Buffer.BlockCopy(bytes, s.pos, b, 0, s.size);
        return b;
    }
    internal byte[] Overlay(Dictionary<string,byte[]> edits, int maxSize) {
        // Mirror trial.overlay. A standalone CPK contains just the changed members,
        // with names encoded afresh and all unused bytes in those name slots cleared.
        var changed = new List<string>();
        long length = Header;
        foreach (var item in edits) {
            Need(spans.ContainsKey(item.Key) && item.Value != null, "待替换 CPK 项不匹配 " + item.Key);
        }
        foreach (string path in order) {
            byte[] v;
            if (!edits.TryGetValue(path, out v)) continue;
            Segment s = spans[path];
            bool same = s.size == v.Length;
            for (int k = 0; same && k < v.Length; ++k) same = bytes[s.pos+k] == v[k];
            if (same) continue;
            length += Step + (long)v.Length;
            Need(length <= maxSize, "叠加包超过容量");
            changed.Add(path);
        }
        Need(changed.Count > 0, "未检测到可写入叠加包的变化，请检查游戏是否已被修改。");
        var result = new byte[(int)length];
        Buffer.BlockCopy(bytes, 0, result, 0, Header);
        Buffer.BlockCopy(BitConverter.GetBytes(changed.Count), 0, result, 4, 4);
        int cur = Header + changed.Count * Step;
        for (int i = 0; i < changed.Count; ++i) {
            string key = changed[i];
            byte[] v = edits[key], name = Utf.GetBytes(localNames[key]);
            Need(name.Length <= 512, "成员名称过长");
            int p = Header + i * Step;
            Buffer.BlockCopy(BitConverter.GetBytes(v.Length), 0, result, p, 4);
            Buffer.BlockCopy(BitConverter.GetBytes((long)cur), 0, result, p + 4, 8);
            Buffer.BlockCopy(name, 0, result, p + 12, name.Length);
            Buffer.BlockCopy(v, 0, result, cur, v.Length);
            cur += v.Length;
        }
        Need(cur == result.Length, "CPK 重建长度不符");
        var reopened = new CouncilArchive(result);
        for (int i = 0; i < changed.Count; ++i) {
            string key = changed[i];
            Need(reopened.order[i] == key, "CPK 重建顺序不符");
            Segment s = reopened.spans[key];
            byte[] v = edits[key];
            Need(s.size == v.Length, "CPK 重建成员长度不符 " + key);
            for (int k = 0; k < v.Length; k++)
                if (v[k] != result[s.pos+k]) throw new InvalidDataException("CPK 重建成员内容不符 " + key);
        }
        return result;
    }
}

internal sealed class Dsmgr {
    readonly byte[] raw;
    readonly int head;
    readonly int[] sizes;
    internal readonly string[] Values;
    static void Need(bool ok, string why) {CouncilArchive.Need(ok, "DSMGR " + why);}
    static void Label(BinaryReader r, string value) {
        Need(r.ReadInt32() == value.Length && CouncilArchive.Utf.GetString(r.ReadBytes(value.Length)) == value, "字段名不符");
    }
    static void Column(BinaryReader r, string name, int type) {
        Label(r, name);
        Need(r.ReadByte() == 1 && r.ReadInt32() == type && r.ReadInt32() == 1, "字段类型不符 " + name);
    }
    internal Dsmgr(byte[] data, bool toc) {
        raw = data;
        using (var s = new MemoryStream(raw, false))
        using (var r = new BinaryReader(s)) {
            const string magic = "GAMENAME_DSMGR2010100801";
            Need(CouncilArchive.Utf.GetString(r.ReadBytes(magic.Length)) == magic && r.ReadInt32() == 1, "标识不符");
            Label(r, "Entries");
            Need(r.ReadInt32() == 2, "列数不符");
            Column(r, toc ? "Key" : "Index", toc ? 3 : 0);
            Column(r, toc ? "Database" : "Content", toc ? 3 : 5);
            int bytes = r.ReadInt32();
            Need(bytes >= 0 && bytes % 8 == 0 && bytes <= s.Length - s.Position - 12, "索引长度不符");
            int n = bytes / 8;
            for (int i = 0; i < n; ++i)
                Need(r.ReadInt32() == (toc ? 2*i : i) && r.ReadInt32() == (toc ? 2*i+1 : i), "非线性索引");
            n *= toc ? 2 : 1;
            Need(r.ReadInt32() == 0 && r.ReadInt32() == n && 4L*n + 4 <= s.Length - s.Position, "文本项数不符");
            head = (int)s.Position;
            sizes = new int[n];
            long sum = 0;
            for (int i = 0; i < n; ++i) {
                int z = sizes[i] = r.ReadInt32();
                Need(z >= 0, "负长度");
                sum += z;
            }
            Need(r.ReadInt32() == sum && sum == s.Length - s.Position, "字符串池长度不符");
            int pos = (int)s.Position;
            Values = new string[n];
            for (int i = 0; i < n; ++i) {
                int z = sizes[i];
                Need(z == 0 || Array.IndexOf<byte>(raw, 0, pos, z) == pos + z - 1, "终止符异常");
                Values[i] = z == 0 ? "" : CouncilArchive.Utf.GetString(raw, pos, z - 1);
                pos += z;
            }
        }
    }
    internal byte[] Rebuild(string[] values) {
        Need(values.Length == Values.Length, "写入项数不符");
        using (var s = new MemoryStream())
        using (var w = new BinaryWriter(s)) {
            w.Write(raw, 0, head);
            int total = 0;
            var pool = new byte[values.Length][];
            for (int i = 0; i < values.Length; ++i) {
                string v = values[i];
                Need(v.IndexOf('\0') < 0, "非法内嵌空字符");
                byte[] b = pool[i] = CouncilArchive.Utf.GetBytes(v.Length > 0 || sizes[i] > 0 ? v + "\0" : "");
                total = checked(total + b.Length);
                w.Write(b.Length);
            }
            w.Write(total);
            foreach (var b in pool) w.Write(b);
            w.Flush();
            byte[] result = s.ToArray();
            var back = new Dsmgr(result, false);
            for (int i = 0; i < values.Length; ++i) {
                Need(back.Values[i] == values[i], "回读值不符");
                if (values[i] == Values[i]) Need(back.sizes[i] == sizes[i], "原始长度变化");
            }
            return result;
        }
    }
}
