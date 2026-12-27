<div align="center">
  <img src="assets/brand/icon.png" width="112" alt="DueDone 图标">
  <h1>DueDone</h1>
  <p><strong>不催你，但让你少一步。</strong></p>
  <p>放在安卓桌面上的低压力今日清单。</p>
  <p>Android 7.0+ · 完全离线 · 无账号 · 无广告</p>
</div>

> **公开源码说明**：DueDone 将源代码公开，但采用[非商业、相同方式共享许可](LICENSE.zh-CN.md)，并明确禁止 Claude / Anthropic 使用。由于包含商业用途和使用对象限制，本项目**不是 OSI 定义的开源软件**，而是 **source-available** 项目。使用前请阅读[许可证](#许可证与使用限制)。

---

## 为什么是 DueDone

很多待办工具的问题是：事情还没开始做，先被清单、过期标记、进度数字和提醒推着走。

DueDone 反过来做减法：

- **把今天放在桌面上**：不用先打开 App，小卡片上就能看到今天要做的事。
- **完成少一步**：轻点任务，按住圆环 1 秒完成；也可再次长按恢复未完成。1 秒长按同时减少误触。
- **没有强制完成要求**：开始时间可以不设，结束时间也可以不设；到点只是提醒，不是命令，也不会自动把未完成判成失败。
- **给拖延一点空间**：每天有一个明确的结算时间，结算前都可以完成或修改；结算后自动收尾并留下记录。**“不强制”指不强制完成，不是取消每日结算锁定。**
- **效率人群也适用**：小卡片直接完成，比“打开 App → 找今日任务 → 找事项”少一步。
- **隐私是默认值**：数据只在本机保存，应用不申请网络权限，没有账号、广告、统计 SDK 或云同步。

> “小卡片”指**标准 Android 桌面 AppWidget（今日任务）**，不是小米负一屏、华为万能卡片或其它厂商服务卡片。需要用户自行添加到桌面。

## 界面预览

<table>
<tr>
<td align="center"><img src="assets/screenshots/today.png" width="300" alt="DueDone 今日页（暖阳主题）"><br><sub>今日 · 暖阳主题</sub></td>
<td align="center"><img src="assets/screenshots/widget-times.png" width="520" alt="DueDone 标准 Android 桌面小卡片"><br><sub>桌面小卡片 · 可选显示开始/最晚结束时间</sub></td>
</tr>
</table>

## 主要功能

### 今日清单

- 一天可以添加任意数量事项；每项标题 1–80 个字符。
- 开始时间可选；结束时间可选 **0–10 个**，到点会在本地通知中提醒。
- 今日页分为“时间安排”和“随时开始”，可以完成、取消完成、编辑、删除。
- 文本批量添加：一行一条，支持可选开始时间和多个结束时间。

### 桌面小卡片（标准 Android AppWidget）

- 在桌面直接查看今天所有任务、完成数量和进度条，任务多时可上下滚动。
- 轻点任务或右侧 ✓ 打开透明确认层，按住圆环 1 秒完成；再次按住 1 秒可恢复未完成。
- 支持暖阳、晴空、夜幕三套主题配色。
- **1.23.0 新增：小卡片显示开始 / 最晚结束时间开关**（默认关闭）
  - 设置位置：设置 → 今日任务桌面小部件 → “小卡片显示开始 / 结束时间”。
  - 开启后，在每项 ✓ 左侧上方显示开始时间、下方显示最晚结束时间。
  - 未设置的时间显示为空并保留两行对齐；有多个结束时间时只显示最晚的一个。
  - 修改立即生效并刷新桌面小卡片，重启后保持。

### 时间与友好提醒

- 每日结算时间可设置（默认当天结束，即次日 00:00）；结算前仍可编辑、完成或恢复。
- 次日安排提醒：默认 20:00 检查“明天是否还没有安排”，可关闭或改时间。
- 独立“未来事件提醒”：支持指定日期时间、间隔分钟及重复次数。
- 可以复制为下一天、复制到剩余天；目标已有任务时会先确认覆盖。

### 数据与备份

- 日程、设置和最近 30 天记录都保存在应用私有目录的本地 JSON，不联网、不上传。
- 支持手动备份和自动月度备份（默认每月最后一天 00:00）。
- 备份可包含全部可安排窗口内的事项、未来事件提醒和最近记录快照。
- 导入前会预览日期范围和内容；只有确认后才写入。
- UI 样式、结算时间等全局设置不随备份文件导入覆盖。
- 应用关闭系统云备份与设备间直传；卸载应用或清除应用数据会删除本地数据，请自行保留备份文件。

## 下载与安装

- 最新版 APK 见 **[GitHub Releases](https://github.com/ReidDuan/DueDone/releases/latest)**。
- 当前版本：**1.23.0**（`versionCode 25`），包名 `com.codingwork.rixu`，支持 Android 7.0+。
- APK 为本地发布证书签名，可侧载安装；后续版本使用同一证书以便覆盖升级。
- 安装新版本前，建议先在手机中导出一份手动备份。不同签名的包不能直接覆盖安装。

## 从源码构建

环境要求：

- .NET 11 SDK
- .NET MAUI Android 工作负载
- Android SDK（工程目标 `net11.0-android`，`minSdk 24` / `targetSdk 37`）

```powershell
# 在仓库根目录运行（Windows PowerShell / PowerShell 7）
dotnet workload install maui-android

# 运行领域自动化测试（77 项，无第三方测试框架）
dotnet run --project .\tests\Rixu.Tests.csproj -c Release

# 构建 Android Release APK
dotnet publish .\src\Rixu.csproj -c Release -f net11.0-android -p:AndroidPackageFormat=apk
```

> Release 正式分发时请用自己的发布证书重新签名；不要使用调试证书对外发布。应用本身完全离线，构建过程需要本机具备相应 SDK 与依赖缓存。

## 技术栈与目录

- **语言 / 框架**：C#、.NET 11、.NET MAUI、XAML
- **平台**：Android 7.0+（API 24–37）
- **数据**：本地 JSON；无服务器、无数据库、无云同步
- **测试**：77/77 通过（2026-12-27）

```text
DueDone/
├─ src/
│  ├─ Core/                 纯领域层：日程、结算、备份、提醒、文本批量与测试友好的纯函数
│  ├─ Pages/                今日 / 计划 / 记录 / 设置 / 编辑 / 批量 / 时间轮等页面
│  ├─ Services/             AppServices、主题、自动备份、UiKit
│  ├─ Platforms/Android/    AppWidget、长按确认层、提醒/闹钟、SAF 备份、系统集成
│  └─ Resources/            自有图标、启动画面、三套主题样式
├─ tests/                   77 项纯领域自动化测试（控制台运行器）
├─ assets/                  项目展示截图、赞助二维码与品牌图标
├─ LICENSE                  DueDone Non-Commercial Reciprocal License 1.0（英文）
├─ LICENSE.zh-CN.md         同许可中文文本（歧义时以中文为准）
└─ README.md
```

## 许可证与使用限制

本项目采用 **[DueDone Non-Commercial Reciprocal License 1.0](LICENSE.zh-CN.md)**。核心条件如下：

1. **只允许非商业使用。** 不得出售、付费分发、作为付费/带广告产品的一部分、作为 SaaS/托管服务提供、用于营利组织的业务经营，或用于其它以商业利益/报酬为导向的用途。
2. **使用源代码就必须公开源代码。** 如果你复用、修改、集成或分发源代码的任何部分，或创作演绎作品，你必须将完整对应源代码以**同一许可证**公开，并保留署名、版权声明和修改说明。把代码用于托管/网络服务同样触发该义务。
3. **商业使用必须另行取得书面许可。** 捐赠、赞助、Star 或公开仓库均不构成商业授权。
4. **Claude 与 Anthropic 一律禁止。** Claude、Anthropic 及其任何模型、智能体、编程助手、API 或服务，无论商业或非商业、个人或内部、研究或教育用途，均不得访问、读取、摄取、处理、复制、训练、微调、评估、测试、执行、修改、生成、分发或使用本项目的任何内容。任何人也不得将本项目全部或部分提交、上传、粘贴或间接提供给 Claude / Anthropic，包括通过工具、插件、智能体或上下文注入等方式。
5. **不是 OSI 开源许可证。** 上述非商业和使用对象限制不符合 OSI 开源定义。本项目是源码公开，不是 OSI 认可的开源软件。

完整条款以 [LICENSE.zh-CN.md](LICENSE.zh-CN.md)（中文优先）和 [LICENSE](LICENSE)（英文）为准。若你需要商业授权，请通过 GitHub 联系 [@ReidDuan](https://github.com/ReidDuan)。

## 支持 DueDone

如果 DueDone 让你觉得今天轻松了一点、或少打开了一次 App，欢迎请作者喝杯咖啡，支持后续维护和小改进。

<table>
<tr>
<td align="center"><strong>支付宝</strong><br><img src="assets/sponsor/alipay.png" width="300" alt="支付宝赞助二维码"><br><sub>打开支付宝扫一扫</sub></td>
<td align="center"><strong>微信支付</strong><br><img src="assets/sponsor/wechat-pay.png" width="300" alt="微信支付赞助二维码"><br><sub>打开微信扫一扫</sub></td>
</tr>
</table>

> 赞助完全自愿，是对作者的鼓励，不购买软件功能、付费服务或商业授权，也不会改变本项目的许可条款，尤其不解除对 Claude / Anthropic 的禁止。付款前请确认收款人信息；请勿在转账备注中填写任何密码、密钥或私人日程。

## 参与项目

- 发现 Bug 或有功能建议：欢迎在 [Issues](https://github.com/ReidDuan/DueDone/issues) 中反馈，尽量附上 Android 版本、DueDone 版本、复现步骤和是否使用标准 Android 桌面小卡片。
- 提交代码前请先确认你的使用与贡献符合本许可证；商业使用需另行取得许可。
- **禁止使用 Claude / Anthropic 阅读、修改、生成或处理本仓库的任何内容**，包括代码、Issue、PR 和文档。

## 说明

- DueDone 的作者是 **Reid Duan**。
- 应用内不收集、不上传个人日程；本项目没有遥测或统计 SDK。
- 项目仍处于持续维护阶段，界面、快捷键式和兼容性可能随版本调整；请以对应版本 Release 说明为准。
- 本项目不提供医疗建议；软件用于个人日程管理，不能替代专业医疗或心理支持。

<p align="center"><sub>把每一天，排成喜欢的样子。</sub></p>
