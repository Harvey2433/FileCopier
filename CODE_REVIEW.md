# FileCopier 代码审查报告

- 审查对象：`E:\C#\PEFilesCopy`（`c4c2a5c` + 工作区未提交的 `Program.cs` 修改，+156/−29）
- 审查范围：`Program.cs`（462 行）、`FileCopier.csproj`、`FodyWeavers.xml`、`README.md`、发布链路
- 审查环境：Windows + .NET SDK 10.0.400；项目 TFM 为 `net7.0`；本机未安装 .NET 7 运行时
- 审查方式：静态审查 + 在临时沙箱目录进行黑盒实测（已清理，不涉及真实数据）
- 代码改动：**本次未修改任何源码**，只新增本报告

---

## 0. 结论

当前版本**不适合生产使用，也不适合无人值守/批处理场景**。

核心复制路径存在 4 个 P0 级缺陷，其中 3 个已在沙箱中实测复现：

1. 通配符展开逻辑有死分支，导致**每个文件按目录层级重复复制**（3 个文件实测复制 9 次）；
2. 通配符 0 匹配时会**静默复制整个基础目录**；中间段通配符失效后，基础目录可能一路回退到盘根或 `C:\Users`；
3. 源路径包含程序目录（或直接列出盘根）时，程序会**把输出目录复制进自身**，实测 10 秒内生成 9118 字符的深层路径；
4. 目标已存在时无条件覆盖，跨盘/跨共享的同相对路径会**静默互相覆盖**，没有冲突检测、dry-run 或覆盖策略。

此外，统计/进度模型整体失真，`Console.ReadKey` 让程序无法在重定向输入下运行，发布配置中的 Costura.Fody 与裁剪器冲突（发布时有 2 条 `IL2026`）。

**评级（10 分制）**：正确性 3 / 健壮性 2 / 性能 3 / 可维护性 2 / 发布工程 4。

---

## 1. 逐条核对（针对你提交的清单）

图例：✅ 成立　⚠️ 部分成立/需修正　❌ 不成立

