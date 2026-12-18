using System;
using System.Collections.Generic;
namespace TianGongCadSuite {
    // 纯逻辑回归：属性卡填写（命令 10）只写改过的文件、补齐缺的属性、剪贴板和列名解析。
    public static class PropCardPureTests {
        static void Check(bool ok,string label){ if(!ok) throw new Exception("FAIL: " + label); Console.WriteLine("PASS: " + label); }
        static PropCardRow Row(){
            var r=new PropCardRow{ Path=@"H:\项目\YF25.07G01-L1-M30-02-1.par" };
            r.Original["零件名称"]="";
            r.Original["设计"]="孙叶斌";
            return r;
        }
        public static void Run(){
            var fields=new List<string>{"零件名称","设计","优先等级"};

            var r=Row();
            Check(r.FileName=="YF25.07G01-L1-M30-02-1.par","文件名取路径最后一段");
            Check(r.Writes(fields,true).Count==0,"一格没改的文件不写（标准件、外购件不会被碰），哪怕勾了补齐");
            r.Set("设计","孙叶斌");
            Check(!r.Dirty,"改成和原来一样不算改");
            r.Set("优先等级","");
            Check(!r.Dirty,"文件里没有的属性填空也不算改");
            r.Set("零件名称","  固定板 \r\n");
            Check(r.Dirty&&r.Value("零件名称")=="固定板","粘贴带的空白和回车去掉："+r.Value("零件名称"));
            Check(r.IsEdited("零件名称")&&!r.IsEdited("设计"),"只标改过的格子");

            var w=r.Writes(fields,true);
            Check(w.Count==2&&w[0].Key=="零件名称"&&w[0].Value=="固定板"&&w[1].Key=="优先等级"&&w[1].Value=="","改过的文件：写改过的格子 + 缺的属性补空值");
            Check(r.Writes(fields,false).Count==1,"不勾补齐：只写改过的格子");

            r.Set("零件名称","");
            Check(!r.Dirty,"改回原来的空值 = 没改");

            var r2=Row();
            r2.Set("备注","临时");
            Check(r2.Writes(fields,false).Count==1&&r2.Writes(fields,false)[0].Key=="备注","列被删掉以后，之前改过的值照样写");

            var r3=Row();
            r3.Set("设计","李慧");r3.Set("优先等级","A");
            var w3=r3.Writes(fields,true);
            r3.Committed(w3);
            Check(!r3.Dirty&&r3.Has("优先等级")&&r3.Value("设计")=="李慧"&&r3.Has("零件名称"),"写成功后改过的值变成原值，补的空属性也算有了");
            Check(r3.Writes(fields,true).Count==0,"写完再写一次什么都不写");

            var p=PropCardFields.Parse("零件名称、设计,  项目名称；设计\r\n表面处理");
            Check(p.Count==4&&p[0]=="零件名称"&&p[3]=="表面处理","列名：顿号/逗号/分号/换行都能分隔、去重："+PropCardFields.Join(p));
            Check(PropCardFields.Parse("  ").Count==0,"全空 = 没有列（调用方恢复默认）");
            var sp=PropCardFields.Parse("Part Number、 零件名称 ");
            Check(sp.Count==2&&sp[0]=="Part Number"&&sp[1]=="零件名称","属性名里的空格保留（Part Number），首尾空白去掉："+PropCardFields.Join(sp));
            Check(new List<string>(PropCardFields.Default).Contains("零件名称")&&new List<string>(PropCardFields.Default).Contains("版本号1"),"默认列包含 SK 模板标题栏引用的属性");

            var c=PropCardFields.ParseClipboard("A\tB\r\nC\tD\r\n");
            Check(c.Count==2&&c[0].Length==2&&c[1][1]=="D","Excel 复制的 2×2：末尾空行不算");
            var one=PropCardFields.ParseClipboard("模组PACK实验室项目\r\n");
            Check(one.Count==1&&one[0].Length==1&&one[0][0]=="模组PACK实验室项目","Excel 复制一格 = 一个值（填满选区）");
            Check(PropCardFields.ParseClipboard("").Count==0,"空剪贴板什么都不做");
            Check(PropCardFields.ParseClipboard("a\n\nb").Count==3,"中间的空行保留（对应空格子）");

            string tmp=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"propcard-test-"+Guid.NewGuid().ToString("N")+".tsv");
            try{
                Check(PropCardFields.Load(tmp).Count==PropCardFields.Default.Length,"没有设置文件 = 默认列");
                PropCardFields.Save(tmp,new[]{"零件名称","批次"});
                var back=PropCardFields.Load(tmp);
                Check(back.Count==2&&back[1]=="批次","列设置存盘再读回");
            } finally { try{System.IO.File.Delete(tmp);}catch{} }

