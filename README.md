# GPU Preference Manager

一个面向 Windows 11 双显卡 / 混合输出环境的桌面小工具。

如果你也遇到过这种情况：一台显示器接在核显、另一台接在独显，或者只是想让浏览器、壁纸引擎、聊天软件老老实实待在核显上省电省显存，但它们总在后台偷偷吃着独显显存；想去 Windows 设置里改一下，还得翻半天目录手动找 EXE 逐个添加——这个工具就是为了把这件事变简单而做的。

打开就能直接看到**现在哪些程序在用哪张显卡、各自占了多少显存**，选中程序就能一键指定独显、核显或恢复默认，不用再和 Windows 设置里藏得很深的图形列表较劲。

## 下载与使用

前往 [Releases](https://github.com/Yukina-zzz/GPU_Preference_Manager/releases/latest) 下载最新版本（仅支持 Windows 11 x64）：

- **单文件版**（`*-win-x64-single.exe`）：开箱即用，单个 EXE 随便放哪双击就能跑，推荐大多数人选这个。
- **便携压缩包**（`*-win-x64-portable.zip`）：解压后运行 `GpuPreferenceManager.exe`，适合习惯绿色目录结构的用户。

> 首次打开时 Windows 可能会弹出 SmartScreen 未知发布者提示（个人项目未购买代码签名证书），点“更多信息 → 仍要运行”即可。

### 日常怎么用

1. **看占用**：默认打开“待处理”列表，按专用显存从高到低排好，前台应用和后台进程分开归组，多进程软件（比如浏览器、Electron 应用）会自动合并显示，点开小箭头还能逐个看子进程和 PID。
2. **改偏好**：
   - 点中某一行，直接在右侧详情栏点 **指定独显 / 指定核显 / 恢复默认 / 忽略**；
   - 或者直接**右键某一行**快捷设置；
   - 想批量处理时，勾选左侧复选框再点顶部 **批量设置偏好**。
3. **重启目标软件**：写入偏好后，需要把对应的软件关掉重开才会生效。

## 主要特点

- **一眼看清显存去向**：按独显 / 核显分色标识实时占用与 30 秒显存峰值，多 EXE 组成的程序可以精确选定要改哪一个可执行文件。
- **深浅双主题随系统切换**：原生 Win11 Fluent 风格，支持跟随系统或一键在深色、浅色之间切换，不会再出现浅深主题混杂。
- **每次修改都可安全后悔**：写入前自动导出 `.reg` 备份并记录事务历史；在“历史与回滚”页里能清楚看到每次改动了哪些路径、改动前后的值，支持一键撤销最新操作、回滚到任意节点或恢复到首次运行时的初始状态。
- **自动过滤虚拟显卡，支持手动校准**：自动识别并排除虚拟显示器、软件渲染器和远程显示适配器，避免干扰分配；如果双卡角色识别不符合你的预期，也可以在“显卡与系统”页里手动指定（只影响本工具判断，不改动 Windows 全局设置）。
- **纯本地运行**：不联网、不上传任何数据，配置、图标缓存、历史记录和注册表备份全部存放在 `%LocalAppData%\GpuPreferenceManager`。

## 使用前需要了解的几件事

- **偏好不是强制锁死**：本工具读写的是 Windows 自带的应用图形偏好（`HKCU\Software\Microsoft\DirectX\UserGpuPreferences`），属于系统给程序的调度建议。大多数软件都会遵守，但少数程序（如部分游戏引擎、专业软件）会自己枚举并决定使用哪张卡。
- **不会帮你强关程序**：修改偏好后需要你自己重启对应程序，工具不会擅自结束任何进程。
- **权限与系统进程**：部分受 Windows 保护的系统进程读不到完整 EXE 路径，会被归入“需留意”列表，这类项目无法也不应该随意写入偏好。
- **显卡变动需重启本工具**：插拔外接显卡或重装驱动后，重启本程序即可重新识别最新硬件。

## 从源码构建

环境要求：Windows 11 x64 + [.NET 10 SDK](https://dotnet.microsoft.com/)。

```powershell
# 还原、编译并运行单元测试
dotnet restore --locked-mode
dotnet build -c Release --no-restore
dotnet test -c Release --no-build

# 直接启动应用
dotnet run --project .\src\GpuPreferenceManager.App

# 打包 Portable ZIP 和 Single EXE（输出到 artifacts\release\）
.\scripts\publish.ps1
```

如果本地需要排查显卡枚举、注册表解析或 PDH 计数器问题，仓库里附带了一个命令行诊断工具 `GpuProbe`：

```powershell
dotnet run --project .\tools\GpuProbe -- adapters
dotnet run --project .\tools\GpuProbe -- registry
dotnet run --project .\tools\GpuProbe -- sample --seconds 10
```

真实硬件集成测试默认跳过，需要在本机实跑时设置环境变量即可：

```powershell
$env:GPM_RUN_WINDOWS_HARDWARE_TESTS = '1'
dotnet test -c Release --no-build
```

## 延伸文档

对底层实现细节感兴趣的开发者可以参考 `docs/` 目录：

- [架构与功能边界](docs/IMPLEMENTATION_STATUS.md)
- [UserGpuPreferences 注册表格式](docs/REGISTRY_FORMAT.md)
- [GPU 性能计数器采集说明](docs/GPU_COUNTERS.md)
- [开发踩坑与技术备忘](docs/RESEARCH_NOTES.md)

## 关于项目

这是一个个人实用向开源小工具，代码和界面主要由作者把关需求与实机体验，并借助 AI 编程助手协作完成。项目以 [MIT License](LICENSE) 开源，欢迎提 Issue 或 PR 一起改进。
