# Testbench · 摩托车后轮滚筒试验台上位机

基于 C# / WPF（net8.0-windows）的上位机，通过串口 Modbus-RTU 与伺服驱动器通讯，驱动摩托车后轮摩擦式滚筒台架，并实时监控转速、转矩与机械功率。

本次改版在原有"使能 / 正转 / 反转 / 停止"基础上，重做了界面，新增实时数据读取、趋势曲线与两种工况模式。

## 1. 功能概览

| 模块 | 说明 |
| --- | --- |
| 运行模式 | **拖行模式**（电机按设定车速驱动滚筒）、**被拖行模式**（车轮拖动滚筒，电机施加恒定阻力矩） |
| 工况设定 | 目标车速按 **km/h** 输入，滚筒直径可配置（默认 250 mm），自动换算 rpm 与周长 |
| 实时监控 | 线速度 km/h、电机转速 rpm、输出转矩 N·m、机械功率 kW，双路趋势曲线 |
| 通讯诊断 | Modbus 报文列表、通讯成功率、超时重试计数 |
| 高级设置 | 全部寄存器地址 / 系数 / 位掩码可在界面或配置文件里改，换机型不必改代码 |
| 安全保护 | 超速阈值（默认 120 km/h）触发后自动撤销使能并停机 |
| 配置持久化 | `%LOCALAPPDATA%\Testbench\config.json`，启动自动载入 |

## 2. 编译与运行

```powershell
# 依赖 .NET SDK 8.0 或更高
dotnet build Testbench.csproj -c Release
.\bin\Release\net8.0-windows\Testbench.exe
```

整个解决方案（含 WiX 安装包项目）：

```powershell
dotnet build Testbench.sln -c Release
```

> 安装包需要 WiX Toolset v4/v5；只做上位机调试时直接编译 `Testbench.csproj` 即可。

## 3. 界面说明

**顶部**：串口选择、重新扫描、连接 / 断开、连接状态胶囊。

**左栏（参数区，可滚动）**

- 运行模式：两张卡片单选。切换模式时，运行中会自动重写控制模式与设定值。
- 工况设定：
  - 拖行模式：目标线速度（km/h）→ 实时显示折算转速 rpm；
  - 被拖行模式：阻力矩（N·m）→ 实时显示对应额定转矩百分比；
  - 滚筒直径（mm）、滚筒周长（自动计算）；
  - 电机额定功率 / 额定转速 / 额定转矩（填 0 表示按 `9550 × kW / rpm` 自动计算）。
- 高级 · 寄存器映射与诊断（折叠）：从站号、控制字、速度给定、转矩给定、反馈块起始地址与系数、自动切换模式、模拟数据开关、保存配置 / 读取测试 / 故障复位。

**右栏（监控区）**

- 4 张 KPI 卡：线速度、电机转速、输出转矩、机械功率；
- 实时趋势：蓝色实线 = 线速度，橙色虚线 = 转矩百分比；
- 操作按钮：使能 / 去使能、正转、反转、停止（被拖行模式下"正转 / 反转"自动禁用，方向由车轮拖动决定）；
- 通讯报文：勾选"仅控制报文"时只显示控制帧，避免轮询帧刷屏。

**快捷键**：任意输入框内按 `Enter` 即应用当前设定（等价于点"应用设定"）。

## 4. 两种运行模式

### 4.1 拖行模式（Towing）

电机作为驱动源，按设定车速带动滚筒转动，模拟车辆在滚筒上行驶。

- 控制模式：速度模式（写 `H02.00 = 0`）；
- 速度给定：目标 km/h → rpm → 写速度给定寄存器（默认 `0x4604`，16 位，单位 rpm）；
- 控制周期 300 ms，每 3 个周期刷新一次速度给定。

### 4.2 被拖行模式（Dragging）

摩托车后轮摩擦驱动滚筒，电机作为负载，施加一个**恒定阻力矩**抗拒拖动，用于测量车辆实际输出能力。

- 控制模式：转矩模式（写 `H02.00 = 2`，`H07.02 = 4` 通信给定转矩）；
- 转矩给定：阻力矩 N·m → 百分比（相对额定转矩）→ 写 `H31.11`（32 位，0.001% 分辨率）；
- 阻力矩方向随实测转速自动反向：实测转速为正时下发负转矩，反之亦然（`Safety.DragTorqueSign`）；
- 被测转速接近 0 时（默认 < 1 rpm）按正向施加，避免零点附近抖动；
- 每周期都重写转矩给定与控制字，兼作通讯心跳。

## 5. 换算关系

线速度与转速（滚筒直径 \(D\)，单位 mm）：

\[
v_{\text{km/h}} = \frac{n \cdot \pi \cdot D \cdot 60}{1000 \times 1000}
\qquad
n_{\text{rpm}} = \frac{v_{\text{km/h}} \times 1000 \times 1000}{60 \cdot \pi \cdot D}
\]

例：\(D = 250\ \text{mm}\)，30 km/h → \(n \approx 637\ \text{rpm}\)。

转矩百分比与 N·m：

\[
T_{\text{N·m}} = \frac{pct}{100} \times T_{\text{rated}}
\qquad
T_{\text{rated}} = 9550 \times \frac{P_{\text{kW}}}{n_{\text{rated}}}
\]

机械功率（由实测转矩与转速计算）：

