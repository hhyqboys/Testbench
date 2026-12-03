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
# 产物：TestbenchSetup\bin\x64\Release\zh-CN\TestbenchSetup.msi
```

> 安装包使用 WiX Toolset SDK 5.0.2，`dotnet build` 时自动还原 NuGet 包，**不需要**单独安装 WiX Toolset。只做上位机调试时直接编译 `Testbench.csproj` 即可。

**桌面快捷方式**：每次编译成功后，`Testbench.csproj` 里的 `RefreshDesktopShortcut` 目标会调用 `tools\make-shortcut.ps1`，把桌面上的「Testbench 滚筒试验台.lnk」重新指向本次生成的 exe（工作目录、图标同步更新）。换配置编译（Debug / Release）后快捷方式会跟着指向最新那次产物；想在 Visual Studio 里关掉这个行为，删掉该 Target 或加 `-p:DesignTimeBuild=true` 即可。也可以手动刷新：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\make-shortcut.ps1 `
  -ExePath .\bin\Release\net8.0-windows\Testbench.exe
```

## 3. 界面说明

**顶部**：串口选择、重新扫描、连接 / 断开、连接状态胶囊。

**左栏（参数区，可滚动）**

- 运行模式：两张卡片单选。切换模式时，运行中会自动重写控制模式与设定值。
- 工况设定：
  - 拖行模式：目标线速度（km/h）→ 实时显示折算转速 rpm；
  - 被拖行模式：阻力矩（N·m）→ 实时显示对应额定转矩百分比；
  - 滚筒直径（mm）、滚筒周长（自动计算）；
  - 电机额定功率 / 额定转速 / 额定转矩（填 0 表示按 `9550 × kW / rpm` 自动计算）。- 高级 · 寄存器映射与诊断（折叠）：从站号、控制字、速度给定、转矩给定、反馈块起始地址与系数、自动切换模式、模拟数据开关、保存配置 / 读取测试 / 故障复位。

**右栏（监控区）**

- 4 张 KPI 卡：线速度、电机转速、输出转矩、机械功率；
- 实时趋势：蓝色实线 = 线速度，橙色虚线 = 转矩百分比；
- 操作按钮：使能 / 去使能、正转、反转、停止、清除故障（写在停止右侧，下发 `H0D.01` 故障复位；被拖行模式下"正转 / 反转"自动禁用，方向由车轮拖动决定）；
- 通讯报文：勾选"仅控制报文"时只显示控制帧，避免轮询帧刷屏。

**快捷键**：任意输入框内按 `Enter` 即应用当前设定（等价于点"应用设定"）；`Ctrl+S` 保存配置到 `%LOCALAPPDATA%\Testbench\config.json`。

**恢复默认**："工况设定"和"电机参数"两张卡片右上/右下各有一个"默认值"按钮，一键回填出厂值（工况 30 km/h / 2 N·m / Ø250 mm；电机 10.5 kW / 2000 rpm / 50 N·m / 20.8 A），并立即写入配置文件（已使能时工况会同步下发）。

**通讯报文**：最新的帧固定显示在最上方，每行依次是时间（`HH:mm:ss.fff`）、方向标签（蓝"发送"/绿"接收"）、原始十六进制；下方一行是按功能码解析的说明，例如"写寄存器 0x0D0B = 0x0011""读保持寄存器 0x0B00 × 3"。列表最多保留 400 条，勾选"仅控制报文"可过滤轮询帧。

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

#### 转矩阶梯（软加载）

阻力矩不阶跃下发，而是按固定节奏一点点逼近目标，避免皮带/轮胎瞬间被猛拽、也避免驱动器转矩冲击：

- `Work.TorqueRampStepNm`：每步变化量，默认 **0.5 N·m**；设为 0 则关闭阶梯、直接阶跃到目标；
- `Work.TorqueRampIntervalMs`：每一步的间隔，默认 **500 ms**（允许 100–5000 ms）；
- 使能后从 0 开始按 0.5 N·m / 500 ms 爬升，直到目标值；中途改小目标会自动**反向递减**，同样每 500 ms 一步；
- 点"停止"或去使能时给定立即归零并复位阶梯，下次使能重新从 0 爬升；
- 界面上"工况设定"里的"转矩阶梯（每 500 ms 步进）"就是步长输入；KPI 转矩卡片的副标题显示**实际给定**（如"给定 -3.0 N·m（-6%）"），可与曲线上的转矩%对照看爬坡过程。
- 控制循环以 100 ms 粒度推进阶梯、按 300 ms 一次向驱动器下发给定；阶梯按"应走步数"补齐，长期节奏严格等于 `TorqueRampIntervalMs`，不会因为循环抖动变成 600 ms。

### 4.3 正反转切换（零速互锁）

运行中点击"反转"（或"正转"）时，不再需要先手动点"停止"：

1. 先把速度给定写 0，电机按驱动器减速斜率停车；
2. 每 120 ms 读取一次实测转速，等到 **|实测转速| ≤ 换向转速阈值**（默认 5 rpm）；
3. 确认停转后再写方向位 / 方向寄存器，并恢复目标速度；
4. 若在 `DirectionSwitchTimeoutMs`（默认 15 s）内没降到阈值，放弃本次换向、保持原方向并提示，不会带着转速硬切。

减速过程中状态栏显示"换向准备：减速中 xxx rpm → 0…"，操作按钮条右侧显示当前转向（待机 / 使能 / 正转 / 反转）。换向期间控制循环暂停速度下发，避免和减速指令互相覆盖。

### 4.4 转速从哪里读（依据）

转速**不是**用速度设定值估算的，而是每 200 ms 从驱动器读回来的实测值：

- IS650P 手册（`doc/IS650P系列伺服用户手册.pdf`）：
  - `H0B.00` 实际电机转速，单位 **rpm**
  - `H0B.01` 速度指令，单位 rpm
  - `H0B.02` 内部转矩指令（相对于额定转矩），单位 **%**
  - `H0B.55` 实际电机转速（0.1 rpm 分辨率）
- SV630P 手册（`doc/` 目录）确认通信地址映射规则：`Hxx.yy → 0x{xx}{yy}`，所以 `H0B.00 → 0x0B00`。

实现位置在 `ViewModels/OperationViewModel.cs` 的 `PollOnceAsync`：

```csharp
regs = await _serial.ReadHoldingRegistersAsync(0x0B00, 3, ct);   // 一次读 0B00/0B01/0B02
double rpm     = ReadSigned(regs, index: 0) * SpeedFeedbackScale;   // 0B00，1 rpm/计数
double torque% = ReadSigned(regs, index: 2) * TorqueFeedbackScale;  // 0B02，0.1%/计数
```

`ReadSigned` 按 16 位有符号数解析（反转时返回负值），线速度、转矩 N·m 与功率都由这两个量换算得到。地址和系数在"高级 · 寄存器映射"里可改，界面上能直接看到当前用的起始地址 `0x0B00`、转速下标 0、转矩下标 2。

### 4.5 电机默认参数（ISMG1-12D20CD-A334FA）

依据 `doc/19120333-CY_B00《ISMG系列通用大功率伺服电机》20250827_Web (1).pdf` 的"风冷系列 · 规格参数"表（S1 连续工作制）：

| 项目 | 数值 |
| --- | --- |
| 额定功率 | 10.5 kW |
| 额定转速 | 2000 rpm |
| 额定转矩 | 50 N·m |
| 额定电流 | 20.8 A |
| 最高转速（关弱磁 / 开弱磁） | 2200 / 3000 rpm |
| 最大转矩 | 135 N·m |

程序出厂默认即按此表设置，界面上"电机参数"卡片顶部会显示型号与额定电流。旧配置（1.0 kW / 3000 rpm 的占位值）首次启动会自动迁移一次。

注意：IS650P 系列驱动器不支持弱磁，实际最高转速按 2200 rpm 计，对应 Ø250 mm 滚筒约 103.7 km/h。若台架要跑更高车速，需要加大滚筒直径或改传动比；超速阈值也应相应下调到 100 km/h 以内才有效。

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

## 6. 寄存器映射（现场实测）

现场驱动器是 **汇川 IS650PT032IUX-B**（15 kW，3PH 380–440 V 24.0 A，S/N 0105008944TC10110），不是 SV630P。两者寄存器体系完全不同，下面全部是在 COM8 上逐条读写验证过的。

地址书写与汇川 `Hxx.yy` 对应：`H0B.00 → 0x0B00`。

| 用途 | 地址 | 说明 |
| --- | --- | --- |
| 速度数字给定 | `0x0603`（H06.03） | 16 位有符号，1 rpm，±6000；正负号即方向 |
| 速度指令选择 | `0x0602`（H06.02） | 0 = 主指令 A（H06.03）；写 4（通讯给定）在本机走不通 |
| 转矩数字给定 | `0x0703`（H07.03） | 16 位有符号，0.1%，±3000；正负号即方向 |
| 转矩指令选择 | `0x0702`（H07.02） | 0 = 主指令 A（H07.03） |
| 控制模式 | `0x0200`（H02.00） | 0 = 速度，1 = 位置，2 = 转矩 |
| 反馈块起始 | `0x0B00` | 连读 3 字：0B00 实际转速 rpm、0B01 速度指令 rpm、0B02 内部转矩 % |
| 转矩反馈系数 | 0.1 | H0B.02 单位 0.1%（实测 132/167/114/108 → 13.2%~16.7%） |
| DI 监视 / DO 监视 | `0x0B03` / `0x0B05` | — |
| 相电流 | `0x0B18` | 0.01 A |
| 模块温度 | `0x0B27` | ℃ |
| **故障码** | `0x0B22`（H0b.34） | 0 = 无故障；非 0 时驱动器拒绝励磁 |
| VDI 电平 | `0x3100`（H31.00） | bit0 = VDI1；回读可能带其它位 |
| 通信 VDI 使能 | `0x0C09`（H0C.09） | 1 = 使能；**停机更改，改完必须断电重启** |
| VDI1 功能 / 逻辑 | `0x1700` / `0x1701` | 1 = 伺服使能 / 0 = 写 1 有效 |
| 转矩模式速度限制 | `0x0713` / `0x0714`（H07.19/H07.20） | 正 / 负限速，rpm，出厂 3000 |
| **飞车故障屏蔽** | `0x0A0C`（H0A.12） | **0 = 屏蔽 Er.234，被拖行工况必须设 0** |
| 故障复位 | `0x0D01`（H0D.01） | 写 1 复位，**必须先撤销使能** |

**已确认无效的死路，别再试**：`0x3109`（速度给定）、`0x310B`（转矩给定）在 IS650 上读写均回 `0x04`；`0x0B1A`（H0b.26）读 139，不是可用的母线电压（母线显然有电），显示值别当真。

### 6.1 两个现场踩过的故障

**Er.130（DI 功能重复分配）**：`H17.00=1`（VDI1 = 伺服使能）与物理 DI5 `H03.10=1`（也是伺服使能）同时存在就会报。处理：把物理 DI 功能整体清零，`H03-02…H03-14` 全写 0，只保留 `H17.00=1` / `H0C.09=1` / `H0C.10=0`。清零后超程、DI 复位等硬线保护随之失效，复位统一走 `0x0D01`。

**Er.234（飞车）**：手册原文"转矩控制模式下，转矩指令方向与速度反馈方向相反"。被拖行工况正是这个状态——车轮拖着滚筒转，电机给反向阻力矩，方向和转速永远相反。手册 Er.234 条目的 NOTE 直接给了结论：**被拖、垂直轴工况下请设置 H0A-12=0 屏蔽飞车故障**。程序进入转矩模式时会自动写 `0x0A0C=0`。

Er.234 锁存后驱动器拒绝励磁，`H0b.01/H0b.02` 会一直读 0，很容易被误判成"没 S-ON / 主回路没电"。清除顺序是：**先撤销使能 → 再写 `0x0D01=1`**，顺序反了复位无效（面板 Er 码一直挂着）。程序的"清除故障"按钮已经自动先撤使能。

### 6.2 使能方式（`Drive.EnableMode`）

现场只有纯软件控制，没有 S-ON 硬线，必须走通讯使能：

- `"VDI"`：程序置 `H31.00`（`0x3100`）bit0 = 1 请求使能，置 0 撤销。**现场用这个。**
- `"DI"`：物理 S-ON 硬线使能，程序不参与启停（现场没有这条线，选它会使能无效）。

走 VDI 需要驱动器一次性配置：`H0C.09=1`、`H17.00=1`、`H17.01=0`，然后**给驱动器断电重启**（`H0C.09` 是停机更改）。本机已配好并实测：`使能自检：H0b.01 速度指令 637 rpm，H0b.02 内部转矩指令 88.1%` → `使能成功`，电机实转 19~22 rpm / 637 rpm 均正常，无需 S-ON。

程序点"使能"后会依次检查：`H0b.34` 故障码（非 0 直接报"驱动器存在故障，请先清除故障"）→ `H0C.09` → `H0b.01/H0b.02` 是否真的励磁。通讯正常但没励磁时，状态栏给的是具体该查什么，不会误报"使能成功"。

> 被拖行模式在**空载**台架上会正反转来回冲：没有车轮拖着，阻力矩永远朝反方向推，电机自己加速到几百转再掉头。这是物理现象，不是控制故障；装上后轮或加负载后即稳定。

## 7. 配置文件

路径：`%LOCALAPPDATA%\Testbench\config.json`（首次启动自动生成；损坏时回退默认值）。

关键字段：

```jsonc
{
  "Serial":  { "PortName": "COM3", "Baudrate": 57600, "DataBits": 8, "StopBits": 1 },
  "Roller":  { "DiameterMm": 250.0 },
  "Work":    { "Mode": "Towing", "TargetSpeedKmh": 30.0, "DragTorqueNm": 2.0,
               "TorqueRampStepNm": 0.5, "TorqueRampIntervalMs": 500 },
  "Motor":   { "RatedPowerKw": 1.0, "RatedSpeedRpm": 3000.0, "RatedTorqueNm": 0.0 },
  "Drive":   {
    "SlaveId": 1,
    "EnableMode": "VDI",                // "DI" = 现场硬线使能；"VDI" = 通讯虚拟 DI
    "ControlWordRegister": 12544,       // 0x3100 H31.00（VDI 输出）
    "VdiEnableBit": 1,                  // bit0 = VDI1
    "VdiEnableParamRegister": 3081,     // 0x0C09 H0C.09 通信 VDI 使能
    "SpeedSetRegister": 1539,           // 0x0603 H06.03 速度数字给定（16 位 / 1 rpm）
    "SpeedSetIs32Bit": false,
    "SpeedSetUnitRpm": 1.0,
    "SpeedSourceRegister": 1538,        // 0x0602 H06.02 速度指令选择
    "SpeedSourceCommValue": 0,          // 0 = 主指令 A（H06.03）
    "TorqueSetRegister": 1795,          // 0x0703 H07.03 转矩数字给定（16 位 / 0.1%）
    "TorqueSetIs32Bit": false,
    "TorqueSetUnitPercent": 100.0,
    "TorqueSourceRegister": 1794,       // 0x0702 H07.02 转矩指令选择
    "TorqueSourceCommValue": 0,
    "FeedbackStartRegister": 2816,      // 0x0B00
    "FeedbackRegisterCount": 3,
    "SpeedFeedbackIndex": 0,
    "TorqueFeedbackIndex": 2,
    "SpeedFeedbackScale": 1.0,
    "TorqueFeedbackScale": 0.1,
    "FaultCodeRegister": 2850,          // 0x0B22 H0b.34 故障码（0 = 无故障）
    "FlycarShieldRegister": 2572,       // 0x0A0C H0A.12 飞车检测（0 = 屏蔽 Er.234）
    "FlycarShieldValue": 0,
    "PollIntervalMs": 200, "TimeoutMs": 150, "Retries": 2
  },
  "Safety":  { "MaxSpeedKmh": 120.0, "DragTorqueSign": -1, "DragZeroSpeedRpm": 1.0,
               "DragDirectionMinRpm": 50.0, "DragDirectionHoldMs": 1000,
               "DirectionSwitchSpeedRpm": 5.0, "DirectionSwitchTimeoutMs": 15000 },
  "Ui":      { "ControlFramesOnly": true, "Simulation": false, "SoftwareRendering": false }
}
```

`Ui.Simulation = true` 时进入模拟数据模式，不接设备也能演示界面与曲线。

`Ui.SoftwareRendering = true` 时强制 WPF 软件渲染。**现场若出现整窗白屏**（界面框架在、内容全白、进程不卡），基本是本机显卡驱动 / 远程桌面下的硬件加速问题：把这项改成 `true` 重启即可，代价只是绘图稍慢。远程桌面会话（`SystemParameters.IsRemoteSession`）启动时程序会自动切到软件渲染，无需手动配置。

`Work` 段保存工况：运行模式（`Towing` / `Dragging`）、目标线速度、阻力矩。写入时机为：点"应用设定"、切换运行模式、关闭程序；启动时按该段恢复界面，两个模式的设定值各自独立保留、互不覆盖。滚筒直径、电机额定参数同样随配置保存。

## 8. 现场调试步骤

1. 串口选对（设备管理器确认 COM 号），波特率 / 数据位 / 停止位与驱动器 `H0C` 组通讯参数一致（默认 57600-8-N-1，从站号 1）。
2. 点"连接"，看报文区是否出现正常应答；若全超时，先排查接线（A/B 反接、终端电阻、共地）。
3. 点"读取测试"，确认能在反馈块读到非零转速 —— 手动盘车时转速应变化。
4. 拖行模式：设定 10 km/h 小值先试，确认转向与速度跟随；方向不对就点"反转"或改控制字方向位掩码。
5. 被拖行模式：先给 1~2 N·m 小阻力矩，确认电机输出方向与车轮拖动方向相反；再逐步加大。阻力矩默认按 0.5 N·m / 500 ms 阶梯上爬，观察 KPI 副标题"给定 x N·m"是否逐级变化；若驱动器明显跟不上或需要阶跃，把步长设 0 或把间隔调小。
6. 若转矩显示恒为 0 或数值明显偏大，检查 `TorqueFeedbackIndex / TorqueFeedbackScale`（默认按 H0B.02，0.1% 分辨率）。
7. 超速保护默认 120 km/h，台架限速更低时改 `Safety.MaxSpeedKmh`。
8. 换向不需要先按"停止"：运行中点"反转"会自动减速到 0 再换向。若现场停车太慢导致换向超时，先确认驱动器减速时间参数（速度给定写 0 后的实际减速斜坡），必要时把 `Safety.DirectionSwitchTimeoutMs` 调大；若低速抖动导致迟迟判不到停转，把 `DirectionSwitchSpeedRpm` 适当调大（如 10）。

## 9. 运行日志

程序用 Serilog 落盘，位置固定（每次安装都一样）：

| 文件 | 内容 | 滚动 |
| --- | --- | --- |
| `%LOCALAPPDATA%\Testbench\logs\log-yyyyMMdd.txt` | 主日志：启动信息（版本 / 进程 / OS / .NET / 配置摘要）、串口开关、使能 / 停止 / 换向、模式切换、应用设定、超速保护、转矩阶梯每一步、未处理异常 | 按天，保留 31 天 |
| `%LOCALAPPDATA%\Testbench\logs\Data-yyyyMMddHH.txt` | 报文日志：收发的每一帧原始数据，一行一帧，格式 `HH:mm:ss.fff TX/RX 01 06 0D 0B 00 01 <CRC>`，轮询帧同样记录 | 按小时，保留 31 份 |

- 主日志每 5 s 刷盘，退出时 `CloseAndFlush`，异常退出也会留下最后几秒的记录；
- `AppDomain` / UI 线程 / 未观察任务异常全部写 `[FTL]` 或 `[ERR]`，带堆栈，便于区分"程序 bug"和"设备/通讯故障"；
- 转矩阶梯每走一步记一行：`转矩阶梯：给定 -3.50%（-1.75 N·m），目标 10.00%，实测 963 rpm`，可以直接按时间戳核对节奏是否为 500 ms；
- 写寄存器失败会带上目标地址，例如 `写 0x0D8B=0x0004：从站返回异常码 0x02（功能码 0x86）`，能一眼看出是哪个地址被从站拒绝；
- **报"从站返回异常码 0x02"= 地址非法**，不是通讯断线。历史上控制字曾被误配成 `0x0D8B`（3467），驱动器对该地址一律回 0x02，连锁表现就是"使能指令下发失败"、被拖行/拖行两个模式都点不动正反转。正确地址是 `0x0D0B`（3339）。配置版本升到 v4 时会自动把 0x0D8B 纠正回 0x0D0B，老配置不用手改；
- 出问题把这两个文件打包发回来即可，不需要现场复现。

## 10. 项目结构

```
Testbench/
├─ Adapter/SerialPort.cs        # Modbus-RTU 主站：成帧、CRC16、请求响应配对、超时重试
├─ Model/AppConfig.cs           # 配置模型 + JSON 读写 + 范围校验
├─ Model/RollerMath.cs          # km/h ↔ rpm、转矩百分比、功率换算
├─ ViewModels/OperationViewModel.cs  # 轮询、控制循环、模式切换、安全保护
├─ Views/OperationView.xaml     # 主界面
├─ Theme/Dashboard.xaml         # 卡片、按钮、KPI 等样式
├─ TestbenchSetup/              # WiX 安装工程（TestbenchSetup.wixproj + Product.wxs）
└─ doc/                         # IS650P / SV630P 伺服手册
```

## 11. 安装包（MSI）

安装工程按 `hhyqboys/TestingSoftware` 的 ElectricControlSetup 模板重做：`Product.wxs` 单文件描述产品，`HarvestDirectory` 构建时自动收集 `bin\Release\net8.0-windows\` 下全部输出（含依赖 dll、runtimeconfig、deps.json），`ExcludePdb.xslt` 过滤掉 pdb（同时清理指向被删组件的 ComponentRef，避免链接期 WIX0094）。

```powershell
# 只编安装包（内部会先自动 dotnet build 主项目）
dotnet build TestbenchSetup\TestbenchSetup.wixproj -c Release

