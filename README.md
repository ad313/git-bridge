# GitBridge · V4 离线文件同步（规划中）

当前以 [V4 总览](v4/README.md)、[需求与验收](v4/01-需求与验收.md) 和 [桌面客户端设计](v4/02-桌面客户端设计.md) 为准。两端按需传递增量文件，优先减少双向流量。网线直连和 SMB 路线已备份并暂停。以下为历史说明。

---

# GitBridge 桌面版预览

Preview 2 起使用 Windows x64 NativeAOT 发布。两端分别按本机角色选择实际有线网卡。点击“编辑配置”修改仓库，保存后“重新读取配置”。[网卡选择示例](docs/AdapterSelection.png) · [分支配置示例](docs/BranchHelp.png)

运行 [GitBridge.exe](GitBridge.exe)，或将 [GitBridge-win-x64.zip](GitBridge-win-x64.zip) 完整解压到两台电脑。两端需要同时使用新版，先核对样例配置和物理网卡。详见 [桌面版使用说明](docs/03-桌面版使用说明.md) 和 [开发与验证记录](docs/04-开发与验证记录.md)。

[原版归档](archive/original-20261214) 保留了改动前的两套脚本和文档。根目录脚本已做兼容修复。以下说明仅适用于脚本版。桌面版通过独立交换目录和 Git bundle 交接，不使用脚本版的 incoming 推送流程。

# GitBridge 使用说明

> update by deepseek 202611261512：精简 README；增加 ServerIncludeUser（支持直接推 dev-test 这类同名分支）。

## 1. 它是怎么工作的

```text
内网：台式机 ──fetch/push──> 公司 Git 服务器
        └── 镜像到 D:\git-hub\<仓库>.git
              ├─ server/*    服务器分支镜像
              └─ incoming/*  笔记本推来的分支

直连：笔记本 ──网线──> 台式机 SMB 共享 \\192.168.137.1\GitBridge
        fetch server/*，push incoming/*
```

- 权威仓库仍在公司 Git 服务器；台式机只做临时交换中心。
- 不拷贝工作区或 `.git` 目录，只传 Git 分支/对象，提交作者和二进制文件都保留。
- `git daemon` 是 Git 自带的，不需要安装；但 Windows 版 push 实测会挂起，所以本工具用 Windows 自带的 SMB，不依赖 git daemon。
- SMB 共享只在直连阶段临时创建，同步结束后删除。

## 2. 文件

| 文件 | 作用 |
|---|---|
| `config.psd1` | 所有仓库、网卡、IP、SMB 的配置 |
| `GitBridge-Desktop.ps1` / `.cmd` | 台式机三段式同步 |
| `GitBridge-Laptop.ps1` / `.cmd` | 笔记本同步 |
| `Test-GitBridgeSmb.ps1` / `.cmd` | SMB 可用性检查 |
| `README.md` | 本说明 |

