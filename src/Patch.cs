// SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
// The Council adapter. RoadRash30th-Chinese window and GLM transaction template.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Drawing;
using System.ComponentModel;
using System.Diagnostics;

[assembly: AssemblyCompany(Patch.Author)]
[assembly: AssemblyCopyright(Patch.Author)]
[assembly: AssemblyTitle(Patch.Title)]
[assembly: AssemblyProduct(Patch.Title)]
[assembly: AssemblyVersion(Patch.Version+".0")]
[assembly: AssemblyFileVersion(Patch.Version+".0")]
[assembly: AssemblyInformationalVersion(Patch.Version)]

internal partial class Patch {
    static readonly string Root = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
    static readonly UTF8Encoding Utf = new UTF8Encoding(false,true);
    static readonly Regex Controls = new Regex(Grammar,RegexOptions.CultureInvariant,TimeSpan.FromSeconds(3));
    static void Check(bool ok,string reason) { if (!ok) throw new InvalidDataException(reason); }
    static bool Any(string p){ return File.Exists(p) || Directory.Exists(p); }
    static void Plain(string p,bool dir) {
        var attrs = File.GetAttributes(p);
        Check((attrs & FileAttributes.ReparsePoint)==0 && ((attrs & FileAttributes.Directory)!=0)==dir,
              "目录或文件类型异常 "+p);
    }
    static string Resolve(string rel) {
        string path=Root;
        string[] parts=rel.Split('/');
        for (int i=0;i<parts.Length;i++) {
            var k=parts[i];
            Check(k!="" && k==k.Trim() && !k.EndsWith(".") && k.IndexOfAny(Path.GetInvalidFileNameChars())<0,
                  "资源路径无效");
            path=Path.Combine(path,k);
            Plain(path,i!=parts.Length-1);
        }
        return path;
    }
    static string Signature(string s) {
        var tokens=new List<string>();
        foreach(Match m in Controls.Matches(s)) tokens.Add(m.Value);
        Check(!Regex.IsMatch(Controls.Replace(s,""),@"[\\{}\[\]]|</?[a-zA-Z]|%\("),"发现未识别的控制符");
        return String.Join("\0",tokens.ToArray());
    }
    sealed class Op {
        internal string Name,Temp,Undo;
        internal byte[] Old,Next;
        internal bool Done;
        internal Op(string name,byte[] old,byte[] next) {
            Name=name; Old=old; Next=next;
            string id=name+"."+Guid.NewGuid().ToString("N");
            Temp=id+".new"; Undo=id+".undo";
        }
        internal void Commit() {
            if(Old!=null) {
                Plain(Name,false);
                Check(SameFile(Name,Old),"文件在操作期间被修改 "+Name);
            } else Check(!Any(Name),"存在未知文件 "+Name);
            if(Next==null) File.Move(Name,Undo);
            else if(Old==null) File.Move(Temp,Name);
            else File.Replace(Temp,Name,Undo);
            Done=true;
            Check(Next==null?!Any(Name):SameFile(Name,Next),"写后校验失败 "+Name);
        }
        internal void Revert() {
            if(!Done) return;
            Check(Next==null ? !Any(Name) : SameFile(Name,Next),"操作后文件已更改，保留现场 "+Name);
            if(Old==null) File.Delete(Name);
            else if(Next==null) File.Move(Undo,Name);
            else File.Replace(Undo,Name,null);
            Check(Old==null?!Any(Name):SameFile(Name,Old),"回滚校验失败 "+Name);
        }
    }
    static string Field(BinaryReader r) {
        int len=r.ReadInt32(); Check(len>=0 && len<=16777216,"清单字段长度异常");
        byte[] b=r.ReadBytes(len); Check(b.Length==len,"清单截断"); return Utf.GetString(b);
    }
    static void RootCheck() {
        try {
            Plain(Root,true); if (Any(Path.Combine(Root,Marker))) Resolve(Marker);
            foreach(string f in Additional.Split(new char[]{'\n'},StringSplitOptions.RemoveEmptyEntries)) Resolve(f);
        }
        catch { throw new IOException("请把补丁放到游戏根目录，与 "+Marker+" 放在一起。"+(Additional.Length==0?"":"请同时核对 "+Additional)); }
    }
    static string Transact(bool restore,Action<int> progress) {
        RootCheck();
        using(var gate=new Mutex(false,@"Local\TheCouncil_ZH_Installer")) {
            bool acquired;
            try { acquired=gate.WaitOne(0); } catch(AbandonedMutexException){ acquired=true; }
            Check(acquired,"本目录已有操作正在进行");
            try {
                var ops=Prepare(restore, progress);
                progress(20);
                if(ops.Count==0) {progress(100);return restore?"未找到本补丁创建的叠加包。":"补丁已安装。";}
                try {
                    foreach(var op in ops) if(op.Next!=null) {
                        using(var f=new FileStream(op.Temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                            f.Write(op.Next,0,op.Next.Length); f.Flush(true);
                        }
                        Check(SameFile(op.Temp,op.Next),"暂存校验失败");
                    }
                    for(int i=0;i<ops.Count;i++) {
                        ops[i].Commit();
                        progress(30+(i+1)*65/ops.Count);
                    }
                } catch(Exception ex) {
                    var blocked=new List<string>();
                    for(int i=ops.Count-1;i>=0;i--) try { ops[i].Revert(); }
                        catch(Exception err) { blocked.Add(ops[i].Name+" "+err.Message); }
                    throw new IOException(ex.Message+(blocked.Count==0?"\n已撤销本次写入。":
                        "\n回滚不完整，保留 .undo 和 .bak 文件。\n"+String.Join("\n",blocked.ToArray())));
                } finally {
                    foreach(var op in ops) if(File.Exists(op.Temp)) File.Delete(op.Temp);
                }
                foreach(var op in ops) if(File.Exists(op.Undo)) File.Delete(op.Undo);
                progress(100);
                return restore?"还原完成，已移除本补丁的叠加包和安装记录。":"安装完成，原版资源保持不变。请保留补丁、叠加包、安装记录及升级备份。";
            } finally { gate.ReleaseMutex(); }
        }
    }
static PatchResult Execute(PatchWindow window,bool restoring) {
        PatchResult result=null;
        bool active=true;
        FormClosingEventHandler prevent=delegate(object sender,FormClosingEventArgs e){if(active) e.Cancel=true;};
        window.FormClosing+=prevent;
        try {
            using (var completed=new ManualResetEvent(false)) {
                int percent=0;
                ThreadPool.QueueUserWorkItem(delegate {
                    try { result=new PatchResult(true,Run(restoring,delegate(int value){Interlocked.Exchange(ref percent,value);})); }
                    catch(Exception e) { result=new PatchResult(false,e.Message); }
                    finally {completed.Set();}
                });
                do {
                    window.Text=Title+(restoring?" · 还原 ":" · 安装 ")+Interlocked.CompareExchange(ref percent,0,0)+"%";
                    Application.DoEvents();
                } while(!completed.WaitOne(20));
            }
        } finally {
            active=false;
            window.FormClosing-=prevent;
            window.Text=Title;
        }
        // Reading optional version metadata must never prevent the window opening.
        if (result.Success) {
            string version=null;
            try {
                if (File.Exists(Path.Combine(Root,Marker)))
                    version=FileVersionInfo.GetVersionInfo(Resolve(Marker)).FileVersion;
            } catch (IOException) { }
              catch (UnauthorizedAccessException) { }
              catch (Win32Exception) { }
              catch (InvalidDataException) { }
            window.AccessibleDescription="游戏版本 "+(String.IsNullOrEmpty(version)?"未标注":version)+" "+Author;
        }
        return result;
    }
    [STAThread] static int Main(string[] args) {
        bool quiet=false,restore=false;
        foreach(string a in args) {
            if(a=="/quiet") quiet=true;
            else if(a=="/restore") restore=true;
            else return 2;
        }
        try {
            if(quiet || restore) {
                var message=Run(restore,delegate(int i){});
                if(!quiet) MessageBox.Show(message,Title,MessageBoxButtons.OK,MessageBoxIcon.Information);
                else Console.WriteLine(message);
                return 0;
            }
            // Follow RoadRash30th-Chinese. Run checks the directory on each explicit action.
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            PatchWindow window=null;
            window=new PatchWindow(Title,delegate(bool undo){return Execute(window,undo);});
            using(window) Application.Run(window);
            return 0;
        } catch(Exception e) {
            if(!quiet) MessageBox.Show(e.Message,Title,MessageBoxButtons.OK,MessageBoxIcon.Error);
            else Console.Error.WriteLine(e.Message);
            return 1;
        }
    }
}
