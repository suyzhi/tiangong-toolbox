# tools/make-installer.ps1 —— 打"给别人的安装包"：天工工具箱_DEV<版本>_安装包_<日期>/ + 同名 zip。
# 与 make-delivery.ps1（给自己留档、带源码）不同：这里**只放安装需要的东西**——payload + 安装/卸载脚本 + 说明。
#
# 安装包行为：
#   * 先把 payload 复制到 %LOCALAPPDATA%\TianGongCadSuite\app 再注册（包可以删/挪走，插件照常用）；
#   * 安装/卸载前检测正在运行的天工进程，弹窗问一句"是否强制结束并继续"，
#     答是就代为强制结束（天工 CAD 是单实例程序，旧进程不退会导致新版本加载不上）；
#   * 支持 安装.cmd -Force 走无人值守（不弹窗）。
param(
    [string]$Version,            # 不传就读 DEV_0.7_授权\VERSION（版本号只有这一个来源）
    [string]$OutputRoot,
    [switch]$SkipTests           # 不跑打包前的纯逻辑测试（不推荐）
)
$ErrorActionPreference='Stop'
$NL=[Environment]::NewLine
$sep=[IO.Path]::DirectorySeparatorChar
$root = Split-Path $PSScriptRoot -Parent          # DEV_0.7_授权
$repo = Split-Path $root -Parent                  # 仓库根
if(-not $Version){ $Version = (Get-Content -LiteralPath (Join-Path $root 'VERSION') -TotalCount 1).Trim() }