            string sampleXml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><SXMC>"
                + "<Property><name>图号</name><enable>是</enable></Property>"
                + "<Property><name>零件名</name><enable>是</enable></Property>"
                + "<Property><name>已禁用项</name><enable>否</enable></Property>"
                + "<Property><name>优先等级</name><enable>是</enable></Property>"
                + "<Property><name>批次</name><enable>是</enable></Property>"
                + "<Property><name>零件名</name><enable>是</enable></Property>"
                + "</SXMC>";
            var parsedXml = PropCardFields.ParsePropertyXml(sampleXml);
            Check(parsedXml.Count == 4 && parsedXml[0] == "图号" && parsedXml[1] == "零件名" && parsedXml[2] == "优先等级" && parsedXml[3] == "批次",
                "ParsePropertyXml 解析天工属性卡配置并跳过禁用与重复项");
            Check(PropCardFields.ParsePropertyXml("<broken").Count == 0, "ParsePropertyXml 遇到损坏 XML 安全返回空表");

            // MergeOriginal：外部属性更新实时合并，保留未写入编辑并在值追平时自动消脏
            var rMerge = Row();
            rMerge.Material = "Q235-B";
            rMerge.Set("设计", "王五");
            var sameDict = new Dictionary<string, string> { { "零件名称", "" }, { "设计", "孙叶斌" } };
            Check(!rMerge.MergeOriginal(sameDict, "Q235-B", ""), "MergeOriginal 内容无变化时返回 false");
            var updatedDict = new Dictionary<string, string> { { "零件名称", "支架" }, { "设计", "孙叶斌" }, { "零件名", "213" } };
            Check(rMerge.MergeOriginal(updatedDict, "AL6061", ""), "MergeOriginal 检测到外部属性与材料变化返回 true");
            Check(rMerge.Value("零件名") == "213" && rMerge.Value("零件名称") == "支架" && rMerge.Material == "AL6061", "MergeOriginal 更新未编辑字段与材料");
            Check(rMerge.IsEdited("设计") && rMerge.Value("设计") == "王五", "MergeOriginal 保留尚未落盘的用户编辑");
            var caughtUpDict = new Dictionary<string, string> { { "零件名称", "支架" }, { "设计", "王五" }, { "零件名", "213" } };
            Check(rMerge.MergeOriginal(caughtUpDict, "AL6061", "") && !rMerge.IsEdited("设计") && !rMerge.Dirty, "MergeOriginal 外部值追平后自动消脏");

            // 材料编辑跟踪、提交与外部同步消脏
            var rMat = Row();
            rMat.Material = "#45";
            Check(!rMat.Dirty && !rMat.MaterialEdited && rMat.EffectiveMaterial == "#45", "初始材料未标脏");
            rMat.SetMaterial("  #45 \r\n");
            Check(!rMat.Dirty && !rMat.MaterialEdited, "改成与原材料相同的值不标脏");
            rMat.SetMaterial("  SUS304不锈钢 \r\n");
            Check(rMat.Dirty && rMat.MaterialEdited && rMat.EffectiveMaterial == "SUS304不锈钢", "修改材料标脏并去除空白换行");
            Check(!rMat.MergeOriginal(new Dictionary<string, string>(rMat.Original), "#45", "") && rMat.MaterialEdited, "外部材料未变时保留待写入材料修改");
            Check(rMat.MergeOriginal(new Dictionary<string, string>(rMat.Original), "SUS304不锈钢", "") && !rMat.MaterialEdited && !rMat.Dirty, "外部材料追平后自动消脏");
            rMat.SetMaterial("Q235-B");
            rMat.CommitMaterial("Q235-B");
            Check(!rMat.Dirty && !rMat.MaterialEdited && rMat.Material == "Q235-B", "CommitMaterial 更新原材料并清脏");

