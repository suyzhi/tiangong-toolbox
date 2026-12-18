using System;
using System.Collections.Generic;
using System.Xml;

namespace TianGongCadSuite {
    // 天工内置标准 OLE 属性集映射（对应 IntelligentTool 属性卡与工程图标题栏 %{作者|R1} / %{pset=0pid=4|R1} / %{标题|R} / %{版本号|R1} 等）：
    //   · SummaryInformation：作者(Author)、标题(Title)、主题(Subject)、关键字(Keywords)、注释(Comments)
    //   · DocumentSummaryInformation：类别(Category)、经理(Manager)、公司(Company)
    //   · ProjectInformation：文档号(Document Number)、版本号(Revision)、项目名(Project Name)
    // 注意：SummaryInformation 里的「版本号」是天工自动递增的保存次数（只读计数），真正可编辑的版本号在 ProjectInformation["Revision"]。
    public sealed class StandardPropSpec {
        public readonly string CanonicalKey;
        public readonly string SetName;
        public readonly string[] ComNames;

        public StandardPropSpec(string canonicalKey, string setName, params string[] comNames) {
            CanonicalKey = canonicalKey;
            SetName = setName;
            ComNames = comNames ?? new string[0];
        }
    }

    public static class PropCardStandardProps {
        public static readonly StandardPropSpec[] All = {
            new StandardPropSpec("作者", "SummaryInformation", "作者", "Author"),
            new StandardPropSpec("标题", "SummaryInformation", "标题", "Title"),
            new StandardPropSpec("主题", "SummaryInformation", "主题", "Subject"),
            new StandardPropSpec("关键字", "SummaryInformation", "关键字", "Keywords"),
            new StandardPropSpec("注释", "SummaryInformation", "注释", "Comments"),
            new StandardPropSpec("类别", "DocumentSummaryInformation", "类别", "Category"),
            new StandardPropSpec("经理", "DocumentSummaryInformation", "经理", "Manager"),
            new StandardPropSpec("公司", "DocumentSummaryInformation", "公司", "Company"),
            new StandardPropSpec("文档号", "ProjectInformation", "Document Number", "文档号"),
            new StandardPropSpec("版本号", "ProjectInformation", "Revision", "版本号"),
            new StandardPropSpec("项目名", "ProjectInformation", "Project Name", "项目名")
        };

        public static StandardPropSpec Find(string fieldName) {
            if (string.IsNullOrEmpty(fieldName)) return null;
            string s = fieldName.Trim();
            if (s.Length == 0) return null;
            for (int i = 0; i < All.Length; i++) {
                var spec = All[i];
                if (string.Equals(spec.CanonicalKey, s, StringComparison.OrdinalIgnoreCase)) return spec;
                for (int j = 0; j < spec.ComNames.Length; j++) {
                    if (string.Equals(spec.ComNames[j], s, StringComparison.OrdinalIgnoreCase)) return spec;
                }
            }
            return null;
        }

        public static bool IsStandardField(string fieldName) {
            return Find(fieldName) != null;
        }

        public static bool IsGenericUser(string name) {
            string s = (name ?? "").Trim();
            return string.Equals(s, "admin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "Administrator", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "user", StringComparison.OrdinalIgnoreCase);
        }
    }

    // 属性卡填写（命令 10）的一行 = 一个文件。
    //
    // 只记两样：文件里原来是什么（Original / StandardOriginal，没有这个属性就不在字典里）、用户改成了什么（Edited）。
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
        // 文件内标准 OLE 属性集（SummaryInformation / DocumentSummaryInformation / ProjectInformation）的权威原值（按 CanonicalKey 索引）
        public readonly Dictionary<string, string> StandardOriginal = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> Edited = new Dictionary<string, string>();

        public string FileName { get { return System.IO.Path.GetFileName(Path); } }
        public bool Has(string field){
            if (Original.ContainsKey(field)) return true;
            var spec = PropCardStandardProps.Find(field);
            return spec != null && StandardOriginal.ContainsKey(spec.CanonicalKey);
        }
        public bool IsEdited(string field){
            if (Edited.ContainsKey(field)) return true;
            var spec = PropCardStandardProps.Find(field);
            return spec != null && IsEditedAnyAlias(spec);
        }
        public bool Dirty { get { return Edited.Count > 0 || MaterialEdited; } }
        public string EffectiveMaterial { get { return MaterialEdited ? (EditedMaterial ?? "") : (Material ?? ""); } }

