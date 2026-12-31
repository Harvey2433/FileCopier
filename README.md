# FileCopier

按清单收集文件/目录的命令行工具。读取 `file.txt`，把列出的路径复制到目标目录，并保留卷根之后的相对结构。

v2 重写了展开、映射、计划和复制四个阶段：**一个文件只复制一次、通配符不匹配时不会回退复制父目录、不同来源映射到同一目标会中止而不是静默覆盖**。完整的问题清单见 [CODE_REVIEW.md](CODE_REVIEW.md)。

![演示截图](https://img.picui.cn/free/2025/04/13/67fb2e7686690.png)

## 快速开始

```powershell
# 1. 在 exe 目录、当前目录或上一级目录放一个 file.txt（也可以让程序生成模板）
# 2. 双击 exe，或运行
.\FileCopier.exe
```

双击/无参数运行会进入交互界面：扫描 → 按 Enter 开始 → 逐文件绿色输出 → 按 Enter 退出。

`file.txt` 每行一个**完全限定**路径，支持文件、目录和通配符：

```text
# 以 # 或 ; 开头的是注释
"E:\Data\*.txt"
E:\Projects\**\*.dll
\\server\share\logs\*.err
D:\Photos\2024
```

- 行首/行尾空白会被去掉，路径两端的引号会被去掉（资源管理器“复制文件地址”可直接粘贴）。
- 重复条目会被忽略。
- 相对路径会被拒绝并给出警告。
- `*` / `?` 只匹配单个路径段；单独的 `**` 段匹配任意层目录（例如 `E:\Projects\**\*.dll`）。
- 通配符没有匹配时就是 0 个结果，**不会**退回去复制基础目录。

默认目标目录是 exe 所在目录。默认清单按以下顺序查找：**exe 目录 → 当前工作目录 → exe 的上一级目录**；都找不到时会在 exe 目录生成 `file.txt` 模板。

如果清单存在但没有有效路径（例如刚生成的模板只有注释）：

- 双击/交互式运行：自动用记事本打开清单，填写并保存、关闭记事本后继续；
- `--batch` / `--quiet` / 重定向环境：直接提示清单路径并退出，不会弹记事本。

也可以随时用 `--list` 指定任意清单。仓库根目录的 `file.txt` 是一份带注释的模板，运行 `dist\FileCopier.exe` 时会通过“上一级目录”找到它。

## 交互式 UI / 批处理

默认（双击/无参数）是 v1 风格的控制台界面：

- 彩色标题和 `=== 文件复制程序准备就绪 ===`；
- 扫描后显示计划摘要，**按 Enter 开始，Esc 取消**；
- 逐文件绿色 `已复制: ...`，窗口标题实时显示进度、速度、剩余时间、成功/跳过/失败；
- 大文件（≥ 8 MB）会在当前行显示 `正在复制: 文件名  已复制/总量 (百分比)  速度  剩余时间`；
- 进度行按**显示宽度**（中文/全角按 2 列）截断和清理，中文路径不会留下残影；
- 结束显示 v1 风格的 `===== 复制结果 =====` / `===== 处理统计 =====` / 错误日志框，按 Enter 退出；
- 清单缺失或为空时自动生成模板，并在交互式运行下用记事本打开。

大批量或自动化时：

| 模式 | 行为 |
|---|---|
| 默认 | 交互式，逐文件输出 |
| `--batch` | 不提示、不逐文件输出；进度行 + 摘要 |
| `--quiet` | 只输出警告/错误 + 摘要 |
| `--yes` | 跳过开始前 Enter（仍保留逐文件和结束等待） |
| `--no-pause` | 结束后不等待 Enter |
| `--verbose` | 除逐文件外，再输出被跳过的文件 |

> 默认逐文件输出在百万文件时会明显拖慢控制台；这种场景用 `--batch` 或 `--quiet`。下面的性能数据是 `--batch`/`--quiet` 模式。

## 选项

| 选项 | 说明 |
|---|---|
| `-l, --list <path>` | 清单文件（默认 `<exe目录>\file.txt`） |
| `-d, --dest <dir>` | 目标根目录（默认 `<exe目录>`） |
| `--overwrite <always\|never\|newer>` | 覆盖策略，默认 `always` |
| `--dry-run` | 只预览复制计划，仅在显式指定 `--log <path>` 时写日志 |
| `--atomic` | 所有文件都先写临时文件再原子替换（更慢，但中断不会留下半文件） |
| `--batch` | 批处理模式：不等待 Enter、不逐文件输出，仍打印进度/摘要 |
| `-y, --yes` | 跳过大文件/大数量的确认 |
| `-q, --quiet` | 只输出警告、错误和最终摘要 |
| `--verbose` | 额外输出被跳过的文件（已复制文件默认就会输出） |
| `--no-color` | 禁用颜色 |
| `--pause` / `--no-pause` | 结束后是否等待 Enter；交互式默认等待，重定向输入时自动跳过 |
| `--log <path>` / `--no-log` | 日志路径（默认 `<exe目录>\FileCopier.log`，UTF-8） |
| `-h, --help` / `-V, --version` | 帮助/版本 |

示例：

```powershell
# 预演，确认会复制哪些文件
.\FileCopier.exe --list .\file.txt --dest D:\Backup --dry-run --verbose

# 只补充比目标更新的文件
.\FileCopier.exe --dest D:\Backup --overwrite newer --yes

# 大目录先看摘要，确认后执行
.\FileCopier.exe --dest D:\Backup
```

## 退出码

| 码 | 含义 |
|---|---|
| 0 | 全部成功 |
| 1 | 有失败项（单个文件失败不会中断其余文件） |
| 2 | 参数/清单/计划错误（含目标冲突、无可复制项、空间不足、需要 `--yes`） |
| 130 | 用户取消（Enter 取消或 Ctrl+C） |

## 目录映射与冲突

目标路径 = `--dest` + 源路径去掉卷根后的相对路径：

```text
C:\Data\a.txt              -> <dest>\Data\a.txt
D:\Data\a.txt              -> <dest>\Data\a.txt      # 与上一行冲突
\\server\share\dir\f.txt   -> <dest>\dir\f.txt       # 去掉 server/share
```

不同卷/共享的同相对路径会映射到同一个目标。计划阶段会检测这种冲突并**中止**（退出码 2），列出双方来源，避免静默覆盖。需要合并时请分批用不同的 `--dest`。

## 复制语义

- **新文件直接写入**：目标不存在时直接 `File.Copy` 到最终路径，省掉一次 rename，通常快 2–4 倍。
- **覆盖使用原子替换**：目标已存在时先写同目录临时文件，再 `File.Move(..., overwrite: true)`；大文件也走临时文件（rename 开销可忽略）。需要所有文件都严格原子时加 `--atomic`。
- **大文件进度/取消**：≥ 8 MB 的文件走 `CopyFileEx`，复制过程中刷新字节进度，Ctrl+C 可中断当前大文件。
- **时间戳**：`File.Copy`/`CopyFileEx` 会保留源文件的最后写入时间。
- **只读目标**：覆盖前会清除只读属性。
- **重试**：可重试的 IO 错误最多尝试 3 次。
- **自复制防护**：目标目录位于源目录内时，目标子树不会被枚举/复制；源位于目标内同样跳过。
- **重解析点**：目录 junction/symlink 会被跳过并警告，避免环路；文件符号链接按内容复制。
- **隐藏/系统文件**：默认包含（保持旧行为）。
- **失败隔离**：单个文件失败只记录错误，继续复制其余文件。
- **空间预检**：执行前检查目标盘可用空间（需约 5% 余量）；UNC 等无法读取容量的路径会跳过预检。

## 性能与规模

v2.1 把“每文件一个计划对象”改成了**两遍流式 + 目录工作单元**：

1. Pass 1：遍历源，只累计文件数、字节数、空目录和目标目录集合；目录级冲突检测。
2. Pass 2：按目录重新枚举并复制，不保存文件项；字面文件名（如 `C:\A\x.txt`）直接按路径复制，不枚举父目录。

实测（本机，100,000 个 1 字节文件，200 个目录，Debug/Release 构建）：

| 场景 | 结果 |
|---|---|
| 首次复制 | 约 73–85 秒（改造前约 265 秒） |
| `--overwrite newer` 增量重跑 | 约 6–7 秒（全部跳过） |
| 峰值工作集 | 约 35–38 MB |

内存只随**目录数**增长，不随文件数增长；百万文件、几千到几万目录的场景目标在 300 MB 以内。复制本身仍是单线程（并发调度留到下一阶段），瓶颈在每文件打开/关闭和杀软扫描。

> 如果源在两次遍历之间发生变化：Pass 2 以实际看到的文件为准，目录计数不一致会打印警告；最终统计以实际结果为准。

> 性能数据使用 `--batch`/`--quiet`（无逐文件控制台输出）。默认交互 UI 会为每个文件打印一行，百万文件时会明显变慢。
>
> 复制是**单线程顺序执行**：大文件会占用当前复制线程，后面的文件需要等它完成。现在大文件会显示实时进度，但“大文件不阻塞小文件”需要并发调度（Phase 3，尚未实现）。

## 构建

需要 .NET 10 SDK。

```powershell
dotnet build -c Debug
dotnet test
```

自包含单文件发布（推荐用仓库里的发布 profile）：

```powershell
dotnet publish .\FileCopier.csproj -p:PublishProfile=win-x64
```

产物：`dist\FileCopier.exe`。这是 `win-x64`、`SelfContained=true`、`PublishSingleFile=true`、`PublishTrimmed=false`、`DebugType=embedded` 的单文件，目标机不需要安装 .NET，实测约 74 MB。

等价的手写命令：

```powershell
dotnet publish .\FileCopier.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:PublishTrimmed=false -p:DebugType=embedded `
  -o .\dist
```

需要更小体积时开启裁剪（本项目没有第三方依赖，风险较低，但仍需跑一遍验收用例）：

```powershell
dotnet publish .\FileCopier.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:PublishTrimmed=true -p:DebugType=embedded `
  -o .\dist-trimmed
```

实测裁剪后约 13 MB。发布后至少验证：3 层目录、通配符、0 匹配、中文路径、目标只读。

> `RuntimeIdentifier` / `SelfContained` / `PublishSingleFile` 不在主 `csproj` 里，日常 `dotnet build` 不会拉整套运行库。单文件/裁剪配置只存在于 `Properties/PublishProfiles/win-x64.pubxml`。

## 调试

- VS 打开 `FileCopier.sln`，Debug，F5。程序从 `AppContext.BaseDirectory` 读默认 `file.txt`；调试时用 `--list` 指向测试清单更省事。
- 命令行直接跑：

```powershell
dotnet run --project .\FileCopier.csproj -- --list E:\tmp\file.txt --dest E:\tmp\out --dry-run --verbose --no-pause
```

- 调试已发布的单文件 exe：profile 已设置 `DebugType=embedded`（PDB 在 exe 内）；VS 用“附加到进程”选 `FileCopier.exe`，或直接调试 `bin\Release\net10.0\win-x64\FileCopier.dll`。
- 自动化/CI：加 `--no-pause --yes`；重定向 stdin 时程序不会再调用 `Console.ReadKey`。
- 崩溃：`dotnet tool install -g dotnet-dump`，然后 `dotnet-dump collect -p <PID>`、`dotnet-dump analyze <dump>`。
- 日志：默认 `<exe目录>\FileCopier.log`，UTF-8，包含计划、每条错误和结果摘要。

## 与 v1 的行为差异

1. 目录不再被按层级重复复制（v1 中 3 个文件会复制 9 次）。
2. 通配符 0 匹配不再回退复制整个基础目录。
3. 不同来源映射到同一目标会中止（v1 静默覆盖）。
4. 目标子树不会被递归复制（v1 可能无限套娃）。
5. 退出码可用于脚本判断（v1 恒为 0）。
6. 新增 `--list` / `--dest` / `--overwrite` / `--dry-run` / `--log` / `--atomic` / `--batch` 等参数。
7. 错误日志结构化并即时落盘；默认逐文件输出，`--batch`/`--quiet` 可关闭。
8. 大文件有复制进度和取消，`--overwrite newer` 同时比较大小与时间。
9. 计划改成按目录的流式工作单元，内存不再随文件数线性增长。
10. 默认交互 UI 恢复 v1 风格（开始前 Enter、逐文件输出、标题进度、错误框、结束 Enter）；`--batch`/`--quiet` 用于自动化。

## 已知限制

- 不复制 ACL、备用数据流（ADS）、创建时间；只保留最后写入时间和基本属性。
- 目录 junction 一律跳过（不跟随）。
- 没有内容校验/断点续传；`--verify` 尚未实现。
- 计划按目录工作单元保存，内存随目录数增长；目录数达到百万级时仍需评估（普通“百万文件”通常是几万目录，内存约几十 MB）。
- 新文件默认直接写目标；若进程被强杀可能留下半文件，需要严格保证时加 `--atomic`。
- 复制仍是单线程、顺序执行；大文件会阻塞后续文件（会显示实时进度，但不会并行）。
- 源在 Pass 1/Pass 2 之间变化时以实际结果为准，目录计数不一致会警告。
- UNC 源按“去掉 server/share”映射，两个共享的同相对路径会冲突并中止。
- 长路径依赖系统 `LongPathsEnabled`；程序清单已声明 `longPathAware`。

## 许可

见 [LICENSE.txt](LICENSE.txt)。