            // 天工材料库名称匹配（SK 优先、容忍库内多余空格、大小写不敏感，绝不跨名误配）
            var catalog = new List<KeyValuePair<string, string>> {
                new KeyValuePair<string, string>("SK", "Q235-B"),
                new KeyValuePair<string, string>("SK", "SUS304不锈钢"),
                new KeyValuePair<string, string>("SK", "黑色POM "),
                new KeyValuePair<string, string>("SK", " 透明PMMA"),
                new KeyValuePair<string, string>("Materials-GB", "Q235-B")
            };
            string mLib, mName;
            Check(PropCardFields.TryMatchMaterialCatalog("Q235-B", catalog, out mLib, out mName) && mLib == "SK" && mName == "Q235-B", "材料库精确匹配优先命中 SK");
            Check(PropCardFields.TryMatchMaterialCatalog("黑色POM", catalog, out mLib, out mName) && mLib == "SK" && mName == "黑色POM ", "材料库去尾空格匹配 SK 黑色POM");
            Check(PropCardFields.TryMatchMaterialCatalog("透明PMMA", catalog, out mLib, out mName) && mLib == "SK" && mName == " 透明PMMA", "材料库去首空格匹配 SK 透明PMMA");
            Check(PropCardFields.TryMatchMaterialCatalog("q235-b", catalog, out mLib, out mName) && mLib == "SK" && mName == "Q235-B", "材料库不区分大小写匹配 Q235-B");
            Check(!PropCardFields.TryMatchMaterialCatalog("SUS304", catalog, out mLib, out mName), "绝不把 SUS304 误匹配为 SUS304不锈钢");
            Check(!PropCardFields.TryMatchMaterialCatalog("   ", catalog, out mLib, out mName), "空材料不匹配任何库条目");

            // 标准 OLE 属性集（作者 / 版本号 / 类别等）识别、遗留 Custom["作者"] 脱节检测、提交与外部合并
            Check(PropCardStandardProps.Find("作者").SetName == "SummaryInformation"
                && PropCardStandardProps.Find("Author").CanonicalKey == "作者", "标准属性查找兼容中英文 作者/Author");
            Check(PropCardStandardProps.Find("版本号").SetName == "ProjectInformation"
                && PropCardStandardProps.Find("Revision").CanonicalKey == "版本号", "版本号映射到 ProjectInformation.Revision");
            Check(PropCardStandardProps.Find("类别").SetName == "DocumentSummaryInformation", "类别映射到 DocumentSummaryInformation");
            Check(PropCardStandardProps.IsGenericUser("admin") && PropCardStandardProps.IsGenericUser("Administrator") && !PropCardStandardProps.IsGenericUser("苏英治"),
                "IsGenericUser 仅过滤通用占位用户名");

            var rStd = new PropCardRow { Path = @"D:\proj\手柄盒.psm" };
            rStd.StandardOriginal["作者"] = "admin";
            rStd.Original["设计"] = "";
            Check(rStd.Has("作者") && rStd.Value("作者") == "admin", "新模板标准属性 作者 存在且读出 admin");
            string stdDesired, stdCur;
            Check(!rStd.IsStandardPropUnsynced("作者", out stdDesired, out stdCur), "无遗留 Custom[作者] 时不误报脱节");

            // 模拟旧版插件曾写入 Custom["作者"]="苏英治" 而 SummaryInformation["作者"] 仍是 "admin"
            rStd.Original["作者"] = "苏英治";
            Check(rStd.Value("作者") == "苏英治", "遗留 Custom[作者] 优先显示非通用姓名");
            Check(rStd.IsStandardPropUnsynced("作者", out stdDesired, out stdCur) && stdDesired == "苏英治" && stdCur == "admin",
                "检测到 SummaryInformation[作者]=admin 与遗留 Custom[作者]=苏英治 脱节");
            rStd.Set("作者", "苏英治");
            Check(rStd.Dirty && rStd.IsEdited("作者"), "重填同名作者仍标脏以确保写回 SummaryInformation");
            rStd.Committed(new[] { new KeyValuePair<string, string>("作者", "苏英治") });
            Check(!rStd.Dirty && rStd.StandardOriginal["作者"] == "苏英治" && rStd.Original["作者"] == "苏英治"
                && !rStd.IsStandardPropUnsynced("作者", out stdDesired, out stdCur),
                "Committed 同步更新 StandardOriginal 与已有遗留 Original[作者] 并消除脱节");