        public bool TryGetStandardOriginal(string field, out string value){
            value = "";
            var spec = PropCardStandardProps.Find(field);
            if (spec == null) return false;
            string sv;
            if (!StandardOriginal.TryGetValue(spec.CanonicalKey, out sv)) return false;
            value = Clean(sv);
            return true;
        }

        public bool HasUnsyncedStandardProps(IList<string> fields){
            if (Problem.Length > 0 || Locked.Length > 0) return false;
            return CollectUnsyncedStandardOrSiblingWrites().Count > 0;
        }

        public bool IsEditedAnyAlias(StandardPropSpec spec){
            string ignored;
            return TryGetEditedForSpec(spec, out ignored);
        }

        public bool TryGetEditedForSpec(StandardPropSpec spec, out string value){
            value = null;
            if (spec == null) return false;
            if (Edited.TryGetValue(spec.CanonicalKey, out value)) return true;
            foreach (var kv in Edited) {
                if (MatchesSpecOrField(kv.Key, spec, null)) {
                    value = kv.Value;
                    return true;
                }
            }
            return false;
        }

        void RemoveEditedAliases(StandardPropSpec spec, string keepKey){
            if (spec == null || Edited.Count == 0) return;
            var drop = new List<string>();
            foreach (var k in Edited.Keys) {
                if (!string.IsNullOrEmpty(keepKey) && string.Equals(k, keepKey, StringComparison.Ordinal)) continue;
                if (MatchesSpecOrField(k, spec, null)) drop.Add(k);
            }
            for (int i = 0; i < drop.Count; i++) Edited.Remove(drop[i]);
        }

        static bool ContainsAnyKeyForSpec(HashSet<string> keys, StandardPropSpec spec){
            if (keys == null || spec == null) return false;
            if (keys.Contains(spec.CanonicalKey)) return true;
            for (int i = 0; i < spec.ComNames.Length; i++) {
                if (keys.Contains(spec.ComNames[i])) return true;
            }
            return false;
        }

