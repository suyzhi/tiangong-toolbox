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
            Console.WriteLine("PROPCARD ASSERTIONS OK");
        }
    }
}
