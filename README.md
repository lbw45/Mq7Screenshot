<div align="center">

# Mq7 截图

**一个「微信截图那样式」的 Windows 截图工具。**
拉个框 → 标几笔 → 进剪贴板 + 存到文件夹。顺手带文字识别和翻译。

[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-4f8ef7)](#已知限制)
[![.NET](https://img.shields.io/badge/.NET-8.0-512bd4)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)
[![Single File](https://img.shields.io/badge/binary-73%20MB%20single%20exe-lightgrey)](#构建)
[![OCR](https://img.shields.io/badge/OCR-offline%20%C2%B7%20PP--OCRv6-orange)](#特性)

</div>

单文件 exe，不装服务。配置在程序同目录、截图存你指定目录、
**识别模型也存在保存目录下 `models\`**（只有「开机自启」这一个可选项会写一条 HKCU Run 键值）。
图文使用说明见 **[使用说明.md](使用说明.md)**。

![截图界面](docs/overlay.png)

## 特性

- **一根白色工具条** —— 18 个按钮分五组：7 个标注工具 ｜ 识别 + 翻译 ｜ 贴图·另存·存盘·复制·取色 ｜
  撤销 / 重做 ｜ 取消·完成。条高 60px、按钮中心距 60px（组间 81px，对齐微信），
  最左侧圆点条按住可拖动整条，悬停 0.3 秒冒提示
- **六种标注** —— 矩形 / 椭圆 / 箭头 / 画笔 / 马赛克 / 文字，外加自动编号的**序号**。
  带撤销重做，选中工具是粘性的（连画不用重复点）；第二根样式条管 8 个预设色 + 3 档线宽 + 空心/实心。
  拿着工具也能**点旧标注的线**把它选回来改（点框内空白照常画新的，框里能再叠箭头）
- **智能选区** —— 悬停自动高亮鼠标下的窗口/控件矩形，单击直接选中，`Tab` 切到更大一层
- **文字识别两档** —— 默认 **增强识别**（PP-OCRv6 tiny，6.2 MB，首次启动自动下载，之后全程离线，
  CER 1.58%）；切「系统识别」就是 Windows 自带引擎，0 MB、不下载任何模型。
  模型缺失 / 下载失败自动回退，绝不会识别不了
- **结果面板照微信识图** —— 左图右文，**行与行严格对齐**（原图换行位置右侧也换行），
  底部复制原文／译文／全文／存文本。**右侧的文字可以直接改**：OCR 认错的字点进去就能修，
  复制、保存、重新翻译都拿改过的内容
- **翻译只翻外文** —— 中文句子原样保留，只有外文句子送去翻；`settings.json` 这类文件名也能翻成
  `设置.json`（拆词兜底，扩展名、数字、分隔符全保留）。双引擎链免 key：AI 优先、MyMemory 兜底，
  全图待翻的行攒成 1~2 次请求，会话内缓存
- **剪贴板双格式** —— 同时写 PNG 和 DIB，微信、QQ、Word 都能直接粘
- **便携** —— 配置就一个 `settings.json`，默认截图目录是**程序同目录的 `Screenshots\`**
  （装在 Program Files 这类不可写位置才退回「图片」夹）。开机自启走 HKCU Run 键，不需要管理员
- **轻** —— 空闲常驻 2~4 MB、空闲 CPU 0%；双击 **0.4 秒**出界面

结果面板（`Ctrl+D` / `Ctrl+T`）：左图右文，翻译只作用于外文句子。

![结果面板](docs/result-panel.png)

## 快速开始

1. 到 [Releases](../../releases) 下载 `Mq7Screenshot.exe`，放到一个**你自己有写权限**的文件夹，
   双击运行（托盘会出现图标）。想自己编也行，见下面的[构建](#构建)
2. 按 **`Ctrl+Alt+A`** → 拉框 → 标几笔 → 双击或 `Enter`（复制 + 存盘 + 退出）
3. 托盘右键 → **设置…** 改热键、保存目录、识别与翻译引擎（改完立刻生效，不用点保存）

> **不用装 .NET。** 发布的是 self-contained 单文件，.NET 运行时已经打进 exe，下载双击就能跑，
> 也不需要管理员权限。唯一要装的是 Windows 自带的中文 OCR 语言包 —— 而且只有用「系统识别」档才需要，
> 「增强识别」档自带模型，什么都不用装。

## 快捷键

全局唤起默认 `Ctrl+Alt+A`（改 `settings.json` 的 `Hotkey`）。**别用 `Alt+A`，会被微信抢。**

| 键 | 作用 |
|---|---|
| 悬停 / 单击 | **智能选区**：高亮鼠标下的窗口/控件矩形，单击选中 |
| `Tab` | 智能选区切到更大一层（控件 → 窗口） |
| `R` `O` `A` `P` `M` `T` `N` | 矩形 / 椭圆 / 箭头 / 画笔 / 马赛克 / 文字 / **序号** |
| `Shift` + 拖动 | 锁 1:1 等比 |
| `Ctrl+A` | 全屏选区 |
| 单击标注 | **选中标注**：出现蓝色控制点，可拖动 / 缩放 / 改样式 |
| `Delete` / `Backspace` | 删除选中的标注 |
| `Ctrl+Z` / `Ctrl+Y` | 撤销 / 重做（新增、移动、缩放、删除、改样式都能撤） |
| `Ctrl+D` / `Ctrl+T` | 文字识别 / 识别并翻译 |
| `Ctrl+C` / `Ctrl+S` | 只复制 / 另存为 |
| 双击 / `Enter` | 复制 + 存盘并退出 |
| `Ctrl+P` | **固定到屏幕**：当前选区（含标注）变成置顶贴图钉在桌面 |
| `Esc` | 取消当前标注，再按一次退出 |

全局另有 `F3`：把**剪贴板里的图片**直接贴到屏幕（不用先截图）。
结果面板里 `Ctrl+C` 复制选中文字，`Esc` 关闭；右侧文字**可以直接改**（改完再复制/保存/重新翻译）。

## 设置

托盘右键 → **设置…**。**改完立刻生效，不用点保存** —— 拨一下开关就写进 `settings.json`，
热键当场重新注册、托盘菜单跟着刷新，看完直接把窗口关掉。四页：

- **快捷键** —— 全局唤起键、贴图键，以及工具条各按钮的快捷键（「重新录制」后按键，`Esc` 清空 = 禁用）
- **工具条按钮** —— 16 个按钮可单独开关，每项左边带它对应的工具条小图标；「取消」「完成」永远保留
- **保存与启动** —— 目录、文件名格式、加窗口程序名前缀、自动保存、复制剪贴板、开机自启
  （自启状态**以注册表为准**，被安全软件清掉会如实显示，不会假装成功）
- **识别与翻译** —— OCR 语言、识别引擎（系统/增强）、翻译目标语言、翻译引擎，以及两个覆盖开关
  （覆盖 = 结果直接贴在截图原位置，不弹结果小窗）

<details>
<summary>设置窗口截图（四页）</summary>

**快捷键**

![快捷键](docs/settings-hotkeys.png)

**工具条按钮**

![工具条按钮](docs/settings-toolbar.png)

**保存与启动**

![保存与启动](docs/settings-save.png)

**识别与翻译**

![识别与翻译](docs/settings-ocr.png)

</details>

## 配置

`settings.json` 就在 exe 旁边，第一次运行自动生成：

```json
{
  "Hotkey": "Ctrl+Alt+A",
  "PinHotkey": "F3",
  "SaveDirectory": "<程序目录>\\Screenshots",
  "FileNameFormat": "Shot_{yyyy-MM-dd_HHmmss}",
  "FileNameAddAppName": true,
  "AutoSave": false,
  "CopyToClipboard": true,
  "CaptureCursor": false,
  "LaunchOnStartup": false,
  "OcrLanguage": "zh-CN",
  "OcrEngine": "enhanced",
  "TranslateSource": "auto",
  "TranslateTarget": "zh-CN",
  "TranslateEngine": "ai",
  "TranslateOverlay": false,
  "OcrOverlay": false,
  "AnnotationColor": "#E41E26",
  "SelectionBorderColor": "#FFFFFF",
  "AnnotationWidth": 3.5,
  "ConfigVersion": 2
}
```

首次运行的默认状态：增强识别、AI 翻译、**不自动保存**、截图同时进剪贴板、两个覆盖开关都关，
保存目录在程序同目录 `Screenshots\`（里面再放 `models\`）。**不写死任何机器专属路径。**

> `ConfigVersion` 是一次性默认值迁移的闸门，别手动删。老配置读成 0 会触发一次迁移，
> 只把「还等于老默认值」的项改掉，你明确改过的保持不动。

`FileNameFormat` 只把 `{...}` 里的当时间格式，外面的字面量原样保留
（直接 `DateTime.ToString("Shot_{...}")` 会把 `S/h/o/t` 当格式说明符）。
改坏了程序会用默认值继续跑，不会起不来；托盘菜单「编辑配置文件（高级）」可直接开 json。

## 构建

需要 .NET SDK 8 或更高（Windows）。

```bash
cd src
dotnet build -c Release
```

发布成不依赖运行时的单文件（推荐，约 73 MB）：

```bash
cd src
dotnet publish -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none \
  -o <输出目录>
```

> **`--self-contained true` 别去掉。** 去掉后产物只有 ~1.5 MB，但下载的人得先装
> .NET 8 Desktop Runtime 才能跑 —— 这正是「别人还要不要再装东西」的唯一分水岭。
>
> **也别加 ReadyToRun。** 单文件 + 压缩的前提下它只让产物胖 16 MB（73 → 90），
> 每次启动还得把多出来的部分一起解压：实测反而更慢（0.4 → 0.8 秒），跑分也没赢。

改完代码先跑 `Mq7Screenshot.exe --selftest`（33 项，写 `selftest.log`），再手动试截图。

## 已知限制

- 只支持 Windows 10 / 11（依赖 `Windows.Media.Ocr`）
- 系统没装中文 OCR 语言包时系统识别档会明确提示，不会静默失败（增强档不受影响）
- 部分 DRM 内容、独占全屏的硬件加速窗口会抓成黑屏（GDI 通病，需要 WGC/DXGI 兜底，暂未做）
- **没有**滚动长截图和录屏
- 翻译依赖第三方免费服务，限额或改协议时会有明确失败提示
- 目标框架是 .NET 8（LTS，支持到 2026-11）。**这不影响使用者**：发布的是 self-contained 单文件，
  运行时已经打进 exe，下载双击就能跑，不需要装 .NET

## 声明

本项目是独立开源项目，**与腾讯公司及微信没有隶属、授权或合作关系**。
文中出现的「微信」仅用于说明交互风格的参照对象（正如说「像某某一样」），不构成商标使用，
也不暗示任何官方关联。商标「微信」归腾讯公司所有。

## 许可证

[MIT](LICENSE)
