using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using F=SolidEdgeFramework;
[assembly:ComVisible(false)]
// 程序集版本由 tools/build.ps1 生成在 License/LicenseBuild.cs 里（授权自检会比对）。
// 测试程序访问内部成员、以及 Diagnostics 里加载 PanelTests.exe 的测试入口，只在开发构建（build.ps1 -DevBuild）里存在。
#if TG_DEV_BUILD
[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("PanelTests")]
#endif
namespace TianGongCadSuite {
    [ComVisible(true),Guid("8C05165C-65A4-4EF2-A138-508589D82004"),ProgId("TianGongCadSuite.SuiteDevAddIn"),ClassInterface(ClassInterfaceType.None)]
    public sealed class PanelAddIn : F.ISolidEdgeAddIn,F.ISEAddInEvents {
        // 功能区：「天工工具箱」→ 组「功能」（原来叫"天工工具箱 DEV"，日常用的版本不该带 DEV 字样）
        const string RibbonGroup="天工工具箱\n功能";
        const string AssemblyCategory="{26618395-09D6-11D1-BA07-080036230602}";
        F.AddIn addin;Connection events;ToolContext context;ToolRegistry registry;Diagnostics diagnostics;
        public void OnConnection(object application,F.SeConnectMode mode,F.AddIn instance){
            // 自报家门：把实际加载的 DLL 路径与版本写进 panel.log。
            // 换版本做 A/B 时先看这一行，避免"注册表换了、CAD 还加载旧 DLL"的误判。
            try{Log.Write("AddInConnect","dll="+typeof(PanelAddIn).Assembly.Location+" ver="+typeof(PanelAddIn).Assembly.GetName().Version+" cad="+((F.Application)application).Version);}catch{}
            Guard.Install();
            try{addin=instance;context=new ToolContext((F.Application)application);registry=ModuleCatalog.Create(context);
                // GuiVersion 变了 CAD 才会按新的组名重建功能区按钮（firstTime=true）；改组名/增删按钮时要跟着加一。
                addin.Description=Product.Name+" "+Product.Version;addin.GuiVersion=55;   /* 55：0.15.4 Lineup WPS真实进程识别、已开明文xlsx未保存实时同步、ROT单元格编辑防误拉进程、大子装配逐叶自适应采样与旋转嵌套验真 */addin.Visible=true;
                events=new Connection(addin.AddInEvents,typeof(F.ISEAddInEvents),this);
                // 按命令 ID 取（不要用下标：命令 1/4 已从功能区下线，下标会错位）
diagnostics=new Diagnostics(context.Application,()=>Run(registry.Find(1)),()=>Run(registry.Find(2)),()=>Run(registry.Find(3)));addin.Object=diagnostics;
                diagnostics.QueryCommand=id=>{if(context!=null)context.InvalidateProbeCache();int flags=0,bitmap=0;string text;OnCommandUpdateUI(id,ref flags,out text,ref bitmap);return flags;};
                diagnostics.GetNativeId=id=>registry.NativeId(id);
            }catch(Exception e){Log.Write("Connect",e);OnDisconnection(default(F.SeDisconnectMode));throw;}
            // 自动更新：后台问一次有没有新版本（不挡 CAD 启动；查到了等用户点命令时再提示）。
            // 批量格式转换等 /automation 隐藏进程不需要在每个并发实例里发网络更新请求。
            string cmdLine=Environment.CommandLine??"";
            bool isAutomation=cmdLine.IndexOf("/automation",StringComparison.OrdinalIgnoreCase)>=0
                ||cmdLine.IndexOf("-Embedding",StringComparison.OrdinalIgnoreCase)>=0;
            if(!isAutomation){
                try{AutoUpdate.StartBackgroundCheck();}catch(Exception e){Log.Write("UpdateStart",e);}
            }
        }
        public void OnConnectToEnvironment(string category,object environment,bool firstTime){
            if(!SupportedEnvironment(category))return;
            try{int count=registry.Commands.Count;var labels=new string[count];var localIds=new int[count];var buttons=new F.SeButtonStyle[count];
                for(int i=0;i<count;i++){var c=registry.Commands[i];labels[i]="{8C05165C-65A4-4EF2-A138-508589D82004}_"+c.Id+"\n"+c.Title+"\n"+c.Description+"\n"+c.Title;localIds[i]=c.Id;buttons[i]=F.SeButtonStyle.seButtonCaption;}
                Array names=labels,ids=localIds,styles=buttons;
                ((F.ISEAddInEx2)addin).SetAddInInfoEx2(typeof(PanelAddIn).Assembly.Location,category,RibbonGroup,0,0,0,0,count,ref names,ref ids,ref styles);
                registry.Bind(ids);
                if(firstTime)foreach(var c in registry.Commands){var button=addin.AddCommandBarButton(category,RibbonGroup,c.Id);button.Style=F.SeButtonStyle.seButtonCaption;button.Caption=c.Title;}
                diagnostics.MenuStatus="Registered "+count+" commands";
            }catch(Exception e){diagnostics.MenuStatus="ERROR: "+e.Message;Log.Write("Register",e);}
        }
        static bool SupportedEnvironment(string category){foreach(string id in new[]{AssemblyCategory,TGSDK.CATID.TGPart,TGSDK.CATID.TGDraft,TGSDK.CATID.TGSheetMetal,TGSDK.CATID.TGDMPart,TGSDK.CATID.TGDMSheetMetal})if(string.Equals(category.Trim('{','}'),id.Trim('{','}'),StringComparison.OrdinalIgnoreCase))return true;return false;}
        void Run(ToolCommand c){if(c==null)return;try{
            // 防重入总栅栏：打孔/检查/导出正在泵消息（DoEvents）期间，拦截一切功能区命令（包括检查更新、更新提示、授权弹窗），
            // 避免模态框或新命令打断进行中的原位编辑与建模事务。
            if(context!=null){context.ThrowIfAnyBusy();context.InvalidateProbeCache();}
            var owner=context==null?null:new CadOwner(context.Application.ActiveFramehWnd);
            // 有新版本：先提示一次（每次开天工最多一次；「稍后提醒」一天内不再提示）。提示完照常执行命令
            if(c.Id!=UpdateModule.CommandId){try{if(AutoUpdate.PromptIfDue(owner))return;/* 点了「立即更新」：天工马上关，不再打开命令 */}catch(Exception e){Log.Write("UpdatePrompt",e);}}
            // 命令入口栅栏：未激活、过期、换机器、时间回调或环境异常都在此拦截。「检查更新」不拦（授权出问题时也要能装新版本）
            if(c.Id!=UpdateModule.CommandId&&!TianGongCadSuite.Licensing.LicenseGate.EnsureInteractive(owner))return;
            if(!c.CanExecute())throw new InvalidOperationException("请先打开适用的 CAD 文件。");c.Execute();}catch(Exception e){Log.Write(c.Title,e);MessageBox.Show(e.Message,"天工工具箱",MessageBoxButtons.OK,MessageBoxIcon.Error);}}
        public void OnCommand(int id){if(diagnostics!=null)diagnostics.LastCommand=id;if(registry!=null)Run(registry.Find(id));}
        public void OnCommandHelp(int id,int frame,int help){var c=registry==null?null:registry.Find(id);if(c!=null)MessageBox.Show(c.Help,c.Title);}
        public void OnCommandUpdateUI(int id,ref int flags,out string text,ref int bitmap){var c=registry==null?null:registry.Find(id);text=c==null?"":c.Title;flags=0;try{if(c!=null&&c.CanExecute())flags=1;}catch{}}
        public void OnDisconnection(F.SeDisconnectMode mode){Guard.Remove();try{Choices.Flush();}catch{}try{if(context!=null)context.Dispose();}finally{if(registry!=null)registry.Dispose();if(diagnostics!=null)diagnostics.Dispose();if(events!=null)events.Dispose();context=null;registry=null;diagnostics=null;events=null;addin=null;}}
    }
    // 窗口事件（按钮、定时器、列表选择……）里漏网的异常：没人接的话 WinForms 弹自己的「未处理的异常」框，
    // 上面有「退出」—— 点了会把插件所有窗口一起关掉（处理中的打孔、原位编辑停在半截）。这里统一接住：记日志 + 提示一句。
    static class Guard {
        static bool on;
        public static void Install(){ if(on)return; try{Application.ThreadException+=OnThread;AppDomain.CurrentDomain.UnhandledException+=OnDomain;on=true;}catch{} }
        public static void Remove(){ if(!on)return; try{Application.ThreadException-=OnThread;AppDomain.CurrentDomain.UnhandledException-=OnDomain;}catch{} on=false; }
        // 同一个错误反复出（画界面、定时器里出的错每次重画都会再来一次）：原来每次都弹一个框，点掉马上又弹，天工整个被框堵死。
        // 同样的错 30 秒内只弹一次、正在弹着的时候不再叠第二个，其余只记日志
        static string lastShown="";static DateTime lastAt=DateTime.MinValue;static bool showing;
        static void OnThread(object sender,System.Threading.ThreadExceptionEventArgs e){
            try{Log.Write("Unhandled",e.Exception);}catch{}
            string key=e.Exception==null?"":e.Exception.GetType().FullName+"|"+e.Exception.Message;
            if(showing||(key==lastShown&&(DateTime.UtcNow-lastAt).TotalSeconds<30))return;
            lastShown=key;lastAt=DateTime.UtcNow;showing=true;
            try{MessageBox.Show("天工工具箱出了一个意外错误（已记进 panel.log），可以继续使用：\r\n"+(e.Exception==null?"":e.Exception.Message),"天工工具箱",MessageBoxButtons.OK,MessageBoxIcon.Warning);}catch{}finally{showing=false;}
        }
        static void OnDomain(object sender,UnhandledExceptionEventArgs e){ try{Log.Write("UnhandledDomain",Convert.ToString(e.ExceptionObject));}catch{} }
    }
    [ComVisible(true),Guid("68F0F28A-52D6-4B57-BF52-D56CE6807204"),ClassInterface(ClassInterfaceType.AutoDual)]
    public sealed class Diagnostics : IDisposable {
        internal F.Application Host;internal Action Open,OpenAuto,OpenLineup;readonly Control dispatcher;
        internal Func<int,int> QueryCommand,GetNativeId;
        public int LastCommand {get;internal set;}
        public int CommandFlags(int localId){return QueryCommand(localId);}
        public int NativeCommandId(int localId){return GetNativeId(localId);}
        public int LineupWindowCount {get{int count=0;foreach(Form form in Application.OpenForms)if((form is LineupForm||form is LineupTableForm)&&form.Visible)count++;return count;}}
        public string Result {get;private set;}
        public string MenuStatus {get;internal set;}
        public Diagnostics(F.Application host,Action open,Action openAuto,Action openLineup){Host=host;Open=open;OpenAuto=openAuto;OpenLineup=openLineup;dispatcher=new Control();var handle=dispatcher.Handle;}
        public void Dispose(){dispatcher.Dispose();Host=null;Open=null;OpenAuto=null;OpenLineup=null;}
        public void OpenLineupPanel(){dispatcher.BeginInvoke(OpenLineup);}
        public string LoadedLibrary {get{return typeof(Diagnostics).Assembly.Location;}}
#if TG_DEV_BUILD
        public void StartSmartTests(string output){Result="";dispatcher.BeginInvoke((Action)(()=>{Result=RunTestsMode(output,"--smart-cad");}));}
        public void StartEntryTests(string output){Result="";dispatcher.BeginInvoke((Action)(()=>{Result=RunTestsMode(output,"--entry-cad");}));}
        public void StartEntryReopenTests(string output){Result="";dispatcher.BeginInvoke((Action)(()=>{Result=RunTestsMode(output,"--entry-reopen");}));}
        public void StartTableTests(string output){Result="";dispatcher.BeginInvoke((Action)(()=>{Result=RunTestsMode(output,"--table-cad");}));}
        public void StartLineupTests(string output){Result="";dispatcher.BeginInvoke((Action)(()=>{Result=RunTestsMode(output,"--lineup");}));}
        public void StartLineupWorkflowTests(string output){Result="";dispatcher.BeginInvoke((Action)(()=>{Result=RunTestsMode(output,"--lineup-workflow");}));}
        public void StartLineupReopenTests(string fixture){Result="";dispatcher.BeginInvoke((Action)(()=>{Result=RunTestsMode(fixture,"--lineup-reopen");}));}
        public void StartSpeedTests(string output){Result="";dispatcher.BeginInvoke((Action)(()=>{Result=RunTestsMode(output,"--autohole-speed");}));}   // 0.7.10 打孔计时（进程内）
        // 0.8.0 属性卡填写的真机探针（在 CAD 进程里跑：加密文件、装配里加载着的零件只有这里才测得到）
        public string PropCardCollect(){var cad=new PropCardCad(Host);string source;var list=cad.Collect(out source);return source+"\n"+string.Join("\n",list.ToArray());}
        public string PropCardRead(string path){var r=new PropCardCad(Host).Read(path);var sb=new System.Text.StringBuilder("problem="+r.Problem+"\nmaterial="+r.Material+"\n");foreach(var p in r.Original)sb.Append(p.Key+"="+p.Value+"\n");return sb.ToString();}
        public string PropCardWriteTest(string path,string field,string value,bool fillMissing){
            var cad=new PropCardCad(Host);string source;cad.Collect(out source);
            var r=cad.Read(path);if(r.Problem.Length>0)return "READ FAIL "+r.Problem;
            r.Set(field,value);var writes=r.Writes(new System.Collections.Generic.List<string>(PropCardFields.Default),fillMissing);
            var sw=System.Diagnostics.Stopwatch.StartNew();string result=cad.Write(r,writes);sw.Stop();
            var back=cad.Read(path);
            return "result=["+result+"] writes="+writes.Count+" ms="+sw.ElapsedMilliseconds+" back["+field+"]="+(back.Has(field)?back.Original[field]:"<missing>")+" missingAfter="+Missing(back);
        }
        // 直接用属性组件对一个文件做一步：add=加一个属性 / set=改第 0 个属性的值；save 决定存不存
        public string PropCardRaw(string path,string op,string name,string value,bool save){
            var sb=new System.Text.StringBuilder();dynamic sets=null;
            Func<Exception,string> hr=e=>{var c=e as System.Runtime.InteropServices.COMException;var i=e.InnerException as System.Runtime.InteropServices.COMException;return e.GetType().Name+" 0x"+((c??i)!=null?((c??i).ErrorCode).ToString("X8"):"?")+" "+e.Message;};
            try{sets=Activator.CreateInstance(Type.GetTypeFromProgID("SolidEdge.FileProperties"));sets.Open(path,false);sb.Append("open ok;");
                dynamic c=sets.Item("Custom");sb.Append("count="+c.Count+";");
                try{if(op=="add")c.Add(name,value);else{dynamic p=c.Item(0);sb.Append("p0="+p.Name+";");p.Value=value;}sb.Append(op+" ok;");}catch(Exception e){sb.Append(op+" FAIL "+hr(e)+";");}
                if(save){try{sets.Save();sb.Append("save ok;");}catch(Exception e){sb.Append("save FAIL "+hr(e)+";");}}
            }catch(Exception e){sb.Append("EXC "+hr(e));}
            finally{if(sets!=null){try{sets.Close();}catch{}try{System.Runtime.InteropServices.Marshal.FinalReleaseComObject((object)sets);}catch{}}}
            return sb.ToString();
        }
        // 0.8.1 的旧顺序复现：先取实例文档（加载）→ 属性组件写盘 → 再改内存那份
        public void StartPropCardOldOrder(string path){Result="";dispatcher.BeginInvoke((Action)(()=>{try{Result=PropCardOldOrder(path);}catch(Exception e){Result="EXC "+e;}}));}
        string PropCardOldOrder(string path){
            object doc=FindOccurrenceDoc((SolidEdgeAssembly.AssemblyDocument)Host.ActiveDocument,path);
            if(doc==null)return "no occurrence";
            string disk=PropCardRaw(path,"set","","旧顺序",true);
            var sets=(F.PropertySets)doc.GetType().InvokeMember("Properties",System.Reflection.BindingFlags.GetProperty,null,doc,null);
            object v="旧顺序";
            try{sets.Item("Custom").Item(1).set_Value(ref v);return disk+" mem ok";}catch(Exception e){return disk+" mem FAIL "+e.Message;}
        }
        static object FindOccurrenceDoc(SolidEdgeAssembly.AssemblyDocument asm,string path){
            foreach(SolidEdgeAssembly.Occurrence o in asm.Occurrences){
                if(string.Equals(o.OccurrenceFileName,path,StringComparison.OrdinalIgnoreCase))return o.OccurrenceDocument;
                if(o.Subassembly){var hit=FindOccurrenceDoc((SolidEdgeAssembly.AssemblyDocument)o.OccurrenceDocument,path);if(hit!=null)return hit;}
            }
            return null;
        }
        static string Missing(PropCardRow r){var l=new System.Collections.Generic.List<string>();foreach(var f in PropCardFields.Default)if(!r.Has(f))l.Add(f);return string.Join(",",l.ToArray());}
        public string PropCardFormShot(string png){
            var form=new PropCardForm(Host);
            try{form.Show();form.LoadActive();form.TestEditSome();Application.DoEvents();
                using(var bmp=new System.Drawing.Bitmap(form.Width,form.Height)){form.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,form.Width,form.Height));bmp.Save(png);}
                return "ok";}
            finally{form.TestForceClose();}
        }
        // 异步版：像点功能区按钮一样在 CAD 自己的消息循环里跑（同步版是在外部 COM 调用里跑，
        // CAD 正忙着处理这次调用，嵌套调用文档会被消息筛选器拒绝 RPC_E_SERVERCALL_RETRYLATER）。跑完读 Result。
        public void StartPropCardFormTest(string field,string value,int rowCount){Result="";dispatcher.BeginInvoke((Action)(()=>{try{Result=PropCardFormTest(field,value,rowCount);}catch(Exception e){Result="EXC "+e;}}));}
        // 0.10.0 批量改名：窗口真实路径（载入当前文档 → 查找替换 / 模板 → 改名），在 CAD 自己的消息循环里跑，跑完读 Result
        public void StartRenameFormTest(string find,string replace,string template,string onlyUnder,bool answer){Result="";dispatcher.BeginInvoke((Action)(()=>{
            try{var form=new BatchRenameForm(Host);try{form.Show();Result=form.TestRun(find,replace,template,onlyUnder,answer);}finally{form.TestClose();}}catch(Exception e){Result="EXC "+e;}}));}
        // 0.11.3 零件预览：打开批量改名 / 属性卡窗口（载入当前文档），隔着取 count 行逐个点，截图 + 记加载耗时、预览占没占着文件、切走窗口后放没放开
        public void StartPreviewFormTest(string kind,string outDir,int count){Result="";dispatcher.BeginInvoke((Action)(()=>{try{Result=PreviewFormTest(kind,outDir,count);}catch(Exception e){Result="EXC "+e;}}));}
        string PreviewFormTest(string kind,string outDir,int count){
            var sb=new System.Text.StringBuilder();System.Windows.Forms.Form form;PartPreview pv;System.Windows.Forms.DataGridView grid;
            if(kind=="rename"){var f=new BatchRenameForm(Host);form=f;f.Show();f.TestLoad();pv=f.TestPreview;grid=f.TestGrid;}
            else{var f=new PropCardForm(Host);form=f;f.Show();f.LoadActive();pv=f.TestPreview;grid=f.TestGrid;}
            try{
                sb.Append("rows="+grid.Rows.Count+"\n");
                int step=Math.Max(1,grid.Rows.Count/Math.Max(1,count));
                for(int i=0,n=0;i<grid.Rows.Count&&n<count;i+=step,n++){
                    grid.CurrentCell=grid.Rows[i].Cells[1];
                    var sw=System.Diagnostics.Stopwatch.StartNew();pv.TestShowNow();long ms=sw.ElapsedMilliseconds-400;
                    string file=pv.LoadedFile;pv.TestShot(System.IO.Path.Combine(outDir,kind+"-"+n+".png"));
                    bool held=file.Length>0&&Locked(file);string state=pv.TestState();pv.TestDeactivate();bool after=file.Length>0&&Locked(file);
                    if(n<2){System.Windows.Forms.Application.DoEvents();pv.TestShot(System.IO.Path.Combine(outDir,kind+"-"+n+"-released.png"));}
                    sb.Append(kind+"-"+n+" row="+i+" ms="+ms+" heldWhileShown="+held+" heldAfterDeactivate="+after+" "+state+"\n");
                }
            }finally{if(form is PropCardForm)((PropCardForm)form).TestForceClose();else((BatchRenameForm)form).TestClose();}
            return sb.ToString();
        }
        // 窗口开着、预览停在第 row 行，不关（截图要从别的进程截：进程内 PrintWindow 截不到三维窗口）；收尾用 StartCloseForms
        public void StartPreviewHold(string kind,int row){Result="";dispatcher.BeginInvoke((Action)(()=>{try{
            System.Windows.Forms.Form form;PartPreview pv;System.Windows.Forms.DataGridView grid;
            if(kind=="rename"){var f=new BatchRenameForm(Host);form=f;f.Show();f.TestLoad();pv=f.TestPreview;grid=f.TestGrid;}
            else{var f=new PropCardForm(Host);form=f;f.Show();f.LoadActive();pv=f.TestPreview;grid=f.TestGrid;}
            grid.CurrentCell=grid.Rows[Math.Min(row,grid.Rows.Count-1)].Cells[1];pv.TestShowNow();
            Result="hwnd="+form.Handle.ToInt64()+" "+pv.TestState();}catch(Exception e){Result="EXC "+e;}}));}
        // 任意文件放进一个只有预览的窗口里显示（总装配预览是空的：比加密 / 明文、开没开着、等多久）；path 为空 = 关掉
        static System.Windows.Forms.Form previewProbeForm;static PartPreview previewProbe;
        public void StartPreviewFile(string path){Result="";dispatcher.BeginInvoke((Action)(()=>{try{
            if(string.IsNullOrEmpty(path)){if(previewProbeForm!=null)previewProbeForm.Close();previewProbeForm=null;Result="closed";return;}
            if(previewProbeForm==null||previewProbeForm.IsDisposed){previewProbeForm=new System.Windows.Forms.Form{Width=560,Height=560,Text="预览探针",TopMost=true,StartPosition=System.Windows.Forms.FormStartPosition.CenterScreen};previewProbe=new PartPreview{Dock=System.Windows.Forms.DockStyle.Fill,App=Host};previewProbeForm.Controls.Add(previewProbe);previewProbeForm.Show();}
            if(path=="!pump"){var w=System.Diagnostics.Stopwatch.StartNew();while(w.ElapsedMilliseconds<2500){System.Windows.Forms.Application.DoEvents();System.Threading.Thread.Sleep(10);}Result="hwnd="+previewProbeForm.Handle.ToInt64()+" "+previewProbe.TestMeshState()+" | "+previewProbe.TestState();return;}
            if(path.StartsWith("!save:")){var kv=path.Substring(6).Split(';');previewProbe.TestMeshSave(kv[0],kv.Length>1?double.Parse(kv[1],System.Globalization.CultureInfo.InvariantCulture):0);Result="hwnd="+previewProbeForm.Handle.ToInt64()+" saved "+previewProbe.TestMeshState();return;}
            if(path.StartsWith("!")){previewProbe.TestCommand(path.Substring(1));Result="hwnd="+previewProbeForm.Handle.ToInt64()+" cmd "+path;return;}
            var sw=System.Diagnostics.Stopwatch.StartNew();previewProbe.ShowFile(path);previewProbe.TestShowNow();
            Result="hwnd="+previewProbeForm.Handle.ToInt64()+" ms="+(sw.ElapsedMilliseconds-400)+" "+previewProbe.TestState();}catch(Exception e){Result="EXC "+e;}}));}
        static bool Locked(string f){try{using(new System.IO.FileStream(f,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.None)){}return false;}catch(System.IO.IOException){return true;}}
        // 初筛核对：文件夹里每个文件，按字节找出来的名字 vs 设计管理器列出来的链接 —— 漏一个就是 bug
        public void StartRenameFilterAudit(string folder){Result="";dispatcher.BeginInvoke((Action)(()=>{try{Result=RenameFilterAudit(folder);}catch(Exception e){Result="EXC "+e;}}));}
        string RenameFilterAudit(string folder){
            var sb=new System.Text.StringBuilder();int files=0,links=0,missed=0,encrypted=0;long readMs=0;
            var dm=(DesignManager.Application)Activator.CreateInstance(Type.GetTypeFromProgID("DesignManager.Application"));dm.DisplayAlerts=0;
            try{
                foreach(var ext in new[]{"*.dft","*.asm","*.par","*.psm"})foreach(var f in System.IO.Directory.GetFiles(folder,ext)){
                    files++;
                    var d=(DesignManager.Document)dm.Open(f);var ls=(DesignManager.LinkedDocuments)d.get_LinkedDocuments(Type.Missing);
                    var head=new byte[16];using(var fs=System.IO.File.OpenRead(f))fs.Read(head,0,16);if(RenameRefScan.Encrypted(head))encrypted++;
                    for(int i=1;i<=ls.Count;i++){var l=(DesignManager.Document)ls.get_Item(i);string n=System.IO.Path.GetFileName(l.FullName);links++;
                        var sw=System.Diagnostics.Stopwatch.StartNew();bool hit=new RenameRefScan(new[]{n}).MayReference(f);readMs+=sw.ElapsedMilliseconds;
                        if(!hit){missed++;if(missed<=20)sb.Append("MISS "+System.IO.Path.GetFileName(f)+" -> "+n+"\n");}}
                }
            }finally{try{dm.Quit();}catch{}}
            return "files="+files+" links="+links+" missed="+missed+" encryptedInProc="+encrypted+" readMs="+readMs+"\n"+sb;
        }
        // 0.10.3 窗口管理真机：插件现在开着哪些窗口（类型|标题|可见|配孔检查的状态栏），功能区命令用 StartCommand 点
        public string OpenFormsReport(){var sb=new System.Text.StringBuilder();foreach(System.Windows.Forms.Form f in System.Windows.Forms.Application.OpenForms){var c=f as AutoHoleCheckForm;sb.Append(f.GetType().Name+"|"+f.Text+"|"+f.Visible+(c!=null?"|"+c.StatusForTest.Replace("\n"," "):"")+"\n");}return sb.ToString();}
        public void StartCheckRun(){Result="";dispatcher.BeginInvoke((Action)(()=>{try{foreach(System.Windows.Forms.Form f in System.Windows.Forms.Application.OpenForms){var c=f as AutoHoleCheckForm;if(c!=null){c.RunCheckForTest();Result="ran: "+c.SummaryText;return;}}Result="no check form";}catch(Exception e){Result="EXC "+e;}}));}
        // 第 4 轮：配孔检查进程内计时（和窗口同一条路径），按阶段、按零件拆开，看大装配的时间花在哪
        public void StartCheckTiming(string path){Result="";dispatcher.BeginInvoke((Action)(()=>{try{Result=CheckTiming(path);}catch(Exception e){Result="EXC "+e;}}));}
        string CheckTiming(string path){
            var sb=new System.Text.StringBuilder();var sw=System.Diagnostics.Stopwatch.StartNew();
            var asm=(SolidEdgeAssembly.AssemblyDocument)Host.Documents.Open(path);
            sb.Append("open "+sw.Elapsed.TotalSeconds.ToString("0.0")+"s\n");sw.Restart();
            var marks=new System.Collections.Generic.List<long>();
            System.Collections.Generic.List<string> warnings;System.Collections.Generic.List<HoleRecord> shafts;System.Collections.Generic.List<AssemblyPart> parts;
            var holes=AutoHoleWriter.CollectAssemblyHoles(asm,out warnings,out shafts,out parts,(i,n)=>marks.Add(sw.ElapsedMilliseconds));
            long collect=sw.ElapsedMilliseconds;marks.Add(collect);
            sb.Append("list "+((marks.Count>1?marks[0]:0)/1000.0).ToString("0.0")+"s collect "+(collect/1000.0).ToString("0.0")+"s parts="+parts.Count+" holes="+holes.Count+" shafts="+shafts.Count+" warn="+warnings.Count+"\n");
            var slow=new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<long,int>>();
            for(int i=0;i+1<marks.Count&&i<parts.Count;i++)slow.Add(new System.Collections.Generic.KeyValuePair<long,int>(marks[i+1]-marks[i],i));
            slow.Sort((a,b)=>b.Key.CompareTo(a.Key));
            var files=new System.Collections.Generic.Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            foreach(var ap in parts){string f="";try{f=ap.Nested?ap.Sub.SubOccurrenceFileName:ap.Top.OccurrenceFileName;}catch{}int c;files.TryGetValue(f,out c);files[f]=c+1;}
            sb.Append("distinct files="+files.Count+"\n");
            foreach(var w in warnings.GetRange(0,Math.Min(8,warnings.Count)))sb.Append("  WARN "+w+"\n");
            foreach(var kv in slow.GetRange(0,Math.Min(15,slow.Count))){var ap=parts[kv.Value];int edges=0;foreach(var b in ap.Bodies){try{edges+=((SolidEdgeGeometry.Edges)b.get_Edges(SolidEdgeGeometry.FeatureTopologyQueryTypeConstants.igQueryAll)).Count;}catch{}}
                sb.Append("  "+kv.Key+"ms edges="+edges+" bodies="+ap.Bodies.Count+" "+ap.Name+"\n");}
            sw.Restart();var bodies=AutoHoleWriter.OccurrenceBodies.Build(parts);sb.Append("bodies "+sw.Elapsed.TotalSeconds.ToString("0.0")+"s\n");
            var names=new System.Collections.Generic.List<string>();foreach(var ap in parts)if(!ap.Ignored&&!names.Contains(ap.Name))names.Add(ap.Name);
            string prog=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"tg-check-timing.txt");long lastW=0;
            sw.Restart();int groups=0;var issues=HoleCheck.Run(holes,null,true,names,bodies,shafts,(i,n)=>{groups=n;if(sw.ElapsedMilliseconds-lastW>20000){lastW=sw.ElapsedMilliseconds;
                long casts=0,ticks=0;foreach(var t in bodies.All){casts+=t.Casts;ticks+=t.CastTicks;}
                var top=new System.Collections.Generic.List<PartRayTarget>(bodies.All);top.Sort((x,y)=>y.CastTicks.CompareTo(x.CastTicks));var tops=new System.Text.StringBuilder();
                foreach(var t in top.GetRange(0,Math.Min(6,top.Count)))tops.Append("    "+(t.CastTicks*1000/System.Diagnostics.Stopwatch.Frequency)+"ms casts="+t.Casts+" world="+(t.World.HasValue?((t.World.Value.Hi-t.World.Value.Lo)*1000).ToString():"null")+" "+t.Name+"\r\n");
                try{System.IO.File.AppendAllText(prog,DateTime.Now.ToString("HH:mm:ss")+" group "+i+"/"+n+" casts="+casts+" castS="+(ticks/(double)System.Diagnostics.Stopwatch.Frequency).ToString("0")+"\r\n"+tops);}catch{}}});
            sb.Append("run "+sw.Elapsed.TotalSeconds.ToString("0.0")+"s groups="+groups+" issues="+issues.Count+"\n");
            var tl=new System.Collections.Generic.List<PartRayTarget>(bodies.All);int noWorld=0;long allCasts=0;foreach(var t in tl){if(!t.World.HasValue)noWorld++;allCasts+=t.Casts;}
            tl.Sort((x,y)=>y.CastTicks.CompareTo(x.CastTicks));
            sb.Append("targets="+tl.Count+" noWorld="+noWorld+" casts="+allCasts+"\n");
            foreach(var t in tl.GetRange(0,Math.Min(20,tl.Count)))sb.Append("  "+(t.CastTicks*1000/System.Diagnostics.Stopwatch.Frequency)+"ms casts="+t.Casts+" world="+(t.World.HasValue?((t.World.Value.Hi-t.World.Value.Lo)*1000).ToString():"null")+" "+t.Name+"\n");
            foreach(var g in System.Linq.Enumerable.GroupBy(issues,x=>x.KindName))sb.Append("  "+g.Key+" "+System.Linq.Enumerable.Count(g)+"\n");
            try{asm.Close(false);}catch{}
            return sb.ToString();
        }
        // 0.12.0 快速出清单：窗口真实路径（扫描模型文件夹 → 导出 6 种格式 + 加工件清单 + 编码申请表 + 可选缩略图）
        public void StartQuickBomTest(string modelFolder,string outputFolder,bool includeCodeReq,bool includeThumbs){Result="";dispatcher.BeginInvoke((Action)(()=>{
            try{var form=new QuickBomForm(Host);try{form.Show();Result=form.TestRunFolderExport(modelFolder,outputFolder,includeCodeReq,includeThumbs);}finally{try{form.Close();}catch{}}}catch(Exception e){Result="EXC "+e;}}));}
        public void StartCloseForms(){Result="";dispatcher.BeginInvoke((Action)(()=>{int n=0;foreach(var f in System.Linq.Enumerable.ToList(System.Linq.Enumerable.Cast<System.Windows.Forms.Form>(System.Windows.Forms.Application.OpenForms))){try{f.Close();n++;}catch{}}Result="closed "+n;}));}
        public string PropCardFormTest(string field,string value,int rowCount){
            string text="";var form=new PropCardForm(Host);
            try{form.Show();form.LoadActive();text=form.TestFillAndWrite(field,value,rowCount);}finally{form.TestForceClose();}
            return text;
        }