运行时生成 `logs\` 和 `state\`；`state` 在恢复网络成功后自动删除。

## 3. 配置 `config.psd1`

示例值都是占位，必须改成你的实际值。两台机器放同一份配置，只有 `LaptopWork` 是笔记本本地路径。

### 3.1 基础参数

| 参数 | 说明 |
|---|---|
| `SyncUser` | 英文别名，用于 `incoming/<用户>/<分支>`；只能字母、数字、点、下划线、短横线 |
| `DirectIP.Desktop` / `.Laptop` | 直连固定 IP，默认 `192.168.137.1` / `.2`，不要和内网网段冲突 |
| `PrefixLength` | 当前只支持 `24` |
| `SmbShareName` | 台式机临时共享名，默认 `GitBridge` |
| `SmbUser` | 台式机专用本地账号，默认 `gitbridge`，首次运行会提示设密码 |
| `SmbEncrypt` | 是否要求 SMB 加密，Windows 10/11 建议 `$true` |
| `Adapter.Desktop` / `.Laptop` | 两台机器有线网卡的 **Name**，用 `Get-NetAdapter` 查看 |
| `HubRoot` | 台式机裸仓库根目录，默认 `D:\git-hub` |
| `ProtectedBranches` | 禁止从笔记本直推的分支，默认 `main/master/develop` |

### 3.2 仓库参数

每个仓库一条 `@{ ... }`，放在 `Repos` 数组里。

| 字段 | 说明 |
|---|---|
| `Name` | 仓库短名，只能字母/数字/点/下划线/短横线 |
| `ServerUrl` | 服务器完整克隆地址，`git remote -v` 可查 |
| `DefaultBranch` | 该仓库主分支，`main` 或 `master` |
| `ServerPrefix` | 服务器分支前缀，可为空字符串 |
| `ServerIncludeUser` | 服务器分支名里是否插入 `SyncUser`，`$true`/`$false` |
| `Hub` | 台式机裸仓库路径，可省略，默认 `HubRoot\<Name>.git` |
| `LaptopWork` | 笔记本工作目录 |
| `GitUserName` / `GitUserEmail` | 可选，设置该仓库局部提交身份 |

> `Hub` 如果填写，必须位于 `HubRoot` 下。比如 `HubRoot='E:\git-hub'`，`Hub` 却还是 `D:\git-hub\xxx.git`，SMB 共享根目录里就看不到这个仓库，笔记本会报 `does not appear to be a git repository`。不确定就删除 `Hub` 行，让它自动使用 `HubRoot\<Name>.git`。

### 3.3 服务器分支名怎么生成

目标分支 = `[ServerPrefix/]` + `[SyncUser/]` + `笔记本当前分支`。

| `ServerPrefix` | `ServerIncludeUser` | 笔记本分支 | 服务器目标分支 |
|---|---|---|---|
| `'feature'` | `$true`（默认） | `login` | `feature/alice/login` |
| `'feature'` | `$false` | `login` | `feature/login` |
| `''` | `$true` | `login` | `alice/login` |
| `''` | `$false` | `dev-test` | `dev-test`（直接同名） |

**想直接同步 `dev-test`，配置这样写：**

```powershell
ServerPrefix = ''
ServerIncludeUser = $false
```

脚本会：

1. 笔记本把本地 `dev-test` 推到 hub 的 `incoming/<用户>/dev-test`；
2. 台式机把它推到服务器的 `refs/heads/dev-test`；
3. 如果服务器已有 `dev-test`，笔记本会变基到 `hub/dev-test`，再推送，保持历史连续。

笔记本第一次同步这个分支前，先把它检出来：

```powershell
git fetch hub
git switch -c dev-test --track hub/dev-test
```

如果本地已有 `dev-test`，直接 `git switch dev-test` 即可。

注意：这是普通 push，不是强推。如果 `dev-test` 是共享分支，不要在本地改写历史；如果推送提示“非快进”，先同步再 rebase。

示例（`projB` 直接推 `dev-test`）：

```powershell
@{
    Name = 'projB'
    ServerUrl = 'ssh://git@git.internal.example.com/group/projB.git'
    DefaultBranch = 'master'
    ServerPrefix = ''
    ServerIncludeUser = $false
    Hub = 'D:\git-hub\projB.git'
    LaptopWork = 'D:\work\projB'
    GitUserName  = '张三'
    GitUserEmail = 'zhangsan@example.com'
}
```

## 4. 第一次使用

1. 把 `git-bridge` 文件夹分别复制到台式机和笔记本。
2. 两边修改 `config.psd1`：网卡名、`ServerUrl`、`DefaultBranch`、`LaptopWork`。
3. 只读校验：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\GitBridge-Desktop.ps1 -ValidateOnly
powershell -NoProfile -ExecutionPolicy Bypass -File .\GitBridge-Laptop.ps1 -ValidateOnly
```

4. 台式机双击 `GitBridge-Desktop.cmd`。第一次会要求给 `SmbUser` 设置密码，请记住。
5. 按提示换线；笔记本双击 `GitBridge-Laptop.cmd`，第一次输入台式机 `SmbUser` 的密码。
6. 先用一个小仓库试通，再加其他仓库。

## 5. 日常操作：4 步

1. 台式机双击 `GitBridge-Desktop.cmd`，脚本把服务器代码拉到 hub，然后提示换线。
2. 拔内网线、插笔记本线，台式机按 Enter。
3. 笔记本双击 `GitBridge-Laptop.cmd`，等“全部完成”。
4. 拔笔记本线、插回内网线，台式机按 Enter；脚本恢复网络并推送笔记本分支。

## 6. 防火墙

脚本**不会打开或关闭防火墙**：

- 防火墙全部关闭：跳过 445 规则，SMB 直接可用；
- 防火墙启用：尝试加一条只允许 `192.168.137.0/24` 访问 TCP 445 的规则；
- 读不到状态或加规则失败：只警告，不中断同步。

查看状态：

```powershell
Get-NetFirewallProfile | Format-Table Name, Enabled
```

防火墙关闭不代表 SMB 一定可用，还要看 `LanmanServer`、445 监听、共享和账号。

## 7. 怎么判断 SMB 是否可用