# 换版本号（默认 1.0.13.0）
dotnet build TestbenchSetup\TestbenchSetup.wixproj -c Release -p:InstallerVersion=1.0.14.0
```

安装行为：

- 装到 `C:\Program Files\Testbench`，perMachine，安装时需要管理员权限；
- 开始菜单建 "Testbench 滚筒试验台" 与 "卸载 Testbench" 两项，桌面建同名的程序快捷方式；
- 界面为 欢迎 → 许可协议 → 选择安装目录 → 进度 → 完成，可自选安装盘符；
- 首次安装完成后自动启动一次主程序（升级/卸载不启动）；
- 同 UpgradeCode 的新版本会先自动卸载旧版（`MajorUpgrade`），降级安装会给中文提示；
- 图标取 `TestbenchSetup\Resources\Testbench.ico`，同时用于快捷方式和"应用和功能"列表。

版本号改 `TestbenchSetup.wixproj` 里的 `InstallerVersion`（或用 `-p:` 覆盖），全项目只有这一处。目标机需要 **.NET 8 Desktop Runtime**（包内不带运行时，只有程序与依赖；需要免装运行时可把主项目改为 self-contained 发布后再收集）。

`heat` 会输出一批 `HEAT5151: Could not harvest data from a file that was expected to be an assembly` 警告，这是 heat 在 .NET 8 程序集上读取元数据受限导致的，不影响文件打包（文件仍被完整收集），可忽略。

## 11. 已知限制

- 串口校验位固定 None，如需偶校验要改 `Adapter/SerialPort.cs` 的 `Parity`。
- 32 位参数的字序按 `H0C.28 = 1`（低字在前）假设，若现场为高字在前，把 `Drive.LowWordFirst` 改为 `false`。
- 转矩模式依赖驱动器支持通信给定转矩（SV630P/IS650P 需确认固件版本与 `H31.11` 权限）。
- 报文日志 `Data-*.txt` 默认记录全部收发帧（含 200 ms 一轮的轮询帧），单小时约几 MB，出问题优先看它。