#endif
        public void OpenPanel(){dispatcher.BeginInvoke(Open);}
        public void OpenActivation(){dispatcher.BeginInvoke((Action)(()=>TianGongCadSuite.Licensing.LicenseActivation.OpenStatus()));}
        public string LicenseState(){return TianGongCadSuite.Licensing.LicenseLibrary.Current().Describe();}
        public string MachineCode(){return TianGongCadSuite.Licensing.LicenseLibrary.MachineCode();}
        public int GateFlags(){return TianGongCadSuite.Licensing.LicenseLibrary.Gate()?1:0;}
        public void OpenAutoPanel(){dispatcher.BeginInvoke(OpenAuto);}
#if TG_DEV_BUILD
        public void StartTests(string output){Result="";dispatcher.BeginInvoke((Action)(()=>{Result=RunTests(output);}));}
        // DEV-only local integration-test entry point. Only loads the sibling test executable.
        public void StartAutoTests(string output){Result="";dispatcher.BeginInvoke((Action)(()=>{Result=RunTests(output,true);}));}
        public string RunTests(string output){return RunTests(output,false);}
        string RunTests(string output,bool autoOnly){return RunTestsMode(output,autoOnly?"--auto":"--cad");}
        string RunTestsMode(string output,string mode){
            var previous=Console.Out;var previousError=Console.Error;var writer=new System.IO.StringWriter();
            try{Console.SetOut(writer);Console.SetError(writer);var path=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(Diagnostics).Assembly.Location),"PanelTests.exe");var test=System.Reflection.Assembly.LoadFrom(path);test.GetType("Program").GetField("Host").SetValue(null,Host);object result=test.EntryPoint.Invoke(null,new object[]{new[]{mode,output}});writer.WriteLine("EXIT "+result);}
            catch(Exception e){writer.WriteLine(e);}finally{Console.SetOut(previous);Console.SetError(previousError);}return writer.ToString();
        }
#endif
    }
}
