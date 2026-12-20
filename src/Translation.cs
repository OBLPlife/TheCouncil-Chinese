// Match native text keys, never executable or archive versions. Unknown rows pass through.
using System;
using System.IO;
using System.Collections.Generic;

internal partial class Patch {
    sealed class Catalog {
        internal int Total, Applied, Unknown, Incompatible, AbsentTables;
        readonly Dictionary<string,Dictionary<string,string>> entries =
            new Dictionary<string,Dictionary<string,string>>(StringComparer.Ordinal);
        internal Catalog() {
            using(var stream=new MemoryStream(Section(0),false))
            using(var r=new BinaryReader(stream)) {
                Total=r.ReadInt32();
                Check(Total>0 && Total<=500000,"译文数量异常。");
                for(int j=0;j<Total;j++) {
                    string file=Field(r),key=Field(r),left=Field(r),right=Field(r),value=Field(r);
                    Check(file.Length>0 && key.Length>0 && key.IndexOf('\0')<0 &&
                          left.IndexOf('\0')<0 && right.IndexOf('\0')<0 &&
                          !String.IsNullOrWhiteSpace(value) && value.IndexOf('\0')<0,"译文格式不符。");
                    Dictionary<string,string> table;
                    if(!entries.TryGetValue(file,out table)) entries.Add(file,table=new Dictionary<string,string>(StringComparer.Ordinal));
                    table.Add(Locator(key,left,right),value);
                }
                Check(stream.Position==stream.Length,"清单尾部异常。");
            }
        }
        static string Locator(string key,string left,string right) {
            return key+"\0"+left+"\0"+right;
        }
        static string Context(string[] toc,int start,int end) {
            var v=new List<string>();
            for(int j=Math.Max(start,0);j<Math.Min(toc.Length/2,end);j++) {
                Check(!toc[2*j].Contains("\u001f"),"相邻键存在歧义。");
                v.Add(toc[2*j]);
            }
            return String.Join("\u001f",v.ToArray());
        }
        internal byte[] Overlay(CouncilArchive en,CouncilArchive db) {
            var edits=new Dictionary<string,byte[]>(StringComparer.Ordinal);
            var expected=new Dictionary<string,string[]>(StringComparer.Ordinal);
            foreach(var file in en.Names) {
                const string tail="_loc_en_0.db";
                if(!file.EndsWith(tail,StringComparison.Ordinal)) continue;
                Dictionary<string,string> table;
                if(!entries.TryGetValue(file,out table)) {AbsentTables++;continue;}
                string index=file.Replace("_en_","_toc_"),work=file.Replace("_en_","_wk_");
                if(!db.Contains(index)) {AbsentTables++;continue;}
                var source=new Dsmgr(en.Read(file),false);
                var toc=new Dsmgr(db.Read(index),true).Values;
                string[] result=(string[]) source.Values.Clone();
                int count=result.Length;
                Check(toc.Length==count*2 && (!db.Contains(work) || new Dsmgr(db.Read(work),false).Values.Length==count),
                      "键表与语言项无法一一对应 "+file);
                string leaf=file.Substring(file.LastIndexOf('/')+1);
                string route=leaf.Substring(0,leaf.Length-tail.Length)+"_loc";
                var distinct=new HashSet<string>(StringComparer.Ordinal);
                var multiple=new HashSet<string>(StringComparer.Ordinal);
                for(int i=0;i<count;i++) {
                    Check(String.Equals(toc[2*i+1],route,StringComparison.OrdinalIgnoreCase),"表归属异常 "+file);
                    if(!distinct.Add(toc[2*i])) multiple.Add(toc[2*i]);
                }
                var repeated=new HashSet<string>(StringComparer.Ordinal);
                var seen=new HashSet<string>(StringComparer.Ordinal);
                var locators=new string[count];
                for(int i=0;i<count;i++) {
                    string k=toc[i*2];
                    string at=multiple.Contains(k) ? Locator(k,Context(toc,i-3,i),Context(toc,i+1,i+4)) : Locator(k,"","");
                    locators[i]=at;
                    if(!seen.Add(at)) repeated.Add(at);
                }
                bool changed=false;
                for(int i=0;i<count;i++) {
                    string value;
                    if(repeated.Contains(locators[i]) || !table.TryGetValue(locators[i],out value)) {
                        if(!String.IsNullOrWhiteSpace(result[i])) Unknown++;
                        continue;
                    }
                    if(String.IsNullOrWhiteSpace(result[i])) {Incompatible++;continue;}
                    string signature=Signature(value);
                    try {
                        if(Signature(result[i])!=signature) {Incompatible++;continue;}
                    } catch(InvalidDataException) {Incompatible++;continue;}
                    Applied++;
                    if(result[i]!=value) {result[i]=value;changed=true;}
                }
                if(changed) {
                    edits.Add(file,source.Rebuild(result));
                    expected.Add(file,result);
                }
            }
            Check(Applied>0 && edits.Count>0,"没有可应用的英语文本键，或原资源已包含这些译文。请核对语言资源。");
            byte[] bytes=en.Overlay(edits,MaxSize);
            var rebuilt=new CouncilArchive(bytes);
            foreach(var pair in expected) {
                string[] back=new Dsmgr(rebuilt.Read(pair.Key),false).Values;
                Check(back.Length==pair.Value.Length,"译文回读数量不符。");
                for(int n=0;n<back.Length;n++) Check(back[n]==pair.Value[n],"译文回读不符。");
            }
            return bytes;
        }
        internal string Summary() {
            string s="\n已匹配 "+Applied+" / "+Total+" 个差分文本键。";
            if(Applied<Total || Incompatible>0 || AbsentTables>0)
                s+="\n本机资源有差异，缺少、重复或占位符不兼容的项已跳过。未匹配的文字保留原样。";
            return s;
        }
    }
}