| # | 你的结论 | 判定 | 实测/代码依据 |
|---|---|---|---|
| 1 | `**` 分支是死代码，`pattern="**"` 等效 `*` | ✅ | `ContainsWildcard` 在前（289 行），`"**"` 必含 `*`，316 行的 `else if` 永不执行。实测 `src` 下 3 个文件被复制 9 次 |
| 2 | 深层文件重复复制、统计虚高 | ✅ | 设文件所在目录相对根目录的层级边数为 N，复制次数 = N+2。实测 `a`(N=0)→2 次、`b`(N=1)→3 次、`c`(N=2)→4 次；`totalFiles` 同时虚高为 9 |
| 3 | `CreateDirectories` 的 `C:\` + `C:` 会丢掉目标目录、单文件必崩 | ❌ | 实测 3 种工作目录（同盘、异盘、`cmd /d` 切换）单文件复制全部成功。`Path.Combine("E:","Catch")` 在 .NET 7/8 上都返回 `E:\Catch`（不是 `E:Catch`），后续段会把绝对路径重新拼回。写法确实绕、且 UNC 目标有真实问题（见 P1-1），但**不是阻断缺陷** |
| 4 | 0 匹配通配符会全量复制基础目录 | ✅ | `*.nomatch` → 复制 `src` 下全部 3 个文件，失败统计仍为 0（`Program.cs:127-135`） |
| 5 | 中间段通配符 `C:\Users\*\Desktop\*.txt` 失效 | ✅ | `Directory.Exists("C:\Users\*\Desktop")` 恒 false（`Program.cs:291-298`）。实测 `src\*\*.nomatch` 直接退回复制整个 `src` |
| 6 | 通配符路径末尾带 `\` 会导致 pattern 为空并报错 | ⚠️ | 空 pattern 在 net7 上**不会抛异常**，行为等同 `*`（实测 `EnumerateFileSystemEntries(src, "")` 返回全部条目）。实际后果是展开失败后触发 #4 的全量复制，不是崩溃 |
| 7 | 自复制递归炸弹 | ✅ | 实测：程序目录位于源目录内时，10 秒内生成 9118 字符路径、路径层数持续增长，需强制结束。根本原因是目标子树没有从枚举中排除 |
| 8 | 跨盘符同相对路径静默覆盖 | ✅ | `GetDestinationPath` 只保留 root 之后的相对路径（`Program.cs:420-426`），`File.Copy(..., true)`（445 行）无条件覆盖；输入也没有去重 |
| 9 | 扫描阶段有副作用，失败次数重复叠加 | ✅ | 实测 1 条不存在路径 → 2 条错误日志、2 次控制台警告、最终「操作失败统计: 4」 |
| 10 | `directoriesCopied` 恒为 0、`scanWarnings` 从不输出 | ✅ | 两者都只有声明/写入，没有读取（11、17、155 行等） |
| 11 | 进度/统计变量与目录复制脱节 | ✅ | `ProcessDirectory` 内不增减 `successCount`/`processedFiles`，也不调用 `UpdateProgress`（358-365 行）。测试里 `成功处理文件数=3` 只是 `**` 分支直接 yield 文件的副产物 |
| 12 | 0 文件时 NaN、负 ETA、超过 60 分钟截断小时 | ✅ | `Program.cs:261-268`；`mm\:ss` 只取 TimeSpan 的分钟分量，`test1` 中 0 文件已经出现 `0/0` 路径 |
| 13 | 错误日志的冒号转义与反转义写反 | ✅ | 写入时把 `:` 换成 `꞉`（118、139、391 行），输出时却只还原 `parts[0]`（194 行），错误原因里残留 `꞉`；在 CP936 控制台还会显示成 `?` |
| 14 | Costura.Fody 冗余且与单文件冲突 | ⚠️ | 冗余成立；实测 `dotnet publish` 出现 2 条 `IL2026`（`Costura.Template/Common.cs` 的 `Assembly.Load(byte[])`）和 Fody 配置警告，但发布后的 exe **可正常运行**，未观察到启动异常。说“必现冲突/体积膨胀”证据不足（实测裁剪后 11.6 MB） |
| 15 | net7.0 已 EOL，建议升级 net8/net10 | ⚠️ | net7 EOL（2024-05-14）成立；但 **.NET 8 已于 2026-11-10 EOL**，当前应直接选 **net10.0 LTS**（支持到 2028-11） |
| 16 | 建议补 `IncludeNativeLibrariesForSelfExtract` | ❌ | 不必要。实测发布目录只有 `FileCopier.exe` + `pdb`，native 库已进单文件；该开关只会改成“运行时解压到临时目录” |
| 17 | 缺 Nullable、RID/SelfContained 作用域过宽 | ✅ | csproj 4-10 行无条件下写死 RID/SelfContained/PublishSingleFile/PublishTrimmed；`dotnet build` 也会生成约 200 个运行库文件的 RID 目录 |
| 18 | `GetFiles` 一次性拉数组、无权限即中断、junction 死循环 | ✅ | 240 行 `GetFiles(..., AllDirectories)`；实测递归枚举会进入 junction 自环（200 条内路径长度从约 60 涨到 378）；实测默认枚举包含 hidden/system（`AttributesToSkip=0`） |
| 19 | `ReadKey` 在重定向输入时抛异常、`Exit(0)` 后 `return 1` 是死代码 | ✅ | 沙箱每次重定向 stdin 都抛 `InvalidOperationException`，退出码 `0xE0434352`（−532462766）；46-47 行确认 |
| 20 | 输入未 Trim/去引号/注释/去重，读 file.txt 无异常处理 | ✅ | `"C:\x"` 实测被判为非绝对路径（`IsPathRooted=false`）；`File.ReadAllLines` 遇锁定/IO 错误会直接未处理崩溃 |
| 21 | 每文件切颜色 + `WriteLine` 拖慢大目录 | ✅ | 410-418 行；同步控制台写入是无缓冲的，10 万文件量级会明显放大耗时 |
| 22 | `FormatSize` 缺 TB | ✅ | 450-461 行上限 `GB` |
| 23 | `hasMatches`、`dirsToCreate` 未使用 | ✅ | 编译实测 `CS0219: hasMatches`；`dirsToCreate` 解构后未读（371 行） |

---

## 2. P0：阻断级缺陷

### P0-1 通配符展开导致按目录层级重复复制
- 位置：`Program.cs:89-115`、`280-355`
- 机制：`ExpandWildcardPath` 先判 `ContainsWildcard`（289 行），因此 316 行的 `**` 分支永远不可达；`A\**` 会走 wildcard 分支，`pattern="**"` 在 Windows 上等同 `*`，把 `A` 下的**目录和文件**都 yield 出来，并把每个子目录再压入 `d\**`。主循环对每个目录调用 `ProcessDirectory`（递归复制整个子树），对每个文件又调用 `ProcessFile`。
- 实测（3 个文件 + 1 个空目录）：

```
扫描完成,共 9 个文件
已复制 a.txt / b.txt / c.txt / b.txt / c.txt / a.txt / c.txt / b.txt / c.txt
复制文件总数: 9      创建目录总数: 4      空目录复制数: 1
成功处理文件数: 3    操作失败统计: 0
```

- 影响：I/O、耗时、`totalSize`、`totalFiles` 全部按 `Σ(深度+1)` 放大；深层目录会成倍放大，且 `File.Copy` 的重复覆盖会掩盖源文件在运行期间的变化。
- 修复方向：只保留一套展开逻辑。目录只 yield 一次；`**` 要么删除，要么在进入 `ContainsWildcard` 之前单独处理；文件不应该在“展开目录”时再被单独 yield。`totalFiles` 必须由同一份计划（plan）产生。

### P0-2 0 匹配兜底 + 中间段通配符失效 = 静默全量复制
- 位置：`Program.cs:127-135`、`212-223`
- 实测 A：`src\*.nomatch` → 复制 `src` 下全部 3 个文件，错误数为 0。
- 实测 B：`src\*\*.nomatch`（中间段通配符）→ 展开阶段只产生一条“基础目录不存在”的 `scanWarnings`（且从不打印），随后兜底逻辑复制了整个 `src`。
- 危险上限：`C:\Users\*\Desktop\*.txt` 的 base 会被 `GetBaseDirectoryFromWildcard` 一路回退到 `C:\Users`，然后 `ProcessDirectory("C:\Users")` 复制所有用户目录；`C:\*\x` 会回退到 `C:\`。预扫描同样展开失败，因此 `totalFiles=0`，**连 10000 文件的确认提示也不会触发**。
- 影响：只想备份 `*.err`，却把无关数据整树拷走；在管理员权限下可能复制系统目录。这是本工具最危险的行为。
- 修复方向：通配符 0 匹配就是 0 结果（可选 `--allow-empty` 提示），**禁止**任何基于“基础目录”的兜底；中间段通配符要么正确实现（按段 glob），要么明确报错；任何隐式扩大范围的行为都必须去掉。

### P0-3 自复制/递归炸弹
- 位置：`Program.cs:358-396`、`420-426`
- 触发条件：`file.txt` 中的源目录包含程序所在目录（常见于“把工具放在要打包的目录里”），或直接列出盘根（`E:\`，此时目标就是程序目录本身）。
- 实测：源目录 = 程序目录的父目录，10 秒内生成 9118 字符、约 180 层的嵌套路径，进程未自行停止，需强制结束；本机已启用长路径，所以没有 260 字符的天然刹车。
- 影响：磁盘空间耗尽、路径长度爆炸、后续清理困难。
- 修复方向：计算源/目标全路径后，若 `dest` 位于 `source` 子树内（或反之）立即中止；枚举时跳过目标子树；对 reparse point 单独处理。

### P0-4 无条件覆盖 + 无冲突检测
- 位置：`Program.cs:420-426`、`442-448`
- 问题：目标路径只保留盘符/共享之后的相对路径，`C:\Data\a.txt` 与 `D:\Data\a.txt` 映射到同一目标，`File.Copy(..., true)` 静默覆盖；输入行也不去重；没有 `--dry-run`、`--skip/--newer/--never` 策略，也没有“覆盖了哪些文件”的报告。
- 影响：数据丢失且不可追溯。对“文件收集/打包”工具，这属于核心语义缺陷。
- 修复方向：显式目标映射策略（保留盘符、加前缀、或 `--flatten` 冲突即报错）；维护目标集合检测重复；覆盖策略可配置；先写临时文件再原子替换，避免半文件。

---

## 3. P1：严重逻辑与可用性

### P1-1 UNC/网络路径目标位置错误
- `Path.GetPathRoot(@"\\server\share\dir\f.txt")` 返回 `\\server\share`（无尾部 `\`），`relativePath` 以 `\` 开头；`Path.Combine(appDir, @"\dir\f.txt")` 实测返回 `\dir\f.txt`，**appDir 被丢弃**。
- 结果：文件落到“当前盘根 + 相对路径”，或直接因权限失败；README 宣称“支持网络路径”，实际不可用。
- 修复：用 `Path.GetRelativePath(root, source)` 并处理 UNC 前缀；对目标根做显式校验（`Path.GetFullPath(dest).StartsWith(destRoot)`）。

### P1-2 预扫描副作用 + 失败计数重复
- `CalculateTotalFiles` 复用 `ExpandWildcardPath`，后者会写 `errorLogs` 并 `invalidPathCount++`；主流程再展开一次 → 1 条坏路径产生 2 条日志、2 条警告、最终统计 4。
- `CalculateTotalFiles` 里的 `scanWarnings` 从未输出；主流程的 catch 又只 `errorLogs.Add` 不递增 `invalidPathCount`，所以「`invalidPathCount + errorLogs.Count`」既重复又漏算。
- 修复：展开器变成纯函数（返回 matches + diagnostics），由调用方决定记录一次；统计只保留一个失败集合。

### P1-3 统计/进度模型断裂
- `successCount`、`processedFiles` 只在“顶层直接命中文件”的分支递增；目录复制不计。
- `directoriesCopied` 永远 0；`emptyDirectoriesCopied` 只在 `CopyDirectoryStructure` 创建目录那一刻判断，和后续文件复制脱节。
- `totalFiles` 由重复展开计算，和 `filesCopied` 同源虚高；`totalFiles=0` 时 `0/0` 输出 NaN；`processedFiles > totalFiles` 时 ETA 为负；`mm\:ss` 在超过 1 小时后丢掉小时。
- 修复：先构建不可变的 `CopyPlan`（每项：源、目标、类型），`total = plan.Count`；执行时对每个计划项恰好 +1；用 `TimeSpan` 的 `hh\:mm\:ss` 或自定义格式化；`total==0` 时跳过百分比。

### P1-4 非交互环境不可运行、退出码失真
- 所有 `Console.ReadKey(true)` 在 stdin 重定向时抛 `InvalidOperationException`（实测退出码 −532462766）。
- 找不到 `file.txt`：`Environment.Exit(0)` 后接 `return 1`，实际以 0 退出；有错误时同样 `Environment.Exit(0)`；正常结束也 `return 0`。**任何情况下都拿不到失败退出码**（除非未处理异常）。
- 没有 `Ctrl+C` 处理：中断后留下半文件、颜色状态可能未复位。
- `Thread.Sleep(2100)` 只是展示用停顿。
- 修复：`if (!Console.IsInputRedirected) { ... }`；失败 `return 1`/`Environment.ExitCode`；`Console.CancelKeyPress` 设置取消令牌并清理临时文件。

### P1-5 遍历容错与资源上限
- `Directory.GetFiles(..., AllDirectories)` 会物化整个子树的路径数组；遇到一个无权限目录就抛异常，整棵子树统计/复制中断（主循环捕获后只剩一条错误）。
- 实测递归枚举会进入 junction 自环（`src\loop -> src`），200 条内路径长度从约 60 增至 378，无终止迹象；`CopyDirectoryStructure` 的手写递归同样会进入。
- `ProcessDirectory` 的 `foreach` 内没有逐文件 try/catch：一个被占用/只读的文件会中断该目录剩余文件。
- `errorLogs` 无上限、无落盘；崩溃即丢。
- 修复：统一用 `EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = ... }`；显式跳过 `FileAttributes.ReparsePoint`；逐文件捕获并重试（3 次退避）；日志边写边落盘并限制条数。

### P1-6 输出编码与日志可读性
- 未设置 `Console.OutputEncoding`。实测重定向到 PowerShell/CI 时中文按 CP936 写出、被 UTF-8 解码 → 乱码；`꞉`（U+A789）在 CP936 下不可表示，会变成 `?`。
- 错误原因里残留 `꞉`（见逐条核对 #13）。
- 修复：启动时 `Console.OutputEncoding = Encoding.UTF8`（文件日志同样 UTF-8）；错误用 `record CopyError(string Path, string Reason, string Type)` 结构化存储，不再用 `" :: "` 拼接/拆分。

---

## 4. P2：工程与配置

1. **Costura.Fody 完全是多余的**：项目没有任何第三方依赖，单文件发布已经由 SDK 完成。实测发布出现：
   - `FodyPackageReference` 配置警告；
   - 2 条 `IL2026`（`Costura.Template/Common.cs` 的 `Assembly.Load(byte[])`），说明裁剪器确实在分析它。
   建议删除 `PackageReference` 和 `FodyWeavers.xml`；至少不要让 `PublishTrimmed=true` 与它共存。
2. **TFM**：`net7.0` 已 EOL；`.NET 8` 也已于 2026-11-10 EOL。建议 `net10.0`（LTS），或至少 `net9.0`（STS）。升级后重跑全部验收用例。
3. **发布属性作用域**：RID/SelfContained/PublishSingleFile/PublishTrimmed 放在无条件 `PropertyGroup`，导致每次 `dotnet build` 都做 RID 专属还原并输出整套运行库（`bin\Debug\net7.0\win-x64` 下约 200 个文件），与 `.sln` 的 Any CPU 割裂。建议移到 `Properties/PublishProfiles/win-x64.pubxml` 或加 `Condition="'$(Configuration)'=='Release' and '$(PublishSingleFile)'=='true'"`。
4. **`-o` + 解决方案**：仓库里同时有 `.sln` 和 `.csproj`，`dotnet publish -o ...` 会选中 sln 并报 `NETSDK1194`（实测）；发布时显式传 `.csproj`。
5. **缺少 `Nullable`、`ImplicitUsings`、分析器、`TreatWarningsAsErrors`、CI、单元测试**。
6. **`IncludeNativeLibrariesForSelfExtract` 不需要**（实测输出仅 exe+pdb）。
7. **发布产物的调试信息**：默认 portable PDB 会与 exe 并列；要单文件可调试用 `-p:DebugType=embedded`，但注意 `-p:PublishTrimmed=true` 会降低可调试性。
8. **README 过度声明**：
   - “跨平台支持”不成立（`Console.Title`、颜色、`win-x64` RID、注册表长路径）；
   - “内存 <200MB 处理 10 万文件”“分批处理/自动 GC”代码里没有对应实现；
   - “保留源文件属性”只对部分属性/时间戳成立（`File.Copy` 不保留 ACL/ADS，创建时间会变）；
   - “系统要求 .NET 7 Runtime”与 `SelfContained=true` 自相矛盾。
9. **输入格式**：未 `Trim()`、未去 `"..."`（资源管理器“复制文件地址”）、未跳过注释、未去重；`File.ReadAllLines` 无 try/catch。
10. **只读目标**：`File.Copy(..., true)` 遇到只读目标会抛 `UnauthorizedAccessException`，重复运行同一批只读文件会稳定失败；应在覆盖前清理 `ReadOnly` 或给出明确策略。
11. **无磁盘空间预检**：`totalSize` 是复制过程中累加的，无法提前判断；磁盘满会在中途失败并留下半文件。
12. **默认包含隐藏/系统文件**：实测 `AttributesToSkip=0`，`desktop.ini`、`Thumbs.db`、`$RECYCLE.BIN` 等也会被复制；没有排除规则。
13. **无校验**：没有 hash/大小比对，也没有 `--verify`。
14. **`FormatSize`** 无 TB/PB；`int` 计数在 >2^31 文件时溢出（理论值，但 `long` 更合适）。

---

## 5. P3：可维护性与细节

- `hasMatches` 赋值未用（CS0219，实测）；`dirsToCreate` 解构未用；`directoriesCopied` 未用；314 行注释描述了已被删除的行为。
- `CreateDirectories` 用“root + 逐段 Split/Combine”手写建目录，绕且脆弱；直接 `Directory.CreateDirectory(Path.GetDirectoryName(destPath)!)` 即可。
- 462 行单文件、顶层语句 + 全局可变状态 + 本地函数，**无法单元测试**。建议拆分：`FileListReader` / `GlobPlanner` / `DestinationMapper` / `CopyEngine` / `ProgressReporter` / `ErrorLog`。
- `AppDomain.CurrentDomain.BaseDirectory` 是旧 API，建议 `AppContext.BaseDirectory`。
- `Environment.Exit` 跳过 `finally`/清理；`Console.ForegroundColor` 在异常路径依赖手写 Reset。
- 命名/语言混杂（`originPath`、`errorLogs`、中文输出），无 XML 文档；`#region` 出现在顶层语句文件里。
- `Console.Title` 每次更新都是 Win32 调用；大目录下每 10 个文件一次，建议限频并支持 `--quiet`。
- 无 `.editorconfig`、无格式化/静态分析门禁；README 的构建命令与 csproj 重复且未提裁剪。
- 仓库根 `file.txt` 是空文件；`bin` 目录里能看到历史运行留下的 `Users\...` 树和 `operation.log`，说明“就地运行”会把产物混进构建目录。发布前应清空输出目录。

