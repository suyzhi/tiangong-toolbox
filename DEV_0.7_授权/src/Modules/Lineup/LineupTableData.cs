using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
namespace TianGongCadSuite {
    public sealed class LineupSection {public string Category="";public string[] Cells=new string[0];}
    public sealed class LineupImport {
        public List<LineupRecord> Records=new List<LineupRecord>();
        public List<LineupSection> Sections=new List<LineupSection>();
        public List<LineupIsland> Islands=new List<LineupIsland>();
        public List<LineupChangeLog> ChangeLogs=new List<LineupChangeLog>();
        public string ProjectCode="",StationCode="",LineCode="";
        public string LatestRevision="",LatestDesigner="",LatestEditor="";
    }
    public static class LineupTableData {
        public static readonly string[] Headers={"编号","地址","功能参数","描述","型号","品牌","原位","安装方式","机构名称","传感器接口类型","备注"};
        public static readonly string[] ReferenceHeaders=Headers.Where(h=>h!="机构名称").ToArray();
        public static List<string[]> ReferenceGrouped(LineupProject project){return Grouped(project).Select(row=>row.Where((value,index)=>index!=8).ToArray()).ToList();}
        public static readonly string[] Categories={"气缸","阀片","气缸传感器","普通传感器","其他电气件"};
        public static readonly string[] Titles={
            "CYLINDER LIST (Y*C**)  气缸列表",
            "PNEUMATIC SOLENOID/VALVE LIST (Y*V**)  气动线圈/阀片列表 (气动填写) A是工作位,B是原位",
            "CYLINDER POSITION SENSOR LIST (原位Y*C**H or 工作位CYLY*C**W or 中间位Y*C**M)  气缸位置传感器列表,I小号缩回,大号伸出",
            "GENERAL CHECK SENSOR LIST (SE**)  普通检测类传感器列表（除气缸位置检测之外的传感器）",
            "OTHER ELECTRICAL PARTS LIST （E**）其他电气器件      编号和地址由电气填写"};
        static readonly string[] Prefixes={"CYLINDER LIST","PNEUMATIC SOLENOID/VALVE LIST","CYLINDER POSITION SENSOR LIST","GENERAL CHECK SENSOR LIST","OTHER ELECTRICAL PARTS LIST"};
        public static string Category(string value){return value=="传感器"?"普通传感器":value=="其他"?"其他电气件":value??"";}
        public static string[] Cells(LineupRecord r){return new[]{r.Number,r.Address,r.Parameters,r.Description,r.Model,r.Brand,r.Home,r.Mounting,r.Mechanism,r.Connector,r.Notes};}
        public static LineupRecord Copy(LineupRecord r){
            return new LineupRecord{Id=r.Id,Category=r.Category,Number=r.Number,Address=r.Address,Parameters=r.Parameters,Description=r.Description,Model=r.Model,Brand=r.Brand,Home=r.Home,Mounting=r.Mounting,Mechanism=r.Mechanism,Connector=r.Connector,Notes=r.Notes,IslandId=r.IslandId,ValveId=r.ValveId,CylinderId=r.CylinderId,Position=r.Position,SourceFile=r.SourceFile,ReferenceKey=r.ReferenceKey,InstancePath=r.InstancePath==null?new string[0]:(string[])r.InstancePath.Clone()};
        }
        public static void SetCells(LineupRecord r,string[] c){r.Number=c[0];r.Address=c[1];r.Parameters=c[2];r.Description=c[3];r.Model=c[4];r.Brand=c[5];r.Home=c[6];r.Mounting=c[7];r.Mechanism=c[8];r.Connector=c[9];r.Notes=c[10];}
        public static List<string[]> ReadDelimited(string text,char separator){
            var rows=new List<string[]>();var row=new List<string>();var cell=new StringBuilder();bool quoted=false,closed=false;
            text=(text??"").TrimStart('\uFEFF');
            for(int i=0;i<text.Length;i++){
                char c=text[i];
                if(quoted){if(c=='"'){if(i+1<text.Length&&text[i+1]=='"'){cell.Append('"');i++;}else{quoted=false;closed=true;}}else cell.Append(c);continue;}
                if(c==separator||c=='\r'||c=='\n'){row.Add(cell.ToString());cell.Clear();closed=false;if(c!=separator){rows.Add(row.ToArray());row.Clear();if(c=='\r'&&i+1<text.Length&&text[i+1]=='\n')i++;}}
                else if(c=='"'&&cell.Length==0&&!closed)quoted=true;
                else{if(closed)throw new InvalidDataException("引号结束后出现多余内容。");cell.Append(c);}
            }
            if(quoted)throw new InvalidDataException("粘贴内容存在未闭合引号。");
            if(cell.Length>0||row.Count>0||closed){row.Add(cell.ToString());rows.Add(row.ToArray());}return rows;
        }
        // 统一识别 BOM 表头单元格对应的 LineupTableData.Headers 下标（0..10），
        // 同时兼容公司 V3.0 中英双语表头（含中文在上或英文在上）、常见手工表格别名与旧版纯中文表头。
        internal static int MatchBomHeaderField(string raw){
            int score;
            return MatchBomHeaderFieldScored(raw,out score);
        }
        // 返回字段下标及匹配精确度权重（3=明确中文/专有表头，2=常规别名/英文表头，1=弱兜底如裸 No./ID），
        // 避免带「No.」序号列 +「SK编号」列的手工表被左边的序号列劫持。
        internal static int MatchBomHeaderFieldScored(string raw,out int score){
            score=0;
            if(string.IsNullOrWhiteSpace(raw))return -1;
            string s=raw.Replace("\r\n","\n").Trim();
            string[] rawLines=s.Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries);
            var lines=new List<string>(rawLines.Length+1);
            for(int i=0;i<rawLines.Length;i++){
                string c=Regex.Replace(rawLines[i].Trim(),@"\s+","");
                if(c.Length>0)lines.Add(c);
            }
            string fullCompact=Regex.Replace(s,@"\s+","");
            if(lines.Count==0)return -1;
            // 明确排除纯序号/项次与CAD抬头元数据列，避免误把「序号」「项目编号」「图号」认成 SK 编号
            for(int i=0;i<lines.Count;i++){
                string c=lines[i];
                if(c=="序号"||c=="项次"||c=="行号"||c.Contains("项目编号")||c.Contains("图号"))return -1;
            }
            if(lines.Count==1){
                string only=lines[0];
                if(only.Equals("NO",StringComparison.OrdinalIgnoreCase)||only.Equals("ITEM",StringComparison.OrdinalIgnoreCase)||only.Equals("SEQ",StringComparison.OrdinalIgnoreCase))return -1;
            }

