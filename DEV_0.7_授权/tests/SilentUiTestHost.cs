using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// 离线 WinForms UI 测试静默宿主：
//   1. [STAThread] 主线程进入 Main() 前 CLR 已初始化 OLE 隐藏窗口，直接 SetThreadDesktop 会报 ERROR_BUSY (170)；
//      因此改由新创建的 STA 线程在触碰任何 COM/WinForms API 前先执行 SetThreadDesktop 切入独立隐藏 Win32 桌面，
//      使窗体、下拉菜单、贴边模式与悬浮截图条全部运行在不可见桌面，绝不闪现、不进任务栏、不抢占用户焦点；
//      待测试线程完全退出（Join）后再在主线程 CloseDesktop，确保内核桌面对象零泄漏。
//   2. ShowSilent 同时设置 ShowInTaskbar=false / Opacity=0 / 屏外坐标，作为受限环境无法切换桌面时的兜底。
static class SilentUiTestHost {
    const uint DesktopGenericAll = 0x10000000;

    static volatile bool onHiddenDesktop;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateDesktopW(
        string lpszDesktop,
        IntPtr lpszDevice,
        IntPtr pDevmode,
        uint dwFlags,
        uint dwDesiredAccess,
        IntPtr lpsa);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetThreadDesktop(IntPtr hDesktop);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool CloseDesktop(IntPtr hDesktop);

    public static bool IsRunningOnHiddenDesktop { get { return onHiddenDesktop; } }

    public static bool IsOfflineUiMode(string[] args) {
        if (args == null || args.Length == 0) return true;
        string mode = args[0] ?? "";
        return mode == "--ux-only"
            || mode == "--ux-ui"
            || mode == "--autohole-ui"
            || mode == "--autohole-pure"
            || mode == "--drawing-pure"
            || mode == "--format-convert"
            || mode == "--license"
            || mode == "--commands"
            || mode == "--entry"
            || mode == "--hierarchy"
            || mode == "--smart"
            || mode == "--table"
            || mode == "--update"
            || mode == "--update-restart";
    }

    public static int RunOnHiddenDesktop(bool enable, Func<int> body) {
        if (!enable) return body();

        IntPtr desk = IntPtr.Zero;
        try {
            string name = "TgTestDesk_" + Process.GetCurrentProcess().Id + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            desk = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, DesktopGenericAll, IntPtr.Zero);
        } catch {
            desk = IntPtr.Zero;
        }
        if (desk == IntPtr.Zero) return body();

        int exitCode = 1;
        Exception caught = null;
        try {
            var worker = new Thread(delegate() {
                try {
                    if (SetThreadDesktop(desk)) {
                        onHiddenDesktop = true;
                    }
                    exitCode = body();
                } catch (Exception ex) {
                    caught = ex;
                    exitCode = 1;
                } finally {
                    onHiddenDesktop = false;
                }
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            worker.Join();
        } finally {
            try { CloseDesktop(desk); } catch { }
        }
        if (caught != null) throw caught;
        return exitCode;
    }

    public static void ShowSilent(Form form) {
        if (form == null) return;
        form.ShowInTaskbar = false;
        form.Opacity = 0;
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-20000, -20000);
        form.Show();
    }
}