---

## 6. 构建自包含单文件 exe（教程）

### 6.1 先理解四种发布形态

| 形态 | 参数 | 体积（本项目实测） | 需要目标机装 .NET | 适用 |
|---|---|---|---|---|
| 框架依赖 | 默认 | 小（KB 级 + 运行库） | 是 | 内网统一环境 |
| 自包含 | `--self-contained true` | 约 70 MB | 否 | 通用分发 |
| 自包含 + 单文件 | 再加 `-p:PublishSingleFile=true` | 66,842,588 B（未裁剪） | 否 | 一个 exe 分发 |
| 单文件 + 裁剪 | 再加 `-p:PublishTrimmed=true` | 11,657,013 B + pdb | 否 | 体积敏感；反射/动态加载有风险 |

> 实测命令（推荐直接指定 `.csproj`，避免 `dotnet` 选中 `.sln` 产生 `NETSDK1194`）：

```powershell
dotnet publish .\FileCopier.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:PublishTrimmed=false -p:DebugType=embedded `
  -o .\dist
```

产物：`dist\FileCopier.exe`（单文件，PDB 已内嵌，便于附加调试）。把 `file.txt` 放在 exe 同目录即可运行（程序从 `BaseDirectory` 读它）。

### 6.2 参数解释

- `-c Release`：Release 配置。
- `-r win-x64`：目标 RID；ARM64 用 `win-arm64`。
- `--self-contained true`：把运行时打进产物，目标机无需安装 .NET。
- `-p:PublishSingleFile=true`：把所有托管/原生依赖打进一个 exe。
- `-p:PublishTrimmed=false`：本项目代码反射很少，裁剪能到 11.6 MB；但一旦引入 JSON/反射/插件，必须写 `TrimmerRootDescriptor` 或关闭裁剪。**发布后必须在干净机器上跑验收用例**。
- `-p:DebugType=embedded`：PDB 写进 exe，单文件也能附加调试；生产可改 `none`。
- `-o dist`：输出目录。
- `-p:IncludeNativeLibrariesForSelfExtract=true`：**本项目不需要**；它只是让 native 库在运行时解压到临时目录（兼容性用途）。
- 可选 `-p:PublishReadyToRun=true`：启动更快、体积更大；`-p:EnableCompressionInSingleFile=true`：体积更小、启动更慢。
- NativeAOT（`-p:PublishAot=true`）能生成更小、无运行时的原生 exe，但需要 VS C++ 生成工具，且对反射/动态代码限制更严；本工具逻辑简单，后续可评估。

### 6.3 建议的 Publish Profile

新建 `Properties\PublishProfiles\win-x64.pubxml`：

```xml
<Project>
  <PropertyGroup>
    <Configuration>Release</Configuration>
    <RuntimeIdentifier>win-x64</RuntimeIdentifier>
    <SelfContained>true</SelfContained>
    <PublishSingleFile>true</PublishSingleFile>
    <PublishTrimmed>false</PublishTrimmed>
    <DebugType>embedded</DebugType>
    <DebugSymbols>true</DebugSymbols>
    <PublishDir>..\dist\</PublishDir>
    <SatelliteResourceLanguages>en</SatelliteResourceLanguages>
  </PropertyGroup>
