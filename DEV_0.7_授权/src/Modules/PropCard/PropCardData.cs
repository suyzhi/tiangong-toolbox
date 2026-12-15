using System;
using System.Collections.Generic;
using System.Xml;

namespace TianGongCadSuite {
    // 属性卡填写（命令 10）的一行 = 一个文件。
    //
    // 只记两样：文件里原来是什么（Original，没有这个属性就不在字典里）、用户改成了什么（Edited）。
    // 写入时只动"改过的文件"：写改过的格子，再（可选）把这个文件缺的属性补成空值 ——
    // 工程图标题栏引用了零件里没有的属性就显示「错误：没有参考」，补个空值就变成空白。
    // 一个格子都没改的文件绝不写（装配里的标准件、外购件不会被碰）。
    // 纯逻辑，不依赖 CAD / WinForms（tests/pure 里测）。
    public sealed class PropCardRow {
        public string Path = "";
        public string Material = "";   // 文件里原来的材料（MechanicalModeling / 自定义回退）
        public bool MaterialEdited;    // 材料是否在表格里被修改、尚未写入文件
        public string EditedMaterial = "";
        public string Problem = "";    // 读的时候出的问题，显示在材料列旁边
        public string Locked = "";     // 不该写的原因（标准件库 / 程序目录里的共用文件）：整列填值时跳过
        public readonly Dictionary<string, string> Original = new Dictionary<string, string>();
        public readonly Dictionary<string, string> Edited = new Dictionary<string, string>();

        public string FileName { get { return System.IO.Path.GetFileName(Path); } }
        public bool Has(string field){ return Original.ContainsKey(field); }
        public bool IsEdited(string field){ return Edited.ContainsKey(field); }
        public bool Dirty { get { return Edited.Count > 0 || MaterialEdited; } }
        public string EffectiveMaterial { get { return MaterialEdited ? (EditedMaterial ?? "") : (Material ?? ""); } }

        public void SetMaterial(string value){
            string clean = Clean(value);
            if (string.Equals(Clean(Material), clean, StringComparison.Ordinal)) {
                MaterialEdited = false;
                EditedMaterial = "";
            } else {
                MaterialEdited = true;
                EditedMaterial = clean;
            }
        }

        public void ClearMaterialEdit(){
            MaterialEdited = false;
            EditedMaterial = "";
        }

        public void CommitMaterial(string writtenMaterial){
            Material = Clean(writtenMaterial);
            MaterialEdited = false;
            EditedMaterial = "";
        }

        public string Value(string field){
            string v;
            if (Edited.TryGetValue(field, out v)) return v;
            return Original.TryGetValue(field, out v) ? v : "";
        }

        // 改回原值就不算改；文件里没有、又填成空的，也不算改（要补空值由"补齐"负责）
        public void Set(string field, string value){
            value = Clean(value);
            string old;
            bool had = Original.TryGetValue(field, out old);
            if ((had && old == value) || (!had && value.Length == 0)) Edited.Remove(field);
            else Edited[field] = value;
        }

        // 这个文件要写的内容：改过的格子 + （fillMissing）缺的属性补空值。没改过的文件返回空表。
        public List<KeyValuePair<string, string>> Writes(IList<string> fields, bool fillMissing){
            var list = new List<KeyValuePair<string, string>>();
            if (!Dirty) return list;
            foreach (var f in fields) {
                string v;
                if (Edited.TryGetValue(f, out v)) list.Add(new KeyValuePair<string, string>(f, v));
                else if (fillMissing && !Has(f)) list.Add(new KeyValuePair<string, string>(f, ""));
            }
            // 列被删掉以后，之前在那一列改过的值照样写（用户改过就该落盘）
            foreach (var pair in Edited) if (!fields.Contains(pair.Key)) list.Add(pair);
            return list;
        }

        // 写成功以后：改过的值变成"原值"
        public void Committed(IEnumerable<KeyValuePair<string, string>> written){
            foreach (var pair in written) { Original[pair.Key] = pair.Value; Edited.Remove(pair.Key); }
        }

