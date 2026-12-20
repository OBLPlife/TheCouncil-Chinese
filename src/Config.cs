internal partial class Patch {
    internal const string Version = "1.0.0";
    internal const string Title = "The Council · 议会 简体中文补丁 v" + Version;
    internal const string Author = "OBLPlife";
    internal const string Suffix = ".glm";
    internal const string Additional = "Data/Packages/Loca_en_Main_0.cpk\nData/Packages/Databases_PC_Main_0.cpk\nData/Packages/Gui_Main_0.cpk";
    internal const string Marker = "The Council.exe";
    internal const string Grammar = "\\|Convert[A-Za-z]+\\([0-9, ]*\\)|\\r\\n|[\\r\\n\\t]|\\\\(?:[A-Za-z]+(?:\\[[^\\]\\r\\n]*\\])?|[\\\\.!|^$><{}])|</?[A-Za-z][^<>\\r\\n]*>|<#[0-9A-Fa-f]+>|\\{\\{[^{}\\r\\n]*\\}\\}|\\$?\\{[^{}\\r\\n]*\\}|\\[[^\\[\\]\\r\\n]+\\]|\\$[A-Za-z_][A-Za-z0-9_]*|%(?:%|(?:[0-9]+\\$|\\([A-Za-z_][A-Za-z0-9_]*\\))?[-+#0]*[0-9*]*(?:\\.[0-9*]+)?(?:hh|ll|[hlLztj])?[diuoxXfFeEgGaAcspn]|[0-9]+)";
    internal const int MaxSize = 536870912;
}