</Project>
```

然后：

```powershell
dotnet publish .\FileCopier.csproj -p:PublishProfile=win-x64
```

并把 csproj 里的 `RuntimeIdentifier`/`SelfContained`/`PublishSingleFile`/`PublishTrimmed` 从无条件 `PropertyGroup` 移走（否则日常 `dotnet build` 也会拉整套运行库）。

### 6.4 验证“真的自包含”

1. `Get-ChildItem .\dist` 应该只有 exe（以及你选择保留的 pdb）。
2. 在**没装 .NET** 的机器/新用户配置上运行；或 `dumpbin /dependents FileCopier.exe`（VS 开发者命令行）确认没有 `hostfxr.dll`/`coreclr.dll` 依赖。
3. 运行后检查退出码：`$LASTEXITCODE`（当前代码恒为 0，见 P1-4，修复后才有意义）。
4. 用一个 3 层小目录做冒烟测试，确认每个文件只复制一次、内容/时间戳正确。

### 6.5 常见坑

- **`dotnet publish` 选错项目**：目录里同时有 sln 和 csproj 时显式传 csproj。
- **裁剪与反射**：本项目现在有 Costura 的 `Assembly.Load(byte[])`（`IL2026`），先删 Costura 再谈裁剪。
- **单文件杀软误报**：自解压/压缩单文件更容易被拦；可改用未压缩单文件或签名（`signtool`）。
- **`file.txt` 位置**：单文件运行时 `BaseDirectory` 是 exe 所在目录，不是解压临时目录；但不要在 `file.txt` 里列 exe 自己所在目录（P0-3）。
- **Debug 构建也会自包含**：当前 csproj 把 RID/SelfContained 写在主组里，`dotnet build` 也会产出整套运行库；建议按 6.3 调整。

---

## 7. 调试教程

### 7.1 VS 里日常调试

1. 打开 `FileCopier.sln`，Debug 配置，`F5`。
2. 程序从 `bin\Debug\net7.0\win-x64\` 读 `file.txt`。二选一：
   - 手动把测试用 `file.txt` 复制到该目录；
   - 或在 csproj 加：

```xml
<ItemGroup>
  <None Update="file.txt" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

   注意：不要在你的真实工作目录里放一个包含程序自身父目录的 `file.txt`（P0-3）。
