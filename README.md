# 天工 CAD 插件开发平台（天工工具箱）

唯一宿主目录：`DEV_0.7_授权`（版本单一来源：`DEV_0.7_授权/VERSION`，C# 5 / .NET Framework 4.x，无第三方依赖）。

## 验证与构建

```powershell
# 全量静态不变量检查 + 开发/正式双编译 + 全部单元测试 + 服务端测试
powershell -NoProfile -ExecutionPolicy Bypass -File DEV_0.7_授权\tools\check.ps1

# 单独构建 / 注册 / 打包
powershell -NoProfile -ExecutionPolicy Bypass -File DEV_0.7_授权\tools\build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File DEV_0.7_授权\tools\build.ps1 -DevBuild
powershell -NoProfile -ExecutionPolicy Bypass -File DEV_0.7_授权\tools\build-install.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File DEV_0.7_授权\tools\make-installer.ps1
```

## 不可自动化操作纪律

- 天工 CAD 为单实例进程：重新注册 DLL 后需完全重启 CAD，并以 `%LOCALAPPDATA%\TianGongCadSuite\panel.log` 的 `AddInConnect` 核实加载路径。
- 禁止删除 `HKCU\Software\NDS\TianGong\Version 225\AddIns\{GUID}`（会触发 `AutoConnect=0` 静默不加载）。
- 增删功能区按钮或改组名时同步递增 `DEV_0.7_授权/src/Host/AddIn.cs` 的 `GuiVersion`。
- 真机 CAD 写模型测试仅操作 `Copy-Item` 副本并在私有桌面（`tools/desk-lib.ps1`）运行。
