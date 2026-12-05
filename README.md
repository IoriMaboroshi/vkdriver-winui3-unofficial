<p align="center">
  <img src="VkDriver.App/Assets/logo.png" width="128" alt="VK Driver logo">
</p>

<h1 align="center">VK Driver for Windows</h1>

<p align="center">
  一个面向 Valkyrie 外设的第三方 WinUI 3 桌面驱动
</p>

<p align="center">
  <a href="README.en.md">English</a>
</p>

> [!IMPORTANT]
> 本项目是非官方社区项目，与 Valkyrie（瓦尔基里）及其关联公司没有隶属、授权或背书关系。

> [!WARNING]
> `0.1.3` 中，M2 Pro 的按键硬件写入仍默认关闭。可在“设置”中手动启用实验性安全侧键写入；该模式只允许逐个写入前进键或后退键，并校验设备 ACK 的头部、长度标记、状态和命令回显。当前没有硬件按键矩阵回读，ACK 成功不能证明左键、右键或中键未被改变。若已出现按键联动、左键失效或输入卡死，请勿启用此功能，并先断开接收器、使用官方驱动恢复。

## 项目简介

VK Driver 是一个使用 WinUI 3 和 HID 直连实现的 Windows 桌面外设管理工具。项目不依赖本地常驻服务，不进行网络通信，也不收集遥测数据。

当前主要支持：

- Valkyrie M5 Pro
- Valkyrie MAG75 Max
- Valkyrie M2 Pro

## 功能特性

- 自动检测已连接设备，只显示当前可用的硬件
- DPI 档位、颜色标识和回报率配置
- 鼠标参数、传感器、休眠和防抖设置
- 按键重映射、组合键和宏录制
- M2 Pro 实验性安全侧键写入（默认关闭，逐键单帧写入）
- 磁轴参数、RT、DKS、MT、TGL、SnapKey 等高级按键功能
- 接收器屏幕时钟、图片、GIF、监控和自定义画布
- 自动时钟同步及上次/下次同步时间显示
- 手动检查 GitHub 最新版本并跳转到更新页面
- 按可执行文件创建独立应用配置
- 应用启动时自动套用匹配配置，并只写入与当前设备状态不同的项目
- 开机启动、启动到系统托盘和关闭窗口时最小化到托盘
- 全局配置与不同应用配置之间相互隔离

## 设备支持

| 设备 | 类型 | 状态 |
|---|---|---|
| **M5 Pro** | 鼠标，160×80 接收器屏幕 | 主要支持 |
| **M2 Pro** | 鼠标，128×128 接收器屏幕 | 支持中；按键写入默认关闭，可选实验性安全侧键写入 |
| **MAG75 Max** | 79 键磁轴键盘，旋转旋钮 | 实验性支持，部分高级功能仍需更多真机验证 |

目前只对这三款设备提供支持，原因很直接：项目开发者只有这三款硬件，能够用于开发、调试和真机验证。没有实机就无法可靠实现或验证其他型号，因此暂不把它们列为正式支持设备。

设备目录中还包含 M1 Pro、M2、M3 和 M3 Pro 的 VID/PID 与协议入口，但这些型号尚未达到与上述三款设备相同的支持程度，不应视为正式支持承诺。

## 系统要求

- Windows 10 版本 19041 或更高版本，或 Windows 11
- Windows App Runtime 1.6
- .NET 8 SDK
- Visual Studio 2022 Build Tools，包含 Universal Build Tools

当前主要测试环境为 Windows x64。解决方案包含 ARM64 配置，但尚未进行系统性实机验证。

## 下载

