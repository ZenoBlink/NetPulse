# NetPulse

NetPulse 是一款面向 Windows 10/11 x64 的轻量级网络与代理连通性监测工具（纯只读探测，不修改系统代理、路由或客户端配置）。默认监测 6 个常用站点（可扩展更多内置及自定义站点），在任务栏胶囊或桌面悬浮窗中实时呈现延迟与连通状态，并提供最长 30 天的可用率与延迟趋势视图。

## 主要特性

- **两种常驻形态**：支持「桌面悬浮窗」（支持左/右/顶贴边隐藏与多屏位置记忆）与「任务栏嵌入胶囊」（贴近托盘左侧，紧凑显示状态点与延迟），随时一键切换。
- **双页详情卡片（滚轮切换）**：
  - **实时监测页**：显示整体诊断、主站点延迟、当前代理入口与出口国家/地区国旗，以及各站点的 HTTP 状态码、最近 30 次延迟微曲线与分阶段耗时（建连 / 隧道 / TLS / 响应）。
  - **历史趋势页**：在详情卡片内向下滚动切换，支持查看今天 / 7 天 / 14 天 / 30 天可用率、延迟趋势曲线（支持细粒度与平滑切换）、24 小时状态分布热力图、估算探测流量，并可按「整体概览」或单个站点筛选。
- **智能代理识别**：默认「智能自动」模式，按「Windows 系统代理 → 运行中的 ProxyBridge 活动配置 → TUN 虚拟网卡透明代理」自动识别；也可手动指定跟随系统代理、ProxyBridge、自定义 HTTP / HTTPS / SOCKS5 代理或显式直连。
- **双间隔调度与省流模式**：闲时检测间隔（5 秒–5 分钟）与展开详情时检测间隔（连续检测 / 2–10 秒 / 跟随闲时）独立设置；开启省流模式后，健康状态下仅定时探测哨兵站点，异常或展开面板时自动完整探测。
- **多主题与即时生效**：内置极光、极简、液态玻璃、赛博、落雪 5 套材质风格与 6 种强调色，支持跟随系统深浅色；设置项修改即自动保存。

## 下载与使用

1. 前往本仓库右侧 **Releases** 页面下载最新的 `NetPulse-win-x64-portable.zip`。
2. 将压缩包**完整解压**到任意可写目录（例如 `D:\Tools\NetPulse`），双击运行 `NetPulse.exe` 即可。
   - **首次运行提示**：本项目为个人开源软件，未购买商业代码签名证书。若 Windows Defender SmartScreen 弹出「Windows 已保护你的电脑」，点击「更多信息」→「仍要运行」即可。
   - 仅「设置与外观」窗口需要 Microsoft Edge WebView2 Evergreen Runtime（Windows 11 默认自带，Win10 如缺失可前往 [微软官方下载](https://developer.microsoft.com/microsoft-edge/webview2/)）。托盘图标、悬浮窗、任务栏胶囊和详情卡片均不依赖 WebView2，可独立运行。
3. 常用操作：
   - 直接运行 `NetPulse.exe` 打开详情；加上 `--minimized` 可静默启动到托盘；再次运行会唤起已有实例。
   - 左键点击托盘图标、悬浮窗或任务栏胶囊可展开详情；在详情卡片中向下滚动鼠标滚轮可查看历史趋势，点击站点行可展开分阶段耗时并直达该站趋势。
   - 右键托盘图标可快速切换展示位置、检测间隔、暂停/恢复、省流模式或进入「设置与外观」。

> 默认站点的 `401`、`403` 或 `429` 等预期状态码表示探测已收到服务端应答，代表网络连通正常。主站点延迟默认展示 Google 的探测结果，关闭 Google 后依次回退至首个代理站点或首个启用站点。

## 从源码构建与打包

需要 Windows PowerShell 5.1+ 与系统自带的 .NET Framework 4.8（无需安装 Visual Studio）。构建脚本使用系统 x64 `csc.exe`，优先读取构建缓存中的官方 WebView2 SDK `1.0.4370.26`，缺失时自动从 NuGet 下载：

~~~powershell
# 编译到默认输出目录（%LOCALAPPDATA%\NetPulse\dist）
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 编译并生成可分享的便携压缩包（默认输出到 %LOCALAPPDATA%\NetPulseBuildCache\NetPulse-win-x64-portable.zip）
powershell -ExecutionPolicy Bypass -File .\build.ps1 -CreateZip
~~~

- `-OutDir` 可指定源码目录之外的输出位置；`-ZipPath` 可指定便携包输出路径。
- 只有程序目录可写且包含 `portable.flag` 时才会启用便携模式（便携压缩包已内置该标记文件）。
- 命令行实网自检（写入 JSON 报告，省略路径时写入系统临时目录）：

~~~powershell
.\NetPulse.exe --self-test --self-test-out .\self-test.json
~~~

## 隐私、本地数据与卸载

- **纯只读探测**：NetPulse 仅发起轻量出站探测并读取响应头，不会修改 Windows 系统代理、路由表、网卡或第三方代理客户端配置。读取 ProxyBridge 活动配置时不会使用、保存、记录或展示任何代理用户名和密码；节点名称仅从已识别进程监听的本机无鉴权 Clash / mihomo 控制器读取。
- **图标与出口地区**：保存自定义站点或手动刷新图标时，优先尝试同源 `/favicon.ico` 与首页同源图标；仅在明确开启 `AllowPublicFaviconFallback`（默认关闭）时才可能回退公共图标服务。出口国家/地区查询可在设置中随时关闭。
- **数据存储位置**：配置、历史趋势与事件日志默认存放在 `%APPDATA%\NetPulse`，便携模式存放在程序目录下的 `NetPulseData`；WebView2 缓存存放在 `%LOCALAPPDATA%\NetPulse\WebView2`。「导出分享配置」会自动剥离本机坐标、显示器标识、自启动项与代理凭据。
- **干净卸载**：在「设置与外观」→「日志与维护」点击「清理本机数据」并确认，NetPulse 会自动移除开机自启动、清理全部配置/日志/图标/缓存并退出，随后直接删除程序目录即可。

## 许可证

NetPulse 采用 GNU GPL-3.0 协议开源，详见 [LICENSE](LICENSE)。
