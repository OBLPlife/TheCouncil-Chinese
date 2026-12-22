// Work only with local overlays. The game archives remain read-only.
using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Text.RegularExpressions;

internal partial class Patch {
    const string PackDir="Data/Packages/";
    const string Loc=PackDir+"Loca_en_Main_0.cpk";
    const string Gui=PackDir+"Gui_Main_0.cpk";
    const string Db=PackDir+"Databases_PC_Main_0.cpk";
    const string Format="TCZH-OVERLAY-1";
    static string status="";
    static bool repairedGap;
    static string Run(bool restore,Action<int> progress) {
        RootCheck();status="";repairedGap=false;
        var held=new List<FileStream>();
        try {
            // Both editions of the compatibility installer take an exclusive lease on
            // the game executable. A read lease excludes them in either order.
            if(Any(Path.Combine(Root,Marker))) {
                try { held.Add(File.Open(Resolve(Marker),FileMode.Open,FileAccess.Read,FileShare.Read)); }
                catch(IOException) { throw new IOException("请先退出游戏并等待其他补丁操作完成。"); }
            }
            if(Any(Path.Combine(Root,Timing.Module)))
                held.Add(File.Open(Resolve(Timing.Module),FileMode.Open,FileAccess.Read,FileShare.Read));
            if(!restore) foreach(string path in new [] {Loc,Gui,Db})
                held.Add(File.Open(Resolve(path),FileMode.Open,FileAccess.Read,FileShare.Read));
            string result=Transact(restore,progress);
            return (repairedGap ? "未检测到汉化补丁，已修复旧版还原后留下的编号缺口。" : result)+status;
        } finally {
            foreach(var stream in held) stream.Dispose();
        }
    }
    static byte[] ReadChecked(string name,int limit) {
        Plain(name,false);
        using(var f=File.OpenRead(name)) {
            Check(f.Length>0 && f.Length<=limit,"文件为空或超过容量 "+Path.GetFileName(name));
            byte[] b=new byte[(int)f.Length];
            Fill(f,b,0,b.Length);
            return b;
        }
    }
    static bool Same(byte[] a,byte[] b) {
        if(a.Length!=b.Length) return false;
        for(int i=0;i<a.Length;i++) if(a[i]!=b[i]) return false;
        return true;
    }
    static bool Matches(Stream source,byte[] bytes) {
        var block=new byte[65536];
        for(int start=0;start<bytes.Length;) {
            int n=Math.Min(block.Length,bytes.Length-start);
            Fill(source,block,0,n);
            for(int i=0;i<n;i++) if(bytes[start+i]!=block[i]) return false;
            start+=n;
        }
        return source.ReadByte()==-1;
    }
    static bool SameFile(string name,byte[] bytes) {
        Plain(name,false);
        using(var s=File.OpenRead(name)) return bytes.Length==s.Length && Matches(s,bytes);
    }
    // A local compressed copy stops restore from deleting other mods after a game update.
    static byte[] State(string rel,byte[] data) {
        using(var output=new MemoryStream()) {
            byte[] header=Utf.GetBytes(Format+"\n"+rel+"\n"+Version+"\n");
            output.Write(header,0,header.Length);
            output.Write(BitConverter.GetBytes(data.Length),0,4);
            using(var z=new DeflateStream(output,CompressionLevel.Fastest,true)) z.Write(data,0,data.Length);
            return output.ToArray();
        }
    }
    static string CheckState(string rel,byte[] data,byte[] state) {
        byte[] head=Utf.GetBytes(Format+"\n"+rel+"\n");
        string error="本机记录与文件不符，已停止以保护其他改动 "+rel;
        Check(state.Length>head.Length+6,error);
        for(int i=0;i<head.Length;i++) Check(state[i]==head[i],error);
        int end=Array.IndexOf<byte>(state,10,head.Length);
        Check(end>head.Length && end<=head.Length+32 && end+5<state.Length,error);
        string ver=Utf.GetString(state,head.Length,end-head.Length);
        Check(Regex.IsMatch(ver,@"\A[0-9]+\.[0-9]+\.[0-9]+\z") && BitConverter.ToInt32(state,end+1)==data.Length,error);
        using(var m=new MemoryStream(state,end+5,state.Length-end-5,false))
        using(var z=new DeflateStream(m,CompressionMode.Decompress)) Check(Matches(z,data),error);
        return ver;
    }
    // Keep the same layout in either installation order. The unmodified timing
    // installer owns the last package, numbered 1 alone and 2 alongside Chinese.
    sealed class Timing {
        internal const string Module="CouncilTiming.dll";
        const string Receipt="CouncilTiming.state";
        const string Script="data/dbtool/lua/controlmanager_0.lua";
        const string Conflict="兼容补丁的文件或记录不完整，已保留现有文件。请检查 CouncilTiming.state、CouncilTiming.dll 和数据库叠加包。";
        readonly string state,second;
        readonly byte[] record;
        internal readonly byte[] package;
        internal readonly bool first;

