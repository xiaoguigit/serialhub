#requires -Version 5.1
<#
    Generate a Simplified Chinese Inno Setup language file by translating the
    messages of Default.isl. Run once; the result goes to packaging\ChineseSimplified.isl.
#>
$ErrorActionPreference = 'Stop'
$src = 'C:\Program Files (x86)\Inno Setup 6\Default.isl'
$dst = Join-Path $PSScriptRoot 'ChineseSimplified.isl'
if (-not (Test-Path $src)) { throw "Default.isl not found: $src" }

$map = @{
    # --- titles / common ---
    'SetupAppTitle'                    = '安装程序'
    'SetupWindowTitle'                 = '安装 - %1'
    'UninstallAppTitle'                = '卸载'
    'UninstallAppFullTitle'            = '%1 卸载'
    'InformationTitle'                 = '提示'
    'ConfirmTitle'                     = '确认'
    'ErrorTitle'                       = '错误'
    'SetupLdrStartupMessage'           = '这将安装 %1。是否继续？'
    'WelcomeLabel1'                    = '欢迎使用 [name] 安装向导'
    'WelcomeLabel2'                    = '现在将在这台电脑上安装 [name/ver]。%n%n建议在继续前关闭其他所有应用程序。'
    'ConfirmDeleteSharedFileTitle'     = '删除共享文件？'
    'ConfirmDeleteSharedFile2'         = '其他程序也在使用这个文件，删除后可能导致这些程序无法运行。是否仍要删除？'
    'WindowsVersionNotSupported'       = '本程序不支持当前 Windows 版本。'
    'AdminPrivilegesRequired'          = '安装本程序需要管理员权限。'
    'SetupAlreadyRunning'              = '安装程序已经在运行。'
    'SetupAppRunningError'             = '安装程序检测到 %1 正在运行。%n%n请先关闭它，然后点击"确定"继续，或点击"取消"退出。'
    'UninstallAppRunningError'         = '卸载程序检测到 %1 正在运行。%n%n请先关闭它，然后点击"确定"继续，或点击"取消"退出。'

    # --- buttons ---
    'ButtonBack'                       = '上一步(&B)'
    'ButtonNext'                       = '下一步(&N) >'
    'ButtonInstall'                    = '安装(&I)'
    'ButtonOK'                         = '确定'
    'ButtonCancel'                     = '取消'
    'ButtonYes'                        = '是(&Y)'
    'ButtonNo'                         = '否(&N)'
    'ButtonFinish'                     = '完成(&F)'
    'ButtonBrowse'                     = '浏览(&B)...'
    'ButtonWizardBrowse'               = '浏览(&R)...'
    'ButtonNewFolder'                  = '新建文件夹(&M)'
    'ButtonYesToAll'                   = '全部是(&A)'
    'ButtonNoToAll'                    = '全部否(&L)'

    # --- wizard page subtitles ---
    'WizardSelectDir'                  = '选择目标位置'
    'WizardSelectTasks'                = '选择附加任务'
    'WizardSelectProgramGroup'         = '选择开始菜单文件夹'
    'WizardReady'                      = '准备安装'
    'WizardPreparing'                  = '正在准备安装'
    'WizardInstalling'                 = '正在安装'
    'WizardUninstalling'               = '正在卸载'

    # --- select dir ---
    'SelectDirDesc'                    = '你要把 [name] 安装到哪里？'
    'SelectDirLabel3'                  = '安装程序将把 [name] 安装到以下文件夹。'
    'SelectDirBrowseLabel'             = '点击"下一步"继续。如果你想选择其他文件夹，请点击"浏览"。'
    'DiskSpaceMBLabel'                 = '至少需要 %1 MB 的可用磁盘空间。'
    'DiskSpaceGBLabel'                 = '至少需要 %1 GB 的可用磁盘空间。'
    'CannotInstallToNetworkDrive'      = '不能安装到网络驱动器。'
    'CannotInstallToUNCPath'           = '不能安装到 UNC 路径。'

    # --- tasks / start menu ---
    'SelectTasksDesc'                  = '你要执行哪些附加任务？'
    'SelectTasksLabel2'                = '请选择安装程序在安装 [name] 时要执行的附加任务，然后点击"下一步"。'
    'SelectStartMenuFolderDesc'        = '安装程序应该把程序快捷方式放在哪里？'
    'SelectStartMenuFolderLabel3'      = '安装程序将在下面的开始菜单文件夹中创建程序快捷方式。'
    'SelectStartMenuFolderBrowseLabel' = '点击"下一步"继续。如果你想选择其他文件夹，请点击"浏览"。'
    'NoProgramGroupCheck2'             = '不创建开始菜单文件夹(&D)'

    # --- ready ---
    'ReadyLabel1'                      = '安装程序已准备好，即将开始安装 [name]。'
    'ReadyLabel2a'                     = '点击"安装"开始安装，或点击"上一步"检查或更改设置。'
    'ReadyLabel2b'                     = '点击"安装"开始安装。'
    'ReadyMemoDir'                     = '目标位置：'
    'ReadyMemoGroup'                   = '开始菜单文件夹：'
    'ReadyMemoTasks'                   = '附加任务：'

    # --- progress ---
    'PreparingDesc'                    = '安装程序正在准备安装 [name]，请稍候。'
    'InstallingLabel'                  = '正在安装 [name]，请稍候...'
    'StatusExtractFiles'               = '正在解压文件...'
    'StatusCreateDirs'                 = '正在创建文件夹...'
    'StatusCreateIcons'                = '正在创建快捷方式...'
    'StatusCreateIniEntries'           = '正在写入配置...'
    'StatusCreateRegistryEntries'      = '正在写入注册表...'
    'StatusSavingUninstall'            = '正在保存卸载信息...'
    'StatusRunProgram'                 = '正在完成安装...'
    'StatusRollback'                   = '正在回滚更改...'
    'StatusUninstalling'               = '正在卸载...'

    # --- finished ---
    'FinishedHeadingLabel'             = '正在完成 [name] 安装向导'
    'FinishedLabel'                    = '安装程序已完成 [name] 的安装。'
    'FinishedLabelNoIcons'             = '安装程序已完成 [name] 的安装。'
    'FinishedRestartLabel'             = '要完成 [name] 的安装，必须重启计算机。是否现在重启？'
    'FinishedRestartMessage'           = '要完成 [name] 的安装，必须重启计算机。%n%n是否现在重启？'
    'ClickFinish'                      = '点击"完成"退出安装程序。'
    'RunEntryExec'                     = '运行 %1'
    'RunEntryShellExec'                = '运行 %1'

    # --- uninstall ---
    'ConfirmUninstall'                 = '确定要完全删除 %1 及其所有组件吗？'
    'UninstalledAll'                   = '%1 已成功从你的计算机中删除。'
    'UninstalledMost'                  = '卸载完成。%n%n部分文件无法删除，你可以手动删除。'
    'UninstalledAndNeedsRestart'       = '要完成 %1 的卸载，必须重启计算机。%n%n是否现在重启？'
    'UninstallStatusLabel'             = '正在删除 %1，请稍候...'
    'ExitSetupTitle'                   = '退出安装'
    'ExitSetupMessage'                 = '安装尚未完成。如果现在退出，程序将不会被安装。%n%n确定要退出吗？'
    'ErrorOpeningReadme'               = '打开自述文件时出错。'
}