### 一键检查

两台机器都双击 `Test-GitBridgeSmb.cmd`，按提示输入：

- 台式机：`Desktop`
- 笔记本：`Laptop`

或：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Test-GitBridgeSmb.ps1 -Role Desktop
powershell -NoProfile -ExecutionPolicy Bypass -File .\Test-GitBridgeSmb.ps1 -Role Laptop
```

台式机检查：`LanmanServer`、445 监听、共享、账号、共享权限、防火墙、直连 IP、hub 仓库。  
笔记本检查：445 连通、SMB 认证、目录读写、`git ls-remote`。

> 共享只在台式机脚本“阶段 2/3”临时创建。没进入直连阶段时，共享不存在是正常的，检查脚本会把这类情况标为“注意”。

> **密码提示只在新建 `SmbUser` 时出现。** 如果 `gitbridge` 已存在，脚本不会改密码，也不会提示。首次运行没让你输密码，先检查账号是否已存在：

```powershell
Get-LocalUser -Name gitbridge
```

如果账号已存在但不知道密码，在台式机重置：

```powershell
$pw = Read-Host -AsSecureString 'gitbridge 新密码'
Set-LocalUser -Name gitbridge -Password $pw
```

如果账号不存在，说明脚本还没走到阶段 2/3（可能阶段 1 拉服务器就失败了），看 `logs\desktop-*.log` 的最后错误。

### 手工检查

台式机：

```powershell
Get-Service LanmanServer
Get-NetTCPConnection -LocalPort 445 -State Listen
Get-SmbShare -Name GitBridge
Get-LocalUser -Name gitbridge
```

笔记本：

```powershell
Test-NetConnection 192.168.137.1 -Port 445
Test-Path \\192.168.137.1\GitBridge

# 如果 Test-Path 为 False，先认证
net use \\192.168.137.1\GitBridge /user:192.168.137.1\gitbridge *

