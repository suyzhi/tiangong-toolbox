using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TianGongCadSuite.Licensing {
    // 激活界面（DEV 0.7 新方案）：
    //   管理员只发激活码，不再收集机器码；用户把码粘进来点「激活」，这个码就在本机落盘绑定。
    //   窗口里仍然显示机器码，但只作售后核对用。
    internal sealed class ActivationForm : Form {
        readonly Label titleLabel;
        readonly Label hintLabel;
        readonly Label machineTitle;
        readonly TextBox machineBox;
        readonly TextBox codeBox;
        readonly Label statusLabel;
        readonly Label planLabel;
        readonly Button copyButton;
        readonly Button activateButton;
        readonly Button retryButton;
        readonly Button closeButton;
        readonly Button importButton;
        readonly Font codeFont;
        readonly Font machineFont;
        bool busy;

        internal ActivationForm(){
            Ui.Shell(this, "天工工具箱 授权激活", 660, 496, 620, 460);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            DoubleBuffered = true;

            titleLabel = new Label();
            titleLabel.Text = "本插件需要激活码才能使用";
            titleLabel.Font = Ui.Title;
            titleLabel.ForeColor = Ui.Text;
            titleLabel.AutoSize = false;
            titleLabel.AutoEllipsis = true;
            Controls.Add(titleLabel);

            hintLabel = new Label();
            hintLabel.Text = "把管理员发来的激活码整段粘贴到下面的框里，点「激活」。激活需要联网，激活后这个码就绑定本机。";
            hintLabel.AutoSize = false;
            hintLabel.ForeColor = Ui.Text2;
            Controls.Add(hintLabel);

            codeFont = new Font("Consolas", 10f);
            codeBox = new TextBox();
            codeBox.Multiline = true;
            codeBox.ScrollBars = ScrollBars.Vertical;
            codeBox.Font = codeFont;
            codeBox.BorderStyle = BorderStyle.FixedSingle;
            codeBox.WordWrap = true;
            codeBox.TextChanged += delegate { RefreshPlan(); };
            Controls.Add(codeBox);

            planLabel = new Label();
            planLabel.AutoSize = false;
            planLabel.AutoEllipsis = true;
            planLabel.ForeColor = Ui.Muted;
            Controls.Add(planLabel);

            machineTitle = new Label();
            machineTitle.Text = "本机机器码（只有售后核对时才需要，管理员发码时不用它）";
            machineTitle.AutoSize = false;
            machineTitle.AutoEllipsis = true;
            machineTitle.Font = Ui.F8; machineTitle.ForeColor = Ui.Text2;
            Controls.Add(machineTitle);

            copyButton = Ui.Secondary("复制机器码", 152, 34);
            machineFont = new Font("Consolas", 12f, FontStyle.Bold);
            machineBox = new TextBox();
            machineBox.ReadOnly = true;
            machineBox.Font = machineFont;
            machineBox.BackColor = Ui.Rail;
            machineBox.BorderStyle = BorderStyle.FixedSingle;
            machineBox.Text = LicenseLibrary.MachineCode();
            Controls.Add(machineBox);

            copyButton.Click += delegate {
                // 使用带重试的原生剪贴板封装，避免天工 CAD COM 进程内 WinForms Clipboard.SetText 偶发占用失败。
                if(ClipboardUtil.SetText(machineBox.Text)){
                    statusLabel.ForeColor = Ui.Ok;
                    statusLabel.Text = "机器码已复制（发给管理员时可作为售后凭证）。";
                } else {
                    statusLabel.ForeColor = Ui.Bad;
                    statusLabel.Text = "复制失败，请手工抄写。";
                }
            };
            Controls.Add(copyButton);

            importButton = Ui.Ghost("从文件导入…");
            importButton.Click += delegate { ImportFromFile(); };
            Controls.Add(importButton);

            activateButton = Ui.Primary("激活", 120, 44);
            activateButton.Click += delegate { DoActivate(); };
            Controls.Add(activateButton);

            closeButton = Ui.Secondary("关闭", 84, 38);
            closeButton.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(closeButton);

            // 已激活、但超过宽限期没联网（或服务器暂时连不上）时，不用重新输码，点这里再试一次。
            retryButton = Ui.Secondary("重新联网验证", 126, 38);
            retryButton.Click += delegate { DoRetry(); };
            Controls.Add(retryButton);

            statusLabel = new Label();
            statusLabel.AutoSize = false;
            statusLabel.AutoEllipsis = true;
            statusLabel.ForeColor = Ui.Text2;
            Controls.Add(statusLabel);

            CancelButton = closeButton;
            Resize += delegate { LayoutControls(); };
            // 底部操作栏的分隔线
            Paint += delegate(object sender, PaintEventArgs e) {
                int by = BarY();
                using (var p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, 0, by, ClientSize.Width, by);
            };

            LayoutControls();
            RefreshPlan();
            statusLabel.Text = "当前状态：" + LicenseLibrary.Current().Describe();
        }

        int BarY(){ return Math.Max(Ui.S(340), ClientSize.Height - Ui.S(72)); }

        void LayoutControls(){
            int pad = Ui.S(22);
            int cw = Math.Max(Ui.S(240), ClientSize.Width - pad * 2);
            int barH = Ui.S(72);
            int barY = BarY();

            titleLabel.SetBounds(pad, Ui.S(14), cw, Ui.S(36));
            hintLabel.SetBounds(pad, Ui.S(52), cw, Ui.S(40));

            int machineSectionH = Ui.S(20) + Ui.S(4) + Ui.S(32);
            int statusMinH = Ui.S(40);
            int fixedBottom = Ui.S(6) + Ui.S(22) + Ui.S(8) + machineSectionH + Ui.S(10) + statusMinH + Ui.S(8);
            int codeH = Math.Max(Ui.S(84), Math.Min(Ui.S(120), barY - Ui.S(96) - fixedBottom));

            codeBox.SetBounds(pad, Ui.S(96), cw, codeH);
            planLabel.SetBounds(pad, codeBox.Bottom + Ui.S(6), cw, Ui.S(22));
            machineTitle.SetBounds(pad, planLabel.Bottom + Ui.S(8), cw, Ui.S(20));

            int mboxW = Math.Max(Ui.S(180), cw - copyButton.Width - Ui.S(10));
            machineBox.SetBounds(pad, machineTitle.Bottom + Ui.S(4), mboxW, Ui.S(32));
            copyButton.Location = new Point(machineBox.Right + Ui.S(10), machineBox.Top - Ui.S(1));

            int statusTop = machineBox.Bottom + Ui.S(10);
            statusLabel.SetBounds(pad, statusTop, cw, Math.Max(Ui.S(38), barY - statusTop - Ui.S(8)));

            importButton.Location = new Point(Ui.S(16), barY + (barH - importButton.Height) / 2);
            activateButton.Location = new Point(ClientSize.Width - pad - activateButton.Width, barY + (barH - activateButton.Height) / 2);
            closeButton.Location = new Point(activateButton.Left - Ui.S(10) - closeButton.Width, barY + (barH - closeButton.Height) / 2);
            retryButton.Location = new Point(closeButton.Left - Ui.S(10) - retryButton.Width, barY + (barH - retryButton.Height) / 2);
            Invalidate();
        }

        protected override void Dispose(bool disposing){
            if(disposing){
                if(codeFont != null)codeFont.Dispose();
                if(machineFont != null)machineFont.Dispose();
            }
            base.Dispose(disposing);
        }

        void SetBusy(bool on, string tip){
            busy = on;
            activateButton.Enabled = !on;
            retryButton.Enabled = !on;
            importButton.Enabled = !on;
            codeBox.ReadOnly = on;
            Cursor = on ? Cursors.WaitCursor : Cursors.Default;
            if(!string.IsNullOrEmpty(tip)){
                statusLabel.ForeColor = Ui.Muted;
                statusLabel.Text = tip;
            }
        }

        // 粘贴过程中就先把档位、到期日和码ID显示出来，抄错时能立刻看出来。
        void RefreshPlan(){
            string text = codeBox.Text;
            LicenseCode code = LicenseCodec.Parse(text);
            if(code == null){
                planLabel.Text = string.IsNullOrEmpty(text.Trim()) ? "" : "格式待确认…";
                planLabel.ForeColor = Ui.Muted;
                return;
            }
            bool signed = LicenseCodec.VerifySignature(code);
            // 码ID 已经由 Summary 带出来了，这里只补"验签不过"的提醒，避免同一行出现两次码ID。
            planLabel.Text = code.Summary + (signed ? "" : "（签名校验不通过）");
            planLabel.ForeColor = signed ? Ui.Ok : Ui.Bad;
        }

        void ImportFromFile(){
            using(OpenFileDialog dialog = new OpenFileDialog()){
                dialog.Title = "选择激活码文件";
                dialog.Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*";
                if(dialog.ShowDialog(this) != DialogResult.OK)return;
                try{
                    if(new FileInfo(dialog.FileName).Length > 1024 * 1024){
                        statusLabel.ForeColor = Ui.Bad;
                        statusLabel.Text = "文件过大，请选择管理员发送的激活码文本文件。";
                        return;
                    }
                    codeBox.Text = File.ReadAllText(dialog.FileName, Encoding.UTF8);
                }
                catch(Exception e){ statusLabel.ForeColor = Ui.Bad; statusLabel.Text = "读取失败：" + e.Message; }
            }
        }

        // 联网复核与激活放到后台线程执行，弱网/代理超时时不再冻结天工 CAD 主窗口长达 16 秒。
        void DoRetry(){
            if(busy)return;
            SetBusy(true, "正在连接授权服务器验证…");
            Thread worker = new Thread(delegate(){
                LicenseReport report = null;
                string err = null;
                try{ report = LicenseOnline.RetryNow(); }
                catch(Exception ex){ err = ex.Message; }
                UiPost(delegate(){
                    SetBusy(false, null);
                    if(err != null){
                        statusLabel.ForeColor = Ui.Bad;
                        statusLabel.Text = "联网验证失败：" + err;
                        return;
                    }
                    statusLabel.ForeColor = report.Usable ? Ui.Ok : Ui.Bad;
                    statusLabel.Text = "当前状态：" + report.Describe();
                    if(report.Usable){
                        DialogResult = DialogResult.OK;
                        MessageBox.Show(this, "联网验证成功。\r\n" + report.Describe(), "天工工具箱", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        Close();
                    }
                });
            });
            worker.IsBackground = true;
            worker.Name = "TG-License-Retry";
            worker.Start();
        }

        void DoActivate(){
            if(busy)return;
            string codeInput = codeBox.Text;
            SetBusy(true, "正在联网激活，请稍候…");
            Thread worker = new Thread(delegate(){
                string message = null;
                string notice = null;
                LicenseReport report = null;
                try{ report = LicenseLibrary.Activate(codeInput, out message, out notice); }
                catch(Exception ex){ message = "激活失败：" + ex.Message; }
                UiPost(delegate(){
                    SetBusy(false, null);
                    if(message != null){
                        statusLabel.ForeColor = Ui.Bad;
                        statusLabel.Text = message;
                        return;
                    }
                    string head = string.IsNullOrEmpty(notice) ? "激活成功。" : notice;
                    statusLabel.ForeColor = Ui.Ok;
                    statusLabel.Text = head + "\r\n" + report.Describe();
                    DialogResult = DialogResult.OK;
                    MessageBox.Show(this, head + "\r\n" + report.Describe(), "天工工具箱", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    Close();
                });
            });
            worker.IsBackground = true;
            worker.Name = "TG-License-Activate";
            worker.Start();
        }

        void UiPost(Action action){
            if(IsDisposed || !IsHandleCreated)return;
            try{ BeginInvoke(action); }catch(InvalidOperationException){ }
        }
    }

    internal static class LicenseActivation {
        internal static bool Show(IWin32Window owner){
            using(ActivationForm form = new ActivationForm()){
                form.ShowDialog(owner);
                return LicenseLibrary.Current().Usable;
            }
        }

        internal static void OpenStatus(){
            using(ActivationForm form = new ActivationForm())form.ShowDialog();
        }
    }
}
