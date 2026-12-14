using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using TianGongCadSuite;
using F=SolidEdgeFramework;
using A=SolidEdgeAssembly;
static class LineupNativeTests {
    static void Check(bool ok,string label){if(!ok)throw new Exception("FAIL LINEUP: "+label);Console.WriteLine("PASS LINEUP: "+label);}
    static void Reject(Action action,string label){try{action();}catch(InvalidOperationException){Check(true,label);return;}throw new Exception("Expected rejection: "+label);}
    static string Hash(string file){using(var s=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(s));}
    public static void Run(F.Application app,string output){
        if(app==null)throw new InvalidOperationException("Lineup native tests must run inside the registered CAD add-in.");
        string dir=Path.Combine(Path.GetFullPath(output),"lineup-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(output,"latest-lineup.txt"),dir);
        string file=Path.Combine(dir,"LineupFixture.asm"),partFile=Path.Combine(dir,"LineupPart.par");
        A.AssemblyDocument doc=null;LineupForm form=null;
        try{
            doc=(A.AssemblyDocument)app.Documents.Add("SolidEdge.AssemblyDocument");
            Reject(()=>LineupCad.AssemblyFile(doc),"unsaved assembly rejected");
            doc.SaveAs(file);
            Check(LineupCad.AssemblyFile(doc)==file,"FullName includes filename; separate assembly sidecar");
            Console.WriteLine("CAD Path="+doc.Path+" FullName="+doc.FullName);
            var spec=new PanelSpec{Width=.2,Height=.1,Thickness=.006,Origin=new V3(),U=new V3(1,0,0),V=new V3(0,1,0),N=new V3(0,0,1)};
            var one=CadBuilder.Generate(app,doc,spec,partFile);var two=doc.Occurrences.AddByFilename(partFile);
            Array matrix=Transform.Frame(new V3(.5,0,0),new V3(1,0,0),new V3(0,1,0),new V3(0,0,1)).M;two.PutMatrix(ref matrix,true);doc.Save();
            string partHash=Hash(partFile),asmHash=Hash(file);File.WriteAllText(Path.Combine(dir,"model-sha256-before.txt"),file+" "+asmHash+Environment.NewLine+partFile+" "+partHash);
            form=new LineupForm(app,doc);form.Show();Application.DoEvents();
            Check(form.FieldWidth>250,"visible field area remains wide enough for editing");
            Reject(()=>form.CaptureSelection(),"empty selection rejected");
            doc.SelectSet.Add(one);doc.SelectSet.Add(two);Reject(()=>form.CaptureSelection(),"multiple selection rejected");
            doc.SelectSet.RemoveAll();doc.SelectSet.Add(one);
            form.SetField(0," Y1 ");form.SetField(4,"型号A");form.SetCategory("阀岛");form.CaptureSelection();
            Check(form.GetField(4)=="型号A","capture does not overwrite model field");
            var r1=form.SaveRecord();Check(r1.Number=="Y1"&&r1.ReferenceKey.Length>0&&r1.SourceFile==partFile,"trimmed number and native reference persisted");
            form.SetField(3,"中文,描述\"引用\"\r\n第二行");r1=form.SaveRecord();Check(form.RecordCount==1,"edit updates same record without duplication");
            form.NewRecord();form.SetField(0," y1 ");Reject(()=>form.SaveRecord(),"case and whitespace duplicate rejected");
            form.SetField(0," ");Reject(()=>form.SaveRecord(),"empty number rejected");
            form.SetField(0,"Y1V01");form.SetCategory("阀片");form.SetField(11,"missing");Reject(()=>form.SaveRecord(),"missing relationship rejected before save");
            form.SetField(11,"Y1");doc.SelectSet.RemoveAll();doc.SelectSet.Add(two);form.CaptureSelection();var r2=form.SaveRecord();
            Check(r2.IslandId==r1.Id&&r2.ReferenceKey!=r1.ReferenceKey,"same-part instances have distinct keys; number resolves to island ID");
            doc.SelectSet.RemoveAll();
            form.SelectIndex(0);Check(form.Locate(true).Name==one.Name,"first instance highlights and range zoom succeeds");
            app.DoIdle();((dynamic)app.ActiveWindow).View.SaveAsImage(Path.Combine(dir,"native-locate.png"),1200,800);
            using(var bmp=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bmp,new Rectangle(0,0,form.Width,form.Height));bmp.Save(Path.Combine(dir,"lineup-form.png"));}
            string csv=Path.Combine(dir,"Lineup.csv");form.ExportTo(csv);var rows=LineupCsv.Read(File.ReadAllText(csv));
            Check(rows.Count==3&&rows.All(x=>x.Length==13)&&rows[1][3]==r1.Description&&rows[2][11]=="Y1","actual form CSV exports 13 fields, Chinese, quotes, newline and relationship numbers");
            form.Close();form.Dispose();form=null;
            Check(Hash(file)==asmHash&&Hash(partFile)==partHash,"Lineup leaves assembly and part file hashes unchanged");
            doc.Close(false);doc=null;doc=(A.AssemblyDocument)app.Documents.Open(file);
            var loaded=LineupProject.Load(Path.ChangeExtension(file,".lineup.xml"),file);
            Check(LineupCad.Resolve(doc,loaded.Records[0]).Name==oneName(loaded.Records[0])&&LineupCad.Resolve(doc,loaded.Records[1]).Name==oneName(loaded.Records[1]),"both native keys rebind after assembly close and reopen");
            form=new LineupForm(app,doc);form.Show();Application.DoEvents();Check(form.RecordCount==2,"saved project auto-loads when Lineup opens");
            form.SelectIndex(1);Check(form.GetField(0)=="Y1V01"&&form.GetField(11)=="Y1","record fields and relation reload in form");form.Locate(true);
            form.Close();form.Dispose();form=null;
            string xml=Path.ChangeExtension(file,".lineup.xml");string xmlHash=Hash(xml);
            // Simulate a failed atomic save without changing the existing project.
            string blocked=Path.Combine(dir,"blocked.lineup.xml");Directory.CreateDirectory(blocked);
            try{loaded.Save(blocked);throw new Exception("Expected save failure");}catch(IOException){Check(Hash(xml)==xmlHash,"failed save preserves prior project");}
            Console.WriteLine("LINEUP OUTPUT "+dir);
        }finally{if(form!=null)form.Dispose();if(doc!=null)doc.Close(false);}
    }
    static string oneName(LineupRecord r){return r.InstancePath[0];}
    public static void Reopen(F.Application app,string dir){
        if(app==null)throw new InvalidOperationException("Requires native host.");
        string file=Path.Combine(dir,"LineupFixture.asm");string before=Hash(file);
        var doc=(A.AssemblyDocument)app.Documents.Open(file);
        var loaded=LineupProject.Load(Path.ChangeExtension(file,".lineup.xml"),file);
            Check(loaded.Records.Count==2,"fresh CAD process loads two persisted records");
        foreach(var r in loaded.Records)Check(LineupCad.Resolve(doc,r).Name==oneName(r),"fresh CAD process rebinds "+r.Number);
        using(var form=new LineupForm(app,doc)){
            form.Show();Application.DoEvents();form.SelectIndex(1);form.Locate(true);
            Check(form.RecordCount==2&&form.GetField(11)=="Y1","fresh CAD process form reload and highlight/zoom");
            using(var bmp=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bmp,new Rectangle(0,0,form.Width,form.Height));bmp.Save(Path.Combine(dir,"restarted-lineup-form.png"));}
        }
        Check(Hash(file)==before,"restart validation leaves assembly unchanged");
        Diagnostics diagnostic=null;
        foreach(F.AddIn addin in app.AddIns)if(string.Equals(addin.GUID,"{8C05165C-65A4-4EF2-A138-508589D82004}",StringComparison.OrdinalIgnoreCase))diagnostic=addin.Object as Diagnostics;
        Check(diagnostic!=null&&diagnostic.MenuStatus.StartsWith("Registered ")&&diagnostic.CommandFlags(3)==1&&diagnostic.NativeCommandId(3)>0,"actual registered native host exposes enabled Lineup command");
        diagnostic.OpenLineupPanel();Application.DoEvents();
        var hosted=Application.OpenForms.Cast<Form>().OfType<LineupTableForm>().Single();
        Check(hosted.Visible&&hosted.RecordCount==2,"native host command opens owned Lineup window with saved records");
        hosted.SetCategory("全部");hosted.Grid.CurrentCell=hosted.Grid.Rows[1].Cells[1];hosted.Locate();
        using(var bmp=new Bitmap(hosted.Width,hosted.Height)){hosted.DrawToBitmap(bmp,new Rectangle(0,0,hosted.Width,hosted.Height));bmp.Save(Path.Combine(dir,"native-host-lineup-form.png"));}
        // Leave only this generated fixture open for visible native-menu acceptance.
        Application.ThreadException+=(sender,error)=>File.AppendAllText(Path.Combine(dir,"shutdown-exception.log"),error.Exception.ToString()+Environment.NewLine);
    }

    // 实机端到端 4 步工作流验证：导入本地异构 Lineup 表 → 标记 CAD 模型（含暂停/阀岛共用/全量高亮）→ CAD 真机截图自动投影画红箭头（含 H/W 继承/阀岛扇形错开/二维无交叉/3栏PNG渲染）→ 嵌回原表 & 撤回
    public static void Workflow4Native(F.Application app, string output) {
        if (app == null) throw new InvalidOperationException("Workflow4Native requires a live TianGong CAD instance.");
        string dir = Path.Combine(Path.GetFullPath(output), "wf4-live-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(dir);
        string asmFile = Path.Combine(dir, "ST110-Workflow-E2E.asm");
        string partFile = Path.Combine(dir, "BlockPart.par");
        string localXlsx = Path.Combine(dir, "ST110-本地非标表格.xlsx");
        A.AssemblyDocument doc = null;
        LineupTableForm form = null;
        try {
            // 1. 在天工 CAD 里构建真实嵌套子装配 + 5 个空间分散主零件 + 1 个远端件（验证子装配/内件投影、隐藏过滤、视口裁切）
            string subAsmFile = Path.Combine(dir, "SubMech.asm");
            string subPartFile = Path.Combine(dir, "SubBlock.par");
            var spec = new PanelSpec { Width = .14, Height = .09, Thickness = .04, Origin = new V3(), U = new V3(1, 0, 0), V = new V3(0, 1, 0), N = new V3(0, 0, 1) };
            A.AssemblyDocument subDoc = (A.AssemblyDocument)app.Documents.Add("SolidEdge.AssemblyDocument");
            try {
                subDoc.SaveAs(subAsmFile);
                var sp1 = CadBuilder.Generate(app, subDoc, spec, subPartFile);
                var sp2 = subDoc.Occurrences.AddByFilename(subPartFile);
                Array ms2 = Transform.Frame(new V3(0.22, 0.00, 0.00), new V3(1, 0, 0), new V3(0, 1, 0), new V3(0, 0, 1)).M;
                sp2.PutMatrix(ref ms2, true);
                subDoc.Save();
            } finally {
                subDoc.Close(false);
            }

            doc = (A.AssemblyDocument)app.Documents.Add("SolidEdge.AssemblyDocument");
            doc.SaveAs(asmFile);
            var occCyl1 = CadBuilder.Generate(app, doc, spec, partFile);
            Array m1 = Transform.Frame(new V3(-0.32, 0.20, 0.04), new V3(1, 0, 0), new V3(0, 1, 0), new V3(0, 0, 1)).M;
            occCyl1.PutMatrix(ref m1, true);

            var occCyl2 = doc.Occurrences.AddByFilename(partFile);
            Array m2 = Transform.Frame(new V3(0.30, 0.18, 0.02), new V3(1, 0, 0), new V3(0, 1, 0), new V3(0, 0, 1)).M;
            occCyl2.PutMatrix(ref m2, true);

            var occValve = doc.Occurrences.AddByFilename(partFile);
            Array m3 = Transform.Frame(new V3(-0.26, -0.22, 0.00), new V3(1, 0, 0), new V3(0, 1, 0), new V3(0, 0, 1)).M;
            occValve.PutMatrix(ref m3, true);

            var occSe1 = doc.Occurrences.AddByFilename(partFile);
            Array m4 = Transform.Frame(new V3(0.34, -0.18, 0.06), new V3(1, 0, 0), new V3(0, 1, 0), new V3(0, 0, 1)).M;
            occSe1.PutMatrix(ref m4, true);

            var occE1 = doc.Occurrences.AddByFilename(partFile);
            Array m5 = Transform.Frame(new V3(0.02, 0.28, -0.05), new V3(1, 0, 0), new V3(0, 1, 0), new V3(0, 0, 1)).M;
            occE1.PutMatrix(ref m5, true);

            // 嵌套子装配（带平移+90°旋转）供专项验证 SubOccurrence 投影与 HasAnyVisibleChild / 父子隐藏过滤
            var occSubAsm = doc.Occurrences.AddByFilename(subAsmFile);
            Array mSub = Transform.Frame(new V3(0.05, -0.35, 0.08), new V3(0, 1, 0), new V3(-1, 0, 0), new V3(0, 0, 1)).M;
            occSubAsm.PutMatrix(ref mSub, true);

            doc.Save();
            try { ((dynamic)app.ActiveWindow).View.Fit(); ((dynamic)app.ActiveWindow).View.Update(); } catch { }
            app.DoIdle();
            Check(doc.Occurrences.Count == 6 && occSubAsm.Subassembly && occSubAsm.SubOccurrences.Count == 2,
                "live CAD assembly built with 5 top-level parts + 1 rotated nested subassembly (2 sub-parts)");

            // 2. 生成一份贴近真实的非标本地 Lineup Excel（封面在 Sheet0、改名 BOM 在 Sheet1、含重复 E01、含 / 占位符、含 -H 磁开、含 V3.0 占位表头 CAD 页）
            WriteRealisticLocalXlsx(localXlsx);

            // 3. 打开真实 LineupTableForm 执行 4 步实机流程
            form = new LineupTableForm(app, doc, Path.Combine(dir, "wf4-models.xml"));
            form.Show();
            Application.DoEvents();

            // 步骤 ①：导入本地表格
            form.ImportXlsx(localXlsx);
            Application.DoEvents();
            Check(form.ActiveViewMode == 3, "Step 1 ImportXlsx switches to BOM总表 view for clean full-table verification");
            Check(form.RecordCount == 13, "Step 1 imports 11 valid + 2 unnumbered placeholder rows (merged duplicate E01): got " + form.RecordCount);
            SaveFormShot(form, Path.Combine(dir, "step1-imported-bom.png"));

            // 步骤 ②：标记模型（实机测试：可见监听开关、贴边模式、暂停防误绑、点选绑定、阀岛一键共用、全量3D高亮）
            form.GoStep(1);
            Application.DoEvents();
            Check(form.ModelMarkView != null && form.ModelMarkView.Visible, "Step 2 ModelMarkPanel visible");
            Check(form.ModelMarkView.WatchToggleVisibleForTest, "Step 2 CAD watch toggle button visible when attached to live CAD");
            Check(form.ModelMarkView.VisibleItemCount == 7, "Step 2 Primary view shows 7 primary items (2 cyl + 3 valves + SE01 + E01), excluding 4 H/W + 2 placeholders");
            SaveFormShot(form, Path.Combine(dir, "step2-mark-full.png"));

            form.SetMarkDockMode(true);
            Application.DoEvents();
            var unbindBtn = (Button)typeof(LineupModelMarkPanel).GetField("btnUnbind", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(form.ModelMarkView);
            Check(form.MarkDockMode && form.ModelMarkView.IsCompactDock && form.ModelMarkView.WatchToggleVisibleForTest && form.Width <= Ui.S(410),
                "Step 2 slim dock mode keeps watch toggle visible at <= 410px width");
            Check(unbindBtn != null && unbindBtn.Parent != null && unbindBtn.Right <= unbindBtn.Parent.ClientSize.Width + 1,
                "Step 2 slim dock mode fits all 5 action buttons without clipping 解绑 (right=" + unbindBtn.Right + ", avail=" + unbindBtn.Parent.ClientSize.Width + ")");
            SaveFormShot(form, Path.Combine(dir, "step2-mark-dock.png"));

            // 暂停点选监听：即使在 CAD 中选中零件也绝不误绑
            var loaded0 = LineupProject.Load(Path.ChangeExtension(asmFile, ".lineup.xml"), asmFile);
            var rCyl1 = loaded0.Records.Single(r => r.Number == "ST110-Y1C01");
            var rCyl2 = loaded0.Records.Single(r => r.Number == "ST110-Y1C02");
            var rV1 = loaded0.Records.Single(r => r.Number == "ST110-Y1V01");
            var rV2 = loaded0.Records.Single(r => r.Number == "ST110-Y1V02");
            var rV3 = loaded0.Records.Single(r => r.Number == "ST110-Y1V03");
            var rSe1 = loaded0.Records.Single(r => r.Number == "SE01");
            var rE1 = loaded0.Records.Single(r => r.Number == "E01");

            form.ModelMarkView.SyncFromProject(rCyl1.Id);
            form.ModelMarkView.AutoWatchEnabled = false;
            doc.SelectSet.RemoveAll(); doc.SelectSet.Add(occCyl1);
            form.ModelMarkView.PollCadSelectionForTest();
            var afterPaused = LineupProject.Load(Path.ChangeExtension(asmFile, ".lineup.xml"), asmFile);
            Check(string.IsNullOrEmpty(afterPaused.Records.Single(r => r.Id == rCyl1.Id).ReferenceKey),
                "Step 2 paused AutoWatch prevents accidental binding while clicking CAD parts");

            // 恢复点选监听，依次点选 5 个真实 3D 零件自动绑定
            doc.SelectSet.RemoveAll();
            form.ModelMarkView.AutoWatchEnabled = true;

            Action<string, object> pickAndBind = (recId, occ) => {
                form.ModelMarkView.SyncFromProject(recId);
                doc.SelectSet.RemoveAll();
                doc.SelectSet.Add(occ);
                // 连续两拍稳定防抖（模拟真实 220ms + 220ms 监听）
                form.ModelMarkView.PollCadSelectionForTest();
                form.ModelMarkView.PollCadSelectionForTest();
                Application.DoEvents();
            };
            pickAndBind(rCyl1.Id, occCyl1);
            // 复测：重复点选当前行已绑定的同一模型应无副作用不误跳转，再测试贴边模式冲突条（点选已被 C01 占用的模型绑给 C02）
            form.ModelMarkView.SyncFromProject(rCyl1.Id);
            doc.SelectSet.RemoveAll(); doc.SelectSet.Add(occCyl1);
            form.ModelMarkView.PollCadSelectionForTest();
            form.ModelMarkView.PollCadSelectionForTest();
            Application.DoEvents();
            Check(form.ModelMarkView.SelectedRecordId == rCyl1.Id, "Step 2 re-clicking same already-bound CAD part is a clean no-op");

            form.ModelMarkView.SyncFromProject(rCyl2.Id);
            doc.SelectSet.RemoveAll(); doc.SelectSet.Add(occCyl1);
            form.ModelMarkView.PollCadSelectionForTest();
            form.ModelMarkView.PollCadSelectionForTest();
            Application.DoEvents();
            Check(form.ModelMarkView.HasConflictBannerForTest, "Step 2 selecting already-bound part shows inline conflict bar in slim dock");
            var confDismiss = (Button)typeof(LineupModelMarkPanel).GetField("btnConflictDismiss", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(form.ModelMarkView);
            Check(confDismiss != null && confDismiss.Parent != null && confDismiss.Right <= confDismiss.Parent.ClientSize.Width + 2,
                "Step 2 slim dock conflict bar fits all 4 buttons without clipping (right=" + confDismiss.Right + ", avail=" + confDismiss.Parent.ClientSize.Width + ")");
            SaveFormShot(form, Path.Combine(dir, "step2-mark-dock-conflict.png"));

            // 改绑回独立零件 occCyl2
            pickAndBind(rCyl2.Id, occCyl2);
            pickAndBind(rV1.Id, occValve);
            Check(form.ModelMarkView.HasIslandBannerForTest, "Step 2 binding first valve ST110-Y1V01 pops inline valve-island batch-share bar");
            // 直接点一键共用（无需手动重新选中 ST110-Y1V01！）
            int sharedApplied = form.ModelMarkView.ApplyBoundValveToIslandSiblingsForTest();
            Check(sharedApplied == 2, "Step 2 valve island one-click share binds remaining 2 sibling valves immediately from inline banner");
            Check(form.ModelMarkView.SelectedRecordId == rSe1.Id, "Step 2 after valve island batch share auto-advances past bound siblings straight to SE01");

            pickAndBind(rSe1.Id, occSe1);
            pickAndBind(rE1.Id, occE1);
            Check(!form.ModelMarkView.AutoWatchEnabled, "Step 2 auto-pauses AutoWatch once all 7 primary items are bound to prevent accidental overwrite");

            // 全量高亮已标模型（实机 HighlightSet）
            form.ModelMarkView.ToggleHighlightAllForTest();
            Check(form.ModelMarkView.HighlightAllActive, "Step 2 Highlight All Bound activates real CAD HighlightSet");
            form.ModelMarkView.ToggleHighlightAllForTest();
            Check(!form.ModelMarkView.HighlightAllActive, "Step 2 Highlight All Bound clears cleanly");

            form.SetMarkDockMode(false);
            Application.DoEvents();

            // 步骤 ③：CAD 真机截图 + 3D→2D 投影 + H/W 继承 + 阀岛扇形错开 + 0 交叉 + 高清 PNG 渲染
            form.GoStep(2);
            Application.DoEvents();
            var projNow = LineupProject.Load(Path.ChangeExtension(asmFile, ".lineup.xml"), asmFile);
            var targetIds = projNow.Records.Where(r => !string.IsNullOrWhiteSpace(r.Number)).Select(r => r.Id).ToList();
            Check(targetIds.Count == 11, "11 numbered BOM records ready for CAD capture");

            form.Hide();
            Application.DoEvents();
            LineupCadPage capturedPage;
            try {
                capturedPage = LineupLocation.CapturePage(app, doc, projNow, targetIds, "隔热垫上线总图", true, true, true, null);
            } finally {
                form.Show();
                Application.DoEvents();
            }

            string capImgPath = LineupProject.ResolveCadImagePath(asmFile, capturedPage.ImageFile);
            Check(File.Exists(capImgPath) && new FileInfo(capImgPath).Length > 4096, "Step 3 real CAD screenshot PNG saved (> 4KB)");
            int okCnt = capturedPage.Points.Count(pt => pt.State == "ok");
            int meshCnt = capturedPage.Points.Count(pt => pt.Method == "3d-mesh-projection");
            int hwCnt = capturedPage.Points.Count(pt => pt.Method == "3d-parent-cylinder");
            Console.WriteLine("CAPTURE STATS: ok=" + okCnt + "/" + capturedPage.Points.Count + " mesh=" + meshCnt + " hwInherit=" + hwCnt);
            Check(okCnt == 11, "Step 3 all 11 records (7 primary + 4 H/W) projected to State=ok in live CAD");
            Check(meshCnt == 7 && hwCnt == 4, "Step 3 7 primary via 3d-mesh-projection and 4 H/W (incl. hyphenated -H) via 3d-parent-cylinder");

            // 验证 3 个共用同一阀岛 3D 模型的阀片已自动扇形错开（无像素重叠）
            var vPts = capturedPage.Points.Where(pt => pt.Number.StartsWith("ST110-Y1V")).ToList();
            Check(vPts.Count == 3, "all 3 shared valves present on captured page");
            for (int i = 0; i < vPts.Count; i++) {
                for (int j = i + 1; j < vPts.Count; j++) {
                    double dist = Math.Sqrt(Math.Pow(vPts[i].X - vPts[j].X, 2) + Math.Pow(vPts[i].Y - vPts[j].Y, 2));
                    Check(dist >= 0.008, "shared valve points fanned apart: " + vPts[i].Number + " vs " + vPts[j].Number + " d=" + dist.ToString("0.0000"));
                }
            }

            // 验证二维几何无交叉
            var byId = projNow.Records.ToDictionary(r => r.Id);
            var byNum = projNow.Records.Where(r => !string.IsNullOrWhiteSpace(r.Number)).ToDictionary(r => r.Number.Trim(), StringComparer.OrdinalIgnoreCase);
            var plan = LineupCadLayout.Solve(capturedPage, 1, byId, byNum, null);
            int leftCross = LineupCadLayout.CountSideCrossings(plan.Callouts, "left");
            int rightCross = LineupCadLayout.CountSideCrossings(plan.Callouts, "right");
            Check(leftCross == 0 && rightCross == 0, "Step 3 live CAD projection layout has 0 arrow crossings (L=" + leftCross + ", R=" + rightCross + ")");

            // 保存图页到项目并刷新画布 + 导出 2200px 3栏高清 PNG
            projNow.CadPages.Add(capturedPage);
            projNow.Save(Path.ChangeExtension(asmFile, ".lineup.xml"));
            // 同步给当前打开的 form（关闭重开模拟真实持久化恢复，顺便验证零丢失）
            form.Close(); form.Dispose(); form = null;
            form = new LineupTableForm(app, doc, Path.Combine(dir, "wf4-models.xml"));
            form.Show();
            form.GoStep(2);
            Application.DoEvents();
            Check(form.CadStudioView.HasPages, "Step 3 persisted CAD page reloads cleanly in CadStudioPanel");
            SaveFormShot(form, Path.Combine(dir, "step3-cad-studio.png"));

            var pngFiles = LineupCadRenderer.ExportAllPagesPng(projNow, Path.Combine(dir, "png-out"), 2200);
            Check(pngFiles.Count == 1 && File.Exists(pngFiles[0]), "Step 3 renders 2200px 3-column PNG");
            File.Copy(pngFiles[0], Path.Combine(dir, "rendered-cad-page.png"), true);

            // 步骤 ④：导出视图主按钮自动切换为「嵌入原表格」+ 真机 COM 嵌入原表（识别 V3.0 占位表头为空白模板）+ 撤回验证
            form.GoStep(3);
            Application.DoEvents();
            Check(form.ExportView != null && form.ExportView.Visible, "Step 4 ExportPanel visible");
            var priBtn = (Button)typeof(LineupTableForm).GetField("btnFooterPri", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(form);
            Check(priBtn != null && priBtn.Text == "嵌入原表格", "Step 4 footer primary button adapts to 嵌入原表格 when source workbook is linked (got: " + (priBtn == null ? "null" : priBtn.Text) + ")");
            SaveFormShot(form, Path.Combine(dir, "step4-export.png"));

            var embedRes = LineupExcelComWriter.EmbedCadPages(new LineupEmbedRequest {
                WorkbookPath = localXlsx,
                Project = projNow,
                SkipExistingNumbersInTarget = true
            });
            Console.WriteLine("LIVE EMBED: engine=" + embedRes.EngineName + " blank=" + embedRes.ReplacedBlankTemplate + " rows=" + embedRes.Batch.StartRow + ".." + embedRes.Batch.EndRow + " callouts=" + embedRes.CalloutsWritten + " arrows=" + embedRes.ArrowsWritten);
            Check(embedRes.ReplacedBlankTemplate && embedRes.Batch.StartRow == 1, "Step 4 embeds into blank V3.0 placeholder CAD sheet at row 1");
            Check(embedRes.CalloutsWritten == 11 && embedRes.ArrowsWritten == 11, "Step 4 writes all 11 callouts and 11 red arrows into Excel");

            var rbRes = LineupExcelComWriter.RollbackBatch(embedRes.Batch);
            Check(rbRes.DeletedRows >= 41 && rbRes.DeletedShapes >= 12, "Step 4 RollbackBatch cleanly deletes embedded rows and shapes");

            // 再嵌回一次供产物留档核查
            LineupExcelComWriter.EmbedCadPages(new LineupEmbedRequest {
                WorkbookPath = localXlsx,
                Project = projNow,
                SkipExistingNumbersInTarget = true
            });

            // 专项实机验证：嵌套子装配（Occurrence 整件 + SubOccurrence 内件）投影、子件全隐藏 HasAnyVisibleChild、父子装隐藏、镜头局部放大视口裁切
            var subChild1 = occSubAsm.SubOccurrences.Item(1);
            var subChild2 = occSubAsm.SubOccurrences.Item(2);
            var subProj = new LineupProject { AssemblyFile = asmFile };
            var recWholeSub = new LineupRecord { Category = "气缸", Number = "SUB-WHOLE", Description = "嵌套子装配整件" };
            var recSubPart1 = new LineupRecord { Category = "气缸", Number = "SUB-P1", Description = "子装配内件1" };
            var recSubPart2 = new LineupRecord { Category = "普通传感器", Number = "SUB-P2", Description = "子装配内件2" };
            var recTopCyl = new LineupRecord { Category = "气缸", Number = "TOP-C1", Description = "顶层气缸" };
            LineupCad.CaptureOccurrence(occSubAsm, recWholeSub);
            LineupCad.CaptureOccurrence(subChild1, recSubPart1);
            LineupCad.CaptureOccurrence(subChild2, recSubPart2);
            LineupCad.CaptureOccurrence(occCyl1, recTopCyl);
            subProj.Records.AddRange(new[] { recWholeSub, recSubPart1, recSubPart2, recTopCyl });
            var subIds = new[] { recWholeSub.Id, recSubPart1.Id, recSubPart2.Id, recTopCyl.Id };

            // A) 全可见：嵌套子装配整件与两个旋转后的 SubOccurrence 内件均应投影成功
            ((dynamic)app.ActiveWindow).View.Fit();
            ((dynamic)app.ActiveWindow).View.Update();
            app.DoIdle();
            var visAll = LineupLocation.FindVisibleBoundRecordIds(app, doc, subProj);
            Check(visAll.Count == 4, "nested subassembly all-visible: FindVisibleBoundRecordIds returns all 4 records (got " + visAll.Count + ")");
            var subCapAll = LineupLocation.CapturePage(app, doc, subProj, subIds, "子装配全可见", false, false, true, null);
            Check(subCapAll.Points.All(p => p.State == "ok"), "nested subassembly all-visible: all 4 (incl. rotated SubOccurrence) project to State=ok");
            Console.WriteLine("SUBASM ALL-VIS: " + string.Join("; ", subCapAll.Points.Select(p => p.Number + "=" + p.Method + "(" + p.X.ToString("0.00") + "," + p.Y.ToString("0.00") + ")")));

            // B) 保持父子装配 Visible=true，把其内部全部子件隐藏：HasAnyVisibleChild 必须拦截掉 SUB-WHOLE 防止幽灵箭头！
            subChild1.Visible = false;
            subChild2.Visible = false;
            ((dynamic)app.ActiveWindow).View.Update();
            app.DoIdle();
            var visAllChildrenHidden = LineupLocation.FindVisibleBoundRecordIds(app, doc, subProj);
            Console.WriteLine("SUBASM CHILDREN-HIDDEN: occSubAsm.Visible=" + occSubAsm.Visible + " visCount=" + visAllChildrenHidden.Count);
            Check(!visAllChildrenHidden.Contains(recWholeSub.Id) && !visAllChildrenHidden.Contains(recSubPart1.Id) && !visAllChildrenHidden.Contains(recSubPart2.Id) && visAllChildrenHidden.Contains(recTopCyl.Id),
                "HasAnyVisibleChild excludes subassembly when all child SubOccurrences are hidden");

            // C) 恢复子件 Visible=true，隐藏父子装配 occSubAsm.Visible=false：内部 SubOccurrence 必须全部判隐藏！
            subChild1.Visible = true;
            subChild2.Visible = true;
            occSubAsm.Visible = false;
            ((dynamic)app.ActiveWindow).View.Update();
            app.DoIdle();
            var visParentHidden = LineupLocation.FindVisibleBoundRecordIds(app, doc, subProj);
            Check(!visParentHidden.Contains(recWholeSub.Id) && !visParentHidden.Contains(recSubPart1.Id) && !visParentHidden.Contains(recSubPart2.Id) && visParentHidden.Contains(recTopCyl.Id),
                "hiding parent subassembly excludes its inner SubOccurrences from visible projection");

            // D) 全部恢复可见并局部特写放大到 occCyl1，验证视野外的子装配被视口裁切排除而非贴边乱画箭头
            occSubAsm.Visible = true;
            subChild1.Visible = true;
            subChild2.Visible = true;
            double cx0, cy0, cz0, cx1, cy1, cz1;
            occCyl1.Range(out cx0, out cy0, out cz0, out cx1, out cy1, out cz1);
            ((dynamic)app.ActiveWindow).View.RangeZoomCamera(cx0 - 0.01, cy0 - 0.01, cz0 - 0.01, cx1 + 0.01, cy1 + 0.01, cz1 + 0.01);
            ((dynamic)app.ActiveWindow).View.Update();
            app.DoIdle();
            var visZoomed = LineupLocation.FindVisibleBoundRecordIds(app, doc, subProj);
            var subCapZoomed = LineupLocation.CapturePage(app, doc, subProj, subIds, "局部放大视野裁切", false, false, true, null);
            Console.WriteLine("SUBASM ZOOMED VIS: " + string.Join(",", subProj.Records.Where(r => visZoomed.Contains(r.Id)).Select(r => r.Number)));
            Console.WriteLine("SUBASM ZOOMED CAP: " + string.Join("; ", subCapZoomed.Points.Select(p => p.Number + "=" + p.State + "/" + p.Method + "(" + p.X.ToString("0.000") + "," + p.Y.ToString("0.000") + ")")));
            File.Copy(LineupProject.ResolveCadImagePath(asmFile, subCapZoomed.ImageFile), Path.Combine(dir, "subasm-zoomed.png"), true);
            Check(visZoomed.Contains(recTopCyl.Id) && !visZoomed.Contains(recWholeSub.Id),
                "zoomed-in camera excludes off-screen subassembly from FindVisibleBoundRecordIds (count=" + visZoomed.Count + ")");
            Check(subCapZoomed.Points.Single(p => p.Number == "TOP-C1").State == "ok"
                && subCapZoomed.Points.Single(p => p.Number == "SUB-WHOLE").State == "unresolved",
                "zoomed-in CapturePage marks off-screen part unresolved instead of clamping to edge");

            // E) 45°旋转 + 2层嵌套大型子装配（72 个可见叶件 >= 64）：由两套 36 叶内层子装对角布置并整体旋转 45° 构成，
            //    其旋转后的父级松散世界 AABB 完全包住 occCyl1（空白角）：
            //    验证：1) 全景下走 3d-mesh-projection 且高速精准；2) 特写放大到 occCyl1 时 72 个真实叶件均被层次视口剪枝排除，
            //    绝不退回松散父 AABB 误报可见或画幽灵箭头；3) 隐藏中间层子装配能正确排除 2 层嵌套叶件。
            string innerAFile = Path.Combine(dir, "LargeInnerA36.asm");
            string innerBFile = Path.Combine(dir, "LargeInnerB36.asm");
            string largeAsmFile = Path.Combine(dir, "LargeIsland72.asm");
            string smallLeafFile = Path.Combine(dir, "SmallLeaf.par");
            var leafSpec = new PanelSpec { Width = .022, Height = .022, Thickness = .022, Origin = new V3(), U = new V3(1, 0, 0), V = new V3(0, 1, 0), N = new V3(0, 0, 1) };
            A.AssemblyDocument innerADoc = (A.AssemblyDocument)app.Documents.Add("SolidEdge.AssemblyDocument");
            try {
                innerADoc.SaveAs(innerAFile);
                CadBuilder.Generate(app, innerADoc, leafSpec, smallLeafFile);
                for (int k = 1; k < 36; k++) {
                    var lf = innerADoc.Occurrences.AddByFilename(smallLeafFile);
                    Array mlf = Transform.Frame(new V3((k % 6) * 0.026, (k / 6) * 0.026, 0.00), new V3(1, 0, 0), new V3(0, 1, 0), new V3(0, 0, 1)).M;
                    lf.PutMatrix(ref mlf, true);
                }
                innerADoc.Save();
            } finally {
                innerADoc.Close(false);
            }
            A.AssemblyDocument innerBDoc = (A.AssemblyDocument)app.Documents.Add("SolidEdge.AssemblyDocument");
            try {
                innerBDoc.SaveAs(innerBFile);
                for (int k = 0; k < 36; k++) {
                    var lf = innerBDoc.Occurrences.AddByFilename(smallLeafFile);
                    Array mlf = Transform.Frame(new V3((k % 6) * 0.026, (k / 6) * 0.026, 0.00), new V3(1, 0, 0), new V3(0, 1, 0), new V3(0, 0, 1)).M;
                    lf.PutMatrix(ref mlf, true);
                }
                innerBDoc.Save();
            } finally {
                innerBDoc.Close(false);
            }
            A.AssemblyDocument largeDoc = (A.AssemblyDocument)app.Documents.Add("SolidEdge.AssemblyDocument");
            try {
                largeDoc.SaveAs(largeAsmFile);
                var oA = largeDoc.Occurrences.AddByFilename(innerAFile);
                Array mA = Transform.Frame(new V3(-0.62, -0.12, 0.00), new V3(1, 0, 0), new V3(0, 1, 0), new V3(0, 0, 1)).M;
                oA.PutMatrix(ref mA, true);
                var oB = largeDoc.Occurrences.AddByFilename(innerBFile);
                Array mB = Transform.Frame(new V3(0.46, 0.02, 0.00), new V3(1, 0, 0), new V3(0, 1, 0), new V3(0, 0, 1)).M;
                oB.PutMatrix(ref mB, true);
                largeDoc.Save();
            } finally {
                largeDoc.Close(false);
            }
            ((dynamic)doc).Activate();
            app.DoIdle();
            var occLarge = doc.Occurrences.AddByFilename(largeAsmFile);
            double c45 = Math.Cos(Math.PI / 4.0), s45 = Math.Sin(Math.PI / 4.0);
            Array mLargeRot = Transform.Frame(new V3(-0.05, 0.00, 0.00), new V3(c45, s45, 0), new V3(-s45, c45, 0), new V3(0, 0, 1)).M;
            occLarge.PutMatrix(ref mLargeRot, true);
            doc.Save();
            var subLargeInnerA = occLarge.SubOccurrences.Item(1);
            var subLargeLeaf1 = subLargeInnerA.SubOccurrences.Item(1);
            Check(occLarge.Subassembly && occLarge.SubOccurrences.Count == 2 && subLargeInnerA.SubOccurrences.Count == 36,
                "built live 45-deg rotated 2-level nested 72-leaf large subassembly (>= 64 leaves) inside top assembly");

            double lx0, ly0, lz0, lx1, ly1, lz1;
            occLarge.Range(out lx0, out ly0, out lz0, out lx1, out ly1, out lz1);
            double cMidX = (cx0 + cx1) * 0.5, cMidY = (cy0 + cy1) * 0.5;
            Check(cMidX > lx0 && cMidX < lx1 && cMidY > ly0 && cMidY < ly1,
                "occCyl1 sits strictly inside the empty corner of rotated 72-leaf subassembly's loose world AABB");

            var largeProj = new LineupProject { AssemblyFile = asmFile };
            var recLarge = new LineupRecord { Category = "阀片", Number = "LARGE-72", Description = "45度旋转2层72件大型阀岛总成" };
            var recLargeLeaf = new LineupRecord { Category = "阀片", Number = "LARGE-LEAF1", Description = "2层嵌套叶件1" };
            var recTop2 = new LineupRecord { Category = "气缸", Number = "TOP-C1", Description = "顶层气缸" };
            LineupCad.CaptureOccurrence(occLarge, recLarge);
            LineupCad.CaptureOccurrence(subLargeLeaf1, recLargeLeaf);
            LineupCad.CaptureOccurrence(occCyl1, recTop2);
            largeProj.Records.AddRange(new[] { recLarge, recLargeLeaf, recTop2 });
            var largeIds = new[] { recLarge.Id, recLargeLeaf.Id, recTop2.Id };

            // E1) 全景等轴测：旋转 2 层 72 叶件大子装配及内层叶件均可见并走 3d-mesh-projection
            LineupLocation.SetIsometric(app);
            ((dynamic)app.ActiveWindow).View.RangeZoomCamera(
                Math.Min(lx0, cx0) - 0.15, Math.Min(ly0, cy0) - 0.15, Math.Min(lz0, cz0) - 0.15,
                Math.Max(lx1, cx1) + 0.15, Math.Max(ly1, cy1) + 0.15, Math.Max(lz1, cz1) + 0.15);
            ((dynamic)app.ActiveWindow).View.Update();
            app.DoIdle();
            var swLarge = System.Diagnostics.Stopwatch.StartNew();
            var visLargeFull = LineupLocation.FindVisibleBoundRecordIds(app, doc, largeProj);
            var capLargeFull = LineupLocation.CapturePage(app, doc, largeProj, largeIds, "旋转72叶大子装全景", false, false, true, null);
            swLarge.Stop();
            var ptLargeFull = capLargeFull.Points.Single(p => p.Number == "LARGE-72");
            var ptLeafFull = capLargeFull.Points.Single(p => p.Number == "LARGE-LEAF1");
            var ptTopFull = capLargeFull.Points.Single(p => p.Number == "TOP-C1");
            Console.WriteLine("LARGE-72 FULL: vis=[" + string.Join(",", largeProj.Records.Where(r => visLargeFull.Contains(r.Id)).Select(r => r.Number))
                + "] LARGE-72=" + ptLargeFull.State + "/" + ptLargeFull.Method + "(" + ptLargeFull.X.ToString("0.000") + "," + ptLargeFull.Y.ToString("0.000") + ")"
                + " LEAF1=" + ptLeafFull.State + "/" + ptLeafFull.Method + "(" + ptLeafFull.X.ToString("0.000") + "," + ptLeafFull.Y.ToString("0.000") + ")"
                + " TOP-C1=" + ptTopFull.State + "/" + ptTopFull.Method + "(" + ptTopFull.X.ToString("0.000") + "," + ptTopFull.Y.ToString("0.000") + ") elapsed=" + swLarge.ElapsedMilliseconds + "ms");
            Check(visLargeFull.Contains(recLarge.Id) && visLargeFull.Contains(recLargeLeaf.Id) && visLargeFull.Contains(recTop2.Id),
                "rotated 2-level 72-leaf subassembly full view: FindVisibleBoundRecordIds includes LARGE-72, LARGE-LEAF1, TOP-C1");
            Check(ptLargeFull.State == "ok" && ptLargeFull.Method == "3d-mesh-projection" && ptLeafFull.State == "ok" && ptLeafFull.Method == "3d-mesh-projection",
                "rotated 2-level 72-leaf subassembly full view uses 3d-mesh-projection instead of loose-AABB fallback (got " + ptLargeFull.Method + ")");

            // E2) 局部特写放大到 occCyl1（其正处于旋转 72 叶大子装松散世界 AABB 的空白角内，而 72 个真实叶件全在画外）
            ((dynamic)app.ActiveWindow).View.RangeZoomCamera(cx0 - 0.01, cy0 - 0.01, cz0 - 0.01, cx1 + 0.01, cy1 + 0.01, cz1 + 0.01);
            ((dynamic)app.ActiveWindow).View.Update();
            app.DoIdle();
            var swLargeZoom = System.Diagnostics.Stopwatch.StartNew();
            var visLargeZoom = LineupLocation.FindVisibleBoundRecordIds(app, doc, largeProj);
            var capLargeZoom = LineupLocation.CapturePage(app, doc, largeProj, largeIds, "旋转72叶大子装松散盒空白角特写", false, false, true, null);
            swLargeZoom.Stop();
            var ptLargeZoom = capLargeZoom.Points.Single(p => p.Number == "LARGE-72");
            var ptLeafZoom = capLargeZoom.Points.Single(p => p.Number == "LARGE-LEAF1");
            var ptTopZoom = capLargeZoom.Points.Single(p => p.Number == "TOP-C1");
            Console.WriteLine("LARGE-72 ZOOMED: vis=" + string.Join(",", largeProj.Records.Where(r => visLargeZoom.Contains(r.Id)).Select(r => r.Number))
                + " LARGE-72=" + ptLargeZoom.State + "/" + ptLargeZoom.Method + " LEAF1=" + ptLeafZoom.State + " TOP-C1=" + ptTopZoom.State + "/" + ptTopZoom.Method
                + " elapsed=" + swLargeZoom.ElapsedMilliseconds + "ms");
            Check(visLargeZoom.Contains(recTop2.Id) && !visLargeZoom.Contains(recLarge.Id) && !visLargeZoom.Contains(recLargeLeaf.Id),
                "rotated 2-level 72-leaf subassembly zoomed into loose-AABB empty corner: FindVisibleBoundRecordIds strictly excludes LARGE-72 and LARGE-LEAF1");
            Check(ptTopZoom.State == "ok" && ptLargeZoom.State == "unresolved" && ptLeafZoom.State == "unresolved",
                "rotated 2-level 72-leaf subassembly zoomed into loose-AABB empty corner: CapturePage marks LARGE-72 unresolved (zero phantom arrow)");

            // E3) 隐藏中间层子装 subLargeInnerA 时，2 层嵌套叶件 LARGE-LEAF1 必须被排除，而整体 LARGE-72 因另一簇 InnerB 仍可见保持可见
            LineupLocation.SetIsometric(app);
            subLargeInnerA.Visible = false;
            ((dynamic)app.ActiveWindow).View.Update();
            app.DoIdle();
            var visMidHide = LineupLocation.FindVisibleBoundRecordIds(app, doc, largeProj);
            Check(visMidHide.Contains(recLarge.Id) && !visMidHide.Contains(recLargeLeaf.Id) && visMidHide.Contains(recTop2.Id),
                "hiding intermediate subassembly excludes 2-level nested leaf while keeping parent subassembly visible via remaining visible branch");
            subLargeInnerA.Visible = true;

            ((dynamic)app.ActiveWindow).View.Fit();
            ((dynamic)app.ActiveWindow).View.Update();
            app.DoIdle();

            Console.WriteLine("WF4 LIVE OUTPUT " + dir);
        } finally {
            if (form != null) { try { form.Close(); form.Dispose(); } catch { } }
            if (doc != null) { try { doc.Close(false); } catch { } }
        }
    }

    static void SaveFormShot(Form f, string path) {
        Application.DoEvents();
        using (var bmp = new Bitmap(f.Width, f.Height)) {
            f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    static void WriteRealisticLocalXlsx(string path) {
        Action<ZipArchive, string, string> put = (zip, name, body) => {
            var e = zip.CreateEntry(name);
            using (var sw = new StreamWriter(e.Open(), new UTF8Encoding(false))) sw.Write(body);
        };
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create)) {
            put(zip, "[Content_Types].xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>"
                + "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
                + "<Override PartName=\"/xl/worksheets/sheet2.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
                + "<Override PartName=\"/xl/worksheets/sheet3.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
                + "</Types>");
            put(zip, "_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>"
                + "</Relationships>");
            put(zip, "xl/workbook.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">"
                + "<sheets>"
                + "<sheet name=\"说明\" sheetId=\"1\" r:id=\"rId1\"/>"
                + "<sheet name=\"ST110电气清单\" sheetId=\"2\" r:id=\"rId2\"/>"
                + "<sheet name=\"LineUP第三版_CAD\" sheetId=\"3\" r:id=\"rId3\"/>"
                + "</sheets></workbook>");
            put(zip, "xl/_rels/workbook.xml.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>"
                + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet2.xml\"/>"
                + "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet3.xml\"/>"
                + "</Relationships>");
            put(zip, "xl/worksheets/sheet1.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>"
                + "<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>说明页</t></is></c></row></sheetData></worksheet>");
            var rows = new[] {
                new[] { "序号", "元件编号", "IO点位", "名称/描述", "规格型号", "厂家", "所属机构" },
                new[] { "1", "ST110-Y1C01", "Q10.0", "隔热垫上料夹紧气缸（较长描述测试防截断）", "MHZL2-20D", "SMC", "隔热垫夹爪 " },
                new[] { "2", "ST110-Y1C01-H", "I10.0", "夹紧气缸原位", "D-M9B", "SMC", "隔热垫夹爪" },
                new[] { "3", "ST110-Y1C01W", "I10.1", "夹紧气缸工作位", "D-M9B", "SMC", "隔热垫夹爪" },
                new[] { "4", "ST110-Y1C02", "Q10.2", "压装顶升气缸", "MGPM40-50Z", "SMC", "压装机构" },
                new[] { "5", "ST110-Y1C02H", "I10.2", "压装气缸原位", "D-M9B", "SMC", "压装机构" },
                new[] { "6", "ST110-Y1C02W", "I10.3", "压装气缸工作位", "D-M9B", "SMC", "压装机构" },
                new[] { "7", "ST110-Y1V01", "Q11.0", "夹紧电磁阀", "SY5120-5LZD", "SMC", "隔热垫夹爪" },
                new[] { "8", "ST110-Y1V02", "Q11.1", "压装电磁阀", "SY5120-5LZD", "SMC", "压装机构" },
                new[] { "9", "ST110-Y1V03", "Q11.2", "吹气电磁阀", "SY5120-5LZD", "SMC", "压装机构" },
                new[] { "10", "/", "", "先导阀，默认配置", "", "", "压装机构" },
                new[] { "11", "空位预留", "", "预留阀位", "", "", "压装机构" },
                new[] { "12", "SE01", "I12.0", "隔热垫到位光电传感器", "E3Z-T61", "OMRON", "隔热垫夹爪" },
                new[] { "13", "E01", "Q13.0", "移载伺服电机", "", "", "压装机构" },
                new[] { "14", "E01", "", "移载伺服驱动器（重复编号自动合并测试）", "HG-KR43", "三菱", "压装机构" }
            };
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
            string[] cols = { "A", "B", "C", "D", "E", "F", "G" };
            for (int r = 0; r < rows.Length; r++) {
                sb.Append("<row r=\"").Append(r + 1).Append("\">");
                for (int c = 0; c < rows[r].Length; c++) {
                    sb.Append("<c r=\"").Append(cols[c]).Append(r + 1).Append("\" t=\"inlineStr\"><is><t>")
                      .Append(System.Security.SecurityElement.Escape(rows[r][c]))
                      .Append("</t></is></c>");
                }
                sb.Append("</row>");
            }
            sb.Append("</sheetData></worksheet>");
            put(zip, "xl/worksheets/sheet2.xml", sb.ToString());
            put(zip, "xl/worksheets/sheet3.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>"
                + "<row r=\"3\"><c r=\"C3\" t=\"inlineStr\"><is><t>Y1C*/Y1C*H/*W/SE/E\n电气元件编号</t></is></c>"
                + "<c r=\"J3\" t=\"inlineStr\"><is><t>Y1C*/Y1C*H/*W/SE/E\n电气元件编号</t></is></c></row></sheetData></worksheet>");
        }
    }
}