            int bestField=-1,bestScore=0;
            Action<int,int> consider=(fi,sc)=>{
                if(sc>bestScore){bestField=fi;bestScore=sc;}
            };
            // 逐行匹配（同时支持「型号\nModel」和「Model\n型号」双语顺序）
            for(int i=0;i<lines.Count;i++){
                int sc;
                int fi=MatchBomHeaderSingleToken(lines[i],out sc);
                if(fi>=0)consider(fi,sc);
            }
            // 整格拼接兜底（适配英文被换行拆成两行的表头，如「Model\nnumber」「Original\nposition」）
            if(fullCompact.Length>0){
                int sc;
                int fi=MatchBomHeaderSingleToken(fullCompact,out sc);
                if(fi>=0)consider(fi,sc);
            }
            score=bestScore;
            return bestField;
        }
        static int MatchBomHeaderSingleToken(string compact,out int score){
            score=0;
            if(string.IsNullOrEmpty(compact))return -1;

            // 0: 编号（明确编号类高权重 3，通用代号权重 2，裸 No./ID 仅作为弱兜底权重 1）
            if(compact=="编号"||compact.StartsWith("编号")
                ||compact.Equals("SK编号",StringComparison.OrdinalIgnoreCase)||compact.StartsWith("SK编号",StringComparison.OrdinalIgnoreCase)
                ||compact.Equals("SKNO.",StringComparison.OrdinalIgnoreCase)||compact.Equals("SKNO",StringComparison.OrdinalIgnoreCase)
                ||compact.StartsWith("元件编号")||compact.StartsWith("电气编号")||compact.StartsWith("电气元件编号")
                ||compact.StartsWith("器件编号")||compact.StartsWith("气动编号")||compact.StartsWith("气动元件编号")
                ||compact.StartsWith("气缸编号")||compact.StartsWith("设备编号")||compact.StartsWith("物料编号")
                ||compact.StartsWith("元件代号")||compact.StartsWith("器件代号")||compact=="位号"||compact=="代号"||compact=="代码"){score=3;return 0;}
            if(compact.Equals("TAG",StringComparison.OrdinalIgnoreCase)||compact.Equals("PARTTAG",StringComparison.OrdinalIgnoreCase)){score=2;return 0;}
            if(compact.Equals("NO.",StringComparison.OrdinalIgnoreCase)||compact.Equals("ID",StringComparison.OrdinalIgnoreCase)){score=1;return 0;}

            // 1: 地址 / IO点位
            if(compact=="地址"||compact.StartsWith("地址")
                ||compact.Equals("IO地址",StringComparison.OrdinalIgnoreCase)||compact.Equals("I/O地址",StringComparison.OrdinalIgnoreCase)
                ||compact.Equals("IO点位",StringComparison.OrdinalIgnoreCase)||compact.Equals("I/O点位",StringComparison.OrdinalIgnoreCase)
                ||compact.StartsWith("PLC地址",StringComparison.OrdinalIgnoreCase)||compact=="点位"
                ||compact.Equals("IO",StringComparison.OrdinalIgnoreCase)||compact.Equals("I/O",StringComparison.OrdinalIgnoreCase)){score=3;return 1;}
            if(compact.Equals("ADDRESS",StringComparison.OrdinalIgnoreCase)){score=2;return 1;}

            // 2: 功能参数
            if(compact=="功能参数"||compact=="规格参数"||compact=="技术参数"||compact=="参数"||compact.StartsWith("功能参数")){score=3;return 2;}
            if(compact.Equals("FUNCTIONALPARAMETERS",StringComparison.OrdinalIgnoreCase)||compact.Equals("PARAMETERS",StringComparison.OrdinalIgnoreCase)){score=2;return 2;}

            // 8: 机构名称（放在「名称」匹配前，防止「机构名称」「模块名称」「组件名称」被归入描述）
            if(compact=="机构名称"||compact=="机构"||compact=="所属机构"||compact=="模块名称"||compact=="所属模块"
                ||compact=="组件名称"||compact=="模块"||compact=="工位模块"||compact=="所属工位"||compact=="机构/模块"||compact=="模块/机构"
                ||compact.StartsWith("机构名称")||compact.StartsWith("模块名称")){score=3;return 8;}
            if(compact.Equals("MECHANISM",StringComparison.OrdinalIgnoreCase)){score=2;return 8;}

            // 3: 描述 / 名称
            if(compact=="描述"||compact.StartsWith("描述")
                ||compact=="名称/描述"||compact=="描述/名称"||compact=="名称"
                ||compact.StartsWith("元件名称")||compact.StartsWith("器件名称")||compact.StartsWith("设备名称")
                ||compact.StartsWith("中文名称")||compact.StartsWith("功能描述")||compact.StartsWith("项目描述")||compact.StartsWith("设备描述")){score=3;return 3;}
            if(compact.Equals("DESCRIPTION",StringComparison.OrdinalIgnoreCase)||compact.Equals("NAME",StringComparison.OrdinalIgnoreCase)){score=2;return 3;}

            // 4: 型号
            if(compact=="型号"||compact.StartsWith("型号")
                ||compact.StartsWith("规格型号")||compact.StartsWith("型号规格")||compact.StartsWith("产品型号")
                ||compact.StartsWith("物料型号")||compact.StartsWith("订货号")||compact=="规格"){score=3;return 4;}
            if(compact.Equals("MODEL",StringComparison.OrdinalIgnoreCase)||compact.Equals("MODELNUMBER",StringComparison.OrdinalIgnoreCase)
                ||compact.Equals("PARTNO",StringComparison.OrdinalIgnoreCase)||compact.Equals("PARTNO.",StringComparison.OrdinalIgnoreCase)){score=2;return 4;}

            // 5: 品牌
            if(compact=="品牌"||compact.StartsWith("品牌")
                ||compact=="厂家"||compact=="厂商"||compact=="供应商"||compact=="制造商"||compact.StartsWith("厂家")||compact.StartsWith("供应商")){score=3;return 5;}
            if(compact.Equals("BRAND",StringComparison.OrdinalIgnoreCase)||compact.Equals("BRANDS",StringComparison.OrdinalIgnoreCase)){score=2;return 5;}

            // 6: 原位
            if(compact=="原位"||compact.StartsWith("原位")||compact.StartsWith("初始位置")
                ||compact.StartsWith("常开/常闭")||compact.StartsWith("常开常闭")){score=3;return 6;}
            if(compact.Equals("ORIGINALPOSITION",StringComparison.OrdinalIgnoreCase)||compact.Equals("QRIGINALPOSITION",StringComparison.OrdinalIgnoreCase)){score=2;return 6;}

            // 7: 安装方式
            if(compact=="安装方式"||compact.StartsWith("安装方式")||compact=="安装位置"){score=3;return 7;}
            if(compact.Equals("MOUNTINGMETHOD",StringComparison.OrdinalIgnoreCase)||compact.Equals("MOUNTING",StringComparison.OrdinalIgnoreCase)){score=2;return 7;}

            // 9: 传感器接口类型
            if(compact=="传感器接口类型"||compact=="接口类型"||compact=="接口"||compact=="接线方式"||compact=="气管规格"
                ||compact.StartsWith("传感器接口")||compact.StartsWith("接口类型")){score=3;return 9;}
            if(compact.Equals("DETECTINTERFACETYPE",StringComparison.OrdinalIgnoreCase)){score=2;return 9;}

            // 10: 备注
            if(compact=="备注"||compact.StartsWith("备注")||compact=="说明"){score=3;return 10;}
            if(compact.Equals("REMARKS",StringComparison.OrdinalIgnoreCase)||compact.Equals("REMARK",StringComparison.OrdinalIgnoreCase)||compact.Equals("NOTES",StringComparison.OrdinalIgnoreCase)){score=2;return 10;}
            return -1;
        }
        static string[] TrimTrailingEmpty(string[] row){
            int len=row.Length;
            while(len>0&&string.IsNullOrWhiteSpace(row[len-1]))len--;
            if(len==row.Length)return row;
            var trimmed=new string[len];
            Array.Copy(row,trimmed,len);
            return trimmed;
        }
        static int[] TryMapDelimitedHeaderRow(string[] row){
            bool hasNum=false,hasModel=false;
            for(int i=0;i<row.Length;i++){
                int fi=MatchBomHeaderField(row[i]);
                if(fi==0)hasNum=true;
                else if(fi==4)hasModel=true;
            }
            if(!hasNum||!hasModel)return null;
            int[] map=new int[Headers.Length];
            for(int i=0;i<map.Length;i++)map[i]=-1;
            int matched=0;
            for(int i=0;i<row.Length;i++){
                if(string.IsNullOrWhiteSpace(row[i]))continue;
                int fi=MatchBomHeaderField(row[i]);
                if(fi<0||map[fi]>=0)throw new InvalidDataException("表头需要完整且不重复的 10 列参考BOM，或含机构名称的 11 列清单。");
                map[fi]=i;
                matched++;
            }
            // 要求完整 10 列参考 BOM（缺机构名称列 8）或完整 11 列标准清单
            bool valid11=matched==11&&row.Length==11;
            bool valid10=matched==10&&row.Length==10&&map[8]<0;
            if(!valid11&&!valid10)throw new InvalidDataException("表头需要完整且不重复的 10 列参考BOM，或含机构名称的 11 列清单。");
            return map;
        }
        public static LineupImport Parse(string text,string defaultCategory,char separator){
            return Parse(text,defaultCategory,separator,false);
        }
        public static LineupImport Parse(string text,string defaultCategory,char separator,bool allowDuplicates){
            var result=new LineupImport();string category=defaultCategory;int[] mapping=Enumerable.Range(0,11).ToArray();int line=0;
            foreach(var rawRow in ReadDelimited(text,separator)){
                line++;if(rawRow.All(string.IsNullOrWhiteSpace))continue;
                // 仅裁切 Excel 全选复制附带的尾部空白列；超过 11 个非空列仍按原规则严格拒绝
                var row=TrimTrailingEmpty(rawRow);
                string firstText=row.FirstOrDefault(c=>!string.IsNullOrWhiteSpace(c))??"";
                int section=Array.FindIndex(Prefixes,p=>firstText.Trim().StartsWith(p,StringComparison.OrdinalIgnoreCase));
                if(section>=0){category=Categories[section];var sectionCells=Pad(row,line);result.Sections.Add(new LineupSection{Category=category,Cells=mapping.Select(index=>index<0||index>=sectionCells.Length?"":sectionCells[index]).ToArray()});continue;}
                var mappedHeader=TryMapDelimitedHeaderRow(row);
                if(mappedHeader!=null){mapping=mappedHeader;continue;}
                if(!Categories.Contains(category))throw new InvalidDataException("第 "+line+" 行没有五大类目，请选择类目或粘贴分类标题。");
                var source=Pad(row,line);var record=new LineupRecord{Category=category};
                SetCells(record,mapping.Select(index=>index<0||index>=source.Length?"":source[index]).ToArray());result.Records.Add(record);
            }
            if(!allowDuplicates)RejectDuplicates(result.Records);
            return result;
        }
        static string[] Pad(string[] row,int line){if(row.Length>11)throw new InvalidDataException("第 "+line+" 行超过 11 列，请只复制样表的业务列。");return Enumerable.Range(0,11).Select(i=>i<row.Length?row[i]:"").ToArray();}
        public static void RejectDuplicates(IEnumerable<LineupRecord> records){
            var duplicates=records.Where(r=>!string.IsNullOrWhiteSpace(r.Number)).GroupBy(r=>r.Number.Trim(),StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1).Select(g=>g.Key).ToArray();
            if(duplicates.Length>0)throw new InvalidDataException("编号重复，未应用此次操作："+string.Join("、",duplicates.Take(12)));
        }
        public static List<string[]> Grouped(LineupProject project){
            var rows=new List<string[]>{Headers};
            foreach(string category in Categories.Concat(project.Records.Select(r=>Category(r.Category)).Where(c=>!Categories.Contains(c)).Distinct())){
                int index=Array.IndexOf(Categories,category);
                var saved=(project.Sections??new List<LineupSection>()).LastOrDefault(s=>s.Category==category);
                var header=saved==null?Enumerable.Repeat("",11).ToArray():(string[])saved.Cells.Clone();
                if(saved==null){header[0]=index>=0?Titles[index]:"未分类/辅助记录："+category;if(category=="普通传感器")header[6]="传感器常开/常闭（只有常闭的需要填写）";}
                rows.Add(header);
                var displayedIslands=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var r in project.Records.Where(r=>Category(r.Category)==category)){
                    var cells=Cells(r);string label=LineupNumbering.IslandLabel(project,r),key=LineupNumbering.IslandKey(r.Number);
                    if(!string.IsNullOrWhiteSpace(label)){
                        // A configured island model is the authority; preserve unrelated mounting text.
                        cells[7]=Regex.Replace(cells[7]??"",@"(?:阀岛|汇流排|阀组|单片阀)(?:[：:][^\r\n]*)?","").Trim();
                        if(displayedIslands.Add(key))cells[7]=(cells[7].Length>0?cells[7]+"\n":"")+label;
                    }rows.Add(cells);
                }
                rows.Add(Enumerable.Repeat("",11).ToArray());
            }return rows;
        }
        // 从导入记录的编号和阀片安装方式自动重建阀岛配置、编号前缀以及「阀岛 → 阀片 → 气缸 → 气缸传感器」关联
        public static void InferHierarchy(LineupProject project){
            if(project==null||project.Records==null)return;
            if(project.Islands==null)project.Islands=new List<LineupIsland>();
            // 1. 提取阀片安装方式（或公司模板中的 I 列传感器接口/阀岛合并格）里的阀岛 / 汇流排 / 阀组 / 单片阀配置
            foreach(var v in project.Records.Where(r=>Category(r.Category)=="阀片")){
                string key=LineupNumbering.IslandKey(v.Number);
                if(key.Length==0)continue;
                if(string.IsNullOrWhiteSpace(project.NumberPrefix)){
                    var m=Regex.Match(key,@"^(.+)-Y([0-9]+)$",RegexOptions.IgnoreCase);
                    if(m.Success){project.NumberPrefix=m.Groups[1].Value;int n;if(int.TryParse(m.Groups[2].Value,out n)&&n>0)project.ActiveIsland=n;}
                }
                string islandSrc=!string.IsNullOrWhiteSpace(v.Mounting)?v.Mounting:(v.Connector??"");
                var im=Regex.Match(islandSrc,@"(阀岛|汇流排|阀组)[0-9]*\s*(?:[：:]|\r?\n)\s*([^\r\n]+)");
                if(im.Success){
                    var existing=LineupNumbering.IslandEntry(project,key);
                    if(existing==null)project.Islands.Add(new LineupIsland{Key=key,Kind=im.Groups[1].Value.Trim(),Model=im.Groups[2].Value.Trim()});
                    else if(string.IsNullOrWhiteSpace(existing.Model)){existing.Kind=im.Groups[1].Value.Trim();existing.Model=im.Groups[2].Value.Trim();}
                }else if(islandSrc.Trim()=="单片阀"){
                    var existing=LineupNumbering.IslandEntry(project,key);
                    if(existing==null)project.Islands.Add(new LineupIsland{Key=key,Kind="单片阀",Model=""});
                }
            }
            // 若还没推断出前缀，从气缸编号推断
            if(string.IsNullOrWhiteSpace(project.NumberPrefix)){
                foreach(var c in project.Records.Where(r=>Category(r.Category)=="气缸")){
                    string key=LineupNumbering.IslandKey(c.Number);
                    var m=Regex.Match(key,@"^(.+)-Y([0-9]+)$",RegexOptions.IgnoreCase);
                    if(m.Success){project.NumberPrefix=m.Groups[1].Value;int n;if(int.TryParse(m.Groups[2].Value,out n)&&n>0)project.ActiveIsland=n;break;}
                }
            }
            // 2. 重建 气缸 -> 阀片
            var valvesByNum=new Dictionary<string,LineupRecord>(StringComparer.OrdinalIgnoreCase);
            foreach(var v in project.Records.Where(r=>Category(r.Category)=="阀片"&&!string.IsNullOrWhiteSpace(r.Number)))
                if(!valvesByNum.ContainsKey(v.Number.Trim()))valvesByNum[v.Number.Trim()]=v;
            foreach(var c in project.Records.Where(r=>Category(r.Category)=="气缸"&&string.IsNullOrEmpty(r.ValveId))){
                string vn=LineupNumbering.ValveNumberForCylinder(c.Number);
                LineupRecord valve;if(vn.Length>0&&valvesByNum.TryGetValue(vn,out valve)){c.ValveId=valve.Id;if(!string.IsNullOrEmpty(valve.IslandId))c.IslandId=valve.IslandId;}
            }
            // 3. 重建 气缸传感器 -> 气缸（兼容 H/W/M 及 H1/W1/H2/W2）
            var cylsByNum=new Dictionary<string,LineupRecord>(StringComparer.OrdinalIgnoreCase);
            foreach(var c in project.Records.Where(r=>Category(r.Category)=="气缸"&&!string.IsNullOrWhiteSpace(r.Number)))
                if(!cylsByNum.ContainsKey(c.Number.Trim()))cylsByNum[c.Number.Trim()]=c;
            foreach(var s in project.Records.Where(r=>Category(r.Category)=="气缸传感器"&&string.IsNullOrEmpty(r.CylinderId))){
                var m=Regex.Match((s.Number??"").Trim(),@"^(.+?)([HWM][0-9]*)$",RegexOptions.IgnoreCase);
                if(!m.Success)continue;
                string rawBase=m.Groups[1].Value.Trim();
                LineupRecord cyl;
                if(!cylsByNum.TryGetValue(rawBase,out cyl)){
                    string trimmedBase=rawBase.TrimEnd('-','_').Trim();
                    if(trimmedBase.Length>0&&trimmedBase!=rawBase)cylsByNum.TryGetValue(trimmedBase,out cyl);
                }
                if(cyl!=null){
                    s.CylinderId=cyl.Id;s.Position=m.Groups[2].Value.ToUpperInvariant();
                    if(string.IsNullOrEmpty(s.ValveId))s.ValveId=cyl.ValveId;
                    if(string.IsNullOrEmpty(s.IslandId))s.IslandId=cyl.IslandId;
                }
            }
        }
        public static string Tsv(IEnumerable<string[]> rows){return string.Join("\r\n",rows.Select(r=>string.Join("\t",r.Select(c=>{c=c??"";return c.IndexOfAny(new[]{'\t','\r','\n','"'})<0?c:"\""+c.Replace("\"","\"\"")+"\"";}))))+"\r\n";}
    }
}
