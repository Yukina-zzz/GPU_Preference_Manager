GPU Preference Manager 1.0.0
================================

面向 Windows 11 x64 双显卡 / 混合输出环境的 GPU 偏好管理工具。

快速上手
--------
1. 双击运行 GpuPreferenceManager.exe。
2. 在主列表中查看各程序当前实际使用的显卡与专用显存占用。
3. 点击任意程序，在右侧详情栏直接切换“指定独显 / 指定核显 / 恢复默认”，或右键行进行快捷操作。
4. 修改完成后，重启对应的目标程序使其生效。

注意事项
--------
- 本工具修改的是当前用户的 Windows 应用 GPU 偏好（HKCU\Software\Microsoft\DirectX\UserGpuPreferences），
  不会改动系统全局显卡设置，也不会自动结束任何正在运行的程序。
- GPU 偏好属于系统调度建议，少数自行枚举显卡的程序可能会忽略该偏好。
- 每次修改前都会自动备份注册表并记录事务历史，可在“历史与回滚”页面随时撤销或还原。
- 程序完全离线运行，不收集也不上传任何遥测数据。

本地文件位置
------------
数据根目录：%LocalAppData%\GpuPreferenceManager
注册表备份：%LocalAppData%\GpuPreferenceManager\Backups
运行日志：  %LocalAppData%\GpuPreferenceManager\Logs