3. 顶层语句会被编译成 `<Main>$`；本地函数在调用栈里显示为 `Program.<Main>$>g__Xxx|0_0`，断点/单步都正常。
4. `调试 → 窗口 → 异常设置` 勾选 `Common Language Runtime Exceptions`，可以在 `DirectoryNotFoundException` 第一次抛出时停下。
5. 关键断点建议：
   - `Program.cs:127`（`!hasValidMatches`）观察兜底是否被触发；
   - `Program.cs:289`（`ContainsWildcard`）观察 `current`；
   - `Program.cs:420`（`GetDestinationPath`）观察 `root`、`relativePath`；
   - 条件断点：`expandedPath.Contains("nomatch")`。

### 7.2 命令行调试

```powershell
dotnet build .\FileCopier.csproj -c Debug
dotnet run --project .\FileCopier.csproj
```

`dotnet run` 的工作目录是项目目录，但程序读的是 `BaseDirectory`，所以仍然要保证 `bin\...\file.txt` 存在。要看真实异常栈，建议临时在 `Main` 外层包一个 `try/catch` 并写日志（当前代码的顶层异常会直接终止进程）。

### 7.3 调试已发布的单文件 exe

- 发布时加 `-p:DebugType=embedded`（PDB 进 exe），或保留 `FileCopier.pdb` 与 exe 同目录。
- VS：`调试 → 附加到进程` → 选 `FileCopier.exe`；符号路径指向 `dist`。
- 裁剪会改变/内联方法，调试体验下降；调试阶段用 `-p:PublishTrimmed=false`。
- 或者直接调试非单文件产物（`bin\Release\net7.0\win-x64\FileCopier.dll`）：`dotnet FileCopier.dll`，栈信息最完整。