            // 纯净模板（原本无 Custom["作者"]）修改并清空作者，不凭空制造 Custom["作者"]
            var rCleanStd = new PropCardRow { Path = @"D:\proj\clean.psm" };
            rCleanStd.StandardOriginal["作者"] = "admin";
            rCleanStd.Set("作者", "苏英治");
            rCleanStd.Committed(new[] { new KeyValuePair<string, string>("作者", "苏英治") });
            Check(rCleanStd.StandardOriginal["作者"] == "苏英治" && !rCleanStd.Original.ContainsKey("作者"),
                "纯净模板提交标准属性时不凭空制造 Custom[作者]");
            rCleanStd.Set("作者", "");
            Check(rCleanStd.Dirty && rCleanStd.Value("作者") == "", "允许显式清空标准属性 作者");
            // 外部刷新合并 StandardOriginal：CAD 仍为苏英治时保留待写清空，CAD 清空后自动消脏
            var emptyOrig = new Dictionary<string, string>();
            var stdStill = new Dictionary<string, string> { { "作者", "苏英治" } };
            Check(!rCleanStd.MergeOriginal(emptyOrig, stdStill, "", "") && rCleanStd.Dirty && rCleanStd.Value("作者") == "",
                "MergeOriginal 在外部标准属性未变时保留未落盘编辑");
            var stdCleared = new Dictionary<string, string> { { "作者", "" } };
            Check(rCleanStd.MergeOriginal(emptyOrig, stdCleared, "", "") && !rCleanStd.Dirty && rCleanStd.Value("作者") == "",
                "MergeOriginal 在外部标准属性追平后自动消脏");

            // 独立属性卡（命令 10）：HasUnsyncedStandardProps 与 4 参 Writes 自动收集脱节标准属性（含英文遗留 Custom["Author"]），且 fillMissing 绝不为标准属性造空键
            var rEngLegacy = new PropCardRow { Path = @"D:\proj\legacy_author.psm" };
            rEngLegacy.StandardOriginal["作者"] = "admin";
            rEngLegacy.Original["Author"] = "苏英治";
            rEngLegacy.Original["设计"] = "";
            var stdFields = new List<string> { "零件名", "作者", "类别", "版本号" };
            Check(rEngLegacy.Value("作者") == "苏英治" && rEngLegacy.HasUnsyncedStandardProps(stdFields),
                "识别英文遗留 Custom[Author] 与 SummaryInformation[作者]=admin 脱节");
            HashSet<string> owLegacy;
            var wLegacy = rEngLegacy.Writes(stdFields, true, true, out owLegacy);
            Check(wLegacy.Count == 3
                && HasWrite(wLegacy, "作者", "苏英治") && owLegacy.Contains("作者")
                && HasWrite(wLegacy, "设计", "苏英治") && owLegacy.Contains("设计")
                && HasWrite(wLegacy, "零件名", "") && !owLegacy.Contains("零件名")
                && !HasWriteKey(wLegacy, "类别") && !HasWriteKey(wLegacy, "版本号"),
                "4 参 Writes 自动带出脱节作者与隐藏镜像设计，且 fillMissing 不为标准属性 类别/版本号 制造空键");
            rEngLegacy.Committed(wLegacy, owLegacy);
            Check(!rEngLegacy.HasUnsyncedStandardProps(stdFields)
                && rEngLegacy.StandardOriginal["作者"] == "苏英治"
                && rEngLegacy.Original["Author"] == "苏英治"
                && rEngLegacy.Original["设计"] == "苏英治",
                "Committed 同步更新 StandardOriginal[作者]、遗留 Original[Author] 以及镜像 Original[设计]");

