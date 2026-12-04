# FileCopier

按清单收集文件/目录的命令行工具。读取 `file.txt`，把列出的路径复制到目标目录，并保留卷根之后的相对结构。

v2 重写了展开、映射、计划和复制四个阶段：**一个文件只复制一次、通配符不匹配时不会回退复制父目录、不同来源映射到同一目标会中止而不是静默覆盖**。完整的问题清单见 [CODE_REVIEW.md](CODE_REVIEW.md)。

## 快速开始

```powershell
# 1. 在 exe 同目录放一个 file.txt
# 2. 运行
.\FileCopier.exe
```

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

默认目标目录是 exe 所在目录；默认清单是 exe 同目录的 `file.txt`。

## 选项

| 选项 | 说明 |
|---|---|
| `-l, --list <path>` | 清单文件（默认 `<exe目录>\file.txt`） |
| `-d, --dest <dir>` | 目标根目录（默认 `<exe目录>`） |
| `--overwrite <always\|never\|newer>` | 覆盖策略，默认 `always` |
| `--dry-run` | 只打印计划，不写任何文件 |
| `-y, --yes` | 跳过大文件/大数量的确认 |
| `-q, --quiet` | 只输出警告、错误和最终摘要 |
| `--verbose` | 额外输出每个复制项 |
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

- **原子替换**：先写同目录临时文件，再 `File.Move(..., overwrite: true)`；中断/磁盘满不会留下半个目标文件。
- **时间戳**：目标的最后写入时间被设为源文件的时间。
- **只读目标**：覆盖前会清除只读属性。
- **重试**：可重试的 IO 错误最多尝试 3 次。
- **自复制防护**：目标目录位于源目录内时，目标子树不会被枚举/复制；源位于目标内同样跳过。
- **重解析点**：目录 junction/symlink 会被跳过并警告，避免环路；文件符号链接按内容复制。
- **隐藏/系统文件**：默认包含（保持旧行为）。
- **失败隔离**：单个文件失败只记录错误，继续复制其余文件。
- **空间预检**：执行前检查目标盘可用空间（需约 5% 余量）；UNC 等无法读取容量的路径会跳过预检。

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
6. 新增 `--list` / `--dest` / `--overwrite` / `--dry-run` / `--log` 等参数。
7. 错误日志结构化并即时落盘；控制台默认不再逐文件刷屏。

## 已知限制

- 不复制 ACL、备用数据流（ADS）、创建时间；只保留最后写入时间和基本属性。
- 目录 junction 一律跳过（不跟随）。
- 没有内容校验/断点续传；`--verify` 尚未实现。
- 计划会一次性保存在内存中（每文件一项）；百万级文件需要评估内存。
- UNC 源按“去掉 server/share”映射，两个共享的同相对路径会冲突并中止。
- 长路径依赖系统 `LongPathsEnabled`；程序清单已声明 `longPathAware`。

## 许可

见 [LICENSE.txt](LICENSE.txt)。