        static bool ContainsExactField(IList<string> fields, string target){
            if (fields == null || string.IsNullOrEmpty(target)) return false;
            for (int i = 0; i < fields.Count; i++) {
                if (string.Equals(fields[i], target, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        static bool ContainsStandardField(IList<string> fields, string canonicalKey){
            if (fields == null || string.IsNullOrEmpty(canonicalKey)) return false;
            var spec = PropCardStandardProps.Find(canonicalKey);
            if (spec == null) return ContainsExactField(fields, canonicalKey);
            for (int i = 0; i < fields.Count; i++) {
                if (MatchesSpecOrField(fields[i], spec, null)) return true;
            }
            return false;
        }

        // 文件里某个标准 OLE 属性（如 SummaryInformation["作者"]）是否与遗留 Custom 同名属性脱节：
        // 典型现场：旧版插件曾把「苏英治」写进 Custom["作者"]（或 Custom["Author"] / Custom["AUTHOR"]），而 SummaryInformation["作者"] 仍是模板自带的 "admin" 或空串。
        public bool IsStandardPropUnsynced(string field, out string desiredValue, out string currentStdValue){
            desiredValue = "";
            currentStdValue = "";
            var spec = PropCardStandardProps.Find(field);
            if (spec == null) return false;
            if (!StandardOriginal.TryGetValue(spec.CanonicalKey, out currentStdValue)) return false;
            currentStdValue = Clean(currentStdValue);
            string custVal = FindOriginalForSpec(spec, field);
            if (custVal.Length == 0) return false;
            if (string.Equals(spec.CanonicalKey, "作者", StringComparison.Ordinal)) {
                if (currentStdValue.Length > 0 && !PropCardStandardProps.IsGenericUser(currentStdValue)) return false;
                if (PropCardStandardProps.IsGenericUser(custVal)) return false;
                if (string.Equals(currentStdValue, custVal, StringComparison.Ordinal)) return false;
                desiredValue = custVal;
                return true;
            }
            if (currentStdValue.Length == 0 && custVal.Length > 0) {
                desiredValue = custVal;
                return true;
            }
            return false;
        }

        // 统一计算文件里标准 OLE 属性与关联孪生属性（作者 ↔ 设计、版本号 ↔ 版本号1）之间尚未同步的修复写入项：
        //   1. 遗留 Custom["作者"]/["Author"]/["AUTHOR"] 与 SummaryInformation["作者"]="admin"/空 脱节 -> 同步写回标准属性「作者」；
        //   2. Custom["设计"]="苏英治" 而 SummaryInformation["作者"]="admin"/空 -> 同步写回「作者」；
        //   3. SummaryInformation["作者"]="苏英治" 而模板已有 Custom["设计"]="" 或 "admin"/"Administrator"/"user" -> 同步覆写「设计」（兼容 A4-SK图纸.dft %{设计/CP|R1}）；
        //   4. 「版本号」（ProjectInformation.Revision）与「版本号1」（SK 模板 Custom）一侧非空而另一侧为空时双向补齐。
        public List<KeyValuePair<string, string>> CollectUnsyncedStandardOrSiblingWrites(){
            var list = new List<KeyValuePair<string, string>>();
            if (Problem.Length > 0 || Locked.Length > 0) return list;
            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < PropCardStandardProps.All.Length; i++) {
                var spec = PropCardStandardProps.All[i];
                if (IsEditedAnyAlias(spec)) continue;
                string desired, curStd;
                if (IsStandardPropUnsynced(spec.CanonicalKey, out desired, out curStd) && added.Add(spec.CanonicalKey)) {
                    list.Add(new KeyValuePair<string, string>(spec.CanonicalKey, desired));
                }
            }

            // 作者 ↔ 设计 双向未同步检测（大小写不敏感匹配遗留 Author/AUTHOR，且覆盖 Custom["设计"]="admin"/Administrator/user）
            var authorSpec = PropCardStandardProps.Find("作者");
            if (!IsEditedAnyAlias(authorSpec) && !IsEdited("设计")) {
                string origDesign = "";
                string rawDesign;
                bool hasDesignKey = Original.TryGetValue("设计", out rawDesign);
                if (hasDesignKey) origDesign = Clean(rawDesign);

                string stdAuthor;
                bool hasStdAuthor = TryGetStandardOriginal("作者", out stdAuthor);
                string custAuthor = FindOriginalForSpec(authorSpec, null);

                string effAuthor = "";
                if (hasStdAuthor && stdAuthor.Length > 0 && !PropCardStandardProps.IsGenericUser(stdAuthor)) effAuthor = stdAuthor;
                else if (custAuthor.Length > 0 && !PropCardStandardProps.IsGenericUser(custAuthor)) effAuthor = custAuthor;

                if (origDesign.Length > 0 && !PropCardStandardProps.IsGenericUser(origDesign)) {
                    if (hasStdAuthor && (stdAuthor.Length == 0 || PropCardStandardProps.IsGenericUser(stdAuthor)) && added.Add("作者")) {
                        list.Add(new KeyValuePair<string, string>("作者", origDesign));
                    }
                } else if (effAuthor.Length > 0 && hasDesignKey && (origDesign.Length == 0 || PropCardStandardProps.IsGenericUser(origDesign)) && added.Add("设计")) {
                    list.Add(new KeyValuePair<string, string>("设计", effAuthor));
                }
            }

            // 版本号（ProjectInformation.Revision） ↔ 版本号1（SK模板 Custom）双向未同步检测
            var revSpec = PropCardStandardProps.Find("版本号");
            if (!IsEditedAnyAlias(revSpec) && !IsEdited("版本号1")) {
                string stdRev;
                bool hasStdRev = TryGetStandardOriginal("版本号", out stdRev);
                string custRev = FindOriginalForSpec(revSpec, null);
                string effRev = (hasStdRev && stdRev.Length > 0) ? stdRev : custRev;
                string rawVer1;
                bool hasVer1 = Original.TryGetValue("版本号1", out rawVer1);
                string ver1 = hasVer1 ? Clean(rawVer1) : "";
                if (ver1.Length > 0 && hasStdRev && stdRev.Length == 0 && added.Add("版本号")) {
                    list.Add(new KeyValuePair<string, string>("版本号", ver1));
                } else if (effRev.Length > 0 && hasVer1 && ver1.Length == 0 && added.Add("版本号1")) {
                    list.Add(new KeyValuePair<string, string>("版本号1", effRev));
                }
            }
            return list;
        }

        // 查询指定字段是否存在待同步的标准属性或隐藏孪生键（如仅配置了「作者」/「Author」列而模板里的「设计」尚为空或 admin）
        public bool TryGetUnsyncedStandardOrSiblingWrite(
            string field,
            IList<string> configuredFields,
            out string targetKey,
            out string desiredValue){
            targetKey = "";
            desiredValue = "";
            if (Problem.Length > 0 || Locked.Length > 0 || string.IsNullOrEmpty(field) || IsEdited(field)) return false;
            var stdSpec = PropCardStandardProps.Find(field);
            string matchKey = stdSpec != null ? stdSpec.CanonicalKey : field;
            var stdUnsynced = CollectUnsyncedStandardOrSiblingWrites();
            for (int i = 0; i < stdUnsynced.Count; i++) {
                if (string.Equals(stdUnsynced[i].Key, matchKey, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(stdUnsynced[i].Key, field, StringComparison.OrdinalIgnoreCase)) {
                    targetKey = stdUnsynced[i].Key;
                    desiredValue = stdUnsynced[i].Value ?? "";
                    return true;
                }
            }
            string hiddenSibling = "";
            if (string.Equals(matchKey, "作者", StringComparison.Ordinal) && !ContainsExactField(configuredFields, "设计")) hiddenSibling = "设计";
            else if (string.Equals(matchKey, "设计", StringComparison.Ordinal) && !ContainsStandardField(configuredFields, "作者")) hiddenSibling = "作者";
            else if (string.Equals(matchKey, "版本号", StringComparison.Ordinal) && !ContainsExactField(configuredFields, "版本号1")) hiddenSibling = "版本号1";
            else if (string.Equals(matchKey, "版本号1", StringComparison.Ordinal) && !ContainsStandardField(configuredFields, "版本号")) hiddenSibling = "版本号";
            if (hiddenSibling.Length > 0) {
                for (int i = 0; i < stdUnsynced.Count; i++) {
                    if (string.Equals(stdUnsynced[i].Key, hiddenSibling, StringComparison.OrdinalIgnoreCase)) {
                        targetKey = stdUnsynced[i].Key;
                        desiredValue = stdUnsynced[i].Value ?? "";
                        return true;
                    }
                }
            }
            return false;
        }

        static bool MatchesSpecOrField(string key, StandardPropSpec spec, string field){
            if (string.IsNullOrEmpty(key)) return false;
            if (!string.IsNullOrEmpty(field) && string.Equals(key, field, StringComparison.OrdinalIgnoreCase)) return true;
            if (spec == null) return false;
            if (string.Equals(key, spec.CanonicalKey, StringComparison.OrdinalIgnoreCase)) return true;
            for (int i = 0; i < spec.ComNames.Length; i++) {
                if (string.Equals(key, spec.ComNames[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        internal string FindOriginalForSpec(StandardPropSpec spec, string field){
            string v;
            if (!string.IsNullOrEmpty(field) && Original.TryGetValue(field, out v)) {
                string c = Clean(v);
                if (c.Length > 0) return c;
            }
            if (spec != null && Original.TryGetValue(spec.CanonicalKey, out v)) {
                string c = Clean(v);
                if (c.Length > 0) return c;
            }
            foreach (var kv in Original) {
                if (MatchesSpecOrField(kv.Key, spec, field)) {
                    string c = Clean(kv.Value);
                    if (c.Length > 0) return c;
                }
            }
            return "";
        }

        List<string> FindOriginalKeysForSpec(StandardPropSpec spec, string field){
            var keys = new List<string>();
            foreach (var k in Original.Keys) {
                if (MatchesSpecOrField(k, spec, field)) keys.Add(k);
            }
            return keys;
        }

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
            var spec = PropCardStandardProps.Find(field);
            if (spec != null) {
                if (TryGetEditedForSpec(spec, out v)) return v;
                string stdVal;
                if (StandardOriginal.TryGetValue(spec.CanonicalKey, out stdVal)) {
                    stdVal = Clean(stdVal);
                    string custVal = FindOriginalForSpec(spec, field);
                    if (string.Equals(spec.CanonicalKey, "作者", StringComparison.Ordinal)) {
                        if (stdVal.Length > 0 && !PropCardStandardProps.IsGenericUser(stdVal)) return stdVal;
                        if (custVal.Length > 0 && !PropCardStandardProps.IsGenericUser(custVal)) return custVal;
                        return stdVal;
                    }
                    if (stdVal.Length > 0) return stdVal;
                    if (custVal.Length > 0) return custVal;
                    return "";
                }
            }
            return Original.TryGetValue(field, out v) ? v : "";
        }

        // 改回原值就不算改；文件里没有、又填成空的，也不算改（要补空值由"补齐"负责）
        public void Set(string field, string value){
            value = Clean(value);
            var spec = PropCardStandardProps.Find(field);
            if (spec != null) {
                string stdVal;
                if (StandardOriginal.TryGetValue(spec.CanonicalKey, out stdVal)) {
                    stdVal = Clean(stdVal);
                    bool matchesStd = string.Equals(stdVal, value, StringComparison.Ordinal);
                    bool matchesCust = true;
                    var custKeys = FindOriginalKeysForSpec(spec, field);
                    for (int i = 0; i < custKeys.Count; i++) {
                        if (!string.Equals(Clean(Original[custKeys[i]]), value, StringComparison.Ordinal)) {
                            matchesCust = false;
                            break;
                        }
                    }
                    if (matchesStd && matchesCust) RemoveEditedAliases(spec, null);
                    else {
                        RemoveEditedAliases(spec, field);
                        Edited[field] = value;
                    }
                    return;
                }
            }
            string old;
            bool had = Original.TryGetValue(field, out old);
            if ((had && old == value) || (!had && value.Length == 0)) {
                if (spec != null) RemoveEditedAliases(spec, null);
                else Edited.Remove(field);
            } else {
                if (spec != null) RemoveEditedAliases(spec, field);
                Edited[field] = value;
            }
        }

        // 这个文件要写的内容：改过的格子 + （fillMissing）缺的属性补空值。没改过的文件返回空表。
        public List<KeyValuePair<string, string>> Writes(IList<string> fields, bool fillMissing){
            var list = new List<KeyValuePair<string, string>>();
            if (!Dirty) return list;
            foreach (var f in fields) {
                string v;
                if (Edited.TryGetValue(f, out v)) list.Add(new KeyValuePair<string, string>(f, v));
                else if (fillMissing && !Has(f) && !PropCardStandardProps.IsStandardField(f)) list.Add(new KeyValuePair<string, string>(f, ""));
            }
            // 列被删掉以后，之前在那一列改过的值照样写（用户改过就该落盘）
            foreach (var pair in Edited) if (!fields.Contains(pair.Key)) list.Add(pair);
            return list;
        }

        // 扩展写入列表（供属性卡窗口一键修复脱节标准 OLE 属性与关联孪生属性：作者 ↔ 设计、版本号 ↔ 版本号1）
        public List<KeyValuePair<string, string>> Writes(IList<string> fields, bool fillMissing, bool includeUnsyncedStandard, out HashSet<string> overwriteKeys){
            overwriteKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<KeyValuePair<string, string>>();
            var unsynced = includeUnsyncedStandard ? CollectUnsyncedStandardOrSiblingWrites() : new List<KeyValuePair<string, string>>();
            if (!Dirty && unsynced.Count == 0) return list;

            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // 1. 显式编辑的列（按 fields 顺序，再补不在 fields 中的残留编辑键）
            if (fields != null) {
                for (int i = 0; i < fields.Count; i++) {
                    string f = fields[i];
                    if (string.IsNullOrEmpty(f)) continue;
                    string v;
                    if (Edited.TryGetValue(f, out v) && added.Add(f)) {
                        list.Add(new KeyValuePair<string, string>(f, v));
                        overwriteKeys.Add(f);
                    }
                }
            }
            foreach (var pair in Edited) {
                if (added.Add(pair.Key)) {
                    list.Add(pair);
                    overwriteKeys.Add(pair.Key);
                }
            }

            // 2. 显式编辑标准属性/孪生属性时的双向镜像（在 fillMissing 之前执行，防止补空把同步目标覆盖为 ""）
            var authorSpec = PropCardStandardProps.Find("作者");
            string editedAuthor;
            if (TryGetEditedForSpec(authorSpec, out editedAuthor)
                && !IsEdited("设计")
                && !added.Contains("设计")
                && (Original.ContainsKey("设计") || ContainsExactField(fields, "设计"))) {
                added.Add("设计");
                list.Add(new KeyValuePair<string, string>("设计", editedAuthor ?? ""));
                overwriteKeys.Add("设计");
            }
            string editedDesign;
            if (Edited.TryGetValue("设计", out editedDesign)
                && !IsEditedAnyAlias(authorSpec)
                && !ContainsAnyKeyForSpec(added, authorSpec)
                && (Has("作者") || ContainsStandardField(fields, "作者"))) {
                added.Add("作者");
                list.Add(new KeyValuePair<string, string>("作者", editedDesign ?? ""));
                overwriteKeys.Add("作者");
            }
            var revSpec = PropCardStandardProps.Find("版本号");
            string editedRev;
            if (TryGetEditedForSpec(revSpec, out editedRev)
                && !IsEdited("版本号1")
                && !added.Contains("版本号1")
                && (Original.ContainsKey("版本号1") || ContainsExactField(fields, "版本号1"))) {
                added.Add("版本号1");
                list.Add(new KeyValuePair<string, string>("版本号1", editedRev ?? ""));
                overwriteKeys.Add("版本号1");
            }
            string editedVer1;
            if (Edited.TryGetValue("版本号1", out editedVer1)
                && !IsEditedAnyAlias(revSpec)
                && !ContainsAnyKeyForSpec(added, revSpec)
                && (Has("版本号") || ContainsStandardField(fields, "版本号"))) {
                added.Add("版本号");
                list.Add(new KeyValuePair<string, string>("版本号", editedVer1 ?? ""));
                overwriteKeys.Add("版本号");
            }

            // 3. 未显式编辑但脱节的标准属性与孪生属性（先按 fields 顺序对齐，再补隐藏孪生键）
            if (unsynced.Count > 0) {
                if (fields != null) {
                    for (int i = 0; i < fields.Count; i++) {
                        string f = fields[i];
                        if (string.IsNullOrEmpty(f)) continue;
                        var fSpec = PropCardStandardProps.Find(f);
                        string matchKey = fSpec != null ? fSpec.CanonicalKey : f;
                        for (int u = 0; u < unsynced.Count; u++) {
                            if (string.Equals(unsynced[u].Key, matchKey, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(unsynced[u].Key, f, StringComparison.OrdinalIgnoreCase)) {
                                if (fSpec != null && ContainsAnyKeyForSpec(added, fSpec)) break;
                                if (added.Add(f)) {
                                    list.Add(new KeyValuePair<string, string>(f, unsynced[u].Value ?? ""));
                                    overwriteKeys.Add(f);
                                }
                                break;
                            }
                        }
                    }
                }
                for (int u = 0; u < unsynced.Count; u++) {
                    var pair = unsynced[u];
                    var uSpec = PropCardStandardProps.Find(pair.Key);
                    if (uSpec != null && ContainsAnyKeyForSpec(added, uSpec)) continue;
                    if (added.Add(pair.Key)) {
                        list.Add(pair);
                        overwriteKeys.Add(pair.Key);
                    }
                }
            }

            // 4. 最后再执行「补齐缺的属性」（标准 OLE 属性不走 fillMissing 造空键）
            if (fillMissing && fields != null) {
                for (int i = 0; i < fields.Count; i++) {
                    string f = fields[i];
                    if (string.IsNullOrEmpty(f) || added.Contains(f)) continue;
                    if (!Has(f) && !PropCardStandardProps.IsStandardField(f) && added.Add(f)) {
                        list.Add(new KeyValuePair<string, string>(f, ""));
                    }
                }
            }
            return list;
        }

        // 写成功以后：改过的值变成"原值"（同时同步镜像写入的标准属性与已有遗留 Custom 键）
        public void Committed(IEnumerable<KeyValuePair<string, string>> written){
            Committed(written, null);
        }

        public void Committed(IEnumerable<KeyValuePair<string, string>> written, ICollection<string> overwriteKeys){
            if (written == null) return;
            var list = new List<KeyValuePair<string, string>>(written);
            var explicitKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < list.Count; i++) explicitKeys.Add(list[i].Key ?? "");
            var ow = overwriteKeys == null ? null : new HashSet<string>(overwriteKeys, StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < list.Count; i++) {
                var pair = list[i];
                string val = pair.Value ?? "";
                bool wasEdited = IsEdited(pair.Key);
                bool isOverwrite = ow != null ? ow.Contains(pair.Key) : (wasEdited || val.Length > 0);
                var spec = PropCardStandardProps.Find(pair.Key);
                if (spec != null) {
                    if (!isOverwrite) continue;
                    if (StandardOriginal.ContainsKey(spec.CanonicalKey) || FindOriginalKeysForSpec(spec, pair.Key).Count == 0) {
                        StandardOriginal[spec.CanonicalKey] = val;
                    }
                    var custKeys = FindOriginalKeysForSpec(spec, pair.Key);
                    for (int ci = 0; ci < custKeys.Count; ci++) {
                        Original[custKeys[ci]] = val;
                    }
                    RemoveEditedAliases(spec, null);
                    // BuildWritePlan 对「作者」/「版本号」会自动镜像覆盖文件里已存在的 Custom["设计"] / Custom["版本号1"]
                    if (string.Equals(spec.CanonicalKey, "作者", StringComparison.Ordinal) && !explicitKeys.Contains("设计") && Original.ContainsKey("设计") && !Edited.ContainsKey("设计")) {
                        Original["设计"] = val;
                    } else if (string.Equals(spec.CanonicalKey, "版本号", StringComparison.Ordinal) && !explicitKeys.Contains("版本号1") && Original.ContainsKey("版本号1") && !Edited.ContainsKey("版本号1")) {
                        Original["版本号1"] = val;
                    }
                } else {
                    if (isOverwrite || !Original.ContainsKey(pair.Key)) {
                        Original[pair.Key] = val;
                    }
                    Edited.Remove(pair.Key);
                    // BuildWritePlan 的标准属性镜像同步（仅在允许覆盖且 StandardOriginal 已存在该键时同步，绝不因 fillMissing 空键清掉已有标准属性）
                    if (!isOverwrite) continue;
                    if (string.Equals(pair.Key, "设计", StringComparison.Ordinal)) {
                        var authorSpec = PropCardStandardProps.Find("作者");
                        if (!ContainsAnyKeyForSpec(explicitKeys, authorSpec) && !IsEditedAnyAlias(authorSpec)) {
                            if (StandardOriginal.ContainsKey("作者")) StandardOriginal["作者"] = val;
                            var legacyAuthKeys = FindOriginalKeysForSpec(authorSpec, "作者");
                            for (int li = 0; li < legacyAuthKeys.Count; li++) Original[legacyAuthKeys[li]] = val;
                        }
                    } else if (string.Equals(pair.Key, "版本号1", StringComparison.Ordinal)) {
                        var revSpec = PropCardStandardProps.Find("版本号");
                        if (!ContainsAnyKeyForSpec(explicitKeys, revSpec) && !IsEditedAnyAlias(revSpec)) {
                            if (StandardOriginal.ContainsKey("版本号")) StandardOriginal["版本号"] = val;
                            var legacyRevKeys = FindOriginalKeysForSpec(revSpec, "版本号");
                            for (int li = 0; li < legacyRevKeys.Count; li++) Original[legacyRevKeys[li]] = val;
                        }
                    } else if ((string.Equals(pair.Key, "零件名", StringComparison.Ordinal) || string.Equals(pair.Key, "零件名称", StringComparison.Ordinal))
                        && !ContainsAnyKeyForSpec(explicitKeys, PropCardStandardProps.Find("标题")) && StandardOriginal.ContainsKey("标题") && !IsEditedAnyAlias(PropCardStandardProps.Find("标题"))) {
                        StandardOriginal["标题"] = val;
                    } else if ((string.Equals(pair.Key, "图号", StringComparison.Ordinal) || string.Equals(pair.Key, "零件图号", StringComparison.Ordinal))
                        && !ContainsAnyKeyForSpec(explicitKeys, PropCardStandardProps.Find("文档号")) && StandardOriginal.ContainsKey("文档号") && !IsEditedAnyAlias(PropCardStandardProps.Find("文档号"))) {
                        StandardOriginal["文档号"] = val;
                    } else if (string.Equals(pair.Key, "项目名称", StringComparison.Ordinal)
                        && !ContainsAnyKeyForSpec(explicitKeys, PropCardStandardProps.Find("项目名")) && StandardOriginal.ContainsKey("项目名") && !IsEditedAnyAlias(PropCardStandardProps.Find("项目名"))) {
                        StandardOriginal["项目名"] = val;
                    }
                }
            }
        }

        // 从 CAD 刷新最新属性：更新 Original / StandardOriginal 与 Material，保留尚未落盘的 Edited（若外部新值已与待写入值一致则自动消脏）
        public bool MergeOriginal(IDictionary<string, string> freshOriginal, string freshMaterial, string freshProblem){
            return MergeOriginal(freshOriginal, null, freshMaterial, freshProblem);
        }

        public bool MergeOriginal(IDictionary<string, string> freshOriginal, IDictionary<string, string> freshStandard, string freshMaterial, string freshProblem){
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

            Dictionary<string, string> normalizedStd = null;
            if (freshStandard != null) {
                normalizedStd = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in freshStandard) {
                    if (string.IsNullOrEmpty(kv.Key)) continue;
                    var sp = PropCardStandardProps.Find(kv.Key);
                    string ck = sp != null ? sp.CanonicalKey : kv.Key;
                    if (!normalizedStd.ContainsKey(ck)) normalizedStd[ck] = Clean(kv.Value);
                }
                if (StandardOriginal.Count != normalizedStd.Count) {
                    changed = true;
                } else {
                    foreach (var kv in normalizedStd) {
                        string oldStd;
                        if (!StandardOriginal.TryGetValue(kv.Key, out oldStd) || !string.Equals(oldStd ?? "", kv.Value, StringComparison.Ordinal)) {
                            changed = true;
                            break;
                        }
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
            if (normalizedStd != null) {
                StandardOriginal.Clear();
                foreach (var kv in normalizedStd) StandardOriginal[kv.Key] = kv.Value;
            }

            var keysToCheck = new List<string>(Edited.Keys);
            for (int i = 0; i < keysToCheck.Count; i++) {
                string k = keysToCheck[i];
                string ev = Edited[k] ?? "";
                var sp = PropCardStandardProps.Find(k);
                string stdVal;
                if (sp != null && StandardOriginal.TryGetValue(sp.CanonicalKey, out stdVal)) {
                    bool allCustMatch = true;
                    var custKeys = FindOriginalKeysForSpec(sp, k);
                    for (int ci = 0; ci < custKeys.Count; ci++) {
                        if (!string.Equals(Clean(Original[custKeys[ci]]), ev, StringComparison.Ordinal)) {
                            allCustMatch = false;
                            break;
                        }
                    }
                    if (string.Equals(Clean(stdVal), ev, StringComparison.Ordinal) && allCustMatch) {
                        Edited.Remove(k);
                    }
                    continue;
                }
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