            // Round 2 回归：标准属性跨别名 Edited 读取（Edited["Author"]/["AUTHOR"] -> Value("作者")/IsEdited("作者")）与去重清理
            var rAliasEdit = new PropCardRow { Path = @"D:\proj\alias_edit.psm" };
            rAliasEdit.StandardOriginal["作者"] = "admin";
            rAliasEdit.Edited["Author"] = "苏英治";
            Check(rAliasEdit.IsEdited("作者") && rAliasEdit.Value("作者") == "苏英治",
                "Value(作者) 与 IsEdited(作者) 识别 Edited[Author] 待写值");
            rAliasEdit.Set("作者", "王五");
            Check(rAliasEdit.Edited.Count == 1 && rAliasEdit.Edited.ContainsKey("作者") && rAliasEdit.Value("Author") == "王五",
                "Set(作者) 清理旧别名键 Edited[Author] 防止双键冲突");
            rAliasEdit.Edited.Clear();
            rAliasEdit.Edited["AUTHOR"] = "赵六";
            Check(rAliasEdit.Value("作者") == "赵六" && rAliasEdit.IsEdited("Author"),
                "大小写不敏感识别 Edited[AUTHOR]");

            // Round 2 回归：大写遗留 Original["AUTHOR"] + Custom["设计"]="admin"/"Administrator"/"user" 均识别为脱节并覆写
            foreach (var genericName in new[] { "admin", "Administrator", "user" }) {
                var rGen = new PropCardRow { Path = @"D:\proj\generic_design.psm" };
                rGen.StandardOriginal["作者"] = "苏英治";
                rGen.Original["设计"] = genericName;
                Check(rGen.HasUnsyncedStandardProps(stdFields),
                    "Custom[设计]=" + genericName + " 与 StandardOriginal[作者]=苏英治 脱节可检出");
                string tKey, tVal;
                Check(rGen.TryGetUnsyncedStandardOrSiblingWrite("作者", stdFields, out tKey, out tVal)
                    && tKey == "设计" && tVal == "苏英治",
                    "仅配置 作者 列时暴露隐藏 Custom[设计]=" + genericName + " 待同步");
                var fieldsWithDesign = new List<string> { "零件名", "作者", "设计" };
                Check(!rGen.TryGetUnsyncedStandardOrSiblingWrite("作者", fieldsWithDesign, out tKey, out tVal)
                    && rGen.TryGetUnsyncedStandardOrSiblingWrite("设计", fieldsWithDesign, out tKey, out tVal)
                    && tKey == "设计" && tVal == "苏英治",
                    "同时配置 作者 与 设计 列时脱节归属到 设计 列（" + genericName + "）");
                HashSet<string> owGen;
                var wGen = rGen.Writes(stdFields, false, true, out owGen);
                Check(HasWrite(wGen, "设计", "苏英治") && owGen.Contains("设计"),
                    "Writes 自动覆写通用占位设计者 " + genericName + " 为 苏英治");
                rGen.Committed(wGen, owGen);
                Check(!rGen.HasUnsyncedStandardProps(stdFields) && rGen.Original["设计"] == "苏英治",
                    "提交后消除 " + genericName + " 脱节");
            }

            // 大写 Original["AUTHOR"]="苏英治" + StandardOriginal["作者"]="admin" + Original["设计"]="admin"
            var rUpperAuthor = new PropCardRow { Path = @"D:\proj\upper_author.psm" };
            rUpperAuthor.StandardOriginal["作者"] = "admin";
            rUpperAuthor.Original["AUTHOR"] = "苏英治";
            rUpperAuthor.Original["设计"] = "admin";
            Check(rUpperAuthor.Value("作者") == "苏英治" && rUpperAuthor.HasUnsyncedStandardProps(stdFields),
                "大写 Original[AUTHOR] 触发标准属性与设计双脱节");
            HashSet<string> owUpper;
            var wUpper = rUpperAuthor.Writes(stdFields, false, true, out owUpper);
            Check(HasWrite(wUpper, "作者", "苏英治") && owUpper.Contains("作者")
                && HasWrite(wUpper, "设计", "苏英治") && owUpper.Contains("设计"),
                "大写 Original[AUTHOR] 同时排出 作者 与 设计 覆盖写入");