        // Only verify the companion's own two installed files against its local
        // CouncilTiming/1 receipt. No game version or base archive digest is used.
        static string ReceiptDigest(byte[] bytes) {
            using(var h=System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-","");
        }
        internal static Timing Load() {
            string state=Path.Combine(Root,Receipt);
            if(!Any(state)) {
                Check(!Any(Path.Combine(Root,Module)),Conflict);
                return null;
            }
            return new Timing(state);
        }
        Timing(string path) {
            state=path;
            record=ReadChecked(state,512);
            string[] fields=Utf.GetString(record).Split('\n');
            Check(fields.Length==4 && fields[0]=="CouncilTiming/1" && (fields[1]=="1" || fields[1]=="2"),Conflict);
            first=fields[1]=="1";
            string dir=Path.GetDirectoryName(Resolve(Db));
            second=Path.Combine(dir,"Databases_PC_Main_2.cpk");
            foreach(string entry in Directory.EnumerateFileSystemEntries(dir,"Databases_PC_Main_*.cpk*",SearchOption.TopDirectoryOnly)) {
                var m=Regex.Match(Path.GetFileName(entry),@"\ADatabases_PC_Main_([0-9]+\.cpkh?)\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
                if(!m.Success) continue;
                string key=m.Groups[1].Value.ToLowerInvariant();
                Check(key=="0.cpk" || key=="0.cpkh" || key=="1.cpk" || (!first && key=="2.cpk"),
                      "发现其他数据库叠加包，无法安全调整兼容补丁的编号。已保留现有文件。");
            }
            Check(!Any(second+Suffix+".state") && !Any(second+Suffix+".bak") && !Any(second+Suffix+".state.bak"),Conflict);
            Check(Any(Path.Combine(Root,Module)) && ReceiptDigest(ReadChecked(Resolve(Module),1<<20))==fields[2],Conflict);
            string installed=first ? Path.Combine(dir,"Databases_PC_Main_1.cpk") : second;
            Check(Any(installed),Conflict);
            package=ReadChecked(installed,256<<20);
            Check(ReceiptDigest(package)==fields[3],Conflict);
            var archive=new CouncilArchive(package);
            foreach(string name in archive.Names) Check(name==Script,Conflict);
            Check(archive.Contains(Script) && System.Text.Encoding.ASCII.GetString(archive.Read(Script)).Contains(Module),Conflict);
        }
        // The first slot is swapped by Slot. Stage the second slot and receipt in
        // that very same transaction so even a locked receipt rolls back both.
        internal void QueueMove(List<Op> ops) {
            ops.Add(first ? new Op(second,null,package) : new Op(second,package,null));
            byte[] updated=(byte[])record.Clone();
            updated["CouncilTiming/1\n".Length]=(byte)(first ? '2' : '1');
            ops.Add(new Op(state,record,updated));
        }
    }
    sealed class Slot {
        readonly string rel,path,state,bak,prior;
        internal readonly bool installed,existing,hasBackup;
        internal readonly string version;
        internal readonly byte[] current,log,old,oldLog;
        internal byte[] next;
        internal Slot(string original,byte[] displaced=null) {
            string input=Resolve(original);
            rel=original.Replace("_0.cpk","_1.cpk");
            path=Path.Combine(Path.GetDirectoryName(input),Path.GetFileName(rel));
            state=path+Suffix+".state";bak=path+Suffix+".bak";prior=state+".bak";
            installed=Any(state);existing=displaced==null && Any(path);hasBackup=Any(bak);
            Check(!Any(path+"h") && (!installed || existing) && hasBackup==Any(prior) && (!hasBackup || installed),
                  "存在叠加包冲突或备份不完整，请保留现场 "+rel);
            current=existing ? ReadChecked(path,MaxSize) : displaced;
            if(!installed) return;
            log=ReadChecked(state,MaxSize+(2<<20));
            version=CheckState(rel,current,log);
            if(hasBackup) {
                old=ReadChecked(bak,MaxSize);
                oldLog=ReadChecked(prior,MaxSize+(2<<20));
                CheckState(rel,old,oldLog);
            }
        }
        internal bool Differs() {return !existing || !Same(current,next);}
        internal void QueueInstall(List<Op> ops) {
            if(installed) {
                ops.Add(new Op(bak,old,current));
                ops.Add(new Op(prior,oldLog,log));
            }
            if(!existing || installed) ops.Add(new Op(path,current,next));
            else Check(SameFile(path,next),"手动试装资源已改变，停止登记。");
            var note=State(rel,next);
            CheckState(rel,next,note);
            ops.Add(new Op(state,log,note));
        }
        internal void QueueRestore(List<Op> ops,byte[] replacement=null) {
            if(installed || replacement!=null) ops.Add(new Op(path,current,replacement));
            if(!installed) return;
            ops.Add(new Op(state,log,null));
            if(hasBackup) {
                ops.Add(new Op(bak,old,null));
                ops.Add(new Op(prior,oldLog,null));
            }
        }
    }
    static byte[] RebuildGui() {
        var gui=new CouncilArchive(ReadChecked(Resolve(Gui),MaxSize));
        using(var stream=GlyphData())
        using(var reader=new BinaryReader(stream)) {
            var objects=CouncilFont.Rebuild(gui,reader);
            Check(objects.Count>0 && stream.Position==stream.Length,"字库差分不完整。");
            return gui.Overlay(objects,MaxSize);
        }
    }
    static List<Op> Prepare(bool restore,Action<int> progress) {
        var ops=new List<Op>();
        progress(2);
        var language=new Slot(Loc);
        var graphic=new Slot(Gui);
        var timing=Timing.Load();
        var scripts=new Slot(Db,timing!=null && timing.first ? timing.package : null);
        var slots=new [] {language,graphic,scripts};
        foreach(var s in slots)
            Check(s.installed==language.installed && s.existing==language.existing &&
                s.hasBackup==language.hasBackup && s.version==language.version,
                "三份叠加包或安装记录不配套，请检查其他补丁或未完成的安装。");
        if(restore) {
            Check(language.installed || !language.existing,"当前叠加包没有本补丁的安装记录，已保留原样。");
            language.QueueRestore(ops);
            graphic.QueueRestore(ops);
            if(timing!=null && !timing.first) {
                // Also close the gap left by older Chinese uninstallers.
                repairedGap=!scripts.installed;
                scripts.QueueRestore(ops,timing.package);
                timing.QueueMove(ops);
                status+="\n已保留兼容补丁。";
            } else scripts.QueueRestore(ops);
            return ops;
        }
        progress(5);
        var db=new CouncilArchive(ReadChecked(Resolve(Db),MaxSize));
        var catalog=new Catalog();
        language.next=catalog.Overlay(new CouncilArchive(ReadChecked(Resolve(Loc),MaxSize)),db);
        status=catalog.Summary();
        progress(10);
        bool hasEnding;
        scripts.next=CouncilLabels.Overlay(db,Section(1),MaxSize,out hasEnding);
        if(!hasEnding) status+="\n此版本没有独立的片尾字幕脚本。";
        progress(12);
        graphic.next=RebuildGui();
        progress(16);
        bool changed=language.Differs() || graphic.Differs() || scripts.Differs();
        if(language.existing && !language.installed) {
            Check(!changed,"发现未经登记且内容不同的叠加包。请用原工具还原，现有文件未覆盖。");
            status+="\n已登记内容完全相同的本机试装资源，现可用此补丁还原。";
        }
        if(!language.installed || changed || language.version!=Version)
            foreach(var s in slots) s.QueueInstall(ops);
        if(timing!=null && timing.first) {
            timing.QueueMove(ops);
            status+="\n已保留兼容补丁。两个补丁均可独立还原。";
        }
        return ops;
    }
}