# 打包前先跑仓库静态不变量检查 + 纯逻辑测试（不需要 CAD）：测试不过就不出包，免得把回归带给用户。
if(-not $SkipTests){
    $py = Get-Command python -ErrorAction SilentlyContinue
    $lintScript = Join-Path $PSScriptRoot 'repo-lint.py'
    if($py -and (Test-Path -LiteralPath $lintScript)){
        Write-Output '0a/5 仓库静态不变量检查（repo-lint.py）…'
        & $py.Source $lintScript --check-docs
        if($LASTEXITCODE -ne 0){ throw 'repo-lint 检查未通过，不打包。' }
    }
    Write-Output '0b/5 纯逻辑与不变量测试…'
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if($dotnet){
        $pure = Join-Path $root ('tests' + [IO.Path]::DirectorySeparatorChar + 'pure')
        Push-Location $pure
        try { $testOut = & dotnet run 2>&1; $testExit = $LASTEXITCODE } finally { Pop-Location }
        if($testExit -ne 0 -or -not ($testOut -match 'ALL PURE SUITES PASSED')){
            $testOut | Select-Object -Last 30 | ForEach-Object { Write-Output ('  ' + $_) }
            throw '纯逻辑测试没通过，不打包。'
        }
        Write-Output '  tests\pure 纯逻辑测试全部通过'
    } else {
        $devCheckDir = Join-Path $env:TEMP ('tg-installer-check-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
        try {
            & (Join-Path $PSScriptRoot 'build.ps1') -DevBuild -Version $Version -OutputDirectory $devCheckDir | Out-Null
            if($LASTEXITCODE -and $LASTEXITCODE -ne 0){ throw '开发测试构建失败。' }
            $pt = Join-Path $devCheckDir 'PanelTests.exe'
            & $pt | Out-Null
            if($LASTEXITCODE -ne 0){ throw 'PanelTests.exe 核心/纯逻辑测试未通过，不打包。' }
            & $pt --ux-only | Out-Null
            if($LASTEXITCODE -ne 0){ throw 'PanelTests.exe --ux-only 未通过，不打包。' }
            & $pt --autohole-ui | Out-Null
            if($LASTEXITCODE -ne 0){ throw 'PanelTests.exe --autohole-ui 未通过，不打包。' }
            Write-Output '  PanelTests.exe（核心 + UX + AutoHole UI）全部通过'
        } finally {
            Remove-Item -LiteralPath $devCheckDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
if(-not $OutputRoot){ $OutputRoot = $repo } else { $OutputRoot = [IO.Path]::GetFullPath($OutputRoot) }
$stamp = Get-Date -Format 'yyyyMMdd'
$name  = '天工工具箱_DEV' + $Version + '_安装包_' + $stamp
$dst   = Join-Path $OutputRoot $name
if(Test-Path -LiteralPath $dst){ Remove-Item -LiteralPath $dst -Recurse -Force }

Write-Output '1/5 编译（正式构建，不含测试开关）…'
$bin = Join-Path $root ('build' + $sep + 'installer-' + $Version)
& (Join-Path $PSScriptRoot 'build.ps1') -Version $Version -OutputDirectory $bin | Out-Null
if($LASTEXITCODE -and $LASTEXITCODE -ne 0){ throw '编译失败（build.ps1 返回非零退出码）' }
$dll = Join-Path $bin 'TianGongCadSuite.dll'
if(!(Test-Path -LiteralPath $dll)){ throw '编译失败：没有生成 TianGongCadSuite.dll' }

Write-Output '2/5 组装 payload（只带插件运行时真正要用的文件）…'
$payload = Join-Path $dst 'payload'
New-Item -ItemType Directory -Force -Path $payload | Out-Null
# 清单含义：插件本体 / Solid Edge 互操作库 / 批量格式转换的独立进程 / Lineup 默认型号表 / 默认工程图模板
foreach($f in 'TianGongCadSuite.dll','Interop.TG.dll','TianGongConverter.exe','lineup-models-seed.xml','SuiteRenameWorker.exe','A4-SK图纸+.dft'){   # + 批量改名的改文件名进程 + 默认 A4 工程图模板
    $src = Join-Path $bin $f
    if(Test-Path -LiteralPath $src){ Copy-Item -LiteralPath $src -Destination $payload -Force }
    else { Write-Output ('  （缺少 ' + $f + '，跳过；若运行中报错请检查这一项）') }
}

Write-Output '3/5 写安装/卸载脚本…'
$tools = Join-Path $dst 'tools'
New-Item -ItemType Directory -Force -Path $tools | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'install.ps1') -Destination $tools -Force
# 编码护栏（实测踩过，别删）：安装.cmd 里是 powershell.exe —— Windows PowerShell 5.1，
# 它读 .ps1 只认【带 BOM 的 UTF-8】；没有 BOM 就按系统 ANSI(GBK) 解码，中文注释当场变乱码，
# 脚本直接语法错误、安装半途而废（现象：弹一堆 Missing expression / Unexpected token）。
# 很多编辑器与改写工具会悄悄把 BOM 吃掉，所以在这里强制补，别指望上游一直留着。
$installPath = Join-Path $tools 'install.ps1'
$b = [IO.File]::ReadAllBytes($installPath)
if(-not ($b.Length -ge 3 -and $b[0] -eq 0xEF -and $b[1] -eq 0xBB -and $b[2] -eq 0xBF)){
    [IO.File]::WriteAllBytes($installPath, [byte[]](0xEF,0xBB,0xBF) + $b)
    Write-Output '  （已给 payload 里的 install.ps1 补上 UTF-8 BOM）'
}

# .cmd 由 cmd.exe 执行：不能写 PowerShell 的 ';' 和 if(){ }（会被当成 -File 的实参）。
# 编码必须是**系统 ANSI(GBK)**：cmd.exe 按它解码 .cmd，写 UTF-8 会让中文变成乱码
# （注意 PowerShell 7 里 [Text.Encoding]::Default 是 UTF-8，不等于系统 ANSI，必须显式取代码页）。
# %* 用来透传 -Force（无人值守安装）。
$ansiEncoding = [Text.Encoding]::GetEncoding([int][System.Globalization.CultureInfo]::CurrentCulture.TextInfo.ANSICodePage)
function Write-Cmd([string]$file,[string]$body){
    $head = '@echo off' + $NL + 'setlocal' + $NL
    [IO.File]::WriteAllText((Join-Path $dst $file), $head + $body + $NL + 'echo.' + $NL + 'pause' + $NL, $ansiEncoding)
}
$installBody = (@(
    ('echo 正在安装 天工工具箱 DEV ' + $Version + ' …'),
    'echo （若检测到天工 CAD 正在运行，会弹窗询问是否强制结束它）',
    ('powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools' + $sep + 'install.ps1" -LibraryPath "%~dp0payload' + $sep + 'TianGongCadSuite.dll" -StageDirectory "%LOCALAPPDATA%' + $sep + 'TianGongCadSuite' + $sep + 'app" %*')
) -join $NL)
$uninstallBody = (@(
    ('echo 正在卸载 天工工具箱 DEV ' + $Version + ' …'),
    ('powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools' + $sep + 'install.ps1" -Uninstall %*')
) -join $NL)
Write-Cmd '安装.cmd'     $installBody
Write-Cmd '重新安装.cmd' $installBody
Write-Cmd '卸载.cmd'     $uninstallBody

Write-Output '4/5 写使用说明…'
$appDir  = '%LOCALAPPDATA%' + $sep + 'TianGongCadSuite' + $sep + 'app'
$logPath = '$env:LOCALAPPDATA' + $sep + 'TianGongCadSuite' + $sep + 'panel.log'
$cmdLogPath = '$env:TEMP' + $sep + 'cmdlog V225.txt'
$addInGuid = '{8C05165C-65A4-4EF2-A138-508589D82004}'
$readme = (@(
    '# 天工工具箱（天工 CAD 插件）安装说明',
    '',
    ('适用：天工 CAD 2025（Solid Edge 内核）。版本：DEV ' + $Version + '。'),
    '',
    '## 一、安装',
    '',
    '1. 把整个文件夹解压到磁盘上（不要直接在压缩包里双击运行）。',
    '2. 建议先保存图纸；天工 CAD 开着也没关系，安装程序会问你。',
    '3. 双击 **安装.cmd**。',
    '   - 如果检测到还有天工进程在运行，会弹窗：「是否强制结束这些进程并继续？」',
    '     选 **是**，安装程序会替你强制结束所有天工进程（不用自己逐个关，也不用重启电脑）。',
    '     注意：未保存的图纸修改会丢失，所以先保存再装。',
    ('   - 安装过程会把插件文件复制到 ' + $appDir + '，'),
    '     之后这个安装包可以删掉或挪走，不影响使用。',
    '4. 安装完成后**启动天工 CAD**，功能区「插件」选项卡里即可看到命令。',
    '',
    '无人值守（不弹窗，直接强制结束天工进程）：命令行执行 安装.cmd -Force',
    '',
    '## 二、功能区里有什么',
    '',
    '| 命令 | 用途 |',
    '| --- | --- |',
    '| 型材自动填充 | 选中围成框口的型材（或框架子装配）→ 自动识别闭合框口 → 一次生成并插入全部内嵌板；边框型材分属不同子装配也行 |',
    '| Lineup 模型标记 | 装配级清单录入（五类清单、自动编号、零件关联） |',
    '| 批量格式转换 | SolidWorks / STEP 转天工 asm / par（批量、可续做） |',
    '| 自动打孔 | 参考孔 + 目标面 → 按规格配对打孔 |',
    '| 批量排孔 | 在一个面上按行列 / 圆周 / 腰孔等方式批量排孔 |',
    '| 配孔检查 | 检查同轴孔是否配做、有没有漏打孔、孔是否偏心 |',
    '| 改孔型 | 点已打好的孔 → 整组换孔型 / 规格，可撤销 |',
    '| 属性卡填写 | 装配 / 工程图 / 零件涉及的所有文件列成一张表，像 Excel 一样批量填零件属性卡（0.8.0） |',
    '| 批量改名 | 一次改一批零件 / 装配 / 工程图的文件名，装配和工程图里的引用跟着改，不断开（0.10.0） |',
    '| 一键出图 | 按公司模板（SK先惠 A4 / A3）自动出零件图 / 装配图（0.11.0） |',
    '| 快速出清单 | 一键生成《加工件清单.xlsx》（可选同步生成《编码申请-加工件.xlsx》与三维缩略图）及每个零件的 6 种标准格式（0.12.0） |',
    '',
    '### 快速出清单（0.12.0）',
    '',
    '1. 打开装配 / 工程图 / 零件后点「快速出清单」，或直接点左侧「扫描模型文件夹…」选模型目录（如按钮盒支架文件夹）；',
    '2. 插件自动筛出加工件 / 焊接件、配对同名工程图（.dft），带出属性卡（名称、图号、材料、数量、表面处理、批次、优先等级），并按公司规则自动预判八大类类别；',
    '3. 可在表格里直接改、Ctrl+V 从 Excel 整块粘贴（如 ERP 编码 / 反查列），点任意一行可在右侧 3D 预览核对零件；',
    '4. 点「开始出清单」一键写出公司标准《加工件清单.xlsx》（保留 LOGO、八大类规则图、样式与公式，可选嵌入三维缩略图）、可选《编码申请-加工件.xlsx》，以及每个零件的 6 种格式（原三维 .par/.psm/.asm、.dft、.dwg、.jpg、.pdf、.step）；原三维与 .dft 经独立进程复制，保持公司透明加密状态不变。',
    '',
    '### 批量改名（0.10.0）',
    '',
    '1. 打开装配（或工程图、零件），点「批量改名」：装配里的零件、子装配列成一张表，同文件夹里同名的工程图（.dft）跟在后面（灰字，跟着改）；',
    '2. 在「新文件名」一列直接改（不含扩展名），或用上面的「查找 / 替换成」「前面加 / 后面加」「按模板」一次生成；',
    '   模板里 {原名} = 原文件名，{序号} = 01、02…，{图号} 这类 = 零件的自定义属性。选中两行以上只改选中的，否则改表里筛出来的全部；',
    '3. 新名字有问题（重名、非法字符、文件夹里已有）会标红，改好才能改名；',
    '4. 点「改名」：天工里开着的这些文件先自动关掉（有没保存的修改会先提醒你保存），改完名、改好装配和工程图里的引用，再自动打开；',
    '   同文件夹里别的装配、工程图用到这些文件的，也一起改好。任何一步失败都整体退回，文件和引用保持原样。',
    '5. 注意：别的文件夹里的装配也用到这些零件的话，那边不会自动改（会找不到文件）：先点「添加文件…」把那个装配也加进表里，它里面的引用就会一起改好。',
    '',
    '### 属性卡填写（0.8.0）',
    '',
    '1. 打开装配（或工程图、零件），点「属性卡填写」：一行一个文件，一列一个属性（零件名称、设计、项目名称、表面处理……）；',
    '2. 在表里拖选一片格子 → 上面「把选中的格子填成」里输入 → 点「填入」；也可以从 Excel 复制一块后 Ctrl+V，Delete 清空；',
    '3. 黄色 = 改过还没写入，灰色 = 文件里还没有这个属性；点「写入」只写改过的文件（标准件、外购件不会被碰）；',
    '4. 勾着「顺便补齐缺的属性」时，改过的文件把缺的列补成空值，工程图标题栏就不再显示「错误：没有参考」；',
    '5. 当前在 CAD 里打开着的那个文件（比如正开着的装配）只写进 CAD，写完记得 Ctrl+S；其他文件直接写进磁盘，加密文件也行。',
    '',
    ('要填哪些属性：点表格右上角「列…」，用顿号隔开（设置存在 %LOCALAPPDATA%' + $sep + 'TianGongCadSuite' + $sep + 'propcard-fields.tsv）。'),
    '',
    '### 型材自动填充：边框型材在别的子装配里（0.7.7）',
    '',
    '围栏常由几个子装配环起来，某一面的立柱属于隔壁的子装配。做法：',
    '',
    '1. 打开**顶层装配**（包含这几个子装配的那个），运行「型材自动填充」；',
    '2. 选型材，两种方式都行：',
    '   - 直接选上相关的几个**整个子装配**（例如 2 号子围栏 + 1 号 + 3 号）；',
    '   - 或先选本面的子装配点「读取当前选择」，再在装配树里展开隔壁子装配、点选那根立柱，点「**追加选择**」；',
    '3. 列表里标「跨 2 个子装配」的就是以前生成不了的框口；已经装了板（填充板、玻璃板）的框口标「已有板」、默认不勾；',
    '4. 勾上要的，点「生成」。板子插在顶层装配里，记得保存。',
    '',
    '子装配里不是直型材的零件（标准件、铰链等）会自动跳过，窗口里会写跳过了几个。',
    '',
    '> 早期版本的「四面生成内嵌板」「导出出图训练数据」两个命令已从功能区下线',
    '> （前者被「型材自动填充」取代，后者属于内部研究用）。',
    '',
    '## 三、激活',
    '',
    '插件需要激活码才能执行命令（第一次点命令会弹出「天工工具箱 授权激活」窗口）。',
    '把管理员发的激活码粘进去点「激活」，激活后与本机绑定；有效期由签发时的档位决定。',
    '',
    '## 四、卸载',
    '',
    '双击 **卸载.cmd**（同样会先问是否强制结束正在运行的天工进程）。',
    '卸载只删当前用户的注册项，已生成的模型文件不受影响。',
    '',
    '## 五、常见问题',
    '',
    '* **装了新版，功能区却还是旧插件**：天工 CAD 是单实例程序，注册表换了但旧进程还在。',
    '  再运行一次 安装.cmd（它会问你是否强制结束天工进程），然后重新启动 CAD。',
    '  自检命令（PowerShell，最后一行会自报本次实际加载的 DLL）：',
    ('  Select-String -Path "' + $logPath + '" -Pattern AddInConnect | Select-Object -Last 1'),
    '* **安装提示「注册完成」，但 CAD 里根本没有插件（选项卡、命令都不出现）**：',
    '  真实踩过：CAD 除了 COM 注册，还看当前用户下的一条「加载项记录」里的 AutoConnect——',
    ('  HKCU' + $sep + 'Software' + $sep + 'NDS' + $sep + 'TianGong' + $sep + 'Version 225' + $sep + 'AddIns' + $sep + $addInGuid + '。'),
    '  它是 0 时，CAD 照样把这个加载项列进自己的会话日志（GUID、路径、版本都对），却**不连接它**：',
    '  功能区里什么都不出现，而且没有任何报错——看起来就是「安装成功却没装上」。',
    '  **本安装程序会自动把它改回 1**（0.7.1 之前不会，所以之前会「提示成功却装不上」）：',
    '  再双击一次 安装.cmd，然后重启 CAD 即可。装完想知道 CAD 到底连没连上，跑这两条：',
    ('  Select-String -Path "' + $cmdLogPath + '" -Pattern "' + $addInGuid + '" -Context 0,4 -SimpleMatch'),
    '  输出里 Connect: TRUE 才算连上；Connect: FALSE 就是没加载。',
    ('  Select-String -Path "' + $logPath + '" -Pattern AddInConnect | Select-Object -Last 1'),
    '  插件自报本次实际加载的 DLL 与版本。',
    '* **功能区里没有「插件」选项卡 / 没有命令**：确认安装时选的是当前用户；重启 CAD 后仍没有，',
    '  用 CAD 的加载项管理器把「天工工具箱」勾上。',
    '* **个别进程没杀干净**：等几秒再运行一次安装程序即可（脚本会重试并报出没结束的 PID）。',
    '',
    '## 六、目录说明',
    '',
    '    安装.cmd / 重新安装.cmd / 卸载.cmd   安装入口',
    ('    payload' + $sep + '                            插件本体与随行文件（TianGongCadSuite.dll、Interop.TG.dll、TianGongConverter.exe …）'),
    ('    tools' + $sep + 'install.ps1                   实际执行安装/卸载的脚本（含强制关闭天工进程的逻辑）'),
    '    manifest-sha256.csv                 全部文件的 SHA256 清单（核对完整性用）'
) -join $NL) + $NL
[IO.File]::WriteAllText((Join-Path $dst '使用说明.md'), $readme, (New-Object Text.UTF8Encoding($true)))

Write-Output '5/5 清单 + 打包…'
$rows = New-Object System.Collections.Generic.List[string]
$rows.Add('相对路径,SHA256,字节')
foreach($f in Get-ChildItem -LiteralPath $dst -Recurse -File | Sort-Object FullName){
    $rel = $f.FullName.Substring($dst.Length + 1)
    $h = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
    $rows.Add($rel + ',' + $h + ',' + $f.Length)
}
[IO.File]::WriteAllLines((Join-Path $dst 'manifest-sha256.csv'), $rows, (New-Object Text.UTF8Encoding($true)))

$zip = Join-Path $OutputRoot ($name + '.zip')
if(Test-Path -LiteralPath $zip){ Remove-Item -LiteralPath $zip -Force }
# 不用 Compress-Archive：在 Windows PowerShell 5.1 里它把条目写成 payload\xxx（反斜杠，不合 zip 规范），
# 授权服务器认不出是安装包（0.10.0 发布时被拒），自动更新解压也可能出错。自己写条目，一律正斜杠。
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach($f in (Get-ChildItem -LiteralPath $dst -Recurse -File)){
        $entry = $f.FullName.Substring($dst.Length).TrimStart('\','/').Replace('\','/')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $f.FullName, $entry, [IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $archive.Dispose() }
Write-Output ('安装包目录：' + $dst)
Write-Output ('压缩包    ：' + $zip + '  (' + [math]::Round((Get-Item -LiteralPath $zip).Length/1MB,2) + ' MB)')
Write-Output ('文件数    ：' + (Get-ChildItem -LiteralPath $dst -Recurse -File).Count)
Write-Output ('插件版本  ：' + $Version + '  (assembly ' + $Version + ')')
