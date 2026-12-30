# OTA Studio

[![Build](https://github.com/lvdao222/OTA-Studio/actions/workflows/build.yml/badge.svg)](https://github.com/lvdao222/OTA-Studio/actions/workflows/build.yml)
[![License](https://img.shields.io/github/license/lvdao222/OTA-Studio)](LICENSE)
[![Release](https://img.shields.io/github/v/release/lvdao222/OTA-Studio)](https://github.com/lvdao222/OTA-Studio/releases/latest)

[下载最新版](https://github.com/lvdao222/OTA-Studio/releases/latest) · [问题反馈](https://github.com/lvdao222/OTA-Studio/issues) · [源代码](https://github.com/lvdao222/OTA-Studio)

国内下载镜像：[蓝奏云文件夹](https://wwbpp.lanzn.com/b00oejkgid)（密码：`lvdao`）

面向 Windows 的 OPPO / 一加 / realme 全量 OTA 图形化工作台。当前正式实现使用 **C# WPF + .NET Framework 4.8**，由单文件原生启动器和内嵌 WPF 主程序组成。界面采用 Miuix 视觉语言。

![OTA Studio 界面](docs/ota-studio-dark.png)

## 为什么体积小

- WPF 主程序只依赖 Windows 自带的 .NET Framework 4.8，不携带 Python、Qt 或浏览器内核。
- 原生 C++ 启动器负责在 WPF 启动前检查 .NET 4.8。
- 图标、中英文机型索引和 OTA 协议目录均作为资源嵌入。
- `Microsoft.Data.Sqlite` 等托管组件通过 Costura 嵌入并在运行时释放到应用缓存目录。

## .NET Framework 4.8 检查

正式产物 `dist/OTA-Studio.exe` 首先运行原生启动器。它读取：

```text
HKLM\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full\Release
```

`Release >= 528040` 视为已安装 .NET Framework 4.8。未安装时不会尝试运行 WPF 主程序，而是弹出中文提示；用户点击“是”后用默认浏览器打开 Microsoft 官方页面：

<https://dotnet.microsoft.com/download/dotnet-framework/net48>

支持环境：

- Windows 11
- Windows 10 1607 及以上
- Windows 8.1
- Windows 7 SP1，需安装 .NET Framework 4.8 及 SHA-2 / TLS 1.2 所需系统更新

Windows 7 需要用户另行安装 .NET 4.8；启动器会检测并给出官方下载入口。

## 功能

- 优先使用内置中英文机型索引，支持中文名、英文名、代号及型号代码。
- 第一行提供品牌与设备搜索：可选 `OPPO / 一加 / realme / 全部品牌` 并记住上次品牌；单击空设备框立即展开对应品牌列表，输入时即时筛选，单击候选项或回车即可选定。
- 候选按产品家族合并而不是按地区 SKU 拆分：例如选择“一加 10 Pro”会保留全部型号代码与 `CN / EU / GLO / IN` 等地区，第二行地区选择再决定实际查询哪个版本。
- 同一地区若对应多个实际硬件型号（例如 OnePlus Pad Go 2 Wi-Fi 与 5G），界面会显示第三级“具体 SKU”选择，版本索引和留空最新都严格绑定所选型号，不再把同地区另一款设备的结果混入。
- 版本框使用同样的可搜索下拉索引：选定机型和地区后汇总官方最新版与历史版本；输入数字前缀时，`17` 只匹配 `17.0.x.xxx`，`17.0.1` 继续收窄到该前缀，完整版本可单击或回车选定。
- 版本索引会并行请求官方机型接口与各型号历史目录，并对同一机型、地区缓存 5 分钟；版本索引加载与“留空最新”复用同一个进行中的请求，来回切换或重复查询不会再次等待网络。
- 版本留空表示“版本号最高的可用完整包”，不是官方接口的机型基础版本：程序会合并官方直连与完整包目录的候选，再按版本号排序选择最新全量包。
- 对内置 OTA 目录未收录的型号，版本索引会并行为该型号与地区扫描官方 A–Z 固件分支；例如 OPPO A1 Pro（`PHQ110`）也能取得官方 `14.0.0.3100` 等完整包。
- 已退出官方 Component OTA 数据库的老机型（如 OnePlus 9）会使用精确的历史版本记录兜底：欧版 `LE2113`、印度版 `LE2111`、北美版 `LE2115` 来自 ARB 数据库，国行 `LE2110` 与国际版 `LE2115` 使用随程序发布的旧机型版本记录。若官方完整包链接已经下架，界面会明确标记“仅版本记录”，不会伪造下载地址。
- 官方目录解析同时支持地区的完整对象列表和按 Android 版本分组的数组格式；当前 42 份数组格式目录文档均已载入。手表、手环等可穿戴设备会从手机 OTA 机型列表中过滤。
- ARB / 防回滚状态优先匹配 [OnePlus ARB Checker](https://github.com/Bartixxx32/Oneplus-antirollchecker) 的公开 `database.json`。索引缺少所选版本时，程序通过 HTTP Range 读取该 OTA 包中的 `payload.bin`、更新清单和 `xbl_config`，直接解析包内 ARB 值；只传输所需区间，不下载完整包，也不使用其他型号或相邻版本猜测。
- 机型库与 ARB 数据支持自动同步：同时测试 jsDelivr 多个节点和 GitHub Raw，选择可连接且延迟最低的镜像；下载内容先完整校验，再原子替换本地缓存。右上角显示上次成功更新日期与时间，并提供手动刷新按钮；设置中可关闭自动检查。
- 设置页“关于此项目”提供 GitHub 仓库、蓝奏云下载文件夹及密码说明；点击“获取新版本”会读取 GitHub 最新 Release，发现更新后直接打开可执行文件下载地址或发布页。
- 修复数字子串误匹配：`15 5G` 只命中 realme 15 5G，不会命中 realme 11 5G；`11 5G` 同理。
- 支持最新全量包、精确版本号、地区选择与记忆上次地区。
- 官方 Component OTA v3 接口优先；只读目录用于设备发现和历史版本兜底。
- 合并 OOS Downloader 的 OPPO / 一加 / realme 机型、地区、Android 版本、分支和 `taste` 配置并直接查询 OTA 协议；可补充旧配置看不到的版本，例如一加 13 欧版 `CPH2653_17.0.2.300(EX01)`。OOS 协议未命中时还会读取 OxygenUpdater 收录的完整包记录，并明确标记来源与链接可能过期的风险。
- 官方域名白名单、下载前临时链接验证与签名有效期识别。
- 调用本机 Neat Download Manager 的 WebSocket 接口，不提供其他下载器降级。
- 读取 NDM 本机数据库获取真实任务状态，完成后归档、MD5/长度校验。
- 下载任务支持“强制停止”本地终态：即使 NDM 数据库仍残留“下载中”，任务也不会再被旧记录覆盖；可重新下载或移除记录。
- “复制 OTA 链接”会先解析并验证最终跳转，只复制真正的二进制下载直链，不复制目录接口或 JSON 响应地址。
- 下载任务实时显示签名链接的剩余有效时间，最后 5 分钟和过期状态会单独警告。
- 可从完整 OTA 单独提取并下载某个镜像分区，不必先下载整包；`init_boot`、`boot`、`vendor_boot`、`dtbo`、`recovery` 五个常用镜像优先显示，其余镜像放在可搜索的二级区域，并支持进度显示、保存路径和中途取消。
- 可选调用 `lvdao-tool` 解包全部可用分区；解包失败可单独重试，不重复下载 OTA。
- Miuix 深色/浅色主题，跟随系统，不收集遥测。

## 构建

需要安装：

- .NET 8 SDK
- Visual Studio Build Tools 的 MSVC、Windows SDK、C++ 桌面工具链

执行：

```powershell
.\build.ps1
```

脚本会依次：

1. 编译 `src/OtaStudio.App/OtaStudio.App.csproj` 为 `net48` WPF 程序。
2. 使用 Costura 将依赖嵌入单个 `OTAStudio.exe`。
3. 使用 MSVC 将图标、清单和 WPF 主程序嵌入原生启动器。
4. 输出 `dist/OTA-Studio.exe`。

直接编译 WPF 主程序：

```powershell
dotnet build src\OtaStudio.App\OtaStudio.App.csproj -c Release
```

运行集成自测：

```powershell
dist\OTA-Studio.exe --self-test "$env:TEMP\ota-studio-selftest.txt"
```

自测会检查内置机型索引、数字型号分词、官方 OTA 加密查询、临时链接解析、ARB 包内直检、镜像测速、最新开源数据同步和 NDM 数据库读取。

## 目录

```text
src/OtaStudio.App/           C# WPF net48 主程序
  Services/                  官方 OTA、机型目录、ARB 直检、镜像同步、NDM、任务与解包
  UI/                        Miuix 风格 WPF 页面
  Resources/                 图标、机型索引、官方协议与设备目录
src/OtaStudio.Launcher/      原生 C++ 启动器与 .NET 4.8 检查
tools/                       MobileModels 索引生成工具
third_party/                 第三方许可全文
docs/                        界面截图
dist/OTA-Studio.exe          当前构建产物
```

## 数据与许可

- OTA Studio 原创代码采用 [MIT License](LICENSE)。
- 内置中英文机型索引来自 [KHwang9883/MobileModels](https://github.com/KHwang9883/MobileModels)，源提交 `edc8a18e215bf7f81eb50ab7285a3305312e6b54`。该派生数据采用 CC BY-NC-SA 4.0，发布二进制时应遵守非商业、署名和相同方式共享条件。
- ARB 索引与 `xbl_config` 解析思路参考 [Bartixxx32/Oneplus-antirollchecker](https://github.com/Bartixxx32/Oneplus-antirollchecker)；OTA 包解析由 OTA Studio 以独立 C# 实现完成。
- `SharpZipLib`、`SharpCompress`、`System.Buffers`、`System.Memory` 与 `System.Runtime.CompilerServices.Unsafe` 采用 MIT License。
- `oplus-ota` OTA 协议来源与 OTA Pulse 目录采用 Apache License 2.0。
- OOS Downloader 仅作为公开 OTA 元数据与渠道配置来源，方便补充 OxygenUpdater 已收录的 OPPO / 一加 / realme 版本；其接口不由本项目控制，也没有可用性保证。
- 应用图标由项目提供者提供并用于 OTA Studio。

详细说明见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

## 已知边界

- 精确历史版本只能来自可访问的公开完整包目录、ARB 版本记录或内置旧机型记录；更早期且这些来源都没有收录的机型会明确提示，不能伪造版本或下载链接。
- 官方接口公钥或协议变化时，需要更新内置协议数据。
- ColorOS 17 的公开 `taste` 尝鲜分支已纳入自动查询；运营商定制、封闭内测、账号绑定、设备凭证或完全未收录的已下架包仍不在自动查询范围。
- Windows 7 已停止安全更新，建议仅在隔离或兼容环境中使用。
- OTA Studio 不替代厂商刷机工具；刷机前请自行核对型号、地区、ARB 与 Bootloader 限制。
