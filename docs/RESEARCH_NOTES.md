# 开发踩坑与技术备忘

这里记录开发过程中真实踩过的坑和最终落地的处理方式，方便后续维护时避免踩回同一个问题。

## 1. WPF-UI 的 NuGet 包名差异

Lepo 官方 WPF UI 4.3.0 的 NuGet 包 ID 是 `WPF-UI`（而旧的 `Wpf.Ui` 包最高只到 3.x），但它在 C# 中的命名空间依然叫 `Wpf.Ui`。详细记录见 [ADR 0001](ADR/0001-wpf-ui-package-id.md)。

## 2. Vortice.DXGI 显存字段的 4 GiB 溢出坑

`Vortice.DXGI 3.8.3` 使用 SharpGen 的 `PointerUSize` 表示 DXGI 的 `SIZE_T`。在 64 位下直接把 `PointerUSize` 转成 `long` 可能会先经过 32 位截断，导致 4 GiB 以上显存显卡的显存读数出错。必须先转为 `ulong` 再做 `checked` 转换：

```csharp
checked((long)(ulong)description.DedicatedVideoMemory)
```

`SharedSystemMemory` 同理。

## 3. 虚拟显示器与重复 `SpecificAdapter` 设备键

Windows 的 `SpecificAdapter` 键只由 `VendorId&DeviceId&SubSysId` 拼成，并不包含 LUID。在实际环境里，部分虚拟显示驱动（如远程串流虚拟屏）可能与物理核显生成完全相同的设备键，直接比较会导致物理核显被误判为“身份歧义”而无法精确分配。

当前做法是先用 `DisplayConfig` 将 LUID 关联到设备实例路径，再结合 `ROOT\DISPLAY`、DXGI Software / Remote 标志自动排除非物理适配器，最后只对仍参与分配的物理适配器执行歧义检查。用户也可以在“显卡与系统”页手动排除或强制恢复，但安全检查始终保留。

## 4. `PdhGetFormattedCounterArray` 动态变长缓冲重试

在两次调用 `PdhGetFormattedCounterArray`（一次查询所需缓冲区大小、一次读取数据）的间隙，如果正好有新进程开启或退出，实例数会变多导致第二次调用再次返回 `PDH_MORE_DATA`。采样器实现了按最新大小重新分配缓冲并有限次重试的逻辑，避免因瞬间进程波动导致采样循环异常退出。

## 5. 双主题热切换与 `DynamicResource` 令牌

早期的静态浅色画刷与 `ApplicationThemeManager.Apply(Dark)` 冲突，导致 Win11 深色模式下出现“白底白字”。现在的方案由 `ThemeManager` 统一协调三件事：
- 切换 WPF-UI 内置主题字典；
- 替换自定义的语义令牌字典（`Themes/DarkTokens.xaml` 与 `Themes/LightTokens.xaml`），全站所有 XAML 统一使用 `{DynamicResource App...Brush}`；
- 同步调用 `WindowBackgroundManager` 切换 Win11 窗口暗色框架，并在“跟随系统”模式下监听 `SystemEvents.UserPreferenceChanged` 实现无闪烁实时同步。

## 6. 程序图标提取切勿使用 `Icon.Save()`

.NET 的 `System.Drawing.Icon.Save(Stream)` 在将图标写回 `.ico` 时会降级色深并丢失 32 位 ARGB Alpha 通道，造成现代半透明应用图标发灰、黑白噪点或严重锯齿。

`AppIconService` 改为通过 `Imaging.CreateBitmapSourceFromHIcon` 直接从 Win32 `HICON` 提取原生 32 位 `Bgra32` 位图，冻结后用 `PngBitmapEncoder` 无损缓存到独立目录 `IconCachePng`，彻底解决失真问题。

## 7. WPF-UI `DataGrid` 展开行与隐式 `ToggleButton` 样式

- WPF-UI 4.3.0 的默认 `DataGridRow` 模板与 WPF 原生 `RowDetailsVisibilityMode` 组合时容易导致展开行不显示。应用主表的 `ApplicationDataGridRowStyle` 使用自定义 `ControlTemplate`，将子进程列表直接放在行内第二行并绑定 `AreProcessesExpanded`，完全绕开 `DataGridDetailsPresenter` 的可见性拦截。
- 在自定义 `ComboBox`、`Expander` 和行展开按钮内部嵌套 `ToggleButton` 时，必须显式设置 `OverridesDefaultStyle="True"`，避免被 WPF-UI `ControlsDictionary` 中的隐式 `ToggleButton` 样式覆盖尺寸或外观。
