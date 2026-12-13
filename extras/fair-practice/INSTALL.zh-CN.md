# FairPractice V3 · Windows 独立练习副本

仅限自己拥有的 CS2 离线/LAN 竞技练习。**不要把 ZIP 解压进 Steam 主目录**，不要用仓库根目录的通用安装说明或 Panel。V3 不接管玩家，不提供联网对战、匹配或修改反作弊的功能。这里只是在游戏模拟中减少不自然动作，没有实测段位。

## 给本机 Codex 6.3 Astra Low

将以下整段连同消息里的完整提交 SHA 或小包 SHA 一起交给 Windows 本机 Codex。执行过程中不需要 DSH。

> 帮我把 FairPractice **0.3.0** 装成 Windows 上一份独立的 CS2 私人练习副本，并验证。以我消息里给的完整 commit SHA 为准，检查 GitHub `www080327-glitch/CS2-Bot-Improver` 的 `feat/local-fair-practice-bots-v3`，只用该提交的 `extras/fair-practice`，不要照仓库首页安装。若我给了免编译小包和独立 SHA256，先核对整个包，解到全新短路径，检查 `SOURCE_COMMIT.txt` 对应同一提交，优先直接用包内 Python 脚本与预编译托管插件，免装 SDK。
>
> 只用已有正常权限和合法软件。在 Steam 库外的短路径工作，找 Python 3.10+（可用 py -3 或现有环境）。只使用下文 v1.4.10 标准原包并校验哈希。没有小包才需要 .NET 10 SDK 编译和跑策略/回调测试。按本文实跑 discover → prepare --copy-to → verify。先从 Steam 注册表定位并读取 libraryfolders.vdf 与 appmanifest_730.acf，查清所有盘及剩余空间，选择唯一干净的游戏源，用有空间的 Steam 库外全新目录创建独立字节副本。若无法安全复制，保留已校验的独立 ZIP、路径、SHA 和具体原因；已有旧修改、主游戏运行、空间不足时不要硬装。不要改 Steam 主安装、全局配置、启动选项、系统策略、防火墙或反作弊，不关闭进程，不运行 Panel，不使用硬链接、目录联接或符号链接。不要下载其他 DLL、把客户端接到公网或启用任何绕过参数。
>
> 文件验完后，若有合法、可明确限定在副本上的本地私服启动方式，则在仅限本机/私有 LAN 的竞技练习地图做下方实测，确认实际运行的路径仍是副本，从服务器控制台核对 meta list、fp_status、fp_last。不能控制私服或进入地图就写“文件已验、实机待验”，告诉我下一条具体操作，不要拿模拟结果或日志里的零样本冒充验收。最终给出来源 commit、原包和本地产物 SHA、完整副本位置、本机可直接使用的进入方法、核验结果和带绝对路径的一行还原命令。失败时给出出错命令、原始首错及回退结果，别把下载当安装成功。

## 具体执行顺序