            // 反向脱节：Custom["设计"]="苏英治" 而 StandardOriginal["作者"]="admin"
            var rRevAuthor = new PropCardRow { Path = @"D:\proj\rev_author.psm" };
            rRevAuthor.StandardOriginal["作者"] = "admin";
            rRevAuthor.Original["设计"] = "苏英治";
            Check(rRevAuthor.HasUnsyncedStandardProps(stdFields), "Custom[设计]=苏英治 而 StandardOriginal[作者]=admin 识别为脱节");
            HashSet<string> owRevAuth;
            var wRevAuth = rRevAuthor.Writes(stdFields, false, true, out owRevAuth);
            Check(HasWrite(wRevAuth, "作者", "苏英治") && owRevAuth.Contains("作者"),
                "独立属性卡自动将 Custom[设计]=苏英治 补写到 StandardOriginal[作者]");
            rRevAuthor.Committed(wRevAuth, owRevAuth);
            Check(!rRevAuthor.HasUnsyncedStandardProps(stdFields) && rRevAuthor.StandardOriginal["作者"] == "苏英治",
                "反向作者脱节提交后清零");

            // 版本号1 ↔ ProjectInformation["Revision"]（版本号）双向脱节检测与修复
            var rRev1ToStd = new PropCardRow { Path = @"D:\proj\rev1_to_std.psm" };
            rRev1ToStd.StandardOriginal["版本号"] = "";
            rRev1ToStd.Original["版本号1"] = "B";
            Check(rRev1ToStd.HasUnsyncedStandardProps(stdFields), "Custom[版本号1]=B 而 StandardOriginal[版本号] 为空识别为脱节");
            HashSet<string> owRev1;
            var wRev1 = rRev1ToStd.Writes(stdFields, false, true, out owRev1);
            Check(HasWrite(wRev1, "版本号", "B") && owRev1.Contains("版本号"),
                "Writes 将 版本号1=B 同步写入标准属性 版本号");
            rRev1ToStd.Committed(wRev1, owRev1);
            Check(!rRev1ToStd.HasUnsyncedStandardProps(stdFields) && rRev1ToStd.StandardOriginal["版本号"] == "B",
                "版本号1 -> 版本号 提交后清零");

            var rStdToRev1 = new PropCardRow { Path = @"D:\proj\std_to_rev1.psm" };
            rStdToRev1.StandardOriginal["版本号"] = "C";
            rStdToRev1.Original["版本号1"] = "";
            Check(rStdToRev1.HasUnsyncedStandardProps(stdFields), "StandardOriginal[版本号]=C 而 Custom[版本号1] 为空识别为脱节");
            HashSet<string> owStdRev;
            var wStdRev = rStdToRev1.Writes(stdFields, false, true, out owStdRev);
            Check(HasWrite(wStdRev, "版本号1", "C") && owStdRev.Contains("版本号1"),
                "Writes 将标准属性 版本号=C 同步写入 Custom[版本号1]");
            rStdToRev1.Committed(wStdRev, owStdRev);
            Check(!rStdToRev1.HasUnsyncedStandardProps(stdFields) && rStdToRev1.Original["版本号1"] == "C",
                "版本号 -> 版本号1 提交后清零");

            // fillMissing=true 且编辑 作者 时，即使原文件尚无 设计，也不允许 fillMissing 先插入 ("设计","") 吞掉镜像写入
            var rFillOrder = new PropCardRow { Path = @"D:\proj\fill_order.psm" };
            rFillOrder.StandardOriginal["作者"] = "admin";
            rFillOrder.Set("作者", "苏英治");
            var fieldsFillOrder = new List<string> { "设计", "作者", "零件名" };
            HashSet<string> owFillOrder;
            var wFillOrder = rFillOrder.Writes(fieldsFillOrder, true, true, out owFillOrder);
            Check(HasWrite(wFillOrder, "作者", "苏英治") && owFillOrder.Contains("作者")
                && HasWrite(wFillOrder, "设计", "苏英治") && owFillOrder.Contains("设计")
                && !HasWrite(wFillOrder, "设计", "")
                && HasWrite(wFillOrder, "零件名", "") && !owFillOrder.Contains("零件名"),
                "fillMissing=true + 编辑作者时，缺失的 设计 收到镜像值 苏英治 而非被 fillMissing 抢先填成空串");

