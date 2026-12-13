# VocalB1

[English](README.md) | **中文** | [日本語](README.ja.md)

离线轻量化歌声合成引擎 —— 歌词 / 参数 / 歌手三库对象化管理，共振峰目标由歌词驱动，
无预训练，支持 UTAU 声库接入。

VocalB1 把一段人声录音拆成「基频 + 频谱包络 + 气声 + 激励」，再用逐音指定的音高、时长、
气声量等参数重新拼成一首歌。**不训练模型，不需要 GPU，不联网**，靠纯信号处理完成合成，
2 核 / 2 GB 的机器就能跑。

> v3 起工程只包含三个数据块库：**歌词（完整乐谱）、参数（每个参数集一张节点图）、歌手
> （声库 + 歌词引用 + 参数引用）**。歌词与歌手一对一，参数可被多个歌手共享；音轨与舞台已移除。
> 旧版 v2 工程可打开、查看和渲染，但为只读，不能保存。

---

## 特点

- **三库对象化管理** —— 引用计数、伪用户、孤立数据清理、外部资产导入导出
- **歌词即完整乐谱** —— 词/音节、发音段、音高线、元音与 F1~F7 共振峰目标
- **节点图参数** —— 每个参数集一张 Blender 风格画布：数值 / 全局变量 / 参数读取、时间曲线与
  渐变、噪波、数学运算、范围映射、混合、拆分/合并、曲线映射、元音/气声管理器、声库数据与字段
  分解节点，以及四个汇总节点（共振峰位置 / 增益 / 带宽、气声参数）接入同一个参数输出节点；
  未连接的汇总回退到声库与歌词的默认值，因此图不完整也能正常合成
- **歌手叠加图** —— 歌手拥有第二张较小的节点图，其未连线输出继承共享参数集，可在不改写共享
  数据块的前提下为单个歌手叠加偏移
- **逐合成帧求值** —— 时间、拍、音高、元音等全局变量参与运算，共振峰目标逐帧写入频谱包络；
  循环连接与未知函数会抛出带节点名的结构化 `StageException`
- **逐音独立控制** —— 音高、拍位、气声量、衰减曲线；共振峰位置、增益与带宽由节点图逐帧驱动
- **支持 UTAU 単独音 声库** —— 142 个基本假名
- **双模式样本解析** —— 按音素名从声库解析，或单个音节用绝对音频路径覆盖
- **声库分解** —— 引擎在内存中实测每个样本的共振峰、基频与气声，结果缓存到声库目录内的 `.vocalb1-cache/`（可直接删除）；声库数据节点
  据此输出歌手自己的共振峰驱动 F1~F7，实测基频用于校准源音高
- **零预训练** —— 没有模型权重、没有数据集、不需要 GPU
- **完全离线** —— 数据不出本机
- **桌面界面**（C# / WPF）+ 命令行入口
- **迭代够快** —— 25 秒的歌约 60 秒出

---

## 目录结构

```
.
├── VocalB1Synthesizer.py     # 合成核心
├── engine/
│   ├── VocalDecomposer.py    # 分解：音频 -> 参数（.npy + .json）
│   ├── VocalSynthesizer.py   # 由参数重建语音
│   ├── VocalB1.py            # 命令行入口
│   └── prosses_breath.py     # 气声混合辅助
├── vocal_lib/                # 基频检测、共振峰、气声、声门模型等底层库
├── ui/                       # Windows 桌面界面（C# / WPF）
│   ├── src/
│   └── engine.settings.example.json
├── languages/                # 界面语言包（en / ja / zh）
├── voicebank/                # 声库放这里（仓库不含声库）
├── scripts/
│   ├── node_scripts/         # 外部脚本节点示例
│   │   └── average5.py       # 五输入取平均，在沙箱里运行
│   └── package-release.ps1   # 生成发布用的压缩包
├── installer/
│   └── vocalb1.iss           # Inno Setup 安装包定义
├── docs/                     # 快速上手与发布说明
└── tools/                    # 辅助工具（引擎运行不依赖）
    ├── spectrogram.py        # 语谱图
    ├── oscilloscope.py       # 波形视图
    ├── make_spectrogram.py   # 给渲染好的 WAV 出语谱图
    ├── pit_editor.py         # 音高曲线编辑器
    ├── analyze_voicebank.py  # 检查声库缺失的音节
    ├── perf_render.py        # 带性能探针的完整渲染
    ├── probe_render.py       # 复现工程并核对参数
    ├── _plosive_diag.py      # 爆破音诊断
    └── test_vocal_lib.py     # 库回归测试
```

这个库有独立的 API 文档：[vocal_lib/README.md](vocal_lib/README.md)（中 / English / 日本語）。

---

## 依赖

- Python 3.10+
- 桌面界面需要 Windows 10/11；Python 引擎本身跨平台

```bash
pip install -r requirements.txt
```