请从 [GitHub Releases](https://github.com/IoriMaboroshi/vkdriver-winui3-unofficial/releases) 下载：

- `VkDriver-Setup-<version>-win-x64.exe`：Windows x64 安装程序
- `VkDriver-v<version>-win-x64-portable.zip`：免安装便携版
- `SHA256SUMS.txt`：下载文件校验值

当前安装程序尚未代码签名，Windows SmartScreen 可能显示“未知发布者”警告。

## 从源码构建

必须使用 Visual Studio 的 MSBuild。直接执行 `dotnet build` 不能正确构建当前的 WinUI 3 项目。

```powershell
& 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe' `
  VkDriver.sln -restore -p:Configuration=Debug -p:Platform=x64 -v:m -nologo
```

运行 Debug 构建：

```powershell
& '.\VkDriver.App\bin\x64\Debug\net8.0-windows10.0.19041.0\VkDriver.App.exe'
```

发布构建：

```powershell
& 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe' `
  VkDriver.sln -restore -p:Configuration=Release -p:Platform=x64 -v:m -nologo
```

## 使用说明

1. 退出或关闭官方驱动，避免多个程序同时占用同一个 HID 设备。
2. 启动 VK Driver，并在设备选择页选择已连接的硬件。
3. 在左侧页面修改设置；全局配置会直接写入设备。
4. 在标题栏选择或添加应用配置后，修改会保存到该应用的独立配置中。
5. 对应程序启动时，VK Driver 会自动检测并应用配置。
6. 关闭窗口时程序可最小化到托盘；托盘菜单可重新显示窗口或退出。

## 已知限制

- 本项目不能与厂商官方驱动稳定地同时访问同一设备。
- M2 Pro 按键硬件写入默认关闭；`0.1.3` 的实验性安全侧键模式只允许逐个写入前进键或后退键。该模式没有硬件按键矩阵回读，ACK 校验通过也不等于已证明左键、右键或中键未发生变化；应用配置自动切换仍不会写入 M2 按键。
- 实验性 M2 Pro 侧键写入尚未完成实机端到端按键行为验证。如使用后出现任何输入异常，请立即断开接收器，并使用官方驱动恢复。
- 部分无线设备在休眠时会暂时拒绝读取或写入，请先唤醒设备。
- 磁轴行程校准通常要求 MAG75 Max 通过 USB 有线连接。
- 音乐律动等依赖音频输入的完整硬件效果尚未完全实现。
- 当前没有固件升级功能，也不会自动下载厂商固件。
- 部分高级功能只完成或验证于特定固件版本，升级固件后行为可能变化。
- 项目尚未提供签名安装包，发布二进制时 Windows SmartScreen 可能显示警告。

## 数据与隐私

- 配置保存在 `%LOCALAPPDATA%\VkDriver`。
- 应用不包含账号系统、云同步、统计或遥测上传。
- 调试构建可能在 `%TEMP%` 下生成 HID、崩溃或同步诊断日志。
- 请勿在提交 Issue 时公开包含个人信息、设备序列号或敏感路径的日志。

## 项目结构

```text
VkDriver.App/      WinUI 3 界面、设备接入和交互逻辑
VkDriver.Core/     HID 传输、协议编解码和公共数据模型
VkDriver.sln       Visual Studio 解决方案
```

## 安全提示

本软件会向前述外设发送未经厂商认证的低层 HID 配置命令。错误配置、固件差异或写入中断可能导致设备行为异常。使用前请确认你可以通过官方工具或硬件恢复方式还原设置。

本项目按“现状”提供，不附带任何明示或暗示担保。使用风险由使用者自行承担。

## 第三方素材

源代码采用 MIT License。

`VkDriver.App/Assets` 中的产品图片、接收器动画及其他厂商素材仅用于设备识别和兼容性展示，**不属于 MIT 授权范围**。其版权和相关权利归各自权利人所有。第三方分发或二次开发时，请自行确认素材使用权利，或在必要时移除相关文件。

Valkyrie、M5 Pro、MAG75 Max、M2 Pro 等名称和标识归各自权利人所有。

## 参与贡献

提交 Issue 或 Pull Request 前，请确保：

- 不包含厂商驱动安装包、固件、反编译产物或抓包原始文件
- 不提交本机用户名、绝对路径、设备序列号或其他隐私信息
- 清楚描述设备型号、固件版本、连接方式和复现步骤
- 涉及设备写入的改动说明实际测试范围

## 许可证

源代码依据 [MIT License](LICENSE) 授权；厂商图片和动画素材不在此授权范围内。