# 再测
Test-Path \\192.168.137.1\GitBridge
```

| 现象 | 最可能原因 |
|---|---|
| 445 连不上 | 网线/IP 不对、`LanmanServer` 没运行、安全软件拦截 |
| 未认证时 `Test-Path` 报“拒绝访问” | Windows 正常行为；新版脚本会继续提示 SMB 认证。认证后仍拒绝，检查 `gitbridge` 密码和共享权限 |
| 445 通但 `Test-Path` 为 False | 没认证、密码错、共享没创建、共享名不对 |
| 认证成功但写失败 | 共享权限或 NTFS 权限不足 |
| 写成功但 `git ls-remote` 失败 | hub 仓库没创建或 Git 权限不足 |

## 8. 分支规则

- 笔记本的 hub 远程分支现在显示为 `hub/<分支>`；每次同步还会为这些分支自动建立同名本地分支，所以直接 `git checkout V1.2-C` 即可，不需要手动 `-b`，也不会生成 `server/*` 本地分支。
- `git branch` 会看到服务器上的各分支同名本地分支；删掉某个本地分支后，下次同步会重新创建。`-AllBranches` 只推送有本地提交的分支，不会把自动建立但没有改动的分支全推一遍。
- 如果当前还停在旧的 `server/<分支>`，脚本会自动重命名为 `<分支>`，并清理没有独有提交的 `server/*` 遗留分支；如果本地已有同名分支，脚本会停止并提示先合并。
- 笔记本默认只推当前分支；保护分支 `main/master/develop` 会被跳过。
- 如果当前分支已经包含 `hub/<分支>` 基分支，脚本会跳过 rebase，直接推送，避免因历史行尾差异被误判为“工作区有修改”。
- 同步多个本地分支：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\GitBridge-Laptop.ps1 -AllBranches
```

- 冲突时脚本会保留现场：

```powershell
git status
git add <文件>
git rebase --continue
```

然后重新运行笔记本脚本；放弃用 `git rebase --abort`。
- 台式机只推服务器功能分支（含 `feature/...` 或 `dev-test` 这类直接分支），不推 `main`，也不会强推服务器分支。
- 如果服务器要求 MR，台式机推送后到 Git 网页处理；直接分支（如 `dev-test`）通常不需要新建 MR。

## 9. 多仓库

每个仓库一条 `Repos` 记录，`DefaultBranch`、`ServerPrefix`、`LaptopWork` 可以各不相同。  
一个 SMB 共享同时服务所有 hub；笔记本脚本逐个仓库同步，一个失败不影响其他仓库，最后汇总。

## 10. 故障排查

| 问题 | 处理 |
|---|---|
| 笔记本 445 连不上 | 先跑 `Test-GitBridgeSmb.ps1 -Role Laptop`；检查网线、IP、`LanmanServer` |
| `does not appear to be a git repository` | 共享根目录下没有该 hub；检查 `HubRoot` 和 `Hub` 是否一致、`Hub` 是否在 `HubRoot` 下 |
| 分支名带 `server/` | 新脚本会自动重命名当前分支；如果本地已有同名分支，脚本会停止，需要先合并或删除一个 |
| `cannot lock ref ... refs/remotes/hub/server/...` | 旧 `remote.hub.fetch` 同时在更新旧/新两个命名空间；换最新脚本，它会先改成单一 `server/* -> hub/*` 映射并清理旧引用 |
| SMB 认证失败 | `net use \\192.168.137.1\GitBridge /delete /y` 后重试；确认密码/账号 |
| 工作区不干净 | 先 `git commit` 或 `git stash`，再同步 |
| rebase 冲突 | 解决后 `git rebase --continue`，再运行笔记本脚本 |
| rebase 报某文件“local changes would be overwritten”，但 diff 只有行尾 | 通常是历史 CRLF/LF 混合；如果分支已包含 hub 基分支，新版脚本会跳过 rebase；仍冲突就先提交/暂存或统一行尾再 rebase |
| 推服务器非快进 | 说明服务器分支有别人的提交；先 fetch/rebase，或换分支名；脚本不会强推 |
| 台式机网络没恢复 | 换回内网线后运行 `GitBridge-Desktop.ps1 -RestoreOnly` |
| 笔记本网络没恢复 | 运行 `GitBridge-Laptop.ps1 -RestoreOnly` |

日志在 `logs\` 下。

### 10.1 RDP/SSH 报 0xd07：账户被锁定

`0xd07` 是 Windows 的“账户已锁定”，不是 GitBridge 的网络错误。RDP、SSH、SMB 共用同一个 Windows 账号，账号一旦被锁定，RDP 和 SSH 都会失败。

常见触发原因：

- 台式机 IP 变成 `192.168.137.1` 后，RDP/SSH 客户端保存的旧凭据自动重试；
- 笔记本 SMB 密码输错，或 Git 反复访问 UNC 路径导致多次失败登录；
- 脚本请求管理员权限时，UAC 密码连续输错；
- 手工反复重试 RDP/SSH。

先停止重试，避免延长锁定时间。然后在台式机控制台或另一个管理员账号下：

```powershell
net accounts
Get-WinEvent -FilterHashtable @{LogName='Security'; Id=4740} -MaxEvents 10 | Format-List TimeCreated,Message
Get-WinEvent -FilterHashtable @{LogName='Security'; Id=4625} -MaxEvents 20 | Format-List TimeCreated,Message
```

- 域账号：`Unlock-ADAccount -Identity <账号>`，或找域管理员解锁；
- 本地账号：`lusrmgr.msc` → 用户 → 取消“账户已锁定”，或等待锁定时间结束。

在笔记本清理旧凭据：

```powershell
cmdkey /list
cmdkey /delete:TERMSRV/192.168.137.1
net use * /delete /y
```

然后**只试一次正确密码**。如果 `gitbridge` 账号被锁，在台式机上重置它的密码：

```powershell
$pw = Read-Host -AsSecureString '新密码'
Set-LocalUser -Name gitbridge -Password $pw
```

再更新笔记本上的 SMB 凭据。脚本不会修改你现有账号的密码，只会创建/使用 `gitbridge` 这个专用账号。

## 11. 注意与限制

- MR 创建者通常是台式机账号，但提交作者仍是笔记本上配置的开发者。
- 如果仓库用 Git LFS，SMB 只传 Git 对象，不传 LFS 对象；需要额外处理。
- 绝对 URL 的子模块需要单独建 hub；相对 URL 通常可用。
- 公司禁止 SMB/445、或禁止本地账号从网络登录时，本方案不可用，需要找 IT。
- 不要在 `.git` 目录上使用 Syncthing、OneDrive、rsync 等文件同步工具。
- `D:\git-hub` 是完整代码历史，按代码密级管理。
- SMB 共享是临时的；不要用现有业务共享名。

## 12. 最短操作卡片

```text
① 台式机双击 GitBridge-Desktop.cmd
② 拔内网线，插笔记本线，台式机按 Enter
③ 笔记本双击 GitBridge-Laptop.cmd，等“全部完成”
④ 拔笔记本线，插回内网线，台式机按 Enter
```