`matplotlib`（频谱 / 语谱图）和 `pygame`（试听）是可选的，只跑合成不需要。

---

## 快速开始

### 1. 放一个声库

**拖进来**：启动 VocalB1 后，把声库文件夹直接拖到窗口上。程序会把它复制到
`voicebank/<名字>/` 并立即载入。被拖入的文件夹里必须有 `.wav` 音频和 `icon.jpg`。

**或者自己放**：把 UTAU **単独音** 声库文件夹放进 `voicebank/`：

```
voicebank/
└── <你的声库>/
    ├── _あ.wav
    ├── ...
    └── icon.jpg
```

仓库**不附带声库**（版权限制），详见 [voicebank/README.md](voicebank/README.md)。

### 2. 跑一次引擎

```bash
python VocalB1Synthesizer.py
```

会用文件顶部的 `DEFAULT_SEGMENTS` 段落合成一次，输出到 `_output/`。

### 3. 打开桌面界面

用 Visual Studio 打开 `ui/src/` 下的解决方案编译 `VocalB1.App`，或直接运行发布好的
`VocalB1.App.exe`。界面把 Python 引擎当作**独立进程**，通过标准输入输出上的 JSON
行协议通信——不嵌入解释器。

不需要任何配置：界面会从自己的可执行文件向上查找含 `VocalB1Synthesizer.py` 的目录，
再从那里读 `languages/`。需要覆盖时，把 `ui/engine.settings.example.json` 复制成
`ui/engine.settings.json`（已被 git 忽略）再改。

---

## 声库怎么找

优先级：

1. 环境变量 `VOCALB1_LIB`（直接指向声库目录）
2. `<仓库>/voicebank/` 下**按名字排序的第一个子目录**
3. 都没有 -> 报错并提示

---

## 参数

每个音独立设置：

- **目标音高** —— C4 … A5
- **拍位 / 拍数** —— 0.25 拍为最小单位，可拆成两半
- **气声量** —— 气声与主声的混合比
- **共振峰跟随比** —— 音高移动时共振峰跟随的程度（0 = 完全不变，1 = 完全跟随）
- **衰减曲线** —— 逐段音量包络

参数存在工程文件里，可以反复编辑、撤销。

---

## 性能

在 2 核 / 2 GB 的机器上实测：

- 4–5 个音：约 2–5 秒
- 25 秒的歌：约 60 秒（0.42× 实时）
- 重复合成：耗时与首次相同（每次都会重新分析声库）

---


---

## 打包发布

```powershell
.\scripts\package-release.ps1              # 两个版本都打
.\scripts\package-release.ps1 -Mode lite   # 只打 lite
```

脚本读 `VERSION`、发布 WPF 程序、(可选) 内置 Python，输出
`dist/vocalb1-v<版本>-win-x64-{full,lite}.zip`，并生成 `SHA256SUMS.txt` 与 `RELEASE-NOTES.md`。

版本号由脚本自增，不用手改：

```powershell
.\scripts\package-release.ps1 -Bump patch -Tag   # 1.0.0 -> 1.0.1，提交 VERSION，打 tag v1.0.1
```

`-Bump` 可取值：`patch`（修 bug）、`minor`（加功能）、`major`（不兼容改动）；
`-NoCommit` 只改文件不提交，`-Tag` 在本地创建附注 tag（不会自动推送）。

完整的发布流程（发布前检查、验证、GitHub Release、撤回、故障排查）见 **[docs/RELEASE.zh-CN.md](docs/RELEASE.zh-CN.md)**。
两个压缩包都解压成单一文件夹，引擎、`ui/bridge/`、`languages/` 和空的 `voicebank/`
都放在程序能自动发现的位置。

## 许可

源代码采用 **MIT** 许可，见 [LICENSE](LICENSE)。
适用范围与第三方许可见 [NOTICE.md](NOTICE.md)。

**声库不在此许可范围内。** 声库由各自的版权方授权，本项目不附带、也不再分发任何声库。
请遵守你所使用声库的使用条款——多数允许个人非商用，禁止再分发。

---

## 开发方式

**核心算法由作者本人编写** —— `vocal_lib` 里的合成链路：声库素材分析、变调、时长对齐、
交叉淡化拼接、气声处理与响度归一化。创意、需求定义、参数取舍与听感调整也由作者完成。

AI 编程助手负责：桌面界面、代码重构、测试代码、数据周转（`vocal_lib` 内部不同模块之间的数据传递与转换），
以及 phase vocoder 部分。结果由作者复核与验证。

项目使用了 numpy / scipy / soundfile / pyworld 等开源库，未包含任何预训练模型。

---

## 致谢

- **Mingxuan** —— 设计应用图标，并在每次发布前帮忙安装确认。

图标是他的作品，与 MIT 许可的关系见 [NOTICE.md](NOTICE.md)。

---

## 作者

Xichun Guo · 2026

项目主页：<https://vocalb1.com>