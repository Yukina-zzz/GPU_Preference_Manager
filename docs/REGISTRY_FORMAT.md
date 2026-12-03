# `UserGpuPreferences` 注册表格式

Windows 11 将每个应用的图形首选项保存在当前用户的注册表键下：

```text
HKCU\Software\Microsoft\DirectX\UserGpuPreferences
```

## 键值结构

- **值名（Value Name）**：可执行文件的完整路径（例如 `C:\Program Files\Google\Chrome\Application\chrome.exe`）。
  - 注意：`DirectXUserGlobalSettings` 是 Windows 全局配置值，不是具体应用，读写应用偏好时必须跳过它。
- **值类型**：正常为 `REG_SZ`。如果某个值不是 `REG_SZ`，工具会将其视为受保护异常项并拒绝覆盖，避免破坏类型。
- **值内容**：以分号 `;` 分隔的 `Key=Value` token 列表。

## 常见 GPU 偏好 Token

```text
GpuPreference=1;                                          # 通用节能
GpuPreference=2;                                          # 通用高性能
SpecificAdapter=1002&73EF&1EFE;GpuPreference=1073741824;  # 指定特定显卡
```

说明：
- **`SpecificAdapter` 设备键**：格式为 `VendorId&DeviceId&SubSysId`（大写十六进制，且 `SubSysId` 去掉前导零），用于指向具体某张物理显卡。
- **`GpuPreference=1073741824`**（`0x40000000`）：Windows 在选中特定显卡时附带的模式标记，本工具将其作为不透明常量按原样读写。

## 无损读写规则

Windows 除了 GPU 偏好外，还可能在同一条值里写入其他图形特性标志（如自动 HDR、窗口化游戏优化等）。因此序列化器遵循以下原则：

- 解析时完整保留原有 token 顺序、未知字段甚至无等号的异常片段；
- 更新偏好时，只替换或移除 GPU 偏好相关的 token，不动其他字段；
- 清除偏好（恢复“Windows 决定”）时，若清除后已没有其他保留字段，则删除该注册表值；否则仅移除 GPU 字段并保留其余内容；
- 如果两张可分配的物理显卡恰好生成了相同的 `SpecificAdapter` 设备键，系统将其标为歧义并禁止写入精确规则。