\[
P_{\text{kW}} = \frac{T_{\text{N·m}} \cdot n_{\text{rpm}} \cdot 2\pi}{60 \times 1000}
\]

## 6. 寄存器映射（默认值）

地址书写与汇川 `Hxx.yy` 对应：`H0B.00 → 0x0B00`。

| 用途 | 默认地址 | 说明 |
| --- | --- | --- |
| 控制字（使能 / 方向） | `0x0D0B` | 位 0 = 使能，位 4 = 正转，位 5 = 反转（沿用现场已验证地址） |
| 速度给定 | `0x4604` | 16 位，单位 rpm（沿用现场已验证地址） |
| 转矩给定 | `0x3111`（H31.11） | 32 位，0.001%，低字在前 |
| 反馈块起始 | `0x0B00`（H0B.00） | 连续读 3 个：0B00 实际转速、0B01 速度指令、0B02 内部转矩 |
| 转矩反馈系数 | 0.1 | H0B.02 单位 0.1% |
| 控制模式 | `0x0200`（H02.00） | 0 = 速度，2 = 转矩 |
| 转矩指令来源 | `0x0702`（H07.02） | 4 = 通信给定 |
| 转矩模式速度限制 | `0x0713 / 0x0714` | H07.19 / H07.20 |
| 故障复位 | `0x0D01`（H0D.01） | 写 1 复位 |

> 说明：`0x0D0B` 与 `0x4604` 在 IS650P / SV630P 公开手册中查不到对应参数（H46 组与 H0D.0B 均不存在），判断为现场设备/固件自有映射。为不破坏已验证可用的控制链路，默认沿用原值，并全部开放为可配置项。

## 7. 配置文件

路径：`%LOCALAPPDATA%\Testbench\config.json`（首次启动自动生成；损坏时回退默认值）。

关键字段：

```jsonc
{
  "Serial":  { "PortName": "COM3", "Baudrate": 57600, "DataBits": 8, "StopBits": 1 },
  "Roller":  { "DiameterMm": 250.0 },
  "Motor":   { "RatedPowerKw": 1.0, "RatedSpeedRpm": 3000.0, "RatedTorqueNm": 0.0 },
  "Drive":   {
    "SlaveId": 1,
    "ControlWordRegister": 3467,        // 0x0D0B
    "SpeedSetRegister": 17924,          // 0x4604
    "FeedbackStartRegister": 2816,      // 0x0B00
    "FeedbackRegisterCount": 3,
    "SpeedFeedbackIndex": 0,
    "TorqueFeedbackIndex": 2,
    "SpeedFeedbackScale": 1.0,
    "TorqueFeedbackScale": 0.1,
    "TorqueSetRegister": 12561,         // 0x3111
    "PollIntervalMs": 200, "TimeoutMs": 150, "Retries": 2
  },
  "Safety":  { "MaxSpeedKmh": 120.0, "DragTorqueSign": -1, "DragZeroSpeedRpm": 1.0 },
  "Ui":      { "ControlFramesOnly": true, "Simulation": false }
}
```

`Ui.Simulation = true` 时进入模拟数据模式，不接设备也能演示界面与曲线。

## 8. 现场调试步骤

1. 串口选对（设备管理器确认 COM 号），波特率 / 数据位 / 停止位与驱动器 `H0C` 组通讯参数一致（默认 57600-8-N-1，从站号 1）。
2. 点"连接"，看报文区是否出现正常应答；若全超时，先排查接线（A/B 反接、终端电阻、共地）。
3. 点"读取测试"，确认能在反馈块读到非零转速 —— 手动盘车时转速应变化。
4. 拖行模式：设定 10 km/h 小值先试，确认转向与速度跟随；方向不对就点"反转"或改控制字方向位掩码。
5. 被拖行模式：先给 1~2 N·m 小阻力矩，确认电机输出方向与车轮拖动方向相反；再逐步加大。
6. 若转矩显示恒为 0 或数值明显偏大，检查 `TorqueFeedbackIndex / TorqueFeedbackScale`（默认按 H0B.02，0.1% 分辨率）。
7. 超速保护默认 120 km/h，台架限速更低时改 `Safety.MaxSpeedKmh`。

## 9. 项目结构

```
Testbench/
├─ Adapter/SerialPort.cs        # Modbus-RTU 主站：成帧、CRC16、请求响应配对、超时重试
├─ Model/AppConfig.cs           # 配置模型 + JSON 读写 + 范围校验
├─ Model/RollerMath.cs          # km/h ↔ rpm、转矩百分比、功率换算
├─ ViewModels/OperationViewModel.cs  # 轮询、控制循环、模式切换、安全保护
├─ Views/OperationView.xaml     # 主界面
├─ Theme/Dashboard.xaml         # 卡片、按钮、KPI 等样式
└─ doc/                         # IS650P / SV630P 伺服手册
```

## 10. 已知限制

- 串口校验位固定 None，如需偶校验要改 `Adapter/SerialPort.cs` 的 `Parity`。
- 32 位参数的字序按 `H0C.28 = 1`（低字在前）假设，若现场为高字在前，把 `Drive.LowWordFirst` 改为 `false`。
- 转矩模式依赖驱动器支持通信给定转矩（SV630P/IS650P 需确认固件版本与 `H31.11` 权限）。
- 轮询帧默认不写入报文列表，排查通讯时可在配置里把 `Drive.LogPollingFrames` 设为 `true`。
