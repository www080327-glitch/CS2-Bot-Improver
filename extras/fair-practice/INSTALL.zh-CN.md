# FairPractice V2：Windows 私人练习版

**只在独立的离线/局域网练习副本中使用。** 不改 Steam 主安装、不进入匹配、不改单机以外的设置。V1 不能直接覆盖升级。这里是源码，不是把仓库整个解压进游戏就会生效的整合包。

## 给本机助手的提示词

复制以下内容给能访问 Windows 的本机助手。如果消息附了固定提交 SHA，优先检出该提交而不是浮动分支。

> 请在 Windows 新建独立工作目录，拉取 `https://github.com/www080327-glitch/CS2-Bot-Improver.git` 的 `feat/local-fair-practice-bots-v2` 分支并记录实际提交。只处理 `extras/fair-practice`。确认 Python 3.10+、.NET 10 SDK 已就绪；缺少依赖则说明，不修改系统策略。只下载 [v1.4.10 标准 Windows 原包](https://github.com/ed0ard/CS2-Bot-Improver/releases/download/v1.4.10/CS2BotImprover.zip)，核验 SHA-256 必须为 `8f6013be680236e47ff984e85ca9f6d06224e9f6cde2a293df7296639028b515`，不符立即停止。在插件目录执行下面命令，在新目录产出独立练习包，报告新包路径、SHA 和测试结果。不要执行下载的游戏程序，不要更改 Steam、反作弊、系统安全设置或任何主安装。已有干净的独立私人练习副本时才用下面的可逆流程，不能确定就只生成 ZIP，不覆盖 V1 或已有修改。

以 PowerShell 为例，`$stock`、`$out` 换成新工作目录内的实际绝对路径，`$out` 必须尚不存在。每条都检查退出码，失败不往下执行。

```powershell
$ErrorActionPreference = 'Stop'
if ((Get-FileHash $stock -Algorithm SHA256).Hash -ne '8f6013be680236e47ff984e85ca9f6d06224e9f6cde2a293df7296639028b515') { throw '原包 SHA 不符' }
python build_plugin.py "$stock"
if ($LASTEXITCODE) { throw '构建失败' }
dotnet run -c Release --project tests/PolicyTests.csproj
if ($LASTEXITCODE) { throw '策略测试失败' }
dotnet run -c Release --project host-smoke/HostSmoke.csproj
if ($LASTEXITCODE) { throw '回调模拟失败' }
python practice.py build "$stock" --out "$out"
if ($LASTEXITCODE) { throw '打包失败' }
Get-FileHash "$out" -Algorithm SHA256
```

**已有独立、干净、同版本练习副本时**：关闭所有 CS2 进程。只针对这份独立副本的 `game\csgo` 执行以下流程，不要把新 ZIP 叠加到它上面。遇到未知插件、已有备份或安装不匹配，不要改校验、不强装。

```powershell
python practice.py check "$practiceCsgo"
if ($LASTEXITCODE) { throw '不是干净的受支持练习副本' }
python practice.py apply "$practiceCsgo" --private-copy
if ($LASTEXITCODE) { throw '未安装成功，请检查输出' }
python practice.py status "$practiceCsgo"
```

撤回时关闭游戏，在同一目录执行 `python practice.py restore "$practiceCsgo"`。保留备份。若为此前 V1 已修改副本，建议新建独立干净副本，避免丢失原来的备份。

## 五分钟首轮验收（不是段位认证）

1. 开 **私人 LAN 竞技练习**，在服务器控制台执行 `fp_status`。看见 `private=True api=True armed=True`、`v=0.2.0`、`bots` 非零才算接入。缺 API 仅剩配置层，不算运行成功。
2. 旁观原生机器人自然转身和连续开火。看 `turnCuts`、`observedView_n`、`max_deg_s`、`jumpsOver45`，后者代表单采样跳变大于 45°；看 `fullAutoPauses`、`maxAutoRun` 和 `shotsWhileVeto`。不改后坐力、不锁头，转向只削减原生角速度，不能把策略上限当作实测角速度上限。
3. 看两名队友挤门、携带任务物品、下包后留人、有人受伤或被接管时是否能恢复原生移动。核对 `trafficYields`、`anchors`、`emptySiteSamples`、`takeoverResets`。必要时录一段旁观画面。
4. 看机器人自己切到实际道具，转正、停稳后再出手。`gearTicks` 中只见 `Missing` 或 `NoIntent` 时，说明原生在手标志或注视点未获确认，并不是“零背投通过”。确认 `nativeThrows`、`pairedProjectiles`、`flight_n` 有足够样本；`throwsWithoutFreshProof`、`lateAnomalies`、`backwards`、`offAxis`、未配对、未知归属或 `apiFailures` 非零都应保留该回合控制台输出及录像。拔销后强行松手可能直接触发出手，故插件不强行中断，只记录异常。
5. 切回合、接管、换图后检查控制是否解除，上一回合的统计不应串到下一局。五分钟没看到相应情形就标为未测，不要把缺样本当作通过。