### 7.4 非交互/自动化调试

当前 `Console.ReadKey` 在 stdin 重定向时会抛异常（实测）。临时绕过：

```powershell
# 用真实控制台启动，避免重定向
Start-Process .\FileCopier.exe -WorkingDirectory .\dist
```

长期修复：所有等待改成

```csharp
if (!Console.IsInputRedirected && !Console.IsOutputRedirected)
    Console.ReadKey(true);
```

并支持 `--yes` / `--no-pause`。同时把错误日志写到 exe 同目录的 `FileCopier.log`（UTF-8、追加、带时间戳），崩溃也能留证据。

### 7.5 崩溃转储

```powershell
dotnet tool install -g dotnet-dump
dotnet-dump collect -p <PID>
dotnet-dump analyze .\dump_*.dmp
# analyze 内：clrstack / pe / dumpheap -stat
```

或开启 WER LocalDumps（`HKLM\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps`）拿到崩溃 dump。单文件 + 裁剪的 dump 可读性差，排查时优先复现于非裁剪构建。

### 7.6 调试发布/裁剪问题

```powershell
dotnet publish .\FileCopier.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:PublishTrimmed=true -p:TrimmerSingleWarn=false -v n
```

查看 `obj\Release\net7.0\win-x64\linked\` 下裁剪后的程序集；出现 `IL2026`/`IL2075` 就要加 root descriptor 或关闭裁剪。当前 2 条 `IL2026` 全部来自 Costura，删除 Costura 后应清零。

---

## 8. 建议的修复顺序与验收用例

### 8.1 顺序

1. **先写测试，再改逻辑**：把 `ExpandWildcardPath`、`GetDestinationPath`、`CalculateTotalFiles` 抽成纯类，用临时目录做 xUnit 测试（net10.0）。
2. **P0-1/P0-2**：重写展开器为“一次展开、目录/文件各一次、0 匹配即 0 结果、无兜底、段级 glob”。
3. **P0-3/P0-4**：目标映射显式化（盘符/共享前缀），冲突检测，源/目标子树互斥检查，覆盖策略 + 临时文件原子替换。
4. **P1**：计划式统计与进度；`IgnoreInaccessible` + 跳过 reparse point；逐文件重试；UTF-8 + 结构化日志；退出码/非交互。
5. **P2**：删除 Costura、升 net10、迁移发布属性到 profile、清理 README。
6. **P3**：拆分文件、加分析器/CI。

### 8.2 验收用例（建议直接写成测试）

1. 目录含 3 个文件（层级 0/1/2）：`filesCopied == 3`，每个目标内容正确，重复运行结果一致。
2. `*.nomatch`：复制 0 个文件，退出码 0，无兜底。
3. `src\*\*.txt`：按段匹配正确；无匹配时 0 个，不得回退父目录。
4. 1 条不存在路径：恰好 1 条错误记录，退出码非 0。
5. `totalFiles == 0`：无 NaN/除零，进度正常结束。
6. 锁定 1 个文件：其余文件全部复制，失败项记录 1 条。
7. 同一批文件从不同 CWD 启动：结果完全一致（回归 P0-2 的误判）。
8. 源目录包含程序目录：立即中止并给出明确错误，不产生任何新目录。
9. `C:\Data\a.txt` + `D:\Data\a.txt`：检测冲突并报错（或按策略生成不同目标），不得静默覆盖。
10. 只读目标文件：按策略处理（跳过/清只读/报错），不得整批中断。
11. junction 自环：不进入循环，给出警告。
12. stdin/stdout 重定向：不抛异常，日志 UTF-8 可读。
13. 10 万文件：内存有上限、进度单调、无逐文件刷屏（`--quiet` 下）。
14. 发布产物：干净机器上单 exe 可运行；`dumpbin` 无 `coreclr` 依赖。

---

## 9. 附：实测记录

| 编号 | 场景 | 结果 |
|---|---|---|
| E1 | 3 个文件（`src`、`src\sub`、`src\sub\deep`）+ 1 个空目录 | 复制 9 次；a×2、b×3、c×4；`totalFiles=9`；`successCount=3` |
| E2 | `src\*.nomatch`（0 匹配） | 复制全部 3 个文件；失败 0 |
| E3 | `src\*\*.nomatch`（中间段通配符） | 静默复制 `src` 全部 3 个文件；`successCount=0` |
| E4 | `E:\no\such\path` | 2 条错误日志、2 次警告、`操作失败统计: 4` |
| E5 | 源目录包含程序目录 | 10 秒内生成 9118 字符路径，强制结束 |
| E6 | CWD 在源码目录 / 其他目录 / `cmd /d` 切换 | 单文件复制均成功，目标路径正确（推翻 CWD 崩溃论） |
| E7 | hidden 文件枚举 | `GetFiles(..., AllDirectories)` 包含 hidden/system（`AttributesToSkip=0`） |
| E8 | `src\loop` junction 指向 `src` | 枚举进入自环，200 条内路径长度 378，无终止 |
| E9 | stdin 重定向 | `Console.ReadKey` 抛 `InvalidOperationException`，退出码 −532462766 |
| E10 | 当前配置 `dotnet publish` | 11,657,013 B 单 exe + pdb；2×`IL2026`（Costura）；Fody/NETSDK1138/NETSDK1194 警告；exe 可运行 |
| E11 | `-p:PublishTrimmed=false -p:DebugType=embedded` | 66,842,588 B 单 exe；可运行 |

> 说明：E1–E9 均在 `E:\Catch\Windows\opencode\fc-test` 沙箱完成并已清理；E5 曾生成超长路径，已用 `\\?\` 前缀清理。审查未触碰真实数据目录。

---

## 10. 一句话总结

代码的“思路”是对的（收集文件、保留相对路径、显示进度），但当前实现把**展开、映射、复制、统计、报告**混在一条 462 行的顶层脚本里，导致同一份逻辑被重复执行、错误被重复计数、危险行为没有护栏。先修 P0 的展开与兜底，再把流程拆成“计划 → 执行 → 报告”，这个工具才谈得上可靠。