            // fillMissing 补空「设计」绝不能误清已有 StandardOriginal["作者"]；显式清空「设计」则连同 StandardOriginal 与遗留 Custom["作者"] 一并清空
            var rMirror = new PropCardRow { Path = @"D:\proj\mirror.psm" };
            rMirror.StandardOriginal["作者"] = "苏英治";
            rMirror.StandardOriginal["标题"] = "";
            rMirror.StandardOriginal["文档号"] = "";
            rMirror.StandardOriginal["项目名"] = "";
            rMirror.Original["作者"] = "苏英治";
            var owOnlyPart = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "零件名", "图号", "项目名称" };
            rMirror.Committed(new[] {
                new KeyValuePair<string, string>("设计", ""),
                new KeyValuePair<string, string>("零件名", "支架"),
                new KeyValuePair<string, string>("图号", "SK26.01-A-001"),
                new KeyValuePair<string, string>("项目名称", "总装项目")
            }, owOnlyPart);
            Check(rMirror.StandardOriginal["作者"] == "苏英治"
                && rMirror.StandardOriginal["标题"] == "支架"
                && rMirror.StandardOriginal["文档号"] == "SK26.01-A-001"
                && rMirror.StandardOriginal["项目名"] == "总装项目",
                "fillMissing 空设计不覆盖 StandardOriginal[作者]，显式写入同步镜像 标题/文档号/项目名");
            var owClearDesign = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "设计" };
            rMirror.Committed(new[] { new KeyValuePair<string, string>("设计", "") }, owClearDesign);
            Check(rMirror.StandardOriginal["作者"] == "" && rMirror.Original["作者"] == "" && !rMirror.HasUnsyncedStandardProps(stdFields),
                "显式清空 设计 时同步清空 StandardOriginal[作者] 与遗留 Original[作者]，不让旧作者复活");

            // 1 参 Committed 在通过英文别名（Author）显式清空标准属性并用规范键（作者）提交时，必须更新 StandardOriginal 并清空 Edited
            var rClearAlias = new PropCardRow { Path = @"D:\proj\clear_alias.psm" };
            rClearAlias.StandardOriginal["作者"] = "苏英治";
            rClearAlias.Set("Author", "");
            Check(rClearAlias.IsEdited("作者") && rClearAlias.Edited.ContainsKey("Author"), "Set(Author, '') 标记 Author 为已改");
            rClearAlias.Committed(new[] { new KeyValuePair<string, string>("作者", "") });
            Check(!rClearAlias.Dirty && rClearAlias.StandardOriginal["作者"] == "",
                "1 参 Committed 识别别名已改，清空标准属性 作者 并消脏");

            // 显式写入英文标准属性（Title / Document Number / Project Name）时，同名自定义属性镜像不得将其覆盖
            var rExplicitEn = new PropCardRow { Path = @"D:\proj\explicit_en.psm" };
            rExplicitEn.StandardOriginal["标题"] = "";
            rExplicitEn.StandardOriginal["文档号"] = "";
            rExplicitEn.StandardOriginal["项目名"] = "";
            var owExplicitEn = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Title", "零件名称", "Document Number", "图号", "Project Name", "项目名称" };
            rExplicitEn.Committed(new[] {
                new KeyValuePair<string, string>("Title", "封面标题"),
                new KeyValuePair<string, string>("零件名称", "手柄盒"),
                new KeyValuePair<string, string>("Document Number", "DOC-001"),
                new KeyValuePair<string, string>("图号", "SK26.01-001"),
                new KeyValuePair<string, string>("Project Name", "P-MAIN"),
                new KeyValuePair<string, string>("项目名称", "P-SUB")
            }, owExplicitEn);
            Check(rExplicitEn.StandardOriginal["标题"] == "封面标题"
                && rExplicitEn.StandardOriginal["文档号"] == "DOC-001"
                && rExplicitEn.StandardOriginal["项目名"] == "P-MAIN",
                "Committed 遇到显式英文标准键 Title/Document Number/Project Name 时不被自定义属性镜像覆盖");

            Console.WriteLine("PROPCARD ASSERTIONS OK");
        }

        static bool HasWrite(List<KeyValuePair<string, string>> list, string key, string value) {
            for (int i = 0; i < list.Count; i++) {
                if (string.Equals(list[i].Key, key, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(list[i].Value ?? "", value ?? "", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        static bool HasWriteKey(List<KeyValuePair<string, string>> list, string key) {
            for (int i = 0; i < list.Count; i++) {
                if (string.Equals(list[i].Key, key, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }
}
