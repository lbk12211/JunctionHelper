# 目录联接助手 (Junction Helper)

专为 Windows 10 打造的轻量级原生 NTFS 目录联接工具（基于系统内置 .NET Framework 4.8 WPF 编译，零外部依赖，单文件约 93 KB）。

## 核心功能

1. **贴合个人习惯的自动目标路径映射**
   - `C:\Program Files\*` → `D:\Program Files\*`
   - `C:\Program Files (x86)\*` → `D:\Program Files (x86)\*`
   - `C:\ProgramData\*` → `D:\ProgramData\*`
   - `%USERPROFILE%\AppData\Local\*` → `E:\Local\*`
   - `%USERPROFILE%\AppData\LocalLow\*` → `E:\LocalLow\*`
   - `%USERPROFILE%\AppData\Roaming\*` → `E:\Roaming\*`
   - `%USERPROFILE%\.*`（如 `.ollama`、`.cache` 等） → `E:\Local\.*`
   - 支持界面内一键切换目标盘（D / E / F）以及自由编辑 `rules.json`。

2. **迁移前自动安全体检**
   - **真实物理空间统计**：自动跳过内部嵌套联接，统计实际占用字节数与文件数。
   - **红线禁止**：拦截 `C:\Windows`（含 Installer/WinSxS/DriverStore/LCU）、`WindowsApps`、顶层系统目录、`AppData\Roaming\Microsoft`（DPAPI 密钥与证书）、已是联接或位于联接内部的目录。
   - **高风险警示**：提示 Office C2R、Edge（跨盘破坏 NTFS 硬链接）、NVIDIA 程序目录、Chrome 安装目录、Package Cache、dotnet、AntiCheatExpert，以及检测到**嵌套联接**、**正在运行的进程**或**关联 Windows 服务**时强制二次确认。
   - **Roaming 重定向特别提醒**：当检测到目标在 `C:\Users\<用户>\AppData\Roaming\*` 且系统 `%APPDATA%` 已重定向到其他盘时，自动提醒避免使用便携软件的「清理并退出」类功能。

3. **原子级防丢数据迁移流程**
   1. **占用快测**：复制前秒级原子探测，若软件未关闭则立即中止，零浪费、零改动。
   2. **精准复制**：调用 `robocopy /E /XJ`（跳过嵌套联接，管理员模式下同时保留 NTFS 安全权限 `/COPY:DATS`）。
   3. **双项校验**：核对源目录与目标目录的文件数量与字节总数。
   4. **原子切换 + 自动回滚**：先将源目录重命名为临时备份，再在原位创建原生 NTFS 目录联接；若联接创建失败自动还原源目录。
   5. **灵活清理**：可选择验证通过后自动清理临时备份，或先保留备份待软件验证无误后一键删除。

4. **已建联接管理与一键还原**
   - 自动扫描全盘跨盘目录联接，显示状态（正常 / 目标丢失）与目标实占大小。
   - 支持**一键还原回原位**（自动校验 C 盘空间 → 复制回临时目录 → 校验一致 → 移除联接并切回实体目录）或**仅移除联接**（绝不触碰目标盘实体文件）。

5. **快捷操作方式**
   - **拖拽文件夹**：直接将任意文件夹拖入主窗口蓝色区域，或直接拖放到 `目录联接助手.exe` 图标上。
   - **右键「发送到 (SendTo)」集成**：在「习惯规则与系统集成」页一键添加（免改注册表，随时可移除），之后在资源管理器右键任意文件夹 → `发送到` → `目录联接助手` 即可自动填入并分析。
   - **按需提权**：用户目录无需管理员权限；若选中 `Program Files` / `ProgramData`，点击「以管理员身份重启并继续」会自动保留已选路径提权重启。

## 目录结构

- `目录联接助手.exe`：可直接运行的独立程序
- `rules.json`：路径映射习惯与扫描配置（UTF-8 JSON）
- `history.log`：操作历史记录（执行迁移/还原后自动生成）
- `src\`：全部 C# 源代码与高 DPI 清单
- `build.ps1`：使用 Windows 自带 .NET 4.8 `csc.exe` 一键重新编译脚本