1. 在 Steam 库之外的用户可写目录中工作。通过 Git 拉取分支，再只读检出收到的**完整 SHA**；核对 `git rev-parse HEAD`。若已拿到通过独立 SHA 校验的小包，在其根目录执行，下方编译步骤跳过。不要在 `steamapps` 里运行。先关闭游戏和私人服务器，脚本不会替你关。
2. 只取 [上游 v1.4.10 标准 Windows ZIP](https://github.com/ed0ard/CS2-Bot-Improver/releases/download/v1.4.10/CS2BotImprover.zip)。不要取 rules_unchanged 版，不运行包内任何程序。把 `$stock`、`$zip`、`$copy` 替换成实际的**绝对路径**；`$copy` 是尚不存在的新目录，父目录已存在且有至少整个 `game` 目录 + 插件 + 2 GiB 余量。PowerShell 每步检查退出码：

```powershell
$ErrorActionPreference = 'Stop'
if ((Get-FileHash -LiteralPath $stock -Algorithm SHA256).Hash -ne '8f6013be680236e47ff984e85ca9f6d06224e9f6cde2a293df7296639028b515') { throw '上游包 SHA256 不符' }
python -B windows_copy.py discover
if ($LASTEXITCODE) { throw 'Steam 只读定位失败' }
```

只从 Git 源码安装时，在 `extras/fair-practice` 执行以下三条；免编译小包已含托管插件及对应构建清单，不需要执行这三条：

```powershell
python -B build_plugin.py "$stock"
if ($LASTEXITCODE) { throw '构建失败' }
dotnet run -c Release --project tests/PolicyTests.csproj
if ($LASTEXITCODE) { throw '策略测试失败' }
dotnet run -c Release --project host-smoke/HostSmoke.csproj
if ($LASTEXITCODE) { throw '模拟回调测试失败' }
```

3. 先生成并逐文件读回 ZIP，再复制。若默认定位失败，可对 `discover` 和 `prepare` 都附加 `--steam "实际的 Steam 根目录"`；有多个安装时 `--source` 只能从 discover 的结果里选。若多个安装不能明确区分，就只生成 ZIP，不猜。重复同一命令不会覆盖已验证目标；要升级请用新目录。

```powershell
python -B windows_copy.py prepare "$stock" --zip "$zip" --copy-to "$copy"
if ($LASTEXITCODE -eq 2) { throw '仅 ZIP 已校验；请读上一行 reason，不得报告为已安装' }
if ($LASTEXITCODE) { throw '准备失败' }
python -B windows_copy.py verify "$copy"
if ($LASTEXITCODE) { throw '安装文件回读失败' }
```

只要待用 ZIP：`python -B windows_copy.py prepare "$stock" --zip "$zip"`。**这个 ZIP 是供本工具校验和部署的覆盖层**，故意不携带会覆盖当前版本的整份 gameinfo.gi。部署时只在副本内插入两行挂载，保留游戏身份与现有模式配置。无原包不能凭 ZIP 盲装。源为已修改版、布局不明、缺合法依赖或目标被占用时，先保留原状。

## 五分钟实机首检

- 用明确指向副本的正常私服入口，限定 `sv_lan 1`、`game_type 0`、`game_mode 1`。只在私人竞技练习地图观察非接管机器人。在**服务端控制台**查 `meta list`、`fp_status`；若命令未知，先看 [CounterStrikeSharp 的安装条件与排错](https://docs.cssharp.dev/docs/guides/getting-started.html)，检查副本路径、挂载、运行库、构建版本及服务器首条报错。不要为加载插件放宽系统安全设置。若启动器把请求重定向到 Steam 主目录，停止验证。
- `[FP3]` 当前回合需 `version=0.3.0 lan=1 api=1 armed=1`，`bots` 非零。完整一回合后用 `fp_last` 读上一回合，不要拿刚清空的数值冒充无异常。保存同一行从 `[FP3]` 到 `END` 的原始输出，运行 `python -B windows_copy.py evidence "日志绝对路径"`。退出 3 = 未接入、样本不足或异常；退出 0 仍需看实机画面。只读最后一条，拒绝截断日志。
- 旁观转身，核对 `turnCuts / jumpsOver45`；连续开火检查 `fullAutoPauses / shotsWhileVeto`。观察过门、交叉让行、受伤取消、下包后是否有人守、临近结束是否放行，以及真人接管后是否立刻解除干预。看 `yields / released / siteSamples / empty / takeovers`。
- 道具要看完整“原生切到手里 → 转正停稳 → 原生出手”动作。比对 `throws = paired = flights > 0`；`missingProof / late / reverse / offAxis / unknown / orphans / pending / apiErrors / cleanupErrors` 非零时保留原始回合日志和录像。只见 `NoIntent` 或 0 次投掷不是验收通过。未观察到的情形写“未测”。
- 插件只减速或暂时否决原生动作，不指定目标、强制切道具、凭空发物品或捏造轨迹。拔销后的强制松手本身可能导致出手，因此只做事后异常记录；不能保证游戏引擎和网络插值绝无突变。策略测试不等于 C+ 实测。

**还原**：所有 CS2 进程关闭后执行 `python -B windows_copy.py restore "$copy"`。仅撤回本工具写入的覆盖层、还原对应备份并读回；不删除完整游戏副本或备份。发现外部改写则在首个更改前停止，避免丢失后续编辑。此命令不用于 V1/V2 或 Panel 改过的旧副本。