$lines = Get-Content -LiteralPath $src
$out = New-Object System.Collections.Generic.List[string]
$section = ''
foreach ($line in $lines) {
    if ($line -match '^\[(.+)\]$') { $section = $matches[1]; $out.Add($line); continue }

    if ($section -eq 'LangOptions') {
        if ($line -match '^LanguageName=')      { $out.Add('LanguageName=简体中文'); continue }
        if ($line -match '^LanguageID=')        { $out.Add('LanguageID=$0804'); continue }
        if ($line -match '^LanguageCodePage=')  { $out.Add('LanguageCodePage=936'); continue }
        if ($line -match '^;DialogFontName=')   { $out.Add('DialogFontName=Microsoft YaHei UI'); continue }
        if ($line -match '^;DialogFontSize=')   { $out.Add('DialogFontSize=9'); continue }
        if ($line -match '^;WelcomeFontName=')  { $out.Add('WelcomeFontName=Microsoft YaHei UI'); continue }
        if ($line -match '^;WelcomeFontSize=')  { $out.Add('WelcomeFontSize=12'); continue }
        $out.Add($line); continue
    }

    if ($section -eq 'Messages' -and $line -match '^([A-Za-z0-9_]+)=(.*)$') {
        $key = $matches[1]
        if ($map.ContainsKey($key)) { $out.Add("$key=" + $map[$key]); continue }
    }
    $out.Add($line)
}

[IO.File]::WriteAllLines($dst, $out, (New-Object Text.UTF8Encoding($true)))
Write-Host ("written: $dst  ({0} lines, {1} messages translated)" -f $out.Count, $map.Count) -ForegroundColor Green