        // 从 CAD 刷新最新属性：更新 Original 与 Material，保留尚未落盘的 Edited（若外部新值已与待写入值一致则自动消脏）
        public bool MergeOriginal(IDictionary<string, string> freshOriginal, string freshMaterial, string freshProblem){
            bool changed = false;
            string nextProb = freshProblem ?? "";
            if (!string.Equals(Problem ?? "", nextProb, StringComparison.Ordinal)) {
                Problem = nextProb;
                changed = true;
            }
            if (nextProb.Length > 0 || freshOriginal == null) return changed;

            var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in freshOriginal) {
                if (!string.IsNullOrEmpty(kv.Key) && !normalized.ContainsKey(kv.Key)) {
                    normalized[kv.Key] = Clean(kv.Value);
                }
            }
            if (Original.Count != normalized.Count) {
                changed = true;
            } else {
                foreach (var kv in normalized) {
                    string oldVal;
                    if (!Original.TryGetValue(kv.Key, out oldVal) || !string.Equals(oldVal ?? "", kv.Value, StringComparison.Ordinal)) {
                        changed = true;
                        break;
                    }
                }
            }
            string cleanMat = Clean(freshMaterial);
            if (!string.Equals(Material ?? "", cleanMat, StringComparison.Ordinal)) {
                Material = cleanMat;
                changed = true;
            }
            if (MaterialEdited && string.Equals(Clean(Material), Clean(EditedMaterial), StringComparison.Ordinal)) {
                ClearMaterialEdit();
                changed = true;
            }
            if (!changed) return false;

            Original.Clear();
            foreach (var kv in normalized) Original[kv.Key] = kv.Value;

            var keysToCheck = new List<string>(Edited.Keys);
            for (int i = 0; i < keysToCheck.Count; i++) {
                string k = keysToCheck[i];
                string ev = Edited[k] ?? "";
                string ov;
                bool had = Original.TryGetValue(k, out ov);
                if ((had && string.Equals(ov ?? "", ev, StringComparison.Ordinal)) || (!had && ev.Length == 0)) {
                    Edited.Remove(k);
                }
            }
            return true;
        }

        // 粘贴进来的值去掉首尾空白和换行（Excel 复制一格会带回车）
        public static string Clean(string value){ return (value ?? "").Trim(); }
    }

    // 列（要填的属性）和剪贴板。
    public static class PropCardFields {
        public const string FileName = "propcard-fields.tsv";

        // 默认列 = SK 模板标题栏引用的自定义属性（见 C:\Program Files\NDS\TianGong 2025\Template\SK先惠）。
        // 「表面处理」就是标题栏的「材料处理」；「优先等级」和「加工优先等级」两套模板各用一个，都给出来。
        public static readonly string[] Default = {
            "零件名称", "设计", "项目名称", "表面处理", "优先等级", "加工优先等级",
            "批次", "版本号1", "数量", "图号", "子装配体图号", "总装配图号"
        };

        // 用户在「列」里输入的一串名字：逗号、顿号、分号、空白都能分隔，去重、去空
        public static List<string> Parse(string text){
            var list = new List<string>();
            // 不按空格拆：属性名里可以有空格（从 SolidWorks 导过来的「Part Number」这种），原来一拆就永远加不成一列
            foreach (var raw in (text ?? "").Split(new[] { ',', '，', '、', ';', '；', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
                string name = raw.Trim();
                if (name.Length > 0 && !list.Contains(name)) list.Add(name);
            }
            return list;
        }

        public static string Join(IEnumerable<string> fields){ return string.Join("、", new List<string>(fields).ToArray()); }

        public static List<string> Load(string path){
            var list = new List<string>();
            foreach (var row in SettingsFile.Read(path)) if (row.Length > 0 && row[0].Trim().Length > 0 && !list.Contains(row[0].Trim())) list.Add(row[0].Trim());
            return list.Count > 0 ? list : new List<string>(Default);
        }

        public static void Save(string path, IEnumerable<string> fields){
            var rows = new List<string[]>();
            foreach (var f in fields) rows.Add(new[] { f });
            SettingsFile.Write(path, rows, "属性卡填写的列：一行一个自定义属性名，按这个顺序显示。删掉本文件恢复默认。");
        }

        // 剪贴板文本 → 行 × 列（Excel / 本表格复制出来都是制表符分隔、回车分行；末尾那个空行不算）
        public static List<string[]> ParseClipboard(string text){
            var rows = new List<string[]>();
            if (string.IsNullOrEmpty(text)) return rows;
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int count = lines.Length;
            if (count > 0 && lines[count - 1].Length == 0) count--;
            for (int i = 0; i < count; i++) rows.Add(lines[i].Split('\t'));
            return rows;
        }

        // 解析天工内置属性卡配置文件（IntelligentTool\Property.xml）中启用的字段名列表。
        // 格式：<SXMC><Property><name>零件名</name><enable>是</enable>...</Property>...</SXMC>
        public static List<string> ParsePropertyXml(string xmlContent){
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(xmlContent)) return list;
            try {
                var doc = new XmlDocument { XmlResolver = null };
                doc.LoadXml(xmlContent);
                var nodes = doc.SelectNodes("//Property");
                if (nodes == null) return list;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < nodes.Count; i++) {
                    var node = nodes[i];
                    if (node == null) continue;
                    var enableNode = node.SelectSingleNode("enable");
                    if (enableNode != null) {
                        string en = (enableNode.InnerText ?? "").Trim();
                        if (string.Equals(en, "否", StringComparison.Ordinal)
                            || string.Equals(en, "false", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(en, "0", StringComparison.Ordinal)) {
                            continue;
                        }
                    }
                    var nameNode = node.SelectSingleNode("name");
                    if (nameNode == null) continue;
                    string name = (nameNode.InnerText ?? "").Trim();
                    if (name.Length > 0 && seen.Add(name)) list.Add(name);
                }
            } catch { }
            return list;
        }

        // 在天工材料库目录（(库名, 库内原始材料名) 列表，SK 库优先排前）中匹配用户输入的材料名：
        //   1. 精确匹配（Ordinal）；
        //   2. 去首尾空白后精确匹配（兼容 SK.mtl 里「黑色POM 」「Cr12 」「 透明PMMA」这类带多余空格的条目）；
        //   3. 去首尾空白后不区分大小写匹配（兼容 q235-b -> Q235-B）。
        // 绝不做跨名称模糊替换（如绝不把用户填的 SUS304 擅自改成 SUS304不锈钢）。
        public static bool TryMatchMaterialCatalog(string wanted, IList<KeyValuePair<string, string>> catalog, out string libraryName, out string exactMaterialName){
            libraryName = "";
            exactMaterialName = "";
            string cleanWanted = PropCardRow.Clean(wanted);
            if (cleanWanted.Length == 0 || catalog == null || catalog.Count == 0) return false;

            for (int i = 0; i < catalog.Count; i++) {
                if (string.Equals(catalog[i].Value, cleanWanted, StringComparison.Ordinal)) {
                    libraryName = catalog[i].Key;
                    exactMaterialName = catalog[i].Value;
                    return true;
                }
            }
            for (int i = 0; i < catalog.Count; i++) {
                if (string.Equals(PropCardRow.Clean(catalog[i].Value), cleanWanted, StringComparison.Ordinal)) {
                    libraryName = catalog[i].Key;
                    exactMaterialName = catalog[i].Value;
                    return true;
                }
            }
            for (int i = 0; i < catalog.Count; i++) {
                if (string.Equals(PropCardRow.Clean(catalog[i].Value), cleanWanted, StringComparison.OrdinalIgnoreCase)) {
                    libraryName = catalog[i].Key;
                    exactMaterialName = catalog[i].Value;
                    return true;
                }
            }
            return false;
        }
    }
}
